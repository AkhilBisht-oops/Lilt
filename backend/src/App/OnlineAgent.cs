using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    internal OnlineModel Cloud { get; init; } = new();
    readonly List<OnlineTurn> onlineHistory = [];

    void RememberOnline(string instruction, string result, params string[] steps)
    {
        if (!Cloud.Connected || disposed) return;
        onlineHistory.Add(new(instruction, result, steps));
        while (onlineHistory.Count > 6 || onlineHistory.Count > 1 &&
            onlineHistory.Sum(t => t.Request.Length + t.Result.Length) > 9000)
            onlineHistory.RemoveAt(0);
    }

    async Task<string> ConnectOnlineAsync(object? payload, CancellationToken token)
    {
        if (payload is not SecureString candidate || Cloud.Connected)
            return "Enter your key in the private field in Assistant.";
        ResetAssistant();
        unfinished = null;
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        taskDetail = "Testing OpenAI with a fixed sample…";
        Refresh();
        try
        {
            await Cloud.ConnectAsync(candidate, op.Token);
            op.Token.ThrowIfCancellationRequested();
            onlineHistory.Clear();
            searchContext = null;
            offlineOnly = true;
            taskDetail = "Connected for this session. App actions run on this PC. Web actions are off.";
            return "";
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            Cloud.Disconnect();
            return "Connection cancelled.";
        }
        catch (OnlineFailure error) { return AssistantError(error.Message); }
        catch { return AssistantError("Couldn’t connect. Check the key and try again."); }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
    }

    void DisconnectOnline()
    {
        Cloud.Disconnect();
        onlineHistory.Clear();
        searchContext = null;
        unfinished = null;
        offlineOnly = agent.Available;
        ResetAssistant();
        if (!disposed) Refresh();
    }

    static string[] OnlineApps(bool localOnly) => CommandParser.Steps
        .Where(s => s.StartsWith("Open ", StringComparison.Ordinal) && s != Site && s != OpenNote &&
            s != EditorProject.Step && DesktopApps.Resolve(s[5..]) != null && (!localOnly || !IsOnlineApp(s[5..])))
        .Select(s => s[5..]).Distinct().ToArray();

    static bool WantsCounts(string words) => Regex.IsMatch(words,
        @"\b(?:windows|open apps|running apps|running applications|open applications|currently open|already open|खुले)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Only messages from this validator can be sent back to repair a plan.
    // The only interpolated values are canonical names from the fixed catalog.
    sealed class PlanCorrection(string message) : ArgumentException(message);

    static void ValidateOnlineSteps(AgentStep[] calls, string[] named, AgentGoal goal)
    {
        if (calls.Any(c => c.Tool == "inspect_apps") && !WantsCounts(goal.Goal))
            throw new PlanCorrection("Only inspect supported windows when the user requests their status.");
        if (calls.Any(c => c.Tool.StartsWith("search_", StringComparison.Ordinal)) && CannotRead.IsMatch(goal.Goal))
            throw new PlanCorrection("Search can open results only. Ask for pasted page text to analyze it.");
        if (calls.Any(c => c.Tool == "copy") && !Regex.IsMatch(goal.Goal, @"\b(?:copy|clipboard|कॉपी)\b", RegexOptions.IgnoreCase))
            throw new PlanCorrection("The clipboard was not requested.");
        if (calls.Any(c => c.Tool == "notepad") && calls.Any(c => c.Tool is "maximize" or "minimize" or "restore" && c.Value == "Notepad"))
            throw new PlanCorrection("Write the Notepad draft separately from window changes.");
        if (calls.Any(c => c.Tool == "open_gmail") && calls.Any(c => c.Tool == "gmail_draft") ||
            calls.Any(c => c.Tool == "open_whatsapp") && calls.Any(c => c.Tool == "whatsapp_draft"))
            throw new PlanCorrection("A draft already opens its destination.");
        if (calls.Any(c => c.Tool is "gmail_draft" or "whatsapp_draft") &&
            calls.Any(c => c.Tool == "inspect_apps"))
            throw new PlanCorrection("Do not forward desktop observations to a message.");
        if (calls.Any(c => c.Tool == "calculate") && calls.Any(c => c.Tool == "notepad") &&
            Array.FindIndex(calls, c => c.Tool == "notepad") < Array.FindIndex(calls, c => c.Tool == "calculate"))
            throw new PlanCorrection("Calculate the result before using it in Notepad.");
        if (calls.Any(c => c.Tool == "notepad") && calls.Last().Tool == "compose")
            throw new PlanCorrection("Write the content before delivering it.");
        if (named.Contains("Notepad") && AgentPlan.TextIntent(goal.Goal) && !calls.Any(c => c.Tool == "notepad"))
            throw new PlanCorrection("Deliver the requested draft to Notepad.");
        bool Has(string tool) => calls.Any(c => c.Tool == tool);
        bool Wants(string pattern) => AgentPlan.Mentions(goal.Goal, pattern);
        if (named.Contains("Calculator") && Regex.Matches(goal.Goal, @"\d+").Count >= 2 && !Has("calculate"))
            throw new PlanCorrection("Use calculate for the requested expression. Opening Calculator is insufficient.");
        if (named.Contains("YouTube") && Wants("play|watch|chalao|चलाओ|प्ले") && !Has("play_youtube"))
            throw new PlanCorrection("Use play_youtube with the user's exact title.");
        if (Wants(@"g ?mail|जीमेल") && AgentPlan.TextIntent(goal.Goal) && !named.Contains("Notepad") && !Has("gmail_draft"))
            throw new PlanCorrection("Prepare the text with compose and include gmail_draft.");
        if (Wants(@"whats ?app|व्हाट्सएप|व्हाट्सऐप") && AgentPlan.TextIntent(goal.Goal) && !named.Contains("Notepad") && !Has("whatsapp_draft"))
            throw new PlanCorrection("Prepare the text with compose and include whatsapp_draft.");
        if (goal.Browser.Length != 0 && !calls.Any(c => AgentDestination(c) == goal.Browser || Online(c.Tool)))
            throw new PlanCorrection("Include the requested browser or its search or service action.");
        if (Wants("search|look up|dhundo|khojo|सर्च|खोजो") &&
            !calls.Any(c => c.Tool.StartsWith("search_", StringComparison.Ordinal) || c.Tool == "play_youtube") &&
            (goal.Browser.Length != 0 || named.Any(IsOnlineApp)))
            throw new PlanCorrection("Use the appropriate search tool to open the requested results.");
        // Check requested local destinations without treating a service or a
        // company mentioned as a topic as permission to contact it.
        foreach (var name in named.Where(n => Apps.Contains(n) || n is "Documents" or "Downloads" or "Pictures"))
            if (!calls.Any(c => AgentDestination(c) == name || c.Tool == "inspect_apps" && Apps.Contains(name)))
                throw new PlanCorrection($"Include the requested destination {name}.");
        if (goal.Offline && named.Any(IsOnlineApp) && CommandStart.IsMatch(goal.Goal))
            throw new PlanCorrection(WebDisabled);
        if (calls.Count(c => c.Tool == "calculate") == 1 && named.Contains("Calculator") &&
            !calls.Any(c => c.Tool is "compose" or "gmail_draft" or "whatsapp_draft") &&
            Regex.Matches(calls.Single(c => c.Tool == "calculate").Value, @"\d+(?:\.\d+)?").Count <
            Regex.Matches(goal.Goal, @"\d+(?:[.,]\d+)*").Count)
            throw new PlanCorrection("Include all requested operands.");
    }

    // API replies propose data only. Observe is bounded and read-only. The
    // executor is entered once, outside the model/validation retry loop.
    async Task<string> OnlineTaskAsync(AssistantInput input, string instruction, bool question, CancellationToken token)
    {
        var named = DesktopApps.Mentioned(instruction);
        var goal = new AgentGoal(instruction, OnlineApps(offlineOnly), input.Source.Length != 0,
            named.FirstOrDefault(AgentPlan.IsBrowser) ?? "", Offline: offlineOnly, Cloud: true);
        var tools = AgentPlan.AllowedTools(goal);
        bool textOnly = question || Negated.IsMatch(instruction) || AgentPlan.Unsupported(instruction);
        var evidence = new List<string>();
        var correction = "";
        bool corrected = false;
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        op.CancelAfter(TimeSpan.FromSeconds(110));
        drafting = busy = op;
        AgentWork? work = null;
        OnlineDecision? responseData = null;
        try
        {
            engine?.ReleaseModel();
            writer.Release();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                taskDetail = correction.Length > 0 ? "Checking a revised plan…" :
                    evidence.Count == 0 ? "Planning with OpenAI…" : "Using the verified local result…";
                Refresh();
                var request = new OnlineInput(input.Instruction, input.Source, input.Style, onlineHistory.ToArray(),
                    evidence.ToArray(), correction, textOnly, !offlineOnly, DateTimeOffset.Now.ToString("yyyy-MM-dd"));
                var choice = await Cloud.DecideAsync(request, goal.Apps, tools, op.Token);
                op.Token.ThrowIfCancellationRequested();
                if (choice.Mode is "reply" or "clarify") { responseData = choice; break; }
                try
                {
                    var calls = AgentPlan.Read("{\"steps\":" + choice.Steps + "}", goal);
                    if (choice.Mode == "observe")
                    {
                        string result = calls[0].Tool switch
                        {
                            "calculate" => Calculation.Parse(calls[0].Value).Display,
                            "inspect_apps" when WantsCounts(instruction) => WindowCounts(),
                            _ => throw new ArgumentException("Observation must be arithmetic or explicitly requested window counts.")
                        };
                        if (evidence.Contains(result)) throw new ArgumentException("Use the supplied observation without repeating it.");
                        evidence.Add(result);
                        correction = "";
                        continue;
                    }
                    if (textOnly) throw new ArgumentException("Reply in text only. Do not execute actions.");
                    ValidateOnlineSteps(calls, named, goal);
                    work = await BindAgentAsync(input, calls, goal, named, "", op.Token);
                    if (work.Steps.Length != 0 && work.AutoRun &&
                        (input.Source.Length != 0 || named.Length == 0))
                        work = work with { AutoRun = false };
                    break;
                }
                catch (Exception e) when (e is ArgumentException or JsonException or InvalidDataException or OverflowException or FormatException)
                {
                    if (corrected || attempt == 2)
                        return AssistantError("I couldn’t validate the full plan. No actions ran. Try naming the apps and the result you want.");
                    // Suppress runtime errors, file paths and other local details.
                    correction = "The proposed plan failed local validation. " +
                        (e is PlanCorrection issue ? issue.Message :
                            "Use only allowed tools, include exact operands and empty values for delivery steps.") +
                        " Return a complete corrected plan or clarify.";
                    corrected = true;
                }
            }
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            return token.IsCancellationRequested ? "Cancelled." : "Stopped. No actions ran.";
        }
        catch (OnlineFailure error) { return AssistantError(error.Message + " No actions ran."); }
        catch { return AssistantError("Online planning stopped. No actions ran."); }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
        if (disposed || op.IsCancellationRequested || !Cloud.Connected) return "";
        if (responseData != null)
        {
            RememberOnline(input.Instruction, responseData.Text);
            return Answer(input.Instruction, responseData.Text, status: "Online reply · No app actions ran.");
        }
        if (work == null) return AssistantError("The agent reached its planning limit. Nothing ran.");
        if (work.Steps.Length == 0)
        {
            RememberOnline(input.Instruction, work.Output.Value);
            return Answer(input.Instruction, work.Output.Value, kind: work.Output.Kind, status: "Online reply · No app actions ran.");
        }
        return await PreparePlanAsync(input, work.Steps, token, runNow: work.AutoRun, chain: work.Output);
    }
}
