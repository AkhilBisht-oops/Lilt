using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

// Only a user instruction supplies a destination. Answers and intermediate
// results are values, never input to the command parser.
internal sealed record AssistantFlow(string Initial, string[] Revisions, Calculation? Math, AssistantFlow.Output Target)
{
    internal enum Output { Answer, Notepad, Copy, Save }
    const string Pad = @"(?:(?:a |the )?(?:new |blank )?(?:note ?pad|note ?book|text editor|नोटपैड|नोटबुक))";
    const string Reference = @"(?:it|that|this|these|(?:the |your |my )?(?:(?:last|previous) )?(?:answer|response|reply|draft|text|result|summary|output|translation|message))";
    const string Join = @"(?:\s*[,;]\s*|\s+(?:and then|and|then|aur phir|aur|phir|और|फिर)\s+)";
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static Regex Pattern(string pattern) => new(pattern, Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex CalculatorResult = Pattern(@"^(?<math>(?:open (?:the )?calculator|calculator kholo|calculate|compute|solve|work out) .+?)" + Join +
        @"(?<destination>(?:put|type|show|write|paste|insert|place|copy|save|add) .+)$");
    static readonly Regex PadStart = Pattern(@"^(?:(?:open|start|launch) " + Pad + "|" + Pad +
        @" (?:kholo|open karo|खोलो))" + Join + @"(?<body>.+)$");
    static readonly Regex PadEnd = Pattern(@"^(.+?) (?:in|into|on|using) " + Pad + "$");
    static readonly Regex SendDraft = Pattern(@"^(?:(?:put|write|type|paste|show|open|place|add|insert)(?: down)? " +
        Reference + @" (?:in|into|on|to) " + Pad + "|(?:isko|ise|इसे) " + Pad +
        @" (?:me|mein|में) (?:likh do|likho|लिखो|लिख दो))$");
    static readonly Regex SendCopy = Pattern(@"^copy " + Reference + @"(?: to (?:the )?clipboard)?$");
    static readonly Regex SendNote = Pattern(@"^save " + Reference + @"(?: as (?:a )?note)?$");
    static readonly Regex Transform = Pattern(@"^(?:(?:make|turn|convert|rewrite|rephrase|translate|summarize|summarise|shorten|expand|simplify|explain|improve|polish|format|condense|change) " +
        Reference + @"(?: .+)?|give me (?:another|a shorter|a simpler|a longer|a more formal) (?:one|version|example)|" +
        @"(?:add|give me) (?:more detail|an example|more examples)|continue|go on|what does that mean|" +
        @"(?:what|how) about .+|(?:why|how) (?:is|does|did|would|can|will) (?:it|that|this|they|those)(?: .+)?|" +
        @"(?:tell me more|elaborate|go deeper|give an example)(?: (?:about|on|of) (?:it|that|this))?|" +
        @"(?:isko|ise|इसे) .{1,80} (?:karo|kar do|करो|कर दो))$");
    static readonly Regex Translate = Pattern(@"^translate " + Reference + @" (?:to|into|in) (Hindi|English|Hinglish)$");
    static readonly Regex Write = Pattern(@"^(?:compose|draft|prepare|generate|create|write|give me|make|summari[sz]e|rewrite|translate|list|plan|brainstorm|suggest|design|outline|produce|build) .+");
    static readonly Regex Content = Pattern(@"^write (?:me )?(?:(?:a|an|the|some|two|three|four|five|\d+) )?(?:[\p{L}\d-]+ ){0,4}(?:email|e-mail|letter|application|report|notes?|essay|speech|paragraphs?|poem|story|lines?|sentences?|message|summary|plan|schedule|list|checklist|outline|ideas?|points?|code|program|function|article|bio|caption|proposal|reply|introduction|cover letter)(?: (?:about|on|of|for|to|asking|requesting|explaining|that|regarding|from|saying|in|with|introducing|describing|based) .+)?$");
    static readonly Regex Sequence = Pattern(Join + @"(?=(?:make|turn|convert|rewrite|rephrase|translate|summarize|summarise|shorten|expand|simplify|explain|improve|polish|format|condense|change|put|write|type|paste|show|open|place|add|insert|copy|save|send|run|delete|post|launch|start|search|upload|download|close|install|call|share|publish|remind|isko|ise)\b)");
    static readonly Regex RefOnly = Pattern(@"^(?:write|type|paste|put|show|insert|add)(?: down)? " + Reference + @"$");
    static readonly Regex Numbers = Pattern(@"^(?:calculate|compute|solve|work out)\b");
    static readonly Regex UnsafeContinuation = Pattern(@"\b(?:don['’]t|do not|never|without|instead of|no need to)\b");

    static Output? Destination(string clause)
    {
        if (SendDraft.IsMatch(clause)) return Output.Notepad;
        if (SendCopy.IsMatch(clause)) return Output.Copy;
        if (SendNote.IsMatch(clause)) return Output.Save;
        return null;
    }

    internal static bool IsRevision(string part) => Transform.IsMatch(part);
    internal static bool IsComposition(string part) => Content.IsMatch(part) ||
        (Write.IsMatch(part) && !part.StartsWith("write ", StringComparison.OrdinalIgnoreCase));
    internal static string Revision(string part)
    {
        var match = Translate.Match(part);
        if (!match.Success) return part;
        return match.Groups[1].Value.ToLowerInvariant() switch
        {
            "hindi" => AssistantInput.ToHindi,
            "hinglish" => AssistantInput.ToHinglish,
            _ => AssistantInput.ToEnglish
        };
    }

    public static AssistantFlow? Read(string request, bool question)
    {
        string words = CommandParser.Key(CommandParser.Normalize(request));
        bool edit = Transform.IsMatch(words);
        // Questions remain text-only, including requests to explain commands.
        if (question && !edit) return null;
        // A follow-up question can read the last reply but never select a destination.
        if (question) return new("", [Revision(words)], null, Output.Answer);
        if (Destination(words) is Output send) return new("", [], null, send);
        if (UnsafeContinuation.IsMatch(words)) return null;
        var transfer = CalculatorResult.Match(words);
        if (transfer.Success && Destination(transfer.Groups["destination"].Value) is Output mathTarget &&
            Calculation.FromCommand(transfer.Groups["math"].Value) is { } math)
            return new("", [], math, mathTarget);

        var pad = PadStart.Match(words);
        bool openFirst = pad.Success;
        if (openFirst)
        {
            words = pad.Groups["body"].Value;
            if (RefOnly.IsMatch(words) && !words.Equals("write this", StringComparison.OrdinalIgnoreCase))
                return new("", [], null, Output.Notepad);
            // "Type ..." and ordinary dictation remain literal, even if they
            // mention another app or contain a conjunction.
            if (!Content.IsMatch(words) && !Pattern(@"^(?:compose|draft|generate|create|prepare|summari[sz]e|rewrite|translate|make|list|plan) ").IsMatch(words))
                return null;
        }
        if (!openFirst && !Write.IsMatch(words) && !Numbers.IsMatch(words) && !edit) return null;
        var target = openFirst ? Output.Notepad : Output.Answer;
        var steps = Sequence.Split(words).ToList();
        if (!openFirst && steps.Count > 1 && Destination(steps[^1]) is Output output)
        {
            target = output;
            steps.RemoveAt(steps.Count - 1);
        }
        else if (!openFirst && PadEnd.Match(steps[^1]) is { Success: true } ending)
        {
            if (!Write.IsMatch(steps[0]) && !edit) return null;
            steps[^1] = ending.Groups[1].Value;
            target = Output.Notepad;
        }
        if (target == Output.Answer && steps.Count == 1 && !edit) return null;
        if (steps.Count > 4) throw new ArgumentException("Try up to four writing or calculation steps at once.");
        if (steps.Skip(1).Any(s => !Transform.IsMatch(s)))
        {
            if (target == Output.Answer && !edit) return null;
            throw new ArgumentException("I couldn’t connect all those steps. Try drafting first, then say “Put that in Notepad”. No steps ran.");
        }
        string first = steps[0];
        if (first.Length == 0) return null;
        bool previous = Transform.IsMatch(first);
        Calculation? calc = null;
        if (!previous && Numbers.IsMatch(first))
        {
            calc = Calculation.FromCommand(first);
            if (calc == null) return null;
        }
        string initial = previous || calc != null ? "" : first;
        return new(initial, steps.Skip(previous ? 0 : 1).Select(Revision).ToArray(), calc, target);
    }
}

public sealed partial class Host
{
    async Task<string> RunFlowAsync(AssistantInput input, AssistantFlow flow, string previous, CancellationToken token)
    {
        bool writes = flow.Initial.Length > 0 || flow.Revisions.Length > 0;
        string value = flow.Math?.Display ?? (flow.Initial.Length == 0 ? previous : "");
        if (flow.Initial.Length == 0 && value.Length == 0)
            return AssistantError("There’s no recent reply to use. Ask a question or request a draft first.");
        if (writes && !writer.Available)
            return AssistantError("This task needs the offline writing model. Install it with InstallAssistant.ps1.");
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        try
        {
            if (writes) engine?.ReleaseModel();
            string[] instructions = flow.Initial.Length > 0 ? [flow.Initial, .. flow.Revisions] : flow.Revisions;
            for (int i = 0; i < instructions.Length; i++)
            {
                op.Token.ThrowIfCancellationRequested();
                taskDetail = $"Writing on this PC · {i + 1} of {instructions.Length}";
                Refresh();
                string source = value;
                var request = new WritingRequest(instructions[i], source, input.Style);
                var result = i == 0 && input.Source.Length == 0 && (source.Length == 0 ||
                    CommandParser.IsQuestion(input.Instruction) && writer is IConversationWriter &&
                    !Reference.IsMatch(input.Instruction))
                    ? await ChatAsync(request with { Source = "" }, op.Token)
                    : await writer.DraftAsync(request, op.Token);
                op.Token.ThrowIfCancellationRequested();
                value = result.Text.Trim();
                if (value.Length == 0 || value.Contains('\0'))
                    return AssistantError("The writer returned no usable text. Try a shorter request.");
                if (result.Truncated || value.Length > 6000)
                {
                    response = value.Length > 8192 ? value[..8192] : value;
                    taskDetail = "The reply was too long to finish the task. No app opened. Try requesting a shorter version.";
                    return "";
                }
                if (LocalWriter.Language(instructions[i]) != "" && ChangedDatesOrNumbers(source, value))
                {
                    response = value;
                    taskDetail = "Check the dates and numbers. The translation may have changed them. I stopped before taking any action.";
                    return "";
                }
            }
            op.Token.ThrowIfCancellationRequested();
            if (flow.Math != null)
            {
                taskDetail = "Checking the result in Calculator…";
                Refresh();
                await calculator.ShowAsync(flow.Math, op.Token);
                op.Token.ThrowIfCancellationRequested();
            }
            string kind = flow.Math != null ? "Calculation" :
                CommandParser.IsQuestion(input.Instruction) ? "Answer" : "Draft";
            switch (flow.Target)
            {
                case AssistantFlow.Output.Copy: return Prepare(input, AssistantEffect.Copy, value);
                case AssistantFlow.Output.Save: return Prepare(input, AssistantEffect.Note, value);
                case AssistantFlow.Output.Notepad:
                    response = value;
                    taskDetail = "Opening a new Notepad draft…";
                    Refresh();
                    bool entered;
                    try { entered = await actions.TryOpenDraftAsync(value, op.Token); }
                    catch (OperationCanceledException) when (op.IsCancellationRequested) { throw; }
                    catch { entered = false; }
                    op.Token.ThrowIfCancellationRequested();
                    if (input.Source.Length == 0 && writes) Remember(input.Instruction, value, kind);
                    else if (entered) RememberAction(["Write in Notepad"]);
                    taskDetail = entered ? "Entered the draft in a new Notepad document. Use Ctrl+S to save."
                        : "I couldn’t verify the new Notepad document. Check it before retrying. Your text is below.";
                    Log(entered ? "Completed · Notepad draft" : "Unconfirmed · Notepad draft");
                    return "";
                default: return Answer(input.Instruction, value, kind: kind);
            }
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            ResetAssistant();
            return "Task cancelled.";
        }
        catch (CalculatorFailure error) { return AssistantError(error.Message); }
        catch (ArgumentException) { return AssistantError("Try a shorter request or reply."); }
        catch { return AssistantError("I couldn’t finish this task. Check the local model and the destination."); }
        finally
        {
            drafting = busy = null;
            if (!disposed) Refresh();
        }
    }
}
