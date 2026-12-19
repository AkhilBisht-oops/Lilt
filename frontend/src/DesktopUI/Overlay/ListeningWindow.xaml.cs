using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
namespace DesktopUI;

public partial class ListeningWindow : Window
{
    readonly Shell vm;
    readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(2.7) };
    [StructLayout(LayoutKind.Sequential)] struct RectI { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Info { public int Size; public RectI Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr handle, ref Info i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RectI rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetStyle(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetStyle(IntPtr h, int index, IntPtr style);
    public ListeningWindow(Shell shell)
    {
        InitializeComponent(); vm = shell; DataContext = shell;
        Palette.Apply(this, "Light");
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            SetStyle(source.Handle, -20, new IntPtr(GetStyle(source.Handle, -20).ToInt64() | 0x08000000 | 0x80));
            source.AddHook(PreventActivation);
        };
        vm.PropertyChanged += Changed;
        timeout.Tick += (_, _) => { timeout.Stop(); Hide(); };
        Closed += (_, _) => { vm.PropertyChanged -= Changed; timeout.Stop(); };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Place, DispatcherPriority.Loaded);
        SizeChanged += (_, _) => Place();
    }
    IntPtr PreventActivation(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x21) { handled = true; return new IntPtr(3); }
        return IntPtr.Zero;
    }
    void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Shell.Status)) return;
        timeout.Stop();
        var s = vm.Live;
        if (s.Phase == Phase.Idle) { Hide(); return; }
        var progress = s.Phase is Phase.Initialising or Phase.Processing or Phase.Inserting;
        Meter.Moving = s.Recording && !vm.Data.Options.Quiet;
        Progress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = progress && s.Percent == null && !vm.Data.Options.Quiet && SystemParameters.ClientAreaAnimation;
        if (!IsVisible) Show();
        Place();
        if (!s.Active && !s.NeedsReview) timeout.Start();
    }
    void Place()
    {
        if (!IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        if (!GetMonitorInfo(MonitorFromWindow(GetForegroundWindow(), 2), ref info) || !GetWindowRect(hwnd, out var r)) return;
        var area = info.Work;
        int width = r.R - r.L, height = r.B - r.T;
        int x = vm.Data.Options.Position == "Bottom right" ? area.R - width - 22 : area.L + (area.R - area.L - width) / 2;
        int y = vm.Data.Options.Position == "Top centre" ? area.T + 20 : area.B - height - 22;
        SetWindowPos(hwnd, IntPtr.Zero, Math.Clamp(x, area.L, Math.Max(area.L, area.R - width)), Math.Clamp(y, area.T, Math.Max(area.T, area.B - height)), 0, 0, 0x15);
    }
}
