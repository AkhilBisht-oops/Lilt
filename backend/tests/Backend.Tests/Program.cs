using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using DesktopUI;
using Voice.App;
using Voice.Contracts;
using Voice.Core;
using Voice.Speech;
using RunOptions = Voice.Contracts.Options;

namespace Backend.Tests;

static class Program
{
    static int checks;
    static void Check(bool pass, string name)
    {
        if (!pass) throw new InvalidOperationException("Failed: " + name);
        checks++;
    }
    static async Task Reject<T>(Func<Task> op, string name) where T : Exception
    {
        try { await op(); } catch (T) { Check(true, name); return; }
        throw new InvalidOperationException("Should reject " + name);
    }
    sealed class Immediate : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }
    sealed class ShortcutProbe : IShortcutRegistration
    {
        public int Registrations, Clears;
        public bool Hold => false;
        public bool Set(string shortcut, bool hold) { Registrations++; return true; }
        public void Clear() => Clears++;
    }
    sealed class ProgressSink : IProgress<int>
    {
        public int Value;
        public void Report(int i) => Value = i;
    }
    sealed class Fixture : IAudioDeviceService, ISpeechService, ISpeechModelService, ITextInsertion
    {
        public bool Model = true, SameFocus = true, Silent;
        public Action<double>? Meter;
        public Action? Disconnect;
        public int Inserted, Disposed;
        public float[]? LastAudio;
        public TaskCompletionSource<string>? Pending;
        public IReadOnlyList<InputDevice> Enumerate() => [new("id", "Fixture")];
        public IRecording Open(string id) => new Sample(this);
        sealed class Sample(Fixture f) : IRecording
        {
            public void Start(Action<double> level, Action end) { f.Meter = level; f.Disconnect = end; }
            public Task<float[]> StopAsync(CancellationToken ct) => Task.FromResult(f.LastAudio = Enumerable.Repeat(f.Silent ? 0f : .3f, 16000).ToArray());
            public void Dispose() => f.Disposed++;
        }
        public Task<string> RecognizeAsync(float[] a, string p, string l, string mode, CancellationToken token) =>
            Pending?.Task ?? Task.FromResult("  hello  git hub  ");
        public Task<string?> ResolveAsync(string name, CancellationToken token) => Task.FromResult<string?>(Model ? "fixture" : null);
        public Task InstallAsync(string n, string? path, IProgress<int> progress, CancellationToken token) => throw new NotSupportedException();
        public TextTarget Capture() => new(123, 42, "Editor", [7]);
        public bool TryInsert(TextTarget field, string text) { if (!SameFocus) return false; Inserted++; return true; }
    }
    static readonly RunOptions Config = new("id", "model", "English", true, true, false, "Balanced",
        [new("git hub","GitHub","English",true,false),new("hi","Hello","English",false,false),
        new("my sign off","Thank you,\nMira","English",true,true),new("node.js","$1","English",true,false)]);
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0);
    static readonly Entry Word = new("", "Word", "alpha", "Alpha", "English", true);
    static readonly Result SampleResult = new("raw", "one two three", "Editor", TimeSpan.FromSeconds(2));
    static void Simple()
    {
        Check(Formatting.Transform("get git hub  !", Config) == "get GitHub!", "spacing");
        Check(Formatting.Transform("kitgit hub", Config) == "kitgit hub.", "word boundaries");
        Check(Formatting.Transform("My sign off.", Config) == "Thank you,\nMira", "snippet");
        Check(Formatting.Transform("use my sign off", Config) == "use my sign off.", "exact trigger");
        Check(Formatting.Transform("Node.js", Config) == "$1.", "literal regex");
        Check(Formatting.Transform("hi", Config) == "hi.", "disabled");
        Check(Formatting.Transform("नमस्ते", Config with { Language = "Hindi" }) == "नमस्ते।", "Hindi");
        Check(Formatting.Transform("kal milte hain", Config with { Language = "Hinglish", Punctuation = false }) == "kal milte hain", "Hinglish");
        Check(KeyChord.Parse("Ctrl + Shift + Space").Modifiers == 6, "modifier mask");
        Check(KeyChord.Parse("F8").KeyCode == 119, "function key");
        foreach (string invalid in new[] { "X", "Shift+X", "Ctrl", "Ctrl+A+B", "Alt+F4", "A+Ctrl+Ctrl", "Ctrl++A", "Ctrl+999" })
        {
            try { KeyChord.Parse(invalid); throw new Exception("Accepted " + invalid); } catch (ArgumentException) { checks++; }
        }
        var gate = new SilenceGate();
        Check(!gate.Observe(0, TimeSpan.FromSeconds(10), true), "initial silence");
        for (int i = 0; i < 4; i++) gate.Observe(.1, TimeSpan.FromSeconds(11), true);
        Check(gate.Observe(0, TimeSpan.FromSeconds(13), true), "silence stop");
        Check(!gate.Observe(0, TimeSpan.FromSeconds(13), false), "silence opt out");
        Check(gate.Observe(0, TimeSpan.FromSeconds(120), false), "hard cap");
        float[] pcm = new float[3];
        var n = Pcm.Decode([0, 128, 0, 0, 255, 127, 5], pcm);
        Check(n.Written == 3 && n.Rms > .80 && pcm[0] == -1 && pcm[2] > .99, "little-endian PCM");
        Check(Pcm.Decode([0, 1], Span<float>.Empty).Written == 0, "bounded audio");
    }
    static async Task Lifecycle()
    {
        var f = new Fixture(); var log = new List<Result>();
        using var svc = new Dictation(f, f, f, f, log.Add, new Immediate());
        var states = new List<Stage>();
        svc.Changed += s => states.Add(s.Stage);
        Task Begin(Destination target = Destination.External) => svc.StartAsync(Config, target, f.Capture(), default);
        await svc.StartAsync(Config with { Input = "" }, Destination.External, null, default);
        Check(svc.Current.Stage == Stage.NoInput, "no input");
        f.Model = false; await Begin(); Check(svc.Current.Stage == Stage.NoModel, "no model");
        f.Model = true; await Begin();
        Check(svc.Current.Stage == Stage.Listening, "armed");
        f.Meter!(.6); Check(svc.Current.Stage == Stage.Speech, "speech");
        await svc.StopAsync(default);
        Check(f.Inserted == 1 && log.Single().Text == "hello GitHub.", "insert");
        Check(states.Contains(Stage.Processing) && states.Contains(Stage.Inserting) && svc.Current.Text == "", "external result hidden");
        Check(f.LastAudio!.All(v => v == 0), "audio erased");
        await Begin(Destination.Setup); await svc.StopAsync(default);
        Check(svc.Current.Text == "hello GitHub." && log.Count == 1 && f.Inserted == 1, "private setup");
        await Begin(Destination.Assistant); await svc.StopAsync(default);
        Check(svc.Current.Target == Destination.Assistant && f.Inserted == 1 && log.Count == 1, "assistant isolation");
        f.SameFocus = false; await Begin(); await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Review && f.Inserted == 1, "focus changed");
        await Reject<InvalidOperationException>(() => { svc.Confirm(svc.Current.Sequence - 1); return Task.CompletedTask; }, "stale approval");
        svc.Confirm(svc.Current.Sequence); Check(log.Count == 2 && f.Inserted == 1, "approved review");
        await Begin(); var old = f.Disconnect!; svc.Cancel(); await Begin(); old();
        Check(svc.Current.Stage == Stage.Listening, "stale callbacks");
        f.Disconnect!(); Check(svc.Current.Stage == Stage.NoInput, "disconnect");
        f.Silent = true; await Begin(); await svc.StopAsync(default); Check(svc.Current.Stage == Stage.Error, "silent recording");
        f.Silent = false; f.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Begin(); var stopping = svc.StopAsync(default); svc.Cancel(); f.Pending.SetResult("late text"); await stopping;
        Check(svc.Current.Stage == Stage.Cancelled && log.Count == 2 && f.Inserted == 1, "cancel in flight");
    }
    static async Task Persistence(string folder)
    {
        var p = new Profile().Put(Word).Append(SampleResult, Now);
        Check(p.Words == 3 && p.Sessions == 1 && p.History.Length == 0, "history default off");
        await Reject<InvalidDataException>(() => Task.FromResult(p.Put(Word)), "duplicate rule");
        var saved = (p with { Settings = p.Settings with { History = true, Retention = "1 day" } }).Append(SampleResult, Now);
        Check(saved.History.Length == 1 && saved.Prune(Now.AddDays(2)).History.Length == 0, "retention");
        Check((saved with { Settings = p.Settings }).Prune(Now).History.Length == 0, "disable clears");
        using (var db = new LocalStore(folder)) { saved.Write(db); }
        var disk = File.ReadAllBytes(Path.Combine(folder, "voice.db"));
        Check(Encoding.ASCII.GetString(disk, 0, 6) == "SQLite", "SQLite file");
        Check(!Encoding.UTF8.GetString(disk).Contains("one two three"), "protected payload");
        using (var db = new LocalStore(folder))
        {
            var reopened = Profile.Read(db);
            Check(reopened.Entries.Length == 1 && reopened.History.Single().Text == SampleResult.Text, "reopen");
            new Profile().Write(db);
        }
        var fixture = new Fixture(); using var http = new HttpClient();
        using var host = new Host(new LocalStore(folder), new Models(folder, http), fixture, fixture, fixture, new Immediate());
        var probe = new ShortcutProbe();
        host.Shortcut = probe;
        await host.InitializeAsync(default);
        Check(probe.Registrations == 0, "no shortcut on first launch");
        await host.RunAsync(new(Request.Apply, host.Current.Options with { Shortcut = "F8" }), default);
        Check(probe.Registrations == 0, "no shortcut before setup completion");
        Check(!host.IsPreview && !host.Current.Options.History && !host.Current.Enabled.Contains(Request.SendPrompt), "host V1 capabilities");
        await host.RunAsync(new(Request.AddEntry, Word), default);
        var json = Path.Combine(folder, "export.json");
        await host.RunAsync(new(Request.ExportEntries, new Shell.Transfer(json, false, [])), default);
        Check(File.Exists(json), "entries export");
        await host.RunAsync(new(Request.RemoveEntry, host.Current.Entries.Single()), default);
        await host.RunAsync(new(Request.ImportEntries, new Shell.Transfer(json, false, [])), default);
        Check(host.Current.Entries.Single().Phrase == "alpha", "entries import");
        await host.RunAsync(new(Request.ClearLocal), default);
        Check(host.Current.Entries.Count == 0 && host.NeedsSetup, "local reset");
        Check(probe.Clears == 1 && probe.Registrations == 0, "reset unregisters global shortcut");
        await Reject<OperationCanceledException>(() => host.RunAsync(new(Request.AddEntry, Word), new(true)), "cancel before mutation");
        Check(host.Current.Entries.Count == 0, "cancelled edit is absent");
        File.Delete(json);
    }
    static async Task Integrity(string folder)
    {
        var bytes = "fixture-only"u8.ToArray();
        var dest = Path.Combine(folder, "model.bin");
        var spec = new ModelSpec("test", "model.bin", Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, "test");
        var report = new ProgressSink();
        await Models.WriteVerifiedAsync(new MemoryStream(bytes), dest, spec, report, default);
        Check(report.Value == 100 && File.ReadAllBytes(dest).SequenceEqual(bytes), "verified install");
        await Reject<InvalidDataException>(() => Models.WriteVerifiedAsync(new MemoryStream([1]), dest, spec, report, default), "bad hash");
        await Reject<InvalidDataException>(() => Models.WriteVerifiedAsync(new MemoryStream(new byte[100]), dest, spec, report, default), "size cap");
        await Reject<OperationCanceledException>(() => Models.WriteVerifiedAsync(new MemoryStream(bytes), dest, spec, report, new(true)), "cancel transfer");
        Check(File.ReadAllBytes(dest).SequenceEqual(bytes) && !Directory.EnumerateFiles(folder, "*.part").Any(), "failed install preserves previous model");
        File.Delete(dest);
    }
    static async Task SpeechSample(string folder, string wave)
    {
        Check(WindowsSpeech.Compiled, "native speech included");
        using var http = new HttpClient();
        var models = new Models(folder, http);
        await models.InstallAsync(Models.Tiny.Name, null, new ProgressSink(), default);
        var path = await models.ResolveAsync(Models.Tiny.Name, default) ?? throw new InvalidDataException();
        var bytes = await File.ReadAllBytesAsync(wave);
        int start = 12; bool pcm = false;
        while (start + 8 <= bytes.Length)
        {
            var label = Encoding.ASCII.GetString(bytes, start, 4); int size = BitConverter.ToInt32(bytes, start + 4);
            if (size < 0 || size > bytes.Length - start - 8) throw new InvalidDataException();
            if (label == "fmt " && size >= 16) pcm = BitConverter.ToInt16(bytes, start + 8) == 1 && BitConverter.ToInt16(bytes, start + 10) == 1 && BitConverter.ToInt32(bytes, start + 12) == 16000 && BitConverter.ToInt16(bytes, start + 22) == 16;
            if (label == "data" && pcm)
            {
                float[] samples = new float[size / 2]; Pcm.Decode(bytes.AsSpan(start + 8, size), samples);
                var text = await new WindowsSpeech().RecognizeAsync(samples, path, "English", "Balanced", default);
                Check(text.Contains("country", StringComparison.OrdinalIgnoreCase), "public JFK audio recognized");
                Console.WriteLine("Whisper Tiny recognized the target word in the public sample.");
                models.RemoveInstalled(); return;
            }
            start += 8 + size + (size % 2);
        }
        throw new InvalidDataException("Expected mono 16k PCM.");
    }
    public static async Task Main(string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("LiltTest-").FullName;
        try
        {
            Simple(); await Lifecycle(); await Integrity(folder); await Persistence(folder);
            if (args.Length > 0) await SpeechSample(folder, args[0]);
            Console.WriteLine($"{checks} backend checks passed. Speech packages included: {WindowsSpeech.Compiled}.");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "voice.db"));
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}
