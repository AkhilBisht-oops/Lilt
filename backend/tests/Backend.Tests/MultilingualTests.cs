using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    sealed class ModelTraffic : DelegatingHandler
    {
        public bool Offline;
        public int Blocked;
        public ModelTraffic() : base(new HttpClientHandler()) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!Offline) return base.SendAsync(request, ct);
            Interlocked.Increment(ref Blocked);
            throw new InvalidOperationException("Unexpected model service request during offline dictation.");
        }
    }

    static void LanguageTests()
    {
        Check(Pcm.DecodeMode(Models.Small.File, "Hindi", "Balanced") == "Accuracy", "Small Hindi full context");
        Check(Pcm.DecodeMode(Models.Small.File, "English", "Balanced") == "Balanced", "English stays fast");
        Check(Pcm.DecodeMode(Models.Turbo.File, "Hindi", "Balanced") == "Balanced", "Turbo retains its own profile");
        Check(Pcm.DecodeMode(Models.Small.File, "Hindi", "Efficient") == "Efficient", "explicit efficient preference");
        foreach (var pref in new[] { "Efficient", "Balanced", "Accuracy" })
            Check(Pcm.DecodeMode(Models.Hindi.File, "Hindi", pref) == "Accuracy", "Hindi Base uses the tested full window");
        Check(RepeatedSpan("पहला दूसरा तीसरा पहला दूसरा तीसरा"), "loop check detects a repeated three-word phrase");
        Check(!RepeatedSpan("हाँ हाँ कल मिलते हैं"), "legitimate emphasis excluded");
        var hi = Config with { Language = "Hindi" };
        var mixed = Config with { Language = "Hinglish" };
        Check(Formatting.Transform("कल मिलते हैं. ठीक है", hi) == "कल मिलते हैं। ठीक है।", "Hindi sentence endings");
        Check(Formatting.Transform("अभी।फिर 3.14", hi) == "अभी। फिर 3.14।", "Hindi spacing and decimal");
        Check(Formatting.Transform("hello, new line, next", Config) == "hello\nnext.", "English layout cue");
        Check(Formatting.Transform("hello. New paragraph. Next", Config) == "hello.\n\nNext.", "paragraph cue");
        Check(Formatting.Transform("पहला, नई लाइन, दूसरा", hi) == "पहला\nदूसरा।", "Hindi layout cue");
        Check(Formatting.Transform("कल, naya paragraph, meeting", mixed) == "कल\n\nmeeting.", "mixed paragraph cue");
        Check(Formatting.Transform("meeting कल है", mixed) == "meeting कल है।", "mixed final Hindi word");
        Check(Formatting.Transform("a new line of products", Config) == "a new line of products.", "ordinary phrase");
        Check(Formatting.Transform("नमस्ते, नई लाइन, आप.", hi with { Format = false }) ==
            "नमस्ते, नई लाइन, आप.", "formatting opt out");
        Check(Formatting.Transform("कल.", hi with { Punctuation = false }) == "कल.", "punctuation opt out");
        Check(Formatting.Transform("v1.2 file.txt ठीक है.", mixed) == "v1.2 file.txt ठीक है।", "preserve Latin tokens");
        Check(Formatting.Transform("My sign off", Config) == "Thank you,\nMira", "snippet boundaries");
        Check(Pcm.ContextFrames(48000, "Accuracy") == 0 && Pcm.ContextFrames(13 * 16000, "Balanced") == 0,
            "full context retained");
        Check(Pcm.ContextFrames(48000, "Balanced") == 448 &&
              Pcm.ContextFrames(12 * 16000, "Efficient") >= 800, "bounded short context");
        float[] a = Enumerable.Repeat(.04f, 32000).ToArray();
        float[] joined = [.. a, .. new float[16000], .. a];
        Check(Pcm.ClauseEnds(joined).SequenceEqual(new[] { 40000, 80000 }), "split in silence without dropping samples");
        Check(Pcm.ClauseEnds([.. a, .. new float[8000], .. a]).Count == 1, "short pause preserved");
        Check(Pcm.ClauseEnds([.. new float[24000], .. a, .. new float[24000]]).Count == 1, "ignore edge silence");
        float[] many = [.. joined, .. new float[16000], .. joined, .. new float[16000], .. joined];
        Check(Pcm.ClauseEnds(many).SequenceEqual(new[] { 40000, 88000, 136000, many.Length }), "bound passes without truncation");
        float[] click = [.. a, .. new float[16000], 1f, .. new float[32000]];
        Check(Pcm.ClauseEnds(click).SequenceEqual(new[] { click.Length }), "trailing click is not a clause");
    }

    // Google FLEURS, Hindi development set, CC BY 4.0. Two speakers
    // reading the same sentence. Only read the two WAVs in memory.
    // https://huggingface.co/datasets/google/fleurs/tree/main/data/hi_in
    const string HindiHash = "9adbca6d6fc70e40c121910941bcd7c8906eee60b402b6d21b4bd160e20030c7";
    const string HindiText = "अमेरिकी राष्ट्रपति जॉर्ज डब्ल्यू बुश ने घोषणा का स्वागत किया";
    static float[] HindiWave(Stream wav)
    {
        using var reader = new BinaryReader(wav, System.Text.Encoding.UTF8, true);
        if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("Expected RIFF.");
        reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x45564157) throw new InvalidDataException("Expected WAVE.");
        int format = 0, bits = 0;
        while (true)
        {
            uint tag = reader.ReadUInt32();
            int length = reader.ReadInt32();
            if (length < 0 || length > 2000000) throw new InvalidDataException("Unexpected chunk size.");
            var data = reader.ReadBytes(length);
            if (data.Length != length) throw new EndOfStreamException();
            if ((length & 1) != 0) reader.ReadByte();
            if (tag == 0x20746d66 && length >= 16)
            {
                format = BitConverter.ToUInt16(data);
                bits = BitConverter.ToUInt16(data, 14);
                if (BitConverter.ToUInt16(data, 2) != 1 || BitConverter.ToUInt32(data, 4) != 16000)
                    throw new InvalidDataException("Expected 16 kHz mono.");
                if (format == 65534 && length >= 40) format = BitConverter.ToUInt16(data, 24);
            }
            if (tag != 0x61746164) continue;
            if (format == 1 && bits == 16)
            {
                float[] decoded = new float[data.Length / 2];
                Pcm.Decode(data, decoded);
                return decoded;
            }
            if (format != 3 || bits != 32) throw new InvalidDataException($"Unexpected WAV type {format}/{bits}.");
            float[] values = new float[data.Length / 4];
            Buffer.BlockCopy(data, 0, values, 0, data.Length);
            return values;
        }
    }

    static List<float[]> HindiClips(string path, string[]? files = null)
    {
        using var archive = File.OpenRead(path);
        if (archive.Length > 140000000 || Convert.ToHexStringLower(SHA256.HashData(archive)) != HindiHash)
            throw new InvalidDataException("Expected the public FLEURS Hindi dev archive.");
        archive.Position = 0;
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        files ??= ["17521463387957509552.wav", "9606246439179103203.wav"];
        var clips = new Dictionary<string, float[]>();
        var names = new HashSet<string>(files);
        while (names.Count > 0 && reader.GetNextEntry() is { } item)
        {
            string filename = Path.GetFileName(item.Name);
            if (!names.Remove(filename)) continue;
            if (item.DataStream == null || item.Length > 2000000) throw new InvalidDataException();
            clips.Add(filename, HindiWave(item.DataStream));
        }
        Check(clips.Count == files.Length, "all requested FLEURS clips available");
        return files.Select(name => clips[name]).ToList();
    }

    static async Task MultilingualSamples(Host host, Fixture input, string dir, ModelTraffic network, WindowsSpeech engine)
    {
        var clips = HindiClips(Path.Combine(dir, "hindi-dev.tar.gz"));
        async Task<string> Transcribe(float[] audio, string language, string mode)
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = language, Performance = mode }), default);
            input.Playback = audio;
            await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
            var watch = Stopwatch.StartNew();
            await host.RunAsync(new(Request.Stop), default);
            Console.WriteLine($"{host.Current.Options.Model} / {mode} / {language} / duration {audio.Length / 16000d:F1}s / stop to result {watch.ElapsedMilliseconds} ms.");
            Check(host.Activity.Phase == Phase.Completed, language + " completed");
            Check(input.Inserted == 0 && input.LastAudio!.All(x => x == 0) && host.Current.History.Count == 0, "private language check");
            return host.Activity.Text;
        }
        async Task<int[]> HindiScores(string mode)
        {
            var scores = new List<int>();
            foreach (var clip in clips)
            {
                string result = await Transcribe(clip, "Hindi", mode);
                int edits = WordEdits(HindiText.Normalize(), result.Normalize());
                Console.WriteLine($"Hindi FLEURS word edits {edits}/{Words(HindiText).Length}. Public benchmark output {result}");
                Check(result.Any(c => c >= '\u0900' && c <= '\u097F'), "Hindi script recognized");
                scores.Add(edits);
            }
            return scores.ToArray();
        }
        // Keep the original failed Small baseline visible. Test the optional
        // higher-capacity model against exactly the same two speakers.
        var baseline = await HindiScores("Accuracy");
        var smallBalanced = await HindiScores("Balanced");
        Console.WriteLine($"Small Hindi Balanced total edits {smallBalanced.Sum()}/20.");
        Check(smallBalanced.Sum() <= baseline.Sum() && smallBalanced.Max() <= 7,
            "Small Hindi Balanced no worse than full context on the regression clips");
        Check(network.Blocked == 0, "Small speech offline including Hindi");
        network.Offline = false;
        try
        {
            await host.RunAsync(new(Request.Download, Models.Tiny.Name), default);
            await host.RunAsync(new(Request.Download, Models.Turbo.Name), default);
        }
        finally { network.Offline = true; }
        Check(host.Current.Options.Model == Models.Turbo.Name &&
            host.Current.Models.Single(m => m.Name == Models.Turbo.Name).Installed, "verified Turbo is active");
        var improved = await HindiScores("Balanced");
        Console.WriteLine($"Hindi total word edits Small {baseline.Sum()}/20, Turbo {improved.Sum()}/20.");
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(dir, "dictation.pcm"));
        float[] english = new float[bytes.Length / 2];
        Pcm.Decode(bytes, english);
        float[] sequence = [.. clips[0], .. new float[16000], .. english];
        async Task<bool> SwitchScore()
        {
            string mixed = await Transcribe(sequence, "Hinglish", "Balanced");
            int latin = mixed.IndexOf("dictation", StringComparison.OrdinalIgnoreCase);
            int firstHindi = Array.FindIndex(mixed.ToCharArray(), c => c >= '\u0900' && c <= '\u097F');
            int errors = WordEdits((HindiText + " Please start dictation and type the next sentence").Normalize(), mixed.Normalize());
            Console.WriteLine($"Hinglish joined sample word edits {errors}/18. Hindi index {firstHindi}, English keyword index {latin}.");
            Console.WriteLine($"Public mixed benchmark output {mixed}");
            return firstHindi >= 0 && latin > firstHindi && errors <= 8;
        }
        bool turboSwitch = await SwitchScore();
        Check(engine.ProbeLoads == 1, "one Tiny language probe for both clauses");
        await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Small.Name }), default);
        bool smallSwitch = await SwitchScore();
        Console.WriteLine($"Small kept both languages within the edit budget {smallSwitch}.");
        Check(engine.ProbeLoads == 2, "probe released between recordings");
        Check(improved.All(n => n <= 6) && improved.Sum() < baseline.Sum(), "Turbo improves Hindi on the same public clips");
        Check(turboSwitch, "Hindi and English in original order");
    }
}
