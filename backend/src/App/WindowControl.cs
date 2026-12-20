using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voice.App;

public sealed record AppWindow(string App, nint Handle, int ProcessId, long Started);
public interface IWindowControl
{
    AppWindow[] Find(string app);
    string State(AppWindow target);
    Task ChangeAsync(AppWindow target, string state, CancellationToken token);
}

// Window titles are untrusted. Match only visible top-level windows of
// the expected system binary or the Microsoft packaged app for this user.
internal sealed class WindowControl : IWindowControl
{
    delegate bool WindowCallback(nint handle, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] static extern nint GetWindow(nint handle, uint relation);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint handle, out int pid);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint handle, int command);
    [DllImport("user32.dll")] static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint handle);

    static bool Matches(string app, string path)
    {
        var (binary, package, packagedExe) = app switch
        {
            "Notepad" => ("notepad.exe", "Microsoft.WindowsNotepad_", "notepad.exe"),
            "Calculator" => ("calc.exe", "Microsoft.WindowsCalculator_", "calculatorapp.exe"),
            "Paint" => ("mspaint.exe", "Microsoft.Paint_", "mspaint.exe"),
            _ => throw new ArgumentException("Unsupported application.")
        };
        if (string.Equals(path, Path.Combine(Environment.SystemDirectory, binary), StringComparison.OrdinalIgnoreCase))
            return true;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        var relative = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
        return relative.Length >= 2 && relative[0].StartsWith(package, StringComparison.OrdinalIgnoreCase)
            && relative[0].EndsWith("__8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
            && relative[^1].Equals(packagedExe, StringComparison.OrdinalIgnoreCase);
    }

    static AppWindow? Identify(string app, nint hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4) != 0 || GetWindowThreadProcessId(hwnd, out var pid) == 0) return null;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.ProcessName.ToLowerInvariant() is not ("notepad" or "calculatorapp" or "calc" or "mspaint")) return null;
            return p.MainModule?.FileName is string path && Matches(app, path)
                ? new AppWindow(app, hwnd, pid, p.StartTime.ToFileTimeUtc()) : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return null; }
    }

    public AppWindow[] Find(string app)
    {
        var matches = new List<AppWindow>();
        if (!EnumWindows((handle, _) =>
        {
            if (Identify(app, handle) is AppWindow window) matches.Add(window);
            return true;
        }, 0)) throw new IOException("Window enumeration failed.");
        return matches.ToArray();
    }

    public string State(AppWindow target)
    {
        if (Identify(target.App, target.Handle) != target) throw new InvalidOperationException("Window changed.");
        return IsIconic(target.Handle) ? CommandParser.Min : IsZoomed(target.Handle) ? CommandParser.Max : CommandParser.Restore;
    }

    public async Task ChangeAsync(AppWindow target, string state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (State(target) == state) return;
        int command = state switch
        {
            CommandParser.Max => 3, CommandParser.Min => 6, CommandParser.Restore => 9,
            _ => throw new ArgumentException("Unsupported window action.")
        };
        if (!ShowWindowAsync(target.Handle, command)) throw new IOException("Window refused the request.");
        for (int i = 0; i < 20; i++)
        {
            if (State(target) == state) return;
            await Task.Delay(75, token);
        }
        throw new IOException("Window did not respond.");
    }
}
