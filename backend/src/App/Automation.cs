using DesktopUI;
using Voice.Contracts;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    sealed record Operation(StepDraft Step, string Id, AppWindow? Bound, AppRegistration? Registered = null);
    sealed record Plan(string Id, AssistantInput Input, Operation[] Steps, string Text, string Preview, ChainOutput? Chain = null, ApplicationReview? Application = null);
    sealed record RestorePoint(string Id, AppWindow Target, string Before, string After);
    readonly IWindowControl windows;
    readonly ICalculator calculator;
    readonly Queue<string> activityLog = new();
    Plan? pendingPlan;
    RestorePoint? undo;
    CancellationTokenSource? executing;
    string dryRun = "", planText = "";
    int progress;
    bool planVisible;
    string notifiedReminder = "";
    ReminderItem? Due => profile.Reminders.Where(r => r.Due <= DateTimeOffset.UtcNow).MinBy(r => r.Due);

    void Log(string status)
    {
        activityLog.Enqueue($"{DateTime.Now:T}   {status}");
        while (activityLog.Count > 40) activityLog.Dequeue();
    }

    static AssistantEffect LaunchEffect(string action) => action switch
    {
        "Open Notepad" => AssistantEffect.Notepad,
        "Open Calculator" => AssistantEffect.Calculator,
        "Open Paint" => AssistantEffect.Paint,
        "Open File Explorer" => AssistantEffect.Explorer,
        "Open Settings" => AssistantEffect.Settings,
        _ when BrowserSearch.IsAction(action) => AssistantEffect.WebSearch,
        _ when DesktopApps.IsExtra(action) => AssistantEffect.DesktopApp,
        _ => throw new ArgumentException("Unknown application.")
    };

    static string Describe(StepDraft step) => step.Name switch
    {
        _ when ServiceOrder.Known(step.Name) => ServiceOrder.Read(step).Preview,
        WindowsAppCatalog.Step => "Launch the registered Windows app · " + step.Parameter,
        Draft => "Enter in a new, unsaved Notepad draft · " + step.Parameter,
        _ when BrowserSearch.IsAction(step.Name) => step.Name[7..] + " · " + BrowserSearch.Address(step.Name[7..], step.Parameter),
        Calculate => "Open Calculator and enter " + Calculation.Parse(step.Parameter).Display,
        CommandParser.Wait => $"Wait {step.Parameter} seconds",
        CommandParser.Note => step.Parameter.Length == 0 ? "Save text as a new note" : "Save a new note · " + step.Parameter,
        CommandParser.Copy => "Replace the Windows clipboard with the reviewed text",
        CommandParser.Site => "Open in the default browser · " + step.Parameter,
        CommandParser.Remind => "Local reminder in " + step.Parameter.Split(' ', 2)[0] + " min · " + step.Parameter.Split(' ', 2)[1],
        _ when IsControl(step.Name) => step.Name + " " + step.Parameter,
        _ when IsWriting(step.Name) => step.Name + " locally for review",
        _ => step.Name
    };

    static string DescribeAll(StepDraft[] steps) =>
        string.Join("\n", steps.Select((s, i) => $"{i + 1}.  {Describe(s)}"));

    string ManageRoutine(Request request, object? payload)
    {
        try
        {
            if (request == Request.ClearActivity)
            {
                activityLog.Clear(); dryRun = ""; Refresh();
                return "Activity cleared.";
            }
            if (request == Request.DismissReminder)
            {
                if (payload is not string id || !profile.Reminders.Any(r => r.Id == id)) return "Reminder no longer available.";
                Save(profile with { Reminders = profile.Reminders.Where(r => r.Id != id).ToArray() });
                return "Reminder removed.";
            }
            var selected = payload is string trigger ? profile.Routines.FirstOrDefault(r => r.Trigger == trigger) : payload as Routine;
            if (selected == null) return "Select a saved routine first.";
            if (request == Request.RemoveRoutine)
            {
                if (payload is not string) return "Select a saved routine first.";
                ResetAssistant(); dryRun = "";
                Save(profile with { Routines = profile.Routines.Where(r => r.Trigger != selected.Trigger).ToArray() });
                return "Routine removed.";
            }
            var steps = ValidateAll(selected.Steps);
            string name = Key(selected.Trigger);
            if (name.Length is < 1 or > 64 || name.Any(char.IsControl) || !name.Any(char.IsLetterOrDigit))
                return "Give the routine a short spoken name of up to 64 characters.";
            if (request == Request.TestRoutine)
            {
                dryRun = "Test only · " + name + "\n" + DescribeAll(steps) +
                    (steps.Any(UsesSource) ? "\nNeeds source text in Assistant." : "") +
                    (steps.Any(s => IsWriting(s.Name)) && !writer.Available ? "\nInstall the offline writer first." : "");
                Refresh();
                return "Plan checked. No action was taken.";
            }
            if (profile.Routines.Any(r => r.Trigger.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return "That name is already saved. Use another name or remove the old routine.";
            if (profile.Routines.Length >= 30) return "Remove an old routine before adding another.";
            ResetAssistant(); dryRun = "";
            Save(profile with { Routines = [.. profile.Routines, new(name, steps)] });
            return $"Saved. Say “Run {name}” in Assistant.";
        }
        catch (ArgumentException e) { return e.Message; }
    }

    async Task<string> PreparePlanAsync(AssistantInput input, StepDraft[] steps, CancellationToken token, bool runNow = false, ChainOutput? chain = null)
    {
        if (offlineOnly && steps.Any(UsesWeb)) return AssistantError(WebDisabled);
        bool needsSource = steps.Any(UsesSource);
        string text = chain?.Value ?? input.Source;
        if (needsSource && string.IsNullOrWhiteSpace(text))
            return AssistantError("Add source text in Assistant, then prepare this plan again.");
        if (chain == null && !needsSource && !string.IsNullOrWhiteSpace(input.Source))
            return AssistantError("Clear the source before preparing an unrelated command.");
        if (profile.Reminders.Length + steps.Count(s => s.Name == Remind) > 30)
            return AssistantError("Remove an earlier reminder first. The limit is 30.");
        AppRegistration[] registrations = [];
        if (steps.Any(s => s.Name == WindowsAppCatalog.Step))
        {
            runNow = false;
            if (AppCatalog == null) return AssistantError("Windows app discovery is unavailable.");
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
            drafting = busy = lookup;
            taskDetail = "Matching the named apps on this PC…";
            Refresh();
            try { registrations = await Task.Run(AppCatalog.Read, lookup.Token); }
            catch (OperationCanceledException) { return "Lookup cancelled."; }
            finally { drafting = busy = null; if (!disposed) Refresh(); }
            if (disposed || lookup.IsCancellationRequested) return "";
        }
        var planned = new List<Operation>();
        var launching = new HashSet<string>();
        foreach (var step in steps)
        {
            if (step.Name == WindowsAppCatalog.Step)
            {
                var match = UniqueRegistration(registrations, step.Parameter);
                if (match == null || !AgentPlan.Mentions(input.Instruction, System.Text.RegularExpressions.Regex.Escape(match.Name)) ||
                    planned.Any(p => p.Registered == match))
                    return AssistantError("I need one exact, unique app name from Windows Start for “" + step.Parameter + "”. No steps ran.");
                planned.Add(new(step with { Parameter = match.Name }, Guid.NewGuid().ToString("N"), null, match));
                continue;
            }
            string launch = BrowserSearch.IsAction(step.Name) ? "Open " + BrowserSearch.Handler(step.Name[7..]) : step.Name;
            if (ServiceOrder.Known(step.Name))
            {
                var order = ServiceOrder.Read(step);
                if (order.NeedsReview) runNow = false;
                if (order.Browser.Length > 0) launch = "Open " + order.Browser;
            }
            if (launch == EditorProject.Step && actions is WindowsAssistantActions)
            {
                launch = EditorProject.Launch;
                if (EditorProject.Find() == null)
                    return AssistantError("I couldn’t find Lilt.code-workspace beside this build’s backend folder. No steps ran.");
            }
            if (actions is WindowsAssistantActions && !DesktopApps.Available(launch))
                return AssistantError($"I couldn’t find {launch[5..]} in its standard install folder. No steps ran.");
            AppWindow? bound = null;
            if (step.Name.StartsWith("Open ", StringComparison.Ordinal) && step.Name is not (Site or OpenNote))
                launching.Add(step.Name[5..]);
            if (IsControl(step.Name))
            {
                var found = windows.Find(step.Parameter);
                if (launching.Contains(step.Parameter))
                {
                    if (found.Length > 0)
                        return AssistantError(step.Parameter + " is open already. Remove the Open step or close the app yourself first.");
                }
                else
                {
                    if (found.Length != 1)
                        return AssistantError("Keep exactly one supported " + step.Parameter + " window open, then prepare again.");
                    bound = found[0];
                }
            }
            planned.Add(new(step, Guid.NewGuid().ToString("N"), bound));
        }

        bool writing = IsWriting(steps[0].Name);
        if (writing)
        {
            if (!writer.Available) return AssistantError("Install the offline writing model to run this routine.");
            using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
            drafting = busy = op;
            try
            {
                engine?.ReleaseModel();
                taskDetail = "Preparing a local draft for review. No application has been opened.";
                Refresh();
                string instruction = steps[0].Name switch
                {
                    Email => "Draft a concise professional email using the source. Include a subject line. Preserve the facts.",
                    Explain => "Explain the source in plain language. Preserve names, numbers and dates.",
                    _ => "Make this text concise. Preserve every important detail."
                };
                var result = await writer.DraftAsync(new(instruction, input.Source, input.Style), op.Token);
                op.Token.ThrowIfCancellationRequested();
                if (result.Truncated || string.IsNullOrWhiteSpace(result.Text) || result.Text.Length > 8192 || result.Text.Contains('\0'))
                    return AssistantError("Incomplete draft. Use a shorter source before preparing this plan.");
                text = result.Text;
            }
            catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Preparation cancelled."; }
            catch { return AssistantError("Could not prepare the draft. Check the model and try a shorter source."); }
            finally
            {
                drafting = busy = null;
                if (op.IsCancellationRequested) ResetAssistant();
                if (!disposed) Refresh();
            }
            if (steps.Length == 1) return Prepare(input, AssistantEffect.Copy, text);
        }
        token.ThrowIfCancellationRequested();
        if (disposed) return "";
        response = string.Join("\n", planned.Select((op, i) =>
            $"{i + 1}.  {Describe(op.Step)}" + (op.Step.Name == CommandParser.Note ?
                "\n     " + Path.Combine(actions.NotesDirectory, op.Id + ".txt") : "")));
        planVisible = true;
        planText = needsSource ? text : "";
        taskDetail = steps is [{ Name: Calculate }]
            ? "Check the numbers below. Lilt will open a new Calculator window and verify the result."
            : "Review every step before running. Stopping leaves completed actions in place.";
        if (chain != null)
        {
            if (chain.Labels.Length > 0) response = (chain.Cloud ? "Online plan · " : "Prepared locally · ") + string.Join(" → ", chain.Labels) + "\n" + response;
            if (chain.Receipt.Length > 0) response = chain.Receipt + "\n" + response;
            if (!runNow) taskDetail = "Review the apps, destinations and prepared text before running this plan.";
        }
        if (steps.Any(s => s.Name is ServiceOrder.Mail or ServiceOrder.Chat))
            taskDetail = "Check the recipient and message. Opening the draft shares the text with the service in a browser URL, which may stay in history. You send it yourself.";
        pendingPlan = new(Guid.NewGuid().ToString("N"), input, planned.ToArray(), text, response, chain);
        if (runNow) return await RunPlanAsync(new(pendingPlan.Id, input), token,
            parallel: chain == null && !RequiresOrder(input.Instruction) && !steps.Any(s => IsControl(s.Name)) &&
                !IsRoutineRequest(input.Instruction));
        Refresh();
        return "";
    }

    async Task ApplyWindowAsync(Operation op, Dictionary<string, AppWindow> opened, CancellationToken token)
    {
        string app = op.Step.Parameter;
        var target = op.Bound;
        if (target == null && !opened.TryGetValue(app, out target))
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var found = windows.Find(app);
                if (found.Length > 1) break;
                if (found.Length == 1) { target = found[0]; opened.Add(app, target); break; }
                await Task.Delay(200, token);
            }
        }
        if (target == null || !windows.Find(app).SequenceEqual(new[] { target }))
            throw new InvalidOperationException("Window changed.");
        var before = windows.State(target);
        if (before == op.Step.Name) return;
        await windows.ChangeAsync(target, op.Step.Name, token);
        undo = new(op.Id, target, before, op.Step.Name);
    }

    async Task<string> UndoWindowAsync(string id, CancellationToken token)
    {
        var last = undo;
        if (last == null || id != last.Id) return "Check the most recent window action.";
        undo = null;
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        busy = op;
        try
        {
            if (windows.State(last.Target) != last.After) return "The window changed. Undo skipped.";
            await windows.ChangeAsync(last.Target, last.Before, op.Token);
            Log("Restored prior window state · " + last.Target.App);
            return "Previous window state restored.";
        }
        catch { return "The window is no longer available for undo."; }
        finally { busy = null; if (!disposed) Refresh(); }
    }

    static string? AppTarget(string name) => name switch
    {
        Calculate => "Calculator",
        Draft => "Notepad",
        EditorProject.Step => EditorProject.Editor,
        _ when BrowserSearch.IsAction(name) => BrowserSearch.Handler(name[7..]),
        _ when name.StartsWith("Open ", StringComparison.Ordinal) && name != Site && name != OpenNote => name[5..],
        _ => null
    };

    sealed class DraftUnavailable : Exception { }

    async Task StartAppAsync(Operation op, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var step = op.Step;
        if (ServiceOrder.Known(step.Name))
            await actions.LaunchAsync(AssistantEffect.Service, step.Name, step.Parameter, op.Id, token);
        else if (step.Name == Calculate)
            await calculator.ShowAsync(Calculation.Parse(step.Parameter), token);
        else if (step.Name == Draft)
        {
            try
            {
                if (await actions.TryOpenDraftAsync(step.Parameter, token)) return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { /* Lost editor or timed-out control. Do not repeat an insertion. */ }
            throw new DraftUnavailable();
        }
        else await actions.LaunchAsync(LaunchEffect(step.Name), step.Name, step.Parameter, op.Id, token);
    }

    async Task<string> RunPlanAsync(AssistantApproval approval, CancellationToken token, bool parallel = false)
    {
        var plan = pendingPlan;
        if (plan == null || plan.Id != approval.Id || plan.Input != approval.Input || plan.Preview != response)
            throw new InvalidOperationException("Review the current plan first.");
        token.ThrowIfCancellationRequested();
        pendingPlan = null;
        if (offlineOnly && (plan.Application != null || plan.Steps.Any(s => UsesWeb(s.Step))))
            return AssistantError(WebDisabled);
        if (plan.Application != null) return await FillFormAsync(plan.Application, token);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(token);
        executing = busy = run;
        var ct = run.Token;
        var opened = new Dictionary<string, AppWindow>();
        int completed = 0;
        var finishedLater = new HashSet<int>();
        string current = "";

        // These destinations do not consume the failed editor or media state.
        // A message has already been approved as part of this exact plan.
        // Keep separate receipts so a retry cannot duplicate any launch.
        async Task ContinueIndependentAsync()
        {
            if (plan.Chain == null) return;
            for (int i = completed + 1; i < plan.Steps.Length && !ct.IsCancellationRequested; i++)
            {
                var tail = plan.Steps[i];
                bool folder = tail.Step.Name is "Open Downloads" or "Open Documents" or "Open Desktop" or "Open Pictures" or "Open Videos" or "Open Music";
                bool reviewed = current is ServiceOrder.Play or ServiceOrder.Pause &&
                    tail.Step.Name is ServiceOrder.Mail or ServiceOrder.Chat;
                if (!folder && !reviewed) break;
                try { await StartAppAsync(tail, ct); }
                catch { break; }
                finishedLater.Add(i);
                Log("Launch requested · " + tail.Step.Name);
            }
        }
        try
        {
            while (completed < plan.Steps.Length)
            {
                ct.ThrowIfCancellationRequested();
                var op = plan.Steps[completed];
                if (op.Step.Name == Draft && plan.Chain is { ObserveAtDraft: true } observed)
                {
                    // The observation is local data for this draft only. Never parse it as another action.
                    string counts = WindowCounts();
                    op = op with { Step = new(Draft, counts) };
                    plan.Steps[completed] = op;
                    plan = plan with { Chain = observed with { Value = counts, ObserveAtDraft = false } };
                }
                var step = op.Step;
                current = step.Name;
                progress = completed * 100 / plan.Steps.Length;
                // Only dispatch independent apps together. A wait, reminder,
                // duplicate target or other dependency ends the group.
                var targets = new HashSet<string>();
                if (parallel)
                    for (int i = completed; i < plan.Steps.Length; i++)
                        if (AppTarget(plan.Steps[i].Step.Name) is not string name || !targets.Add(name)) break;
                if (targets.Count > 1)
                {
                    var group = plan.Steps[completed..(completed + targets.Count)];
                    taskDetail = "Starting " + string.Join(", ", targets) + "…";
                    Refresh();
                    ct.ThrowIfCancellationRequested();
                    var tasks = group.Select(item => StartAppAsync(item, ct)).ToArray();
                    try { await Task.WhenAll(tasks); }
                    catch { /* All tasks have settled. Report each outcome below. */ }
                    var failures = new List<string>();
                    for (int i = 0; i < group.Length; i++)
                    {
                        string action = group[i].Step.Name;
                        bool ok = tasks[i].IsCompletedSuccessfully;
                        Log((ok ? "Completed · " : "Unconfirmed · ") + action);
                        if (ok) completed++;
                        else failures.Add(action);
                    }
                    if (failures.Count != 0)
                    {
                        taskDetail = (ct.IsCancellationRequested ? "Stopped. " : "") + $"Finished {completed} of {plan.Steps.Length}. " +
                            "Couldn’t confirm " + string.Join(", ", failures) + ". Check those windows before retrying.";
                        return "";
                    }
                    continue;
                }
                taskDetail = $"Step {completed + 1} of {plan.Steps.Length}  ·  {current}";
                if (plan.Chain != null)
                    response = string.Join("\n", plan.Steps.Select((item, index) =>
                        $"{(index < completed ? "✓" : index == completed ? "›" : "·")}  {item.Step.Name}"));
                Refresh();
                if (!parallel) await Task.Delay(200, ct);
                ct.ThrowIfCancellationRequested();
                if (op.Registered != null) await ActivateRegisteredAsync(op.Registered, ct);
                else if (IsControl(current)) await ApplyWindowAsync(op, opened, ct);
                else if (current == CommandParser.Wait) await Task.Delay(TimeSpan.FromSeconds(int.Parse(step.Parameter)), ct);
                else if (current == Remind)
                {
                    string[] parts = step.Parameter.Split(' ', 2);
                    var reminder = new ReminderItem(op.Id, DateTimeOffset.UtcNow.AddMinutes(int.Parse(parts[0])), parts[1]);
                    Save(profile with { Reminders = [.. profile.Reminders, reminder] });
                }
                else if (current == OpenNote)
                {
                    if (completed == 0 || plan.Steps[completed - 1].Step.Name != CommandParser.Note)
                        throw new InvalidOperationException("A new note is required.");
                    actions.Execute(AssistantEffect.OpenNote, "", plan.Steps[completed - 1].Id);
                }
                else if (current == Site) actions.Execute(AssistantEffect.Website, step.Parameter, op.Id);
                else if (current == CommandParser.Note)
                    actions.Execute(AssistantEffect.Note, step.Parameter.Length == 0 ? plan.Text : step.Parameter, op.Id);
                else if (current == CommandParser.Copy) actions.Execute(AssistantEffect.Copy, plan.Text, op.Id);
                else if (ServiceOrder.Known(current)) await StartAppAsync(op, ct);
                else if (!IsWriting(current))
                {
                    string app = AppTarget(current) ?? throw new InvalidOperationException();
                    if (plan.Steps.Any(s => IsControl(s.Step.Name) && s.Step.Parameter == app && s.Bound == null)
                        && windows.Find(app).Length != 0) throw new InvalidOperationException("Unexpected window.");
                    await StartAppAsync(op, ct);
                }
                completed++;
                Log("Completed · " + current);
            }
            if (plan.Steps is [{ Step.Name: Calculate } result])
                Remember(plan.Input.Instruction, Calculation.Parse(result.Step.Parameter).Display, "Calculation");
            else RememberAction(plan.Steps.Select(s => s.Registered != null ? "Launch " + s.Registered.Name : s.Step.Name));
            var destinations = plan.Steps.Where(s => BrowserSearch.IsAction(s.Step.Name) || s.Step.Name == ServiceOrder.Video)
                .Select(s => s.Step.Name == ServiceOrder.Video ? "YouTube" + ServiceOrder.Read(s.Step).Via :
                    BrowserSearch.Context(s.Step.Name[7..])).Distinct().ToArray();
            if (destinations.Length == 1) RememberDestination(destinations[0]);
            else if (destinations.Length > 1) searchContext = null;
            taskDetail = plan.Steps is [{ Step.Name: Calculate } math]
                ? "Verified in Windows Calculator · " + Calculation.Parse(math.Step.Parameter).Display
                : $"Finished all {completed} steps.";
            if (plan.Steps.Any(op => op.Step.Name == Draft)) taskDetail += " Use Ctrl+S in Notepad to save.";
            if (plan.Chain != null)
            {
                if (plan.Chain.Cloud)
                    RememberOnline(plan.Chain.Prompt, plan.Chain.Kind == "Draft" || plan.Chain.Kind == "Calculation"
                        ? plan.Chain.Value : "", plan.Steps.Select(op => op.Step.Name).ToArray());
                if (plan.Chain.Kind is "Draft" or "Calculation" && plan.Chain.Value.Length > 0)
                    Remember(plan.Chain.Prompt, plan.Chain.Value, plan.Chain.Kind);
                if (plan.Chain.Value.Length > 0)
                {
                    response = plan.Chain.Value;
                    planVisible = false;
                    planText = "";
                }
                if (plan.Chain.Value.Length == 0) { response = ""; planVisible = false; }
                taskDetail = PlanStatus(plan, completed) +
                    (plan.Steps.Any(s => s.Step.Name == Draft) ? "\nUse Ctrl+S in Notepad to save." : "");
                if (ApplyRole.IsMatch(Key(Normalize(plan.Input.Instruction))))
                    taskDetail += "\nI drafted a letter from your topic. Choose a posting and open its form. Add your details in Writing tools → Source text, then ask “Fill this job application using the last draft”. Nothing submitted.";
            }
            else if (plan.Steps is [{ Step: var only }] && DirectStep(only))
            {
                if (only.Name == Calculate) response = "";
                else if (only.Name == EditorProject.Step)
                {
                    taskDetail = "Asked Antigravity IDE to open Lilt.code-workspace.";
                    response = "";
                }
                else if (BrowserSearch.IsAction(only.Name))
                {
                    taskDetail = BrowserSearch.IsPage(only.Name)
                        ? $"Asked the browser to open {only.Name[7..]}."
                        : only.Name.StartsWith("Search LinkedIn People", StringComparison.Ordinal)
                        ? $"Requested LinkedIn people results for “{only.Parameter}”. Choose the matching profile in your browser."
                        : $"Requested a search in {only.Name[7..]} for “{only.Parameter}”.";
                    response = "";
                }
                else if (only.Name.StartsWith("Open ", StringComparison.Ordinal))
                {
                    taskDetail = "Asked Windows to open " + only.Name[5..] + ".";
                    response = "";
                }
                else { taskDetail = "Done"; response = Describe(only); }
            }
        }
        catch (DraftUnavailable)
        {
            await ContinueIndependentAsync();
            taskDetail = "I couldn’t verify a new blank Notepad draft. Check Notepad before retrying. You can also say “Save it as a note”.";
            Log("Could not verify · Notepad draft");
        }
        catch (Exception) when (current is ServiceOrder.Play or ServiceOrder.Pause && !ct.IsCancellationRequested)
        {
            await ContinueIndependentAsync();
            taskDetail = "I couldn’t verify Spotify playback. Open Spotify, sign in and start a track once, then try again.";
            Log("Unconfirmed · Spotify playback");
        }
        catch (YouTubeFailure failure)
        {
            taskDetail = failure.Message;
            Log("Unconfirmed · YouTube playback");
        }
        catch (CalculatorFailure error)
        {
            taskDetail = error.Message;
            Log("Could not verify · Calculator");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            taskDetail = $"Stopped after {completed} of {plan.Steps.Length} steps. Earlier changes remain.";
            Log("Stopped · " + current);
        }
        catch
        {
            taskDetail = $"Stopped at step {completed + 1} · {current}. Check the target before retrying. Earlier changes remain.";
            Log("Failed · " + current);
        }
        finally
        {
            if (plan.Chain != null && completed < plan.Steps.Length)
            {
                response = "";
                planVisible = false;
                string outcomes = PlanStatus(plan, completed, finishedLater);
                taskDetail = outcomes + "\n" + taskDetail;
                if (plan.Chain.Cloud && !ct.IsCancellationRequested)
                    RememberOnline(plan.Chain.Prompt, plan.Chain.Kind is "Draft" or "Calculation" ? plan.Chain.Value : "",
                        outcomes.Split('\n'));
                if (!disposed && !ct.IsCancellationRequested &&
                    plan.Steps[completed].Step.Name is not (CommandParser.Note or CommandParser.Copy or Remind))
                {
                    unfinished = new(plan.Steps.Where((x, index) => index >= completed && !finishedLater.Contains(index)).Select(x => x.Step).ToArray(),
                        plan.Chain, DateTimeOffset.UtcNow.AddMinutes(3));
                    taskDetail += "\nSay “Retry remaining steps” to review what’s left.";
                }
                if (plan.Chain.Kind == "Draft" && plan.Chain.Value.Length > 0)
                {
                    response = plan.Chain.Value;
                    Remember(plan.Chain.Prompt, response, "Draft");
                    taskDetail += "\nThe prepared draft is below.";
                    planVisible = false;
                }
            }
            progress = 0;
            executing = busy = null;
            if (!disposed) Refresh();
        }
        return "";
    }
}
