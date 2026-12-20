using System.Windows;
using System.Windows.Threading;
using System.Text.Json;
using System.IO;
using DesktopUI;
namespace UIPreview;

// Session-only samples. No keyboard hooks, accounts, network, models, recording or insertion.
public sealed class DemoHost : IPresentationHost
{
    public bool IsPreview => true;
    static Snapshot Sample() => new(
        new() { Microphone = "Built-in microphone", Model = "Multilingual · Base", Shortcut = "F8", Style = "Light" },
        "Mira", "UI preview 0.1", "Offline setup preview", "Preview", "1,284", "42 min", "37",
        ["Built-in microphone", "Headset"],
        [new("Multilingual · Base", "142 MiB", "Installed sample", true, true), new("Multilingual · Small", "466 MiB", "Available sample", true, false), new("Large", "2.9 GiB", "Requires compatibility check", false, false)],
        [new("a", DateTime.Now, "Notes", "hey Mira five actually six", "Hey Mira, I’ll meet you at 6 outside the library."), new("b", DateTime.Today.AddDays(-2), "Mail", "send the slides before noon", "Send the slides before noon.")],
        [new("c", "Replacement", "git hub", "GitHub", "English", true), new("d", "Snippet", "my closing", "Kind regards, Mira", "English", true)],
        Enum.GetValues<Request>().Except(new[] { Request.SignIn, Request.Register, Request.Subscription, Request.SignOut, Request.Devices, Request.Activate, Request.Update, Request.OpenGuide, Request.PermissionSettings, Request.Undo }).ToHashSet())
    {
        Languages = ["English", "Hindi", "Hinglish"],
        Permissions = "Simulation only. No microphone, network or application access. Exports and copy are explicit.",
        Licences = "Preview uses the Microsoft .NET desktop runtime. No model or speech engine included.",
        ReleaseInfo = "Local sample build. No update service attached.",
        Context = "Sample selection · Let’s arrange a call at six this evening.",
        Steps = ["Save note", "Open Notepad", "Open Calculator", "Wait"],
        TaskInfo = "No action pending."
    };
    public Snapshot Current { get; private set; } = Sample();
    public Session Activity { get; private set; } = new();
    public event Action? DataChanged;
    public event Action<Session>? ActivityChanged;
    CaptureTarget target;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    public DemoHost() { timer.Tick += (_, _) => { if (Activity.Recording) Publish(new(Phase.SpeechDetected, Random.Shared.NextDouble() * .8 + .2, Target: target)); }; }
    public void Publish(Session value) { Activity = value; ActivityChanged?.Invoke(value); }
    public void Cycle()
    {
        timer.Stop();
        var state = (Phase)(((int)Activity.Phase + 1) % Enum.GetValues<Phase>().Length);
        Publish(new(state, .59, null, state switch { Phase.MicrophoneUnavailable => "Choose another input in Audio settings.", Phase.ModelUnavailable => "Select a model in Settings.", Phase.Error => "Sample failure. Stop and try again.", _ => "" }, "Sample text to review"));
    }
    public async Task<string> RunAsync(ActionRequest action, CancellationToken token)
    {
        var p = action.Payload; var s = Current;
        switch (action.Kind)
        {
            case Request.Start:
                target = p is CaptureTarget requested ? requested : CaptureTarget.External;
                Publish(new(Phase.Initialising, Target: target));
                try { await Task.Delay(200, token); } catch (OperationCanceledException) { Publish(new(Phase.Cancelled)); throw; }
                Publish(new(Phase.Listening, Target: target)); timer.Start(); return "Simulated input · F8 stops, Esc cancels.";
            case Request.Stop:
                timer.Stop(); Publish(new(Phase.Processing, Target: target)); await Task.Delay(400, token);
                string text = s.Options.Language switch { "Hindi" => "मीरा, मैं छह बजे आऊँगा।", "Hinglish" => "Mira, main 6 baje aaunga.", _ => "Hey Mira, I’ll meet you at 6 outside the library." };
                Publish(new(Phase.Inserting, Target: target)); await Task.Delay(180, token);
                if (target == CaptureTarget.External && s.Options.History) Current = s with { History = s.History.Prepend(new Transcript(Guid.NewGuid().ToString(), DateTime.Now, "Preview", text, text)).ToList() };
                Publish(new(Phase.Completed, Text: text, Target: target)); DataChanged?.Invoke(); return "Sample text · " + text;
            case Request.Cancel: timer.Stop(); Publish(new(Phase.Cancelled)); return "Cancelled.";
            case Request.Review: return "Review the preview text in the main window.";
            case Request.Confirm: Publish(new(Phase.Completed)); return "Sample approved. Nothing was inserted.";
            case Request.Pause: timer.Stop(); Publish(new(Paused: !Activity.Paused)); return Activity.Paused ? "Paused." : "Resumed.";
            case Request.TestInput:
                try { for (int i = 0; i < 20; i++) { Publish(new(Phase.Listening, Random.Shared.NextDouble())); await Task.Delay(70, token); } }
                finally { Publish(new()); }
                return "Level test simulated.";
            case Request.Apply:
            case Request.Finish:
                var options = (Preferences)p!;
                if (string.IsNullOrWhiteSpace(options.Shortcut)) throw new ArgumentException();
                Current = s with { Options = options with { } }; break;
            case Request.Download:
            case Request.ImportModel:
                string model = action.Kind == Request.Download ? (string)p! : "Imported sample";
                try { for (int i = 0; i <= 100; i += 10) { Publish(new(Phase.Processing, Percent: i, Notice: "Simulation · " + i + "%")); await Task.Delay(100, token); } }
                finally { Publish(new()); }
                Current = s with { Options = s.Options with { Model = model }, Models = s.Models.Where(m => m.Name != model).Append(new ModelItem(model, "Sample", "Installed sample", true, true)).ToArray() }; break;
            case Request.AddEntry:
                var e = (Entry)p!;
                Current = s with { Entries = s.Entries.Where(a => a.Id != e.Id).Append(e with { Id = e.Id == "" ? Guid.NewGuid().ToString() : e.Id }).ToArray() }; break;
            case Request.RemoveEntry: Current = s with { Entries = s.Entries.Where(x => x.Id != ((Entry)p!).Id).ToArray() }; break;
            case Request.Copy: Clipboard.SetText(((Transcript)p!).Text); return "Copied.";
            case Request.RemoveHistory: Current = s with { History = s.History.Where(x => x.Id != ((Transcript)p!).Id).ToArray() }; break;
            case Request.ClearHistory: Current = s with { History = [] }; break;
            case Request.ClearLocal: timer.Stop(); Publish(new()); Current = Sample() with { History = [], Entries = [], Words = "0", SavedTime = "0", Sessions = "0" }; break;
            case Request.ImportEntries:
                var imp = (Shell.Transfer)p!;
                if (new FileInfo(imp.Path).Length > 500000) throw new InvalidDataException();
                var loaded = JsonSerializer.Deserialize<Entry[]>(await File.ReadAllTextAsync(imp.Path, token)) ?? throw new InvalidDataException();
                if (loaded.Any(i => string.IsNullOrWhiteSpace(i.Phrase) || string.IsNullOrEmpty(i.Result) || !s.Languages.Contains(i.Language) || i.Type is not ("Word" or "Replacement" or "Phrase" or "Snippet") || imp.Snippets != (i.Type == "Snippet"))) throw new InvalidDataException();
                Current = s with { Entries = s.Entries.Concat(loaded.Select(x => x with { Id = Guid.NewGuid().ToString() })).ToArray() }; break;
            case Request.ExportEntries:
            case Request.ExportHistory:
                var file = (Shell.Transfer)p!;
                string json = action.Kind == Request.ExportHistory ? JsonSerializer.Serialize(s.History.Where(x => s.Options.History && file.Ids.Contains(x.Id))) : JsonSerializer.Serialize(s.Entries.Where(x => file.Snippets == (x.Type == "Snippet")));
                await File.WriteAllTextAsync(file.Path, json, token); return "Exported a local JSON file.";
            case Request.SendPrompt:
                try
                {
                    Current = s with { TaskPercent = 30, TaskInfo = "Preparing sample…", PendingApprovalId = null };
                    DataChanged?.Invoke();
                    await Task.Delay(400, token);
                }
                catch (OperationCanceledException)
                {
                    Current = Current with { TaskPercent = null, TaskInfo = "Simulation cancelled." };
                    DataChanged?.Invoke(); throw;
                }
                Current = s with { PendingApprovalId = Guid.NewGuid().ToString(), Conversation = "You · " + p + "\nExample reply · Call at 6 tonight?", TaskInfo = "Review sample draft. No external action." }; break;
            case Request.Authorise: Current = s with { TaskInfo = "Simulated approval only.", PendingApprovalId = null }; break;
            case Request.CancelTask: Current = s with { Conversation = "", TaskInfo = "Simulation cancelled.", TaskPercent = null, PendingApprovalId = null }; break;
            case Request.SaveAssistantStyle: Current = s with { AssistantStyle = (string)p!, PendingApprovalId = null, Conversation = "" }; break;
            case Request.ClearActivity: Current = s with { RoutineLog = "", DryRun = "" }; break;
            case Request.RemoveRoutine: Current = s with { Routines = s.Routines.Where(r => r != (string)p!).ToArray(), DryRun = "" }; break;
            case Request.SaveRoutine: var routine = (Routine)p!; Current = s with { Routines = s.Routines.Append(routine.Trigger + " → " + string.Join(" → ", routine.Steps.Select(step => step.ToString()))).ToArray(), RoutineLog = "Saved in this preview." }; break;
            case Request.TestRoutine:
                try
                {
                    for (int i = 0; i <= 100; i += 20)
                    {
                        Current = s with { TaskPercent = i, RoutineLog = "Testing the example…" };
                        DataChanged?.Invoke();
                        await Task.Delay(150, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    Current = Current with { TaskPercent = null, RoutineLog = "Simulation cancelled." };
                    DataChanged?.Invoke(); throw;
                }
                Current = s with { DryRun = "Test only · " + p, RoutineLog = "Simulated test complete. No application controls were used." };
                break;
            default: throw new NotSupportedException();
        }
        DataChanged?.Invoke(); return "Updated in this preview session.";
    }
}
