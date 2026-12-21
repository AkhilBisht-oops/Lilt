using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

public interface IWorkspacePlanner
{
    Task<WritingResult> SuggestAsync(string goal, string options, CancellationToken token);
}

public sealed partial class Host
{
    // Keep the planner's vocabulary separate from the command language.
    // It can suggest a set of apps, never paths, arguments, queries or content.
    static readonly (string Id, string Name, string Purpose)[] WorkspaceTools =
    [
        ("notes", "Notepad", "plain text, jot down notes"),
        ("calculator", "Calculator", "arithmetic, totals"),
        ("paint", "Paint", "draw a sketch or diagram"),
        ("files", "File Explorer", "browse files"),
        ("downloads", "Downloads", "downloaded files"),
        ("documents", "Documents", "documents folder"),
        ("pictures", "Pictures", "photos folder"),
        ("word", "Word", "write formatted documents"),
        ("excel", "Excel", "spreadsheets and budgets"),
        ("slides", "PowerPoint", "make slides and presentations"),
        ("code", "VS Code", "programming"),
        ("ide", "Antigravity IDE", "programming in Antigravity"),
        ("chrome", "Chrome", "web browsing and research"),
        ("edge", "Edge", "web browsing in Edge"),
        ("firefox", "Firefox", "web browsing in Firefox"),
        ("brave", "Brave", "web browsing in Brave")
    ];

    static readonly Regex WorkspaceGoal = new(
        @"^(?:(?:set|setting) (?:me|us) up (?:for|to)|(?:get|make) (?:me|us) ready (?:for|to)|(?:set up|prepare|organize|arrange) (?:my |a |the )?(?:workspace|desktop|apps|tools|work space) (?:for|to)|(?:open|choose|pick|launch|start) (?:the |some |my )?(?:best |right |useful )?(?:tools|apps|programs|applications) (?:i need |needed )?(?:for|to)|i need (?:some |the )?(?:tools|apps) (?:for|to)|(?:i need|give me|find me|open|launch|bring up|pull up|get me) (?:somewhere|something|a place|an app|a tool|a program|a workspace|whatever i need) (?:for|to|so i can|that can)|(?:help me )?(?:get|find|choose|suggest|recommend) (?:me )?(?:an? |the |some )?(?:right |best )?(?:apps?|tools?|programs?) (?:for|to)|workspace for|(?:mera )?workspace (?:banao|set karo) (?:for )?)(?:\s+)(?<goal>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    async Task<StepDraft[]> ChooseWorkspaceAsync(string goal, CancellationToken token)
    {
        const string unsupported = "I couldn’t choose a supported set of apps. Name them directly, for example “Open Notepad and Calculator”. Nothing opened.";
        if (goal.Length > 400 || goal.Any(char.IsControl))
            throw new ArgumentException("Describe the workspace in one short sentence.");
        if (writer is not IWorkspacePlanner planner || !writer.Available)
            throw new ArgumentException("The local model is needed to choose tools. You can still name the apps to open.");
        var offered = WorkspaceTools.Where(t => actions is not WindowsAssistantActions ||
            DesktopApps.Available("Open " + t.Name)).ToDictionary(t => t.Id, StringComparer.Ordinal);
        string choices = string.Join("\n", offered.Values.Select(t => t.Id + " = " + t.Name + ", " + t.Purpose));
        var suggestion = await planner.SuggestAsync(goal, choices, token);
        token.ThrowIfCancellationRequested();
        if (suggestion.Truncated || suggestion.Text.Length > 200) throw new ArgumentException(unsupported);
        var ids = JsonSerializer.Deserialize<string[]>(suggestion.Text);
        if (ids == null || ids.Length is < 1 or > 4 || ids.Distinct().Count() != ids.Length ||
            ids.Any(id => id == null || !offered.ContainsKey(id))) throw new ArgumentException(unsupported);
        return CommandParser.ValidateAll(ids.Select(id => new StepDraft("Open " + offered[id].Name, "")).ToArray());
    }

    async Task<string> SuggestWorkspaceAsync(AssistantInput input, string goal, CancellationToken token)
    {
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        StepDraft[] steps;
        try
        {
            engine?.ReleaseModel();
            taskDetail = "Choosing tools on this PC…";
            Refresh();
            steps = await ChooseWorkspaceAsync(goal, op.Token);
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Cancelled."; }
        catch (ArgumentException error) { return AssistantError(error.Message); }
        catch { return AssistantError("Workspace planning failed. You can still name the apps directly."); }
        finally { drafting = busy = null; if (!disposed) Refresh(); }
        op.Token.ThrowIfCancellationRequested();
        if (disposed) return "";
        var message = await PreparePlanAsync(input, steps, token);
        if (pendingPlan != null)
        {
            taskDetail = "Suggested apps for this task. Review the list before opening them.";
            Refresh();
        }
        return message;
    }
}
