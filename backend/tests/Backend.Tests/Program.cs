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

static partial class Program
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
        public bool RejectNext;
        public bool Hold { get; private set; }
        public bool Set(string shortcut, bool hold)
        {
            Registrations++;
            if (RejectNext) { RejectNext = false; return false; }
            Hold = hold;
            return true;
        }
        public void Clear() => Clears++;
    }
    sealed class ProgressSink : IProgress<int>
    {
        public int Value;
        public void Report(int i) => Value = i;
    }
    sealed class Fixture : IAudioDeviceService, ISpeechService, ISpeechModelService, ITextInsertion
    {
        public bool Model = true, SameFocus = true, Silent, ReviewSpeech;
        public string ResolvedPath = "fixture";
        public string? Prepared;
        public CancellationToken PreparationToken;
        public void Prepare(string verifiedPath, CancellationToken session)
        {
            Prepared = Meter == null ? null : verifiedPath;
            PreparationToken = session;
        }
        public Action<double>? Meter;
        public Action? Disconnect;
        public int Inserted, Disposed, Recognitions;
        public float Peak;
        public float[]? LastAudio, Playback;
        public TaskCompletionSource<string>? Pending;
        public IReadOnlyList<InputDevice> Enumerate() => [new("id", "Fixture")];
        public IRecording Open(string id) => new Sample(this);
        sealed class Sample(Fixture f) : IRecording
        {
            public void Start(Action<double> level, Action end) { f.Meter = level; f.Disconnect = end; }
            public Task<float[]> StopAsync(CancellationToken ct) => Task.FromResult(f.LastAudio =
                f.Playback?.ToArray() ?? Enumerable.Repeat(f.Silent ? 0f : .3f, 16000).ToArray());
            public void Dispose() => f.Disposed++;
        }
        public Task<string> RecognizeAsync(float[] a, string p, string l, string mode, CancellationToken token)
        {
            Recognitions++;
            Peak = a.Max(v => Math.Abs(v));
            return Pending?.Task ?? Task.FromResult("  hello  git hub  ");
        }
        public async Task<SpeechResult> RecognizeWithReviewAsync(float[] a, string p, string l, string mode, CancellationToken token)
            => new SpeechResult(await RecognizeAsync(a, p, l, mode, token), ReviewSpeech);
        public Task<string?> ResolveAsync(string name, CancellationToken token) => Task.FromResult<string?>(Model ? ResolvedPath : null);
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
        var unsure = new DecodedPhrase("आज आना", .91);
        var better = new DecodedPhrase("आज घर आना", .97);
        Check(unsure.CanRetry(48000) && !unsure.CanRetry(320001) && !better.CanRetry(48000), "bounded Hindi retry");
        Check(unsure.NeedsReview && !better.NeedsReview && unsure.Choose(better) == better, "prefer stronger Hindi result");
        Check(unsure.Choose(new("आना", .99)) == unsure && unsure.Choose(new("आज जाना", .912)) == unsure,
            "reject a shorter answer or negligible gain");
        Check(unsure.Choose(new("आज घर आना आज घर आना", .99)) == unsure, "avoid expanded retry loops");
        Check(Pcm.HindiBase(Models.Hindi.File) && !Pcm.HindiBase(Models.Hinglish.File), "specialist-only retry");
        var livePause = new float[80000];
        Array.Fill(livePause, .01f, 12800, 3200);
        Array.Fill(livePause, .03f, 32000, 3200);
        Check(SpeechSignal.SpeechWindow(livePause) == (11200, 25600)
            && SpeechSignal.SpeechWindow(livePause, true) == (8800, 30400), "trim only long leading and trailing quiet, preserve internal pauses");
        Check(SpeechSignal.SpeechWindow(new float[32000]) == (0, 32000)
            && SpeechSignal.SpeechWindow(livePause.AsSpan(12000, 24000)) == (0, 24000), "leave silence and short margins alone");
        Check(Pcm.SwiftModel(Models.Swift.File) && Pcm.RomanModel(Models.Swift.File)
            && !Pcm.SwiftModel(Models.Hinglish.File) && Models.Swift.Supports("Hinglish")
            && !Models.Swift.Supports("Hindi") && !Models.Swift.Supports("English"), "specialist route isolated to Hinglish");
        Check(RomanHinglish.Disagree(new("nahi bolna", .7), new("ab chalo", .89))
            && !RomanHinglish.Disagree(new("kal call karo", .77), new("Kal call karo.", .84))
            && RomanHinglish.Result(new("check", double.NaN)).NeedsReview, "conflicting guesses and invalid scores require review");
        var weakMix = new DecodedPhrase("kal team ko phone karna", .74);
        var goodMix = new DecodedPhrase("kal team ko call karna", .85);
        Check(RomanHinglish.CanRetry(weakMix, 64000, "Balanced") &&
              !RomanHinglish.CanRetry(weakMix, 64000, "Efficient") && !RomanHinglish.CanRetry(weakMix, 64000, "Accuracy")
              && !RomanHinglish.CanRetry(weakMix, 192000, "Balanced") && !RomanHinglish.CanRetry(goodMix, 64000, "Balanced"),
            "bounded retries for short uncertain Hinglish only");
        Check(RomanHinglish.Prefer(weakMix, goodMix) == goodMix && RomanHinglish.Prefer(weakMix, new("kal call karna", .95)) == weakMix
              && RomanHinglish.Prefer(weakMix, new("kal team ko call call karna", .92)) == weakMix,
            "stronger reading can correct a word without dropping or adding words");
        Check(RomanHinglish.Result(weakMix).NeedsReview && !RomanHinglish.Result(goodMix).NeedsReview &&
              RomanHinglish.Result(goodMix, true).NeedsReview, "Hinglish review on disagreement or low score");
        Check(Pcm.RomanModel(Models.Hinglish.File) && !Pcm.RomanModel(Models.Hinglish.SourceFile)
            && !Pcm.RomanModel(Models.Small.File), "only the installed Roman model uses mixed decoding");
        Check(Recall("meeting है और meeting", "meeting hai aur") == (1, 2, 2, 2), "mixed recall never counts one output word twice");
        Check(MixedEdits("मेरी meeting अभी है", "meri meeting abhi hai") == 0, "mixed scripts in reference");
        Check(MixedEdits("मेरी meeting अभी है", "meri meeting meeting abhi hai") == 1, "extra word counted");
        Check(MixedEdits("मेरी meeting अभी है", "meri meeting hai") == 1, "missing word counted");
        Check(MixedEdits("मेरी meeting अभी है", "meeting meri abhi hai") == 2, "reordered words counted");
        Check(MixedEdits("the plan अभी है", "the plan अभी है") == 0, "English the remains literal");
        Check(WordEdits("Are you ready?", "ARE you ready") == 0, "score normalization");
        Check(WordEdits("one two three four", "one five three four six") == 2, "score substitution and insertion");
        Check(WordEdits("one two three", "one three") == 1, "score deletion");
        Check(Formatting.Transform("get git hub  !", Config) == "get GitHub!", "spacing");
        Check(Formatting.Transform("kitgit hub", Config) == "kitgit hub.", "word boundaries");
        Check(Formatting.Transform("My sign off.", Config) == "Thank you,\nMira", "snippet");
        Check(Formatting.Transform("use my sign off", Config) == "use my sign off.", "exact trigger");
        Check(Formatting.Transform("Node.js", Config) == "$1.", "literal regex");
        Check(Formatting.Transform("hi", Config) == "hi.", "disabled");
        Check(Formatting.Transform("नमस्ते", Config with { Language = "Hindi" }) == "नमस्ते।", "Hindi");
        Check(Formatting.Transform("kal milte hain", Config with { Language = "Hinglish", Punctuation = false }) == "kal milte hain", "Hinglish");
        var hindiRules = Config with { Language = "Hindi", Rules = [new("\u095Eोन", "मोबाइल", "Hindi", true, false)] };
        Check(Formatting.Transform("मेरा फ\u093Cोन", hindiRules) == "मेरा मोबाइल।", "equivalent Hindi dictionary spelling");
        Check(Formatting.Transform("मेरा फोन", hindiRules) == "मेरा फोन।", "keep distinct Hindi consonants");
        Check(Formatting.Transform("मेरा फ\u093Cोनबुक", hindiRules) == "मेरा फ\u093Cोनबुक।", "Hindi rule respects word boundaries");
        var mixedRules = Config with { Language = "Hinglish", Rules = [
            new("git hub", "GitHub", "Hinglish", true, false),
            new("\u095Eोन", "phone", "Hinglish", true, false),
            new("kal", "tomorrow", "English", true, false)] };
        Check(Formatting.Transform("kal फ\u093Cोन par git hub kholo", mixedRules) == "kal phone par GitHub kholo.",
            "mixed dictionary keeps Hindi words and corrects only requested spellings");
        Check(KeyChord.Parse("Ctrl + Shift + Space").Modifiers == 6, "modifier mask");
        Check(KeyChord.Parse("F8").KeyCode == 119, "function key");
        foreach (string invalid in new[] { "X", "Shift+X", "Ctrl", "Ctrl+A+B", "Alt+F4", "A+Ctrl+Ctrl", "Ctrl++A", "Ctrl+999" })
        {
            try { KeyChord.Parse(invalid); throw new Exception("Accepted " + invalid); } catch (ArgumentException) { checks++; }
        }
        var gate = new SilenceGate();
        Check(!gate.Observe(0, TimeSpan.FromSeconds(10), true), "initial silence");
        for (int i = 0; i < 4; i++) gate.Observe(.1, TimeSpan.FromSeconds(11), true);
        Check(!gate.Observe(0, TimeSpan.FromSeconds(13), true), "natural two second pause");
        Check(gate.Observe(0, TimeSpan.FromSeconds(14), true), "silence stop");
        Check(!gate.Observe(0, TimeSpan.FromSeconds(14), false), "silence opt out");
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
        f.SameFocus = true;
        f.ReviewSpeech = true;
        f.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Pending.SetResult("आज घर आना");
        var hindi = Config with { Language = "Hindi" };
        await svc.StartAsync(hindi, Destination.External, f.Capture(), default);
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Review && svc.Current.Text == "आज घर आना।" && svc.Current.Notice.Contains("uncertain")
            && log.Count == 2 && f.Inserted == 1, "uncertain Hindi held even with valid focus");
        Check(f.LastAudio!.All(v => v == 0), "review keeps no recording");
        svc.Cancel();
        Check(svc.Current.Text == "" && log.Count == 2, "discard uncertain text without saving it");
        f.ReviewSpeech = false;
        await svc.StartAsync(hindi, Destination.External, f.Capture(), default);
        await svc.StopAsync(default);
        Check(svc.Current.Stage == Stage.Completed && f.Inserted == 2 && log.Count == 3, "next confident dictation inserts normally");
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
        using var models = new Models(folder, http);
        using var host = new Host(new LocalStore(folder), models, fixture, fixture, fixture, new Immediate());
        var probe = new ShortcutProbe();
        host.Shortcut = probe;
        await host.InitializeAsync(default);
        Check(probe.Registrations == 0, "no shortcut on first launch");
        var first = host.Current.Options with { Language = "English" };
        await host.RunAsync(new(Request.Apply, first), default);
        Check(!host.Current.Models.Any(m => m.Name == Models.Hinglish.Name), "Roman model hidden outside Hinglish");
        var hint = await host.RunAsync(new(Request.Apply, first with { Language = "Hindi" }), default);
        Check(hint.Contains(Models.Tiny.Name) && hint.Contains("Hindi Base") && hint.Contains("Download selected"),
            "explain the selected model and Hindi option without downloading");
        Check(host.Current.Models.Single(m => m.Name == Models.Hindi.Name).Status.Contains("Recommended")
            && !host.Current.Models.Any(m => m.Status.Contains("Active")), "no unverified model marked active");
        await host.RunAsync(new(Request.Apply, first), default);
        await Reject<InvalidDataException>(() => host.RunAsync(new(Request.Apply, first with { Model = Models.Hinglish.Name }), default),
            "Roman model rejected for English");
        if (WindowsSpeech.Compiled)
        {
            var local = new Shell.Transfer(Path.Combine(folder, Models.Hinglish.SourceFile), false, []);
            await Reject<InvalidDataException>(() => host.RunAsync(new(Request.ImportModel, local), default), "wrong-language import rejected");
        }
        var mixHint = await host.RunAsync(new(Request.Apply, first with { Language = "Hinglish" }), default);
        Check(mixHint.Contains(Models.Tiny.Name) && mixHint.Contains("Roman Hinglish") && mixHint.Contains("Download selected"),
            "Hinglish selection names the active model and optional mixed-sentence alternative");
        Check(host.Current.Models.Any(m => m.Name == Models.Hinglish.Name && !m.Installed)
            && !host.Current.Models.Any(m => m.Name == Models.Hindi.Name), "Hinglish specialist available without download");
        await host.RunAsync(new(Request.Apply, first), default);
        await host.RunAsync(new(Request.Apply, host.Current.Options with { Shortcut = "F8" }), default);
        Check(probe.Registrations == 0, "no shortcut before setup completion");
        Check(!host.IsPreview && !host.Current.Options.History && host.Current.Enabled.Contains(Request.SendPrompt) && host.Current.Enabled.Contains(Request.SaveRoutine), "local assistant and routines");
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
    static async Task CheckHinglishTake()
    {
        var f = new Fixture { Playback = Enumerable.Repeat(.025f, 32000).ToArray() };
        using var take = new HinglishTake();
        Check(!take.Ready && f.Meter == null, "opening voice check does not start the microphone");
        await take.RecordAsync(f, "id", _ => { }, Task.CompletedTask, default);
        var original = f.LastAudio!;
        Check(take.CanDecode && f.Disposed == 1 && f.Recognitions == 0, "recording stops before comparison");
        foreach (string mode in new[] { "Balanced", "Accuracy" })
        {
            var result = await take.ReadAsync(f, "mock", mode, default);
            Check(result.Text.Contains("hello") && f.Peak > .1f && original.SequenceEqual(f.Playback!),
                "gain is applied to a private copy for each pass");
        }
        Check(f.Recognitions == 2 && f.Inserted == 0, "comparison has no insertion path");
        f.Playback = new float[32000];
        await take.RecordAsync(f, "id", _ => { }, Task.CompletedTask, default);
        Check(original.All(v => v == 0) && !take.CanDecode, "replacing a take clears old audio and detects silence");
        await Reject<InvalidOperationException>(() => take.ReadAsync(f, "mock", "Balanced", default), "no silence recognition");
        using var abort = new CancellationTokenSource();
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = take.RecordAsync(f, "id", _ => { }, stop.Task, abort.Token);
        abort.Cancel();
        await Reject<OperationCanceledException>(() => pending, "close while recording");
        Check(!take.Ready && f.Disposed == 3, "cancellation releases the microphone");
        pending = take.RecordAsync(f, "id", _ => { }, stop.Task, default);
        f.Disconnect!();
        await Reject<IOException>(() => pending, "disconnect discards a partial microphone test");
        Check(!take.Ready && f.Disposed == 4, "disconnect frees the microphone");
        f.Playback = null;
        await take.RecordAsync(f, "id", _ => { }, Task.CompletedTask, default);
        take.Dispose();
        Check(f.LastAudio!.All(v => v == 0) && !take.Ready, "closing wipes the last take");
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
    public static async Task Main(string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("LiltTest-").FullName;
        try
        {
            if (args is ["--calculator-voice", var profile, var clips])
            {
                await VerifyCalculatorSpeech(folder, profile, clips);
                return;
            }
            if (args is ["--assistant-live", var assistantProfile, var assistantClips])
            {
                await VerifyCalculatorSpeech(folder, assistantProfile, assistantClips, live: true);
                return;
            }
            if (args is ["--multi-live"]) { await MultiLive(folder, search: false); return; }
            if (args is ["--chrome-search-live"]) { await MultiLive(folder, search: true); return; }
            if (args is ["--editor-voice", var editorRoot, var editorClips])
            {
                await RunSpeechOnUI(ui => AppSpeech(folder, editorRoot, editorClips, ui, editor: true));
                return;
            }
            if (args is ["--editor-live"]) { await LiveEditor(folder); return; }
            if (args is ["--editor-test"]) { await EditorChecks(folder); return; }
            if (args is ["--agent-examples", var agentAssets]) { await AgentExamples(folder, agentAssets, false); return; }
            if (args is ["--agent-local-live", var liveAssets]) { await AgentExamples(folder, liveAssets, true); return; }
            if (args is ["--offline-desktop", var audioSample, var tinyModel])
            {
                await DesktopFlow(audioSample, tinyModel);
                Console.WriteLine($"{checks} desktop checks passed.");
                return;
            }
            if (args is ["--app-catalog-test"]) { await CatalogChecks(); return; }
            if (args is ["--online-assistant-test"]) { await OnlineChecks(folder); return; }
            if (args is ["--web-live", var webRoot, var publicQuestion]) { await PublicTaskCheck(folder, webRoot, publicQuestion); return; }
            if (args is ["--goal-check"]) { await GoalChecks(folder); return; }
            if (args is ["--goal-examples", var rootForGoals]) { await LocalGoalExamples(folder, rootForGoals); return; }
            if (args is ["--web-check"]) { await WebChecks(folder); return; }
            if (args is ["--public-read-check", var example])
            {
                var data = await PublicWeb.Live.ReadAsync(example, null, default);
                Console.WriteLine($"Read {data.Pages.Length}. Skipped {data.Skipped}. Search unavailable {data.SearchUnavailable}.");
                foreach (var page in data.Pages) Console.WriteLine(page.Url + " · " + page.Title + " · " + page.Passages[0][..Math.Min(page.Passages[0].Length, 130)]);
                Check(data.Pages.Length > 0, "read public websites");
                return;
            }
            if (args is ["--internship-check"]) { await InternshipChecks(folder); return; }
            if (args is ["--internship-public" or "--internship-notepad", var jobsRoot])
            { await InternshipPublic(folder, jobsRoot, args[0] == "--internship-notepad"); return; }
            if (args is ["--research-fallback", var assetsRoot]) { await ResearchFallbackChecks(folder, assetsRoot); return; }
            if (args is ["--offline-assistant-test"]) { await OfflineAssistantChecks(folder); return; }
            if (args is ["--offline-writer-examples", var localRoot]) { await OfflineWriterExamples(localRoot); return; }
            if (args is ["--local-agent-test"]) { await LocalAgentChecks(folder); return; }
            if (args is ["--notes-test"]) { await NoteChecks(folder); Console.WriteLine($"{checks} offline note checks passed."); return; }
            if (args is ["--notes-speech", var noteRoot, var noteClips]) { await NoteSpeechCheck(folder, noteRoot, noteClips); return; }
            if (args is ["--notes-model", var notesProfile]) { await NoteModelChecks(folder, notesProfile); return; }
            if (args is ["--youtube-local"]) { await Task.Run(() => LocalPlayerCheck(folder)); return; }
            if (args is ["--youtube-test"]) { await YouTubeChecks(folder); return; }
            if (args is ["--youtube-live"]) { await YouTubeChecks(folder, live: true); return; }
            if (args is ["--service-test"]) { await ServiceChecks(folder); return; }
            if (args is ["--service-model", var profileRoot]) { await ServiceChecks(folder, profileRoot); return; }
            if (args is ["--notepad-pair"]) { await PadPair(folder); return; }
            if (args is ["--spotify-test"]) { await PlayPause(folder); return; }
            if (args is ["--chain-live"]) { await LiveCalculationDraft(folder); return; }
            if (args is ["--chain-test"]) { await ChainChecks(folder); return; }
            if (args is ["--chain-model", var chainProfile]) { await ChainChecks(folder, chainProfile); return; }
            if (args is ["--model-tasks", var writingRoot]) { await ModelTasks(folder, writingRoot); return; }
            if (args is ["--flow-test"]) { await FlowChecks(folder); return; }
            if (args is ["--multi-test"]) { await MultiTaskChecks(folder); return; }
            if (args is ["--apps-voice", var appProfile, var appClips])
            {
                await RunSpeechOnUI(ui => AppSpeech(folder, appProfile, appClips, ui));
                return;
            }
            if (args is ["--notebook-draft-live"]) { await NotebookDraftLive(folder); return; }
            if (args is ["--notebook-live"]) { await NotebookLaunch(folder, live: true); return; }
            if (args is ["--calculator-examples-live"]) { await CalculatorExamples(folder, true); return; }
            if (args is ["--calculator-live"]) { await VerifyLiveCalculator(folder); return; }
            Simple(); await Lifecycle(); await Integrity(folder); await Persistence(folder);
            await MicrophoneTests(folder);
            await RecognitionTests();
            await CheckHinglishTake();
            await TaraChecks(folder);
            await IntelligentChecks(folder);
            await AssistantChecks(folder);
            await AutomationChecks(folder);
            await CalculatorExamples(folder, false);
            await NotebookLaunch(folder);
            await MultiTaskChecks(folder);
            await EditorChecks(folder);
            await FlowChecks(folder);
            await ChainChecks(folder);
            await ServiceChecks(folder);
            await YouTubeChecks(folder);
            await NoteChecks(folder);
            await LocalAgentChecks(folder);
            await OfflineAssistantChecks(folder);
            await OnlineChecks(folder);
            await InternshipChecks(folder);
            await WebChecks(folder);
            await GoalChecks(folder);
            if (args is ["--agent-voice", var modelProfile, var syntheticDir])
            {
                await AgentVoiceChecks(folder, modelProfile, syntheticDir);
                Console.WriteLine($"{checks} backend checks passed with synthetic agent speech.");
                return;
            }
            if (args is ["--writer", var root]) { await WriterBench(root); Console.WriteLine($"{checks} backend checks passed with the offline writer."); return; }
            if (args is ["--tara-mixed", var modelRoot, var mixedAudio])
                await TaraBench(folder, modelRoot, mixedAudio, mixedOnly: true);
            else if (args is ["--tara", var dataDir, var audioDir])
                await TaraBench(folder, dataDir, audioDir);
            else if (args is ["--compare-live", var checkDir])
                await CompareLive(folder, checkDir);
            else if (args is ["--hinglish", var mixedDir])
                await MixedBench(folder, mixedDir);
            else if (args is ["--hindi-bench", var samples])
            {
                await SpeechSample(folder, Path.Combine(samples, "jfk.wav"), null);
                await HindiBench(folder, samples);
            }
            else if (args is [var wave, "--accuracy", var fixtures])
            {
                await SpeechSample(folder, wave, null);
                await AccuracySample(folder, wave, fixtures);
            }
            else
            {
                if (args.Length > 0) await SpeechSample(folder, args[0], args.ElementAtOrDefault(1));
                if (args.Length == 2) await DesktopFlow(args[0], args[1]);
            }
            Console.WriteLine($"{checks} backend checks passed. Speech packages included: {WindowsSpeech.Compiled}.");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "voice.db"));
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}
