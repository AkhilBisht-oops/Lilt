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
        // Keep a cleanup boundary outside the async WPF event. An interrupted
        // constructor or dispatcher shutdown must not leave a SQLite handle open.
        var stores = new List<LocalStore>();
        LocalStore OpenTestStore()
        {
            var store = new LocalStore(folder);
            stores.Add(store);
            return store;
        }
        try
        {
            var effects = new ActionRecorder();
            var dialogs = new LocalImport(model);
            using var host = new Host(OpenTestStore(), models, device, new WindowsSpeech(), device, ui,
                new TestWriter(), effects, new FakeWindows()) { Shortcut = shortcut };
            using var vm = new Shell(host, dialogs);
            vm.Navigate("Setup");
            var window = new DesktopWindow(vm) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            Exception? error = null;
            bool started = false;
            window.ContentRendered += async (_, _) =>
            {
                // WPF can raise this again after swapping the tested view.
                if (started) return;
                started = true;
                try
                {
                    await host.InitializeAsync(default);
                    var review = new NotePreview("Dark", new NoteDraft(Guid.NewGuid(), "आज", "आज।", "", null),
                        (_, choice, _) => { Check(choice == NoteDecision.Discard, "close discards preview"); return ""; })
                        { Opacity = 0, ShowInTaskbar = false };
                    review.Show();
                    Check(!review.ShowActivated && review.FindName("PasteButton") is System.Windows.Controls.Button { IsEnabled: false },
                        "preview never steals the field and disables missing paste target");
                    review.Close();
                    var library = new NotePreview("Light", [new SavedNote(Guid.NewGuid(), DateTimeOffset.Now, "नोट")], "Test")
                        { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
                    library.Show();
                    Check(library.FindName("Library") is System.Windows.Controls.ListBox { Items.Count: 1 }, "recent notes view");
                    library.Close();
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
                    var recorder = new ActionRecorder();
                    var writer = new TestWriter();
                    using var second = new Host(OpenTestStore(), models, scripted, scripted, scripted, ui,
                        writer, recorder, new FakeWindows(), mockCalculator);
                    await second.InitializeAsync(default);
                    using var assistant = new Shell(second, new LocalImport(model));
                    assistant.Navigate("Assistant");
                    async Task Say(string words, bool pause = false)
                    {
                        scripted.Pending = new();
                        scripted.Pending.SetResult(words);
                        if (pause) await SpeakOnce(assistant, scripted);
                        else { await assistant.RunAsync("Talk"); await assistant.RunAsync("Record"); }
                    }
                    await Say(CalculatorPrompt, pause: true);
                    Check(mockCalculator.Completed.Single().Answer == 30000 && writer.Last == null &&
                        !assistant.CanApprove && assistant.Data.TaskInfo.Contains("30,000"), "one tap runs a calculation");
                    var replay = await second.RunAsync(new(Request.SubmitSpeech, assistant.AssistantDraft), default);
                    Check(replay.Contains("Check what I heard") && mockCalculator.Completed.Count == 1, "recordings cannot be replayed");
                    await Say("What is five times one hundred times sixty?");
                    Check(assistant.Data.Conversation.Contains("30,000") && mockCalculator.Completed.Count == 1 &&
                        writer.Last == null && !assistant.CanApprove, "math question uses no applications");
                    foreach (var question in new[] { "What is photosynthesis?", "How do I open Calculator?",
                        "Explain what open Notepad means.", "What happens if I say open Paint?",
                        "कैलकुलेटर कैसे खोलें?", "Calculator kya hai?", "Do not open Calculator." })
                    {
                        await Say(question);
                        Check(writer.Last?.Instruction == question && assistant.Data.Conversation == writer.Result &&
                            !assistant.CanApprove && recorder.Done.Count == 0 && mockCalculator.Completed.Count == 1,
                            "question, negation or model reply cannot execute " + question);
                    }
                    await Say("Open the calculator.");
                    Check(recorder.Done.Single().Effect == AssistantEffect.Calculator && !assistant.CanApprove, "direct app launch");
                    await Say("Run.");
                    Check(recorder.Done.Count == 1 && mockCalculator.Completed.Count == 1, "no follow-up or stale command");
                    writer.Last = null;
                    await Say(RepeatedCalculator, pause: true);
                    Check(mockCalculator.Completed.Count == 2 && mockCalculator.Completed.Last() == new Calculation(LongProduct, 383980746240m)
                        && writer.Last == null && !assistant.CanApprove, "repeated calculator after a filler runs the whole product");
                    await Say(ShowNumber, pause: true);
                    Check(mockCalculator.Completed.Count == 3 && mockCalculator.Completed.Last() == new Calculation("30000", 30000m)
                        && writer.Last == null && !assistant.CanApprove, "display words as a single number without approval");
                    await Say("अ: open the calculator and display five thousand then delete it.");
                    Check(mockCalculator.Completed.Count == 3 && recorder.Done.Count == 1 && writer.Last == null &&
                        assistant.Data.TaskInfo != "" && assistant.Message == "", "one error card, no partial launch or writer");
                    await Say("Um, how do I display thirty thousand in Calculator?");
                    Check(writer.Last != null && mockCalculator.Completed.Count == 3, "a display question cannot launch Calculator");
                    await Say("Open Notepad then open Paint.");
                    Check(recorder.Done.Count == 3 && recorder.Done.Last().Effect == AssistantEffect.Paint, "direct multi-app command");
                    scripted.ReviewSpeech = true;
                    await Say("Open Notepad.");
                    scripted.ReviewSpeech = false;
                    Check(recorder.Done.Count == 3 && !assistant.CanApprove, "uncertain result cannot act");
                    await Say("Save note call Mira.");
                    Check(recorder.Done.Count == 3 && assistant.CanApprove, "file writing still requires review");
                    await Say("Open Paint and then save a note.");
                    Check(recorder.Done.Count == 3, "never execute part of an incomplete plan");
                    await Say("Open Calculator then delete everything.");
                    Check(recorder.Done.Count == 3, "unsupported command cannot execute a prefix");
                    await assistant.RunAsync("Talk");
                    await assistant.RunAsync("Talk");
                    Check(!assistant.RecordingInstruction && recorder.Done.Count == 3, "second tap cancels capture");
                    assistant.Prompt = "Open Settings";
                    await assistant.RunAsync("Ask");
                    Check(recorder.Done.Last().Effect == AssistantEffect.Settings && !assistant.CanApprove, "typed command matches voice");
                    await Say("Calculator kholo.");
                    Check(recorder.Done.Count == 5 && recorder.Done.Last().Effect == AssistantEffect.Calculator, "Hinglish launch");
                    writer.Last = null;
                    await Say("Uh, please open the notebook.", pause: true);
                    Check(recorder.Done.Count == 6 && recorder.Done.Last().Effect == AssistantEffect.Notepad &&
                        writer.Last == null && !assistant.CanApprove, "everyday notebook launch");
                    await Say("नोट बुक खोलो और फिर पेंट खोलो।");
                    Check(recorder.Done.Count == 8 && recorder.Done[^2].Effect == AssistantEffect.Notepad &&
                        recorder.Done.Last().Effect == AssistantEffect.Paint, "Hindi app list");
                    await Say("Open notebook and Visual Studio Code then open Chrome.");
                    Check(recorder.Done.Count == 11 && recorder.Done[^3].Effect == AssistantEffect.Notepad &&
                        recorder.Done[^2].Text == "Open VS Code" && recorder.Done.Last().Text == "Open Chrome",
                        "desktop apps launch in order");
                    await Say("Open a new note book and write Buy milk then open Paint.", pause: true);
                    Check(recorder.Drafts.Single() == "Buy milk then open Paint." && recorder.Done.Count == 11 &&
                        writer.Last == null && !assistant.CanApprove, "a literal draft cannot trigger another app");
                    await Say("Notebook kholo aur likho chai aur paani.");
                    Check(recorder.Drafts.Last() == "chai aur paani.", "Hinglish literal note");
                    await Say("Open notebook, paint and settings.");
                    Check(recorder.Done.Count == 14 && recorder.Done.Last().Effect == AssistantEffect.Settings,
                        "comma-separated apps");
                    await Say("Open notebook then open unknown thing.");
                    Check(recorder.Done.Count == 14 && assistant.Data.TaskInfo.Contains("unknown thing") &&
                        !assistant.CanApprove && writer.Last == null, "unsupported app names are explained without partial execution");
                    await Say("Open notebook then open cmd.exe.");
                    Check(recorder.Done.Count == 14 && !assistant.CanApprove, "no executable target from speech");
                    await Say("How do I open notebook and write a message?");
                    Check(writer.Last != null && recorder.Done.Count == 14 && recorder.Drafts.Count == 2,
                        "notebook question never launches, saves or types");
                    await Say("Do not open notebook.");
                    Check(recorder.Done.Count == 14, "negative request cannot open an app");
                    await Say("Write in the notebook: testing a new draft.");
                    Check(recorder.Drafts.Last() == "testing a new draft.", "write in notebook with article");
                    await Say("Notebook aur paint kholo.");
                    Check(recorder.Done.Count == 16 && recorder.Done[^2].Effect == AssistantEffect.Notepad &&
                        recorder.Done.Last().Effect == AssistantEffect.Paint, "one Hinglish launch verb applies to the list");
                    await Say("Open MS Word and Excel and Power Point.");
                    Check(recorder.Done.Count == 19 && recorder.Done[^3].Text == "Open Word" &&
                        recorder.Done[^2].Text == "Open Excel" && recorder.Done[^1].Text == "Open PowerPoint", "Office application names");
                    await Say("Open notebook and then open file explorer.");
                    Check(recorder.Done.Count == 21 && recorder.Done.Last().Effect == AssistantEffect.Explorer, "file explorer sequence");
                    recorder.Done.Clear();
                    writer.Last = null;
                    await Say("Open Chrome and search LinkedIn dashboard.", pause: true);
                    Check(recorder.Done.Count == 1 && recorder.Done[0].Text == "https://www.linkedin.com/feed/" &&
                        writer.Last == null && !assistant.CanApprove, "dashboard is navigation, never a person search");
                    recorder.Done.Clear();
                    await Say("Open Chrome search LinkedIn profile and search आशा वर्मा।", pause: true);
                    Check(recorder.Done.Count == 1 && recorder.Done[0].Effect == AssistantEffect.WebSearch &&
                        recorder.Done[0].Text == "https://www.linkedin.com/search/results/people/?keywords=" + Uri.EscapeDataString("आशा वर्मा") &&
                        writer.Last == null && !assistant.CanApprove, "mixed-script LinkedIn request, one browser action");
                    await Say("Now search there for Priya Singh.");
                    Check(recorder.Done.Count == 2 && recorder.Done[1].Text.EndsWith("people/?keywords=Priya%20Singh"),
                        "voice follow-up keeps the site");
                    recorder.Done.Clear();
                    await Say(ChromeSearch, pause: true);
                    Check(recorder.Done.Single().Effect == AssistantEffect.WebSearch &&
                        recorder.Done[0].Text == "https://www.google.com/search?q=ChatGPT" &&
                        !assistant.CanApprove && writer.Last == null, "one tap opens the exact search without a blank tab");
                    assistant.Prompt = "Open Chrome and search for tea and coffee and open Paint and Notepad";
                    await assistant.RunAsync("Ask");
                    Check(recorder.Done.Count == 4 && recorder.Done[1].Text.EndsWith("tea%20and%20coffee") &&
                        recorder.Done[2].Effect == AssistantEffect.Paint && recorder.Done[3].Effect == AssistantEffect.Notepad,
                        "typed search and two other apps");
                    await Say("Open Chrome and search for weather then open a missing application.");
                    Check(recorder.Done.Count == 4 && !assistant.CanApprove, "no search if the final action is invalid");
                    scripted.ReviewSpeech = true;
                    await Say(ChromeSearch);
                    scripted.ReviewSpeech = false;
                    Check(recorder.Done.Count == 4 && !assistant.CanApprove, "uncertain recording cannot send a search");
                    await Say("How do I open Chrome and search for weather?");
                    Check(recorder.Done.Count == 4 && writer.Last != null, "questions do not send queries");
                    writer.Last = null;
                    await Say(EditorRequest, pause: true);
                    Check(recorder.Done.Count == 5 && recorder.Done.Last().Text == "Open Lilt workspace in Antigravity IDE" &&
                        writer.Last == null && !assistant.CanApprove, "voice project command targets the IDE exactly once");
                    assistant.Prompt = LitRequest;
                    await assistant.RunAsync("Ask");
                    Check(recorder.Done.Count == 6 && recorder.Done.Last().Text == "Open Lilt workspace in Antigravity IDE" &&
                        !assistant.CanApprove, "typed lit project opens the same workspace");
                    scripted.ReviewSpeech = true;
                    await Say(EditorRequest);
                    scripted.ReviewSpeech = false;
                    Check(recorder.Done.Count == 6 && !assistant.CanApprove, "uncertain voice cannot open the editor");
                    await Say("What is five times sixty?");
                    await Say("Put that in Notepad.");
                    Check(recorder.Drafts.Count == 4 && recorder.Drafts.Last().Contains("300") &&
                        recorder.Done.Count == 6, "voice follow-up uses the previous math answer");
                    writer.Result = "A draft for Mira.";
                    assistant.Prompt = "Draft a thank you message for Mira in Notepad";
                    await assistant.RunAsync("Ask");
                    Check(recorder.Drafts.Last() == writer.Result && !assistant.CanApprove, "direct typed draft");
                    writer.Result = "Thanks, Mira!";
                    assistant.Prompt = "Make it shorter.";
                    await assistant.RunAsync("Ask");
                    Check(writer.Last?.Source == "A draft for Mira." && assistant.Data.Conversation == writer.Result,
                        "editing the prompt preserves the answer for a typed follow-up");
                    var earlier = assistant.Data.Chat.Single(t => t.Reply == "A draft for Mira.");
                    Check(assistant.HasChat && assistant.Data.Chat.Count >= 3, "voice and typed session");
                    await assistant.RunAsync(earlier.RecallKey);
                    Check(assistant.Data.Conversation == earlier.Reply && recorder.Drafts.Count == 5 &&
                        recorder.Done.Count == 6, "revisit earlier draft without replay");
                    await assistant.RunAsync("ClearAssistant");
                    Check(!assistant.HasChat && assistant.Data.Chat.Count == 0, "clear conversation list");
                    await Say("Put that in Notepad.");
                    Check(recorder.Drafts.Count == 5 && assistant.Data.TaskInfo.Contains("no recent"), "clear erases follow-up memory");
                    await Say("Open Chrome and search GitHub for WPF then put the link in Notepad then open Pictures.", pause: true);
                    Check(recorder.Done.Count == 8 && recorder.Drafts.Count == 6 &&
                        recorder.Drafts.Last() == "https://github.com/search?q=WPF" && recorder.Done.Last().Text == "Open Pictures" &&
                        !assistant.CanApprove, "voice multi-step request delivers the actual search URL");
                    writer.Result = "Dear Google team, are there any openings?";
                    await Say("Open Chrome and open mail in a Chrome and write an email to google about job।", pause: true);
                    Check(assistant.CanApprove && assistant.Data.ApprovalLabel == "Open draft" &&
                        assistant.Data.Conversation.Contains("Gmail draft via Chrome") &&
                        assistant.Data.Conversation.Contains(writer.Result) && recorder.Done.Count == 8,
                        "spoken Gmail request prepares a browser draft without disclosing text before review");
                    await assistant.RunAsync("ClearAssistant");
                    await Say("open YouTube and play सौरभ जोशी।", pause: true);
                    Check(!assistant.CanApprove && recorder.Done.Count == 9 && recorder.Done.Last().Effect == AssistantEffect.Service &&
                        recorder.Done.Last().Text == "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString("सौरभ जोशी"),
                        "voice creator request becomes one YouTube player action");
                    await assistant.RunAsync("ClearAssistant");
                    recorder.BlankAvailable = false;
                    await Say("Open notebook and type a new message.");
                    Check(assistant.CanApprove && recorder.Done.Count == 9 && recorder.Drafts.Count == 6 &&
                        assistant.Data.TaskInfo.Contains("blank Notepad"), "no unverified editor or automatic save");
                    await assistant.RunAsync("Talk");
                    assistant.Navigate("Home");
                    Check(!assistant.Live.Active && recorder.Done.Count == 9, "leaving Assistant cancels capture");

                    var offlineVoice = new Fixture();
                    var offlineEffects = new ActionRecorder();
                    var localBrain = new OfflineFixtureBrain();
                    var api = new SimulatedGemini();
                    using var webHttp = new HttpClient(new WebFixture());
                    var jobFeed = new PublicBoardFixture();
                    using var jobHttp = new HttpClient(jobFeed);
                    using var third = new Host(OpenTestStore(), models, offlineVoice, offlineVoice, offlineVoice, ui,
                        new TestWriter { Installed = false }, offlineEffects, new FakeWindows(), new TestCalculator(), localBrain) { Cloud = new OnlineModel(api), Jobs = new InternshipSearch(jobHttp), Web = new PublicWeb(webHttp) };
                    await third.InitializeAsync(default);
                    var localDialogs = new LocalImport(model) { Approve = true };
                    using var local = new Shell(third, localDialogs);
                    local.Navigate("Assistant");
                    async Task DictateLocal(string words)
                    {
                        offlineVoice.Pending = new();
                        offlineVoice.Pending.SetResult(words);
                        await SpeakOnce(local, offlineVoice);
                    }
                    await DictateLocal("I need a short invitation for Friday.");
                    Check(local.Data.OfflineOnly && local.Data.CanDeliverReply && local.Data.Conversation == localBrain.Next,
                        "voice enters local writer");
                    localBrain.Next = "Please join us on Friday.";
                    await DictateLocal("Warmer, much shorter.");
                    Check(localBrain.Turns.Last().Last == "A fresh offline draft." && local.Data.CanDeliverReply,
                        "follow-up survives new microphone capture");
                    await local.RunAsync("DraftReply");
                    Check(offlineEffects.Drafts.Single() == localBrain.Next && offlineVoice.Inserted == 0,
                        "WPF hands off the reviewed reply");
                    await local.RunAsync("SaveReply");
                    Check(local.CanApprove && third.RecentNotes().Count == 0, "WPF requires the save button");
                    await local.RunAsync("Authorise");
                    Check(third.RecentNotes().Single().Text == localBrain.Next, "WPF confirms a single local save");
                    await local.RunAsync("ToggleWeb");
                    Check(!local.Data.OfflineOnly, "opt into web actions");
                    await local.RunAsync("ToggleWeb");
                    Check(local.Data.OfflineOnly && offlineEffects.Done.Count == 0, "return to offline mode");
                    api.Return("reply", "OK");
                    using var secret = FixtureKey();
                    await local.Dispatch(Request.ConnectOnline, secret);
                    Check(local.Data.OnlineConnected && local.Data.OfflineOnly && local.OnlineLabel.Contains("Gemini"),
                        "WPF starts a private online assistant session");
                    api.Plan(("calculate","12*13"), ("notepad",""), ("open","Documents"));
                    await DictateLocal("Use Calculator for 12 times 13, put that in Notepad then open Documents.");
                    Check(api.Inputs.Count == 2 && offlineEffects.Drafts.Last().Contains("156") &&
                        offlineEffects.Done.Single().Text == "Open Documents" && offlineVoice.Inserted == 0,
                        "voice submission uses the planner and the validated multi-app executor");
                    local.ContextText = "Only with approval";
                    local.Prompt = "Rewrite this in Hindi";
                    localDialogs.Approve = false;
                    await local.RunAsync("Ask");
                    Check(api.Inputs.Count == 2, "declining source sharing blocks submission");
                    localDialogs.Approve = true;
                    api.Return("reply", "केवल अनुमति से");
                    await local.RunAsync("Ask");
                    Check(api.Inputs.Count == 3 && local.Data.Conversation.Contains("अनुमति") &&
                        api.Inputs.Last().Contains("Only with approval"), "typed submission shares an explicitly approved source");
                    offlineVoice.Pending = new();
                    offlineVoice.Pending.SetResult("ordinary private words");
                    await third.OnShortcutAsync();
                    await third.OnShortcutAsync(release: true);
                    Check(api.Inputs.Count == 3 && offlineVoice.Inserted == 1 && local.Data.OnlineConnected,
                        "ordinary dictation still inserts privately while Assistant is connected");
                    local.ContextText = "";
                    var screen = new AssistantView { DataContext = local };
                    window.Content = screen;
                    local.ToolsExpanded = false;
                    offlineEffects.Done.Clear();
                    offlineEffects.Drafts.Clear();
                    await DictateLocal(InternshipPrompt);
                    Check(local.Data.IsInternshipSearch && local.CanApprove && jobFeed.Requests.IsEmpty &&
                        local.Data.ApprovalLabel.Contains("Notepad"), "spoken internship lookup asks once while web is off");
                    localDialogs.Approve = false;
                    await local.RunAsync("Authorise");
                    Check(jobFeed.Requests.IsEmpty && api.Inputs.Count == 3, "no contact before approval");
                    localDialogs.Approve = true;
                    await local.RunAsync("Authorise");
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var jobSources = (System.Windows.Controls.TextBlock)screen.FindName("EvidenceText");
                    Check(offlineEffects.Drafts.Single().Contains("Example Labs") && !local.ToolsExpanded &&
                        local.Data.InternshipSources && jobSources.Inlines.OfType<System.Windows.Documents.Hyperlink>().Count() == 2 &&
                        api.Inputs.Count == 3 && offlineEffects.Done.Count == 0, "voice to Notepad from real-shaped listings with no paste or Gemini");
                    await local.RunAsync("ToggleWeb");
                    await DictateLocal("Find AI internships in India and write a cover letter in Notepad");
                    Check(!local.CanApprove && offlineEffects.Drafts.Count == 2 && api.Inputs.Count == 3 &&
                        offlineVoice.Inserted == 1, "hands-free when web actions are enabled, dictation unchanged");
                    await local.RunAsync("ToggleWeb");
                    const string research = "research the latest AI fellowship opportunity in India then prepare a professional application letter in Notepad।";
                    offlineEffects.Done.Clear();
                    offlineEffects.Drafts.Clear();
                    await DictateLocal(research);
                    Check(api.Inputs.Count == 3 && local.CanApprove && local.Data.IsResearchQuery && local.Data.OfflineOnly &&
                        local.Data.Conversation == "latest AI fellowship opportunity in India", "voice lookup shows just the query while web is off");
                    localDialogs.Approve = false;
                    await local.RunAsync("Authorise");
                    Check(local.CanApprove && api.Inputs.Count == 3 && offlineEffects.Done.Count == 0, "declining one search leaves apps and network alone");
                    localDialogs.Approve = true;
                    localBrain.Next = WebAnswer;
                    await local.RunAsync("Authorise");
                    Check(api.Inputs.Count == 3 && !local.ToolsExpanded && local.Data.WebSources && local.Data.OfflineOnly &&
                        offlineEffects.Done.Count == 0 && offlineEffects.Drafts.Single() == WebAnswer,
                        "research request reads sites and drafts automatically even with Gemini connected");
                    offlineEffects.Drafts.Clear();
                    local.ContextText = "Public listing for the Data Science internship at Sample Co.";
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var useSource = (System.Windows.Controls.Button)screen.FindName("UseSource");
                    Check(useSource.Visibility == System.Windows.Visibility.Visible && useSource.CommandParameter as string == "Ask",
                        "visible source continuation uses the existing approval path");
                    localDialogs.Approve = false;
                    await local.RunAsync("Ask");
                    Check(api.Inputs.Count == 3, "declined listing stays on this PC");
                    localDialogs.Approve = true;
                    api.Write("Dear Sample Co., I am applying for the Data Science internship.");
                    await local.RunAsync("Ask");
                    Check(local.Data.CanDeliverReply && offlineEffects.Drafts.Count == 0 && api.Inputs.Count == 4,
                        "voice goal retained for a new source preview");
                    await local.RunAsync("DraftReply");
                    Check(offlineEffects.Drafts.Single().Contains("Sample Co.") && offlineEffects.Done.Count == 0 &&
                        offlineVoice.Inserted == 1, "explicit delivery of tailored draft without re-running the lookup or dictation");
                    local.ContextText = "";
                    await local.RunAsync("ToggleWeb");
                    Check(local.AgentMode.Contains("Gemini connected") && local.AgentMode.Contains("Web actions on"),
                        "connection and independent web status");
                    local.Prompt = "I need research on public transport in Delhi and a summary of the results";
                    api.Return("observe","",("request_sources","Delhi public transport"));
                    await local.RunAsync("Ask");
                    Check(local.CanApprove && local.Data.IsResearchQuery, "query visible before opening browser");
                    int queryCount = api.Inputs.Count;
                    await local.RunAsync("Authorise");
                    Check(local.Data.WebSources && api.Inputs.Count == queryCount && local.Data.Findings.Count == 2,
                        "approved planner query reads actual pages with no additional cloud request");
                    local.ContextText = "Metro service is available. https://example.org/report";
                    api.Return("reply", "Delhi has metro service.");
                    await local.RunAsync("Ask");
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var sourceText = (System.Windows.Controls.TextBlock)screen.FindName("EvidenceText");
                    Check(sourceText.Inlines.OfType<System.Windows.Documents.Hyperlink>().Count() == 1 &&
                        local.Data.Conversation.Contains("metro service"), "inline link from the attached source");
                    await local.RunAsync("DisconnectOnline");
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Check(!sourceText.Inlines.Any() && local.AgentMode.Contains("disconnected"), "cleared citations and visible local status");
                    Check(!local.Data.OnlineConnected && local.Data.OfflineOnly && api.ValidRequests, "WPF disconnects");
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
            foreach (var store in stores) store.Dispose();
            models.RemoveInstalled();
            // Windows can keep a sharing lock briefly after the last close.
            for (int retry = 0; ; retry++)
            {
                try { File.Delete(Path.Combine(folder, "voice.db")); break; }
                catch (IOException e) when (retry < 10 && (e.HResult & 0xffff) is 32 or 33)
                { Thread.Sleep(100); }
            }
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}
