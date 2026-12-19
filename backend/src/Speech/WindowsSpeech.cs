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
        volatile bool closing;
        public Capture(string id)
        {
            using var devices = new MMDeviceEnumerator();
            endpoint = devices.GetDevice(id);
            try { device = new WasapiCapture(endpoint) { WaveFormat = new WaveFormat(16000, 16, 1) }; }
            catch { endpoint.Dispose(); throw; }
        }
        public void Start(Action<double> onLevel, Action onDisconnect)
        {
            device.DataAvailable += (_, e) =>
            {
                if (closing) return;
                lock (sync)
                {
                    if (closing) return;
                    var (written, rms) = Pcm.Decode(e.Buffer.AsSpan(0, e.BytesRecorded), samples.AsSpan(count));
                    count += written;
                    onLevel(rms);
                }
            };
            device.RecordingStopped += (_, e) =>
            {
                if (!closing) onDisconnect();
                if (e.Exception == null) stopped.TrySetResult();
                else stopped.TrySetException(new IOException("Audio input stopped."));
            };
            device.StartRecording();
        }
        public async Task<float[]> StopAsync(CancellationToken token)
        {
            closing = true;
            device.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            lock (sync) return samples[..count];
        }
        public void Dispose()
        {
            closing = true;
            try { device.Dispose(); } finally { endpoint.Dispose(); lock (sync) Array.Clear(samples); }
        }
    }
    public Task<string> RecognizeAsync(float[] audio16k, string path, string language, string performance, CancellationToken token)
        => Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            using var factory = WhisperFactory.FromPath(path);
            int max = performance switch { "Efficient" => 2, "Accuracy" => 8, _ => 4 };
            await using var processor = factory.CreateBuilder()
                .WithLanguage(language switch { "English" => "en", "Hindi" => "hi", "Hinglish" => "auto", _ => throw new ArgumentException() })
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, max))
                .Build();
            var transcript = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(audio16k, token))
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(segment.Text)) transcript.Append(segment.Text.Trim()).Append(' ');
            }
            return transcript.ToString().Trim();
        }, token);
#else
    public static bool Compiled => false;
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
