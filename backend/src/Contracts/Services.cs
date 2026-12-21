namespace Voice.Contracts;

public enum Destination { External, Setup, Assistant, Note }
public enum Stage { Idle, Starting, Listening, Speech, Processing, Inserting, Completed, Cancelled, Error, NoInput, NoModel, Review }
public sealed record State(Stage Stage = Stage.Idle, double Level = 0, string Notice = "", string Text = "",
    Destination Target = Destination.External, long Sequence = 0);
public sealed record Rule(string Trigger, string Output, string Language, bool Enabled, bool Snippet, bool AfterDelete = false);
public sealed record Options(string Input, string Model, string Language, bool Punctuation, bool Format,
    bool DetectSilence, string Performance, Rule[] Rules, string WritingMode = "Standard");
public sealed record Result(string Original, string Text, string Application, TimeSpan Duration, string Language = "");
public sealed record InputDevice(string Id, string Label);
public sealed record TextTarget(nint Window, int Process, string Application, int[] Element);
public interface IAudioDeviceService
{
    IReadOnlyList<InputDevice> Enumerate();
    IRecording Open(string id);
}
public interface IRecording : IDisposable
{
    void Start(Action<double> onLevel, Action onDisconnect);
    Task<float[]> StopAsync(CancellationToken token);
}
public readonly record struct SpeechResult(string Text, bool NeedsReview = false);
public interface ISpeechService
{
    // Optional local preparation after the input is open. No samples are passed.
    void Prepare(string verifiedPath, CancellationToken session) { }

    Task<string> RecognizeAsync(float[] audio16k, string path, string language, string performance, CancellationToken token);

    // Return the decision alongside this particular utterance so concurrent
    // or cancelled sessions cannot leak their review state to the next one.
    async Task<SpeechResult> RecognizeWithReviewAsync(float[] audio16k, string path, string language,
        string performance, CancellationToken token) =>
        new SpeechResult(await RecognizeAsync(audio16k, path, language, performance, token));
}
public interface ISpeechModelService
{
    Task<string?> ResolveAsync(string name, CancellationToken token);
    Task InstallAsync(string name, string? source, IProgress<int> progress, CancellationToken token);
}
public interface ITextInsertion
{
    TextTarget? Capture();
    bool TryInsert(TextTarget target, string text);
}
public interface IDictationService
{
    State Current { get; }
    event Action<State>? Changed;
    Task StartAsync(Options settings, Destination target, TextTarget? field, CancellationToken token);
    Task StopAsync(CancellationToken token);
    void Cancel();
    void Confirm(long sequence);
}
public sealed record WritingRequest(string Instruction, string Source, string Style);
public sealed record WritingResult(string Text, bool Truncated = false);
public interface IAssistantService : IDisposable
{
    bool Available { get; }
    Task<WritingResult> DraftAsync(WritingRequest input, CancellationToken token);
    void Release();
    void RemoveModel();
}

public interface ILocalStore : IDisposable
{
    byte[]? Read();
    void Replace(byte[] state);
}
