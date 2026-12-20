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
    // A short, explicit local playback of the unprocessed microphone take.
    // Use the same 16 kHz mono format as capture. Nothing is written to disk.
    public static async Task ListenAsync(float[] samples, CancellationToken ct)
    {
#if SPEECH
        ct.ThrowIfCancellationRequested();
        byte[] pcm = new byte[checked(samples.Length * 2)];
        try
        {
            for (int i = 0; i < samples.Length; i++)
            {
                short sample = (short)Math.Clamp((int)(samples[i] * 32768f), -32768, 32767);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), sample);
            }
            using var stream = new MemoryStream(pcm, writable: false);
            using var source = new RawSourceWaveStream(stream, new WaveFormat(16000, 16, 1));
            using var output = new WasapiOut();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, e) =>
            {
                if (e.Exception != null) done.TrySetException(e.Exception);
                else done.TrySetResult();
            };
            output.Init(source);
            ct.ThrowIfCancellationRequested();
            output.Play();
            try { await done.Task.WaitAsync(TimeSpan.FromSeconds(15), ct); }
            finally { output.Stop(); }
        }
        finally { Array.Clear(pcm); }
#else
        await Task.CompletedTask;
        throw new NotSupportedException();
#endif
    }

    // Optional local-only language probe. The host supplies only verified paths.
    public Func<CancellationToken, Task<string?>>? ResolveProbe { get; set; }
    public int ProbeLoads { get; private set; }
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
    Tara? tara;
    public string TaraDevice { get; private set; } = "";
    public bool TaraGraph { get; private set; }
    string? idlePath;
    Timer? eviction;
    long generation;
    public int ModelLoadCount { get; private set; }
    public bool HasIdleModel { get { lock (cacheLock) return idle != null || tara != null; } }

    void ClearIdle()
    {
        eviction?.Dispose();
        eviction = null;
        tara?.Dispose();
        tara = null;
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

    public void Prepare(string verifiedPath, CancellationToken session)
    {
        if (!TaraOutput.IsModel(verifiedPath) || session.IsCancellationRequested || !decoding.Wait(0)) return;
        long lease;
        lock (cacheLock)
        {
            if (tara != null || idle != null) { decoding.Release(); return; }
            lease = ++generation;
        }

        // Startup only creates the process. The worker loads weights before
        // reading its pipe while the user speaks. Stop waits for the process
        // handle via the existing decoder gate, never for a second load.
        _ = Task.Run(() =>
        {
            Tara? pending = null;
            try
            {
                if (session.IsCancellationRequested) return;
                pending = new Tara(verifiedPath);
                lock (cacheLock)
                {
                    if (generation != lease || session.IsCancellationRequested) return;
                    eviction = StartEviction(lease);
                    tara = pending;
                    pending = null;
                    ModelLoadCount++;
                }
                // Cancellation or silence releases an unused worker. A real
                // decode advances generation before taking ownership of it.
                session.Register(() =>
                {
                    lock (cacheLock)
                        if (generation == lease) { generation++; ClearIdle(); }
                });
            }
            catch (Exception)
            {
                // Preparation is optional. Retry at Stop for normal reporting.
            }
            finally
            {
                try { pending?.Dispose(); }
                finally { decoding.Release(); }
            }
        });
    }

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

    public async Task<string> RecognizeAsync(float[] audio16k, string path, string language, string performance, CancellationToken token)
        => (await RecognizeWithReviewAsync(audio16k, path, language, performance, token)).Text;

    public Task<SpeechResult> RecognizeWithReviewAsync(float[] audio16k, string path, string language,
        string performance, CancellationToken token)
        => Task.Run(async () =>
        {
            await decoding.WaitAsync(token);
            WhisperFactory? factory = null;
            Tara? worker = null;
            try
            {
                token.ThrowIfCancellationRequested();
                long lease;
                lock (cacheLock)
                {
                    lease = ++generation;
                    if (tara != null && string.Equals(tara.PathName, path, StringComparison.OrdinalIgnoreCase))
                    {
                        worker = tara;
                        tara = null;
                    }
                    if (string.Equals(idlePath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        factory = idle;
                        idle = null;
                    }
                    ClearIdle();
                }
                if (TaraOutput.IsModel(path))
                {
                    if (worker == null)
                    {
                        worker = new Tara(path);
                        ModelLoadCount++;
                    }
                    var transcript = await worker.DecodeAsync(audio16k, language, performance, token);
                    token.ThrowIfCancellationRequested();
                    lock (cacheLock)
                    {
                        TaraDevice = worker.Device;
                        TaraGraph = worker.Graph;
                        if (generation == lease)
                        {
                            eviction = StartEviction(lease);
                            tara = worker;
                            worker = null;
                        }
                    }
                    return transcript;
                }
                if (factory == null)
                {
                    factory = WhisperFactory.FromPath(path);
                    ModelLoadCount++;
                }
                token.ThrowIfCancellationRequested();
                // The mixed-language specialist handles a whole sentence in one pass.
                // A multilingual model still detects a language per clause.
                SpeechResult result;
                if (language == "Hinglish")
                    result = Pcm.RomanModel(path)
                        ? await DecodeRomanAsync(factory, path, audio16k, performance, token)
                        : new SpeechResult(await DecodeMixedAsync(factory, path, audio16k, performance, token));
                else if (language == "Hindi" && Pcm.HindiBase(path))
                    result = await DecodeHindiAsync(factory, path, audio16k, performance, token);
                else
                    result = new SpeechResult((await DecodeAsync(factory, path, audio16k, language, performance, token)).Text);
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
                return result;
            }
            finally
            {
                try { worker?.Dispose(); factory?.Dispose(); }
                finally { decoding.Release(); }
            }
        }, token);

    async Task<string> DecodeMixedAsync(WhisperFactory factory, string path, float[] audio, string performance, CancellationToken token)
    {
        // Running the large encoder once just for language identification can
        // cost more than the transcription. Prefer an already installed Tiny.
        string? probePath = ResolveProbe is { } resolve ? await resolve(token) : null;
        token.ThrowIfCancellationRequested();
        using var probe = probePath != null && !string.Equals(probePath, path, StringComparison.OrdinalIgnoreCase)
            ? WhisperFactory.FromPath(probePath) : null;
        if (probe != null) ProbeLoads++;

        async Task<string> Clause(float[] samples)
        {
            token.ThrowIfCancellationRequested();
            string language;
            await using (var detector = (probe ?? factory).CreateBuilder()
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 4)).Build())
            {
                var detected = detector.DetectLanguageWithProbability(samples.AsSpan(), "hi", "en");
                language = detected.language == "en" ? "English" : "Hindi";
            }
            token.ThrowIfCancellationRequested();
            return (await DecodeAsync(factory, path, samples, language, performance, token, mixedClause: true)).Text;
        }

        // An isolated language decision per clause prevents the first language
        // from controlling all subsequent phrases. Keep the entire signal.
        var cuts = Pcm.ClauseEnds(audio);
        if (cuts.Count == 1) return await Clause(audio);
        var parts = new List<string>();
        int start = 0;
        foreach (int end in cuts)
        {
            token.ThrowIfCancellationRequested();
            float[] part = audio[start..end];
            try
            {
                string text = await Clause(part);
                if (text.Length != 0) parts.Add(text);
            }
            finally { Array.Clear(part); }
            start = end;
        }
        return string.Join(" ", parts);
    }

    static async Task<SpeechResult> DecodeRomanAsync(WhisperFactory factory, string path, float[] audio,
        string performance, CancellationToken token)
    {
        if (Pcm.SwiftModel(path))
        {
            // Swift was fine-tuned with the English decoder prefix for Roman
            // text. Keep full audio context even for short mixed sentences.
            var reading = await DecodeAsync(factory, path, audio, "Hinglish", performance, token,
                score: true, romanBeam: performance == "Accuracy");
            return RomanHinglish.Result(reading);
        }

        async Task<SpeechResult> Phrase(float[] samples, bool allowRetry)
        {
            token.ThrowIfCancellationRequested();
            var first = await DecodeAsync(factory, path, samples, "Hinglish", performance, token, score: true);
            if (!allowRetry || !RomanHinglish.CanRetry(first, samples.Length, performance))
                return RomanHinglish.Result(first);

            // Preserve every sample. Changing the boundary can recover words
            // that the first decoding missed at a language switch.
            token.ThrowIfCancellationRequested();
            var shifted = new float[Math.Max(32000, samples.Length + 9600)];
            DecodedPhrase second;
            try
            {
                samples.CopyTo(shifted, samples.Length < 24000 ? 6400 : 3200);
                second = await DecodeAsync(factory, path, shifted, "Hinglish", performance, token, score: true);
            }
            finally { Array.Clear(shifted); }
            var best = RomanHinglish.Prefer(first, second);
            bool disagreement = RomanHinglish.Disagree(first, second);
            if (best.Score < RomanHinglish.RetryBelow && !string.Equals(first.Text, second.Text, StringComparison.OrdinalIgnoreCase))
            {
                // One last bounded search on the original audio when two weak
                // readings disagree. Never splice pieces of competing guesses.
                token.ThrowIfCancellationRequested();
                var beam = await DecodeAsync(factory, path, samples, "Hinglish", performance, token, score: true, romanBeam: true);
                disagreement |= RomanHinglish.Disagree(first, beam);
                best = RomanHinglish.Prefer(best, beam);
            }
            return RomanHinglish.Result(best, disagreement);
        }

        // Short speech stays intact. In longer recordings a long quiet gap
        // can isolate two sentences without assigning either a single language.
        if (audio.Length <= 12 * 16000) return await Phrase(audio, true);
        var ends = Pcm.ClauseEnds(audio);
        if (ends.Count == 1) return await Phrase(audio, false);
        int start = 0;
        bool review = false;
        var parts = new List<string>();
        foreach (int end in ends)
        {
            token.ThrowIfCancellationRequested();
            float[] part = audio[start..end];
            try
            {
                var result = await Phrase(part, false);
                review |= result.NeedsReview || result.Text.Length == 0;
                if (result.Text.Length > 0) parts.Add(result.Text);
            }
            finally { Array.Clear(part); }
            start = end;
        }
        return new SpeechResult(string.Join(" ", parts), review);
    }

    static async Task<SpeechResult> DecodeHindiAsync(WhisperFactory factory, string path, float[] audio,
        string performance, CancellationToken token)
    {
        var best = await DecodeAsync(factory, path, audio, "Hindi", performance, token, score: true);
        // Retry only uncertain short phrases, on the same model and device.
        // Shift the audio away from the decoder boundary without cutting any
        // samples, resampling the voice or extending live microphone capture.
        if (best.CanRetry(audio.Length))
        {
            token.ThrowIfCancellationRequested();
            var shifted = new float[Math.Max(32000, audio.Length + 9600)];
            try
            {
                audio.CopyTo(shifted, audio.Length < 24000 ? 6400 : 3200);
                var other = await DecodeAsync(factory, path, shifted, "Hindi", performance, token, score: true);
                best = best.Choose(other);
            }
            finally { Array.Clear(shifted); }
        }
        return new SpeechResult(best.Text, best.NeedsReview);
    }

    static async Task<DecodedPhrase> DecodeAsync(WhisperFactory factory, string path, float[] audio16k, string language,
        string performance, CancellationToken token, bool score = false, bool romanBeam = false, bool mixedClause = false)
    {
        bool roman = language == "Hinglish" && Pcm.RomanModel(path);
        performance = Pcm.DecodeMode(path, language, performance);
        bool swift = roman && Pcm.SwiftModel(path);
        int max = performance switch { "Efficient" => 2, "Accuracy" => 8, _ => swift ? 6 : 4 };
        var builder = factory.CreateBuilder()
            .WithLanguage(roman ? "en" : language switch { "English" => "en", "Hindi" => "hi", _ => throw new ArgumentException() })
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, max))
            .WithTemperature(0f);
        if (score) builder.WithProbabilities();
        if (roman)
        {
            builder.WithTemperatureInc(0f);
            if (romanBeam) builder.WithBeamSearchSamplingStrategy(s => s.WithBeamSize(4));
            else builder.WithGreedySamplingStrategy();
        }
        else if (performance != "Efficient")
            builder.WithBeamSearchSamplingStrategy(beam => beam.WithBeamSize(performance == "Accuracy" ? 5 : 3));
        int frames = swift ? 0 : Pcm.ContextFrames(audio16k.Length, performance);
        if (frames > 0) builder.WithAudioContextSize(frames);
        // A short, fixed script cue for Hindi. No user history, dictionary
        // content, expected test words or previous transcript is used.
        if (!mixedClause && language == "Hindi" && performance == "Balanced")
            builder.WithPrompt("हिन्दी भाषा में बातचीत।");
        await using var processor = builder.Build();
        var transcript = new StringBuilder();
        int segments = 0;
        double total = 0;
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
                if (string.IsNullOrWhiteSpace(segment.Text)) continue;
                transcript.Append(segment.Text.Trim()).Append(' ');
                if (score)
                {
                    total += double.IsFinite(segment.Probability) ? segment.Probability : 0;
                    segments++;
                }
            }
            return new DecodedPhrase(transcript.ToString().Trim(), segments == 0 ? 0 : total / segments);
        }
        finally { if (padded != null) Array.Clear(padded); }
    }
