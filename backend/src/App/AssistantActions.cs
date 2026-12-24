using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

public enum AssistantEffect { Copy, Note, Notepad, Calculator, Paint, Explorer, Settings, Website, OpenNote, DesktopApp, WebSearch, Service, SavedNote }
public interface IAssistantActions
{
    string NotesDirectory { get; }
    Task<bool> TryOpenDraftAsync(string text, CancellationToken token) => Task.FromResult(false);
    void Execute(AssistantEffect effect, string content, string id);
    Task LaunchAsync(AssistantEffect effect, string target, string parameter, string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Execute(effect, effect == AssistantEffect.Service ? ServiceOrder.Read(new(target, parameter)).Address
            : effect == AssistantEffect.WebSearch ? BrowserSearch.Address(target[7..], parameter)
            : effect == AssistantEffect.DesktopApp ? target : "", id);
        return Task.CompletedTask;
    }
}

internal sealed class WindowsAssistantActions(string root) : IAssistantActions, IApplicationForm
{
    public Task<ApplicationPage> InspectAsync(CancellationToken token) => WindowsJobForm.InspectAsync(token);
    public Task FillAsync(ApplicationPage page, ApplicationField field, string value, CancellationToken token) =>
        WindowsJobForm.FillAsync(page, field, value, token);
    public string NotesDirectory { get; } = Path.Combine(root, "Notes");
    public Task<bool> TryOpenDraftAsync(string text, CancellationToken token) =>
        Task.Run(() => NotepadDraft.TryOpenAsync(text, token), token);

    // All process starts run off the UI thread. Clipboard and file operations
    // stay on their original, reviewed path.
    public Task LaunchAsync(AssistantEffect effect, string target, string parameter, string id, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (effect == AssistantEffect.Service)
            {
                await ServiceOrder.Read(new(target, parameter)).LaunchAsync(token);
                return;
            }
            if (effect == AssistantEffect.WebSearch) DesktopApps.Open("Open " + target[7..], parameter);
            else Execute(effect, effect == AssistantEffect.DesktopApp ? target : "", id);
            // Packaged apps may hand off to a different process. A successful
            // Process.Start alone does not prove that a window appeared.
            if (effect is AssistantEffect.Notepad or AssistantEffect.Paint or AssistantEffect.Calculator)
            {
                var windows = new WindowControl();
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if (windows.Find(target[5..]).Length != 0) return;
                    await Task.Delay(150, token);
                }
                throw new IOException("No matching application window appeared.");
            }
        }, token);

    public void Execute(AssistantEffect effect, string content, string id)
    {
        if (effect == AssistantEffect.DesktopApp) { DesktopApps.Open(content); return; }
        if (effect == AssistantEffect.Copy) { Clipboard.SetText(content); return; }
        if (effect == AssistantEffect.Note)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
            Directory.CreateDirectory(NotesDirectory);
            using var file = new FileStream(Path.Combine(NotesDirectory, id + ".txt"), FileMode.CreateNew, FileAccess.Write);
            file.Write(Encoding.UTF8.GetBytes(content));
            return;
        }
        if (effect == AssistantEffect.OpenNote)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
            string file = Path.Combine(NotesDirectory, id + ".txt");
            if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The reviewed note is no longer available.");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            start.ArgumentList.Add(file);
            using var noteProcess = Process.Start(start) ?? throw new IOException();
            return;
        }
        if (effect is AssistantEffect.Settings or AssistantEffect.Website)
        {
            string address = effect == AssistantEffect.Settings ? "ms-settings:" :
                CommandParser.Validate(new(CommandParser.Site, content)).Parameter;
            using var launched = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            return;
        }
        if (effect == AssistantEffect.Paint && !File.Exists(Path.Combine(Environment.SystemDirectory, "mspaint.exe")))
        {
            // Current Windows builds ship Paint as a packaged application.
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var start = new ProcessStartInfo(explorer) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            start.ArgumentList.Add(@"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App");
            using var launched = Process.Start(start) ?? throw new IOException();
            return;
        }
        var exe = effect switch
        {
            AssistantEffect.Notepad => "notepad.exe",
            AssistantEffect.Calculator => "calc.exe",
            AssistantEffect.Paint => "mspaint.exe",
            AssistantEffect.Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            _ => throw new NotSupportedException()
        };
        // The command selects one built-in app. No arguments or shell input.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        if (process == null) throw new IOException();
    }
}

