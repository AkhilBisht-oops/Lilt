using System.Windows.Input;
using System.Windows.Threading;
using System.Collections.ObjectModel;
namespace DesktopUI;

public sealed class Shell : Observable, IDisposable
{
    readonly IPresentationHost host;
    readonly IDialogs dialogs;
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    CancellationTokenSource? operation;
    bool disposed;
    public Shell(IPresentationHost service, IDialogs prompts)
    {
        host = service; dialogs = prompts; Data = host.Current; Options = Data.Options with { }; Live = host.Activity;
        writingStyle = Data.AssistantStyle;
        if (Preview) contextText = Data.Context;
        actionChoice = Data.Steps.FirstOrDefault();
        host.DataChanged += Refresh; host.ActivityChanged += Receive;
        Run = new(p => _ = RunAsync(p?.ToString() ?? ""), Can);
        Go = new(p => Navigate(p?.ToString() ?? ""));
        Edit = new(p => EditEntry((Entry?)p));
        Delete = new(p => _ = Dispatch(Request.RemoveEntry, p));
        Copy = new(p => _ = Dispatch(Request.Copy, p));
        RemoveRecord = new(p => _ = Dispatch(Request.RemoveHistory, p));
        Pages = [new("Home", "\uE80F"), new("History", "\uE81C"), new("Dictionary", "\uE82D"), new("Snippets", "\uE8C8")];
        if (Data.Enabled.Contains(Request.SendPrompt)) Pages.Add(new("Assistant", "\uE77B"));
        if (Data.Enabled.Contains(Request.SaveRoutine)) Pages.Add(new("Routines", "\uE81E"));
        Pages.Add(new("Setup", "\uE73E")); Pages.Add(new("Settings", "\uE713"));
        selected = Pages[0];
    }
    public string Name => Product.Current.Name;
    public bool Preview => host.IsPreview;
    public string Subtitle => Preview ? "UI preview   /   Simulated data" : Data.Status;
    public string Initial => string.IsNullOrWhiteSpace(Data.User) ? "•" : Data.User[..1].ToUpperInvariant();
    public string Greeting => string.IsNullOrWhiteSpace(Data.User) ? "Welcome" : $"Hello, {Data.User}";
    public Snapshot Data { get; private set; }
    public Preferences Options { get; private set; }
    public Session Live { get; private set; }
    public Command Run { get; }
    public Command Go { get; }
    public Command Edit { get; }
    public Command Delete { get; }
    public Command Copy { get; }
    public Command RemoveRecord { get; }
    public IEnumerable<string> ModelNames => Data.Models.Where(m => m.Compatible).Select(m => m.Name);
    public ObservableCollection<Nav> Pages { get; }
    public List<string> Tabs { get; } = ["General", "Audio", "Dictation", "Models", "Privacy", "Account", "Updates", "About"];
    public string[] Positions => ["Top centre", "Bottom centre", "Bottom right"];
    public string[] Themes => ["System", "Light", "Dark"];
    public string[] Durations => ["1 day", "7 days", "30 days", "Until cleared"];
    public string[] WritingModes => ["Standard", "Intelligent", "Verbatim"];
    public string[] Profiles => ["Efficient", "Balanced", "Accuracy"];
    public const string AfterDelete = "After word deletion";
    public string[] Kinds => ["Word", "Phrase", "Replacement", AfterDelete];
    public string[] Dates => ["All dates", "Today", "Last 7 days", "Last 30 days"];
    public string[] Locales => ["English"];
    public IEnumerable<string> Apps => NoHistory ? ["All apps"] : new[] { "All apps" }.Concat(Data.History.Select(x => x.App).Distinct());
    public IEnumerable<string> Installed => Data.Models.Where(m => m.Installed && m.Compatible).Select(m => m.Name);
    public string RecordLabel => Live.Recording ? "Stop dictation" : Live.NeedsReview ? "Review text" : "Start dictation";
    public string RecordIcon => Live.Recording ? "\uE71A" : "\uE720";
    public string PauseLabel => Live.Paused ? "Resume" : "Pause";
    public string Status => Live.Paused ? "Paused" : Live.Label;
    public double Level => Math.Clamp(Live.Level * 100, 0, 100);
    public bool NoHistory => !Data.Options.History;
    public bool NoResults => !Results.Any();
    public bool EmptyEntries => !Entries.Any();
    public IEnumerable<Transcript> Results => NoHistory ? Enumerable.Empty<Transcript>() : Data.History.Where(t =>
        (App == "All apps" || t.App == App) && (Date == 0 || t.Time.Date >= DateTime.Today.AddDays(Date switch { 1 => 0, 2 => -6, _ => -29 })) &&
        (t.Text + " " + t.Original).Contains(Query, StringComparison.OrdinalIgnoreCase)).OrderByDescending(t => t.Time);
    public IEnumerable<Transcript> Recent => NoHistory ? [] : Data.History.OrderByDescending(t => t.Time).Take(3);
    public bool IsSnippet => Title == "Snippets";
    public IEnumerable<Entry> Entries => Data.Entries.Where(e => (e.Type == "Snippet") == IsSnippet && (e.Phrase + " " + e.Result).Contains(Query, StringComparison.OrdinalIgnoreCase));
    public string EntryPrompt => IsSnippet ? "Spoken shortcut" : "Word or spoken form";
    string query = "", app = "All apps", notification = "", setting = "General";
    int date, step;
    Nav selected;
    public Nav Selected
    {
        get => selected; set
        {
            if (value != null && Set(ref selected, value))
            {
                voiceTurn = null;
                spokenResult = null;
                if (RecordingInstruction) _ = Dispatch(Request.Cancel);
                Query = ""; App = "All apps"; Date = 0; Message = ""; Editing = false; Changed("");
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public string Title => Selected.Title;
    public string Setting { get => setting; set { if (!string.IsNullOrEmpty(value)) Set(ref setting, value); } }
    public string Query { get => query; set { if (Set(ref query, value ?? "")) Filters(); } }
    public string App { get => app; set { if (value != null && Set(ref app, value)) Filters(); } }
    public int Date { get => date; set { if (Set(ref date, value)) Filters(); } }
    public string Message { get => notification; private set => Set(ref notification, value); }
    public string[] Steps => ["Welcome", "Choose your language", "Microphone access", "Choose a microphone", "Choose a speech model", "Get the model", "Choose your shortcut", "Try voice typing", "Ready to finish"];
    public string StepName => Steps[step];
    public int Step => step;
    public string StepNumber => $"Step {step + 1} of {Steps.Length}";
    public string NextLabel => step == 8 ? "Finish setup" : "Continue";
    public double StepProgress => 100.0 * (step + 1) / Steps.Length;
    public bool Busy => operation != null;
    public string SampleText => Live.Target == CaptureTarget.SetupSample ? Live.Text : "";
    string prompt = "", contextText = "", writingStyle = "";
    public string Prompt
    {
        get => prompt;
        set { if (Set(ref prompt, value ?? "")) InputChanged(); }
    }
    public string ContextText
    {
        get => contextText;
        set
        {
            if (!Set(ref contextText, value ?? "")) return;
            if (contextText.Length > 0 && !Preview) ToolsExpanded = true;
            InputChanged();
        }
    }
    public string WritingStyle
    {
        get => writingStyle;
        set { if (Set(ref writingStyle, value ?? "")) InputChanged(); }
    }
    public bool HasPrompt => Prompt.Length != 0;
    public bool HasChat => Data.Chat.Count != 0;
    public bool HasInput => HasPrompt || ContextText.Length != 0 || HasTask || HasChat;
    public bool EditingRequest => RecordingInstruction || Generating;
    public string ToolsLabel => ContextText.Length > 0 && !ToolsExpanded && !Preview
        ? "Writing tools · Source attached" : "Writing tools";
    public string AssistantTitle => RecordingInstruction ? Live.Phase switch
    {
        Phase.Initialising => "Getting ready…",
        Phase.Processing => "Understanding…",
        _ => "Listening…"
    } : Generating ? Data.RunningPlan ? "Working…" : "Thinking…" : "How can I help?";
    public string AssistantHint => RecordingInstruction
        ? "Pause when you’re done. Tap again to cancel."
        : Generating ? Data.OnlineConnected && !Data.RunningPlan ? "Online assistant" : "Working on this PC" : Preview ? "Simulated input"
        : Data.OnlineConnected ? "Describe your goal, then pause. Dictation stays on this PC."
        : HasAnswer && !Data.IsPlan && !CanApprove ? "Try “Make it shorter” or “Show my first answer”."
        : HasChat ? "Ask a follow-up or open Conversation to revisit an earlier turn."
        : Data.OfflineOnly ? "Offline · Ask a question, write a draft or work across local apps."
        : Data.AgentAvailable ? "Local agent · Describe a goal or name the apps you want to use."
        : "Tap the microphone once, speak, then pause.";
    public string MicName => RecordingInstruction ? "Cancel listening" : "Talk to Lilt";
    bool toolsExpanded;
    public bool ToolsExpanded
    {
        get => toolsExpanded;
        set { if (Set(ref toolsExpanded, value)) Changed(nameof(ToolsLabel)); }
    }
    public bool InAssistantSession => Live.Target == CaptureTarget.AssistantPrompt && (Live.Active || Live.Notice.Length != 0);
    public bool RecordingInstruction => Live.Target == CaptureTarget.AssistantPrompt && Live.Active;
    public string AssistantNotice => Live.Active ? Live.Label : Live.Notice;
    public bool CanWrite => Preview || Data.WriterAvailable;
    public bool HasTask => HasAnswer || Generating || (!Preview && Data.TaskInfo.Length != 0);
    public bool HasRoutines => Data.Routines.Count > 0;
    public bool HasReminder => Data.ReminderId != "";
    public bool HasReminders => Data.Reminders.Count > 0;
    public bool HasRunLog => Data.RoutineLog != "";
    public bool HasDryRun => Data.DryRun != "";
    public string AgentMode => Data.OnlineConnected
        ? Data.OfflineOnly ? "Gemini connected  ·  Web actions off" : "Gemini connected  ·  Web actions on"
        : Data.AgentAvailable ? "Local assistant  ·  Gemini disconnected" : "Local commands  ·  Gemini disconnected";
    public bool CanConfigureOnline => !Preview && Data.Enabled.Contains(Request.ConnectOnline);
    public string OnlineLabel => Data.OnlineConnected ? "Online · Gemini connected" : "Connect Gemini";
    public string WebActionLabel => Data.OfflineOnly ? "Web actions off" : "Web actions on";
    public string WebActionHint => Data.OfflineOnly
        ? "Enable automatic public internship lookups, reviewed browser searches and media actions for this session."
        : "Disable online services and browser launches. Resets when Lilt exits.";
    public bool CanReuse => HasAnswer && !Data.IsPlan && !Generating && Data.Conversation.Length <= 6000;
    public bool HasPlanText => Data.PlanText != "";
    public bool CanUndoWindow => Data.UndoLabel != "";
    public bool HasAnswer => Data.Conversation.Length > 0;
    public bool CanDismiss => HasTask && !Generating;
    public bool CanApprove => Data.PendingApprovalId != null && !Generating;
    public bool WritingOnly => !Data.RunningPlan;
    public bool Generating => Data.TaskPercent != null && (!Preview || Title == "Assistant");
    public string WriterLabel => Preview ? "Simulated response" : Data.OnlineConnected ?
        "Share only public source text. You’ll be asked before it goes to Gemini." : Data.WriterAvailable ? "Qwen3  ·  On this PC" : "Local commands only";
    public AssistantInput AssistantDraft => new(Prompt, ContextText, WritingStyle);
    void InputChanged()
    {
        Changed(nameof(HasPrompt)); Changed(nameof(HasInput)); Changed(nameof(ToolsLabel));
        if (Data.PendingApprovalId != null || (!Preview && HasTask))
            _ = Dispatch(Request.CancelTask, "editing");
        CommandManager.InvalidateRequerySuggested();
    }
    void ClearAssistantFields()
    {
        prompt = contextText = "";
        ToolsExpanded = false;
        Changed(nameof(HasPrompt)); Changed(nameof(HasInput)); Changed(nameof(ToolsLabel));
        Changed(nameof(Prompt));
        Changed(nameof(ContextText));
    }
    string trigger = "", stepParameter = "";
    string? actionChoice, routineChoice;
    public ReminderItem? SelectedReminder { get; set; }
    public string Trigger { get => trigger; set => Set(ref trigger, value ?? ""); }
    public string StepParameter { get => stepParameter; set => Set(ref stepParameter, value ?? ""); }
    public ObservableCollection<StepDraft> Sequence { get; } = [];
    public string? ActionChoice
    {
        get => actionChoice;
        set
        {
            if (!Set(ref actionChoice, value)) return;
            StepParameter = "";
            Changed(nameof(ParameterHint)); Changed(nameof(HasParameter));
        }
    }
    public string? RoutineChoice
    {
        get => routineChoice;
        set { if (Set(ref routineChoice, value)) CommandManager.InvalidateRequerySuggested(); }
    }
    public bool HasParameter => Preview || ActionChoice is "Calculate" or "Wait" or "Save note" or "Set reminder" or "Maximize" or "Minimize" or "Restore" or "Open website";
    public string ParameterHint => ActionChoice switch
    {
        "Calculate" => "Enter a calculation such as 5 × 100 × 60. Lilt uses a new Calculator window.",
        "Wait" => "Enter a delay in seconds, from 1 to 30.",
        "Set reminder" => "Enter minutes and a message, such as “15 Take a break”. Keep Lilt running for alerts.",
        "Maximize" or "Minimize" or "Restore" => "Type Notepad, Paint or Calculator. Only one matching window can be controlled.",
        "Open new note in Notepad" => "Add this directly after Save note. Lilt opens only the new file it just made.",
        "Save note" => "Enter a fixed note, or leave blank to save the source or generated draft.",
        "Open website" => "Use a public HTTPS address without a query or sign-in details. Opens in your default browser.",
        "Draft email" or "Explain text" or "Shorten text" => "Add this first. Provide source text in Assistant when running. Review the draft before any actions.",
        "Copy source" => "Replace the clipboard with the reviewed source or generated draft.",
        _ => Preview ? "Optional step parameter" : "Launch this built-in application without arguments."
    };

    bool editing;
    public bool Editing { get => editing; set => Set(ref editing, value); }
    public string Phrase { get; set; } = "";
    public string Result { get; set; } = "";
    public string Kind { get; set; } = "Word";
    public string Language { get; set; } = "English";
    public bool Enabled { get; set; } = true;
    string? id;
    void EditEntry(Entry? e)
    {
        id = e?.Id; Phrase = e?.Phrase ?? ""; Result = e?.Result ?? ""; Kind = IsSnippet ? "Snippet" : e?.Type ?? "Word";
        Language = e?.Language ?? Options.Language; Enabled = e?.Enabled ?? true; Editing = true; Message = ""; Changed("");
    }
    public void Teach(Transcript row, string selectedText)
    {
        if (NoHistory || !Data.History.Contains(row) || !Data.Enabled.Contains(Request.AddEntry)) return;
        string phrase = selectedText.Trim();
        if (phrase.Length is < 1 or > 160 || phrase.Any(char.IsControl) ||
            !row.Original.Contains(phrase, StringComparison.Ordinal))
        {
            Message = "Select up to 160 characters on one line of the original speech.";
            return;
        }
        string language = string.IsNullOrEmpty(row.Language) ? Data.Options.Language : row.Language;
        if (language == "Hinglish (Roman)") language = "Hinglish";
        if (!Data.Languages.Contains(language)) language = Data.Options.Language;
        var existing = Data.Entries.FirstOrDefault(e => e.Type != AfterDelete && e.Language == language &&
            e.Phrase.Equals(phrase, StringComparison.OrdinalIgnoreCase));
        if (existing?.Type == "Snippet")
        {
            Message = "This phrase is already a shortcut. Edit it in Snippets.";
            return;
        }
        Navigate("Dictionary");
        EditEntry(existing ?? new Entry("", "Replacement", phrase, "", language, true));
        Message = "Check the spoken form, enter the spelling you want and save. This change applies to future dictations.";
    }
    public void Navigate(string name)
    {
        if (Tabs.Contains(name)) { Setting = name; name = "Settings"; }
        Selected = Pages.FirstOrDefault(x => x.Title == name) ?? Selected;
    }
    void Filters() { Changed(nameof(Entries)); Changed(nameof(Results)); Changed(nameof(NoResults)); Changed(nameof(EmptyEntries)); }
    void Post(Action callback) { if (disposed) return; if (ui.CheckAccess()) callback(); else ui.InvokeAsync(() => { if (!disposed) callback(); }); }
    void Refresh() => Post(() =>
    {
        var updated = host.Current;
        // Preserve unsaved form values across unrelated statistics and history events.
        if (updated.Options != Data.Options) Options = updated.Options with { };
        if (updated.AssistantStyle != Data.AssistantStyle) writingStyle = updated.AssistantStyle;
        Data = updated;
        if (!Apps.Contains(App)) App = "All apps";
        if (NoHistory && Title == "History") Query = "";
        Changed(""); CommandManager.InvalidateRequerySuggested();
    });
    // A tap is one request. A manual finish and a silence event can both
    // return through this method. Only the original page and input can submit.
    AssistantInput? voiceTurn;
    Session? spokenResult;
    async Task FinishTurnAsync()
    {
        if (Busy || spokenResult == null) return;
        var spoken = spokenResult;
        var turn = voiceTurn;
        spokenResult = null;
        voiceTurn = null;
        if (disposed || turn == null || Title != "Assistant" || Live != spoken ||
            turn != AssistantDraft) return;
        Prompt = spoken.Text.Trim();
        if (spoken.Notice.Length != 0)
        {
            Message = "I’m unsure what I heard. Check the text before sending.";
            return;
        }
        await Dispatch(Request.SubmitSpeech, AssistantDraft);
    }

    void Receive(Session value) => Post(() =>
    {
        var previous = Live; Live = value; Changed(nameof(Live)); Changed(nameof(Level));
        if (value.Target != previous.Target || value.Text != previous.Text) Changed(nameof(SampleText));
        if (value.Target == CaptureTarget.AssistantPrompt && value.Phase == Phase.Completed && previous.Phase != Phase.Completed)
        {
            if (Preview || !Data.Enabled.Contains(Request.SubmitSpeech))
                Prompt = (Prompt + " " + value.Text).Trim();
            else if (voiceTurn != null)
            {
                spokenResult = value;
                // Silence detection can finish a take without a Stop button click.
                if (!Busy) ui.InvokeAsync(FinishTurnAsync);
            }
        }
        if (previous.Phase != Live.Phase || previous.Paused != Live.Paused)
        {
            Changed(nameof(InAssistantSession)); Changed(nameof(RecordingInstruction)); Changed(nameof(AssistantNotice));
            Changed(nameof(Status)); Changed(nameof(RecordLabel)); Changed(nameof(AssistantTitle)); Changed(nameof(AssistantHint)); Changed(nameof(MicName)); Changed(nameof(EditingRequest)); Changed(nameof(RecordIcon)); Changed(nameof(PauseLabel)); CommandManager.InvalidateRequerySuggested();
        }
    });
    bool Can(object? p)
    {
        var key = p?.ToString();
        if (key?.StartsWith("RecallTurn:", StringComparison.Ordinal) == true)
            return !Busy && !Live.Active && !Live.NeedsReview && !CanApprove && Data.Enabled.Contains(Request.RecallTurn);
        if (key == "Talk") return Title == "Assistant" && (RecordingInstruction || Can("Record"));
        if (key == "Ask") return HasPrompt && Can("SendPrompt");
        if (key == "Abort") return Busy || Live.Active || Live.NeedsReview;
        if (key == "Back") return step > 0 && !Busy && !Live.Active;
        if (key == "CancelTask") return Data.Enabled.Contains(Request.CancelTask) && (Data.TaskPercent != null || (!Busy && (HasTask || Data.PendingApprovalId != null)));
        if (key == "ClearAssistant") return !Data.RunningPlan && (!Busy || Generating) && !Live.Active && !Live.NeedsReview;
        if (key == "SendPrompt") return !Busy && !Live.Active && !Live.NeedsReview && Data.Enabled.Contains(Request.SendPrompt);
        if (key == "UseResult") return CanReuse && !Busy && !Live.Active && !Live.NeedsReview;
        if (key == "OpenGeminiKeys") return CanConfigureOnline && !Busy && !Live.Active &&
            !Live.NeedsReview && !Data.OnlineConnected && Data.Enabled.Contains(Request.OpenGeminiKeys);
        if (key == "DisconnectOnline") return Data.OnlineConnected && !Busy && !Live.Active && !Live.NeedsReview;
        if (key is "DraftReply" or "SaveReply" or "ToggleWeb")
            return !Busy && !Live.Active && !Live.NeedsReview &&
                (key == "ToggleWeb" ? Data.AgentAvailable : Data.CanDeliverReply) && Data.Enabled.Contains(Enum.Parse<Request>(key));
        if (key == "SaveAssistantStyle") return !Busy && !Live.Active && !Live.NeedsReview && Data.Enabled.Contains(Request.SaveAssistantStyle);
        if (Busy) return false;
        if (key == "ExampleRoutine") return !Live.Active && Sequence.Count == 0 && string.IsNullOrWhiteSpace(Trigger);
        if (key is "ReviewRoutine" or "RemoveRoutine" or "TestRoutine")
            return RoutineChoice != null && !Live.Active && !Live.NeedsReview && (key != "RemoveRoutine" || Data.Enabled.Contains(Request.RemoveRoutine));
        if (key == "Undo") return CanUndoWindow && !Live.Active && !Live.NeedsReview;
        if (key is "SaveRoutine" or "TestDraft" or "AddStep" or "RemoveStep" or "NewRoutine" or "DismissReminder" or "RemoveReminder")
            return !Live.Active && !Live.NeedsReview;
        if (key == "Authorise") return CanApprove && !Live.Active && !Live.NeedsReview && Data.Enabled.Contains(Request.Authorise);
        if (key == "Confirm") return Live.NeedsReview && Data.Enabled.Contains(Request.Confirm);
        if (key == "Record" && Title == "Assistant" && (Live.NeedsReview || Live.Recording && Live.Target != CaptureTarget.AssistantPrompt)) return false;
        if (key == "Record") return !Live.Paused && (!Live.Active || Live.Recording) && Data.Enabled.Contains(Live.Recording ? Request.Stop : Live.NeedsReview ? Request.Review : Request.Start);
        if (key == "Next") return !Live.Active && !Live.NeedsReview;
        if (key == "TestInput" || key == "Download" || key == "ImportModel" || key == "Update")
            return !Live.Active && !Live.NeedsReview && Data.Enabled.Contains(Enum.Parse<Request>(key));
        if (key == "ExportHistory") return !NoResults && Data.Enabled.Contains(Request.ExportHistory);
        if (key == "ClearHistory") return Data.History.Count > 0 && Data.Enabled.Contains(Request.ClearHistory);
        return !Enum.TryParse<Request>(key, out var r) || Data.Enabled.Contains(r);
    }
    public async Task RunAsync(string key)
    {
        if (!Can(key)) return;
        if (key.StartsWith("RecallTurn:", StringComparison.Ordinal) && int.TryParse(key[11..], out int number))
        {
            ClearAssistantFields();
            await Dispatch(Request.RecallTurn, number);
            return;
        }
        if (key == "Talk")
        {
            await RunAsync(RecordingInstruction && !Preview ? "Abort" : "Record");
            return;
        }
        if (key == "Ask")
        {
            if (string.IsNullOrWhiteSpace(Prompt)) return;
            if (Preview || !Data.Enabled.Contains(Request.AskAssistant)) await RunAsync("SendPrompt");
            else await Dispatch(Request.AskAssistant, AssistantDraft);
            return;
        }
        if (key == "ClearAssistant")
        {
            if (Generating) operation?.Cancel();
            ClearAssistantFields();
            await Dispatch(Request.CancelTask);
            return;
        }
        if (key == "UseResult")
        {
            string text = Data.Conversation;
            Prompt = "";
            ContextText = text;
            ToolsExpanded = true;
            return;
        }
        if (key == "CancelTask")
        {
            if (Data.TaskPercent != null) operation?.Cancel();
            await Dispatch(Request.CancelTask, "cancel");
            return;
        }
        if (key == "Abort")
        {
            voiceTurn = null;
            spokenResult = null;
            operation?.Cancel();
            if (Live.Active || Live.NeedsReview) await Dispatch(Request.Cancel);
            return;
        }
        if (key == "Record")
        {
            if (Live.Recording)
            {
                await Dispatch(Request.Stop);
                await FinishTurnAsync();
            }
            else if (Live.NeedsReview) await Dispatch(Request.Review);
            else
            {
                spokenResult = null;
                voiceTurn = Title == "Assistant" && !Preview ? AssistantDraft : null;
                await Dispatch(Request.Start, Title switch
                {
                    "Setup" => CaptureTarget.SetupSample,
                    "Assistant" => CaptureTarget.AssistantPrompt,
                    _ => CaptureTarget.External
                });
                await FinishTurnAsync();
            }
            return;
        }
        if (key is "Back" or "Next")
        {
            if (key == "Next")
            {
                if (step == 3 && string.IsNullOrWhiteSpace(Options.Microphone)) { Message = "Choose a microphone first."; return; }
                if (step == 4 && !ModelNames.Contains(Options.Model)) { Message = "Select a compatible model."; return; }
                if (step == 5 && !Installed.Contains(Options.Model)) { Message = "Install a compatible model to continue."; return; }
                if (step == 6 && string.IsNullOrWhiteSpace(Options.Shortcut)) { Message = "Choose a shortcut."; return; }
                if (step == 8) { if (await Dispatch(Request.Finish, Options with { })) { step = 0; Navigate("Home"); Changed(""); } return; }
                if (step is 1 or 3 or 5 or 6 && !await Dispatch(Request.Apply, Options with { })) return;
            }
            step += key == "Next" ? 1 : -1; Message = ""; Changed(""); return;
        }
        if (key == "CloseEditor") { Editing = false; return; }
        if (key == "Dismiss") { Message = ""; return; }
        string? suggestion = key switch
        {
            "Suggest" => "Make this text concise. Preserve every important detail.",
            "Reply" => "Write a short, professional reply to this message.",
            "Explain" => "Explain the main idea in plain language.",
            "Hindi" => AssistantInput.ToHindi,
            "English" => AssistantInput.ToEnglish,
            "Hinglish" => AssistantInput.ToHinglish,
            "CalcExample" => "Open the calculator and calculate 5 times 100 times 60",
            "PlanExample" => "Open Notepad then open Calculator",
            "ReminderExample" => "Remind me in 15 minutes to take a break",
            "OpenExample" => "Open Notepad",
            "NoteExample" => "Save note",
            _ => null
        };
        if (suggestion != null) { Prompt = suggestion; return; }
        if (key == "Revert") { Options = host.Current.Options with { }; Refresh(); Message = "Changes discarded."; return; }
        if (key == "ExampleRoutine")
        {
            Trigger = "Work mode";
            Sequence.Add(new("Open Notepad", ""));
            Sequence.Add(new("Open Calculator", ""));
            Message = "Example ready. Test the steps or save the routine to use it by voice.";
            return;
        }
        if (key == "ReviewRoutine")
        {
            var choice = RoutineChoice;
            if (choice == null || !Data.Routines.Contains(choice)) return;
            Navigate("Assistant");
            Prompt = "Run " + choice;
            await RunAsync("SendPrompt");
            return;
        }
        if (key == "NewRoutine")
        {
            Sequence.Clear(); Trigger = StepParameter = ""; ActionChoice = Data.Steps.FirstOrDefault();
            Message = "";
            return;
        }
        if (key == "TestDraft")
        {
            if (string.IsNullOrWhiteSpace(Trigger) || Sequence.Count == 0) { Message = "Name the trigger and add a step."; return; }
            await Dispatch(Request.TestRoutine, new Routine(Trigger, Sequence.ToArray()));
            return;
        }
        if (key == "RemoveReminder")
        {
            if (SelectedReminder is { } reminder && dialogs.Confirm("Remove this reminder?\n" + reminder))
                await Dispatch(Request.DismissReminder, reminder.Id);
            return;
        }
        if (key == "AddStep")
        {
            if (ActionChoice == null) { Message = "Choose an action first."; return; }
            if (Sequence.Count >= 8) { Message = "Use up to 8 steps per routine."; return; }
            Sequence.Add(new StepDraft(ActionChoice, StepParameter.Trim()));
            StepParameter = ""; Changed(nameof(StepParameter)); Message = ""; return;
        }
        if (key == "RemoveStep") { if (Sequence.Count > 0) Sequence.RemoveAt(Sequence.Count - 1); return; }
        if (!Enum.TryParse<Request>(key, out var r)) return;
        object? payload = null;
        switch (r)
        {
            case Request.Apply:
                if (Options.Model != "" && !Installed.Contains(Options.Model)) { Message = "Install the selected model or choose an installed model first."; return; }
                if (string.IsNullOrWhiteSpace(Options.Shortcut)) { Message = "Choose a shortcut first."; return; }
                payload = Options with { }; break;
            case Request.Download:
                if (!ModelNames.Contains(Options.Model)) { Message = "Choose a compatible model to download."; return; }
                payload = Options.Model; break;
            case Request.TestInput: payload = Options.Microphone; break;
            case Request.SendPrompt:
                if (string.IsNullOrWhiteSpace(Prompt)) { Message = "Enter a value first."; return; }
                payload = Preview ? Prompt : AssistantDraft;
                break;
            case Request.DraftReply:
            case Request.SaveReply:
                payload = AssistantDraft; break;
            case Request.SaveAssistantStyle:
                payload = WritingStyle; break;
            case Request.TestRoutine:
            case Request.RemoveRoutine:
                payload = RoutineChoice; break;
            case Request.Undo: payload = Data.UndoId; break;
            case Request.DismissReminder: payload = Data.ReminderId; break;
            case Request.SaveRoutine:
                if (string.IsNullOrWhiteSpace(Trigger) || Sequence.Count == 0) { Message = "Name the trigger and add a step."; return; }
                payload = new Routine(Trigger, Sequence.ToArray()); break;
            case Request.AddEntry:
                if (string.IsNullOrWhiteSpace(Phrase) || ((IsSnippet || Kind is "Replacement" or AfterDelete) && string.IsNullOrWhiteSpace(Result))) { Message = "Enter a phrase and the required output."; return; }
                payload = new Entry(id ?? "", IsSnippet ? "Snippet" : Kind, Phrase.Trim(), string.IsNullOrWhiteSpace(Result) ? Phrase.Trim() : Result.Trim(), Language, Enabled); break;
            case Request.ImportEntries:
            case Request.ExportEntries:
            case Request.ExportHistory:
            case Request.ImportModel:
                var path = dialogs.PickFile(r); if (path == null) return;
                payload = new Transfer(path, IsSnippet, r == Request.ExportHistory ? Results.Select(t => t.Id).ToArray() : []); break;
        }
        int count = Data.Routines.Count;
        if (!await Dispatch(r, payload)) return;
        if (r == Request.AddEntry) Editing = false;
        if (r == Request.SaveRoutine && Data.Routines.Count > count)
        {
            RoutineChoice = Data.Routines.Last();
            Trigger = StepParameter = "";
            Sequence.Clear();
        }
    }
    public record Transfer(string Path, bool Snippets, string[] Ids);
    public async Task<bool> Dispatch(Request r, object? payload = null)
    {
        bool cancellation = r is Request.Cancel or Request.CancelTask;
        if (disposed || !Data.Enabled.Contains(r) || (Busy && !cancellation)) return false;
        if (r is Request.AskAssistant or Request.SubmitSpeech && Data.OnlineConnected &&
            payload is AssistantInput { Source.Length: > 0 } attached)
        {
            if (!dialogs.Confirm("Include the " + attached.Source.Length +
                " characters in Writing tools with this request to Gemini? Only share non-sensitive, public information.")) return false;
            if (!Data.OnlineConnected || AssistantDraft != attached) return false;
        }
        if (r == Request.VisitCitation && Data.OfflineOnly && !Data.InternshipSources)
        {
            Message = "Web actions are off. Open the link in your browser or allow web actions first.";
            return false;
        }
        if (r == Request.VisitCitation && (payload is not string link ||
            !Data.Findings.Any(s => s.Url == link) || !dialogs.Confirm("Open this source in the default browser?\n" + link))) return false;
        if (r == Request.Authorise && Data.PendingApprovalId == null) return false;
        if (r == Request.Confirm && !Live.NeedsReview) return false;
        if (r is Request.ClearHistory or Request.ClearLocal or Request.RemoveEntry or Request.RemoveHistory or Request.Authorise or Request.Confirm or Request.Undo or Request.RemoveRoutine)
        {
            string question = r switch { Request.RemoveRoutine => "Remove the saved routine “" + payload + "”?", Request.Undo => Data.UndoLabel + "?", Request.ClearLocal => "Clear the profile, routines, reminders, history and installed models? This cannot be undone. Notes, exported files and the Windows clipboard are kept.", Request.ClearHistory => "Permanently clear all saved transcripts?", Request.Authorise => (Data.IsInternshipSearch ? "Allow this internship search?\n" : Data.IsResearchQuery ? "Allow this Google search once?\n" : Data.IsPlan ? "Run every step shown in this plan?\n" : "Approve this action?\n") + Data.TaskInfo + "\n\n" + (Data.Conversation.Length > 420 || Data.Conversation.Count(c => c == '\n') > 8 ? "This applies to the entire result shown in the preview." : Data.Conversation), Request.Confirm => "Approve this text?\n" + Live.Text, _ => "Delete this entry?" };
            var pending = Data.PendingApprovalId;
            var draft = AssistantDraft;
            var review = Live;
            if (!dialogs.Confirm(question)) return false;
            if (r == Request.Authorise)
            {
                if (pending != host.Current.PendingApprovalId || draft != AssistantDraft) { Message = "The task changed. Review it again."; return false; }
                payload = Preview ? pending : new AssistantApproval(pending!, draft);
            }
            if (r == Request.Confirm)
            {
                if (review != host.Activity) { Message = "The text changed. Review it again."; return false; }
                payload = review;
            }
        }
        using var cts = new CancellationTokenSource();
        if (!cancellation) operation = cts;
        Changed(nameof(Busy)); Message = ""; CommandManager.InvalidateRequerySuggested();
        try
        {
            bool openingSearch = r == Request.Authorise && Data.IsResearchQuery;
            string result = await host.RunAsync(new(r, payload), cts.Token);
            if (openingSearch && result.Length == 0) ToolsExpanded = true;
            // Assistant errors already have a dedicated card.
            Message = Title == "Assistant" && result == Data.TaskInfo ? "" : result;
            if (r == Request.ClearLocal) { ClearAssistantFields(); WritingStyle = ""; Trigger = StepParameter = ""; Sequence.Clear(); RoutineChoice = null; }
            return true;
        }
        catch (OperationCanceledException) { Message = "Operation cancelled."; return false; }
        catch (Exception) { Message = "Could not finish. Check the settings and file access, then try again."; return false; }
        finally { if (operation == cts) operation = null; Changed(nameof(Busy)); CommandManager.InvalidateRequerySuggested(); }
    }
    public void Dispose() { disposed = true; host.DataChanged -= Refresh; host.ActivityChanged -= Receive; operation?.Cancel(); }
}
