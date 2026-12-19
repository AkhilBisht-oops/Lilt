using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    // Only score the public whisper.cpp sample. No user audio, system input or clipboard access.
    const string PublicSample = "59dfb9a4acb36fe2a2affc14bacbee2920ff435cb13cc314a08c13f66ba7860e";
    const string Reference = "And so my fellow Americans ask not what your country can do for you ask what you can do for your country";

    static float[] ReadSample(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length != 352078 || Convert.ToHexStringLower(SHA256.HashData(input)) != PublicSample)
            throw new InvalidDataException("Use the original whisper.cpp samples/jfk.wav.");
        input.Position = 12;
        using var reader = new BinaryReader(input);
        bool pcm = false;
        while (input.Position + 8 <= input.Length)
        {
            uint chunk = reader.ReadUInt32();
            int length = reader.ReadInt32();
            if (length < 0 || length > input.Length - input.Position) break;
            long next = input.Position + length + (length & 1);
            if (chunk == 0x20746D66 && length >= 16) // fmt
            {
                pcm = reader.ReadInt16() == 1 && reader.ReadInt16() == 1 && reader.ReadInt32() == 16000;
                input.Position += 6;
                pcm &= reader.ReadInt16() == 16;
            }
            if (chunk == 0x61746164 && pcm) // data
            {
                var samples = new float[length / 2];
                Pcm.Decode(reader.ReadBytes(length), samples);
                return samples;
            }
            input.Position = next;
        }
        throw new InvalidDataException("Expected mono 16 kHz PCM.");
    }

    static string[] Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{M}\p{N}]+")
        .Select(m => m.Value).ToArray();

    static int WordEdits(string expected, string actual, Func<string, string, bool>? equivalent = null)
    {
        var a = Words(expected);
        var row = Enumerable.Range(0, a.Length + 1).ToArray();
        foreach (var word in Words(actual))
        {
            int previous = row[0]++;
            for (int i = 1; i <= a.Length; i++)
            {
                int prior = row[i];
                row[i] = (a[i-1] == word || equivalent?.Invoke(a[i-1], word) == true)
                    ? previous : 1 + Math.Min(previous, Math.Min(row[i-1], prior));
                previous = prior;
            }
        }
        return row[^1];
    }

    static async Task SpeechSample(string folder, string wave, string? localModel)
    {
        Check(WindowsSpeech.Compiled, "native speech included");
        var input = new Fixture { Playback = ReadSample(wave) };
        var speech = new WindowsSpeech();
        var network = new ModelTraffic { Offline = localModel != null };
        using var http = new HttpClient(network);
        using var models = new Models(folder, http);
        using var host = new Host(new LocalStore(folder), models, input, speech, input, new Immediate());
        var probe = new ShortcutProbe();
        host.Shortcut = probe;
        await host.InitializeAsync(default);
        try
        {
            if (localModel == null) await host.RunAsync(new(Request.Download, Models.Tiny.Name), default);
            else await host.RunAsync(new(Request.ImportModel, new Shell.Transfer(localModel, false, [])), default);
            network.Offline = true;
            Check(host.Current.Models.Single(m => m.Name == Models.Tiny.Name).Installed && host.Current.Availability == "Ready offline", "verified model in UI");
            var modelPath = Path.Combine(folder, Models.Tiny.File);
            await Reject<IOException>(() =>
            {
                using var handle = File.Open(modelPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                return Task.CompletedTask;
            }, "verified model protected from concurrent writes");
            await Reject<OperationCanceledException>(() => models.ResolveAsync(Models.Tiny.Name, new(true)), "cancelled cached resolution");
            Console.WriteLine($"Public JFK sample {input.Playback.Length / 16000d:F2}s. No microphone opened.");
            try { Console.WriteLine($"Windows inputs detected: {speech.Enumerate().Count}."); }
            catch (System.Runtime.InteropServices.COMException)
            {
                Console.WriteLine("Audio endpoint enumeration unavailable. Running the playback checks.");
            }
            using var process = Process.GetCurrentProcess();
            foreach (var run in new[] { "setup", "review", "repeat", "quiet" })
            {
                bool setup = run == "setup";
                if (run == "quiet")
                {
                    // Replay the same words at a fraction of normal amplitude.
                    input.Playback = Quiet(ReadSample(wave));
                    await host.RunAsync(new(Request.Apply, host.Current.Options with { Performance = "Accuracy" }), default);
                }
                if (run == "review")
                {
                    await host.RunAsync(new(Request.Finish, host.Current.Options), default);
                    Check(!host.NeedsSetup && probe.Registrations == 1, "shortcut registered after setup");
                    input.SameFocus = false;
                }
                var timer = Stopwatch.StartNew();
                if (setup) await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                else await host.OnShortcutAsync();
                var start = timer.Elapsed;
                Check(host.Activity.Recording, "recording started");
                input.Meter!(run == "quiet" ? .006 : .1);
                Check(host.Activity.Phase == Phase.SpeechDetected, "meter reached UI");
                var cpu = process.TotalProcessorTime;
                timer.Restart();
                if (setup) await host.RunAsync(new(Request.Stop), default);
                else await host.OnShortcutAsync();
                timer.Stop();
                process.Refresh();
                cpu = process.TotalProcessorTime - cpu;
                Check(setup ? host.Activity.Phase == Phase.Completed : host.Activity.NeedsReview, "transcription routed to " + run);
                int errors = WordEdits(Reference, host.Activity.Text), count = Words(Reference).Length;
                Console.WriteLine($"{run}: start {start.TotalMilliseconds:F0} ms, stop to result {timer.Elapsed.TotalMilliseconds:F0} ms, " +
                    $"process CPU {cpu.TotalMilliseconds:F0} ms, peak working set {process.PeakWorkingSet64 / 1048576d:F1} MiB, " +
                    $"word edits {errors}/{count} ({(double)errors/count:P1}).");
                Check(errors <= 5 && Words(host.Activity.Text).Contains("country"), "public JFK audio recognized");
                Check(input.LastAudio!.All(v => v == 0), "playback buffer wiped");
                Check(speech.HasIdleModel && speech.ModelLoadCount == 1, "Tiny reused across setup, shortcut, and performance preference");
                Check(input.Inserted == 0 && host.Current.History.Count == 0 && host.Current.Sessions == "0", "no unintended delivery");
                if (!setup) await host.RunAsync(new(Request.Cancel), default);
            }
            await Reject<OperationCanceledException>(() => speech.RecognizeAsync(input.Playback!, modelPath, "English", "Accuracy", new(true)), "cancel before acquiring model");
            Check(speech.HasIdleModel && speech.ModelLoadCount == 1, "cancelled request left idle model intact");
            await host.RunAsync(new(Request.Pause), default);
            Check(!speech.HasIdleModel && host.Activity.Paused, "pause releases native weights");
            await host.RunAsync(new(Request.Pause), default);
            await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
            var stopping = host.RunAsync(new(Request.Stop), default);
            await host.RunAsync(new(Request.Cancel), default);
            await stopping;
            Check(host.Activity.Phase == Phase.Cancelled && input.LastAudio!.All(v => v == 0) &&
                input.Inserted == 0 && !speech.HasIdleModel, "cancelled decode cannot return stale data or reload the cache");
            int loads = speech.ModelLoadCount;
            await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
            await host.RunAsync(new(Request.Stop), default);
            Check(speech.HasIdleModel && speech.ModelLoadCount == loads + 1 && WordEdits(Reference, host.Activity.Text) <= 5,
                "resume after cancelled decode loads exactly once");
            await host.RunAsync(new(Request.ImportModel, new Shell.Transfer(modelPath, false, [])), default);
            Check(!speech.HasIdleModel, "reinstall drops the idle model");
            await models.InstallAsync(Models.Tiny.Name, modelPath, new ProgressSink(), default);
            Check(await models.ResolveAsync(Models.Tiny.Name, default) == modelPath, "re-import installed file");
            if (localModel != null) await models.InstallAsync(Models.Tiny.Name, localModel, new ProgressSink(), default);
            Check(await models.ResolveAsync(Models.Tiny.Name, default) == modelPath, "reinstall releases and renews verification");
            Check(network.Blocked == 0, "Tiny needs no model service after installation");
            Console.WriteLine($"Offline Tiny model service requests {network.Blocked}.");
            models.RemoveInstalled();
            Check(!File.Exists(modelPath) && await models.ResolveAsync(Models.Tiny.Name, default) == null, "reset releases model lock");
            await File.WriteAllBytesAsync(modelPath, [0, 1, 2, 3]);
            Check(await models.ResolveAsync(Models.Tiny.Name, default) == null, "corrupt replacement rejected");
        }
        finally { models.RemoveInstalled(); }
    }
}