// All requests arrive on the owner context. One immutable proposal owns its
// original input, displayed output and effect until cancellation or consumption.
public sealed partial class Host
{
    sealed record Proposal(string Id, AssistantInput Input, AssistantEffect Effect, string Text);
    readonly IAssistantService writer;
    readonly IAssistantActions actions;
    Proposal? proposal;
    // The entire plan must be local and reversible or read-only. All other
    // plans are previewed before any of their steps can start.
    static bool DirectStep(StepDraft step) => BrowserSearch.IsAction(step.Name) || DesktopApps.IsExtra(step.Name) || step.Name is CommandParser.Draft or
        "Open Notepad" or "Open Calculator" or "Open Paint" or "Open Settings" or "Open File Explorer" or
        CommandParser.Calculate or CommandParser.Wait or CommandParser.Remind or
        CommandParser.Min or CommandParser.Max or CommandParser.Restore;

    string Answer(string request, string text, bool truncated = false, string? kind = null, string status = "")
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192 || text.Contains('\0'))
            return AssistantError("Try asking a shorter question.");
        response = text.Trim();
        if (!truncated) Remember(request, response, kind);
        taskDetail = truncated ? "Answer cut short. Try a narrower question." : status;
        Refresh();
        return "";
    }

    string response = "", taskDetail = "";
    CancellationTokenSource? drafting;
    static readonly Regex Note = new(
        @"^(?:save (?:a )?note|take a note|note banao|नोट बनाओ)(?:[.:,।]?\s+|:\s*|[.।]?$)(?<body>[\s\S]*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));

    // Flag likely changes rather than rewriting a translation from a guessed date.
    static readonly string[] CalendarWords =
    [
        "monday|सोमवार|somvaar|somvar", "tuesday|मंगलवार|mangalvaar|mangalvar",
        "wednesday|बुधवार|budhvaar|budhvar", "thursday|गुरुवार|बृहस्पतिवार|guruvaar|guruvar",
        "friday|शुक्रवार|shukravar|shukravaar", "saturday|शनिवार|shanivar|shanivaar",
        "sunday|रविवार|ravivar|ravivaar", "today|आज|aaj", "yesterday|tomorrow|कल|kal"
    ];

    static bool ChangedDatesOrNumbers(string source, string result)
    {
        static IEnumerable<string> Numbers(string value) => Regex.Matches(value, @"\d+")
            .Select(m => string.Concat(m.Value.Select(c => (char)('0' + (int)char.GetNumericValue(c))))).Order(StringComparer.Ordinal);
        static bool Contains(string value, string pattern) => Regex.IsMatch(value,
            @"(?<![\p{L}\p{M}])(?:" + pattern + @")(?![\p{L}\p{M}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return !Numbers(source).SequenceEqual(Numbers(result)) ||
            CalendarWords.Any(p => Contains(source, p) != Contains(result, p));
    }

    static string DraftReview(AssistantInput input, string result)
    {
        if (LocalWriter.Language(input.Instruction) == "") return "Check the draft before replacing the Windows clipboard.";
        if (ChangedDatesOrNumbers(input.Source, result))
            return "Check dates and numbers. The translation may have changed them. Copy replaces the Windows clipboard.";
        return "Check names, times and meaning before replacing the Windows clipboard.";
    }

    // A follow-up can reuse the selected destination, never the prior search terms.
    (string Target, bool Clarifying)? searchContext;
    void RememberDestination(string target, bool clarifying = false) =>
        searchContext = (target, clarifying);

    void ResetAssistant(bool keepReply = true)
    {
        if (!keepReply) { ClearConversation(); unfinished = null; }
        if (executing != null) { executing.Cancel(); return; }
        pendingPlan = null;
        pendingResearch = null;
        pendingInternships = null;
        internshipSources = false;
        webSources = false;
        researchSpans = [];
        planVisible = false;
        planText = "";
        drafting?.Cancel();
        if (!disposed) dictation.ForgetAssistantInput();
        proposal = null;
        response = taskDetail = "";
    }

    string Prepare(AssistantInput input, AssistantEffect effect, string text, bool truncated = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192 || text.Contains('\0'))
            return AssistantError("No usable result. Try a shorter instruction.");
        proposal = new(Guid.NewGuid().ToString("N"), input, effect, text);
        response = text;
        taskDetail = effect switch
        {
            AssistantEffect.Copy => (truncated ? "Output limit reached. This draft may be incomplete. " : "") +
                DraftReview(input, text),
            AssistantEffect.SavedNote => "Review this text before adding it to your local Notes.",
            AssistantEffect.Note => "Save a new plain text file at " + Path.Combine(actions.NotesDirectory, proposal.Id + ".txt"),
            _ => "Open " + effect + " on this PC without arguments."
        };
        Refresh();
        return "";
    }

    string AssistantError(string message)
    {
        proposal = null;
        response = "";
        taskDetail = message;
        Refresh();
        return message;
    }

    async Task<string> OpenDraftAsync(AssistantInput input, StepDraft[] commands, CancellationToken token)
    {
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        executing = busy = op;
        progress = 0;
        taskDetail = "Opening a blank Notepad document…";
        Refresh();
        try
        {
            if (await actions.TryOpenDraftAsync(commands[0].Parameter, op.Token))
            {
                taskDetail = "Entered the text in a new Notepad document. Use Ctrl+S to save it.";
                Log("Completed · Notepad draft");
                return "";
            }
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { taskDetail = "Draft cancelled."; return ""; }
        catch (Exception) { /* Offer a reviewed copy below, without retrying the insertion. */ }
        finally { executing = busy = null; if (!disposed) Refresh(); }
        op.Token.ThrowIfCancellationRequested();
        if (disposed) return "";
        var result = await PreparePlanAsync(input, commands, token);
        if (pendingPlan != null)
        {
            taskDetail = "I couldn’t verify a blank Notepad editor. Check Notepad first. You can save a separate note below.";
            Refresh();
        }
        return result;
    }

    async Task<string> SubmitAsync(AssistantInput input, CancellationToken token, bool direct = false)
    {
        var retry = unfinished;
        unfinished = null;
        var destination = direct && input.Source.Length == 0 ? searchContext : null;
        var previous = direct ? selectedReply : "";
        if (searchContext is { Clarifying: true }) searchContext = null;
        ResetAssistant();
        if (string.IsNullOrWhiteSpace(input.Instruction) || input.Instruction.Length > 1500 ||
            input.Source.Length > 6000 || input.Style.Length > 160 ||
            input.Instruction.Contains('\0') || input.Source.Contains('\0') || input.Style.Contains('\0'))
            return AssistantError("Use up to 1,500 characters for the instruction, 6,000 for source text and 160 for style.");
        string instruction = input.Instruction.Trim();
        if (AssistantInput.IsRun(instruction)) return AssistantError("Say the full request, such as “Open Calculator”.");
        if (direct && input.Source.Length == 0)
        {
            try
            {
                if (HandleMemory(input.Instruction.Trim(), ref instruction, ref previous) is { } handled)
                    return handled;
            }
            catch (ArgumentException e) { return AssistantError(e.Message); }
            catch (RegexMatchTimeoutException) { return AssistantError("Try a shorter reference to an earlier turn."); }
        }
        bool chatOnly = false;
        bool question = CommandParser.IsQuestion(instruction);
        if (question && string.IsNullOrWhiteSpace(input.Source) && Calculation.FromQuestion(instruction) is { } math)
            return Answer(input.Instruction, math.Display, kind: "Calculation");
        try
        {
            if (offlineOnly && !question && FormRequest.IsMatch(CommandParser.Key(CommandParser.Normalize(instruction))))
                return AssistantError(WebDisabled);
            if (direct && !question && FormRequest.Match(CommandParser.Key(CommandParser.Normalize(instruction))) is { Success: true } form)
                return await PrepareFormAsync(input, form.Groups["draft"].Success, token);
            if (direct && input.Source.Length == 0 && RetryRequest(instruction))
                return await ReviewRemainingAsync(input, retry, token);
            if (direct && !question && string.IsNullOrWhiteSpace(input.Source) &&
                InternshipIntent(CommandParser.Key(CommandParser.Normalize(instruction))) is { } jobTask)
                return await StartInternshipsAsync(input, jobTask, token);
            var goalWords = CommandParser.Key(CommandParser.Normalize(instruction));
            bool general = direct && CanPlanGoal(instruction, question, destination != null);
            if (direct && string.IsNullOrWhiteSpace(input.Source) && (!general || SimpleLookup(goalWords)) &&
                PublicIntent(goalWords, question, destination != null) is { } webTask)
                return await StartWebAsync(input, webTask, token);
            if (direct && Cloud.Connected)
            {
                var words = CommandParser.Key(CommandParser.Normalize(instruction));
                // Local data stays local. A saved note, a routine and literal
                // dictation are never part of an online planning request.
                if (StoredSource.IsMatch(words))
                {
                    if (agent is ILocalConversation && agent.Available)
                        return await OfflineTaskAsync(input, instruction, previous, question, token) ??
                            AssistantError("Use the local assistant to work with a saved note.");
                    return AssistantError("The local model is needed to work with a saved note.");
                }
                if (!question && ExplicitSave.IsMatch(words))
                {
                    string value = input.Source.Length == 0 ? previous : input.Source;
                    return await DeliverReplyAsync(input, value, true, token);
                }
                // A request to author a draft in Notepad is different from a
                // literal insertion. Preserve quoted and explicit typing requests.
                bool pad = CommandParser.TryNotepadText(instruction, out var body);
                bool author = pad && !AgentPlan.Mentions(words, "type|verbatim|exactly|word for word|टाइप") &&
                    Regex.IsMatch(body, @"^(?:(?:me|us) )?(?:a|an|the|one|ek|एक) .+", RegexOptions.IgnoreCase) &&
                    (AgentPlan.TextIntent(body) || AgentPlan.Mentions(body,
                        "about|on|for|regarding|story|poem|summary|paragraph|essay|script|brief|report|proposal|कविता|कहानी"));
                bool local = CommandParser.IsRoutineRequest(words) || Note.IsMatch(words) ||
                    (!author && (DataBoundary.IsMatch(words) || pad)) ||
                    EditorProject.Matches(words, false);
                if (!local)
                {
                    if (!question && !string.IsNullOrWhiteSpace(input.Source) && ResearchIntent(words) is { } research)
                    {
                        if (research.Writing.Length != 0)
                            return await ResearchDraftAsync(input, research, token);
                    }
                    if (offlineOnly && !question && (NetworkAction.IsMatch(words) ||
                        CommandStart.IsMatch(words) && DesktopApps.Mentioned(words).Any(IsOnlineApp)))
                        return AssistantError(WebDisabled);
                    return await OnlineTaskAsync(input, instruction, question, token);
                }
            }
            if (general)
            {
                var result = await TryAgentAsync(input, instruction, previous, token, general: true, question: question);
                // A semantic answer decision may only enter the local conversation
                // writer. It cannot fall through to a second action interpreter.
                return result ?? await OfflineTaskAsync(input, instruction, previous, true, token) ??
                    AssistantError("I couldn’t complete a local reply. No actions ran.");
            }
            if (offlineOnly && direct && await OfflineTaskAsync(input, instruction, previous, question, token) is string localResult)
                return localResult;
            if (destination is { } current && !question &&
                BrowserSearch.Continue(CommandParser.Key(CommandParser.Normalize(instruction)), current.Target, current.Clarifying) is StepDraft next)
                return await PreparePlanAsync(input, CommandParser.ValidateAll([next], transient: true), token, runNow: true);
            if (!Cloud.Connected && AppCatalog != null && direct && !question && input.Source.Length == 0 &&
                RegisteredLaunches(instruction) is { } launches)
                return await PreparePlanAsync(input, launches, token, chain: new("", input.Instruction, "", ["Windows apps"]));
            if (direct && !question && UseAgent(instruction))
            {
                if (await TryAgentAsync(input, instruction, previous, token) is string agentResult)
                    return agentResult;
                // A knowledge classification must never fall through into a second action parser.
                chatOnly = question = true;
            }
            if (direct && input.Source.Length == 0 && !question &&
                await TryChainAsync(input, instruction, previous, token) is string chainResult)
                return chainResult;
            if (direct && input.Source.Length == 0 && !question &&
                WorkspaceGoal.Match(CommandParser.Key(CommandParser.Normalize(instruction))) is { Success: true } goal)
                return await SuggestWorkspaceAsync(input, goal.Groups["goal"].Value, token);
            if (direct && !chatOnly && (!question || previous.Length > 0) && AssistantFlow.Read(instruction, question) is { } flow &&
                (input.Source.Length == 0 || (flow is { Initial.Length: 0, Math: null } &&
                    flow.Target != AssistantFlow.Output.Answer)))
                return await RunFlowAsync(input, flow, input.Source.Length > 0 ? input.Source : previous, token);
            var commands = question ? null : CommandParser.Parse(instruction, profile.Routines, direct && string.IsNullOrWhiteSpace(input.Source));
            if (commands != null)
            {
                if (offlineOnly && commands.Any(UsesWeb)) return AssistantError(WebDisabled);
                if (commands.Any(s => BrowserSearch.IsChoice(s.Name)))
                {
                    if (input.Source.Length != 0) return AssistantError("Clear the source before opening a page.");
                    commands = await ResolvePagesAsync(commands, token);
                    if (commands == null || token.IsCancellationRequested || disposed) return "Task cancelled.";
                }
                if (direct && string.IsNullOrWhiteSpace(input.Source) &&
                    commands is [{ Name: CommandParser.Note, Parameter.Length: > 0 }, { Name: CommandParser.OpenNote }] &&
                    CommandParser.TryNotepadText(instruction, out _))
                    return await OpenDraftAsync(input, commands, token);
                if (direct && string.IsNullOrWhiteSpace(input.Source) && commands.All(DirectStep))
                    return await PreparePlanAsync(input, commands, token, runNow: true);
                if (commands is [{ Name: "Open Notepad" or "Open Calculator" or "Open Paint" } one])
                {
                    if (!string.IsNullOrWhiteSpace(input.Source)) return AssistantError("Clear the source text before requesting an app launch.");
                    return Prepare(input, LaunchEffect(one.Name), one.Name);
                }
                return await PreparePlanAsync(input, commands, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return "Task cancelled."; }
        catch (BrowserSearch.NeedQuery missing) when (direct && input.Source.Length == 0)
        {
            RememberDestination(missing.Destination, clarifying: true);
            return AssistantError(missing.Message);
        }
        catch (ArgumentException ex) { return AssistantError(ex.Message); }
        catch (RegexMatchTimeoutException) { return AssistantError("Try a shorter request. No steps ran."); }
        if (!question && string.IsNullOrWhiteSpace(input.Source) && Regex.IsMatch(instruction,
            @"^(?:(?:lilt|please) )?(open|launch|start(?! writing\b)|send|delete|run)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return AssistantError("Use the actions listed in Routines. For messages, ask for a draft.");
        var match = Note.Match(instruction);
        if (!question && match.Success)
        {
            var body = match.Groups["body"].Value.Trim();
            if (body.Length > 0 && !string.IsNullOrWhiteSpace(input.Source))
                return AssistantError("Use “Save note” with the source text, or clear the source and dictate the note.");
            if (body.Length == 0) body = input.Source;
            if (string.IsNullOrWhiteSpace(body)) return AssistantError("Add some text to the note first.");
            return Prepare(input, AssistantEffect.Note, body);
        }
        if (string.IsNullOrWhiteSpace(input.Source) && LocalWriter.Language(instruction) != "")
            return AssistantError("Paste or type the text you want to translate in Source text.");
        bool answerOnly = direct && (question || string.IsNullOrWhiteSpace(input.Source));
        if (!writer.Available)
            return AssistantError("Install the local writing model with InstallAssistant.ps1. App and note commands still work.");
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        try
        {
            engine?.ReleaseModel();
            taskDetail = answerOnly ? "Thinking…" : "Writing on this PC…";
            Refresh();
            var request = new WritingRequest(instruction, input.Source, input.Style);
            var result = answerOnly && input.Source.Length == 0
                ? await ChatAsync(request, op.Token)
                : await writer.DraftAsync(request, op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (answerOnly) return Answer(input.Instruction, result.Text, result.Truncated);
            return Prepare(input, AssistantEffect.Copy, result.Text, result.Truncated);
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Draft cancelled."; }
        catch (ArgumentException) { return AssistantError("The model needs a shorter instruction or source text."); }
        catch (Exception)
        {
            return AssistantError("The local model stopped. Check available memory and the model installation, then retry.");
        }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
    }

    string Approve(AssistantApproval approval, CancellationToken token)
    {
        var plan = proposal;
        if (plan == null || plan.Id != approval.Id || plan.Input != approval.Input)
            throw new InvalidOperationException("Review the current draft first.");
        token.ThrowIfCancellationRequested();
        proposal = null;
        try
        {
            if (plan.Effect == AssistantEffect.SavedNote)
            {
                if (store is not INoteStore notes) return AssistantError("Local Notes storage is unavailable.");
                notes.SaveNote(new(Guid.ParseExact(plan.Id, "N"), DateTimeOffset.Now, plan.Text));
            }
            else actions.Execute(plan.Effect, plan.Text, plan.Id);
            Log("Completed · " + plan.Effect);
            taskDetail = plan.Effect switch
            {
                AssistantEffect.SavedNote => "Saved to Notes on this PC.",
                AssistantEffect.Copy => "Copied to the Windows clipboard.",
                AssistantEffect.Note => "Saved to " + Path.Combine(actions.NotesDirectory, plan.Id + ".txt"),
                _ => "Launch requested for " + plan.Effect + "."
            };
        }
        catch { Log("Failed · " + plan.Effect); taskDetail = "The action could not be completed. Check the destination before trying again."; }
        Refresh();
        return "";
    }
}
