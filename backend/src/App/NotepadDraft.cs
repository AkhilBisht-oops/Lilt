using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Voice.App;

// Only a new, empty, untitled Notepad editor qualifies. Never send keys to
// the foreground window, replace the clipboard or save a file here.
internal static class NotepadDraft
{
    delegate bool ChildCallback(nint child, nint state);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, ChildCallback visit, nint state);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageTimeout(
        nint hwnd, uint message, nint wParam, string? value, uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint ReadBack(nint hwnd, uint message, nint wParam, StringBuilder value,
        uint flags, uint timeout, out nuint result);

    static IEnumerable<nint> Editors(AppWindow window)
    {
        var found = new List<nint>();
        EnumChildWindows(window.Handle, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var pid);
            if (pid != window.ProcessId) return true;
            var name = new StringBuilder(64);
            GetClassName(child, name, name.Capacity);
            if (name.ToString() is "RichEditD2DPT" or "Edit") found.Add(child);
            return true;
        }, 0);
        return found;
    }

    // Tabbed Notepad can number a second untitled document. A title alone
    // never qualifies an editor: require a freshly created, empty control too.
    internal static bool BlankTitle(string title) => Regex.IsMatch(title,
        @"\AUntitled(?: (?:[1-9]\d{0,4}|\([1-9]\d{0,4}\)))? [-–—] Notepad\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool Empty(AppWindow window, nint editor)
    {
        if (!IsChild(window.Handle, editor) || !IsWindowVisible(editor)) return false;
        var title = new StringBuilder(128);
        GetWindowText(window.Handle, title, title.Capacity);
        if (!BlankTitle(title.ToString())) return false;
        return SendMessageTimeout(editor, 0x000E, 0, null, 2, 500, out var length) != 0 && length == 0;
    }

    static bool StartNotepad()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        return process != null;
    }

    static bool RestoredDocument(AppWindow window, nint editor)
    {
        if (!IsWindowVisible(editor) || !IsChild(window.Handle, editor)) return false;
        var title = new StringBuilder(128);
        GetWindowText(window.Handle, title, title.Capacity);
        return title.Length > 0 && !BlankTitle(title.ToString()) &&
            SendMessageTimeout(editor, 0x000E, 0, null, 2, 500, out var length) != 0 && length > 0;
    }

    public static async Task<bool> TryOpenAsync(string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 6000 ||
            text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return false;
        // RichEdit counts paragraph breaks as CR, classic Edit counts CRLF.
        text = text.ReplaceLineEndings("\r\n");
        int richLength = text.Length - text.Count(c => c == '\n');
        var windows = new WindowControl();
        var before = windows.Find("Notepad");
        var priorEditors = before.SelectMany(Editors).ToHashSet();
        token.ThrowIfCancellationRequested();
        if (!StartNotepad()) return false;
        bool canRequestFresh = before.Length == 0;
        nint restored = 0;
        int stable = 0;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(150, token);
            var visible = windows.Find("Notepad");
            var candidates = (from win in visible
                              from editor in Editors(win)
                              where !priorEditors.Contains(editor) && Empty(win, editor)
                              select (win, editor)).ToArray();
            if (candidates.Length > 1) return false;
            if (candidates.Length == 0)
            {
                // On a cold launch tabbed Notepad can restore a nonempty session
                // without creating a blank editor. Exclude the entire restored
                // session and request one new launch before any insertion.
                if (!canRequestFresh) continue;
                var occupied = (from win in visible
                                from editor in Editors(win)
                                where RestoredDocument(win, editor)
                                select editor).FirstOrDefault();
                if (occupied == 0 || occupied != restored) stable = 0;
                restored = occupied;
                if (occupied == 0 || ++stable < 10) continue;
                priorEditors.UnionWith(visible.SelectMany(Editors));
                canRequestFresh = false;
                token.ThrowIfCancellationRequested();
                if (!StartNotepad()) return false;
                continue;
            }
            var (target, field) = candidates.Single();
            await Task.Delay(150, token);
            windows.State(target);
            if (!Editors(target).Contains(field) || !Empty(target, field)) continue;
            token.ThrowIfCancellationRequested();
            // EM_REPLACESEL in an empty control. Set the undo flag and do not
            // retry a timed-out insertion because it might already have landed.
            if (SendMessageTimeout(field, 0x00C2, 1, text, 2, 1500, out _) == 0 ||
                SendMessageTimeout(field, 0x000E, 0, null, 2, 500, out var count) == 0 ||
                (count != (nuint)text.Length && count != (nuint)richLength)) return false;
            // Read back at most the expected length from this new control.
            // A different value is an uncertain delivery, never a reason to retype.
            var check = new StringBuilder(text.Length + 1);
            return IsChild(target.Handle, field) &&
                ReadBack(field, 0x000D, check.Capacity, check, 2, 500, out _) != 0 &&
                check.ToString().ReplaceLineEndings("\r\n") == text;
        }
        return false;
    }
}
