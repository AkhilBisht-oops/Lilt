using System.Diagnostics;
using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    // Scorer only. Allow common spellings for Hindi function words. This
    // table and the human references never reach the speech recognizer.
    static readonly string[] HindiVariants = [
        "है hai h", "हैं hain hai hen", "था tha", "थी thi", "थे the", "हो ho", "हूं हूँ hu hun hoon",
        "की ki kee", "का ka", "के ke", "को ko", "से se", "पर par pe", "पे pe par", "ने ne",
        "में mein main me", "मैं main mai mein", "और aur or", "या ya", "तो to toh", "एक ek",
        "आप aap ap", "आपको aapko apko", "आपकी aapki", "वो वह wo woh vo vah", "जो jo", "इस is iss",
        "ये यह ye yeh yah", "भी bhi", "ही hi hee", "कुछ kuch kuchh", "नहीं नही nahi nahin nhi",
        "लिए लिये liye lie", "कर kar kr", "करते karte", "करना karna", "जब jab", "क्या kya",
        "क्योंकि kyunki kyonki", "बहुत bahut bohot bhut", "अगर agar", "कि ki ke", "उस us",
        "मेरा mera", "मेरी meri", "मेरे mere", "मुझे mujhe muje", "हम hum ham", "इसमें ismein isme",
        "जैसे jaise", "साथ saath sath", "किसी kisi", "ऐसे aise", "अभी abhi", "रहा raha",
        "रहे rahe", "रही rahi", "किया kiya", "फिर phir fir", "सब sab", "वाली wali",
        "वाला wala", "उसके uske", "अपने apne", "उनके unke", "उसकी uski", "उनको unko", "गया gaya"
    ];

    static (int En, int EnCount, int Hi, int HiCount) Recall(string reference, string transcript)
    {
        var remaining = Words(transcript.Normalize()).ToList();
        int en = 0, english = 0, hi = 0, hindi = 0;
        foreach (var word in Words(reference.Normalize()))
        {
            if (word.All(char.IsAsciiLetter))
            {
                english++;
                if (remaining.Remove(word)) en++;
                continue;
            }
            var variants = HindiVariants.Select(v => v.Split(' ')).FirstOrDefault(v => v.Contains(word));
            if (variants == null) continue;
            hindi++;
            if (variants.Any(v => remaining.Remove(v))) hi++;
        }
        return (en, english, hi, hindi);
    }

    static (float[] Audio, string Reference) ReadHiacc(string dir, int index)
    {
        string expected = File.ReadAllText(Path.Combine(dir, $"{index}.txt"));
        byte[] bytes = File.ReadAllBytes(Path.Combine(dir, $"{index}.pcm"));
        if (bytes.Length is < 30000 or > 200000 || bytes.Length % 2 != 0 || expected.Length > 500)
            throw new InvalidDataException("Unexpected HiACC test record.");
        float[] clip = new float[bytes.Length / 2];
        Pcm.Decode(bytes, clip);
        Check(Pcm.ClauseEnds(clip).Count == 1, "natural single phrase without a long pause");
        return (clip, expected);
    }

    // Compare on the original twelve clips. The extra recordings are
    // excluded from decoder selection. Neither pass receives any prompt.
    static async Task CompareMixed(string folder, string dir)
    {
#if SPEECH
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct = timeout.Token;
        var traffic = new ModelTraffic();
        using var http = new HttpClient(traffic) { Timeout = TimeSpan.FromSeconds(90) };
        using var models = new Models(folder, http);
        // Report only distinct Devanagari vocabulary from public labels so the
        // scorer can account for script variants. Never print a hypothesis.
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var glossary = Enumerable.Range(0, 20).SelectMany(i =>
            Words(File.ReadAllText(Path.Combine(dir, $"{i}.txt")).Normalize()))
            .Where(w => w.Any(c => c >= '\u0900' && c <= '\u097f') &&
                !HindiVariants.Any(v => v.Split(' ').Contains(w)))
            .Distinct().OrderBy(w => w, StringComparer.Ordinal).ToArray();
        foreach (var batch in glossary.Chunk(10)) Console.WriteLine($"HIACC-VOCAB {string.Join(" ", batch)}");
        try
        {
            await models.InstallAsync(Models.Hinglish.Name, null, new ProgressSink(), ct);
            traffic.Offline = true;
            string path = (await models.ResolveAsync(Models.Hinglish.Name, ct))!;
            using var factory = Whisper.net.WhisperFactory.FromPath(path);
            var timer = Stopwatch.StartNew();

            async Task Measure(string label, bool beam, bool pad)
            {
                long start = timer.ElapsedMilliseconds;
                int en = 0, hi = 0, loops = 0;
                for (int i = 0; i < 12; i++)
                {
                    if (timer.Elapsed > TimeSpan.FromMinutes(7))
                    {
                        Console.WriteLine($"LIMIT {label} completed {i}/12");
                        return;
                    }
                    var (audio, reference) = ReadHiacc(dir, i);
                    var signal = pad ? new float[audio.Length + 9600] : audio;
                    try
                    {
                        if (pad) audio.CopyTo(signal, 3200);
                        SpeechSignal.BoostQuiet(signal);
                        var builder = factory.CreateBuilder().WithLanguage("en").WithProbabilities()
                            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 4))
                            .WithTemperature(0f).WithTemperatureInc(0f)
                            .WithAudioContextSize(Pcm.ContextFrames(signal.Length, "Balanced"));
                        if (beam) builder.WithBeamSearchSamplingStrategy(s => s.WithBeamSize(4));
                        else builder.WithGreedySamplingStrategy();
                        await using var processor = builder.Build();
                        var output = new System.Text.StringBuilder();
                        int segments = 0;
                        double total = 0;
                        await foreach (var part in processor.ProcessAsync(signal, ct))
                        {
                            if (string.IsNullOrWhiteSpace(part.Text)) continue;
                            output.Append(part.Text.Trim()).Append(' ');
                            total += part.Probability;
                            segments++;
                        }
                        string value = output.ToString().Trim();
                        var r = Recall(reference, value);
                        en += r.En; hi += r.Hi;
                        if (RepeatedSpan(value)) loops++;
                        Console.WriteLine($"TRIAL {label} {i} en {r.En}/{r.EnCount} hi {r.Hi}/{r.HiCount} words {Words(value).Length}/{Words(reference).Length} score {total / Math.Max(segments, 1):F4}");
                    }
                    finally { Array.Clear(signal); Array.Clear(audio); }
                }
                Console.WriteLine($"TRIAL-SUM {label} en {en}/54 hi {hi}/39 loops {loops} time {timer.ElapsedMilliseconds - start} ms");
            }

            await Measure("original", false, false);
            await Measure("beam4", true, false);
            if (timer.Elapsed < TimeSpan.FromMinutes(5)) await Measure("shift", false, true);
            Check(traffic.Blocked == 0, "offline mixed trial");
        }
        finally { models.RemoveInstalled(); }
