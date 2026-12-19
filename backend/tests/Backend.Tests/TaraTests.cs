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
    static async Task TaraChecks(string folder)
    {
        Check(Models.Tara.Limit == 3_087_229_512L && TaraOutput.IsModel(Models.Tara.File)
            && !TaraOutput.IsModel(Models.Hinglish.File), "large Tara weights bypass GGML");
        Check(Models.Tara.Supports("Hindi") && Models.Tara.Supports("English") && Models.Tara.Supports("Hinglish")
            && Models.Catalog.Where(m => m.Supports(Models.Roman)).SequenceEqual(new[] { Models.Tara }), "Tara modes");
        Check(TaraOutput.Latin("कल meeting है, 5 PM. हाँ हाँ") == "kal meeting hai, 5 PM. han han",
            "Roman mode preserves Latin spans, numbers and repetitions");
        Check(TaraOutput.Latin("मुझे GitHub पर call करना") == "mujhe GitHub par call karna", "Hindi consonants and word order");
        Check(TaraOutput.Suspect("ab chalo ab chalo ab chalo", 48000)
            && !TaraOutput.Suspect("no no I mean five", 32000), "review loops without removing words");
        Check(Formatting.Transform("test word", Config with { Language = Models.Roman, Punctuation = false,
            Rules = [new("test word", "TestWord", "Hinglish", true, false)] }) == "TestWord", "shared Roman dictionary");
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "MissingTara", "Models"), http);
        Check(!models.TaraReady && await models.ResolveAsync(Models.Tara.Name, default) == null, "runtime absent");
        await Reject<InvalidOperationException>(() => models.InstallAsync(Models.Tara.Name, null, new ProgressSink(), default),
            "no download until runtime installed");
    }

    // The supplied installation is read-only. The settings and all transcripts
    // are isolated in a new temporary profile. Only public test data is used.
    static async Task TaraBench(string folder, string root, string dir)
    {
        var network = new ModelTraffic { Offline = true };
        using var http = new HttpClient(network);
        using var models = new Models(Path.Combine(root, "Models"), http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        using var host = new Host(new LocalStore(folder), models, input, engine, input, new Immediate());
        await host.InitializeAsync(default);
        Check(host.Current.Models.Any(m => m.Name == Models.Tara.Name && m.Installed) &&
            host.Current.Languages.Contains(Models.Roman), "verified Tara in UI");
        string path = (await models.ResolveAsync(Models.Tara.Name, default))!;
        var clock = Stopwatch.StartNew();
        var english = ReadSample(Path.Combine(dir, "jfk.wav"));
        try
        {
            var en = await engine.RecognizeWithReviewAsync(english, path, "English", "Balanced", default);
            int errors = WordEdits(Reference, en.Text);
            Console.WriteLine($"TARA English edits {errors}/{Words(Reference).Length} device {engine.TaraDevice} cold {clock.ElapsedMilliseconds} ms");
            Check(errors < 8, "public English phrase");
        }
        finally { Array.Clear(english); }

        async Task<string> Listen(float[] samples, string language, string mode = "Balanced")
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Tara.Name,
                Language = language, Performance = mode, Punctuation = false, Format = false }), default);
            Check(host.Current.Options.Model == Models.Tara.Name && host.Current.Options.Language == language, "Tara stays selected");
            input.Playback = samples;
            try
            {
                await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                await host.RunAsync(new(Request.Stop), default);
                Check(host.Activity.Phase == Phase.Completed && host.Activity.Text.Length > 0, "Tara produced setup text for " + language);
                Check(input.LastAudio!.All(v => v == 0) && input.Inserted == 0 && host.Current.History.Count == 0, "Tara sample discarded");
                return host.Activity.Text;
            }
            finally { input.Playback = null; }
        }

        if (File.Exists(Path.Combine(dir, "hindi-dev.tar.gz")))
        {
            var hindi = HindiClips(Path.Combine(dir, "hindi-dev.tar.gz"));
            try
            {
                var hi = await Listen(hindi[0], "Hindi");
                Console.WriteLine($"TARA Hindi edits {WordEdits(HindiText.Normalize(), hi.Normalize())}/{Words(HindiText).Length}");
                Check(hi.Any(c => c >= '\u0900' && c <= '\u097f'), "Hindi script");
            }
            finally { foreach (var clip in hindi) Array.Clear(clip); }
        }
        int words = 0, edits = 0, roman = 0, clips = 0, exact = 0;
        long elapsed = 0;
        // Use the same two groups as --compare-live, in the same order.
        foreach (int i in new[] { 1, 4, 6, 7, 10, 12, 16, 19, 0, 3, 5, 8, 9, 11, 14, 15 })
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(4.1) && clips >= 2) break;
            var (clip, reference) = ReadHiacc(dir, i);
            var live = LiveAudio(clip);
            try
            {
                var start = clock.ElapsedMilliseconds;
                var mixed = await Listen(live, "Hinglish");
                long ms = clock.ElapsedMilliseconds - start;
                int count = Words(reference).Length;
                int score = MixedEdits(reference, mixed);
                int latin = MixedEdits(reference, TaraOutput.Latin(mixed));
                if (clips == 0)
                {
                    string rendered = await Listen(live, Models.Roman, "Accuracy");
                    Check(rendered.Any(char.IsAsciiLetter) && !rendered.Any(c => c >= '\u0905' && c <= '\u0939'),
                        "Roman output through the application");
                }
                words += count; edits += score; roman += latin; clips++; elapsed += ms;
                if (score == 0) exact++;
                Console.WriteLine($"TARA clip {i} mixed {score}/{count} roman {latin} warm {ms} ms");
            }
            finally { Array.Clear(clip); Array.Clear(live); }
        }
        Console.WriteLine($"TARA total {clips} clips {words} words mixed {edits} roman {roman} exact {exact} warm {elapsed} ms");
        Check(edits < words && engine.ModelLoadCount == 1 && engine.ProbeLoads == 0 && network.Blocked == 0,
            "one local Tara process across languages with no service calls");
        engine.ReleaseModel();
        Check(!engine.HasIdleModel, "Tara closed");
    }
}
