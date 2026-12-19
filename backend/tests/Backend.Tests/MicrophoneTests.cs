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
    sealed class Headset : IAudioDeviceService
    {
        public InputDevice[] Inputs = [new("laptop", "Built-in"), new("buds", "Headset")];
        public List<string> Opened = [];
        public int Failures, Disposals;
        public bool Denied;
        public Action<double>? Meter;
        public Action? Disconnect;
        public float[] Frames = [];

        public IReadOnlyList<InputDevice> Enumerate() => Inputs;
        public IRecording Open(string id)
        {
            Opened.Add(id);
            if (Denied) throw new UnauthorizedAccessException();
            if (Failures > 0) { Failures--; throw new IOException("Device changing profiles"); }
            return new Stream(this);
        }

        sealed class Stream(Headset mic) : IRecording
        {
            public void Start(Action<double> level, Action lost) { mic.Meter = level; mic.Disconnect = lost; }
            public Task<float[]> StopAsync(CancellationToken ct) => Task.FromResult(mic.Frames);
            public void Dispose() => mic.Disposals++;
        }
    }

    static async Task MicrophoneTests(string folder)
    {
        if (!WindowsSpeech.Compiled) return;
        var mic = new Headset();
        var other = new Fixture();
        using var http = new HttpClient();
        using var models = new Models(folder, http);
        using var host = new Host(new LocalStore(folder), models, mic, other, other, new Immediate());
        Task<string> Test() => host.RunAsync(new(Request.TestInput, "Headset"), default);
        var original = mic.Inputs;
        mic.Inputs = [original[0], new("different", "Headset")];
        await Test();
        Check(mic.Opened.Count == 0 && host.Activity.Phase == Phase.MicrophoneUnavailable, "stale device label cannot redirect capture");
        mic.Inputs = original;
        host.RefreshAvailability();

        mic.Denied = true;
        var denied = await Test();
        Check(mic.Opened.Count == 1 && denied.Contains("access") && !host.Active, "permission denial is not retried");
        mic.Denied = false;
        var dropped = Test();
        mic.Disconnect!();
        Check((await dropped).Contains("disconnected") && !host.Active, "disconnect is distinct from user cancellation");
        Check(mic.Disposals == 1, "disconnected recording released");
        var late = mic.Meter!;
        var cancelled = Test();
        await host.RunAsync(new(Request.Cancel), default);
        await Reject<OperationCanceledException>(() => cancelled, "cancel during headset startup");
        late(.9);
        Check(mic.Disposals == 2 && host.Activity.Phase == Phase.Cancelled, "late callback ignored after cancellation");

        mic.Failures = 1;
        mic.Opened.Clear();
        mic.Frames = Enumerable.Repeat(.006f, 3200).ToArray();
        var slow = Test();
        await Task.Delay(2900);
        Check(!slow.IsCompleted, "test survives the original 2.6 second startup limit");
        Check(mic.Opened.SequenceEqual(new[] { "buds", "buds" }), "transient failure retries only the selected endpoint");
        mic.Meter!(.006);
        Check(host.Activity.Phase == Phase.Listening && host.Activity.Level > .2, "quiet input visible on meter");
        Check((await slow).Contains("Sound detected") && host.Activity.Phase == Phase.Completed, "late headset signal detected");
        Check(mic.Frames.All(x => x == 0), "test audio erased");

        mic.Frames = new float[16000];
        mic.Frames[0] = 1;
        var transient = Test();
        mic.Meter!(.1);
        Check((await transient).Contains("No sound") && mic.Frames[0] == 0, "a startup pop cannot pass the test");
        mic.Frames = new float[16000];
        var muted = Test();
        mic.Meter!(0);
        Check((await muted).Contains("mute"), "silent audio gets volume guidance");
        mic.Frames = [];
        Check((await Test()).Contains("No audio arrived"), "missing packets get reconnect guidance");
        Check(!host.Active && host.Current.History.Count == 0 && other.Inserted == 0, "test stays private and idle");
    }
}
