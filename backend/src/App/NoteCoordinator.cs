using DesktopUI;
using Voice.Contracts;
using Voice.Core;

namespace Voice.App;

// UI-thread state machine. Only an explicit decision for the current preview
// can consume the ticket. A model response has no access to these operations.
public sealed class NoteCoordinator(INoteCleaner cleaner, INoteStore? store, ITextInsertion insertion)
{
    CancellationTokenSource? operation;
    TextTarget? target;
    public NoteDraft? Pending { get; private set; }
    public bool Active => operation != null || Pending != null;
    public event Action<NoteDraft>? Ready;
    public event Action? Closed;

    public static Options CaptureOptions(Options settings) => settings with
    {
        Model = Models.Tara.Name, Language = settings.Language == Models.Roman ? Models.Roman : "Hinglish",
        DetectSilence = false, WritingMode = "Verbatim", Rules = []
    };

    public void CaptureTarget() => target = insertion.Capture();

    public async Task PrepareAsync(string raw, bool uncertain)
    {
        if (Active || string.IsNullOrWhiteSpace(raw)) return;
        using var request = operation = new CancellationTokenSource();
        string text = raw;
        string warning = "";
        if (uncertain) warning = "Some speech was uncertain. Check the original words below.";
        else if (raw.Length > 1600) warning = "This note is long. Showing the original transcript.";
        else
        {
            try
            {
                var result = await cleaner.CleanAsync(raw, request.Token);
                if (NoteValidator.Accept(raw, result)) text = NoteValidator.Finish(result);
                else warning = "Cleanup changed the words or numbers. Showing the original transcript.";
            }
            catch (Exception)
            {
                warning = "Local cleanup was unavailable. Showing the original transcript.";
            }
        }
        if (operation != request || request.IsCancellationRequested) return;
        operation = null;
        Pending = new(Guid.NewGuid(), raw, text, warning, target?.Application);
        Ready?.Invoke(Pending);
    }

    public string Decide(Guid id, NoteDecision decision, string text)
    {
        if (Pending?.Id != id) return "This preview has expired.";
        if (decision == NoteDecision.Discard) { Pending = null; target = null; return ""; }
        if (string.IsNullOrWhiteSpace(text) || text.Length > NoteDraft.Limit)
            return $"Review the note and keep it between 1 and {NoteDraft.Limit} characters.";
        if (decision == NoteDecision.Save)
        {
            try
            {
                if (store == null) return "Storage is unavailable. The note is still here.";
                store.SaveNote(new(id, DateTimeOffset.Now, text));
            }
            catch (Exception) { return "Could not save. Check local storage and try again."; }
        }
        else if (decision == NoteDecision.Paste)
        {
            if (target == null || text.Any(char.IsControl)) return "Paste requires the original field and a single paragraph.";
            var original = target;
            target = null; // A timed-out delivery must never be retried.
            try
            {
                if (!insertion.TryInsert(original, text)) return PasteFailure;
            }
            catch (Exception) { return PasteFailure; }
        }
        else return "Choose Paste, Save note or Discard.";
        Pending = null;
        target = null;
        return "";
    }
    const string PasteFailure = "Could not verify paste in the original field. Check it before using the text. You can still save this note.";

    public void Cancel()
    {
        var old = operation;
        operation = null;
        target = null;
        bool close = Pending != null;
        Pending = null;
        old?.Cancel();
        if (close) Closed?.Invoke();
    }
}

public sealed partial class Host
{
    public const string NotesKey = "Ctrl+Shift+F9";
    public IShortcutRegistration? NoteShortcut { get; set; }
    public bool NotesRegistered { get; private set; }
    public Action? OpenNotes { get; set; }
    readonly NotesRuntime notesRuntime;
    public NoteCoordinator Notes { get; }
    public IReadOnlyList<SavedNote> RecentNotes() => (store as INoteStore)?.RecentNotes() ?? [];

    void RegisterNotes()
    {
        NotesRegistered = profile.Ready && KeyChord.Parse(profile.Settings.Shortcut) != KeyChord.Parse(NotesKey)
            && NoteShortcut?.Set(NotesKey, false) == true;
        if (!NotesRegistered) NoteShortcut?.Clear();
    }

    public async Task OnNoteShortcutAsync()
    {
        if (disposed || !profile.Ready || paused || busy != null || Notes.Active) return;
        if (Activity is { Target: CaptureTarget.Note, Recording: true })
        {
            await dictation.StopAsync(default);
            return;
        }
        if (Active) return;
        if (!installed.Contains(Models.Tara.Name))
        {
            Report(new(Phase.ModelUnavailable, Notice: "Install Tara in Settings to record Hinglish notes.", Target: CaptureTarget.Note));
            return;
        }
        writer.Release();
        Notes.CaptureTarget();
        await dictation.StartAsync(NoteCoordinator.CaptureOptions(Configuration()), Destination.Note, null, default);
    }

    async Task PrepareNoteAsync(State state)
    {
        Report(new(Phase.Processing, Notice: "Cleaning your note locally…", Target: CaptureTarget.Note));
        try
        {
            await Notes.PrepareAsync(state.Text, state.Notice.Length != 0);
            if (Notes.Pending != null)
                Report(new(Phase.Completed, Target: CaptureTarget.Note));
        }
        catch (Exception)
        {
            Notes.Cancel();
            Report(new(Phase.Error, Notice: "Could not open the preview. Nothing was saved or pasted.", Target: CaptureTarget.Note));
        }
    }
}
