using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    sealed class ApprovalClock : TimeProvider
    {
        public long Now;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    sealed class LocalImport(string path) : IDialogs
    {
        public bool Approve { get; set; }
        public bool Confirm(string question) => Approve;
        public string? PickFile(Request purpose) => purpose == Request.ImportModel ? path : null;
    }

    // Exercise the production WPF shell on an STA. Use a private profile, fixed public audio,
    // a non-registering shortcut probe and a non-injecting destination.
    static Task DesktopFlow(string wave, string model)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { RunDesktopFlow(wave, model); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    static void RunDesktopFlow(string wave, string model)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var ui = new DispatcherSynchronizationContext(app.Dispatcher);
        SynchronizationContext.SetSynchronizationContext(ui);
        var folder = Directory.CreateTempSubdirectory("LiltSetup-").FullName;
        using var http = new HttpClient();
        using var models = new Models(folder, http);
        var device = new Fixture { Playback = ReadSample(wave) };
        var shortcut = new ShortcutProbe();
        try
        {
            var effects = new ActionRecorder();
            var dialogs = new LocalImport(model);
            using var host = new Host(new LocalStore(folder), models, device, new WindowsSpeech(), device, ui,
                new TestWriter(), effects, new FakeWindows()) { Shortcut = shortcut };
            using var vm = new Shell(host, dialogs);
            vm.Navigate("Setup");
            var window = new DesktopWindow(vm) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            Exception? error = null;
            window.ContentRendered += async (_, _) =>
            {
                try
                {
                    await host.InitializeAsync(default);
                    Check(vm.Title == "Setup" && !vm.Preview && host.NeedsSetup, "first run is genuine setup");
                    for (int step = 1; step <= 5; step++)
                    {
                        await vm.RunAsync("Next");
                        Check(vm.Step == step, "setup step " + step);
                    }
                    await vm.RunAsync("Next");
                    Check(vm.Step == 5 && shortcut.Registrations == 0, "setup requires a model");
                    await vm.RunAsync("ImportModel");
                    Check(vm.Installed.Contains(Models.Tiny.Name), "setup recognized local installation");
                    await vm.RunAsync("Next");
                    await vm.RunAsync("Next");
                    Check(vm.Step == 7 && vm.Options.Microphone == "Fixture", "sample uses selected input");
                    await vm.RunAsync("Record");
                    Check(vm.Live.Recording && shortcut.Registrations == 0, "setup records without hotkey");
                    await vm.RunAsync("Record");
                    Check(vm.Live.Phase == Phase.Completed && WordEdits(Reference, vm.SampleText) <= 5, "text reached setup UI");
                    Check(vm.Data.History.Count == 0 && device.Inserted == 0, "setup transcript stayed private");
                    await vm.RunAsync("Next");
                    shortcut.RejectNext = true;
                    await vm.RunAsync("Next");
                    Check(vm.Step == 8 && host.NeedsSetup && vm.Live.Phase == Phase.Error, "shortcut collision blocks finish");
                    vm.Options.Shortcut = "Ctrl+Alt+F9";
                    vm.Options.Hold = true;
                    await vm.RunAsync("Next");
                    Check(vm.Title == "Home" && !host.NeedsSetup && shortcut.Hold, "finish after changing shortcut");
                    await host.OnShortcutAsync();
                    await host.OnShortcutAsync();
                    Check(vm.Live.Recording, "hold ignores repeated keydown");
                    var processing = host.OnShortcutAsync(true);
                    Check(vm.Live.Phase == Phase.Processing, "key release ends hold");
                    await vm.RunAsync("Abort");
                    await processing;
                    Check(vm.Live.Phase == Phase.Cancelled && device.Inserted == 0 && !host.Active, "abort during recognition");
                    await vm.RunAsync("Pause");
                    await host.OnShortcutAsync();
                    Check(vm.Live.Paused && !vm.Live.Recording, "paused shortcut cannot open device");
                    await vm.RunAsync("Pause");
                    await host.OnShortcutAsync();
                    Check(vm.Live.Recording, "shortcut after resume");
                    await vm.RunAsync("Abort");

                    vm.Navigate("Routines");
                    vm.Trigger = "Work mode";
                    vm.ActionChoice = "Open Calculator";
                    await vm.RunAsync("AddStep");
                    vm.ActionChoice = "Open Paint";
                    await vm.RunAsync("AddStep");
                    await vm.RunAsync("TestDraft");
                    Check(vm.HasDryRun && vm.Data.Routines.Count == 0 && effects.Done.Count == 0, "test a draft without saving");
                    await vm.RunAsync("SaveRoutine");
                    Check(vm.RoutineChoice == "Work mode" && vm.Sequence.Count == 0, "saved workflow selected");
                    await vm.RunAsync("ReviewRoutine");
                    Check(vm.Title == "Assistant" && vm.Data.IsPlan && vm.CanApprove && !vm.CanReuse, "live plan preview");
                    await vm.RunAsync("Authorise");
                    Check(effects.Done.Count == 0 && vm.CanApprove, "declined dialog keeps plan pending");
                    vm.Prompt = "Open File Explorer";
                    Check(!vm.CanApprove, "editing revokes the approval immediately");
                    vm.Navigate("Routines");
                    await vm.RunAsync("ReviewRoutine");
                    dialogs.Approve = true;
                    await vm.RunAsync("Authorise");
                    Check(effects.Done.Count == 2 && effects.Done[0].Effect == AssistantEffect.Calculator &&
                        effects.Done[1].Effect == AssistantEffect.Paint && !vm.CanApprove && vm.HasRunLog,
                        "approved plan reaches the isolated adapter in order");
                    await vm.RunAsync("ClearAssistant");
                    vm.Prompt = "Maximize Notepad";
                    await vm.RunAsync("SendPrompt");
                    await vm.RunAsync("Authorise");
                    vm.Navigate("Routines");
                    Check(vm.CanUndoWindow, "undo available in routines");
                    await vm.RunAsync("Undo");
                    Check(!vm.CanUndoWindow && vm.Data.History.Count == 0, "undo clears token and keeps history private");

                    // Use the real Windows host and verified fixture model, substituting only
                    // recognition output and the action adapters. No live apps are opened.
                    var scripted = new Fixture();
                    var mockCalculator = new TestCalculator();
                    var clock = new ApprovalClock();
                    var recorder = new ActionRecorder();
                    var writer = new TestWriter();
                    using var second = new Host(new LocalStore(folder), models, scripted, scripted, scripted, ui,
                        writer, recorder, new FakeWindows(), mockCalculator, clock);
                    await second.InitializeAsync(default);
                    using var assistant = new Shell(second, new LocalImport(model));
                    assistant.Navigate("Assistant");
                    async Task Say(string words)
                    {
                        scripted.Pending = new();
                        scripted.Pending.SetResult(words);
                        await assistant.RunAsync("Record");
                        await assistant.RunAsync("Record");
                    }
                    await Say(CalculatorPrompt);
                    Check(assistant.IsListeningForCommand && mockCalculator.Completed.Count == 0 &&
                        assistant.Data.Conversation.Contains("30,000"), "spoken preview without an action");
                    string original = assistant.Prompt;
                    await Say("Run the command.");
                    Check(assistant.Prompt == original && mockCalculator.Completed.Single().Answer == 30000 &&
                        !assistant.CanApprove && writer.Last == null, "separate follow-up runs the reviewed math once");
                    await Say("Run.");
                    Check(mockCalculator.Completed.Count == 1 && !assistant.CanApprove, "duplicate follow-up does nothing");
                    await Say(CalculatorPrompt);
                    clock.Now += TimeSpan.FromSeconds(91).Ticks;
                    await Say("Run.");
                    Check(mockCalculator.Completed.Count == 1 && assistant.CanApprove, "expired voice approval requires manual review");
                    second.RefreshAvailability();
                    Check(!assistant.IsListeningForCommand, "expired voice prompt is removed");
                    await Say("Open the calculator.");
                    Check(assistant.Prompt.StartsWith("Open") && assistant.CanApprove, "fresh command replaces old text");
                    await Say("Do not run.");
                    Check(!assistant.CanApprove && recorder.Done.Count == 0, "negative speech is not approval");
                    await Say("Open Notepad.");
                    scripted.ReviewSpeech = true;
                    await Say("Run.");
                    scripted.ReviewSpeech = false;
                    Check(recorder.Done.Count == 0, "uncertain result cannot approve");
                    await Say("Open the Calculator.");
                    await Say("Run.");
                    Check(recorder.Done.Single().Effect == AssistantEffect.Calculator, "spoken launch works");
                    await Say("Save note call Mira.");
                    await Say("Run.");
                    Check(recorder.Done.Count == 1 && assistant.CanApprove, "writing a file still requires explicit dialog consent");
                    await assistant.RunAsync("ClearAssistant");
                    await Say("Write a greeting.");
                    Check(!assistant.CanApprove && writer.Last == null, "free speech remains a draft until submitted");
                    await assistant.RunAsync("SendPrompt");
                    await Say("Run.");
                    Check(recorder.Done.Count == 1 && assistant.Data.ApprovalLabel == "Copy result", "a writing response never becomes a command");
                }
                catch (Exception ex) { error = ex; }
                finally { window.Close(); }
            };
            app.Run(window);
            if (error != null) throw new InvalidOperationException("Windows setup integration failed.", error);
            Check(!host.NeedsSetup && !host.Active, "completed and idle after setup");
        }
        finally
        {
            models.RemoveInstalled();
            File.Delete(Path.Combine(folder, "voice.db"));
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}
