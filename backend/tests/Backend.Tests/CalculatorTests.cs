using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Contracts;
using Voice.Core;
using Voice.Speech;
using System.Windows.Threading;

namespace Backend.Tests;

static partial class Program
{
    const string CalculatorPrompt = "Open the calculator and calculate 5 multiply by 100 multiply by 60.";

    const string RepeatedCalculator = "अः open calculator and calculator five multiply by seventy six multiply by sixty eight multiply by fifty four multiply by thirty six multiply by ninety eight multiply by seventy eight।";
    const string ShowNumber = "open the calculator and display the thirty thousand।";
    const string LongProduct = "5*76*68*54*36*98*78";

    // Local opt-in regression. Exercise complete transcripts without the mic.
    // The live variant verifies each result in a fresh Windows Calculator.
    static async Task CalculatorExamples(string folder, bool live)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var input = new Fixture();
        var writer = new TestWriter();
        var calc = new TestCalculator();
        var actions = new ActionRecorder();
        using var host = new Host(new LocalStore(folder), models, input, input, input, new Immediate(), writer,
            actions, live ? null : new FakeWindows(), live ? null : calc);
        int ok = 0;
        foreach (var (prompt, keys, expected, formatted) in new[] {
            (RepeatedCalculator, LongProduct, 383980746240m, "383,980,746,240"),
            (ShowNumber, "30000", 30000m, "30,000") })
        {
            writer.Last = null;
            int before = calc.Completed.Count;
            await host.RunAsync(new(Request.AskAssistant, new AssistantInput(prompt, "", "")), default);
            var result = host.Current;
            bool correct = writer.Last == null && actions.Done.Count == 0 && result.PendingApprovalId == null &&
                result.TaskInfo.StartsWith("Verified in Windows Calculator") && result.TaskInfo.EndsWith(formatted) &&
                (live || calc.Completed.Count == before + 1 && calc.Completed.Last() == new Calculation(keys, expected));
            Console.WriteLine($"Expected {formatted}, writer called = {writer.Last != null}, status = {result.TaskInfo}");
            if (correct) ok++;
        }
        Check(ok == 2, "spoken multiplication chain and direct number display");
    }

    sealed class TestCalculator : ICalculator
    {
        public List<Calculation> Completed { get; } = [];
        public Task ShowAsync(Calculation math, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Completed.Add(math);
            return Task.CompletedTask;
        }
    }

    // The matrix uses a fake writer, so there is no second model competing
    // for GPU memory. Reuse Tara between cases. The live test uses the normal
    // WindowsSpeech lifecycle, including unloading Tara before Qwen starts.
    sealed class MatrixSpeech : ISpeechService, IDisposable
    {
        readonly WindowsSpeech speech = new();
        public void Prepare(string path, CancellationToken session) => speech.Prepare(path, session);
        public Task<string> RecognizeAsync(float[] samples, string path, string lang, string mode, CancellationToken ct)
            => speech.RecognizeAsync(samples, path, lang, mode, ct);
        public Task<SpeechResult> RecognizeWithReviewAsync(float[] samples, string path, string lang, string mode, CancellationToken ct)
            => speech.RecognizeWithReviewAsync(samples, path, lang, mode, ct);
        public void Dispose() => speech.ReleaseModel();
    }

    static async Task SpeakOnce(Shell vm, Fixture device)
    {
        await vm.RunAsync("Talk");
        Check(vm.RecordingInstruction, "tap starts Assistant");
        for (int i = 0; i < 4; i++) device.Meter!(.08);
        await Task.Delay(1450);
        device.Meter!(.001);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(200));
        // Include the queued WPF completion callback in this wait.
        do { await Task.Delay(35, timeout.Token); }
        while (vm.Live.Active || vm.Busy || vm.Generating);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        while (vm.Busy || vm.Generating) await Task.Delay(35, timeout.Token);
    }

    // Exercise the same single tap and pause path as the production shell.
    // The synthetic matrix intercepts all effects, including Calculator.
    static Task VerifyCalculatorSpeech(string folder, string root, string clips, bool live = false)
        => RunSpeechOnUI(context => CalculatorSpeechOnUI(folder, root, clips, context, live));

    static Task RunSpeechOnUI(Func<SynchronizationContext, Task> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var context = new DispatcherSynchronizationContext(dispatcher);
            SynchronizationContext.SetSynchronizationContext(context);
            context.Post(async _ =>
            {
                try { await check(context); done.SetResult(); }
                catch (Exception error) { done.SetException(error); }
                finally { dispatcher.InvokeShutdown(); }
            }, null);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // Each utterance has a timeout inside the owner dispatcher. Wait
        // until it releases the test profile before Main removes voice.db.
        return done.Task;
    }

    static async Task CalculatorSpeechOnUI(string folder, string root, string clips, SynchronizationContext context, bool live)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(root, "Models"), http);
        var device = new Fixture();
        var calc = new TestCalculator();
        var writer = new TestWriter();
        var effects = new ActionRecorder();
        using var matrix = live ? null : new MatrixSpeech();
        using var host = new Host(new LocalStore(folder), models, device, live ? new WindowsSpeech() : matrix!, device, context,
            live ? new LocalWriter(root) : writer, effects, live ? null : new FakeWindows(), live ? null : calc);
        using var vm = new Shell(host, new LocalImport(""));
        await host.InitializeAsync(default);
        vm.Navigate("Assistant");
        int count = 0, passed = 0;
        foreach (string lang in live ? new[] { "Hinglish" } : new[] { "English", "Hinglish", Models.Roman })
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Tara.Name, Language = lang,
                Performance = "Balanced", WritingMode = "Intelligent" }), default);
            for (int voice = 0; voice < 2; voice++)
            {
                if (!File.Exists(Path.Combine(clips, $"{voice}-0.pcm"))) continue;
                async Task<string> Say(int index)
                {
                    string transcript = "";
                    void Read(Session s) { if (s.Phase == Phase.Completed) transcript = s.Text; }
                    host.ActivityChanged += Read;
                    var pcm = File.ReadAllBytes(Path.Combine(clips, $"{voice}-{index}.pcm"));
                    device.Playback = Enumerable.Range(0, pcm.Length / 2).Select(n => BitConverter.ToInt16(pcm, 2 * n) / 32768f).ToArray();
                    try { await SpeakOnce(vm, device); }
                    finally { host.ActivityChanged -= Read; Array.Clear(pcm); Array.Clear(device.Playback); device.Playback = null; }
                    return transcript;
                }
                if (live)
                {
                    // Explicit local-only test with synthetic clips. Opens Calculator
                    // once and answers a knowledge question with the installed model.
                    Console.WriteLine(await Say(0));
                    Console.WriteLine(vm.Data.TaskInfo);
                    Check(!vm.CanApprove && vm.Data.TaskInfo.StartsWith("Verified in Windows Calculator")
                        && vm.Data.TaskInfo.Contains("30,000"), "direct speech to Windows Calculator");
                    var log = vm.Data.RoutineLog;
                    Console.WriteLine(await Say(2));
                    Console.WriteLine(vm.Data.Conversation);
                    Check(vm.Data.Conversation.Length > 10 && !vm.CanApprove && !vm.Data.IsPlan &&
                        vm.Data.RoutineLog == log && effects.Done.Count == 0 && device.Inserted == 0 &&
                        host.Current.History.Count == 0, "offline answer without action");
                    return;
                }
                bool includeNumbers = File.Exists(Path.Combine(clips, $"{voice}-4.pcm"));
                for (int index = 0; index < (includeNumbers ? 6 : 4); index++)
                {
                    await vm.RunAsync("ClearAssistant");
                    writer.Last = null;
                    int before = calc.Completed.Count;
                    string heard = await Say(index);
                    bool correct = index switch
                    {
                        0 => calc.Completed.Count == before + 1 && calc.Completed.Last().Answer == 30000 && writer.Last == null,
                        4 => calc.Completed.Count == before + 1 && writer.Last == null &&
                            calc.Completed.Last() == new Calculation(LongProduct, 383980746240m),
                        5 => calc.Completed.Count == before + 1 && writer.Last == null &&
                            calc.Completed.Last() == new Calculation("30000", 30000m),
                        3 => calc.Completed.Count == before && vm.Data.Conversation.Contains("30,000") && writer.Last == null,
                        _ => calc.Completed.Count == before && writer.Last != null && vm.Data.Conversation == writer.Result
                    };
                    correct &= !vm.CanApprove && effects.Done.Count == 0;
                    Console.WriteLine($"{lang} {voice} {index} {heard} => {(correct ? "ok" : "miss")} {vm.Data.TaskInfo} {vm.Message}");
                    if (correct) passed++;
                    count++;
                }
            }
        }
        Check(!live, "missing synthetic clips");
        Console.WriteLine($"Verified {passed}/{count} one-tap requests.");
        Check(passed == count && count >= 12 && device.Inserted == 0 && host.Current.History.Count == 0 &&
            effects.Done.Count == 0, "spoken commands and information-only questions");
    }

    // Explicit local integration check. Opens a new Windows Calculator and
    // verifies the display. Never run this in the normal unattended suite.
    static async Task VerifyLiveCalculator(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var input = new Fixture();
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(folder), models, input, input, input, new Immediate(), writer, new ActionRecorder());
        var draft = new AssistantInput(CalculatorPrompt, "", "");
        await host.RunAsync(new(Request.AskAssistant, draft), default);
        Check(writer.Last == null && host.Current.PendingApprovalId == null, "direct arithmetic without approval");
        Console.WriteLine(host.Current.TaskInfo);
        Check(host.Current.TaskInfo.StartsWith("Verified in Windows Calculator"), "Windows Calculator display is 30,000");
    }
}
