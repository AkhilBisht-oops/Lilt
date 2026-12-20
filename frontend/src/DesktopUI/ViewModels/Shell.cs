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
        host.DataChanged += Refresh; host.ActivityChanged += Receive;
        Run = new(p => _ = RunAsync(p?.ToString() ?? ""), Can);
        Go = new(p => Navigate(p?.ToString() ?? ""));
        Edit = new(p => EditEntry((Entry?)p));
        Delete = new(p => _ = Dispatch(Request.RemoveEntry, p));
        Copy = new(p => _ = Dispatch(Request.Copy, p));
        RemoveRecord = new(p => _ = Dispatch(Request.RemoveHistory, p));
        Pages = [new("Home", "\uE80F"), new("History", "\uE81C"), new("Dictionary", "\uE82D"), new("Snippets", "\uE8C8")];
        if (Data.Enabled.Contains(Request.SendPrompt)) Pages.Add(new("Assistant", "\uE77B"));
        if (Data.Enabled.Contains(Request.SaveRoutine)) Pages.Add(new("Routines", "\uE713"));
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
            if (value != null && Set(ref selected, value)) { Query = ""; App = "All apps"; Date = 0; Message = ""; Editing = false; Changed(""); }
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
    public string Prompt { get; set; } = "";
    public string StepParameter { get; set; } = "";
    public ObservableCollection<StepDraft> Sequence { get; } = [];
    public string? ActionChoice { get; set; }
    public string Trigger { get; set; } = "";
    public string? RoutineChoice { get; set; }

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
        Data = updated;
        if (!Apps.Contains(App)) App = "All apps";
        if (NoHistory && Title == "History") Query = "";
        Changed(""); CommandManager.InvalidateRequerySuggested();
    });
    void Receive(Session value) => Post(() =>
    {
        var previous = Live; Live = value; Changed(nameof(Live)); Changed(nameof(Level));
        if (value.Target != previous.Target || value.Text != previous.Text) Changed(nameof(SampleText));
        if (value.Target == CaptureTarget.AssistantPrompt && value.Phase == Phase.Completed && previous.Phase != Phase.Completed)
        {
            Prompt = (Prompt + " " + value.Text).Trim();
            Changed(nameof(Prompt));
        }
        if (previous.Phase != Live.Phase || previous.Paused != Live.Paused)
        {
            Changed(nameof(Status)); Changed(nameof(RecordLabel)); Changed(nameof(RecordIcon)); Changed(nameof(PauseLabel)); CommandManager.InvalidateRequerySuggested();
        }
    });
    bool Can(object? p)
    {
        var key = p?.ToString();
        if (key == "Abort") return Busy || Live.Active || Live.NeedsReview;
        if (key == "Back") return step > 0 && !Busy && !Live.Active;
        if (key == "CancelTask") return Data.Enabled.Contains(Request.CancelTask) && (Busy || Data.PendingApprovalId != null || Data.TaskPercent != null);
        if (Busy) return false;
        if (key == "Authorise") return Data.PendingApprovalId != null && Data.Enabled.Contains(Request.Authorise);
        if (key == "Confirm") return Live.NeedsReview && Data.Enabled.Contains(Request.Confirm);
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
        if (key == "CancelTask")
        {
            operation?.Cancel();
            await Dispatch(Request.CancelTask);
            return;
        }
        if (key == "Abort") { operation?.Cancel(); if (Live.Active || Live.NeedsReview) await Dispatch(Request.Cancel); return; }
        if (key == "Record")
        {
            if (Live.Recording) await Dispatch(Request.Stop);
            else if (Live.NeedsReview) await Dispatch(Request.Review);
            else await Dispatch(Request.Start, Title switch
            {
                "Setup" => CaptureTarget.SetupSample,
                "Assistant" => CaptureTarget.AssistantPrompt,
                _ => CaptureTarget.External
            });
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
        if (key == "Suggest") { Prompt = "Make this concise"; Changed(nameof(Prompt)); return; }
        if (key == "Revert") { Options = host.Current.Options with { }; Refresh(); Message = "Changes discarded."; return; }
        if (key == "AddStep")
        {
            if (ActionChoice == null) { Message = "Choose an action first."; return; }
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
                payload = Prompt; Prompt = ""; Changed(nameof(Prompt)); break;
            case Request.SaveRoutine:
            case Request.TestRoutine:
                if (r == Request.TestRoutine && RoutineChoice != null) { payload = RoutineChoice; break; }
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
        if (await Dispatch(r, payload) && r == Request.AddEntry) Editing = false;
    }
    public record Transfer(string Path, bool Snippets, string[] Ids);
    public async Task<bool> Dispatch(Request r, object? payload = null)
    {
        bool cancellation = r is Request.Cancel or Request.CancelTask;
        if (disposed || !Data.Enabled.Contains(r) || (Busy && !cancellation)) return false;
        if (r == Request.Authorise && Data.PendingApprovalId == null) return false;
        if (r == Request.Confirm && !Live.NeedsReview) return false;
        if (r is Request.ClearHistory or Request.ClearLocal or Request.RemoveEntry or Request.RemoveHistory or Request.Authorise or Request.Confirm)
        {
            string question = r switch { Request.ClearLocal => "Clear all local application data? This cannot be undone.", Request.ClearHistory => "Permanently clear all saved transcripts?", Request.Authorise => "Approve this specific action?\n" + Data.TaskInfo, Request.Confirm => "Approve this text?\n" + Live.Text, _ => "Delete this entry?" };
            var pending = Data.PendingApprovalId;
            var review = Live;
            if (!dialogs.Confirm(question)) return false;
            if (r == Request.Authorise)
            {
                if (pending != host.Current.PendingApprovalId) { Message = "The task changed. Review it again."; return false; }
                payload = pending;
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
        try { Message = await host.RunAsync(new(r, payload), cts.Token); return true; }
        catch (OperationCanceledException) { Message = "Operation cancelled."; return false; }
        catch (Exception) { Message = "Could not finish. Check the settings and file access, then try again."; return false; }
        finally { if (operation == cts) operation = null; Changed(nameof(Busy)); CommandManager.InvalidateRequerySuggested(); }
    }
    public void Dispose() { disposed = true; host.DataChanged -= Refresh; host.ActivityChanged -= Receive; operation?.Cancel(); }
}
