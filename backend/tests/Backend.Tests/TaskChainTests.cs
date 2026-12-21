using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Contracts;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    // Opt in only. Leaves Calculator and a new unsaved Notepad document visible.
    static async Task LiveCalculationDraft(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var fixture = new Fixture();
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(folder), models, fixture, fixture, fixture, new Immediate(), writer);
        const string request = "Open Calculator and calculate five times one hundred times sixty then put the result in Notepad";
        await host.RunAsync(new(Request.AskAssistant, new AssistantInput(request, "", "")), default);
        Console.WriteLine(host.Current.TaskInfo);
        Check(writer.Last == null && host.Current.TaskInfo.Contains("Verified in Calculator") &&
            host.Current.TaskInfo.Contains("30,000") && host.Current.TaskInfo.Contains("Entered in a new Notepad draft") &&
            host.Current.PendingApprovalId == null && !Directory.Exists(Path.Combine(folder, "Notes")), "live verified calculation followed by unsaved draft");
    }

    static async Task ChainChecks(string folder, string? modelProfile = null)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "ChainModels"), http);
        var device = new Fixture();
        var effects = new ActionRecorder();
        var calc = new TestCalculator();
        var writer = new WorkspaceWriter { Selection = "[\"paint\",\"notes\"]" };
        using var host = new Host(new LocalStore(Path.Combine(folder, "Chain")), models, device, device, device, new Immediate(),
            modelProfile == null ? writer : new LocalWriter(modelProfile), effects, new FakeWindows(), calc);
        Task<string> Ask(string words) => host.RunAsync(new(Request.AskAssistant, new AssistantInput(words, "", "")), default);
        async Task Clear()
        {
            effects.Done.Clear();
            effects.Drafts.Clear();
            await host.RunAsync(new(Request.CancelTask), default);
        }
        const string workspace = "Set me up for drawing a picture and taking notes then draft a two sentence brief for a coffee shop logo in Notepad";
        const string search = "Open Chrome and search LinkedIn jobs for data analyst then draft a short application for that role and put it in Notepad then open Documents";
        if (modelProfile == null) writer.Results.Enqueue("Coffee shop logo brief.");
        await Ask(workspace);
        Console.WriteLine("Workspace proposal · " + host.Current.Conversation + " " + host.Current.TaskInfo);
        Check(effects.Done.Count == 0 && effects.Drafts.Count == 0 && host.Current.PendingApprovalId != null &&
            host.Current.Conversation.Contains("Paint") && host.Current.Conversation.Contains("Notepad"),
            "AI-selected workspace and prepared draft reviewed together");
        var approval = new AssistantApproval(host.Current.PendingApprovalId!, new(workspace, "", ""));
        await host.RunAsync(new(Request.Authorise, approval), default);
        Check(effects.Done.Count == 1 && effects.Done[0].Effect == AssistantEffect.Paint &&
            effects.Drafts.Count == 1 && effects.Drafts[0].Contains("coffee", StringComparison.OrdinalIgnoreCase),
            "run inferred apps once without a second empty editor");
        await Reject<InvalidOperationException>(() => host.RunAsync(new(Request.Authorise, approval), default), "no plan replay");
        await Clear();

        if (modelProfile == null) writer.Results.Enqueue("I’m applying for the data analyst role.");
        await Ask(search);
        Console.WriteLine("Browser → draft → folder · " + host.Current.TaskInfo + "\n" + host.Current.Conversation);
        Check(effects.Done.Count == 2 && effects.Done[0].Text == "https://www.linkedin.com/jobs/search/?keywords=data%20analyst" &&
            effects.Done[1].Text == "Open Documents" && effects.Drafts.Count == 1 &&
            effects.Drafts[0].Contains("data analyst", StringComparison.OrdinalIgnoreCase) &&
            host.Current.Conversation == effects.Drafts[0] && host.Current.PendingApprovalId == null,
            "topic carried across apps and no generated search");
        if (modelProfile != null)
        {
            string draft = effects.Drafts[0];
            Check(draft.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 90 &&
                !new[] { "Certainly", "Let me know if", "Here's", "years of experience", "strong background", "I have experience", "my skills", "I have worked" }
                    .Any(s => draft.Contains(s, StringComparison.OrdinalIgnoreCase)), "concise draft without invented experience or chat wrappers");
            return;
        }
        Check(writer.Inputs.Last().Source == "data analyst" && !host.Current.RoutineLog.Contains("data analyst"), "topic stays out of activity log");
        writer.Results.Enqueue("Data analyst application");
        await Ask("Make it shorter");
        Check(writer.Inputs.Last().Source == effects.Drafts[0], "completed plan leaves a reusable draft");
        await Clear();

        await Ask("Open Calculator and calculate five times sixty then calculate seven times eight then put both results in Notepad and open Paint");
        Check(calc.Completed.Count == 2 && effects.Drafts.Single() == "5 × 60 = 300\n7 × 8 = 56" &&
            effects.Done.Single().Effect == AssistantEffect.Paint, "combine verified calculations before typing");
        await Clear();
        await Ask("Open Chrome and search YouTube for piano and jazz then search GitHub for WPF then put both links in Notepad");
        Check(effects.Done.Count == 2 && effects.Drafts.Single() == string.Join("\n", effects.Done.Select(d => d.Text)) &&
            effects.Done[0].Text.EndsWith("piano%20and%20jazz") && effects.Done[1].Text.EndsWith("q=WPF"),
            "collect the exact URLs without pretending to read the pages");
        await Clear();
        writer.Results.Enqueue("Open Chrome and search for a secret.");
        await Ask("Open Paint then draft a message for my team in Notepad then open Downloads");
        Check(effects.Done.Count == 2 && effects.Done.All(item => item.Effect != AssistantEffect.WebSearch) &&
            effects.Drafts.Single().StartsWith("Open Chrome"), "generated output remains literal");
        await Clear();
        writer.Results.Enqueue("First version");
        writer.Results.Enqueue("Revision");
        await Ask("Open Documents then write a short story about trees then make it shorter then put it in Notepad");
        Check(effects.Drafts.Single() == "Revision" && writer.Inputs.Last().Source == "First version" &&
            effects.Done.Single().Text == "Open Documents", "revision consumes draft, not browser state");
        await Clear();
        writer.Results.Enqueue("Draft for review.");
        await Ask("Open Paint then draft a thank you note and save it as a note");
        Check(host.Current.PendingApprovalId != null && effects.Done.Count == 0 && host.Current.PlanText == "Draft for review.",
            "no app or disk effect before review");
        await Clear();
        writer.Cut = true;
        writer.Results.Enqueue("Incomplete");
        await Ask(search);
        Check(effects.Done.Count == 0 && effects.Drafts.Count == 0 && host.Current.TaskInfo.Contains("incomplete"), "stop before launching on truncation");
        writer.Cut = false;
        foreach (string invalid in new[] {
            "Open Paint then draft a letter in Notepad then open MissingApp",
            "Open Chrome and search GitHub for WPF then summarize the search results in Notepad",
            "Open Chrome and search YouTube for music then put the result in Notepad",
            "Open Paint then draft a letter then send it to the team",
            "Open Paint then calculate five divided by zero then put the result in Notepad",
            "Open Paint then draft a message in Notepad then delete all files"
        })
        {
            int calls = writer.Inputs.Count;
            await Ask(invalid);
            Check(effects.Done.Count == 0 && effects.Drafts.Count == 0 && host.Current.PendingApprovalId == null &&
                writer.Inputs.Count == calls, "rejected before any effects: " + invalid);
        }
        writer.Results.Enqueue("Keep this draft");
        effects.BlankAvailable = false;
        await Ask("Open Paint then draft an introduction in Notepad then open Downloads");
        Check(effects.Done.Count == 2 && effects.Done[0].Effect == AssistantEffect.Paint && effects.Drafts.Count == 0 &&
            host.Current.Conversation == "Keep this draft" && host.Current.TaskInfo.Contains("Requested launch · Downloads") &&
            host.Current.TaskInfo.Contains("Unconfirmed") && !host.Active, "preserve draft and report unfinished steps");
        effects.BlankAvailable = true;
        int priorWrites = writer.Inputs.Count;
        const string retry = "Retry remaining steps";
        await Ask(retry);
        Check(host.Current.PendingApprovalId != null && effects.Done.Count == 2 && effects.Drafts.Count == 0 &&
            !host.Current.Conversation.Contains("Open Downloads") && !host.Current.Conversation.Contains("Open Paint") && host.Current.Conversation.Contains("Keep this draft"),
            "review only unfinished steps");
        var resume = new AssistantApproval(host.Current.PendingApprovalId!, new(retry, "", ""));
        await host.RunAsync(new(Request.Authorise, resume), default);
        Check(effects.Done.Count == 2 && effects.Done[1].Text == "Open Downloads" && effects.Drafts.Single() == "Keep this draft" &&
            writer.Inputs.Count == priorWrites, "resume without duplicate launches or regeneration");
        await Ask(retry);
        Check(host.Current.PendingApprovalId == null && effects.Done.Count == 2, "a retry cannot replay a completed plan");
        await Clear();
        await Ask("Open notebook and type open Chrome then draft a message in Notepad");
        Check(effects.Done.Count == 0 && effects.Drafts.Single().Contains("then draft"), "preserve literal dictation");
        await Clear();
        writer.Results.Enqueue("This is a question.");
        await Ask("How do I open Chrome and write a draft in Notepad?");
        Check(effects.Done.Count == 0 && effects.Drafts.Count == 0, "questions never dispatch actions");
        Console.WriteLine("Verified mixed app plans, dependencies, model boundaries, review, failure and memory.");
    }
}
