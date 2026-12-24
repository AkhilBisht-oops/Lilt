using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    // Only the current command goes into planning. Prior replies, attached
    // material and pages become data for the writer after the plan is fixed.
    bool CanPlanGoal(string instruction, bool question, bool continuation)
    {
        if (!agent.Available || !agent.SupportsGoalPlanning || Cloud.Connected || agent is not ILocalConversation)
            return false;
        var words = Key(Normalize(instruction));
        if (StoredSource.IsMatch(words) || ExplicitSave.IsMatch(words) || SaveEnding.IsMatch(words) ||
            DataBoundary.IsMatch(words) || Note.IsMatch(words) || IsRoutineRequest(words) ||
            Negated.IsMatch(words) || AgentPlan.Unsupported(words) || WorkspaceOperations(words) ||
            EditorProject.Matches(words, false) || TryNotepadText(instruction, out _) ||
            ApplyRole.IsMatch(words) || FormRequest.IsMatch(words) || RetryRequest(words)) return false;
        if (question) return !AgentPlan.Mentions(words, @"word count|how many words|number of words|currently open|windows|what day|time now|date today|days? from today");
        // These tools have a dedicated consent flow or a selected browser destination.
        if (DesktopApps.Mentioned(words).Any(IsOnlineApp) || AgentPlan.Mentions(words, "g ?mail|whats ?app|spotify|जीमेल|व्हाट्सएप|स्पॉटिफाई") ||
            continuation && BrowserSearch.IsQuery(words) || NetworkAction.IsMatch(words)) return false;
        if (AppCatalog != null && RegisteredLaunches(instruction) != null) return false;
        return UseAgent(instruction);
    }

    static bool SimpleLookup(string words) => ResearchStart.IsMatch(words) || DirectPage.IsMatch(words) ||
        SearchSuffix.IsMatch(words) || WebGoalFirst.IsMatch(words) || CurrentQuestion.IsMatch(words);

    static WebTask PlanLookup(AgentStep[] steps, AgentGoal request)
    {
        if (steps[0].Tool != "research" || request.HasInput ||
            steps.Skip(1).Any(x => x.Tool is not ("compose" or "notepad" or "save_note" or "copy" or "open")))
            throw new ArgumentException("Start with one public lookup, then only write and deliver its result.");
        string topic = steps[0].Value;
        if (topic.Length is < 2 or > 240 || PrivateQuery.IsMatch(topic) || topic.Any(char.IsControl) ||
            AgentPlan.Mentions(topic, @"then|phir|clipboard|notepad|documents folder|फिर|नोटपैड") ||
            PublicWeb.UnsafeText(topic) || AgentPlan.Mentions(request.Goal, "password|secret|api key|clipboard|otp|saved notes"))
            throw new ArgumentException("Use short public keywords only. Remove private details and destinations.");

        bool pad = steps.Any(x => x.Tool == "notepad" || x is { Tool: "open", Value: "Notepad" });
        bool note = steps.Any(x => x.Tool == "save_note");
        bool copy = steps.Any(x => x.Tool == "copy");
        var apps = steps.Where(x => x.Tool == "open" && x.Value != "Notepad").Select(x => x.Value).ToArray();
        if ((note && copy) || (note || copy) && (pad || apps.Length != 0) ||
            apps.Any(IsOnlineApp) || request.Question && (pad || note || copy || apps.Length > 0))
            throw new ArgumentException("Use just one safe destination for this result.");
        if (!request.Question && DesktopApps.Mentioned(request.Goal).Where(a => !IsOnlineApp(a))
            .Any(a => a == "Notepad" ? !pad : !apps.Contains(a)))
            throw new ArgumentException("Include each named destination for the result.");
        var writing = steps.FirstOrDefault(s => s.Tool == "compose")?.Value;
        return new(topic, null, WritingTask(request.Goal, writing, steps), pad, note, copy, "", apps);
    }

    // A writing brief is local data. It never selects a tool, changes a
    // destination, authorizes a query, or reaches the action interpreter.
    static string WritingTask(string original, string? brief, AgentStep[] steps)
    {
        var destinations = steps.Select(AgentDestination).Where(n => n.Length > 0).Distinct().ToArray();
        if (destinations.Length == 0 && !steps.Any(s => s.Tool is "copy" or "save_note")) return original;
        var task = brief is { Length: > 3 and <= 800 } ? brief : original;
        if (Regex.Matches(original, @"\d+").Any(n => !task.Contains(n.Value, StringComparison.Ordinal)))
            task = original;
        if (destinations.Length == 0) return task;
        // Strip delivery phrases as units so a discarded app does not leave
        // dangling verbs or prepositions in the content request.
        string apps = @"\b(?:" + string.Join("|", destinations.Select(Regex.Escape)) + @")\b";
        var cleaned = Regex.Replace(task,
            @"(?:(?:,?\s+)?(?:and then|then|and|aur|और)\s+)?(?:(?:open|launch|show|bring up|use|in|into|on|using|with|to)\s+)?(?:the |a |new |blank )*" +
            apps + @"(?:\s+(?:folder|app|window))?(?:\s+(?:mein|me|में))?",
            " ", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)).Trim(' ', ',', '.');
        if (cleaned.Length < 4) return original;
        return Regex.Replace(cleaned, @"\s+", " ", RegexOptions.None, TimeSpan.FromMilliseconds(100));
    }

    // Some quantized writers return a second JSON envelope inside the text
    // field. Decode only a complete one-field string envelope for prose.
    static string PlainWriting(string text, string request)
    {
        text = text.Trim();
        if (AgentPlan.Mentions(request, "json|code|schema|object|structured data")) return text;
        if (!text.StartsWith('{')) return Regex.Replace(text,
            @"\A(?:as an? [^,\r\n]{1,32}, i (?:would|could) (?:write|draft|prepare)|here(?: is|’s|'s) (?:the|a|your)) [^:\r\n]{2,160}:[ \t]*\r?\n\s*(?=\S)",
            "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        try
        {
            using var data = System.Text.Json.JsonDocument.Parse(text, new() { MaxDepth = 3 });
            var fields = data.RootElement.EnumerateObject().Take(2).ToArray();
            if (fields.Length == 1 && fields[0].Value.ValueKind == System.Text.Json.JsonValueKind.String)
                return fields[0].Value.GetString()!.Trim();
        }
        catch (System.Text.Json.JsonException) { }
        return "";
    }

    static bool ValidWriting(string text, string instruction, string original) =>
        UsableDraft(text) && text.Any(char.IsLetterOrDigit) &&
        !text.Trim().Equals(original.Trim(), StringComparison.OrdinalIgnoreCase) &&
        !text.Trim().Equals(instruction.Trim(), StringComparison.OrdinalIgnoreCase);

    static void ValidateGoal(AgentStep[] steps, AgentGoal request, string[] named)
    {
        if (request.Question && steps.Any(s => s.Tool != "answer"))
            throw new ArgumentException("Answer the question without actions.");
        bool text = false, delivered = false;
        int sources = 0;
        foreach (var step in steps)
        {
            switch (step.Tool)
            {
                case "use_previous": case "use_source": case "inspect_apps": case "calculate":
                    if (++sources > 1 || text || delivered)
                        throw new ArgumentException("Choose one input before writing or delivering.");
                    text = true;
                    break;
                case "compose":
                    if (delivered) throw new ArgumentException("Finish writing before delivery.");
                    text = true;
                    break;
                case "save_note": case "copy": case "notepad":
                    if (!text) throw new ArgumentException("Select a source, calculate, inspect or compose before delivering text.");
                    if (step.Tool == "save_note" && (step != steps[^1] || steps.Any(s =>
                        s.Tool is not ("compose" or "use_previous" or "use_source" or "inspect_apps" or "save_note"))))
                        throw new ArgumentException("Finish the local note separately, with save_note last.");
                    delivered = true;
                    break;
            }
        }
        if (steps.Any(s => s.Tool == "open" && s.Value == "Notepad") && text)
            throw new ArgumentException("Use notepad rather than open to write the result.");
        if (request.HasInput && !steps.Any(s => s.Tool is "use_source" or "compose"))
            throw new ArgumentException("Use the supplied text.");
        if (steps.Any(s => s.Tool is "open" or "calculate" or "notepad" or "copy" or "save_note"))
        {
            foreach (string name in named)
                if (!steps.Any(s => AgentDestination(s) == name || s.Tool == "inspect_apps" && Apps.Contains(name)))
                    throw new ArgumentException($"Include the requested destination {name}.");
        }
        if (named.Contains("Calculator") && Regex.Matches(request.Goal, @"\d+").Count >= 2 &&
            !steps.Any(s => s.Tool == "calculate"))
            throw new ArgumentException("Use calculate for the requested arithmetic. Return the numeric expression as argument.");
        if (steps.Any(s => s.Tool == "calculate") &&
            Regex.Matches(steps.Single(s => s.Tool == "calculate").Value, @"\d+(?:\.\d+)?").Count <
            Regex.Matches(request.Goal, @"\d+(?:[.,]\d+)*").Count)
            throw new ArgumentException("Include all operands.");
    }
}
