using Voice.Contracts;
#if SPEECH
using NAudio.Wave;
using NAudio.CoreAudioApi;
using Whisper.net;
using System.Text;
#endif

namespace Voice.Speech;

// A dependency-free build is useful for headless storage and UI tests. It never synthesizes results.
public sealed class WindowsSpeech : IAudioDeviceService, ISpeechService
{
#if SPEECH
    public static bool Compiled => true;
    public IReadOnlyList<InputDevice> Enumerate()
    {
        using var devices = new MMDeviceEnumerator();
        var inputs = new List<InputDevice>();
        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (d)
            {
                var label = d.FriendlyName;
                int n = 2;
                while (inputs.Any(a => a.Label == label)) label = $"{d.FriendlyName} ({n++})";
                inputs.Add(new(d.ID, label));
            }
        }
        return inputs;
    }
    public IRecording Open(string id) => new Capture(id);

    sealed class Capture : IRecording
    {
        readonly MMDevice endpoint;
        readonly WasapiCapture device;
        readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly object sync = new();
        readonly float[] samples = new float[16000 * 120];
        int count;
        volatile bool stopping, discarded;
        public Capture(string id)
        {
            using var devices = new MMDeviceEnumerator();
            endpoint = devices.GetDevice(id);
            try { device = new WasapiCapture(endpoint, false, 40) { WaveFormat = new WaveFormat(16000, 16, 1) }; }
            catch { endpoint.Dispose(); throw; }
        }
        public void Start(Action<double> onLevel, Action onDisconnect)
        {
            device.DataAvailable += (_, e) =>
            {
                // StopRecording requests a stop. An in-flight packet still belongs
                // to this session until RecordingStopped. Cancel discards it.
                lock (sync)
                {
                    if (discarded) return;
                    var (written, rms) = Pcm.Decode(e.Buffer.AsSpan(0, e.BytesRecorded), samples.AsSpan(count));
                    count += written;
                    if (!stopping) onLevel(rms);
                }
            };
            device.RecordingStopped += (_, e) =>
            {
                if (!stopping) onDisconnect();
                if (e.Exception == null) stopped.TrySetResult();
                else stopped.TrySetException(new IOException("Audio input stopped."));
            };
            device.StartRecording();
        }
        public async Task<float[]> StopAsync(CancellationToken token)
        {
            stopping = true;
            device.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            lock (sync) return samples[..count];
        }
        public void Dispose()
        {
            stopping = discarded = true;
            try { device.Dispose(); } finally { endpoint.Dispose(); lock (sync) Array.Clear(samples); }
        }
    }
    // A new processor per utterance keeps language, callbacks and decode state
    // separate. Only model weights can be reused. No audio is kept here.
    readonly SemaphoreSlim decoding = new(1, 1);
    readonly object cacheLock = new();
    WhisperFactory? idle;
    string? idlePath;
    Timer? eviction;
    long generation;
    public int ModelLoadCount { get; private set; }
    public bool HasIdleModel { get { lock (cacheLock) return idle != null; } }

    void ClearIdle()
    {
        eviction?.Dispose();
        eviction = null;
        idlePath = null;
        idle?.Dispose();
        idle = null;
    }

    // Keep the timer closure outside RecognizeAsync so it cannot capture the
    // request, audio buffer, or cancellation token while the model is idle.
    Timer StartEviction(long lease) => new(_ =>
    {
        lock (cacheLock)
        {
            if (generation == lease) ClearIdle();
        }
    }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);

    public void ReleaseModel()
    {
        lock (cacheLock)
        {
            // A running decode owns its factory until its processor is disposed.
            // Invalidate its permission to return the model to the idle slot.
            generation++;
            ClearIdle();
        }
    }

    public Task<string> RecognizeAsync(float[] audio16k, string path, string language, string performance, CancellationToken token)
        => Task.Run(async () =>
        {
            await decoding.WaitAsync(token);
            WhisperFactory? factory = null;
            try
            {
                token.ThrowIfCancellationRequested();
                long lease;
                lock (cacheLock)
                {
                    lease = ++generation;
                    if (string.Equals(idlePath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        factory = idle;
                        idle = null;
                    }
                    ClearIdle();
                }
                if (factory == null)
                {
                    factory = WhisperFactory.FromPath(path);
                    ModelLoadCount++;
                }
                token.ThrowIfCancellationRequested();
                string text = await DecodeAsync(factory, audio16k, language, performance, token);
                token.ThrowIfCancellationRequested();
                lock (cacheLock)
                {
                    if (generation == lease)
                    {
                        eviction = StartEviction(lease);
                        idlePath = path;
                        idle = factory;
                        factory = null;
                    }
                }
                return text;
            }
            finally
            {
                try { factory?.Dispose(); }
                finally { decoding.Release(); }
            }
        }, token);

    static async Task<string> DecodeAsync(WhisperFactory factory, float[] audio16k, string language,
        string performance, CancellationToken token)
    {
        int max = performance switch { "Efficient" => 2, "Accuracy" => 8, _ => 4 };
        var builder = factory.CreateBuilder()
            .WithLanguage(language switch { "English" => "en", "Hindi" => "hi", "Hinglish" => "auto", _ => throw new ArgumentException() })
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, max))
            .WithTemperature(0f);
        if (performance != "Efficient")
            builder.WithBeamSearchSamplingStrategy(beam => beam.WithBeamSize(performance == "Accuracy" ? 5 : 3));
        await using var processor = builder.Build();
        var transcript = new StringBuilder();
        // Very short commands can be shorter than a decoder window.
        // Pad in memory, without extending capture beyond key release.
        float[]? padded = null;
        try
        {
            if (audio16k.Length < 24000)
            {
                padded = new float[32000];
                audio16k.CopyTo(padded, 3200);
            }
            await foreach (var segment in processor.ProcessAsync(padded ?? audio16k, token))
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(segment.Text)) transcript.Append(segment.Text.Trim()).Append(' ');
            }
            return transcript.ToString().Trim();
        }
        finally { if (padded != null) Array.Clear(padded); }
    }
#else
    public static bool Compiled => false;
    public int ModelLoadCount => 0;
    public bool HasIdleModel => false;
    public void ReleaseModel() { }
    public IReadOnlyList<InputDevice> Enumerate()=>[];
    public IRecording Open(string id)=>throw new NotSupportedException("Speech components excluded from this build.");
    public Task<string> RecognizeAsync(float[] audio16k,string path,string language,string performance,CancellationToken token)
        =>throw new NotSupportedException("Speech components excluded from this build.");
#endif
}
public static class Pcm
{
    public static (int Written, double Rms) Decode(ReadOnlySpan<byte> bytes, Span<float> samples)
    {
        int count = Math.Min(bytes.Length / 2, samples.Length);
        double power = 0;
        for (int i = 0; i < count; i++)
        {
            float value = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(2 * i, 2)) / 32768f;
            samples[i] = value;
            power += value * value;
        }
        return (count, count == 0 ? 0 : Math.Sqrt(power / count));
    }
}
