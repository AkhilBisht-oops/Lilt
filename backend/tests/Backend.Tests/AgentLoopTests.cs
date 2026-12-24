using System.IO;
using System.Net;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    sealed class TestCatalog : IAppCatalog
    {
        public AppRegistration[] Entries = [new("Studio Desk", "Vendor.StudioDesk")];
        public List<AppRegistration> Started = [];
        public AppRegistration[] Read() => Entries;
        public void Activate(AppRegistration app) => Started.Add(app);
    }

    static async Task CatalogChecks()
    {
        var entries = await Task.Run(new WindowsAppCatalog().Read);
        Check(entries.Length > 0 && entries.All(WindowsAppCatalog.Eligible), "read eligible registered apps");
        Console.WriteLine($"Windows catalog verified · {entries.Length} eligible registrations. Nothing launched.");
    }

    static async Task AgentLoopChecks(string folder, Models models)
    {
        var voice = new Fixture();
        var api = new SimulatedOpenAI();
        var catalog = new TestCatalog();
        var windows = new FakeWindows();
        var fx = new ActionRecorder();
        var calculator = new TestCalculator();
        using var host = new Host(new LocalStore(Path.Combine(folder, "AgentLoop")), models, voice, voice, voice,
            new Immediate(), new TestWriter(), fx, windows, calculator, new OfflineFixtureBrain())
            { Cloud = new OnlineModel(api), AppCatalog = catalog };
        AssistantInput current = new("", "", "");
        Task<string> Ask(string text, string source = "") =>
            host.RunAsync(new(Request.AskAssistant, current = new(text, source, "")), default);
        Task<string> Do(Request key, object? payload = null) => host.RunAsync(new(key, payload), default);
        Task<string> Approve() => Do(Request.Authorise, new AssistantApproval(
            host.Current.PendingApprovalId ?? throw new InvalidOperationException("Missing approval: " + host.Current.TaskInfo), current));

        Check(!WindowsAppCatalog.ValidName("PowerShell") && !WindowsAppCatalog.ValidName(@"C:\files\app.exe") &&
            !WindowsAppCatalog.ValidName("app --flag /file") &&
            !WindowsAppCatalog.Eligible(new("Example", "abc/def")) && !WindowsAppCatalog.ValidName("Chrome"),
            "no commands, protocol overrides or executable paths in Start app tool");
        await Ask("Open Studio Desk and Paint");
        Check(host.Current.PendingApprovalId != null && catalog.Started.Count == 0 && api.Inputs.Count == 0,
            "registered apps require review even offline");
        await Approve();
        Check(catalog.Started.Count == 1 && fx.Done.Single().Effect == AssistantEffect.Paint, "offline app group launched");
        catalog.Started.Clear();
        fx.Done.Clear();
        using var key = FixtureKey();
        api.Return("reply", "OK");
        await Do(Request.ConnectOnline, key);
        api.Return("reply", "Done, I opened it.");
        api.Plan(("open","Paint"));
        await Ask("Open Paint");
        Check(fx.Done.Single().Effect == AssistantEffect.Paint && api.Inputs.Last().Contains("executes nothing"),
            "a text-only claim does not complete an action request");
        fx.Done.Clear();
        api.Plan(("open_installed","Studio Desk"), ("open","Documents"));
        await Ask("Launch Studio Desk and Documents");
        Check(host.Current.PendingApprovalId != null && host.Current.Conversation.Contains("Studio Desk") &&
            !api.Inputs.Any(t => t.Contains("Vendor.StudioDesk")), "no registration IDs shared, exact app previewed");
        catalog.Entries = [new("Studio Desk","Vendor.Replacement")];
        await Approve();
        Check(catalog.Started.Count == 0 && fx.Done.Count == 0 && host.Current.TaskInfo.Contains("Unconfirmed"),
            "Windows registration change invalidates launch");
        catalog.Entries = [new("Studio Desk","Vendor.One"), new("Studio Desk","Vendor.Two")];
        api.Plan(("open_installed","Studio Desk"));
        await Ask("Open Studio Desk");
        Check(host.Current.PendingApprovalId == null && catalog.Started.Count == 0, "ambiguous registration rejected");
        api.Plan(("open_installed","Studio Desk"));
        api.Return("clarify","Which program?");
        await Ask("Open my presentation app");
        Check(host.Current.PendingApprovalId == null && catalog.Started.Count == 0, "no invented app names");
        api.Plan(("open","Paint"), ("remind","15 Check the design"));
        await Ask("Open Paint and remind me in 15 minutes to check the design");
        Check(host.Current.PendingApprovalId != null && fx.Done.Count == 0, "reminder needs review");
        await Approve();
        Check(host.Current.Reminders.Single().Text == "Check the design" && fx.Done.Count == 1, "reminder and local app");
        fx.Done.Clear();

        api.Plan(("compose","Dear team, I am applying for the internship."), ("notepad",""));
        await Ask("Open Notepad and write a short application letter for an internship");
        Check(fx.Drafts.Single().StartsWith("Dear team"), "author the requested document instead of copying the task");
        fx.Drafts.Clear();
        int beforeLiteral = api.Inputs.Count;
        await Ask("Open Notepad and type PRIVATE-LOCAL-TEXT");
        Check(api.Inputs.Count == beforeLiteral && fx.Drafts.Single() == "PRIVATE-LOCAL-TEXT", "literal typing stays local");
        fx.Drafts.Clear();
        api.Return("reply","सुप्रभात");
        await Ask("Say good morning in हिंदी");
        Check(api.Inputs.Last().Contains("हिंदी") && !api.Inputs.Last().Contains("PRIVATE-LOCAL-TEXT"),
            "readable Hindi model input without literal history");
        api.Return("act","",("calculate","45*3"));
        api.Plan(("calculate","45*3"), ("notepad",""));
        api.Plan(("compose","Total {{result}}"), ("notepad",""));
        await Ask("Use Calculator for 45 times 3 then write a total in Notepad");
        Check(calculator.Completed.Count == 1 && api.Inputs[^2].Contains("Verified in Calculator") &&
            api.Inputs[^1].Contains("Omit completed") && fx.Drafts.Single() == "Total 45 × 3 = 135" &&
            host.Current.TaskInfo.Contains("Verified in Calculator"), "observe execution, reject replay, then deliver verified result");
        fx.Drafts.Clear();
        calculator.Completed.Clear();
        api.Return("act","",("calculate","31*3"));
        api.Replies.Enqueue((HttpStatusCode.TooManyRequests, "bad"));
        await Ask("Use Calculator for 31 times 3 then write a total in Notepad");
        Check(calculator.Completed.Count == 1 && fx.Drafts.Count == 0 && host.Current.TaskInfo.Contains("93") &&
            !host.Current.TaskInfo.Contains("No app actions ran"), "partial progress when next decision fails");
        api.Return("act","",("open","Paint"));
        await Ask("Open Paint then open Documents");
        Check(fx.Done.Count == 1 && host.Current.TaskInfo.Contains("couldn’t verify Paint"),
            "missing window stops downstream actions");
        fx.Done.Clear();
        api.Return("act","",("open","Notepad"));
        api.Return("reply","Open it from Start.");
        await Ask("How do I open Notepad?");
        Check(fx.Done.Count == 0 && !host.Current.IsPlan, "intermediate action for a question denied");

        await Do(Request.ToggleWeb);
        int at = api.Inputs.Count;
        api.Return("observe","",("research_web","Public transport report"));
        await Ask("Research public transport and write a brief in Notepad", "Attached context");
        Check(host.Current.IsResearchQuery && api.Inputs.Count == at + 1 && host.Current.Conversation == "Public transport report",
            "pending public query only, no search until approval");
        var stale = new AssistantApproval(host.Current.PendingApprovalId!, current);
        await Do(Request.CancelTask, "cancel");
        try { await Do(Request.Authorise, stale); } catch (InvalidOperationException) { }
        Check(api.Inputs.Count == at + 1 && host.Current.PendingApprovalId == null, "stale research approval cannot run");
        api.Return("observe","",("research_web","Public transport report"));
        await Ask("Research public transport and write a brief in Notepad", "Attached context");
        api.Findings("42 electric buses entered service. ");
        api.Plan(("compose","42 electric buses entered service."), ("notepad",""));
        await Approve();
        Check(api.Inputs[^2] == "Public transport report" && api.Inputs[^1].Contains("42 electric buses") &&
            host.Current.Findings.Any(s => s.Url == "https://example.org/report"), "isolated research request and cited result");
        Check(host.Current.PendingApprovalId != null && !host.Current.IsResearchQuery && fx.Drafts.Count == 0,
            "research never grants permission for a subsequent action");
        await Approve();
        Check(fx.Drafts.Single() == "42 electric buses entered service." && host.Current.Findings.Count > 0,
            "research informs the approved draft");
        fx.Drafts.Clear();

        api.Return("observe","",("research_web","city transit updates"));
        await Ask("What are the latest city transit updates?");
        api.Findings("Sample ", "file:///C:/private");
        await Approve();
        Check(host.Current.Findings.Count == 0 && host.Current.PendingApprovalId == null &&
            host.Current.TaskInfo.Contains("citation") && fx.Done.Count == 0, "no unsafe citation or fabricated sources");
        api.Return("observe","",("research_web","public briefing"));
        await Ask("Research a public briefing");
        api.Replies.Enqueue((HttpStatusCode.TooManyRequests, "sensitive billing information"));
        await Approve();
        Check(!host.Current.TaskInfo.Contains("sensitive") && host.Current.PendingApprovalId == null,
            "search failures disclose no provider details");
        api.Return("observe","",("research_web","public briefing"));
        await Ask("Research a public briefing");
        await Do(Request.ToggleWeb);
        Check(host.Current.PendingApprovalId == null && host.Current.Findings.Count == 0, "web toggle revokes query");

        Check(api.ValidRequests && api.Replies.Count == 0 && voice.Inserted == 0, "loop test stayed isolated");
    }
}
