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
    const string ChromeSearch = "open Chrome and search ChatGPT।";

    static async Task MultiTaskChecks(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var device = new Fixture();
        var writer = new TestWriter();
        var effects = new ActionRecorder();
        var calc = new TestCalculator();
        using var host = new Host(new LocalStore(folder), models, device, device, device, new Immediate(),
            writer, effects, new FakeWindows(), calc);
        Task<string> Ask(string text) => host.RunAsync(new(Request.AskAssistant, new AssistantInput(text, "", "")), default);
        await Ask(ChromeSearch);
        Console.WriteLine($"{ChromeSearch} {host.Current.TaskInfo} Effects: {effects.Done.Count}");
        Check(effects.Done.Count == 1 && writer.Last == null && host.Current.PendingApprovalId == null, "direct Chrome search");
        Check(effects.Done[0].Effect == AssistantEffect.WebSearch &&
            effects.Done[0].Text == "https://www.google.com/search?q=ChatGPT" &&
            !host.Current.RoutineLog.Contains("ChatGPT"), "one query in Chrome and no query in activity");
        foreach (var (phrase, expected) in new[] {
            ("Chrome kholo aur ChatGPT search karo", "https://www.google.com/search?q=ChatGPT"),
            ("क्रोम खोलो और सर्च करो मौसम।", "https://www.google.com/search?q=" + Uri.EscapeDataString("मौसम")),
            ("Please open Brave and search for science and technology.", "https://search.brave.com/search?q=science%20and%20technology"),
            ("Open Edge, then search for C++ & C#.", "https://www.bing.com/search?q=C%2B%2B%20%26%20C%23"),
            ("Search for blue whales in Firefox", "https://www.google.com/search?q=blue%20whales"),
            ("Open Chrome and search for --new-window https://example.com/?a=1&b=2", "https://www.google.com/search?q=--new-window%20https%3A%2F%2Fexample.com%2F%3Fa%3D1%26b%3D2")
        })
        {
            effects.Done.Clear();
            await Ask(phrase);
            Check(effects.Done.Count == 1 && effects.Done[0].Text == expected, "browser and literal encoded query: " + phrase);
        }
        effects.Done.Clear();
        await Ask("Open Chrome and search for weather and open Paint and Calculator and calculate five times six");
        Check(effects.Done.Select(e => e.Effect).SequenceEqual(new[] { AssistantEffect.WebSearch, AssistantEffect.Paint })
            && effects.Done[0].Text.EndsWith("q=weather") && calc.Completed.Single().Answer == 30 &&
            !host.Active && host.Current.PendingApprovalId == null, "browser search, app and calculation in one request");
        effects.Done.Clear();
        await Ask("Open both Chrome and Visual Studio Code at the same time");
        Check(effects.Done.Select(e => e.Text).SequenceEqual(new[] { "Open Chrome", "Open VS Code" }), "simultaneous launch phrasing");
        effects.Done.Clear();
        await Ask("Open notebook, Paint, Calculator, Chrome, Brave, Settings, Excel and Word.");
        Check(effects.Done.Count == 8 && effects.Done.Select(e => e.Id).Distinct().Count() == 8, "eight distinct actions");
        effects.Done.Clear();
        await Ask("Open Chrome and Notepad and write buy milk then open Paint");
        Check(effects.Done.Single().Text == "Open Chrome" && effects.Drafts.Single() == "buy milk then open Paint",
            "final Notepad body is literal after another launch");
        effects.Done.Clear();
        await Ask("Open Chrome and search for tea and coffee then open Notepad and write meeting at 3");
        Check(effects.Done.Single().Text.EndsWith("q=tea%20and%20coffee") && effects.Drafts.Last() == "meeting at 3",
            "search and draft, different arguments");
        effects.Done.Clear();
        await Ask("Open Chrome and search for one then search for two");
        Check(effects.Done.Select(e => e.Text.Split('=').Last()).SequenceEqual(new[] { "one", "two" }), "two searches in the chosen browser");
        effects.Done.Clear();
        await Ask("Open Paint and then open Calculator and display one thousand and five then open Notepad");
        Check(effects.Done.Select(e => e.Effect).SequenceEqual(new[] { AssistantEffect.Paint, AssistantEffect.Notepad }) &&
            calc.Completed.Last().Answer == 1005, "word number kept inside multi-action plan");
        effects.Done.Clear();
        await Ask("Open Chrome and search for weather then remind me in five minutes to call Alex and Sam");
        Check(effects.Done.Single().Effect == AssistantEffect.WebSearch && host.Current.Reminders.Single().Text == "call Alex and Sam",
            "reminder body is literal");
        effects.Done.Clear();
        foreach (var prompt in new[] {
            "Open Chrome and search", "Open Chrome and search for", "Open Chrome and search my clipboard",
            "Open Paint and search ChatGPT", "Open Chrome and search ChatGPT then delete files",
            "Open Chrome and search Bing then open cmd.exe", "Open Chrome and run this script",
            "Open Chrome and search for " + new string('z', 401),
            "Open Chrome, Paint, Calculator, notebook, Brave, Settings, Excel, Word and VS Code",
            "Open Chrome and search ChatGPT then calculate 7 divided by zero",
            "Open Chrome and search ChatGPT and open unknownApp"
        })
        {
            await Ask(prompt);
            Check(effects.Done.Count == 0 && calc.Completed.Count == 2 && effects.Drafts.Count == 2 &&
                host.Current.PendingApprovalId == null && writer.Last == null, "no prefix executed: " + prompt[..Math.Min(55, prompt.Length)]);
        }
        foreach (var prompt in new[] { "How do I open Chrome and search ChatGPT?", "Don't open Chrome and search ChatGPT.",
            "Explain how to open Notepad and Chrome", "What is Chrome?" })
        {
            await Ask(prompt);
            Check(effects.Done.Count == 0 && host.Current.PendingApprovalId == null, "question or negation stays local");
        }
        var reviewed = new AssistantInput("Open Chrome and search for test and open Paint", "", "");
        await host.RunAsync(new(Request.SendPrompt, reviewed), default);
        Check(host.Current.PendingApprovalId != null && host.Current.Conversation.Contains("https://www.google.com/search?q=test") &&
            effects.Done.Count == 0, "review mode shows actual search destination");
        await host.RunAsync(new(Request.CancelTask), default);
        await host.RunAsync(new(Request.AskAssistant, reviewed with { Source = "private source" }), default);
        Check(effects.Done.Count == 0 && host.Current.PendingApprovalId == null, "no search of source data");
        await host.RunAsync(new(Request.SaveRoutine, new Routine("untrusted", [new("Search Chrome", "data")])), default);
        Check(host.Current.Routines.Count == 0, "search is not a generic saved launch step");
        await ConcurrencyChecks(folder, models);
    }

    sealed class PendingLaunch : IAssistantActions
    {
        public string NotesDirectory => "Unused";
        public List<string> Started { get; } = [];
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Execute(AssistantEffect effect, string content, string id) => throw new InvalidOperationException();
        public async Task LaunchAsync(AssistantEffect effect, string target, string parameter, string id, CancellationToken token)
        {
            Started.Add(target);
            First.TrySetResult();
            if (target == "Open Calculator") throw new IOException("fixture");
            if (target == "Open Paint") await Release.Task.WaitAsync(token);
        }
    }

    static async Task ConcurrencyChecks(string folder, Models models)
    {
        foreach (string mode in new[] { "parallel", "ordered", "cancel", "failure" })
        {
            var device = new Fixture();
            var probe = new PendingLaunch();
            using var host = new Host(new LocalStore(Path.Combine(folder, mode)), models, device, device, device,
                new Immediate(), new TestWriter(), probe, new FakeWindows(), new TestCalculator());
            string words = mode switch
            {
                "ordered" => "Open Paint then open Notepad",
                "failure" => "Open Paint and Calculator and Notepad and wait one second and open Settings",
                _ => "Open Paint and Notepad"
            };
            var run = host.RunAsync(new(Request.AskAssistant, new AssistantInput(words, "", "")), default);
            await probe.First.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (mode == "ordered")
                Check(probe.Started.Count == 1 && !run.IsCompleted, "then waits for first launch");
            else
                Check(probe.Started.Contains("Open Notepad") && !run.IsCompleted, "independent launch starts before the first completes");
            if (mode == "cancel") await host.RunAsync(new(Request.CancelTask), default);
            probe.Release.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
            Check(!host.Active && !probe.Started.Contains("Open Settings"), "no pending work after " + mode);
            if (mode == "failure") Check(host.Current.TaskInfo.Contains("Open Calculator") &&
                host.Current.TaskInfo.Contains("2 of 5"), "partial failure names the failed app and skips later steps");
            else if (mode != "cancel") Check(probe.Started.Count == 2, "both launches sent once");
        }
    }

    // These two opt-in tests never run during normal tests or CI.
    static async Task MultiLive(string folder, bool search)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var device = new Fixture();
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(folder), models, device, device, device, new Immediate(), writer);
        static bool Visible(string processName)
        {
            bool seen = false;
            foreach (var p in Process.GetProcessesByName(processName))
                using (p)
                    try { seen |= !p.HasExited && p.MainWindowHandle != IntPtr.Zero && p.Responding; }
                    catch (InvalidOperationException) { }
            return seen;
        }
        string[] targets = ["notepad", "mspaint", "CalculatorApp"];
        if (!search && targets.Any(Visible)) throw new InvalidOperationException("An app is already open. Live launch check skipped.");
        var text = search ? ChromeSearch : "Open notebook and Paint and Calculator and calculate five times six";
        var timer = Stopwatch.StartNew();
        var run = host.RunAsync(new(Request.AskAssistant, new AssistantInput(text, "", "")), default);
        bool allVisible = false;
        if (!search)
        {
            string? last = null;
            for (int i = 0; i < 130; i++)
            {
                var present = targets.Where(Visible).ToArray();
                string status = string.Join(", ", present);
                if (status != last) Console.WriteLine($"After {timer.ElapsedMilliseconds} ms visible and responding: [{status}]");
                last = status;
                allVisible |= present.Length == targets.Length;
                if (run.IsCompleted && allVisible) break;
                await Task.Delay(125);
            }
        }
        await run;
        Console.WriteLine(text + " · " + host.Current.TaskInfo);
        Check(writer.Last == null && host.Current.PendingApprovalId == null && !host.Active, "live execution");
        if (search)
        {
            Check(host.Current.TaskInfo.Contains("Requested a search in Chrome") && Visible("chrome"), "Chrome launch request");
            return;
        }
        Check(allVisible && host.Current.TaskInfo.Contains("Finished all 3") &&
            host.Current.Conversation.Contains("5 × 6 = 30"), "three visible Windows apps and verified calculation");
    }
}
