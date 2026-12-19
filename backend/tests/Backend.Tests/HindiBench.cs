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
    static (string[] Names, string[] References) HindiReferences(string dir)
    {
        var rows = File.ReadLines(Path.Combine(dir, "hindi-dev.tsv"))
            .Select(line => line.Split('\t'))
            .Where(cols => cols.Length >= 4 && cols[1].EndsWith(".wav", StringComparison.Ordinal))
            .ToDictionary(cols => cols[1], cols => cols[2].Normalize());
        var shared = HindiFiles.Select(name => rows[name]).ToArray();
        Check(shared.Take(2).All(s => WordEdits(HindiText.Normalize(), s) == 0), "original references unchanged");
        // Choose extra sentences by file name and length only. Do not select
        // on recognition results or include a second reading of a known line.
        var extra = rows.Where(p => !shared.Contains(p.Value) && Words(p.Value).Length is >= 6 and <= 20)
            .OrderBy(p => p.Key, StringComparer.Ordinal).DistinctBy(p => p.Value)
            .Take(8).Select(p => p.Key).ToArray();
        Check(extra.Length == 8, "eight additional Hindi reference sentences");
        string[] names = [.. HindiFiles, .. extra];
        return (names, names.Select(name => rows[name]).ToArray());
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

    // Freeze the former Hindi Base decoder for a paired comparison on
    // the very same extra clips. No reference words enter the processor.
    static async Task<int> Baseline(string model, List<float[]> clips, string[] expected)
    {
#if SPEECH
        using var factory = Whisper.net.WhisperFactory.FromPath(model);
        int total = 0, count = 0;
        for (int i = HindiFiles.Length; i < clips.Count; i++)
        {
            // Score the same input gate as the previous app. A missing
            // transcript costs every word in the reference.
            if (clips[i].Length < 1600 || !SpeechSignal.Audible(clips[i]))
            {
                int missing = Words(expected[i]).Length;
                count += missing;
                total += missing;
                Console.WriteLine($"REFERENCE Hindi Base clip {i+1} edits {missing}/{missing} below original input threshold");
                continue;
            }
            var builder = factory.CreateBuilder().WithLanguage("hi")
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8)).WithTemperature(0f);
            builder.WithBeamSearchSamplingStrategy(beam => beam.WithBeamSize(5));
            await using var processor = builder.Build();
            var audio = clips[i].ToArray();
            try
            {
                SpeechSignal.BoostQuiet(audio);
                var output = new System.Text.StringBuilder();
                await foreach (var part in processor.ProcessAsync(audio, CancellationToken.None))
                    output.Append(part.Text.Trim()).Append(' ');
                var text = Formatting.Transform(output.ToString(), Config with { Language = "Hindi" }).Normalize();
                int diff = WordEdits(expected[i], text);
                int length = Words(expected[i]).Length;
                total += diff;
                count += length;
                Console.WriteLine($"REFERENCE Hindi Base clip {i+1} edits {diff}/{length}");
            }
            finally { Array.Clear(audio); }
        }
        Console.WriteLine($"REFERENCE former Hindi Base extra edits {total}/{count}");
        return total;
#else
        await Task.CompletedTask;
        throw new NotSupportedException();
