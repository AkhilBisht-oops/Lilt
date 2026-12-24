using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    readonly IAgentBrain agent;
    sealed record AgentWork(StepDraft[] Steps, ChainOutput Output, bool AutoRun);

    // Keep exact, fully parsed single operations fast. Give the planner goals
    // that need interpretation, even if the old parser would reject a clause.
    bool UseAgent(string instruction)
    {
        string words = Key(Normalize(instruction));
        if (!agent.Available || DataBoundary.IsMatch(words) || IsRoutineRequest(words) ||
            Note.IsMatch(words) || TryNotepadText(instruction, out _) || ApplyRole.IsMatch(words)) return false;
        if (Negated.IsMatch(words) || AgentPlan.Unsupported(words)) return true;
        try
        {
            var segments = Segments(words);
            // Opening an inbox or media app does not authorize writing or playback.
            if (segments.Length == 1 && (OpenService.IsMatch(ViaBrowser.Replace(words, "")) || Playback.IsMatch(words)))
                return false;
            var parsed = Parse(instruction, profile.Routines, direct: true);
            if (parsed != null && parsed.Any(s => s.Name is EditorProject.Step or CommandParser.Wait or Remind or
                CommandParser.Note or OpenNote)) return false;
            if (parsed is [var simple] &&
                (simple.Name.StartsWith("Open ", StringComparison.Ordinal) || IsControl(simple.Name) ||
                 simple.Name is Calculate or Remind or CommandParser.Note or Copy ||
                 BrowserSearch.IsAction(simple.Name) && !TaskBoundary.IsMatch(words)))
                return false;
        }
        catch (ArgumentException) { /* An unrecognized command can still express a valid goal. */ }
        return true;
    }

    async Task<string?> TryAgentAsync(AssistantInput input, string instruction, string previous, CancellationToken token,
        bool general = false, bool question = false)
    {
        if (Negated.IsMatch(instruction) || AgentPlan.Unsupported(instruction))
            return AssistantError("I won’t run a destructive or unclear request. Describe only the actions you want me to perform. Nothing ran.");

        var named = DesktopApps.Mentioned(instruction);
        var available = CommandParser.Steps.Where(s => s.StartsWith("Open ", StringComparison.Ordinal) &&
            s != Site && s != OpenNote && s != EditorProject.Step && DesktopApps.Resolve(s[5..]) != null &&
            (actions is not WindowsAssistantActions || DesktopApps.Available(s))).Select(s => s[5..]).Distinct().ToArray();
        string source = input.Source.Length > 0 ? input.Source : !general && AgentPlan.UsesPrior(instruction) ? previous : "";
        if (offlineOnly || general) available = available.Where(a => !IsOnlineApp(a)).ToArray();
        var request = general
            ? new AgentGoal(instruction, available, source.Length > 0, Offline: offlineOnly,
                General: true, HasPrevious: previous.Length > 0 && source.Length == 0, Question: question)
            : AgentPlan.Goal(instruction, source.Length > 0, available) with { Offline = offlineOnly };
        bool note = false;
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        AgentWork? work = null;
        try
        {
            engine?.ReleaseModel();
            writer.Release();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                taskDetail = attempt == 0 ? "Planning on this PC…" : "Checking a revised plan…";
                Refresh();
                try
                {
                    string proposal = await agent.PlanAsync(request, op.Token);
                    op.Token.ThrowIfCancellationRequested();
                    var calls = AgentPlan.Read(proposal, request);
                    if (general && !question && calls is [{ Tool: "answer" }] && WritePad.IsMatch(instruction))
                        throw new ArgumentException("Choose the appropriate operation with Notepad as destination.");
                    if (calls is [{ Tool: "answer" }] && (general || !(offlineOnly && named.Length > 0))) return null;
                    if (calls is [{ Tool: "clarify" }])
                        return AssistantError("I need a clearer goal. Which app should receive the result? Nothing ran.");
                    // An explicitly requested editor is a delivery constraint.
                    // Restore it when the planner produced content and omitted the sink.
                    if (general && !question && WritePad.IsMatch(instruction) && calls.Length < Limit &&
                        calls[0].Tool is "compose" or "calculate" or "inspect_apps" or "research" or "use_previous" or "use_source" &&
                        !calls.Any(c => c.Tool is "notepad" or "save_note" or "copy" || c is { Tool: "open", Value: "Notepad" }))
                        calls = [calls[0], new("notepad", ""), .. calls.Skip(1)];
                    if (general && calls.Any(c => c.Tool == "research"))
                        return ReviewWeb(input, PlanLookup(calls, request), false);
                    if (general) ValidateGoal(calls, request, named);
                    else ValidateCoverage(calls, named, request);
                    note = general && calls[^1].Tool == "save_note";
                    work = await BindAgentAsync(input, note ? calls[..^1] : calls, request, named,
                        source, op.Token, previous);
                    break;
                }
                catch (Exception error) when (error is ArgumentException or JsonException or InvalidDataException or OverflowException or FormatException)
                {
                    if (attempt == 1)
                        return AssistantError("I couldn’t verify the full plan. " + (error is ArgumentException ? error.Message :
                            "Try a shorter task with a destination.") + " No apps opened.");
                    // Replan before effects. Feed back validation constraints only.
                    request = request with { Correction = error is ArgumentException ? error.Message :
                        general ? "Check operation, argument, destination and alsoOpen. Include each requested result." :
                        "Return a valid list of steps with only tool and value fields." };
                }
            }
            op.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Task cancelled."; }
        catch (Exception) { return AssistantError("The local planner stopped. No actions ran. Check the Notes model or try again."); }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
        if (disposed || op.IsCancellationRequested || work == null) return "";
        if (note) return await DeliverReplyAsync(input, work.Output.Value, true, token);
        if (work.Steps.Length == 0) return Answer(input.Instruction, work.Output.Value, kind: work.Output.Kind);
        return await PreparePlanAsync(input, work.Steps, token, runNow: work.AutoRun, chain: work.Output);
    }

    static void ValidateCoverage(AgentStep[] calls, string[] named, AgentGoal goal)
    {
        var covered = new HashSet<string>();
        foreach (var call in calls)
        {
            string app = AgentDestination(call);
            covered.Add(app);
            if (Online(call.Tool)) covered.Add(goal.Browser);
        }
        var allowed = AgentPlan.AllowedTools(goal);
        foreach (var tool in new[] { "whatsapp_draft", "gmail_draft", "play_youtube" })
            if (allowed.Contains(tool) && !calls.Any(c => c.Tool == tool) &&
                (tool != "gmail_draft" || !named.Contains("Notepad")))
                throw new ArgumentException($"Include {tool} for the requested service.");
        if (goal.HasInput && !calls.Any(c => c.Tool is "compose" or "notepad" or "copy" or "gmail_draft" or "whatsapp_draft"))
            throw new ArgumentException("Use the supplied text or ask for clarification.");
        if (allowed.Contains("inspect_apps") && !calls.Any(c => c.Tool == "inspect_apps"))
            throw new ArgumentException("Check the current windows with inspect_apps.");
        foreach (var name in named)
            if (!covered.Contains(name) && !calls.Any(c => c.Tool == "inspect_apps" && Apps.Contains(name)))
                throw new ArgumentException($"Include the requested destination {name}.");
        if (AgentPlan.MathIntent(goal.Goal) && named.Contains("Calculator") &&
            Regex.Matches(goal.Goal, @"\d+").Count >= 2 && !calls.Any(c => c.Tool == "calculate"))
            throw new ArgumentException("Calculate the requested expression before delivering the result.");
        if (calls.Count(c => c.Tool == "calculate") == 1 && !calls.Any(c => c.Tool is "gmail_draft" or "whatsapp_draft"))
        {
            var operands = Regex.Matches(calls.Single(c => c.Tool == "calculate").Value, @"\d+(?:\.\d+)?");
            if (operands.Count < Regex.Matches(goal.Goal, @"\d+(?:[.,]\d+)*").Count)
                throw new ArgumentException("Include each requested number in the calculation.");
        }
        if (AgentPlan.TextIntent(goal.Goal) && named.Contains("Notepad") && !calls.Any(c => c.Tool == "notepad"))
            throw new ArgumentException("Use notepad to deliver the requested text.");
        if (calls.Any(c => c.Tool == "notepad") && calls.Any(c => c.Tool is "minimize" or "maximize" or "restore" && c.Value == "Notepad"))
            throw new ArgumentException("Finish writing before changing the Notepad window.");
        if (calls.Any(c => c.Tool.StartsWith("search_", StringComparison.Ordinal)) && CannotRead.IsMatch(goal.Goal))
            throw new ArgumentException("I can open searches, but need the page text to work with results.");
    }

    static string AgentDestination(AgentStep call) => call.Tool switch
    {
        "open" or "maximize" or "minimize" or "restore" => call.Value,
        "notepad" => "Notepad",
        "calculate" => "Calculator",
        "search_jobs" or "search_linkedin" => "LinkedIn",
        "search_youtube" or "play_youtube" => "YouTube",
        "search_github" => "GitHub",
        "search_web" => "Google",
        _ => ""
    };

    static bool Online(string tool) => tool.StartsWith("search_", StringComparison.Ordinal) ||
        tool is "gmail_draft" or "whatsapp_draft" or "play_youtube" or "open_gmail" or "open_whatsapp";

    async Task<AgentWork> BindAgentAsync(AssistantInput input, AgentStep[] calls, AgentGoal goal,
        string[] named, string source, CancellationToken ct, string previous = "")
    {
        List<StepDraft> steps = [];
        List<string> prepared = [goal.Cloud ? "Gemini" : "Local agent"];
        string text = source, kind = "", topic = "";
        bool review = input.Source.Length > 0 || goal.Cloud && calls.Any(c => c.Tool is "open_gmail" or "open_spotify" or "open_whatsapp");
        var openedByTools = calls.Where(c => c.Tool is not ("open" or "maximize" or "minimize" or "restore"))
            .Select(AgentDestination).Where(name => name.Length > 0).ToHashSet();
        bool observeAtDraft = false;
        bool hasBrowser = calls.Any(c => Online(c.Tool));
        int compositions = 0;
        async Task Compose(string task)
        {
            if (goal.Cloud) throw new ArgumentException("Use compose or select an existing result before delivery.");
            if (++compositions > 2) throw new ArgumentException("Use at most two writing passes.");
            taskDetail = "Writing locally…";
            Refresh();
            string context = text.Length == 0 && topic.Length > 0 ? "Search topic only: " + topic : text;
            string answer;
            if ((offlineOnly || goal.General) && agent is ILocalConversation local)
            {
                var reply = await local.RespondAsync(TurnFor(task, context, input.Style, goal.General ? previous : selectedReply), ct);
                if (reply.Original) throw new ArgumentException("The writer omitted a requested detail. Review the source first.");
                answer = goal.General ? PlainWriting(reply.Text, goal.Goal) : reply.Text;
                if (goal.General && !ValidWriting(answer, task, goal.Goal))
                {
                    taskDetail = "Checking the draft…";
                    Refresh();
                    answer = PlainWriting(await agent.ComposeAsync(task, context, input.Style, ct), goal.Goal);
                    if (!ValidWriting(answer, task, goal.Goal))
                        throw new ArgumentException("Provide a concise content-only writingTask. Exclude destinations.");
                }
            }
            else answer = await agent.ComposeAsync(task, context, input.Style, ct);
            ct.ThrowIfCancellationRequested();
            if (!UsableDraft(answer)) throw new InvalidDataException();
            text = answer;
            kind = "Draft";
            prepared.Add("Draft");
        }

        foreach (var call in calls)
        {
            ct.ThrowIfCancellationRequested();
            string value = call.Value;
            switch (call.Tool)
            {
                case "open_installed":
                    review = true;
                    steps.Add(new(WindowsAppCatalog.Step, value));
                    break;
                case "remind":
                    review = true;
                    steps.Add(new(Remind, value));
                    break;
                case "open":
                    if (openedByTools.Contains(value) || hasBrowser && value == goal.Browser) break;
                    if (Apps.Contains(value) && calls.Any(c => (c.Tool is "maximize" or "minimize" or "restore") &&
                        c.Value == value) && windows.Find(value).Length == 1) break;
                    if (!named.Contains(value) || BrowserSearch.Home(value) != null || AgentPlan.IsBrowser(value)) review = true;
                    steps.Add(new("Open " + value, ""));
                    break;
                case "inspect_apps":
                    if (steps.Count > 0)
                    {
                        if (calls[^1].Tool != "notepad" || call != calls[^2] || steps.Any(s => s.Name == Draft))
                            throw new ArgumentException("After launching apps, put the live window counts directly into Notepad.");
                        observeAtDraft = true;
                    }
                    text = observeAtDraft ? "Live counts for Notepad, Calculator and Paint after the previous steps" : WindowCounts();
                    kind = "Answer";
                    prepared.Add(observeAtDraft ? "Check windows before drafting" : "Checked windows");
                    break;
                case "calculate":
                    var math = Calculation.Parse(value);
                    text = math.Display;
                    kind = "Calculation";
                    steps.Add(new(Calculate, math.Keys));
                    if (!named.Contains("Calculator") || !goal.Goal.Any(char.IsDigit)) review = true;
                    break;
                case "use_source":
                    text = input.Source;
                    if (!UsableDraft(text)) throw new ArgumentException("No source was attached.");
                    kind = "Draft";
                    break;
                case "use_previous":
                    text = goal.General ? previous : onlineHistory.LastOrDefault(t => t.Result.Length > 0)?.Result ?? "";
                    if (!UsableDraft(text)) throw new ArgumentException("There is no previous online answer. Ask for the text.");
                    kind = "Draft";
                    break;
                case "compose":
                    if (goal.Cloud)
                    {
                        if (value.Contains("{{result}}") && !UsableDraft(text))
                            throw new ArgumentException("Produce a result before using it.");
                        if (value.Split("{{result}}").Length > 5) throw new ArgumentException("Use fewer substitutions.");
                        text = value.Replace("{{result}}", text, StringComparison.Ordinal);
                        if (!UsableDraft(text)) throw new ArgumentException("Write a shorter draft.");
                        prepared.Add("Draft");
                        kind = "Draft";
                        break;
                    }
                    await Compose(goal.General ? "Write the finished text from the author's point of view directly to the intended audience. " +
                        "Respect the requested document type and its purpose. Use placeholders for unknown details. " +
                        "No preface, explanation, or instructions.\n" + WritingTask(goal.Goal, value, calls) :
                        "Write only the requested content for the user's task: " + goal.Goal);
                    break;
                case "notepad":
                    if (steps.Any(s => s.Name == Draft)) throw new ArgumentException("Use one new Notepad draft.");
                    if (text.Length == 0 && value.Length > 0 && goal.Goal.Contains(value, StringComparison.Ordinal))
                        text = value;
                    if (text.Length == 0 && AgentPlan.TextIntent(goal.Goal)) await Compose(goal.Goal);
                    if (!UsableDraft(text)) throw new ArgumentException("Specify the text or compute a result first.");
                    if (!named.Contains("Notepad")) review = true;
                    if (kind == "") kind = "Draft";
                    steps.Add(new(Draft, text));
                    break;
                case "maximize": case "minimize": case "restore":
                    string name = DesktopApps.Resolve(value) ?? "";
                    if (!Apps.Contains(name) || !named.Contains(name)) throw new ArgumentException("Name a supported window.");
                    steps.Add(new(call.Tool == "maximize" ? Max : call.Tool == "minimize" ? Min : Restore, name));
                    review = true;
                    break;
                case "copy":
                    if (!UsableDraft(text) || call != calls[^1]) throw new ArgumentException("Only copy a prepared result as the last step.");
                    steps.Add(new(Copy, ""));
                    review = true;
                    break;
                case "search_web": case "search_jobs": case "search_linkedin": case "search_youtube": case "search_github":
                    string target = call.Tool switch
                    {
                        "search_jobs" => "LinkedIn Jobs", "search_linkedin" => "LinkedIn",
                        "search_youtube" => "YouTube", "search_github" => "GitHub", _ => "Google"
                    };
                    topic = value;
                    if (goal.Browser.Length != 0) target += " via " + goal.Browser;
                    steps.Add(new("Search " + target, value));
                    review = true;
                    break;
                case "play_youtube": case "search_spotify":
                    string service = call.Tool == "play_youtube" ? ServiceOrder.Video : ServiceOrder.Tracks;
                    steps.Add(new ServiceOrder(service, goal.Browser, Subject: value).Step());
                    review = true;
                    break;
                case "resume_spotify": case "pause_spotify":
                    steps.Add(new ServiceOrder(call.Tool == "resume_spotify" ? ServiceOrder.Play : ServiceOrder.Pause).Step());
                    review = true;
                    break;
                case "open_gmail": case "open_whatsapp": case "open_spotify":
                    var destination = call.Tool == "open_gmail" ? ServiceOrder.Inbox :
                        call.Tool == "open_whatsapp" ? ServiceOrder.Chats : ServiceOrder.Music;
                    steps.Add(new ServiceOrder(destination, destination == ServiceOrder.Music ? "" : goal.Browser).Step());
                    break;
                case "gmail_draft": case "whatsapp_draft":
                    bool mail = call.Tool == "gmail_draft";
                    if (!UsableDraft(text)) await Compose("Write only a short " + (mail ? "email" : "message") + " for this task: " + goal.Goal);
                    // A recipient must occur as a complete address or number in the user request.
                    string recipient = AgentRecipient(goal.Goal, value, mail);
                    string subject = "", body = text;
                    if (mail && text.StartsWith("Subject:", StringComparison.OrdinalIgnoreCase) && text.Contains('\n'))
                    {
                        subject = text.Split('\n')[0][8..].Trim();
                        body = text[(text.IndexOf('\n') + 1)..].Trim();
                    }
                    steps.Add(new ServiceOrder(mail ? ServiceOrder.Mail : ServiceOrder.Chat, goal.Browser,
                        To: recipient, Subject: subject, Body: body).Step());
                    review = true;
                    break;
                default: throw new InvalidDataException();
            }
        }
        if (steps.Count == 0 && !UsableDraft(text)) throw new InvalidDataException();
        var checkedSteps = steps.Count == 0 ? [] : ValidateAll(steps.ToArray(), transient: true);
        var output = new ChainOutput(text, input.Instruction, kind, prepared.ToArray(), observeAtDraft, goal.Cloud);
        return new(checkedSteps, output, !review);
    }

    string WindowCounts() => string.Join(Environment.NewLine, Apps.Select(a => $"{a} · {windows.Find(a).Length} window(s)"));

    static string AgentRecipient(string goal, string suggested, bool mail)
    {
        var candidates = Regex.Matches(goal, mail
            ? @"[\w.+%-]+@[\w.-]+\.[a-zA-Z]{2,24}\b"
            : @"(?<![\d+])\+?[1-9][0-9]{7,14}(?!\d)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
            .Select(m => m.Value.TrimStart('+')).Distinct().ToArray();
        if (candidates.Length > 1) throw new ArgumentException("Give one recipient per message.");
        if (candidates.Length == 0)
        {
            if (suggested.Contains('@') || suggested.Any(char.IsDigit))
                throw new ArgumentException("Use only an address or number supplied by the user.");
            return "";
        }
        if (suggested.Length > 0 && suggested.TrimStart('+') != candidates[0])
            throw new ArgumentException("Use the exact recipient supplied in the request.");
        return candidates.Single();
    }
}
