using System.Windows;
using System.Windows.Controls;
using Voice.Contracts;
using Voice.Core;
using Voice.Speech;

namespace Voice.App;

// Keep the same unmodified take for playback and both passes. No application
// history, keyboard insertion, clipboard, filesystem or HTTP dependency.
public sealed class HinglishTake : IDisposable
{
    float[] audio = [];
    public bool Ready => audio.Length > 0;
    public bool Quiet => !SpeechSignal.Audible(audio);
    public bool CanDecode => audio.Length >= 1600 && (!Quiet || SpeechSignal.CanRecoverQuiet(audio));

    public async Task RecordAsync(IAudioDeviceService devices, string id, Action<double> meter,
        Task stop, CancellationToken ct)
    {
        Dispose();
        ct.ThrowIfCancellationRequested();
        using var mic = devices.Open(id);
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mic.Start(meter, () => lost.TrySetResult());
        await Task.WhenAny(stop, lost.Task, Task.Delay(TimeSpan.FromSeconds(8), ct));
        ct.ThrowIfCancellationRequested();
        if (lost.Task.IsCompleted) throw new IOException("Microphone disconnected.");
        audio = await mic.StopAsync(ct);
        if (ct.IsCancellationRequested || lost.Task.IsCompleted)
        {
            Dispose();
            ct.ThrowIfCancellationRequested();
            throw new IOException("Microphone disconnected.");
        }
    }

    public Task PlayAsync(CancellationToken ct) => WindowsSpeech.ListenAsync(audio, ct);

    public async Task<SpeechResult> ReadAsync(ISpeechService engine, string modelPath, string mode, CancellationToken ct, string language = "Hinglish")
    {
        ct.ThrowIfCancellationRequested();
        if (!CanDecode) throw new InvalidOperationException("Too little sound.");
        var copy = audio.ToArray();
        try
        {
            return await SpeechSignal.DecodeAsync(engine, copy, modelPath, language, mode, Quiet, ct);
        }
        finally { Array.Clear(copy); }
    }

    public void Dispose()
    {
        Array.Clear(audio);
        audio = [];
    }
}

internal sealed class HinglishCheck : Window
{
    internal sealed record Choice(string Model, string Path, string Mode, string Language = "Hinglish");
    internal Choice? Selected { get; private set; }

    readonly HinglishTake take = new();
    readonly Button record = new() { Content = "Record sample" };
    readonly Button replay = new() { Content = "Play original", IsEnabled = false };
    readonly ProgressBar level = new() { Maximum = 1, Height = 6, Margin = new Thickness(0, 10, 0, 10) };
    readonly TextBlock status = new();
    readonly TextBlock[] readings = [new(), new()];
    readonly Button[] select = [new(), new()];
    TaskCompletionSource? stop;
    bool working, closed;

