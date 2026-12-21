using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Voice.Contracts;

namespace Voice.App;

public readonly record struct KeyChord(uint Modifiers, int KeyCode)
{
    public static KeyChord Parse(string text)
    {
        uint mods = 0; int vk = 0;
        foreach (var s in text.Split('+', StringSplitOptions.TrimEntries))
        {
            uint flag = s.ToUpperInvariant() switch { "ALT" => 1u, "CTRL" or "CONTROL" => 2u, "SHIFT" => 4u, _ => 0u };
            if (flag != 0 && (mods & flag) == 0) { mods |= flag; continue; }
            if (vk != 0 || !Enum.TryParse<Key>(s, true, out var key) || !Enum.IsDefined(key) || char.IsDigit(s[0]))
                throw new ArgumentException("Invalid shortcut.");
            vk = KeyInterop.VirtualKeyFromKey(key);
            if (!(vk is >= 0x70 and <= 0x87 or >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 or 0x20))
                throw new ArgumentException("Use a letter, digit key, Space or function key.");
        }
        if (vk == 0 || (vk < 0x70 && (mods & 3) == 0) || (vk == 0x73 && mods == 1)) throw new ArgumentException("Unsafe shortcut.");
        return new(mods, vk);
    }
}
public interface IShortcutRegistration
{
    bool Set(string shortcut, bool hold);
    bool Hold { get; }
    void Clear();
}
public sealed class GlobalShortcut : IShortcutRegistration, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h, int id, uint mods, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    readonly HwndSource source;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    int id;
    KeyChord? key;
    bool holding;
    public event Action? Pressed;
    public event Action? Released;
    public bool Hold { get; private set; }
    readonly int firstId;
    public GlobalShortcut(nint window, int firstId = 142)
    {
        this.firstId = firstId;
        source = HwndSource.FromHwnd(window);
        source.AddHook(Message);
        timer.Tick += (_, _) =>
        {
            if (key is { } chord && (GetAsyncKeyState(chord.KeyCode) & 0x8000) == 0)
            { timer.Stop(); holding = false; Released?.Invoke(); }
        };
    }
    public bool Set(string shortcut, bool hold)
    {
        KeyChord chord;
        try { chord = KeyChord.Parse(shortcut); } catch (ArgumentException) { return false; }
        if (key != chord)
        {
            int next = id == firstId ? firstId + 1 : firstId;
            if (!RegisterHotKey(source.Handle, next, chord.Modifiers | 0x4000, chord.KeyCode)) return false;
            if (id != 0) UnregisterHotKey(source.Handle, id);
            id = next; key = chord;
        }
        Hold = hold; return true;
    }
    nint Message(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x0312 && id != 0 && w == id)
        {
            handled = true;
            if (holding) return 0;
            if (Hold) { holding = true; timer.Start(); }
            Pressed?.Invoke();
        }
        return 0;
    }
    public void Clear()
    {
        timer.Stop(); holding = false; key = null;
        if (id != 0) UnregisterHotKey(source.Handle, id);
        id = 0;
    }
    public void Dispose()
    {
        Clear(); source.RemoveHook(Message);
    }
}

// Admit only the original focused, editable UI Automation element, and only while its window is foreground.
public sealed class FocusedText : ITextInsertion
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, [In] Input[] input, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessageTimeoutW(nint window, uint message, nint wParam, string value,
        uint flags, uint timeout, out nuint result);
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }
    static bool Writable(AutomationElement focus, string application)
    {
        var type = focus.Current.ControlType;
        if (type == ControlType.Edit)
            return focus.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
                !((ValuePattern)value).Current.IsReadOnly;

        // Windows 11 Notepad exposes its editor as a document, as do many non-editable viewers.
        // Require a single writable caret or selection in this specific editor.
        if (type != ControlType.Document || !application.Equals("notepad", StringComparison.OrdinalIgnoreCase)
            || !focus.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return false;
        var ranges = ((TextPattern)pattern).GetSelection();
        return ranges.Length == 1 && ranges[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;
    }
    public TextTarget? Capture() => Capture(out _);
    static TextTarget? Capture(out nint editor)
    {
        editor = 0;
        try
        {
            var window = GetForegroundWindow();
            GetWindowThreadProcessId(window, out int pid);
            if (window == 0 || pid == 0 || pid == Environment.ProcessId) return null;
            var focus = AutomationElement.FocusedElement;
            if (focus == null || focus.Current.ProcessId != pid || focus.Current.IsPassword || !focus.Current.IsEnabled ||
                !focus.Current.HasKeyboardFocus) return null;
            using var app = System.Diagnostics.Process.GetProcessById(pid);
            if (!Writable(focus, app.ProcessName)) return null;
            if (focus.Current.ControlType == ControlType.Document)
            {
                editor = focus.Current.NativeWindowHandle;
                var name = new StringBuilder(128);
                if (editor == 0 || GetAncestor(editor, 2) != window ||
                    GetWindowThreadProcessId(editor, out int owner) == 0 || owner != pid ||
                    GetClassNameW(editor, name, name.Capacity) == 0 ||
                    !name.ToString().StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return null;
            }
            var identity = focus.GetRuntimeId();
            if (identity.Length == 0 || GetForegroundWindow() != window) return null;
            return new(window, pid, app.ProcessName, identity);
        }
        catch { return null; }
    }
    public bool TryInsert(TextTarget original, string text)
    {
        if (text.Length == 0 || text.Length > 4096 || text.Any(char.IsControl)) return false;
        var inputs = new Input[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = new() { Type = 1, Scan = text[i], Flags = 4 };
            inputs[i * 2 + 1] = new() { Type = 1, Scan = text[i], Flags = 6 };
        }
        var current = Capture(out var editor);
        if (current == null || current.Window != original.Window || current.Process != original.Process ||
           !current.Element.SequenceEqual(original.Element) ||
           new[] { 16, 17, 18, 91, 92 }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0) ||
           GetForegroundWindow() != original.Window) return false;
        if (editor != 0)
        {
            // Notepad can drop individual Unicode key events. Replace just the selection
            // in one undoable operation. Never retry a timed-out delivery with keystrokes.
            const uint ReplaceSelection = 0x00C2, AbortIfHung = 2, ErrorOnExit = 32;
            return SendMessageTimeoutW(editor, ReplaceSelection, 1, text, AbortIfHung | ErrorOnExit, 500, out _) != 0;
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }
}
