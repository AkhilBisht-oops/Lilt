using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

internal sealed record AgentStep(string Tool, string Value);

internal static class AgentPlan
{
    // The instruction alone controls the available destinations. Never look
    // inside a source, a draft, a search result or chat history for permissions.
    internal static bool Mentions(string goal, string pattern) =>
        Regex.IsMatch(goal, @"(?<![\p{L}\p{M}\d])(?:" + pattern + @")(?![\p{L}\p{M}\d])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(120));

    internal static bool Unsupported(string goal) => Mentions(goal,
        @"delete|erase|uninstall|shutdown|shut down|reboot|execute code|powershell|cmd\.exe|terminal command|buy|pay for|publish|upload|submit|हटाओ|डिलीट");
    internal static bool UsesPrior(string goal) => Mentions(goal,
        @"it|that|this|those|previous|last|earlier|above|same|isko|ise|usko|इसे|उसको|वही|पिछला");
    internal static bool IsBrowser(string app) => app is "Chrome" or "Edge" or "Firefox" or "Brave";
    internal static bool HasWebGoal(string goal) => Mentions(goal,
        @"search|web|google|internet|look up|look for|find|browse|dhundo|khojo|सर्च|ढूंढो|खोजो");
    internal static bool MathIntent(string goal) => Regex.IsMatch(goal, @"\d") ||
        Mentions(goal, @"calculate|times|plus|minus|multiply|divide|total|sum|गुणा|जोड़");
    internal static bool TextIntent(string goal) => Mentions(goal,
        @"draft|write|compose|ideas?|create|translate|outline|checklist|summari[sz]e|generate|application|likh|likho|लिखो|लिख|बनाओ|email|message|letter|plan|prepare|list|describe|rewrite");
    internal static AgentGoal Goal(string instruction, bool hasInput, string[] apps)
    {
        var named = DesktopApps.Mentioned(instruction);
        string browser = named.FirstOrDefault(IsBrowser) ?? "";
        var available = named.Length == 0 ? apps.Where(CommandParser.Apps.Contains).ToArray() : apps.Intersect(named).ToArray();
        return new(instruction, available, hasInput, browser);
    }
    internal static string[] AllowedTools(AgentGoal request)
    {
        if (request.General)
        {
            // The model chooses operations by meaning. A tool being visible is
            // never authorization to run it. The host validates the entire plan.
            var toolsForGoal = new List<string> { "answer", "clarify" };
            if (!request.HasInput) toolsForGoal.Add("research");
            if (request.Question) return toolsForGoal.ToArray();
            toolsForGoal.AddRange(["compose", "notepad", "inspect_apps", "calculate", "save_note", "copy"]);
            if (request.Apps.Length > 0) toolsForGoal.Add("open");
            if (request.HasInput) toolsForGoal.Add("use_source");
            if (request.HasPrevious) toolsForGoal.Add("use_previous");
            return toolsForGoal.ToArray();
        }
        if (request.Cloud)
        {
            // Offer capabilities, not canned phrases. Permissions stay with the host.
            var available = new List<string> { "open", "calculate", "compose", "inspect_apps", "notepad",
                "use_previous", "maximize", "minimize", "restore", "copy", "open_installed", "remind" };
            if (request.HasInput) available.Add("use_source");
            if (!request.Offline)
                available.AddRange(["request_sources", "search_jobs", "search_linkedin", "search_web", "search_github", "search_youtube",
                    "play_youtube", "search_spotify", "pause_spotify", "resume_spotify", "gmail_draft",
                    "whatsapp_draft", "open_gmail", "open_whatsapp", "open_spotify"]);
            return available.ToArray();
        }
        string goal = request.Goal;
        var names = DesktopApps.Mentioned(goal);
        bool named = names.Length != 0;
        bool spotify = Mentions(goal, "spotify|स्पॉटिफाई");
        bool linked = names.Contains("LinkedIn");
        bool jobs = Mentions(goal, "job|jobs|internships?|vacancies|नौकरियां|नौकरी");
        bool social = Mentions(goal, @"whats ?app|व्हाट्सएप|व्हाट्सऐप");
        bool mail = Mentions(goal, @"g ?mail|e-?mail|mail|मेल|जीमेल");
        bool inspect = Mentions(goal, "windows|running apps|open apps|already open|currently open|खुले") &&
            Mentions(goal, "which|check|count|list|inspect|running|currently|already|खुले");
        bool music = names.Contains("YouTube");
        bool pad = names.Contains("Notepad") || !named && !social && !mail && !spotify;
        var tools = new List<string>();
        if (request.Apps.Length != 0) tools.Add("open");
        if (MathIntent(goal)) tools.Add("calculate");
        if (TextIntent(goal) || request.HasInput || mail || social || pad && !MathIntent(goal)) tools.Add("compose");
        if (pad) tools.Add("notepad");
        if (inspect) tools.Add("inspect_apps");
        if (Mentions(goal, @"maximi[sz]e|minimi[sz]e|restore|full screen|bigger|smaller|hide"))
            tools.AddRange(["maximize", "minimize", "restore"]);
        if (linked) tools.Add(jobs ? "search_jobs" : "search_linkedin");
        if (names.Contains("GitHub")) tools.Add("search_github");
        if (music) tools.Add(Mentions(goal, "play|watch|chalao|चलाओ|प्ले") ? "play_youtube" : "search_youtube");
        if (spotify) tools.AddRange(["search_spotify", "resume_spotify", "pause_spotify"]);
        if (HasWebGoal(goal) && !(linked || music || spotify || names.Contains("GitHub"))) tools.Add("search_web");
        if (mail) tools.Add("gmail_draft");
        if (social) tools.Add("whatsapp_draft");
        if (Mentions(goal, "copy|clipboard|कॉपी")) tools.Add("copy");
        if (request.Offline)
        {
            tools.RemoveAll(t => t.StartsWith("search_", StringComparison.Ordinal) ||
                t is "gmail_draft" or "whatsapp_draft" or "play_youtube" or "resume_spotify" or "pause_spotify");
        }
        tools.AddRange(["answer", "clarify"]);
        return tools.ToArray();
    }

    internal static AgentStep[] Read(string json, AgentGoal goal)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > (goal.Cloud ? 48000 : 10000)) throw new InvalidDataException();
        using var data = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 5 });
        var root = data.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
            !root.TryGetProperty("steps", out var list) || list.ValueKind != JsonValueKind.Array ||
            list.GetArrayLength() is < 1 or > Limit) throw new InvalidDataException();
        var allowed = AllowedTools(goal);
        var items = new List<AgentStep>();
        foreach (var step in list.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object || step.EnumerateObject().Count() != 2 ||
                !step.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
                !step.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException();
            string name = tool.GetString()!, arg = value.GetString()!.Trim();
            bool draft = goal.Cloud && name == "compose";
            if (!allowed.Contains(name) || arg.Length > (draft ? 6000 : 1000) ||
                arg.Any(c => char.IsControl(c) && !(draft && c is '\r' or '\n' or '\t') ||
                    char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                throw new ArgumentException("Choose only the permitted tools for this request.");
            if (goal.General && arg.Length > 0 && name is not ("research" or "open" or "calculate" or "compose"))
                throw new ArgumentException("Only pass a value to a tool that requires one.");
            if (draft && arg.Length == 0) throw new ArgumentException("Compose requires the complete written text.");
            if (goal.Cloud && (name is "notepad" or "gmail_draft" or "whatsapp_draft" or "use_previous" or "use_source"
                or "open_gmail" or "open_whatsapp" or "open_spotify") && arg.Length != 0)
                throw new ArgumentException("Use an empty value for this destination.");
            if (name is "answer" or "clarify" && list.GetArrayLength() != 1)
                throw new ArgumentException("Ask for clarification separately.");
            if (name == "open_installed" && (!WindowsAppCatalog.ValidName(arg) ||
                !Mentions(goal.Goal, Regex.Escape(arg)))) throw new ArgumentException("Specify the exact application name.");
            if (name == "remind" && !Mentions(goal.Goal, "remind|reminder|reminders|yaad|याद|रिमाइंडर"))
                throw new ArgumentException("A reminder was not requested.");
            if (name == "open")
            {
                arg = DesktopApps.Resolve(arg) ?? "";
                if (!goal.Apps.Contains(arg)) throw new ArgumentException("Only open apps from the supplied list.");
            }
            if (name is "copy" or "inspect_apps" or "pause_spotify" or "resume_spotify" && arg.Length != 0)
                throw new ArgumentException($"Use an empty value for {name}.");
            if (name == "calculate")
            {
                var math = Calculation.Parse(arg);
                // A fabricated operand is never sent to Calculator.
                var digits = Regex.Matches(goal.Goal, @"\d+(?:[.,]\d+)*").Select(m => m.Value.Replace(",", "")).ToList();
                if (digits.Count > 0)
                    foreach (var number in Regex.Matches(math.Keys, @"\d+(?:\.\d+)?").Select(m => m.Value))
                        if (!digits.Remove(number)) throw new ArgumentException("Use only numbers from the request.");
                arg = math.Keys;
            }
            if (name is "play_youtube" || name.StartsWith("search_", StringComparison.Ordinal))
                if (arg.Length == 0) throw new ArgumentException($"Provide the requested topic for {name}.");
            if (name == "play_youtube" && !goal.Goal.Contains(arg, StringComparison.OrdinalIgnoreCase))
            {
                var matches = Regex.Matches(goal.Goal, @"[\u0900-\u097f]+(?: +[\u0900-\u097f]+)*");
                if (matches.Count == 1 && matches[0].Value.Length >= 3 &&
                    Regex.IsMatch(goal.Goal[..matches[0].Index], @"\b(?:play|watch|chalao)\s+$", RegexOptions.IgnoreCase))
                    arg = matches[0].Value;
                else throw new ArgumentException("Preserve the title exactly in the original language.");
            }
            var item = new AgentStep(name, arg);
            // A repeated producer or the same output sink is a single dependency.
            // Never execute a model-generated duplicate action.
            if (!goal.Cloud && items.Contains(item) && name is "calculate" or "compose" or "notepad") continue;
            if (items.Contains(item)) throw new ArgumentException("Remove duplicate steps.");
            items.Add(item);
        }
        if (items.Count(i => i.Tool == "compose") > 2) throw new ArgumentException("Use at most two writing passes.");
        // A request for a new draft needs its producer before the destination.
        int output = items.FindIndex(i => i.Tool is "notepad" or "gmail_draft" or "whatsapp_draft");
        int producer = items.FindIndex(i => i.Tool == "compose");
        if (!goal.Cloud && !goal.HasInput && output >= 0 && producer > output && !items.Take(output).Any(i => i.Tool is "calculate" or "inspect_apps"))
        {
            var compose = items[producer];
            items.RemoveAt(producer);
            items.Insert(output, compose);
        }
        return items.ToArray();
    }
}
