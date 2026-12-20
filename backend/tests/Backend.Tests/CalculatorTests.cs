using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;
using System.Windows.Threading;

namespace Backend.Tests;

static partial class Program
{
    const string CalculatorPrompt = "Open the calculator and calculate 5 multiply by 100 multiply by 60.";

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

    // Run actual speech through the same WPF commands as two separate
    // Speak/Stop interactions. Never open apps in this synthetic voice suite.
    static Task VerifyCalculatorSpeech(string folder, string root, string clips)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var context = new DispatcherSynchronizationContext(dispatcher);
            SynchronizationContext.SetSynchronizationContext(context);
            context.Post(async _ =>
            {
                try { await CalculatorSpeechOnUI(folder, root, clips, context); done.SetResult(); }
                catch (Exception error) { done.SetException(error); }
                finally { dispatcher.InvokeShutdown(); }
            }, null);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromMinutes(5));
    }

    static async Task CalculatorSpeechOnUI(string folder, string root, string clips, SynchronizationContext context)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(root, "Models"), http);
        var device = new Fixture();
        var calc = new TestCalculator();
        var writer = new TestWriter();
        var effects = new ActionRecorder();
        using var host = new Host(new LocalStore(folder), models, device, new WindowsSpeech(), device, context,
            writer, effects, new FakeWindows(), calc);
        using var vm = new Shell(host, new LocalImport(""));
        await host.InitializeAsync(default);
        vm.Navigate("Assistant");
        int pairs = 0, passed = 0;
        foreach (string lang in new[] { "English", "Hinglish", Models.Roman })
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
                    try { await vm.RunAsync("Record"); await vm.RunAsync("Record"); }
                    finally { host.ActivityChanged -= Read; Array.Clear(pcm); Array.Clear(device.Playback); device.Playback = null; }
                    return transcript;
                }
                foreach (int followup in new[] { 1, 2 })
                {
                    await vm.RunAsync("ClearAssistant");
                    int before = calc.Completed.Count;
                    string instruction = await Say(0);
                    bool prepared = vm.IsListeningForCommand && vm.Data.Conversation.Contains("5 × 100 × 60 = 30,000");
                    Check(calc.Completed.Count == before && effects.Done.Count == 0 && writer.Last == null, "speech preview only");
                    string confirm = await Say(followup);
                    bool ran = prepared && calc.Completed.Count == before + 1 && calc.Completed.Last().Answer == 30000 && !vm.CanApprove;
                    Console.WriteLine($"{lang} {voice} {instruction} | {confirm} => {(ran ? "ok" : "miss")} {vm.Data.TaskInfo} {vm.Message}");
                    if (ran) passed++;
                    pairs++;
                }
            }
        }
        Console.WriteLine($"Verified {passed}/{pairs} spoken calculator and approval pairs.");
        Check(passed == pairs && pairs >= 6 && device.Inserted == 0 && host.Current.History.Count == 0 &&
            effects.Done.Count == 0 && writer.Last == null, "two-turn Calculator test");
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
        await host.RunAsync(new(Request.SendPrompt, draft), default);
        Check(writer.Last == null && host.Current.PendingApprovalId != null &&
            host.Current.Conversation.Contains("5 × 100 × 60 = 30,000"), "typed arithmetic preview");
        Console.WriteLine(host.Current.Conversation);
        await host.RunAsync(new(Request.Authorise, new AssistantApproval(host.Current.PendingApprovalId!, draft)), default);
        Console.WriteLine(host.Current.TaskInfo);
        Check(host.Current.TaskInfo.StartsWith("Verified in Windows Calculator"), "Windows Calculator display is 30,000");
    }
}
