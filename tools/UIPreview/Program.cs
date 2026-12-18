using System.Windows;
using System.Windows.Input;
using DesktopUI;
namespace UIPreview;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var host = new DemoHost();
        using var shell = new Shell(host, new Dialogs());
        var main = new DesktopWindow(shell); app.MainWindow = main;
        var overlay = new ListeningWindow(shell);
        main.Closed += (_, _) => overlay.Close();
        main.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) shell.Run.Execute("Abort");
            if (e.Key == Key.F8) shell.Run.Execute("Record");
            if (e.Key == Key.F9) { var tray = TrayMenu.Create(shell, () => main.Activate(), main.Close); tray.PlacementTarget = main; tray.IsOpen = true; }
            if (e.Key == Key.F10) host.Cycle();
        };
        if (args is ["--smoke-test"])
        {
            main.WindowStartupLocation = WindowStartupLocation.Manual;
            main.Left = -30000; main.Top = -30000;
            main.ShowActivated = false; main.ShowInTaskbar = false; main.Opacity = 0;
            main.ContentRendered += (_, _) => main.Close();
        }
        return app.Run(main);
    }
}