#else
    public static bool Compiled => false;
    public string TaraDevice => "";
    public bool TaraGraph => false;
    public int ModelLoadCount => 0;
    public bool HasIdleModel => false;
    public void ReleaseModel() { }
    public IReadOnlyList<InputDevice> Enumerate()=>[];
    public IRecording Open(string id)=>throw new NotSupportedException("Speech components excluded from this build.");
    public Task<string> RecognizeAsync(float[] audio16k,string path,string language,string performance,CancellationToken token)
        =>throw new NotSupportedException("Speech components excluded from this build.");
#endif
}
// Mean token scores are a model-specific heuristic, not an estimate of
// word accuracy. These decisions apply exclusively to verified Hindi Base.
public readonly record struct DecodedPhrase(string Text, double Score)
{
    public bool CanRetry(int samples) => samples is >= 1600 and <= 320000 && Score < .96;
    public bool NeedsReview => Score < .93;
    public DecodedPhrase Choose(DecodedPhrase other)
    {
        if (string.IsNullOrWhiteSpace(other.Text) || other.Score < Score + .005) return this;
        if (string.IsNullOrWhiteSpace(Text)) return other;
        // A short fragment can score higher just by omitting difficult words.
        int before = Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        int after = other.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return after >= before && after <= before + Math.Max(1, before / 3) ? other : this;
    }
}

