using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Voice.App;
using Voice.Contracts;

namespace Backend.Tests;

// Opt-in integration check. Only a physical or operator-initiated shortcut can request a delivery.
// Default target is the child receiver. External checks require explicit opt-in and named fixtures.
static class FieldCheck
{
    const string Chord = "Ctrl+Shift+F11";
    const string Sample = "Hello नमस्ते";
    const string Fixture = "LiltFieldCheck";
    static bool Allowed(TextTarget? target, int child, bool external)
    {
        if (target == null) return false;
        if (target.Process == child) return true;
        if (!external) return false;
        try
        {
            var title = AutomationElement.FromHandle(target.Window).Current.Name;
            var focus = AutomationElement.FocusedElement;
            if (focus == null || !target.Element.SequenceEqual(focus.GetRuntimeId())) return false;
            return target.Application.ToLowerInvariant() switch
            {
                "chrome" or "msedge" => title.StartsWith(Fixture + " - ", StringComparison.Ordinal)
                    && focus.Current.Name == "Lilt test input",
                "notepad" => (title == Fixture + " - Notepad" || title == Fixture + ".txt - Notepad") &&
                    focus.Current.ControlType == ControlType.Document,
                _ => false
            };
        }
        catch { return false; }
    }
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--field-receiver"]) { Receiver(); return; }
        if (args.Length != 0) return;
        try { Run(); }
        catch (Exception) { MessageBox.Show("Could not start the test. Check that Ctrl+Shift+F11 is free.", "Dictation field check"); }
    }
    public static void Run()
    {
        using var source = new HwndSource(new HwndSourceParameters("Dictation field check") { WindowStyle = 0 });
        using var shortcut = new GlobalShortcut(source.Handle);
        if (!shortcut.Set(Chord, false)) throw new InvalidOperationException(Chord + " is unavailable.");
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(FieldCheck).Assembly.Location);
        start.ArgumentList.Add("--field-receiver");
        using var receiver = Process.Start(start)!;
        var dispatcher = Dispatcher.CurrentDispatcher;
        bool external = false;
        receiver.OutputDataReceived += (_, e) => dispatcher.InvokeAsync(() => external = e.Data == "allow");
        receiver.BeginOutputReadLine();
        receiver.EnableRaisingEvents = true;
        receiver.Exited += (_, _) => dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        var insertion = new FocusedText();
        TextTarget? armed = null;
        bool sending = false;
        void Status(string message)
        {
            try { receiver.StandardInput.WriteLine(message); }
            catch (IOException) { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
        }
        shortcut.Pressed += async () =>
        {
            if (sending || receiver.HasExited) return;
            if (armed == null)
            {
                var field = insertion.Capture();
                if (!Allowed(field, receiver.Id, external))
                {
                    Status(field == null ? "Blocked. No writable test field." : "Blocked. Outside the selected test fixtures.");
                    return;
                }
                armed = field;
                Status("Ready. Press the shortcut again to test delivery.");
                return;
            }
            var original = armed;
            armed = null;
            sending = true;
            try
            {
                await Task.Delay(450); // allow the operator to release the shortcut modifiers
                bool sent = !receiver.HasExited && Allowed(original, receiver.Id, external) && insertion.TryInsert(original, Sample);
                Status(sent ? "Sent. Check the text in the field." : "Blocked. Focus changed or delivery unavailable.");
            }
            finally { sending = false; }
        };
        if (!receiver.HasExited) Dispatcher.Run();
    }

    public static void Receiver()
    {
        var app = new Application();
        var panel = new StackPanel { Margin = new Thickness(24) };
        var window = new Window
        {
            Title = "Dictation field check", Width = 510, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel, FontSize = 16
        };
        void Label(string text) => panel.Children.Add(new TextBlock
            { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 5) });
        Label($"Focus a field. Press {Chord} twice to insert “{Sample}”. Change fields between presses to test refusal.");
        Label("Editable field");
        var edit = new TextBox();
        panel.Children.Add(edit);
        Label("Second field");
        panel.Children.Add(new TextBox());
        Label("Read only");
        panel.Children.Add(new TextBox { IsReadOnly = true, Text = "This field must stay unchanged." });
        Label("Password field • Leave empty");
        panel.Children.Add(new PasswordBox());
        using var signal = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        var fixtures = new CheckBox { Content = "Also allow LiltFieldCheck browser and Notepad tests", Margin = new Thickness(0, 14, 0, 0) };
        fixtures.Click += (_, _) => signal.WriteLine(fixtures.IsChecked == true ? "allow" : "deny");
        panel.Children.Add(fixtures);
        var status = new TextBlock { Text = "Waiting for the shortcut.", Margin = new Thickness(0, 18, 0, 0), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        window.Loaded += async (_, _) =>
        {
            try
            {
                using var stream = Console.OpenStandardInput();
                using var input = new StreamReader(stream);
                while (await Task.Run(input.ReadLine) is { } message) status.Text = message;
            }
            catch (IOException) { }
            window.Close();
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) window.Close(); };
        app.Run(window);
    }
}