#else
        await Task.CompletedTask;
        throw new NotSupportedException();
#endif
    }

    static async Task MixedBench(string folder, string dir)
    {
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        Host Open() => new(new LocalStore(folder), models, input, engine, input, new Immediate());

        async Task Score(Host host, int start, int end)
        {
            int en = 0, english = 0, hi = 0, hindi = 0, loops = 0, both = 0;
            long elapsed = 0;
            for (int i = start; i < end; i++)
            {
                var (audio, reference) = ReadHiacc(dir, i);
                try
                {
                    input.Playback = audio;
                    await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                    var watch = Stopwatch.StartNew();
                    await host.RunAsync(new(Request.Stop), default);
                    watch.Stop();
                    elapsed += watch.ElapsedMilliseconds;
                    Check(host.Activity.Phase == Phase.Completed, "Hinglish sample completed");
                    Check(input.LastAudio!.All(v => v == 0) && host.Current.History.Count == 0 && input.Inserted == 0,
                        "Hinglish sample cleared without history or insertion");
                    var text = host.Activity.Text;
                    Check(text.Any(char.IsAsciiLetter) && !text.Any(c => c >= '\u0900' && c <= '\u097f'), "Roman output");
                    var r = Recall(reference, text);
                    en += r.En; english += r.EnCount; hi += r.Hi; hindi += r.HiCount;
                    if (r.En > 0 && r.Hi > 0) both++;
                    if (RepeatedSpan(text)) loops++;
                    Console.WriteLine($"MIX Roman clip {i} English {r.En}/{r.EnCount} Hindi {r.Hi}/{r.HiCount} words {Words(text).Length}/{Words(reference).Length} {watch.ElapsedMilliseconds} ms");
                }
                finally { input.Playback = null; Array.Clear(audio); }
            }
            Console.WriteLine($"SCORE Roman {start}..{end-1} English {en}/{english} Hindi {hi}/{hindi} both {both}/{end-start} loops {loops} {elapsed} ms");
            Check(en > 0 && hi > 0 && both > 0, "retained words from both languages");
            if (start == 0)
                Check(english == 17 && hindi == 9 && en >= 8 && hi >= 7 && loops == 0, "shared clip recognition regression");
        }

        try
        {
            using (var host = Open())
            {
                await host.InitializeAsync(default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English", Performance = "Balanced" }), default);
                await host.RunAsync(new(Request.Download, Models.Tiny.Name), default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hindi" }), default);
                await host.RunAsync(new(Request.Download, Models.Hindi.Name), default);
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hinglish" }), default);
                Check(host.Current.Options.Model == Models.Tiny.Name &&
                    host.Current.Models.Any(m => m.Name == Models.Hinglish.Name && !m.Installed), "no silent specialist download");
                await host.RunAsync(new(Request.Download, Models.Hinglish.Name), default);
                network.Offline = true;
                Check(host.Current.Options.Model == Models.Hinglish.Name && models.Exists(Models.Hinglish), "verified Roman model");
                await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "English" }), default);
                Check(host.Current.Options.Model == Models.Tiny.Name, "English restored");
            }
            using var reopened = Open();
            await reopened.InitializeAsync(default);
            async Task Language(string language, ModelSpec expected)
            {
                await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Language = language }), default);
                Check(reopened.Current.Options.Model == expected.Name && reopened.Current.Options.Performance == "Balanced",
                    $"remembered {language} settings offline");
            }
            await Language("Hinglish", Models.Hinglish);
            await Score(reopened, 0, 4);
            await Language("Hindi", Models.Hindi);
            Check(!engine.HasIdleModel, "switch releases Roman weights");
            await Language("Hinglish", Models.Hinglish);
            await Score(reopened, 4, 12);
            Check(engine.ProbeLoads == 0, "direct mixed speech recognition skips the language probe");
            await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Model = Models.Tiny.Name }), default);
            await Language("Hindi", Models.Hindi);
            await Language("Hinglish", Models.Tiny);
            // The public download has a generic filename. Import the same file
            // offline and confirm that the app identifies the correct model.
            var original = Path.Combine(folder, Models.Hinglish.SourceFile);
            File.Copy(Path.Combine(folder, Models.Hinglish.File), original);
            var local = new Shell.Transfer(original, false, []);
            await reopened.RunAsync(new(Request.ImportModel, local), default);
            Check(reopened.Current.Options.Model == Models.Hinglish.Name, "offline Roman model import");
            Check(network.Blocked == 0, "no network attempts after model installation");
            await reopened.RunAsync(new(Request.ClearLocal), default);
            Check(!Models.Catalog.Any(models.Exists) && !engine.HasIdleModel && reopened.NeedsSetup, "reset clears all models");
            Check(File.Exists(original), "reset preserves the original generic file");
            File.Delete(original);
            Console.WriteLine($"Offline Hinglish model service requests {network.Blocked}.");
        }
        finally { models.RemoveInstalled(); }
    }
}
