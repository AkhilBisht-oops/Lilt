using Voice.Contracts;
using System.Diagnostics;

namespace Voice.Core;

// Commands and terminal states run on the owning context. Device callbacks only enqueue level samples.
public sealed class Dictation : IDictationService, IDisposable
{
    readonly IAudioDeviceService audio;
    readonly ISpeechService speech;
    readonly ISpeechModelService models;
    readonly ITextInsertion insertion;
    readonly Action<Result> remember;
    readonly SynchronizationContext context;
    CancellationTokenSource? active;
    IRecording? recording;
    Options? options;
    TextTarget? field;
    Destination target;
    Result? pending;
    long sequence;
    bool disposed;
    public State Current { get; private set; } = new();
    public bool UneditedAssistantSpeech { get; private set; }
    public event Action<State>? Changed;

    public Dictation(IAudioDeviceService audio, ISpeechService speech, ISpeechModelService models,
        ITextInsertion insertion, Action<Result> remember, SynchronizationContext context)
    {
        this.audio = audio; this.speech = speech; this.models = models;
        this.insertion = insertion; this.remember = remember; this.context = context;
    }
    void Publish(Stage stage, string notice = "", string text = "", double level = 0)
    {
        Current = new State(stage, level, notice, text, target, ++sequence);
        Changed?.Invoke(Current);
    }
    void Release()
    {
        var old = active;
        active = null;
        old?.Cancel();
        old?.Dispose();
        recording?.Dispose();
        recording = null; options = null; field = null; pending = null;
    }
    void Fail(Stage stage, string message)
    {
        Release();
        Publish(stage, message);
    }
    public async Task StartAsync(Options settings, Destination destination, TextTarget? original, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (active != null || pending != null) return;
        target = destination;
        UneditedAssistantSpeech = false;
        if (string.IsNullOrEmpty(settings.Input)) { Fail(Stage.NoInput, "Choose an available microphone in Audio."); return; }
        var op = active = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(op.Token, token);
        var ct = linked.Token;
        Publish(Stage.Starting);
        try
        {
            var path = await models.ResolveAsync(settings.Model, ct);
            if (active != op) return;
            ct.ThrowIfCancellationRequested();
            if (path == null) { Fail(Stage.NoModel, "Download or import a verified model in Settings."); return; }
            options = settings with { Model = path };
            field = original;
            recording = audio.Open(settings.Input);
            var timer = Stopwatch.StartNew();
            var gate = new SilenceGate();
            recording.Start(level =>
            {
                var stamp = timer.Elapsed;
                context.Post(_ =>
                {
                    if (op != active || Current.Stage is not (Stage.Listening or Stage.Speech)) return;
                    bool stop = destination == Destination.Assistant
                        ? gate.EndOfRequest(level, stamp)
                        : gate.Observe(level, stamp, settings.DetectSilence);
                    Publish(level >= SpeechSignal.Floor ? Stage.Speech : Stage.Listening, level: SpeechSignal.Meter(level));
                    if (stop) _ = StopAsync(CancellationToken.None);
                }, null);
            }, () => context.Post(_ =>
            {
                if (op == active && Current.Stage is Stage.Listening or Stage.Speech)
                    Fail(Stage.NoInput, "The microphone disconnected. Choose an input and retry.");
            }, null));
            // Start the heavyweight worker in parallel with capture. A failed
            // preparation still leaves the ordinary recognition path available.
            if (active != op) return;
            if (Path.GetFileName(path).Equals(Models.Tara.File, StringComparison.OrdinalIgnoreCase))
                speech.Prepare(path, op.Token);
            Publish(Stage.Listening);
            if (destination == Destination.Assistant) _ = LimitAssistantAsync(op, gate);
        }
        catch (OperationCanceledException) { if (active == op) Cancel(); }
        catch (Exception)
        {
            if (active == op) Fail(recording == null && options == null ? Stage.NoModel : Stage.NoInput,
            options == null ? "Cannot open this model. Reinstall it." : "Check the input device and Windows microphone permissions.");
        }
    }
    async Task LimitAssistantAsync(CancellationTokenSource op, SilenceGate gate)
    {
        // A stalled device or continuous noise must not leave the mic on or
        // submit a partial command. Only a normal pause finishes a request.
        var token = op.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            CheckLimit(false);
            await Task.Delay(TimeSpan.FromSeconds(35), token).ConfigureAwait(false);
            CheckLimit(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        void CheckLimit(bool final) => context.Post(_ =>
        {
            if (op != active || Current.Stage is not (Stage.Listening or Stage.Speech)) return;
            if (final || !gate.HeardSpeech)
                Fail(Stage.NoInput, final ? "No clear pause. Try a shorter request in a quieter place."
                    : "I didn’t hear a request. Check your microphone and try again.");
        }, null);
    }

    public async Task StopAsync(CancellationToken token)
    {
        if (Current.Stage is not (Stage.Listening or Stage.Speech) || recording == null || active == null) return;
        var op = active;
        var config = options!;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, op.Token);
        var ct = linked.Token;
        Publish(Stage.Processing);
        float[]? samples = null;
        try
        {
            samples = await recording.StopAsync(ct);
            if (active != op) return;
            recording.Dispose(); recording = null;
            if (samples.Length == 0)
            { Fail(Stage.NoInput, "No audio arrived. Reconnect the microphone and select it again."); return; }
            bool faint = !SpeechSignal.Audible(samples);
            if (samples.Length < 1600 || (faint && (config.Language is not ("Hindi" or "Hinglish" or Models.Roman) || !SpeechSignal.CanRecoverQuiet(samples))))
            { Fail(Stage.Error, "Too little sound. Check mute and input volume, then speak after the meter starts."); return; }
            var recognition = await SpeechSignal.DecodeAsync(speech, samples, config.Model, config.Language,
                config.Performance, faint, ct);
            string raw = recognition.Text;
            if (active != op) return;
            ct.ThrowIfCancellationRequested();
            string text = target == Destination.Note ? raw : Formatting.Transform(raw, config);
            if (string.IsNullOrWhiteSpace(text))
            {
                if (config.WritingMode == "Intelligent" && !string.IsNullOrWhiteSpace(raw))
                { Fail(Stage.Cancelled, "Nothing left after speech cleanup. No text inserted."); return; }
                if (Path.GetFileName(config.Model) == Models.Tara.File)
                { Fail(Stage.Error, "Tara recognized no words. Check the microphone and selected language."); return; }
                Fail(Stage.Error, config.Language switch
                {
                    "Hindi" => "No Hindi words recognized. Check the microphone in Audio and the active Hindi model in Models.",
                    "Hinglish" => "No words recognized. Check the microphone in Audio and select Roman Hinglish in Models for mixed sentences.",
                    _ => "No words recognized. Check the language or try Whisper Small in Settings → Models."
                });
                return;
            }
            string reviewReason = faint
                ? "The microphone was very quiet. Check the text and input volume before copying."
                : recognition.NeedsReview ? "Some words are uncertain. Check the text before copying or cancel and dictate again." : "";
            if (target == Destination.External)
            {
                var item = new Result(raw, text, field?.Application ?? "Review", TimeSpan.FromSeconds(samples.Length / 16000d), config.Language);
                if (reviewReason.Length != 0)
                {
                    Release(); pending = item;
                    Publish(Stage.Review, reviewReason, text);
                    return;
                }
                if (field != null) Publish(Stage.Inserting);
                ct.ThrowIfCancellationRequested();
                if (field == null || !insertion.TryInsert(field, text))
                {
                    Release(); pending = item;
                    Publish(Stage.Review, "No verified text field. Confirm to copy the text to the clipboard.", text);
                    return;
                }
                Release();
                Finish(item);
            }
            else
            {
                Release();
                // Never treat a changed or low-confidence transcript as an instruction.
                static string Spoken(string s) => s.Trim().TrimEnd('.', '!', '।').TrimEnd();
                UneditedAssistantSpeech = target == Destination.Assistant && reviewReason.Length == 0 &&
                    Spoken(raw).Equals(Spoken(text), StringComparison.OrdinalIgnoreCase);
                if (target == Destination.Note)
                {
                    // Only the dedicated preview may retain the unconfirmed transcript.
                    Current = new State(Stage.Completed, Notice: reviewReason, Target: target, Sequence: ++sequence);
                    Changed?.Invoke(Current with { Text = text });
                }
                else Publish(Stage.Completed, reviewReason, text);
            }
        }
        catch (OperationCanceledException) { if (active == op) Cancel(); }
        catch (Exception)
        {
            if (active == op) Fail(Stage.Error, Path.GetFileName(config.Model) == Models.Tara.File
                ? "Tara could not transcribe. Check available memory and run InstallTara.ps1 to verify its local runtime."
                : "Transcription failed. Check the microphone, speech runtime and model.");
        }
        finally { if (samples != null) Array.Clear(samples); }
    }
    public void Confirm(long id)
    {
        if (pending == null || id != Current.Sequence || Current.Stage != Stage.Review)
            throw new InvalidOperationException("Review changed or expired.");
        var item = pending; pending = null;
        Finish(item);
    }
    void Finish(Result item)
    {
        try { remember(item); Publish(Stage.Completed); }
        catch { Publish(Stage.Completed, "Text delivered. Local history could not be updated."); }
    }
    public void Cancel()
    {
        if (active == null && pending == null) return;
        Release(); Publish(Stage.Cancelled);
    }
    public void ForgetAssistantInput()
    {
        if (target == Destination.Assistant && Current.Stage == Stage.Completed && active == null)
            Publish(Stage.Idle);
    }
    public void Dispose() { disposed = true; Release(); }
}