#endif
    }

    static async Task HindiBench(string folder, string dir)
    {
        var (names, expected) = HindiReferences(dir);
        var clips = HindiClips(Path.Combine(dir, "hindi-dev.tar.gz"), names);
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        Host Open() => new(new LocalStore(folder), models, input, engine, input, new Immediate());

        async Task<(int Loops, int Total, int Reviewed)> Score(Host host, int n, int start = 0)
        {
            Check(host.Current.Options.Language == "Hindi" && host.Current.Options.Model == Models.Hindi.Name &&
                  host.Current.Options.Performance == "Balanced", "Hindi settings reach host");
            int count = 0, total = 0, reviewed = 0, loops = 0, missing = 0;
            for (int i = start; i < start + n; i++)
            {
                input.Playback = clips[i];
                bool normal = SpeechSignal.Audible(clips[i]);
                bool recoverable = !normal && SpeechSignal.CanRecoverQuiet(clips[i]);
                float clipPeak = clips[i].Select(v => Math.Abs(v)).DefaultIfEmpty().Max();
                Console.WriteLine($"LEVEL clip {i+1} samples {clips[i].Length} peak {clipPeak:F6} audible {normal} recoverable {recoverable}");
                await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                var watch = Stopwatch.StartNew();
                await host.RunAsync(new(Request.Stop), default);
                watch.Stop();
                var session = host.Activity;
                bool rejected = session.Phase == Phase.Error &&
                    (session.Notice.StartsWith("Too little sound", StringComparison.Ordinal) ||
                     session.Notice.StartsWith("No Hindi words", StringComparison.Ordinal));
                if (session.Phase != Phase.Completed)
                    Console.WriteLine($"OUTCOME clip {i+1} phase {session.Phase} reason {session.Notice}");
                Check(session.Phase == Phase.Completed || rejected, $"Hindi sample {i+1} finished without a runtime error");
                if (rejected) missing++;
                var text = rejected ? "" : session.Text.Normalize();
                var edits = WordEdits(expected[i], text);
                int length = Words(expected[i]).Length;
                if (RepeatedSpan(text)) loops++;
                count += length;
                total += edits;
                bool flagged = !rejected && session.Notice.Length != 0;
                if (recoverable && !rejected) Check(flagged, "recovered speech never skips review");
                if (flagged) reviewed++;
                Console.WriteLine($"BENCH Hindi Base clip {i + 1} edits {edits}/{length}, {watch.ElapsedMilliseconds} ms, review {flagged}");
                Check(input.LastAudio!.All(v => v == 0) && host.Current.History.Count == 0 && input.Inserted == 0, "Hindi sample private");
                if (rejected) Check(edits == length, "missing Hindi output counts as deletions");
                else Check(text.Any(c => c >= '\u0900' && c <= '\u097f'), "Devanagari output");
            }
            Console.WriteLine($"TOTAL Hindi Base clips {start+1}-{start+n} edits {total}/{count}, loops {loops}, review {reviewed}, missing {missing}.");
            Check(start == 0 ? missing == 0 : missing <= 1, "all original clips and at least seven additional clips decoded");
            return (loops, total, reviewed);
        }

        try
        {
            using (var host = Open())
            {
                await host.InitializeAsync(default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English", Performance = "Balanced" }), default);
                Check(!host.Current.Models.Any(m => m.Name == Models.Hindi.Name), "specialist hidden in English");
                await host.RunAsync(new(Request.Download, Models.Tiny.Name), default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hindi" }), default);
                Check(host.Current.Options.Model == Models.Tiny.Name &&
                      host.Current.Models.Any(m => m.Name == Models.Hindi.Name && !m.Installed), "no silent download");
                await host.RunAsync(new(Request.Download, Models.Hindi.Name), default);
                network.Offline = true;
                Check(host.Current.Options.Model == Models.Hindi.Name && models.Exists(Models.Hindi), "verified Hindi download");
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English" }), default);
                Check(host.Current.Options.Model == Models.Tiny.Name, "previous English selection restored");
            }

            using var reopened = Open();
            await reopened.InitializeAsync(default);
            async Task Language(string language)
            {
                await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Language = language }), default);
            }
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Hindi.Name, "Hindi selection survives restart");
            Check(reopened.Current.Models.Single(m => m.Name == Models.Hindi.Name).Status.Contains("Active"),
                "active Hindi model is visible");
            var specialist = await Score(reopened, HindiFiles.Length);
            var extra = await Score(reopened, clips.Count - HindiFiles.Length, HindiFiles.Length);
            // A lower-level version of a public clip exercises the same gain
            // control as microphone input. The original waveform stays intact.
            float peak = clips[2].Max(v => Math.Abs(v));
            var quiet = clips[2].Select(v => v * .06f / Math.Max(.001f, peak)).ToArray();
            try
            {
                input.Playback = quiet;
                await reopened.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                await reopened.RunAsync(new(Request.Stop), default);
                Check(reopened.Activity.Phase == Phase.Completed && input.LastAudio!.All(v => v == 0),
                    "quiet Hindi playback completed and cleared");
                Console.WriteLine($"QUIET Hindi Base edits {WordEdits(expected[2], reopened.Activity.Text.Normalize())}/{Words(expected[2]).Length}");
            }
            finally { input.Playback = null; Array.Clear(quiet); }
            await Language("Hinglish");
            Check(reopened.Current.Options.Model == Models.Tiny.Name && !engine.HasIdleModel, "Hinglish stays multilingual");
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Hindi.Name, "return to Hindi");
            await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Model = Models.Tiny.Name }), default);
            var old = await Baseline((await models.ResolveAsync(Models.Hindi.Name, default))!, clips, expected);
            Console.WriteLine($"PAIRED additional Hindi edits before {old} after {extra.Total}");
            await Language("English");
            await Language("Hindi");
            Check(reopened.Current.Options.Model == Models.Tiny.Name, "explicit deselection remembered");
            Check(specialist.Total <= 47 && specialist.Loops == 0, "no regression on the ten comparison clips");
            Check(specialist.Reviewed > 0 && specialist.Reviewed < HindiFiles.Length, "review only uncertain Hindi results");
            Check(network.Blocked == 0, "no model service requests after install");
            await reopened.RunAsync(new(Request.ClearLocal), default);
            Check(!engine.HasIdleModel && !models.Exists(Models.Hindi) && !models.Exists(Models.Tiny), "reset removes both models");
            Check(!reopened.Current.Models.Any(m => m.Name == Models.Hindi.Name) && reopened.NeedsSetup, "reset restores setup");
            Console.WriteLine($"Offline Hindi model service requests {network.Blocked}.");
        }
        finally
        {
            models.RemoveInstalled();
            foreach (var clip in clips) Array.Clear(clip);
        }
    }
}
