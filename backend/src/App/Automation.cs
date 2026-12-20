using DesktopUI;
using Voice.Contracts;
using static Voice.App.CommandParser;

namespace Voice.App;

public sealed partial class Host
{
    sealed record Operation(StepDraft Step, string Id, AppWindow? Bound);
    sealed record Plan(string Id, AssistantInput Input, Operation[] Steps, string Text, string Preview);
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
        _ when DesktopApps.IsExtra(action) => AssistantEffect.DesktopApp,
        _ => throw new ArgumentException("Unknown application.")
    };

    static string Describe(StepDraft step) => step.Name switch
    {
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

    async Task<string> PreparePlanAsync(AssistantInput input, StepDraft[] steps, CancellationToken token, bool runNow = false)
    {
        bool needsSource = steps.Any(UsesSource);
        if (needsSource && string.IsNullOrWhiteSpace(input.Source))
            return AssistantError("Add source text in Assistant, then prepare this plan again.");
        if (!needsSource && !string.IsNullOrWhiteSpace(input.Source))
            return AssistantError("Clear the source before preparing an unrelated command.");
        if (profile.Reminders.Length + steps.Count(s => s.Name == Remind) > 30)
            return AssistantError("Remove an earlier reminder first. The limit is 30.");
        string text = input.Source;
        var planned = new List<Operation>();
        var launching = new HashSet<string>();
        foreach (var step in steps)
        {
            if (actions is WindowsAssistantActions && !DesktopApps.Available(step.Name))
                return AssistantError($"I couldn’t find {step.Name[5..]} in its standard install folder. No steps ran.");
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
        pendingPlan = new(Guid.NewGuid().ToString("N"), input, planned.ToArray(), text, response);
        if (runNow) return await RunPlanAsync(new(pendingPlan.Id, input), token);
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

    async Task<string> RunPlanAsync(AssistantApproval approval, CancellationToken token)
    {
        var plan = pendingPlan;
        if (plan == null || plan.Id != approval.Id || plan.Input != approval.Input || plan.Preview != response)
            throw new InvalidOperationException("Review the current plan first.");
        token.ThrowIfCancellationRequested();
        pendingPlan = null;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(token);
        executing = busy = run;
        var ct = run.Token;
        var opened = new Dictionary<string, AppWindow>();
        int completed = 0;
        string current = "";
        try
        {
            foreach (var op in plan.Steps)
            {
                ct.ThrowIfCancellationRequested();
                var step = op.Step;
                current = step.Name;
                progress = completed * 100 / plan.Steps.Length;
                taskDetail = $"Step {completed + 1} of {plan.Steps.Length}  ·  {current}";
                Refresh();
                await Task.Delay(200, ct);
                ct.ThrowIfCancellationRequested();
                if (IsControl(current)) await ApplyWindowAsync(op, opened, ct);
                else if (current == CommandParser.Wait) await Task.Delay(TimeSpan.FromSeconds(int.Parse(step.Parameter)), ct);
                else if (current == Calculate) await calculator.ShowAsync(Calculation.Parse(step.Parameter), ct);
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
                else if (!IsWriting(current))
                {
                    string app = current[5..];
                    if (plan.Steps.Any(s => IsControl(s.Step.Name) && s.Step.Parameter == app && s.Bound == null)
                        && windows.Find(app).Length != 0) throw new InvalidOperationException("Unexpected window.");
                    actions.Execute(LaunchEffect(current), DesktopApps.IsExtra(current) ? current : "", op.Id);
                }
                completed++;
                Log("Completed · " + current);
            }
            taskDetail = plan.Steps is [{ Step.Name: Calculate } math]
                ? "Verified in Windows Calculator · " + Calculation.Parse(math.Step.Parameter).Display
                : $"Finished all {completed} steps.";
            if (plan.Steps is [{ Step: var only }] && DirectStep(only))
            {
                if (only.Name == Calculate) response = "";
                else if (only.Name.StartsWith("Open ", StringComparison.Ordinal))
                {
                    taskDetail = "Asked Windows to open " + only.Name[5..] + ".";
                    response = "";
                }
                else { taskDetail = "Done"; response = Describe(only); }
            }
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
            progress = 0;
            executing = busy = null;
            if (!disposed) Refresh();
        }
        return "";
    }
}
