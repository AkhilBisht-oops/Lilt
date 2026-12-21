using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Contracts;

namespace Backend.Tests;

static partial class Program
{
    // Opt-in only. Adds two new unsaved test tabs. Never passed by CI.
    static async Task PadPair(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var f = new Fixture();
        using var host = new Host(new LocalStore(folder), models, f, f, f, new Immediate(), new TestWriter());
        foreach (string phrase in new[] { "Lilt sample one", "Lilt sample two" })
        {
            await host.RunAsync(new(Request.AskAssistant, new AssistantInput("Open Notepad and type " + phrase, "", "")), default);
            Console.WriteLine(host.Current.TaskInfo);
            Check(host.Current.TaskInfo.Contains("Entered the text") && host.Current.PendingApprovalId == null, "fresh tab");
        }
    }

    // Opt-in only. This exercises Windows playback controls on a real session.
    static async Task PlayPause(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var f = new Fixture();
        using var host = new Host(new LocalStore(folder), models, f, f, f, new Immediate(), new TestWriter());
        async Task Ask(string words)
        {
            await host.RunAsync(new(Request.AskAssistant, new AssistantInput(words, "", "")), default);
            Console.WriteLine(host.Current.TaskInfo);
            Check(host.Current.TaskInfo.Contains("Verified Spotify"), words);
        }
        try { await Ask("Play Spotify"); await Task.Delay(1000); }
        finally { await Ask("Pause Spotify"); }
    }

