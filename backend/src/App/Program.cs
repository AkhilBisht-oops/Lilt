using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopUI;
using Voice.Core;
using Voice.Speech;
using Forms = System.Windows.Forms;

namespace Voice.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool smoke = args is ["--smoke-test"];
        using var single = new Mutex(true, @"Local\Lilt.Dictation.1" + (smoke ? ".Test" : ""), out var first);
        if (!first) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var ui = new DispatcherSynchronizationContext(app.Dispatcher);
        SynchronizationContext.SetSynchronizationContext(ui);
        using var quit = new CancellationTokenSource();
        // This workspace keeps its test data on D: without changing the installed app profile.
        string? localData = Environment.GetEnvironmentVariable("LILT_DATA_DIR");
        string folder = smoke ? Directory.CreateTempSubdirectory("VoiceHost-").FullName :
            !string.IsNullOrWhiteSpace(localData) && Path.IsPathFullyQualified(localData) ? localData :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lilt", "Voice");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var speech = new WindowsSpeech();
            using var models = new Models(Path.Combine(folder, "Models"), http);
            using var host = new Host(new LocalStore(folder), models, speech, speech, new FocusedText(), ui);
            using var vm = new Shell(host, new Dialogs());
            if (host.NeedsSetup) vm.Navigate("Setup");
            var main = new DesktopWindow(vm);
            app.MainWindow = main;
            var overlay = new ListeningWindow(vm);
            bool exit = false;
            using var tray = new Forms.NotifyIcon { Text = Product.Current.Name, Icon = System.Drawing.SystemIcons.Application };
            void Open()
            {
                main.Show();
                if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                main.Activate();
            }
            host.OpenWindow = Open;
            using var shortcut = smoke ? null : new GlobalShortcut(new WindowInteropHelper(main).EnsureHandle());
            using var noteShortcut = smoke ? null : new GlobalShortcut(new WindowInteropHelper(main).Handle, 144);
            NotePreview? preview = null;
            host.Notes.Ready += draft =>
            {
                var view = preview = new NotePreview(host.Current.Options.Style, draft, host.Notes.Decide);
                view.Closed += (_, _) => preview = null;
                view.Show();
            };
            host.Notes.Closed += () => preview?.Close();
            host.OpenNotes = () =>
            {
                string instructions = host.NeedsSetup ? "Finish setup to enable Hinglish notes." :
                    host.NotesRegistered ? $"Press {Host.NotesKey} to start a Hinglish note and again to review. Only Save note adds it here." :
                    $"{Host.NotesKey} is in use. Free the shortcut and restart Lilt.";
                new NotePreview(host.Current.Options.Style, host.RecentNotes(), instructions) { Owner = main }.ShowDialog();
            };
            if (noteShortcut != null)
            {
                host.NoteShortcut = noteShortcut;
                noteShortcut.Pressed += async () => await host.OnNoteShortcutAsync();
            }
            if (shortcut != null)
            {
                host.Shortcut = shortcut;
                shortcut.Pressed += async () => await host.OnShortcutAsync();
                shortcut.Released += async () => await host.OnShortcutAsync(true);
                tray.MouseClick += (_, e) => app.Dispatcher.InvokeAsync(() =>
                {
                    if (e.Button == Forms.MouseButtons.Left) { Open(); return; }
                    if (e.Button != Forms.MouseButtons.Right) return;
                    var menu = TrayMenu.Create(vm, Open, () => { exit = true; main.Close(); });
                    menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                    menu.IsOpen = true;
                });
                tray.Visible = true;
            }
            var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            refresh.Tick += (_, _) => host.RefreshAvailability();
            main.Closing += (_, e) =>
            {
                if (!smoke && !exit && host.Current.Options.Tray) { e.Cancel = true; main.Hide(); }
            };
            main.Closed += (_, _) => { refresh.Stop(); quit.Cancel(); tray.Visible = false; host.Notes.Cancel(); overlay.Close(); };
            main.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape && host.Active) { vm.Run.Execute("Abort"); e.Handled = true; }
            };
            main.Loaded += async (_, _) =>
            {
                try
                {
                    await host.InitializeAsync(quit.Token);
                    if (!smoke) refresh.Start();
                }
                catch (OperationCanceledException) { }
                catch { app.Shutdown(3); }
            };
            if (smoke)
            {
                main.ShowActivated = false; main.ShowInTaskbar = false; main.Opacity = 0;
                main.ContentRendered += (_, _) => main.Close();
            }
            return app.Run(main);
        }
        catch (Exception)
        {
            if (!smoke) MessageBox.Show("Could not start the local application. Check access to your profile and audio settings.",
                Product.Current.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            if (smoke)
            {
                var path = Path.Combine(folder, "voice.db");
                if (File.Exists(path)) File.Delete(path);
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
    }
}
