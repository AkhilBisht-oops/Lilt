using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    // Only the user's own clauses choose operations. A result can be consumed
    // as text but is never fed back to the parser or used as an app argument.
    sealed record ChainOutput(string Value, string Prompt, string Kind, string[] Labels, bool ObserveAtDraft = false, bool Cloud = false, string Receipt = "");
    sealed record Remaining(StepDraft[] Steps, ChainOutput Output, DateTimeOffset Expires);
    Remaining? unfinished;
    sealed record Part(string Text, TaskKind Kind, StepDraft[]? Commands = null, ServiceIntent? Service = null);
    enum TaskKind { Desktop, Service, Workspace, Write, Edit, Deliver, Links, Totals, Copy, Save }

    static Regex TaskPattern(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(150));
    const string NextVerb = @"(?:open|launch|start|go to|visit|bring up|search|look up|find|calculate|compute|solve|wait|remind|set a reminder|set me up|prepare|compose|write|draft|create|generate|brainstorm|plan|list|outline|make|translate|shorten|rewrite|polish|simplify|summari[sz]e|explain|put|add|paste|type|insert|show|place|save|copy|play|watch|प्ले|चलाओ|pause|resume|stop|mail|whats ?app|text|tell|send|post|publish|message|share|delete|email|run|click|select|download|upload|close|install|buy|apply|call|submit|read|extract|isko|ise|इसे)";
    static readonly Regex TaskBoundary = TaskPattern(
        @"(?:\s*[,;।.]*\s+(?:and then|and also|and|then|next|after that|aur phir|aur|phir|और फिर|और|फिर)[,:]?\s+|\s*[,;]\s*|[.।]\s+)(?=(?:please )?" + NextVerb + @"\b)");
    static readonly Regex DataBoundary = TaskPattern(@"^(?:save (?:a )?note|take a note|remind me|set a reminder|type |write (?:in|into|on) |note banao|नोट बनाओ)");
    static readonly Regex PadOutput = TaskPattern(@" (?:in|into|on|to|using) (?:a |the )?(?:new |blank )?(?:note ?pad|note ?book|text editor|नोटपैड|नोटबुक)$");
    static readonly Regex Transfer = TaskPattern(@"^(?:put|write|paste|add|insert|place|show|type|copy) (?:down )?(?:(?:the|my|your|these|those) )?(?<what>it|that|this|text|draft|answer|reply|response|result|output|calculation|total|(?:both |all )?(?:search |page |website )?(?:links?|urls?|results?|calculations?|totals?))$");
    static readonly Regex CannotRead = TaskPattern(@"\b(?:search results?|first result|top results?|web ?page|what you (?:find|see|found)|contents? of (?:the |this )?(?:page|site)|from (?:that|the|this) (?:page|site|profile)|summari[sz]e (?:it|that|them|the page|the results))\b");
    static readonly Regex Negated = TaskPattern(@"\b(?:don't|don’t|never|do not|without|instead of|no need to|मत)\b");
    static readonly Regex SimpleApp = TaskPattern(@"^(?:open|start|launch|bring up) (?:a |the )?(?:new )?(?:note ?pad|note ?book|text editor)$");

    static string[] Segments(string text)
    {
        var parts = new List<string>();
        int start = 0;
        foreach (System.Text.RegularExpressions.Match separator in TaskBoundary.Matches(text))
        {
            string current = text[start..separator.Index].Trim();
            if (DataBoundary.IsMatch(current)) break;
            if (Regex.IsMatch(current, @"\b(?:e-?mail|mail|text|message|whats ?app|tell)\b.*\b(?:saying|that says|to say)\b",
                RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)))
            {
                if (Regex.IsMatch(text[(separator.Index + separator.Length)..], @"^(?:send|post|submit)\b", RegexOptions.IgnoreCase))
                    throw new ArgumentException("I can prepare a message. Please send it yourself after reviewing it.");
                break;
            }
            parts.Add(current);
            start = separator.Index + separator.Length;
        }
        parts.Add(text[start..].Trim());
        return parts.Select(s => Key(Normalize(s))).ToArray();
    }

    // Leave simple app lists, question answering and literal dictation on their
    // existing paths. Join adjacent desktop clauses so the ordinary parser
    // still binds a browser to a search and Calculator to an expression.
    List<Part>? ReadChain(string text)
    {
        if (DataBoundary.IsMatch(text) || IsRoutineRequest(text) || Negated.IsMatch(text)) return null;
        var segments = Segments(text);
        bool hasService = false;
        string browser = "", channel = "";
        var parts = new List<Part>();
        bool hasDesktop = false, hasText = false, hasWorkspace = false, collect = false;
        var desktop = new List<string>();
        void Flush()
        {
            if (desktop.Count == 0) return;
            parts.Add(new(string.Join(" then ", desktop), TaskKind.Desktop));
            hasDesktop = true;
            desktop.Clear();
        }
        for (int i = 0; i < segments.Length; i++)
        {
            string clause = segments[i];
            if (StartBrowser.Match(clause) is { Success: true } opening) browser = BrowserOf(opening);
            if (VideoRequest(segments, ref i, browser) is { } video)
            {
                if (desktop.Count > 0 && StartBrowser.IsMatch(desktop[^1])) desktop.RemoveAt(desktop.Count - 1);
                Flush();
                parts.Add(new(clause, TaskKind.Service, Service: new(video)));
                hasService = true;
                continue;
            }
            // An application without a specific posting starts with a job
            // search and a local letter. Never pick a job or fabricate a submission.
            if (ApplyRole.Match(clause) is { Success: true } application)
            {
                string role = application.Groups["role"].Value;
                if (Regex.IsMatch(role, @"^(?:this|that|it|these|all|every)\b", RegexOptions.IgnoreCase))
                    throw new ArgumentException("Open one application form, then ask “Fill this job application”. No application submitted.");
                desktop.Add("search LinkedIn jobs for " + role);
                Flush();
                parts.Add(new("Draft a short application letter for this role", TaskKind.Write));
                hasText = true;
                continue;
            }
            // Literal Notepad dictation and explicit Notepad destinations
            // stay local, even when the requested content is an email.
            if (!(desktop.Count > 0 && SimpleApp.IsMatch(desktop[^1]) && AssistantFlow.IsComposition(clause)) &&
                ServiceClause(clause, browser, channel) is { } service)
            {
                var order = service.Order;
                if (desktop.Count > 0 && StartBrowser.IsMatch(desktop[^1]) && order.Browser.Length > 0)
                    desktop.RemoveAt(desktop.Count - 1);
                Flush();
                if (order.Browser.Length > 0) browser = order.Browser;
                if (order.Kind is ServiceOrder.Inbox or ServiceOrder.Chats)
                    channel = order.Kind == ServiceOrder.Inbox ? ServiceOrder.Mail : ServiceOrder.Chat;
                if (parts.LastOrDefault()?.Service?.Order.Kind is string before &&
                    (before == ServiceOrder.Inbox && order.Kind == ServiceOrder.Mail ||
                     before == ServiceOrder.Chats && order.Kind == ServiceOrder.Chat ||
                     before == ServiceOrder.Music && order.Kind == ServiceOrder.Play))
                    parts.RemoveAt(parts.Count - 1);
                parts.Add(new(clause, TaskKind.Service, Service: service));
                hasService = true;
                continue;
            }
            if (WorkspaceGoal.Match(clause) is { Success: true } workspace)
            {
                Flush();
                parts.Add(new(workspace.Groups["goal"].Value, TaskKind.Workspace));
                hasWorkspace = true;
                continue;
            }
            string body = PadOutput.Replace(clause, "");
            bool inPad = body != clause;
            var transfer = Transfer.Match(body);
            if (transfer.Success && (inPad || desktop.Count > 0 && SimpleApp.IsMatch(desktop[^1])))
            {
                if (desktop.Count > 0 && SimpleApp.IsMatch(desktop[^1])) desktop.RemoveAt(desktop.Count - 1);
                Flush();
                string what = transfer.Groups["what"].Value.ToLowerInvariant();
                var kind = what.Contains("link") || what.Contains("url") ? TaskKind.Links
                    : what.EndsWith('s') ? TaskKind.Totals : TaskKind.Deliver;
                collect |= kind != TaskKind.Deliver;
                parts.Add(new(what, kind));
                hasText = true;
                continue;
            }
            if (clause.ToLowerInvariant() is "save it as a note" or "save that as a note" or "save the result as a note" or
                "copy it" or "copy that" or "copy the result" or "copy it to the clipboard")
            {
                Flush();
                parts.Add(new(clause, clause.StartsWith("save", StringComparison.OrdinalIgnoreCase) ? TaskKind.Save : TaskKind.Copy));
                hasText = true;
                continue;
            }
            bool edit = AssistantFlow.IsRevision(body);
            if (edit || AssistantFlow.IsComposition(body))
            {
                if (desktop.Count > 0 && SimpleApp.IsMatch(desktop[^1]))
                {
                    desktop.RemoveAt(desktop.Count - 1);
                    inPad = true;
                }
                Flush();
                parts.Add(new(body, edit ? TaskKind.Edit : TaskKind.Write));
                if (inPad) parts.Add(new("draft", TaskKind.Deliver));
                hasText = true;
                continue;
            }
            if (clause.StartsWith("type ", StringComparison.OrdinalIgnoreCase) ||
                clause.StartsWith("write ", StringComparison.OrdinalIgnoreCase))
                return null; // Everything after literal dictation is data.
            desktop.Add(clause);
        }
        Flush();
        if (!hasService && !hasWorkspace && !(hasDesktop && hasText) && !collect) return null;
        if (!hasService && !hasDesktop && !hasText && parts.Count == 1) return null;
        if (parts.Count > Limit) throw new ArgumentException("Try up to eight steps at a time. No steps ran.");
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind != TaskKind.Desktop) continue;
            var commands = Parse(parts[i].Text, profile.Routines, direct: true);
            if (commands == null || commands.Any(s => !DirectStep(s) || s.Name == Draft))
                throw new ArgumentException($"I couldn’t connect step {i + 1} to a supported action. No steps ran.");
            parts[i] = parts[i] with { Commands = commands };
        }
        return parts;
    }

    async Task<string?> TryChainAsync(AssistantInput input, string instruction, string previous, CancellationToken token)
    {
        var parts = ReadChain(Key(Normalize(instruction)));
        if (parts == null) return null;
        var steps = new List<StepDraft>();
        var links = new List<string>();
        var totals = new List<string>();
        var labels = new List<string>();
        string text = previous, context = "", kind = "", prompt = "";
        bool review = false, delivered = false, fromSearch = false;
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        try
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                op.Token.ThrowIfCancellationRequested();
                taskDetail = $"Planning step {i + 1} of {parts.Count}…";
                Refresh();
                if (part.Kind == TaskKind.Desktop)
                {
                    foreach (var step in part.Commands!)
                    {
                        steps.Add(step);
                        if (BrowserSearch.IsAction(step.Name))
                        {
                            var target = step.Name[7..];
                            links.Add(BrowserSearch.Address(target, step.Parameter));
                            context = step.Parameter.Length == 0 ? BrowserSearch.SiteName(target) : step.Parameter;
                            fromSearch = true;
                            text = "";
                        }
                        if (step.Name == Calculate)
                        {
                            text = Calculation.Parse(step.Parameter).Display;
                            totals.Add(text);
                            kind = "Calculation";
                            context = text;
                            prompt = "Calculation";
                            fromSearch = false;
                        }
                    }
                }
                else if (part.Service is { } serviceRequest)
                {
                    var action = await PrepareServiceAsync(serviceRequest, context, text, input.Style, op.Token);
                    if (action.NeedsReview)
                    {
                        review = true;
                        text = action.Body;
                        kind = "Draft";
                        prompt = action.Kind;
                        fromSearch = false;
                    }
                    steps.Add(action.Step());
                }
                else if (part.Kind == TaskKind.Workspace)
                {
                    engine?.ReleaseModel();
                    var choices = await ChooseWorkspaceAsync(part.Text, op.Token);
                    steps.AddRange(choices);
                    review = true;
                    context = part.Text;
                }
                else if (part.Kind is TaskKind.Write or TaskKind.Edit)
                {
                    if (fromSearch && (CannotRead.IsMatch(part.Text) || part.Kind == TaskKind.Edit))
                        throw new ArgumentException("I can open a search or draft from its topic. I can’t read the results. Paste the text to summarize it. No steps ran.");
                    if (!writer.Available) throw new ArgumentException("This plan needs the local writing model. No steps ran.");
                    engine?.ReleaseModel();
                    bool revision = part.Kind == TaskKind.Edit;
                    if (revision && text.Length == 0) throw new ArgumentException("Ask for a draft before revising it. No steps ran.");
                    string source = revision ? text : context;
                    string request = revision ? AssistantFlow.Revision(part.Text) : part.Text;
                    if (fromSearch)
                    {
                        request += "\nWrite the finished text directly. Use plain text without introductions, instructions, markdown or comments. " +
                            "The source is only the search topic. You have no page contents. Use no facts beyond what is provided. " +
                            "Do not invent names, qualifications, employment history, claims about my skills or personal details. " +
                            "Omit unknown details. For a personal letter, express interest and ask about next steps.";
                        if (Regex.IsMatch(part.Text, @"\b(?:brief|short|concise)\b", RegexOptions.IgnoreCase))
                            request += " Write at most 65 words.";
                    }
                    var job = new WritingRequest(request, source, input.Style);
                    var output = source.Length == 0 ? await ChatAsync(job, op.Token) : await writer.DraftAsync(job, op.Token);
                    op.Token.ThrowIfCancellationRequested();
                    text = output.Text.Trim();
                    if (output.Truncated || !UsableDraft(text))
                        throw new ArgumentException("The draft was incomplete. Try a shorter request. No steps ran.");
                    if (LocalWriter.Language(request) != "" && ChangedDatesOrNumbers(source, text))
                        throw new ArgumentException("The translation may have changed a day or number. No steps ran.");
                    labels.Add(revision ? "Revise draft" : "Prepare draft");
                    fromSearch = false;
                    prompt = part.Text;
                    kind = "Draft";
                }
                else
                {
                    if (part.Kind is TaskKind.Links or TaskKind.Totals)
                    {
                        var values = part.Kind == TaskKind.Links ? links : totals;
                        if (values.Count == 0) throw new ArgumentException("I couldn’t find those results in this request. No steps ran.");
                        text = part.Text.EndsWith('s') ? string.Join("\n", values) : values[^1];
                        kind = part.Kind == TaskKind.Links ? "Links" : "Calculation";
                    }
                    if (!UsableDraft(text))
                        throw new ArgumentException("I need a draft or calculation first. You can also ask for the search link. No steps ran.");
                    if (part.Kind is TaskKind.Save or TaskKind.Copy)
                    {
                        if (i != parts.Count - 1) throw new ArgumentException("Put Save or Copy last so you can review the text first. No steps ran.");
                        steps.Add(new(part.Kind == TaskKind.Save ? CommandParser.Note : CommandParser.Copy, ""));
                        review = true;
                    }
                    else
                    {
                        if (delivered) throw new ArgumentException("Use one Notepad destination per request. No steps ran.");
                        if (review) steps.RemoveAll(s => s.Name == "Open Notepad");
                        steps.Add(new(Draft, text));
                        delivered = true;
                    }
                }
            }
            op.Token.ThrowIfCancellationRequested();
            if (steps.Count == 0 || steps.Count + labels.Count > Limit)
                throw new ArgumentException("Try up to eight actions and revisions together. No steps ran.");
            if (steps.Any(s => s.Name == Draft) && steps.Any(s => IsControl(s.Name) && s.Parameter == "Notepad"))
                throw new ArgumentException("Finish the draft before changing the Notepad window. No steps ran.");
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Task cancelled."; }
        catch (ArgumentException) { throw; }
        catch { return AssistantError("I couldn’t finish preparing the plan on this PC. No steps ran."); }
        finally { drafting = busy = null; if (!disposed) Refresh(); }

        token.ThrowIfCancellationRequested();
        if (disposed) return "";
        var valid = ValidateAll(steps.ToArray(), transient: true);
        var outputInfo = new ChainOutput(kind.Length == 0 ? "" : text, prompt, kind, labels.ToArray());
        return await PreparePlanAsync(input, valid, token, runNow: !review, chain: outputInfo);
    }

    static bool RetryRequest(string instruction) => Key(Normalize(instruction)).ToLowerInvariant() is
        "retry remaining steps" or "retry the remaining steps" or "review remaining steps" or "retry unfinished steps";

    async Task<string> ReviewRemainingAsync(AssistantInput input, Remaining? remaining, CancellationToken token)
    {
        if (remaining == null || remaining.Expires <= DateTimeOffset.UtcNow)
            return AssistantError("There are no recent unfinished steps. Give the full request again.");
        // Rebind app paths, windows and fresh operation IDs. Never reuse an
        // approval or repeat the part of the plan that already succeeded.
        var steps = ValidateAll(remaining.Steps, transient: true);
        var message = await PreparePlanAsync(input, steps, token, chain: remaining.Output);
        if (pendingPlan != null)
        {
            taskDetail = "Check the first step before retrying. It may already have opened a window. Completed steps are excluded.";
            Refresh();
        }
        return message;
    }

    static string PlanStatus(Plan plan, int completed, HashSet<int>? finishedLater = null)
    {
        string Outcome(StepDraft step) => step.Name switch
        {
            Calculate => "Verified in Calculator · " + Calculation.Parse(step.Parameter).Display,
            WindowsAppCatalog.Step => "Requested launch · " + step.Parameter,
            Draft => "Entered in a new Notepad draft",
            CommandParser.Copy => "Copied the reviewed text",
            CommandParser.Note => "Saved a new note",
            Remind => "Set a local reminder",
            _ when ServiceOrder.Known(step.Name) => ServiceOrder.Read(step).Outcome,
            _ when BrowserSearch.IsSearch(step.Name) => "Requested search · " + step.Name[7..],
            _ when BrowserSearch.IsPage(step.Name) => "Requested page · " + step.Name[7..],
            _ when step.Name.StartsWith("Open ", StringComparison.Ordinal) => "Requested launch · " + step.Name[5..],
            _ => "Completed · " + step.Name
        };
        string prior = plan.Chain?.Receipt ?? "";
        return (prior.Length == 0 ? "" : prior + "\n") + string.Join("\n", plan.Steps.Select((op, i) => $"{i + 1}. " + (i < completed || finishedLater?.Contains(i) == true
            ? Outcome(op.Step) : (i == completed ? "Unconfirmed · " : "Skipped · ") + op.Step.Name)));
    }

    static bool UsableDraft(string value) => value.Length is > 0 and <= 6000 &&
        !string.IsNullOrWhiteSpace(value) && !value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
}