// Separate thresholds for the Roman model. Scores compare candidates
// locally and are not probabilities of an entire sentence being correct.
public static class RomanHinglish
{
    public const double RetryBelow = .80;
    // Keep the retry inside the same 12-second encoder window after padding.
    public static bool CanRetry(DecodedPhrase first, int samples, string mode) =>
        mode == "Balanced" && samples >= 1600 && samples <= 12 * 16000 - 9600 && first.Score < RetryBelow;

    static int Count(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    public static bool LengthChanged(DecodedPhrase a, DecodedPhrase b) => Count(a.Text) != Count(b.Text);

    // Two guesses can have equal word counts and still say different things.
    // Mark a disputed short phrase or a substantial rewrite for review.
    public static bool Disagree(DecodedPhrase first, DecodedPhrase other)
    {
        var a = first.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var b = other.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (a.Length != b.Length) return true;
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i].Trim('.', '?', '!', ','), b[i].Trim('.', '?', '!', ','), StringComparison.OrdinalIgnoreCase))
                changed++;
        return changed > 0 && changed * 3 >= a.Length;
    }

    public static DecodedPhrase Prefer(DecodedPhrase current, DecodedPhrase candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate.Text)) return current;
        if (string.IsNullOrWhiteSpace(current.Text)) return candidate;
        // A higher score on a shorter sentence may just reflect missing words.
        // Keep the first reading when word counts differ and request review.
        if (LengthChanged(current, candidate) || candidate.Score < current.Score + .01) return current;
        return candidate;
    }

    public static SpeechResult Result(DecodedPhrase phrase, bool disagreement = false) =>
        new(phrase.Text, disagreement || !double.IsFinite(phrase.Score) || phrase.Score < .78);
}

