using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace DesktopUI;

public sealed record SavedNote(Guid Id, DateTimeOffset Created, string Text);
public sealed record NoteDraft(Guid Id, string Original, string Text, string Warning, string? Target)
{
    public const int Limit = 4096;
}
public enum NoteDecision { Discard, Paste, Save }

public partial class NotePreview : Window
{
    readonly NoteDraft? draft;
    readonly Func<Guid, NoteDecision, string, string>? decide;
    bool finished;

    public NotePreview(string style, IReadOnlyList<SavedNote> recent, string instructions)
    {
        InitializeComponent();
        Palette.Apply(this, style);
        Heading.Text = "Saved notes";
        Hint.Text = instructions + (recent.Count == 0 ? "\nNo saved notes yet." : "\nShowing up to 100 recent notes.");
        Editor.Visibility = Actions.Visibility = Original.Visibility = Visibility.Collapsed;
        Library.Visibility = Visibility.Visible;
        Library.ItemsSource = recent;
    }

    public NotePreview(string style, NoteDraft note, Func<Guid, NoteDecision, string, string> confirm)
    {
        InitializeComponent();
        Palette.Apply(this, style);
        draft = note;
        decide = confirm;
        ShowActivated = false;
        Topmost = true;
        Raw.Text = note.Original;
        Editor.Text = note.Text;
        Hint.Text = (note.Warning.Length > 0 ? note.Warning + " " : "Check names and numbers. ") +
            (note.Target == null ? "No editable field was active. You can save locally."
                                 : $"Paste into {note.Target} or save on this PC.");
        PasteButton.IsEnabled = note.Target != null;
        Closed += (_, _) =>
        {
            if (!finished) confirm(note.Id, NoteDecision.Discard, "");
            finished = true;
            Editor.Clear();
            Editor.IsUndoEnabled = false;
            Raw.Text = "";
        };
    }

    void Restore(object sender, RoutedEventArgs e) => Editor.Text = Raw.Text;
    void Discard(object sender, RoutedEventArgs e) => Close();
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }
    void Save(object sender, RoutedEventArgs e) => Complete(NoteDecision.Save);
    async void Paste(object sender, RoutedEventArgs e)
    {
        if (finished || !PasteButton.IsEnabled) return;
        PasteButton.IsEnabled = false;
        // Let Windows return focus naturally. The host revalidates the exact
        // window, process and element captured before recording.
        Hide();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!finished) Complete(NoteDecision.Paste);
    }
    void Complete(NoteDecision decision)
    {
        if (finished || draft == null || decide == null) return;
        var message = decide(draft.Id, decision, Editor.Text);
        if (message.Length == 0) { finished = true; Close(); return; }
        Hint.Text = message;
        if (!IsVisible) Show();
    }
}
