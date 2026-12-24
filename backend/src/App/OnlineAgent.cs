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

    static void ValidateOnlineSteps(AgentStep[] calls, string[] named, AgentGoal goal, bool researched)
    {
        if (calls.Any(c => c.Tool == "inspect_apps") && !WantsCounts(goal.Goal))
            throw new PlanCorrection("Only inspect supported windows when the user requests their status.");
        if (calls.Any(c => c.Tool == "research_web"))
            throw new PlanCorrection("Use research_web only as a separate observation before a plan.");
        if (!researched && calls.Any(c => c.Tool.StartsWith("search_", StringComparison.Ordinal)) && CannotRead.IsMatch(goal.Goal))
            throw new PlanCorrection("Use research_web first for public research. A browser launch cannot read a page.");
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
        if (!researched && Wants("search|look up|dhundo|khojo|सर्च|खोजो") &&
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

    static bool RequestsAction(string goal, string[] named) =>
        Regex.IsMatch(Key(Normalize(goal)), @"^(?:open|launch|bring up|go to|play|pause|resume|खोलो)\b",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)) ||
        named.Length > 0 && AgentPlan.Mentions(goal, "kholo|open|launch|bring up|maximize|minimize|खोलो|खोल दो") ||
        named.Contains("Notepad") && AgentPlan.Mentions(goal, "in|into|to|mein|में") && AgentPlan.TextIntent(goal);

    sealed record VerifiedStep(string App, string Receipt, string Result);

    // Only the same low-risk, explicitly requested operations that can run
    // directly qualify for an intermediate action. No browser, content or
    // inferred app. A Windows failure is terminal, never a validation retry.
    async Task<VerifiedStep> ActAndCheckAsync(AgentStep step, string goal, string[] named, CancellationToken ct)
    {
        string target = AgentDestination(step);
        if (!Apps.Contains(target) || !named.Contains(target) || !RequestsAction(goal, named) &&
            !(step.Tool == "calculate" && AgentPlan.MathIntent(goal)))
            throw new PlanCorrection("Use a complete plan. An intermediate action requires an explicitly named local app.");
        if (step.Tool == "calculate")
        {
            if (!goal.Any(char.IsDigit)) throw new PlanCorrection("Use a reviewed plan for spoken numbers.");
        }
        else if (step.Tool != "open" || !AgentPlan.Mentions(goal, "open|launch|bring up|kholo|खोलो|खोल दो") ||
            target == "Notepad" && AgentPlan.TextIntent(goal))
            throw new PlanCorrection("Use a complete plan instead of an intermediate app launch.");
        taskDetail = "Checking " + target + " before the next step…";
        Refresh();
        try
        {
            ct.ThrowIfCancellationRequested();
            if (step.Tool == "calculate")
            {
                var math = Calculation.Parse(step.Value);
                await calculator.ShowAsync(math, ct);
                return new(target, "Verified in Calculator · " + math.Display, math.Display);
            }
            await StartAppAsync(new(new("Open " + target, ""), Guid.NewGuid().ToString("N"), null), ct);
            if (windows.Find(target).Length == 0) throw new IOException();
            return new(target, "Verified visible · " + target, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw new UnconfirmedStep(target); }
    }

    sealed class UnconfirmedStep(string name) : Exception(name);

    // The observation loop has a finite turn budget and a single action slot.
    // A validation retry cannot re-enter that slot or replay the final plan.
    async Task<string> OnlineTaskAsync(AssistantInput input, string instruction, bool question, CancellationToken token, ResearchRequest? continuation = null)
    {
        var named = DesktopApps.Mentioned(instruction);
        var goal = new AgentGoal(instruction, OnlineApps(offlineOnly), input.Source.Length != 0,
            named.FirstOrDefault(AgentPlan.IsBrowser) ?? "", Offline: offlineOnly, Cloud: true);
        var tools = AgentPlan.AllowedTools(goal).Where(t => t != "research_web" || continuation == null).ToArray();
        bool textOnly = question || Negated.IsMatch(instruction) || AgentPlan.Unsupported(instruction);
        bool expectAction = !textOnly && RequestsAction(instruction, named);
        var evidence = continuation?.Evidence.ToList() ?? [];
        int limit = continuation?.TurnsLeft ?? 5;
        var correction = "";
        bool corrected = false;
        VerifiedStep? ran = null;
        string Failure(string message)
        {
            if (ran == null) return AssistantError(message + " No app actions ran.");
            return AssistantError(ran.Receipt + "\n" + message + " I stopped before the remaining actions.");
        }
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        op.CancelAfter(TimeSpan.FromSeconds(110));
        drafting = busy = op;
        AgentWork? work = null;
        OnlineDecision? responseData = null;
        try
        {
            engine?.ReleaseModel();
            writer.Release();
            if (continuation != null)
            {
                taskDetail = "Researching the approved topic…";
                Refresh();
                var result = await Cloud.ResearchAsync(continuation.Topic, op.Token);
                op.Token.ThrowIfCancellationRequested();
                researchSpans = result.Spans;
                evidence.Add(result.Evidence);
            }
            for (int attempt = 0; attempt < limit; attempt++)
            {
                taskDetail = correction.Length > 0 ? "Checking a revised plan…" :
                    evidence.Count == 0 ? "Planning with OpenAI…" : "Planning from the findings…";
                Refresh();
                if (ran != null) { taskDetail = ran.Receipt + "\n" + taskDetail; Refresh(); }
                var request = new OnlineInput(input.Instruction, input.Source, input.Style, onlineHistory.ToArray(),
                    evidence.ToArray(), correction, textOnly, !offlineOnly, DateTimeOffset.Now.ToString("yyyy-MM-dd"));
                var choice = await Cloud.DecideAsync(request, goal.Apps, tools, op.Token);
                op.Token.ThrowIfCancellationRequested();
                try
                {
                    if (choice.Mode == "reply" && expectAction && (ran == null || named.Any(n => n != ran.App)))
                        throw new PlanCorrection("The user requested app actions. Return a plan or clarify what is missing. A reply executes nothing.");
                    if (choice.Mode is "reply" or "clarify") { responseData = choice; break; }
                    var calls = AgentPlan.Read("{\"steps\":" + choice.Steps + "}", goal);
                    if (choice.Mode == "act")
                    {
                        if (ran != null || textOnly || input.Source.Length > 0 || continuation != null ||
                            attempt + 1 == limit || named.Any(IsOnlineApp))
                            throw new PlanCorrection("Plan the remaining steps only. No more intermediate actions are available.");
                        ran = await ActAndCheckAsync(calls.Single(), instruction, named, op.Token);
                        RememberOnline(input.Instruction, ran.Result, ran.Receipt);
                        Log(ran.Receipt);
                        evidence.Add("ALREADY EXECUTED. Do not repeat. " + ran.Receipt);
                        corrected = false;
                        correction = "";
                        tools = tools.Where(t => t != "research_web").ToArray();
                        continue;
                    }
                    if (choice.Mode == "observe")
                    {
                        if (calls[0].Tool == "research_web")
                        {
                            if (ran != null || continuation != null || offlineOnly || AgentPlan.Unsupported(instruction) || Negated.IsMatch(instruction))
                                throw new PlanCorrection("Do not request additional web access.");
                            return ReviewResearch(input, instruction, question, calls[0].Value, evidence.ToArray(), limit - attempt - 2);
                        }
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
                    if (ran != null && (calls.Length >= Limit || calls.Any(c => AgentDestination(c) == ran.App &&
                        c.Tool is "calculate" or "open" or "notepad")))
                        throw new PlanCorrection("Omit completed actions. Include at most seven remaining steps.");
                    var outstanding = named.Where(n => n != ran?.App).ToArray();
                    ValidateOnlineSteps(calls, outstanding, goal, continuation != null);
                    var candidate = await BindAgentAsync(input, calls, goal, named, ran?.Result ?? "", op.Token);
                    if (candidate.Steps.Length == 0 && expectAction)
                        throw new PlanCorrection("Include the requested app actions after preparing the output.");
                    work = ran == null ? candidate : candidate with { Output = candidate.Output with { Receipt = ran.Receipt } };
                    if (work.Steps.Length != 0 && work.AutoRun &&
                        (input.Source.Length != 0 || named.Length == 0 || continuation != null))
                        work = work with { AutoRun = false };
                    break;
                }
                catch (Exception e) when (e is ArgumentException or JsonException or InvalidDataException or OverflowException or FormatException)
                {
                    if (corrected || attempt + 1 == limit)
                        return Failure(e is PlanCorrection reason ? reason.Message :
                            "I couldn’t validate the proposed tools. Try naming the apps and the result you want.");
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
            return ran == null ? "Stopped. Check any open apps." : ran.Receipt + " · Remaining steps cancelled.";
        }
        catch (UnconfirmedStep e) { return AssistantError("I couldn’t verify " + e.Message + ". Check its window before retrying. No later steps ran."); }
        catch (OnlineFailure error) { return Failure(error.Message); }
        catch { return Failure("Online planning stopped."); }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
        if (disposed || op.IsCancellationRequested || !Cloud.Connected) return "";
        string status = ran?.Receipt ?? "Online reply · No app actions ran.";
        if (responseData != null)
        {
            RememberOnline(input.Instruction, responseData.Text);
            return Answer(input.Instruction, responseData.Text, status: status);
        }
        if (work == null) return Failure("I reached the planning limit.");
        if (work.Steps.Length == 0)
        {
            RememberOnline(input.Instruction, work.Output.Value);
            return Answer(input.Instruction, work.Output.Value, kind: work.Output.Kind, status: status);
        }
        return await PreparePlanAsync(input, work.Steps, token, runNow: work.AutoRun, chain: work.Output);
    }
}
