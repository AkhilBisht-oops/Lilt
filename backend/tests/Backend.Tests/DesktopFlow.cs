using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    sealed class LocalImport(string path) : IDialogs
    {
        public bool Confirm(string question) => false;
        public string? PickFile(Request purpose) => purpose == Request.ImportModel ? path : null;
    }

    // Exercise the production WPF shell on an STA. Use a private profile, fixed public audio,
    // a non-registering shortcut probe and a non-injecting destination.
    static Task DesktopFlow(string wave, string model)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { RunDesktopFlow(wave, model); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    static void RunDesktopFlow(string wave, string model)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var ui = new DispatcherSynchronizationContext(app.Dispatcher);
        SynchronizationContext.SetSynchronizationContext(ui);
        var folder = Directory.CreateTempSubdirectory("LiltSetup-").FullName;
        using var http = new HttpClient();
        using var models = new Models(folder, http);
        var device = new Fixture { Playback = ReadSample(wave) };
        var shortcut = new ShortcutProbe();
        try
        {
            using var host = new Host(new LocalStore(folder), models, device, new WindowsSpeech(), device, ui) { Shortcut = shortcut };
            using var vm = new Shell(host, new LocalImport(model));
            vm.Navigate("Setup");
            var window = new DesktopWindow(vm) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            Exception? error = null;
            window.ContentRendered += async (_, _) =>
            {
                try
                {
                    await host.InitializeAsync(default);
                    Check(vm.Title == "Setup" && !vm.Preview && host.NeedsSetup, "first run is genuine setup");
                    for (int step = 1; step <= 5; step++)
                    {
                        await vm.RunAsync("Next");
                        Check(vm.Step == step, "setup step " + step);
                    }
                    await vm.RunAsync("Next");
                    Check(vm.Step == 5 && shortcut.Registrations == 0, "setup requires a model");
                    await vm.RunAsync("ImportModel");
                    Check(vm.Installed.Contains(Models.Tiny.Name), "setup recognized local installation");
                    await vm.RunAsync("Next");
                    await vm.RunAsync("Next");
                    Check(vm.Step == 7 && vm.Options.Microphone == "Fixture", "sample uses selected input");
                    await vm.RunAsync("Record");
                    Check(vm.Live.Recording && shortcut.Registrations == 0, "setup records without hotkey");
                    await vm.RunAsync("Record");
                    Check(vm.Live.Phase == Phase.Completed && WordEdits(Reference, vm.SampleText) <= 5, "text reached setup UI");
                    Check(vm.Data.History.Count == 0 && device.Inserted == 0, "setup transcript stayed private");
                    await vm.RunAsync("Next");
                    shortcut.RejectNext = true;
                    await vm.RunAsync("Next");
                    Check(vm.Step == 8 && host.NeedsSetup && vm.Live.Phase == Phase.Error, "shortcut collision blocks finish");
                    vm.Options.Shortcut = "Ctrl+Alt+F9";
                    vm.Options.Hold = true;
                    await vm.RunAsync("Next");
                    Check(vm.Title == "Home" && !host.NeedsSetup && shortcut.Hold, "finish after changing shortcut");
                    await host.OnShortcutAsync();
                    await host.OnShortcutAsync();
                    Check(vm.Live.Recording, "hold ignores repeated keydown");
                    var processing = host.OnShortcutAsync(true);
                    Check(vm.Live.Phase == Phase.Processing, "key release ends hold");
                    await vm.RunAsync("Abort");
                    await processing;
                    Check(vm.Live.Phase == Phase.Cancelled && device.Inserted == 0 && !host.Active, "abort during recognition");
                    await vm.RunAsync("Pause");
                    await host.OnShortcutAsync();
                    Check(vm.Live.Paused && !vm.Live.Recording, "paused shortcut cannot open device");
                    await vm.RunAsync("Pause");
                    await host.OnShortcutAsync();
                    Check(vm.Live.Recording, "shortcut after resume");
                    await vm.RunAsync("Abort");
                }
                catch (Exception ex) { error = ex; }
                finally { window.Close(); }
            };
            app.Run(window);
            if (error != null) throw new InvalidOperationException("Windows setup integration failed.", error);
            Check(!host.NeedsSetup && !host.Active, "completed and idle after setup");
        }
        finally
        {
            models.RemoveInstalled();
            File.Delete(Path.Combine(folder, "voice.db"));
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}