    static async Task ServiceChecks(string folder, string? profile = null)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "ServiceModels"), http);
        var f = new Fixture();
        var effects = new ActionRecorder();
        var writer = new WorkspaceWriter();
        using var host = new Host(new LocalStore(Path.Combine(folder, "Services")), models, f, f, f, new Immediate(),
            profile == null ? writer : new LocalWriter(profile), effects, new FakeWindows(), new TestCalculator());
        AssistantInput input = new("", "", "");
        async Task Ask(string command, string source = "")
        {
            input = new(command, source, "");
            effects.Done.Clear(); effects.Drafts.Clear();
            await host.RunAsync(new(Request.AskAssistant, input), default);
        }
        Task Approve() => host.RunAsync(new(Request.Authorise, new AssistantApproval(host.Current.PendingApprovalId!, input)), default);
        async Task Reset()
        {
            await host.RunAsync(new(Request.CancelTask), default);
            effects.Done.Clear(); effects.Drafts.Clear();
        }
        const string mail = "open Chrome and open mail in a Chrome and write an email to google about job";
        if (profile == null) writer.Results.Enqueue("Dear Google team,\nCan you share your current vacancies?");
        await Ask(mail);
        Console.WriteLine(host.Current.TaskInfo + "\n" + host.Current.Conversation);
        Check(effects.Done.Count == 0 && host.Current.PendingApprovalId != null &&
            host.Current.Conversation.Contains("Gmail draft via Chrome") && host.Current.Conversation.Contains("address for google"),
            "spoken mail in a Chrome becomes one reviewed Gmail draft with unresolved name");
        var ticket = new AssistantApproval(host.Current.PendingApprovalId!, input);
        await Approve();
        var url = effects.Done.Single().Text;
        Check(url.StartsWith("https://mail.google.com/mail/?view=cm&fs=1&to=&su=") && url.Contains("&body=") &&
            host.Current.TaskInfo.Contains("Nothing sent") && host.Current.Conversation.Length > 10, "no invented Gmail recipient or send");
        await Reject<InvalidOperationException>(() => host.RunAsync(new(Request.Authorise, ticket), default), "no replay of browser draft");
        await Reset();

        if (profile == null) writer.Results.Enqueue("Can we move the meeting to Monday?");
        await Ask("Open YouTube, play Spotify, then write a message to Riya on WhatsApp about moving the meeting to Monday");
        Console.WriteLine(host.Current.TaskInfo + "\n" + host.Current.Conversation);
        Check(host.Current.PendingApprovalId != null && effects.Done.Count == 0 && host.Current.Conversation.Contains("Riya") &&
            host.Current.Conversation.Contains("Spotify") && host.Current.Conversation.Contains("Monday"), "mixed voice request prepared");
        await Approve();
        Check(effects.Done.Count == 3 && effects.Done[1].Effect == AssistantEffect.Service &&
            effects.Done[2].Text.StartsWith("https://wa.me/?text=") && !effects.Done[2].Text.Contains("phone="),
            "named contact requires a picker and verified media precedes message");
        await Reset();
        if (profile != null) return;

        await Ask("Open WhatsApp and write a message to +1 202 555 0101 saying Hello & welcome #1");
        Check(host.Current.Conversation.Contains("+12025550101"), "explicit international recipient");
        await Approve();
        Check(effects.Done.Single().Text == "https://wa.me/12025550101?text=Hello%20%26%20welcome%20%231", "encode WhatsApp body");
        await Ask("Email alex+test@example.org saying Hi &bcc=other@example.org");
        await Approve();
        Check(effects.Done.Single().Text.Contains("to=alex%2Btest%40example.org") &&
            !effects.Done.Single().Text.Contains("&bcc="), "only one explicit recipient");
        await Ask("Remember that Mira’s WhatsApp number is +1 202 555 0123");
        await Ask("Write a WhatsApp message to Mira saying Please save the file then open Documents");
        Check(host.Current.PendingApprovalId != null && host.Current.Conversation.Contains("Mira · +12025550123") &&
            effects.Done.Count == 0, "explicit session contact appears in preview");
        await Approve();
        Check(effects.Done.Single().Text == "https://wa.me/12025550123?text=Please%20save%20the%20file%20then%20open%20Documents",
            "literal words never execute and remembered number is used only after review");
        await Reset();
        await Ask("WhatsApp Mira saying hello");
        await Approve();
        Check(effects.Done.Single().Text == "https://wa.me/?text=hello", "clearing the session forgets the contact");
        await Ask("Open mail in a Chrome");
        Check(effects.Done.Single().Text == "https://mail.google.com/mail/", "Gmail inbox in requested browser");
        effects.NoPlayback = true;
        await Ask("Open YouTube then play Spotify then WhatsApp Mira saying Happy birthday");
        await Approve();
        Check(effects.Done.Count == 2 && effects.Done.Last().Text == "https://wa.me/?text=Happy%20birthday" &&
            host.Current.TaskInfo.Contains("Unconfirmed") && host.Current.TaskInfo.Contains("Requested WhatsApp draft"),
            "unavailable playback does not block an independently reviewed message");
        effects.NoPlayback = false;
        await Ask("Retry remaining steps");
        Check(!host.Current.Conversation.Contains("WhatsApp") && !host.Current.Conversation.Contains("YouTube"),
            "retry cannot duplicate browser or WhatsApp");
        await Approve();
        Check(effects.Done.Count == 1 && effects.Done.Single().Text == "" && host.Current.TaskInfo.Contains("Verified Spotify"),
            "retry playback in isolation");
        await Ask("Open Spotify then play Spotify then open Documents");
        Check(effects.Done.Count == 2 && host.Current.TaskInfo.Contains("Verified Spotify") && effects.Done.Last().Text == "Open Documents",
            "launch and play coalesce");
        await Ask("Pause Spotify");
        Check(host.Current.TaskInfo.Contains("Verified Spotify is paused"), "pause specific session");
        await Ask("Play piano music on Spotify");
        Check(effects.Done.Single().Text == "https://open.spotify.com/search/piano%20music" &&
            !host.Current.TaskInfo.Contains("Verified"), "query is a search, not playback");
        writer.Results.Enqueue("I am interested in the analyst position.");
        await Ask("Apply for a data analyst job at Example Corp");
        Console.WriteLine(host.Current.TaskInfo);
        Check(effects.Done.Single().Text.StartsWith("https://www.linkedin.com/jobs/search/?keywords=data%20analyst") &&
            host.Current.Conversation.Contains("interested"), "job search and reusable draft");
        await Ask("Email it to hiring@example.org");
        Check(effects.Done.Count == 0 && host.Current.Conversation.Contains("analyst position"), "reuse previous application without regenerating");
        await Approve();
        Check(effects.Done.Single().Text.Contains("hiring%40example.org"), "use only explicit address");
        await Reset();

        foreach (string bad in new[] { "Open Chrome then email a@b.example&to=bad@example.org saying Hello",
            "Play Spotify then delete all files", "WhatsApp +123 saying hello", "Write an email to bob@example.org saying hello then send it",
            "Open Gmail then submit the application", "Open Spotify then open MissingApp" })
        {
            await Ask(bad);
            Check(effects.Done.Count == 0 && host.Current.PendingApprovalId == null, "reject unsupported plan: " + bad);
        }
        writer.Results.Enqueue("This is an answer.");
        await Ask("How can I play Spotify and open Gmail?");
        Check(effects.Done.Count == 0 && host.Current.PendingApprovalId == null, "question has no service effects");
        writer.Results.Enqueue("No changes.");
        await Ask("Never play Spotify");
        Check(effects.Done.Count == 0 && host.Current.PendingApprovalId == null, "negated action");
        await Reset();
        writer.Results.Enqueue("Here is my application.");
        effects.BlankAvailable = false;
        await Ask("open Chrome and search LinkedIn job for data analyst then draft a short application for that role in Notepad then open Documents");
        Console.WriteLine(host.Current.TaskInfo);
        Check(effects.Done.Count == 2 && effects.Done.Last().Text == "Open Documents" &&
            host.Current.TaskInfo.Contains("Unconfirmed") && host.Current.Conversation == "Here is my application.",
            "independent Documents launch survives missing blank tab");
        effects.BlankAvailable = true;
        await Ask("Retry remaining steps");
        await Approve();
        Check(effects.Done.Count == 0 && effects.Drafts.Single() == "Here is my application.", "retry only missing draft");
        await Reset();
        string contact = "First name: Sam\nLast name: Example\nEmail: sam@example.org\nPhone: +12025550101";
        await Ask("Fill this job application", contact);
        Console.WriteLine(host.Current.TaskInfo);
        Check(host.Current.PendingApprovalId != null && host.Current.ApprovalLabel == "Fill reviewed fields" &&
            host.Current.Conversation.Contains("Sam Example") && !host.Current.Conversation.Contains("12025550101") &&
            effects.Filled.Count == 0, "preview only unique fields and never enter data before approval");
        effects.Page = effects.Page with { Id = "tab-2" };
        await Approve();
        Check(effects.Filled.Count == 0 && host.Current.TaskInfo.Contains("stopped"), "abort when page changed");
        await Ask("Apply for this job", contact);
        await Approve();
        Check(effects.Filled.SequenceEqual(new[] { ("1", "Sam Example"), ("2", "sam@example.org") }) &&
            host.Current.TaskInfo.Contains("Nothing submitted") && !host.Current.RoutineLog.Contains("sam@example.org"),
            "verify exact values, omit duplicate fields, no submit or data in log");
        await Ask("Fill this application", "Password: banana");
        Check(host.Current.PendingApprovalId == null, "no unsupported application fields");
        await Ask("Fill this job application", "First name: A\nFirst name: B");
        Check(host.Current.PendingApprovalId == null, "reject duplicate values");
        effects.Page = effects.Page with { Url = "https://jobs.lever.co.example.org/a/b/apply" };
        await Ask("Apply for this job", contact);
        Check(host.Current.PendingApprovalId == null, "reject a deceptive job host");
        await Ask("Apply for this job");
        Check(host.Current.TaskInfo.Contains("Source text") && effects.Done.Count == 0, "guide missing details");
        Console.WriteLine("Verified service plans, recipient handling, drafts, playback dispatch, job preparation and recovery.");
    }
}
