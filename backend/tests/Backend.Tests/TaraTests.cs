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
        Check(new Profile().Put(new Entry("", "Word", "foo", "Foo", Models.Roman, true)).Entries.Single().Language == "Hinglish",
            "Roman and mixed-script entries use the same dictionary");
        var input = new Fixture { ResolvedPath = Models.Tara.File, Model = false };
        using (var take = new Dictation(input, input, input, input, _ => { }, new Immediate()))
        {
            var options = Config with { Model = Models.Tara.Name, Language = "Hinglish" };
            Task Begin() => take.StartAsync(options, Voice.Contracts.Destination.Setup, null, default);
            await Begin();
            Check(input.Prepared == null && input.Meter == null, "missing model never starts capture or preparation");
            input.Model = true;
            await Begin();
            Check(input.Prepared == Models.Tara.File && input.Recognitions == 0 &&
                !input.PreparationToken.IsCancellationRequested, "Tara prepares after opening input without decoding");
            take.Cancel();
            Check(input.PreparationToken.IsCancellationRequested, "cancel unused Tara preparation");
            input.Silent = true;
            await Begin();
            await take.StopAsync(default);
            Check(input.PreparationToken.IsCancellationRequested && input.Recognitions == 0,
                "silence releases preparation without recognition");
            input.ResolvedPath = Models.Hinglish.File;
            input.Prepared = null;
            await Begin();
            Check(input.Prepared == null && take.Current.Stage == Voice.Contracts.Stage.Listening,
                "other models keep their own startup path");
            take.Cancel();
        }
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "MissingTara", "Models"), http);
        Check(!models.TaraReady && await models.ResolveAsync(Models.Tara.Name, default) == null, "runtime absent");
        await Reject<InvalidOperationException>(() => models.InstallAsync(Models.Tara.Name, null, new ProgressSink(), default),
            "no download until runtime installed");
    }

    // The supplied installation is read-only. The settings and all transcripts
    // are isolated in a new temporary profile. Only public test data is used.
    static async Task TaraBench(string folder, string root, string dir, bool mixedOnly = false)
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
        // Route every sample through the same host. Loading the first one
        // directly would leave the active model set to Tiny and then evict
        // Tara on the first real settings change.
        int graphUses = 0;
        var clock = Stopwatch.StartNew();
        if (!mixedOnly)
        {
            var english = ReadSample(Path.Combine(dir, "jfk.wav"));
            try
            {
                var en = await Listen(english, "English");
                int errors = WordEdits(Reference, en);
                Console.WriteLine($"TARA English edits {errors}/{Words(Reference).Length} device {engine.TaraDevice} cold {clock.ElapsedMilliseconds} ms");
                Check(errors < 8, "public English phrase");
                input.Playback = english;
                await host.RunAsync(new(Request.Start, CaptureTarget.AssistantPrompt), default);
                await host.RunAsync(new(Request.Stop), default);
                input.Playback = null;
                Check(host.Activity.Target == CaptureTarget.AssistantPrompt && host.Activity.Text == en &&
                    host.Current.PendingApprovalId == null && host.Current.Conversation == "" &&
                    input.Inserted == 0 && host.Current.History.Count == 0, "Tara dictates instruction without submitting it");
                await host.RunAsync(new(Request.CancelTask), default);
                Check(host.Activity.Text == "", "discard completed assistant speech");
                var verbatim = await Listen(english, "English", writing: "Verbatim");
                Check(verbatim == en, "verbatim equals the unformatted model response");
                var smart = await Listen(english, "English", writing: "Intelligent");
                Check(smart == Formatting.Transform(verbatim, Config with { WritingMode = "Intelligent", Rules = [] }),
                    "real Tara through intelligent host configuration");
            }
            finally { Array.Clear(english); }
        }

        async Task<string> Listen(float[] samples, string language, string mode = "Balanced", string writing = "Standard")
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Tara.Name,
                Language = language, Performance = mode, Punctuation = writing != "Standard", Format = writing != "Standard", WritingMode = writing }), default);
            Check(host.Current.Options.Model == Models.Tara.Name && host.Current.Options.Language == language, "Tara stays selected");
            input.Playback = samples;
            try
            {
                await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                await host.RunAsync(new(Request.Stop), default);
                Check(host.Activity.Phase == Phase.Completed && host.Activity.Text.Length > 0, "Tara produced setup text for " + language);
                Check(input.LastAudio!.All(v => v == 0) && input.Inserted == 0 && host.Current.History.Count == 0, "Tara sample discarded");
                if (mode == "Accuracy" || engine.TaraDevice == "cpu")
                    Check(!engine.TaraGraph, "original decoder on CPU or Accuracy");
                if (engine.TaraGraph) graphUses++;
                return host.Activity.Text;
            }
            finally { input.Playback = null; }
        }

        if (!mixedOnly && File.Exists(Path.Combine(dir, "hindi-dev.tar.gz")))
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
        if (mixedOnly)
        {
            // Two full, independent passes through real host sessions. The
            // 12-minute CPU job cannot fit the full GPU-oriented benchmark.
            foreach (int index in new[] { 4, 1 })
            {
                var (clip, reference) = ReadHiacc(dir, index);
                var live = LiveAudio(clip);
                try
                {
                    var language = index == 4 ? "Hinglish" : Models.Roman;
                    var then = clock.ElapsedMilliseconds;
                    var text = await Listen(live, language);
                    var ms = clock.ElapsedMilliseconds - then;
                    int score = MixedEdits(reference, text), count = Words(reference).Length;
                    Console.WriteLine($"TARA {language} clip {index} edits {score}/{count} device {engine.TaraDevice} {ms} ms");
                    Check(score < count && text.Any(char.IsAsciiLetter), "reference words retained in mixed speech");
                    if (language == Models.Roman)
                        Check(!text.Any(c => c >= '\u0905' && c <= '\u0939'), "Roman output in app");
                    else Check(text.Any(c => c >= '\u0905' && c <= '\u0939'), "mixed-script output in app");
                }
                finally { Array.Clear(clip); Array.Clear(live); }
            }
            Check(engine.ModelLoadCount == 1 && engine.ProbeLoads == 0 && network.Blocked == 0, "worker reused offline");
            engine.ReleaseModel();
            Check(!engine.HasIdleModel, "Tara released after mixed check");
            return;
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
                Console.WriteLine($"TARA clip {i} mixed {score}/{count} roman {latin} {ms} ms");
                if (clips == 0)
                {
                    string rendered = await Listen(live, Models.Roman, "Accuracy");
                    Check(rendered.Any(char.IsAsciiLetter) && !rendered.Any(c => c >= '\u0905' && c <= '\u0939'),
                        "Roman output through the application");
                }
                words += count; edits += score; roman += latin; clips++; elapsed += ms;
                if (score == 0) exact++;
            }
            finally { Array.Clear(clip); Array.Clear(live); }
        }
        Console.WriteLine($"TARA total {clips} clips {words} words mixed {edits} roman {roman} exact {exact} warm {elapsed} ms");
        Console.WriteLine($"TARA model loads {engine.ModelLoadCount} probes {engine.ProbeLoads} model requests {network.Blocked}");
        Console.WriteLine($"TARA accelerated requests {graphUses}");
        Check(edits < words, "Tara retained words in the mixed-speech set");
        Check(engine.ModelLoadCount == 1, "one local Tara process across languages");
        Check(engine.ProbeLoads == 0 && network.Blocked == 0, "Tara works offline without a language probe");
        engine.ReleaseModel();
        Check(!engine.HasIdleModel, "Tara closed");

        // A new take starts the worker before Stop. Cancel while it is still
        // loading to exercise the unused-worker path without sending audio.
        await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
        var wait = Stopwatch.StartNew();
        while (!engine.HasIdleModel && wait.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
        Check(engine.HasIdleModel, "worker starts during capture");
        await host.RunAsync(new(Request.Cancel), default);
        while (engine.HasIdleModel && wait.Elapsed < TimeSpan.FromSeconds(6)) await Task.Delay(20);
        Check(!engine.HasIdleModel, "cancelling capture stops unused worker");
    }
}
