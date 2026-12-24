using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
namespace DesktopUI;

// Presentation-only types. Team A adapts its published services at the composition root.
public record Product(string Name, string Platform)
{
    public static readonly Product Current = Load();
    static Product Load()
    {
        using var stream = typeof(Product).Assembly.GetManifestResourceStream("Brand.json")!;
        return JsonSerializer.Deserialize<Product>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }
}
public enum Phase { Idle, Initialising, Listening, SpeechDetected, Processing, Inserting, Completed, Cancelled, Error, MicrophoneUnavailable, ModelUnavailable, AwaitingConfirmation }
public enum CaptureTarget { External, SetupSample, AssistantPrompt, Note }
public enum Request { Start, Stop, Cancel, Review, Confirm, Pause, TestInput, Apply, Download, ImportModel, AddEntry, RemoveEntry, ClearHistory, RemoveHistory, ImportEntries, ExportEntries, ExportHistory, ClearLocal, Copy, Finish, OpenGuide, Update, SignIn, Register, Subscription, SignOut, Activate, Devices, SendPrompt, Authorise, CancelTask, SaveRoutine, TestRoutine, Undo, PermissionSettings, SaveAssistantStyle, RemoveRoutine, ClearActivity, DismissReminder, SubmitSpeech, AskAssistant, RecallTurn, Notes, ToggleWeb, SaveReply, DraftReply, ConnectOnline, DisconnectOnline, VisitCitation, OpenGeminiKeys }
public record ActionRequest(Request Kind, object? Payload = null);
public sealed record AssistantInput(string Instruction, string Source, string Style)
{
    public static bool IsRun(string text) => text.Trim().TrimEnd('.', '!', '।').Trim().ToLowerInvariant() is
        "run" or "run it" or "run this" or "run the command" or "run this command" or "run the plan" or "run the calculation"
        or "run command" or "run karo" or "रन" or "रन करो" or "चलाओ" or "chalao";
    public const string ToHindi = "Translate the source text into Hindi in Devanagari. Return only the translation.";
    public const string ToEnglish = "Translate the source text into English. Return only the translation.";
    public const string ToHinglish = "Rewrite this in natural conversational Hinglish using Latin letters only.";
}
public sealed record ChatTurn(int Number, string Question, string Reply, string Kind)
{
    public string Label => $"#{Number}  ·  {Kind}";
    public string RecallKey => "RecallTurn:" + Number;
}
public sealed record ResearchSpan(string Text, string? Url = null);
public sealed record AssistantApproval(string Id, AssistantInput Input);
public record Entry(string Id, string Type, string Phrase, string Result, string Language, bool Enabled);
public record ModelItem(string Name, string Size, string Status, bool Compatible, bool Installed);
public record Transcript(string Id, DateTime Time, string App, string Original, string Text, string Language = "")
{
    public string Title => $"{App}   ·   {Time:g}";
}
public record Session(Phase Phase = Phase.Idle, double Level = 0, int? Percent = null, string Notice = "", string Text = "", bool Paused = false, CaptureTarget Target = CaptureTarget.External)
{
    public string Label => (Target, Phase) switch
    {
        (CaptureTarget.Note, Phase.Listening or Phase.SpeechDetected) => "Note · Ctrl+Shift+F9",
        (CaptureTarget.Note, Phase.Processing) => "Preparing note",
        _ => DefaultLabel
    };
    string DefaultLabel => Phase switch
    {
        Phase.SpeechDetected => "Speech detected",
        Phase.Inserting => "Inserting text",
        Phase.MicrophoneUnavailable => "Microphone unavailable",
        Phase.ModelUnavailable => "Model unavailable",
        Phase.AwaitingConfirmation => "Review required",
        _ => Phase.ToString()
    };
    public bool Recording => Phase is Phase.SpeechDetected or Phase.Listening;
    public bool Active => Recording || Phase is Phase.Initialising or Phase.Processing or Phase.Inserting;
    public bool NeedsReview => Phase == Phase.AwaitingConfirmation;
}
public record Preferences
{
    public string Microphone { get; set; } = "";
    public string Model { get; set; } = "";
    public string Language { get; set; } = "English";
    public string Shortcut { get; set; } = "";
    public string Style { get; set; } = "System";
    public string Position { get; set; } = "Bottom centre";
    public string AppLanguage { get; set; } = "English";
    public string Retention { get; set; } = "7 days";
    public string Performance { get; set; } = "Balanced";
    public bool History { get; set; }
    public bool Quiet { get; set; }
    public string WritingMode { get; set; } = "Standard";
    public bool Punctuation { get; set; } = true;
    public bool Format { get; set; } = true;
    public bool VoiceDetection { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool Tray { get; set; }
    public bool Hold { get; set; }
    public bool Diagnostics { get; set; }
}
public record Snapshot(Preferences Options, string User, string Version, string Availability,
    string Status, string Words, string SavedTime, string Sessions,
    IReadOnlyList<string> Inputs, IReadOnlyList<ModelItem> Models, IReadOnlyList<Transcript> History,
    IReadOnlyList<Entry> Entries, IReadOnlySet<Request> Enabled)
{
    public string AccountInfo { get; init; } = "Local profile";
    public string PlanInfo { get; init; } = "No subscription connected.";
    public string ReleaseInfo { get; init; } = "";
    public string Licences { get; init; } = "";
    public string Permissions { get; init; } = "";
    public bool WriterAvailable { get; init; }
    public bool AgentAvailable { get; init; }
    public bool OfflineOnly { get; init; }
    public bool OnlineConnected { get; init; }
    public IReadOnlyList<ResearchSpan> Findings { get; init; } = [];
    public bool IsResearchQuery { get; init; }
    public bool IsInternshipSearch { get; init; }
    public bool InternshipSources { get; init; }
    public bool WebSources { get; init; }
    public string SourcesLabel => WebSources ? "Pages read" : InternshipSources ? "Public listings checked" : "Links in your source";
    public bool CanDeliverReply { get; init; }
    public string AssistantStyle { get; init; } = "";
    public string ApprovalLabel { get; init; } = "Approve action";
    public string? PendingApprovalId { get; init; }
    public int? TaskPercent { get; init; }
    public string TaskInfo { get; init; } = "";
    public string Context { get; init; } = "";
    public string Conversation { get; init; } = "";
    public IReadOnlyList<ChatTurn> Chat { get; init; } = [];
    public string ChatLabel => Chat.Count == 1 ? "Conversation  ·  1 turn" : $"Conversation  ·  {Chat.Count} turns";
    public string PlanText { get; init; } = "";
    public bool IsPlan { get; init; }
    public bool RunningPlan { get; init; }
    public string DryRun { get; init; } = "";
    public string UndoId { get; init; } = "";
    public string UndoLabel { get; init; } = "";
    public string ReminderId { get; init; } = "";
    public string ReminderMessage { get; init; } = "";
    public IReadOnlyList<ReminderItem> Reminders { get; init; } = [];
    public string RoutineLog { get; init; } = "";
    public IReadOnlyList<string> Steps { get; init; } = [];
    public IReadOnlyList<string> Routines { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = ["English"];
}
public interface IPresentationHost
{
    bool IsPreview { get; }
    Snapshot Current { get; }
    Session Activity { get; }
    event Action? DataChanged;
    event Action<Session>? ActivityChanged;
    Task<string> RunAsync(ActionRequest action, CancellationToken token);
}
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? key = null) => PropertyChanged?.Invoke(this, new(key));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? key = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Changed(key); return true;
    }
}
public sealed class Command(Action<object?> run, Func<object?, bool>? allowed = null) : ICommand
{
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => allowed?.Invoke(p) ?? true;
    public void Execute(object? p) { if (CanExecute(p)) run(p); }
}
public interface IDialogs
{
    bool Confirm(string question);
    string? PickFile(Request purpose);
}
public record StepDraft(string Name, string Parameter)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Parameter) ? Name : $"{Name} · {Parameter}";
}
public record Routine(string Trigger, StepDraft[] Steps);
public record ReminderItem(string Id, DateTimeOffset Due, string Text)
{
    public override string ToString() => $"{Due.LocalDateTime:g}   ·   {Text}";
}
public record Nav(string Title, string Icon) { public override string ToString() => Title; }
