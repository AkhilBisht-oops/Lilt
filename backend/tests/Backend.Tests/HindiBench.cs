using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    static readonly string[] HindiFiles = [
        "17521463387957509552.wav", "9606246439179103203.wav",
        "14584887621258891555.wav", "12888270866141269240.wav",
        "2639257374884274256.wav", "1826521854378082525.wav"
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
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(75) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        var engine = new WindowsSpeech();
        async Task Measure(ModelSpec spec, string repo, string mode)
        {
            var path = Path.Combine(folder, spec.File);
            try
            {
                if (!File.Exists(path))
                {
                    using var stream = await http.GetStreamAsync("https://huggingface.co/" + repo + "/resolve/main/" + spec.File, token);
                    await Models.WriteVerifiedAsync(stream, path, spec, new ProgressSink(), token);
                }
                int total = 0, count = 0, original = 0, loops = 0;
                var timer = Stopwatch.StartNew();
                for (int i = 0; i < clips.Count; i++)
                {
                    var samples = clips[i].ToArray();
                    try
                    {
                        SpeechSignal.BoostQuiet(samples);
                        var start = timer.ElapsedMilliseconds;
                        var result = await engine.RecognizeAsync(samples, path, "Hindi", mode, token);
                        var text = Formatting.Transform(result, Config with { Language = "Hindi" });
                        var edits = WordEdits(expected[i], text.Normalize());
                        var length = Words(expected[i]).Length;
                        total += edits;
                        count += length;
                        if (i < 2) original += edits;
                        if (RepeatedSpan(text)) loops++;
                        Console.WriteLine($"BENCH {spec.Name} {mode} clip {i + 1} edits {edits}/{length} {timer.ElapsedMilliseconds - start} ms");
                    }
                    finally { Array.Clear(samples); }
                }
                Console.WriteLine($"TOTAL {spec.Name} {mode} original {original}/20, all {total}/{count}, loops {loops}, {timer.ElapsedMilliseconds} ms.");
                if (spec == Models.Small)
                    Check(original <= 13 && loops == 0, "Small Hindi repetition regression");
            }
            finally { engine.ReleaseModel(); }
        }
        // Candidates are test-only. Verify their published SHA-256 before
        // loading any weights. Neither file ships with the Windows app.
        var candidates = new[] {
            (new ModelSpec("Collabora", "ggml-whisper-base-hindi-q8_0.bin",
                "9b33b6720f0a5ee7e979ecc63765e995ef932d9c24d259639aca32b7f005d955", 81768602, "81.8 MB"),
                "winshades/whisper-base-hindi-ggml"),
            (new ModelSpec("HindiSmall", "ggml-hindi-small-q5_1.bin",
                "6813fed7ffa6c3fa14490c1f1788d2d8b6e3b7badf59a2f75fb4c5c21cf00f3f", 190085487, "190 MB"),
                "alexthe4566/indic-whisper-ggml")
        };
        try
        {
            int available = 0;
            foreach (var (spec, repo) in candidates)
            {
                try
                {
                    await Measure(spec, repo, "Accuracy");
                    await Measure(spec, repo, "Balanced");
                    available++;
                }
                catch (Exception e) when (e is HttpRequestException or InvalidDataException)
                {
                    Console.WriteLine($"Unavailable {spec.Name}: {e.Message}");
                }
            }
            await Measure(Models.Small, "ggerganov/whisper.cpp", "Balanced");
            Check(available > 0, "at least one verified Hindi specialist benchmarked");
        }
        finally
        {
            foreach (var (spec, _) in candidates) File.Delete(Path.Combine(folder, spec.File));
            File.Delete(Path.Combine(folder, Models.Small.File));
        }
    }
}
