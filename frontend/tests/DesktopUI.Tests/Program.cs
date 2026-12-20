using DesktopUI;
using UIPreview;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
class Prompts : IDialogs
{
    public string? PickFile(Request r) => null;
    public Action? OnConfirm { get; set; }
    public bool Confirm(string s) { OnConfirm?.Invoke(); return true; }
}
class Check
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetStyle(IntPtr handle, int index);
    static int checks;
    static void Assert(bool value, string name) { if (!value) throw new Exception(name); checks++; }
    static void Wait(Task task)
    {
        var d = Dispatcher.CurrentDispatcher;
        while (!task.IsCompleted) { d.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(5); }
        task.GetAwaiter().GetResult();
    }
    [STAThread]
    public static void Main(string[] args)
    {
        var a = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var errors = new StringWriter();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new TextWriterTraceListener(errors));
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(a.Dispatcher));
        var host = new DemoHost();
        var prompts = new Prompts();
        using var vm = new Shell(host, prompts);
        var main = new DesktopWindow(vm);
        var view = (MainView)main.Content;
        main.Content = null; view.DataContext = vm;
        using var window = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("UI test") { WindowStyle = unchecked((int)0x80000000), Width = 1120, Height = 730 });
        window.RootVisual = view;
        static void MeasureTree(DependencyObject obj)
        {
            if (obj is UIElement ui) { ui.InvalidateMeasure(); ui.InvalidateArrange(); }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++) MeasureTree(VisualTreeHelper.GetChild(obj, i));
        }
        void Render(string name, int width = 1120, int height = 730)
        {
            var size = new Size(width, height);
            view.Width = width; view.Height = height;
            view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
            a.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            for (int i = 0; i < 3; i++)
            {
                MeasureTree(view);
                view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
                a.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            var img = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); img.Render(view);
            if (args.Length > 0)
            {
                Directory.CreateDirectory(args[0]);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(img));
                using var file = File.Create(Path.Combine(args[0], name + ".png")); png.Save(file);
            }
            Assert(view.ActualWidth == width, name);
        }
        Assert(vm.NoHistory && !vm.Recent.Any(), "History hidden");
        Assert(vm.Apps.Count() == 1, "app names private");
        Assert(!vm.Run.CanExecute("Register") && !vm.Run.CanExecute("Subscription"), "no preview accounts");
        Render("desktop"); Render("small", 740, 540);
        foreach (var page in vm.Pages) { vm.Selected = page; Render(page.Title); }
        foreach (var tab in vm.Tabs) { vm.Setting = tab; Render(tab); }
        vm.Options.Style = "Dark"; vm.Options.History = true; Wait(vm.RunAsync("Apply"));
        vm.Navigate("Home"); Render("dark");
        vm.Navigate("History"); Render("records"); vm.Query = "Mira"; Assert(vm.Results.Count() == 1, "find");
        vm.Query = ""; vm.Date = 1; Assert(vm.Results.Count() == 1, "today");
        Assert(vm.Options.WritingMode == "Standard", "standard default for existing users");
        vm.Navigate("Dictation");
        vm.Options.WritingMode = "Intelligent"; Wait(vm.RunAsync("Apply")); Render("Intelligent");
        Assert(vm.Data.Options.WritingMode == "Intelligent", "intelligent setting applied");
        vm.Options.WritingMode = "Verbatim"; Wait(vm.RunAsync("Apply")); Render("Verbatim");
        vm.Options.WritingMode = "Standard"; Wait(vm.RunAsync("Apply"));
        vm.Navigate("History");
        var row = vm.Results.First();
        vm.Teach(row, "");
        Assert(vm.Title == "History" && !vm.Editing, "require selection");
        string selected = row.Original.Split(' ')[0];
        int beforeTeach = vm.Data.Entries.Count;
        vm.Teach(row, selected);
        Assert(vm.Title == "Dictionary" && vm.Editing && vm.Kind == "Replacement" && vm.Phrase == selected &&
            vm.Result.Length == 0 && vm.Data.Entries.Count == beforeTeach, "teach opens unsaved draft");
        Wait(vm.RunAsync("CloseEditor"));
        vm.Navigate("Dictionary"); vm.Edit.Execute(null); vm.Phrase = "test"; vm.Result = "Test"; Render("editor");
        Wait(vm.RunAsync("AddEntry")); Assert(vm.Entries.Any(x => x.Phrase == "test"), "added");
        var test = vm.Entries.Single(x => x.Phrase == "test"); vm.Edit.Execute(test); vm.Enabled = false; Wait(vm.RunAsync("AddEntry")); Assert(!vm.Entries.Single(x => x.Phrase == "test").Enabled, "changed");
        Wait(vm.Dispatch(Request.RemoveEntry, test)); Assert(!vm.Entries.Any(x => x.Phrase == "test"), "deleted");
        vm.Edit.Execute(null);
        Assert(vm.Kinds.Contains(Shell.AfterDelete), "edit-specific dictionary option");
        vm.Kind = Shell.AfterDelete; vm.Phrase = "sample phrase"; vm.Result = "";
        Wait(vm.RunAsync("AddEntry")); Assert(vm.Editing, "written form required for corrected phrases");
        vm.Result = "Final wording"; Wait(vm.RunAsync("AddEntry"));
        var correction = vm.Entries.Single(e => e.Type == Shell.AfterDelete);
        vm.Edit.Execute(correction); Render("after-delete");
        Assert(vm.Kind == Shell.AfterDelete && vm.Result == "Final wording", "edit rule retains type");
        Wait(vm.RunAsync("CloseEditor")); Wait(vm.Dispatch(Request.RemoveEntry, correction));
        vm.Navigate("Snippets"); Assert(vm.Entries.Count() == 1, "snippet");
        vm.Navigate("Assistant");
        vm.ContextText = "A meeting is scheduled for Monday.";
        vm.WritingStyle = "Friendly";
        Wait(vm.RunAsync("Hindi"));
        Assert(vm.Prompt.Contains("Hindi") && vm.AssistantDraft.Source == vm.ContextText &&
            vm.AssistantDraft.Style == "Friendly", "assistant context and style");
        Render("assistant-compact", 760, 560);
        static AssistantView? FindAssistant(DependencyObject parent)
        {
            if (parent is AssistantView match) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindAssistant(VisualTreeHelper.GetChild(parent, i)) is AssistantView child) return child;
            return null;
        }
        var assistant = FindAssistant(view) ?? throw new Exception("missing Assistant view");
        var tools = (Expander)assistant.FindName("WritingTools");
        var talk = (Button)assistant.FindName("TalkButton");
        Assert(!tools.IsExpanded && (string)talk.CommandParameter == "Talk" && talk.IsEnabled, "simple one-tap Assistant");
        Assert(((TextBox)assistant.FindName("RequestText")).InputBindings.Count == 1, "Enter sends the request");
        tools.IsExpanded = true;
        Render("assistant-tools", 760, 560);
        var source = (TextBox)assistant.FindName("SourceText");
        var highlight = (Button)assistant.FindName("UseHighlight");
        Assert(source.Text == vm.ContextText, "rendered source text matches the draft");
        source.Select(2, 7);
        Assert(highlight.IsEnabled, "highlight action enabled by selection");
        highlight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(vm.ContextText == "meeting", "use only the highlighted source");
        Wait(vm.RunAsync("SaveAssistantStyle"));
        Assert(vm.Data.AssistantStyle == "Friendly", "explicit style save");
        Wait(vm.RunAsync("ClearAssistant"));
        Assert(vm.Prompt == "" && vm.ContextText == "", "clear instruction and source");
        var prior = vm.Data.History.Count;
        Wait(vm.RunAsync("Record")); Wait(vm.RunAsync("Record"));
        Assert(vm.Prompt.Contains("Mira") && vm.Data.History.Count == prior, "private assistant input");
        Assert(!vm.Run.CanExecute("Authorise"), "no approval before draft");
        Wait(vm.RunAsync("Suggest")); Wait(vm.RunAsync("SendPrompt"));
        Assert(vm.Run.CanExecute("Authorise"), "draft available");
        Render("assistant-review");
        var original = vm.Data.Conversation;
        Wait(vm.RunAsync("UseResult"));
        Assert(vm.Prompt == "" && vm.ContextText == original && !vm.CanApprove, "chain a result with no pending action");
        Wait(vm.RunAsync("Explain")); Wait(vm.RunAsync("SendPrompt"));
        vm.Prompt = "Changed instruction";
        Assert(!vm.Run.CanExecute("Authorise"), "editing invalidates the approval");
        Wait(vm.RunAsync("SendPrompt"));
        prompts.OnConfirm = () => Wait(host.RunAsync(new(Request.SendPrompt, "new draft"), CancellationToken.None));
        Wait(vm.RunAsync("Authorise"));
        Assert(vm.Run.CanExecute("Authorise") && vm.Message.Contains("changed"), "stale approval rejected");
        prompts.OnConfirm = null;
        Wait(vm.RunAsync("Authorise")); Assert(!vm.Run.CanExecute("Authorise"), "approval consumed");
        vm.Navigate("Routines");
        Wait(vm.RunAsync("ExampleRoutine"));
        Assert(vm.Trigger == "Work mode" && vm.Sequence.Count == 2 && !vm.HasRoutines && !vm.Run.CanExecute("ExampleRoutine"),
            "starter routine never runs or replaces a draft");
        Wait(vm.RunAsync("NewRoutine"));
        vm.Trigger = "Read back"; vm.ActionChoice = vm.Data.Steps[0];
        vm.StepParameter = "Concise"; Wait(vm.RunAsync("AddStep"));
        vm.ActionChoice = "Open Calculator"; Wait(vm.RunAsync("AddStep"));
        Assert(vm.Sequence.Count == 2 && vm.StepParameter == "", "routine builder parameter reset");
        Render("routine-builder"); Render("routine-compact", 760, 560);
        Wait(vm.RunAsync("SaveRoutine"));
        Assert(vm.Sequence.Count == 0 && vm.Trigger == "" && vm.RoutineChoice != null, "saved routine selected");
        Assert(vm.Data.Routines.Single().Contains("Concise"), "routine parameter");
        vm.RoutineChoice = vm.Data.Routines.Single();
        var testRun = vm.RunAsync("TestRoutine"); Wait(vm.RunAsync("CancelTask")); Wait(testRun);
        Assert(vm.Data.TaskPercent == null && !vm.Busy, "cancel routine");
        Wait(vm.RunAsync("TestRoutine"));
        Assert(vm.HasDryRun && vm.Data.PendingApprovalId == null, "routine dry run has no approval");
        Render("routine-test");
        Wait(vm.RunAsync("ReviewRoutine"));
        Assert(vm.Title == "Assistant" && vm.Prompt.StartsWith("Run Read back") && vm.CanApprove, "review saved routine");
        Wait(vm.RunAsync("ClearAssistant"));
        vm.Navigate("Routines");
        Wait(vm.RunAsync("RemoveRoutine"));
        Assert(vm.Data.Routines.Count == 0, "removed routine");
        Wait(vm.RunAsync("ClearActivity"));
        Assert(!vm.HasRunLog, "clear activity");
        vm.Navigate("Setup");
        vm.Options.Style = "Light"; Wait(vm.RunAsync("Revert"));
        Assert(vm.Options.Style == "Dark", "discard draft");
        for (int i = 0; i < 9; i++)
        {
            Assert(vm.Step == i, "setup order " + i); Render("setup-" + i);
            if (i == 7)
            {
                Wait(vm.RunAsync("Record")); Wait(vm.RunAsync("Record"));
                Assert(vm.SampleText != "" && vm.Data.History.Count == prior, "isolated setup sample");
            }
            if (i == 4) { vm.Options.Model = vm.ModelNames.Last(); }
            if (i == 5)
            {
                Assert(vm.Options.Model == vm.ModelNames.Last(), "model choice retained");
                Wait(vm.RunAsync("Next")); Assert(vm.Step == 5, "block missing model");
                Wait(vm.RunAsync("Download"));
                Assert(vm.Installed.Count() == 2, "download simulation");
            }
            Wait(vm.RunAsync("Next"));
        }
        Assert(vm.Title == "Home", "setup complete");
        Wait(vm.RunAsync("Record")); Assert(vm.Live.Recording, "record " + vm.Message + " " + vm.Live.Phase);
        Wait(vm.RunAsync("Record")); Assert(vm.Live.Phase == Phase.Completed, "stop");
        Wait(vm.RunAsync("Record")); Wait(vm.RunAsync("Abort")); Assert(vm.Live.Phase == Phase.Cancelled, "cancel");
        var asyncTask = vm.RunAsync("Download"); Wait(vm.RunAsync("Abort")); Wait(asyncTask); Assert(!vm.Busy, "cancel download");
        Wait(vm.RunAsync("ClearHistory")); Assert(!vm.Recent.Any(), "clear");
        Assert(vm.SampleText == "", "no external text on setup screen");
        host.Publish(new(Phase.AwaitingConfirmation, Text: "first"));
        prompts.OnConfirm = () => host.Publish(new(Phase.AwaitingConfirmation, Text: "second"));
        Wait(vm.RunAsync("Confirm")); Assert(vm.Live.NeedsReview && vm.Message.Contains("changed"), "stale transcript blocked");
        prompts.OnConfirm = null; Wait(vm.RunAsync("Confirm"));
        Assert(vm.Live.Phase == Phase.Completed, "fresh transcript approval");
        var overlay = new ListeningWindow(vm) { Opacity = 0 };
        Assert(!overlay.ShowActivated && !overlay.Focusable, "non-activating flags");
        var handle = new System.Windows.Interop.WindowInteropHelper(overlay).EnsureHandle();
        Assert((GetStyle(handle, -20).ToInt64() & 0x08000000) != 0, "WS_EX_NOACTIVATE");
        host.Publish(new(Phase.Listening));
        a.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert(overlay.IsVisible && !overlay.IsActive, "overlay visible without activation");
        if (args.Length > 0)
        {
            var content = (FrameworkElement)overlay.Content;
            var preview = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            preview.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(preview));
            using var file = File.Create(Path.Combine(args[0], "overlay.png")); encoder.Save(file);
        }
        host.Publish(new(Phase.MicrophoneUnavailable, Notice: "Missing input"));
        Assert(!overlay.IsActive, "unavailable overlay stays inactive");
        host.Publish(new(Phase.Idle));
        Assert(!overlay.IsVisible, "idle hides overlay");
        overlay.Close();
        foreach (var phase in Enum.GetValues<Phase>()) { host.Publish(new(phase)); Assert(vm.Live.Phase == phase, "phase " + phase); }
        Assert(TrayMenu.Create(vm, () => { }, () => { }).Items.Count == 8, "tray");
        PresentationTraceSources.DataBindingSource.Flush();
        if (errors.ToString().Length > 0) throw new Exception(errors.ToString()[..Math.Min(2000, errors.ToString().Length)]);
        window.RootVisual = null;
        Console.WriteLine($"{checks} checks passed. Offscreen preview only."); a.Shutdown();
    }
}
