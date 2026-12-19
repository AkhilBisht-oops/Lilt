using System.Diagnostics;
using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Contracts;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    static async Task RecognitionTests()
    {
        LanguageTests();
        var gate = new SilenceGate();
        for (int i = 0; i < 4; i++) gate.Observe(.07, TimeSpan.FromMilliseconds(40 * i), true);
        for (int i = 1; i <= 10; i++)
            Check(!gate.Observe(.004, TimeSpan.FromMilliseconds(400 * i), true), "quiet words extend recording");
        Check(!gate.Observe(0, TimeSpan.FromSeconds(6.2), true), "pause after a quiet word");
        Check(gate.Observe(0, TimeSpan.FromSeconds(7), true), "eventual automatic stop");
        Check(!gate.Observe(0, TimeSpan.FromSeconds(119), false) &&
              gate.Observe(0, TimeSpan.FromSeconds(120), false), "manual mode retains time limit");
        var clicks = new SilenceGate();
        for (int i = 1; i <= 3; i++) clicks.Observe(.1, TimeSpan.FromSeconds(i), true);
        Check(!clicks.HeardSpeech, "separated clicks do not arm pause detection");
        float[] loud = [-.95f, .2f, 0, .03f];
        SpeechSignal.BoostQuiet(loud);
        Check(loud.SequenceEqual(new float[] { -.95f, .2f, 0, .03f }), "loud audio unchanged");
        float[] normal = [.15f, -.25f];
        SpeechSignal.BoostQuiet(normal);
        Check(Math.Abs(normal[1] + .35f) < .00001 && Math.Abs(normal[0] - .21f) < .00001, "one bounded gain");
        Check(Formatting.Transform("dictation and equation", Config) == "dictation and equation.", "distinct real words");

        var f = new Fixture { Playback = new float[16000] };
        using var svc = new Dictation(f, f, f, f, _ => throw new InvalidOperationException(), new Immediate());
        Task Start() => svc.StartAsync(Config with { DetectSilence = true }, Destination.Setup, null, default);
        f.Playback[600] = 1;
        await Start();
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Error && f.Recognitions == 0, "click cannot trigger text");
        f.Playback = [];
        await Start();
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.NoInput && f.Recognitions == 0, "empty stream distinguished from quiet audio");
        f.Playback = Enumerable.Range(0, 5600).Select(i => (float)(.008 * Math.Sin(i * .1))).ToArray();
        await Start();
        f.Meter!(.006);
        Check(svc.Current.Stage == Stage.Speech && svc.Current.Level > .2, "headset level visible during dictation");
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Completed && f.Recognitions == 1 && f.Peak > .06 && f.Peak < .065, "quiet audio boosted before decoding");
        Check(f.LastAudio!.All(v => v == 0), "boosted audio erased");

        var faint = new float[16000];
        for (int i = 3200; i < 9600; i++) faint[i] = (float)(.001 * Math.Sin(i * .1));
        Check(!SpeechSignal.Audible(faint) && SpeechSignal.CanRecoverQuiet(faint), "quiet variable signal can be reviewed");
        Check(!SpeechSignal.CanRecoverQuiet(new float[16000]), "no recovery for silence");
        Check(!SpeechSignal.CanRecoverQuiet(Enumerable.Repeat(.0007f, 16000).ToArray()), "steady low noise is rejected");
        var sparse = new float[16000];
        for (int i = 0; i < sparse.Length; i += 960) sparse[i] = .02f;
        Check(!SpeechSignal.CanRecoverQuiet(sparse), "isolated clicks cannot activate recovery");
        f.Playback = faint;
        await Start();
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Error && f.Recognitions == 1, "other languages keep the normal signal floor");
        await svc.StartAsync(Config with { Language = "Hindi" }, Destination.External, f.Capture(), default);
        await svc.StopAsync(default);
        Check(f.Recognitions == 2 && f.Peak > .015 && f.Peak <= .0161 && f.Inserted == 0
            && svc.Current.Stage == Stage.Review && svc.Current.Notice.Contains("very quiet"),
            "faint Hindi can never insert automatically");
        Check(f.LastAudio!.All(v => v == 0), "recovered audio cleared");
        svc.Cancel();
        await svc.StartAsync(Config with { Language = "Hinglish" }, Destination.External, f.Capture(), default);
        await svc.StopAsync(default);
        Check(f.Recognitions == 3 && f.Inserted == 0 && svc.Current.Stage == Stage.Review &&
              svc.Current.Notice.Contains("very quiet") && f.LastAudio!.All(v => v == 0),
            "quiet Hinglish stays private and requires review");
        svc.Cancel();
    }

    static float[] Quiet(float[] clip)
    {
        float peak = clip.Max(v => Math.Abs(v));
        if (peak <= 0) throw new InvalidDataException("Empty speech fixture.");
        for (int i = 0; i < clip.Length; i++) clip[i] *= .06f / peak;
        return clip;
    }

    // The private Windows check supplies a public sample and optional 16 kHz mono
    // PCM generated by Windows speech synthesis. No device is opened.
    static async Task AccuracySample(string folder, string wave, string fixtures)
    {
        var input = new Fixture();
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(4) };
        using var models = new Models(folder, http);
        var engine = new WindowsSpeech();
        using var host = new Host(new LocalStore(folder), models, input, engine, input, new Immediate());
        await host.InitializeAsync(default);
        try
        {
            await host.RunAsync(new(Request.Download, Models.Small.Name), default);
            network.Offline = true;
            Check(host.Current.Options.Model == Models.Small.Name &&
                host.Current.Models.Single(m => m.Name == Models.Small.Name).Installed, "Small verified and active");
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Performance = "Accuracy", Language = "English" }), default);
            async Task Score(float[] clip, string expected, string keyword, int budget)
            {
                input.Playback = Quiet(clip);
                await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                bool warm = engine.HasIdleModel;
                int before = engine.ModelLoadCount;
                var timer = Stopwatch.StartNew();
                await host.RunAsync(new(Request.Stop), default);
                timer.Stop();
                Check(engine.HasIdleModel && engine.ModelLoadCount == before + (warm ? 0 : 1), "Small model load count");
                Console.WriteLine($"Small / {host.Current.Options.Performance} / {keyword} / {(warm ? "warm" : "cold")} / stop to result {timer.Elapsed.TotalMilliseconds:F0} ms.");
                Check(host.Activity.Phase == Phase.Completed, "Small sample completed");
                var actual = host.Activity.Text;
                int edits = WordEdits(expected, actual);
                bool found = Words(actual).Contains(keyword);
                Console.WriteLine($"Small / low level / {keyword}: edits {edits}/{Words(expected).Length}, keyword {found}.");
                Check(found && edits <= budget, "quiet speech recognized including " + keyword);
                Check(input.LastAudio!.All(x => x == 0) && input.Inserted == 0 && host.Current.History.Count == 0, "sample private");
            }
            await Score(ReadSample(wave), Reference, "country", 4);
            await Score(ReadSample(wave), Reference, "country", 4);
            Check(engine.ModelLoadCount == 1, "consecutive Small requests share one model");
            foreach (var (word, phrase) in new[] {
                ("dictation", "Please start dictation and type the next sentence"),
                ("equation", "Please solve this equation and check the answer") })
            {
                string path = Path.Combine(fixtures, word + ".pcm");
                if (!File.Exists(path))
                {
                    Console.WriteLine($"Skipped synthesized {word}, no Windows voice available.");
                    continue;
                }
                byte[] bytes = await File.ReadAllBytesAsync(path);
                float[] clip = new float[bytes.Length / 2];
                Pcm.Decode(bytes, clip);
                if (word == "dictation")
                {
                    engine.ReleaseModel();
                    await Score(clip, phrase, word, 2);
                }
                await Score(clip, phrase, word, 2);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Performance = "Balanced" }), default);
                await Score(clip, phrase, word, 2);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Performance = "Accuracy" }), default);
            }
            await MultilingualSamples(host, input, fixtures, network, engine);
            Check(network.Blocked == 0, "installed models work without model service");
            Console.WriteLine($"Offline Small and Turbo model service requests {network.Blocked}.");
            await host.RunAsync(new(Request.ClearLocal), default);
            Check(!engine.HasIdleModel && !models.Exists(Models.Small) && !models.Exists(Models.Turbo) && !models.Exists(Models.Tiny), "reset drops all installed models and the idle factory");
        }
        finally { models.RemoveInstalled(); }
    }
}
