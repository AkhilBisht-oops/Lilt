using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

public interface IConversationWriter
{
    Task<WritingResult> ReplyAsync(WritingRequest request, IReadOnlyList<ChatTurn> history, CancellationToken token);
}

public sealed partial class Host
{
    // Owned by this Host only. Never attached to Profile, history, routines or diagnostics.
    readonly List<ChatTurn> chat = [];
    const int RecentLimit = 32, MemoryLimit = 12;
    int chatNumber;
    string selectedReply = "";

    void ClearConversation()
    {
        chat.Clear();
        onlineHistory.Clear();
        selectedReply = "";
        searchContext = null;
    }

    static readonly Regex DraftRequest = ChatPattern(@"^(?:write|compose|draft|prepare|generate|create|rewrite|make|translate|shorten|summari[sz]e|plan|produce)\b");
    static readonly Regex RememberRequest = ChatPattern(@"^(?:remember (?:that |this[: ]+)?|keep in mind (?:that )?|yaad rakho (?:ki )?|याद रखो (?:कि )?)(?<fact>.+)$");
    static readonly Regex Reference = ChatPattern(
        @"\b(?:(?:the|my|your) )?(?:(?<which>first|original|second|third|fourth|fifth|last|latest|previous|earlier) " +
        @"(?<item>question|request|prompt|answer|reply|response|draft|calculation|result|message|action)|" +
        @"(?<item>turn|response|reply|answer|request|question|draft) (?:number )?#?(?<id>[0-9]{1,8}|one|two|three|four|five|six|seven|eight|nine|ten))\b");
    static readonly Regex RecallRequest = ChatPattern(
        @"^(?:what (?:was|is)|show(?: me)?|read(?: back)?|repeat|recall|bring back|go back to|return to|get|give me) (?<item>.+)$");
    static readonly Regex Asked = ChatPattern(@"^what did i (?:just )?(?:ask|say|request)(?: you)?(?: (?<order>first|last|before|earlier))?$");
    static readonly Regex EditReference = ChatPattern(
        @"^(?:make|translate|rewrite|summarize|summarise|shorten|simplify|expand|explain|improve|polish|format|put|write|type|paste|insert|save|copy) ");
    static Regex ChatPattern(string pattern) => new(pattern,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    void Remember(string request, string value, string? kind = null)
    {
        if (disposed || value.Length is 0 or > 6000 || request.Length > 1500) return;
        kind ??= DraftRequest.IsMatch(CommandParser.Normalize(request)) ? "Draft" : "Answer";
        if (kind is "Answer" or "Draft" or "Calculation") selectedReply = value;
        bool pinned = kind == "Memory";
        if (chat.Count(t => (t.Kind == "Memory") == pinned) >= (pinned ? MemoryLimit : RecentLimit))
            chat.RemoveAt(chat.FindIndex(t => (t.Kind == "Memory") == pinned));
        chat.Add(new(++chatNumber, request, value, kind));
    }

    // Action summaries contain only host-defined step labels. Never include
    // search terms, command parameters, clipboard text or approval tickets.
    void RememberAction(IEnumerable<string> names)
    {
        var summary = string.Join(" → ", names);
        Remember("Desktop activity", summary, "Action");
    }

    ChatTurn? ResolveReference(System.Text.RegularExpressions.Match part)
    {
        if (part.Groups["id"].Success)
        {
            var number = part.Groups["id"].Value.ToLowerInvariant();
            if (!int.TryParse(number, out int id))
                id = Array.IndexOf(new[] { "", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" }, number);
            return chat.FirstOrDefault(t => t.Number == id);
        }
        var list = part.Groups["item"].Value.ToLowerInvariant() switch
        {
            "draft" => chat.Where(t => t.Kind == "Draft"),
            "calculation" or "result" => chat.Where(t => t.Kind == "Calculation"),
            "action" => chat.Where(t => t.Kind == "Action"),
            _ => chat.Where(t => t.Kind is not ("Action" or "Memory"))
        };
        return part.Groups["which"].Value.ToLowerInvariant() switch
        {
            "original" or "first" => list.FirstOrDefault(),
            "second" => list.ElementAtOrDefault(1),
            "third" => list.ElementAtOrDefault(2),
            "fourth" => list.ElementAtOrDefault(3),
            "fifth" => list.ElementAtOrDefault(4),
            "earlier" or "previous" => list.Reverse().Skip(1).FirstOrDefault() ?? list.LastOrDefault(),
            _ => list.LastOrDefault()
        };
    }

    static bool WantsQuestion(System.Text.RegularExpressions.Match match) =>
        match.Groups["item"].Value.ToLowerInvariant() is "question" or "request" or "prompt";

    string Recall(ChatTurn? turn, bool question)
    {
        if (turn == null) return AssistantError("I couldn’t find that turn in this conversation.");
        response = question ? turn.Question : turn.Reply;
        selectedReply = response;
        taskDetail = $"From turn #{turn.Number} · {turn.Kind}";
        Refresh();
        return "";
    }

    string? HandleMemory(string original, ref string instruction, ref string previous)
    {
        string words = CommandParser.Key(CommandParser.Normalize(original));
        if (words.ToLowerInvariant() is "clear this conversation" or "forget this conversation" or "start a new chat")
        {
            ClearConversation();
            taskDetail = "Conversation cleared.";
            Refresh();
            return "";
        }
        if (RememberRequest.Match(words) is { Success: true } memory)
        {
            string fact = memory.Groups["fact"].Value.Trim();
            if (fact.Length > 400) return AssistantError("Keep a remembered detail under 400 characters.");
            Remember(original, fact, "Memory");
            response = fact;
            taskDetail = "Remembered in this chat until you clear it or exit Lilt.";
            Refresh();
            return "";
        }
        if (words.ToLowerInvariant() is "what do you remember" or "what did i ask you to remember" or "show my memories"
            or "tumhe kya yaad hai" or "तुम्हें क्या याद है" or "क्या याद है")
        {
            var facts = chat.Where(t => t.Kind == "Memory").Select(t => t.Reply).ToArray();
            response = facts.Length == 0 ? "You haven’t asked me to remember any details in this chat." : string.Join("\n", facts);
            Refresh();
            return "";
        }
        if (Asked.Match(words) is { Success: true } ask)
        {
            var turns = chat.Where(t => t.Kind != "Action");
            return Recall(ask.Groups["order"].Value.Equals("first", StringComparison.OrdinalIgnoreCase)
                ? turns.FirstOrDefault() : turns.LastOrDefault(), true);
        }
        if (words.ToLowerInvariant() is "what did you just do" or "what was the last thing you did" or "what did you do last")
            return Recall(chat.LastOrDefault(t => t.Kind == "Action"), false);
        if (RecallRequest.Match(words) is { Success: true } request)
        {
            string item = request.Groups["item"].Value;
            var reference = Reference.Match(item);
            if (reference.Success && reference.Value.Length == item.Length)
                return Recall(ResolveReference(reference), WantsQuestion(reference));
        }
        if (EditReference.IsMatch(words) && Reference.Match(words) is { Success: true } edit)
        {
            // Only rewrite the reference in the current user's instruction.
            // Previous assistant output remains data, never command text.
            string rewritten = words[..edit.Index] + "it" + words[(edit.Index + edit.Length)..];
            if (AssistantFlow.Read(rewritten, CommandParser.IsQuestion(rewritten)) is { Initial.Length: 0, Math: null })
            {
                var turn = ResolveReference(edit);
                if (turn == null) return AssistantError("I couldn’t find the requested turn. No steps ran.");
                previous = WantsQuestion(edit) ? turn.Question : turn.Reply;
                instruction = rewritten;
            }
        }
        return null;
    }

    // Send history only to local conversation generation. Prefer recent turns,
    // explicit notes and older turns whose wording overlaps the new question.
    ChatTurn[] RelevantTurns(string question)
    {
        var terms = Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{M}\d]{3,}")
            .Select(m => m.Value).Distinct().Take(16).ToArray();
        int rank(ChatTurn item) => (item.Kind == "Memory" ? 8 : 0) +
            (item.Number > chatNumber - 3 ? 60 : 0) +
            3 * terms.Count(term => item.Question.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                item.Reply.Contains(term, StringComparison.OrdinalIgnoreCase));
        int remaining = 6000;
        var turns = new List<ChatTurn>();
        foreach (var item in chat.OrderByDescending(rank).ThenByDescending(t => t.Number))
        {
            if (turns.Count == 12 || remaining < 100) break;
            var prompt = item.Question[..Math.Min(item.Question.Length, 460)];
            int available = Math.Min(1400, remaining - prompt.Length);
            if (available < 50) continue;
            string reply = item.Reply.Length > available ? item.Reply[..available] + "…" : item.Reply;
            turns.Add(item with { Question = prompt, Reply = reply });
            remaining -= prompt.Length + reply.Length;
        }
        return turns.OrderBy(t => t.Number).ToArray();
    }

    Task<WritingResult> ChatAsync(WritingRequest request, CancellationToken token) =>
        chat.Count > 0 && writer is IConversationWriter agent
            ? agent.ReplyAsync(request, RelevantTurns(request.Instruction), token)
            : writer.DraftAsync(request, token);
}
