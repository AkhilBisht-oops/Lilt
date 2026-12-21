using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    bool offlineOnly;
    const string WebDisabled = "Web actions are off. I can draft text here. Enable web actions to open online services.";
    static bool IsOnlineApp(string name) => AgentPlan.IsBrowser(name) || BrowserSearch.Home(name) != null;
    static bool UsesWeb(StepDraft step) => BrowserSearch.IsAction(step.Name) || BrowserSearch.IsChoice(step.Name) ||
        step.Name == Site || ServiceOrder.Known(step.Name) ||
        step.Name.StartsWith("Open ", StringComparison.Ordinal) && IsOnlineApp(step.Name[5..]);

    bool CanDeliverReply => (agent.Available || Cloud.Connected) && busy == null && proposal == null && pendingPlan == null &&
        !planVisible && response == selectedReply && UsableDraft(response);
    async Task<string> DeliverReplyAsync(AssistantInput input, string value, bool save, CancellationToken token)
    {
        if (!UsableDraft(value)) return AssistantError("Choose a shorter reply first.");
        if (save)
        {
            if (value.Length > NoteDraft.Limit) return AssistantError($"Shorten the note to {NoteDraft.Limit} characters first.");
            return Prepare(input, AssistantEffect.SavedNote, value);
        }
        return await PreparePlanAsync(input, ValidateAll([new(Draft, value)], transient: true),
            token, runNow: true, chain: new(value, input.Instruction, "Draft", ["Local reply"]));
    }

    static readonly Regex StoredSource = ChatPattern(
        @"\b(?:my |the )?(?:latest|last|most recent) (?:saved |lilt )?note\b|(?:पिछला|आखिरी) नोट");
    static readonly Regex ExplicitSave = ChatPattern(
        @"^(?:save|keep|store|add) (?:it|that|this|the (?:draft|answer|result|reply)|my draft)(?: as (?:a )?(?:new )?note| (?:in|to) (?:my |lilt )?notes)?$");
    static readonly Regex SaveEnding = ChatPattern(
        @"(?:[,;]?\s+(?:and then|then|and|aur|और)\s+)(?:save|store|keep) (?:it|that|this|the result) (?:as (?:a )?note|(?:in|to) (?:my |lilt )?notes)$");
    static readonly Regex NetworkAction = ChatPattern(
        @"\b(?:search (?:the )?(?:web|internet|online)|browse (?:the )?(?:web|internet)|open (?:my )?(?:g ?mail|whats ?app|spotify)|go online|https?://|www\.|send (?:this|it|an email|a message))\b");
    static readonly Regex CommandStart = ChatPattern(
        @"^(?:(?:lilt|please|can you|could you|will you|would you)[, ]+)*(?:open|start|launch|play|pause|resume|run|switch to|bring up|go to|search|browse|visit|send|close|delete|install|download|upload|submit|खोलो)\b");
    static readonly Regex ToEditor = ChatPattern(
        @"\b(?:in|into|to|using|on) (?:a |the )?(?:new |blank )?(?:note ?pad|note ?book|text editor|नोटपैड|नोटबुक)$");
    static readonly Regex FormatRequest = ChatPattern(
        @"\b(?:compose|draft|write|rewrite|create|summari[sz]e|turn|convert|translate|produce|edit|improve|plan|design|prepare|format|make|likho|likh|बनाओ|लिखो)\b");

    LocalTurn TurnFor(string task, string source, string style, string previous, string observations = "") =>
        new(task, source, style, previous, RelevantTurns(task), DateTimeOffset.Now, observations);

    // Ordinary requests go directly to local reasoning. No need to name a
    // destination or predict a recognized command. Only user input (never
    // history or model output) can route an action to the desktop executor.
    async Task<string?> OfflineTaskAsync(AssistantInput input, string instruction, string previous,
        bool question, CancellationToken token)
    {
        string words = Key(Normalize(instruction));
        string source = input.Source;
        string existing = source.Length == 0 ? previous : source;
        if (!question && ExplicitSave.IsMatch(words))
            return existing.Length == 0 ? AssistantError("Write a draft or choose a reply to save first.") :
                await DeliverReplyAsync(input, existing, true, token);

        bool save = !question && SaveEnding.IsMatch(words) && !Negated.IsMatch(words);
        var names = DesktopApps.Mentioned(words);
        bool hasOnlineTarget = names.Any(IsOnlineApp);
        bool isAction = CommandStart.IsMatch(words);
        bool writing = FormatRequest.IsMatch(words);
        // App names can also be subjects ("a 100 word story about music").
        // Only route writing to an app if the instruction specifies a handoff.
        bool desktopGoal = isAction || Regex.IsMatch(words,
            @"\b(?:open|launch|paste|put|insert|bring up|start|kholo|खोलो|खोल|खोलना|maximi[sz]e|minimi[sz]e)\b",
            RegexOptions.IgnoreCase);
        bool onlyEditor = names is ["Notepad"] || names.Contains("Notepad") && writing && !desktopGoal;
        bool toEditor = !question && onlyEditor && ToEditor.IsMatch(words) && !Negated.IsMatch(words) && !save;
        if (!question)
        {
            if (IsRoutineRequest(words) || DataBoundary.IsMatch(words) || Note.IsMatch(words) ||
                TryNotepadText(instruction, out _)) return null;
            if (AgentPlan.Unsupported(words) && (isAction || !writing || names.Length > 0))
                return AssistantError("I can help write or explain this, but I can’t run that operation. Nothing changed.");
            if (NetworkAction.IsMatch(words) || (hasOnlineTarget && (isAction || !writing && !AgentPlan.TextIntent(words))) ||
                ApplyRole.IsMatch(words)) return AssistantError(WebDisabled);
            if (toEditor && AssistantFlow.Read(words, false) is { Initial.Length: 0, Revisions.Length: 0, Math: null, Target: AssistantFlow.Output.Notepad })
                return existing.Length == 0 ? AssistantError("Choose a reply to put into Notepad first.") :
                    await DeliverReplyAsync(input, existing, false, token);
            // Keep app planning and existing precise local operations available.
            if (!save && !toEditor && (isAction || names.Any(a => !IsOnlineApp(a)) &&
                (desktopGoal || !writing || names.Contains("Notepad") && !Negated.IsMatch(words)) ||
                words.StartsWith("copy ", StringComparison.OrdinalIgnoreCase) || WorkspaceGoal.IsMatch(words) ||
                WorkspaceOperations(words))) return null;
            if (!save && !toEditor && !writing && AgentPlan.MathIntent(words))
            {
                try { if (Calculation.FromCommand(words) is not null) return null; }
                catch (ArgumentException) { /* Natural language arithmetic goes to the local reasoning loop. */ }
            }
            if (toEditor && (AgentPlan.MathIntent(words) && !writing || Regex.IsMatch(words, @"\b(?:open|running|supported) windows\b", RegexOptions.IgnoreCase)))
                return null;
        }
        if (agent is not ILocalConversation local || !agent.Available) return null;

        if (save) instruction = SaveEnding.Replace(Key(instruction), "");
        if (toEditor) instruction = ToEditor.Replace(Key(instruction), "");
        string observation = "";
        if (StoredSource.IsMatch(words))
        {
            if (source.Length > 0) return AssistantError("Choose the saved note or the supplied source text, one at a time.");
            try { source = RecentNotes().FirstOrDefault()?.Text ?? ""; }
            catch { return AssistantError("I couldn’t read the latest saved note. No changes were made."); }
            if (!UsableDraft(source)) return AssistantError("I couldn’t find a usable saved note in Lilt Notes.");
            if (toEditor && isAction && !writing) return await DeliverReplyAsync(input, source, false, token);
            observation = "Source is the latest note saved in Lilt.";
        }
        if (Regex.IsMatch(words, @"\b(?:windows|running apps|open apps|currently open)\b", RegexOptions.IgnoreCase) &&
            Regex.IsMatch(words, @"\b(?:which|check|count|list|running|open)\b", RegexOptions.IgnoreCase))
            observation += "\nSupported windows on this PC:\n" + WindowCounts();
        if (Regex.IsMatch(words, @"\b(?:word count|how many words|number of words|count (?:the )?words)\b", RegexOptions.IgnoreCase) &&
            (existing.Length != 0 || source.Length != 0))
        {
            int count = Regex.Matches(source.Length > 0 ? source : existing, @"\S+").Count;
            if (!save && !toEditor && !writing) return Answer(input.Instruction, $"{count} words.");
            observation += $"\nWord count of text: {count}.";
        }

        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        LocalReply reply;
        try
        {
            engine?.ReleaseModel();
            writer.Release();
            taskDetail = source.Length != 0 ? "Working with your text on this PC…" : "Thinking on this PC…";
            Refresh();
            reply = await local.RespondAsync(TurnFor(instruction, source, input.Style, previous, observation), op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (!UsableDraft(reply.Text)) throw new InvalidDataException();
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Cancelled."; }
        catch (Exception)
        {
            return AssistantError("The offline model couldn’t finish. Your text is unchanged. Try a shorter request.");
        }
        finally
        {
            drafting = busy = null;
            if (!disposed) Refresh();
        }
        if (disposed || op.IsCancellationRequested) return "";
        if (reply.Original)
        {
            response = reply.Text;
            taskDetail = string.Join(" · ", reply.Evidence);
            Refresh();
            return "";
        }
        if (toEditor || save)
        {
            if (save) Remember(input.Instruction, reply.Text, "Draft");
            return await DeliverReplyAsync(input, reply.Text, save, token);
        }
        var result = Answer(input.Instruction, reply.Text, kind: writing || source.Length > 0 ? "Draft" : null);
        var details = new List<string>();
        if (StoredSource.IsMatch(words)) details.Add("Used the latest saved note");
        details.AddRange(reply.Evidence);
        if (details.Count != 0) { taskDetail = string.Join(" · ", details); Refresh(); }
        return result;
    }

    static bool WorkspaceOperations(string words) =>
        Regex.IsMatch(words, @"^(?:set a reminder|remind me|wait |maximize |minimize |restore )", RegexOptions.IgnoreCase);
}