    internal HinglishCheck(IAudioDeviceService devices, ISpeechService engine, string id, string label,
        Choice first, Choice second, CancellationTokenSource op)
    {
        var ct = op.Token;
        Title = "Lilt · Hinglish voice check";
        Width = 620; Height = Math.Min(670, SystemParameters.WorkArea.Height);
        MinWidth = 400; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.MainWindow is Window parent && parent.IsVisible)
        {
            Owner = parent;
            if (parent.Content is FrameworkElement view)
            {
                Resources.MergedDictionaries.Add(new ResourceDictionary
                    { Source = new Uri("/DesktopUI;component/Styles/System.xaml", UriKind.Relative) });
                foreach (string key in new[] { "Paper", "Ink", "Sheet", "Line", "Muted", "Strong", "Inverse", "Accent" })
                    if (view.TryFindResource(key) is object brush) Resources[key] = brush;
                SetResourceReference(BackgroundProperty, "Paper");
                SetResourceReference(ForegroundProperty, "Ink");
            }
        }
        var stack = new StackPanel { Margin = new Thickness(26, 22, 26, 18) };
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        TextBlock Line(string value, string style)
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(StyleProperty, style);
            return text;
        }
        stack.Children.Add(Line("Hinglish voice check", "Heading"));
        stack.Children.Add(Line(label, "Label"));
        stack.Children.Add(Line("Say a sentence for up to 8 seconds. Play it back to check for missing words. Only your chosen setting is saved.", "Hint"));
        var tools = new WrapPanel();
        record.SetResourceReference(StyleProperty, "Primary");
        tools.Children.Add(record); tools.Children.Add(replay);
        stack.Children.Add(tools); stack.Children.Add(level);
        status.Text = "Press Record sample when you’re ready.";
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 0, 0, 16);
        stack.Children.Add(status);

        Choice[] choices = [first, second];
        for (int i = 0; i < choices.Length; i++)
        {
            var item = choices[i];
            var card = new Border();
            card.SetResourceReference(StyleProperty, "Panel");
            var row = new StackPanel();
            row.Children.Add(Line($"{item.Model}  ·  {item.Mode}", "Label"));
            var text = readings[i];
            text.Text = "No sample yet";
            text.FontSize = 16;
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 4, 0, 9);
            row.Children.Add(text);
            var use = select[i];
            use.Content = first.Model == second.Model ? $"Use {item.Mode}" : $"Use {item.Model}";
            use.HorizontalAlignment = HorizontalAlignment.Left;
            use.IsEnabled = false;
            use.Click += (_, _) => { Selected = item; Close(); };
            row.Children.Add(use); card.Child = row;
            stack.Children.Add(card);
        }
        var exit = new Button { Content = "Close and discard sample", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        stack.Children.Add(exit);
        var cancellation = ct.Register(() =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.InvokeAsync(() => { if (!closed && IsVisible) Close(); });
        });
        Closed += (_, _) =>
        {
            closed = true;
            cancellation.Dispose();
            op.Cancel();
            take.Dispose();
            foreach (var text in readings) text.Text = "";
        };

        bool[] available = new bool[2];
        void Busy(bool value)
        {
            working = value;
            replay.IsEnabled = !value && take.Ready;
            record.IsEnabled = !value;
            for (int i = 0; i < 2; i++) select[i].IsEnabled = !value && available[i];
        }

        replay.Click += async (_, _) =>
        {
            if (working || !take.Ready) return;
            Busy(true);
            status.Text = "Playing the original microphone audio…";
            try
            {
                await take.PlayAsync(ct);
                if (!closed) status.Text = "If words sound cut off, check the selected microphone in Settings → Audio.";
            }
            catch (Exception) { if (!closed) status.Text = "Couldn’t play audio. Check your Windows output device."; }
            finally { if (!closed) Busy(false); }
        };

        record.Click += async (_, _) =>
        {
            if (stop != null) { stop.TrySetResult(); record.IsEnabled = false; return; }
            if (working || closed) return;
            Array.Clear(available);
            Busy(true);
            foreach (var text in readings) text.Text = "Waiting for speech…";
            var signal = stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            record.Content = "Stop recording";
            record.IsEnabled = true;
            status.Text = "Listening… Press Stop recording when you finish.";
            var meter = new Progress<double>(r => { if (signal == stop && !closed) level.Value = SpeechSignal.Meter(r); });
            try
            {
                await take.RecordAsync(devices, id, ((IProgress<double>)meter).Report, signal.Task, ct);
                ct.ThrowIfCancellationRequested();
                stop = null; record.IsEnabled = false;
                level.Value = 0;
                if (!take.CanDecode)
                {
                    status.Text = "Too little sound. Check mute and the selected microphone in Settings → Audio.";
                    foreach (var text in readings) text.Text = "No clear signal";
                    return;
                }
                for (int i = 0; i < choices.Length; i++)
                {
                    var item = choices[i];
                    status.Text = $"Checking the same sample offline · {i + 1} of 2";
                    var result = await take.ReadAsync(engine, item.Path, item.Mode, ct, item.Language);
                    ct.ThrowIfCancellationRequested();
                    available[i] = !string.IsNullOrWhiteSpace(result.Text);
                    readings[i].Text = available[i] ? result.Text : "No words recognized";
                }
                status.Text = take.Quiet ? "Very quiet signal. Check your input volume and replay the sample."
                    : "Compare the raw words before dictionary changes. Choose a setting only if it sounds right.";
            }
            catch (Exception)
            {
                if (closed) return;
                status.Text = stop != null ? "Recording failed. Check your microphone and try again."
                    : "Couldn’t finish recognition. Check the installed model in Settings → Models.";
                for (int i = 0; i < 2; i++) if (!available[i]) readings[i].Text = "Unavailable";
            }
            finally
            {
                stop = null;
                if (closed) take.Dispose();
                else
                {
                    level.Value = 0;
                    record.Content = "Record again";
                    Busy(false);
                }
            }
        };
    }
}