public static class Pcm
{
    public static bool HindiBase(string path) =>
        string.Equals(Path.GetFileName(path), "ggml-whisper-base-hindi-q8_0.bin", StringComparison.OrdinalIgnoreCase);

    public static bool SwiftModel(string path) =>
        string.Equals(Path.GetFileName(path), "ggml-oriserve-hinglish-q8_0.bin", StringComparison.OrdinalIgnoreCase);

    public static bool RomanModel(string path) => SwiftModel(path) ||
        string.Equals(Path.GetFileName(path), "ggml-altslate-hinglish-q5_0.bin", StringComparison.OrdinalIgnoreCase);

    // Short context produced repeated words on these Hindi paths. Keep the
    // full window without changing the user's preference for other models.
    public static string DecodeMode(string modelPath, string language, string preference)
    {
        if (language != "Hindi") return preference;
        string name = Path.GetFileName(modelPath);
        if (HindiBase(modelPath))
            return "Accuracy";
        return preference == "Balanced" && name.Equals("ggml-small.bin", StringComparison.OrdinalIgnoreCase)
            ? "Accuracy" : preference;
    }

    // Whisper's encoder uses 20 ms frames. Keep four seconds of spare context
    // and round up. Accuracy and longer utterances keep the full default.
    public static int ContextFrames(int samples, string performance)
    {
        if (performance is not ("Balanced" or "Efficient") || samples < 1600 || samples > 12 * 16000)
            return 0;
        int frames = (samples + 319) / 320;
        return Math.Max(448, (frames + 200 + 63) / 64 * 64);
    }

    // A 700 ms pause between voiced sections is a possible language change.
    // Cut only inside silence, never discard frames, and bound decoder passes.
    public static List<int> ClauseEnds(ReadOnlySpan<float> audio)
    {
        var ends = new List<int>();
        int previous = -1, start = 0, voiced = 0;
        const int frame = 320;
        // Keep counting voiced frames after the final allowed cut so that
        // the last clause can still pass the trailing click check.
        for (int pos = 0; pos + frame <= audio.Length; pos += frame)
        {
            double power = 0;
            foreach (float v in audio.Slice(pos, frame)) power += v * v;
            if (power < frame * .002 * .002) continue;
            if (ends.Count < 3 && previous >= 0 && pos - previous >= 35 * frame && voiced >= 20 &&
                previous - start >= 24000 && audio.Length - pos >= 24000)
            {
                start = previous + (pos - previous) / 2;
                ends.Add(start);
                voiced = 0;
            }
            previous = pos + frame;
            voiced++;
        }
        if (ends.Count > 0 && voiced < 10) ends.RemoveAt(ends.Count - 1);
        ends.Add(audio.Length);
        return ends;
    }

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
