using System.Diagnostics;
using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    static readonly string[] HindiFiles = [
        "17521463387957509552.wav", "9606246439179103203.wav",
        "14584887621258891555.wav", "12888270866141269240.wav",
        "2639257374884274256.wav", "1826521854378082525.wav",
        // Four additional sentences excluded from the initial comparison.
        "13629914666057077485.wav", "10429326314841370948.wav",
        "2348691924521048047.wav", "13048108448713953932.wav"
    ];

    // FLEURS development references are only used by the scorer. Never
    // pass the reference text or the selected file name to recognition.
    static string[] HindiReferences(string dir)
    {
        var rows = File.ReadLines(Path.Combine(dir, "hindi-dev.tsv"))
            .Select(line => line.Split('\t'))
            .Where(cols => cols.Length >= 4 && HindiFiles.Contains(cols[1]))
            .ToDictionary(cols => cols[1], cols => cols[2].Normalize());
        Check(rows.Count == HindiFiles.Length, "all Hindi references present");
        var refs = HindiFiles.Select(name => rows[name]).ToArray();
        Check(refs.Take(2).All(s => WordEdits(HindiText.Normalize(), s) == 0), "original references unchanged");
        return refs;
    }

    // Detect loops of three or more consecutive words. Only used for public
    // fixtures with no intentional repetition. Never remove a user's words.
    static bool RepeatedSpan(string text)
    {
        var words = Words(text.Normalize());
        for (int n = 3; n * 2 <= words.Length; n++)
            for (int start = 0; start + 2 * n <= words.Length; start++)
                if (words.AsSpan(start, n).SequenceEqual(words.AsSpan(start + n, n))) return true;
        return false;
    }

    static async Task HindiBench(string folder, string dir)
    {
        var clips = HindiClips(Path.Combine(dir, "hindi-dev.tar.gz"), HindiFiles);
        var expected = HindiReferences(dir);
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        Host Open() => new(new LocalStore(folder), models, input, engine, input, new Immediate());

        async Task<(int First, int Six, int Loops)> Score(Host host, ModelSpec spec, int n)
        {
            Check(host.Current.Options.Language == "Hindi" && host.Current.Options.Model == spec.Name &&
                  host.Current.Options.Performance == "Balanced", "Hindi settings reach host");
            int count = 0, total = 0, first = 0, six = 0, loops = 0;
            for (int i = 0; i < n; i++)
            {
                input.Playback = clips[i];
                await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                var watch = Stopwatch.StartNew();
                await host.RunAsync(new(Request.Stop), default);
                watch.Stop();
                Check(host.Activity.Phase == Phase.Completed, "Hindi sample completed");
                var text = host.Activity.Text.Normalize();
                var edits = WordEdits(expected[i], text);
                int length = Words(expected[i]).Length;
                if (RepeatedSpan(text)) loops++;
                count += length;
                total += edits;
                if (i < 2) first += edits;
                if (i < 6) six += edits;
                Console.WriteLine($"BENCH {spec.Name} clip {i + 1} edits {edits}/{length}, {watch.ElapsedMilliseconds} ms");
                Check(input.LastAudio!.All(v => v == 0) && host.Current.History.Count == 0 && input.Inserted == 0, "Hindi sample private");
                Check(text.Any(c => c >= '\u0900' && c <= '\u097f'), "Devanagari output");
            }
            Console.WriteLine($"TOTAL {spec.Name} original {first}/20, shared {six}/101, all {total}/{count}, loops {loops}.");
            return (first, six, loops);
        }

        try
        {
            using (var host = Open())
            {
                await host.InitializeAsync(default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English", Performance = "Balanced" }), default);
                Check(!host.Current.Models.Any(m => m.Name == Models.Hindi.Name), "specialist hidden in English");
                await host.RunAsync(new(Request.Download, Models.Small.Name), default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hindi" }), default);
                Check(host.Current.Options.Model == Models.Small.Name &&
                      host.Current.Models.Any(m => m.Name == Models.Hindi.Name && !m.Installed), "no silent download");
                await host.RunAsync(new(Request.Download, Models.Hindi.Name), default);
                network.Offline = true;
                Check(host.Current.Options.Model == Models.Hindi.Name && models.Exists(Models.Hindi), "verified Hindi download");
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English" }), default);
                Check(host.Current.Options.Model == Models.Small.Name, "previous English selection restored");
            }

            using var reopened = Open();
            await reopened.InitializeAsync(default);
            async Task Language(string language)
            {
                await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Language = language }), default);
            }
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Hindi.Name, "Hindi selection survives restart");
            var specialist = await Score(reopened, Models.Hindi, clips.Count);
            await Language("Hinglish");
            Check(reopened.Current.Options.Model == Models.Small.Name && !engine.HasIdleModel, "Hinglish stays multilingual");
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Hindi.Name, "return to Hindi");
            await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Model = Models.Small.Name }), default);
            var general = await Score(reopened, Models.Small, 6);
            await Language("English");
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Small.Name, "explicit deselection remembered");
            Check(general.First <= 13 && general.Loops == 0, "Small Hindi repetition regression");
            Check(specialist.First < general.First && specialist.Six < general.Six && specialist.Loops == 0,
                "Hindi Base improves the original and expanded samples without loops");
            Check(network.Blocked == 0, "no model service requests after install");
            await reopened.RunAsync(new(Request.ClearLocal), default);
            Check(!engine.HasIdleModel && !models.Exists(Models.Hindi) && !models.Exists(Models.Small), "reset removes both models");
            Check(!reopened.Current.Models.Any(m => m.Name == Models.Hindi.Name) && reopened.NeedsSetup, "reset restores setup");
            Console.WriteLine($"Offline Hindi model service requests {network.Blocked}.");
        }
        finally { models.RemoveInstalled(); }
    }
}
