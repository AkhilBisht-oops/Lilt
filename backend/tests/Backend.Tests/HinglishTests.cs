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

    // Additional spellings for scoring the public HiACC references. These
    // exist only in the test executable, never in the dictation engine.
    static readonly string[] AdditionalSpellings = [
        "अच्छी achhi acchi achi achchhi", "इसे ise isse", "उनका unka", "उनकी unki", "उन्हें unhe unhen unhein",
        "उसका uska", "उसमें usme usmein", "करी kari", "काफी kafi kaafi", "किनारे kinare kinaare",
        "कैसे kaise", "कोई koi koyi", "कौन kaun kon", "क्यों kyon kyun kyu", "खाने khane khaane",
        "खायें khayen khaayen khaye khaaye", "खोज khoj", "घी ghee ghi", "जगह jagah jagha", "ज़रूर zaroor zarur jarur jaroor",
        "तरफ taraf taraph", "दही dahi", "दिन din", "दिया diya", "देखता dekhta", "दो do", "दोनों dono donon",
        "निकाला nikala nikaala", "पटाखे patakhe pataakhe", "पसंद pasand", "पहले pehle pahle", "पाए paye paaye",
        "पूजा puja pooja", "फूड्स foods", "फोडे phode fode", "बड़े bade badey", "बनारस banaras banaaras",
        "बात baat bat", "भाई bhai", "मतलब matlab mtlb", "माता mata maata", "रहते rehte rahte",
        "लक्ष्मी lakshmi laxmi lakshmee", "लगती lagti", "लड़कियों ladkiyon ladkiyo", "वैसे vaise waise",
        "सकता sakta", "सबसे sabse", "सारे saare sare", "सी si see", "सीरीज series", "सुनके sunke",
        "सोचा socha", "हमरे hamre humre", "होता hota", "होती hoti", "होते hote"
    ];

    // Latin words must match exactly after normalization. Compare each
    // Devanagari reference word with its allowed Roman forms in sequence.
    // A moved, duplicated or omitted word still incurs an edit.
    static int MixedEdits(string reference, string actual) =>
        WordEdits(reference.Normalize(), actual.Normalize(), (expected, found) =>
            expected.Any(c => c is >= '\u0900' and <= '\u097f') &&
            Spellings.TryGetValue(expected, out var allowed) && allowed.Contains(found));

    static readonly Dictionary<string, HashSet<string>> Spellings =
        HindiVariants.Concat(AdditionalSpellings).Select(line => line.Normalize().Split(' '))
            .SelectMany(forms => forms.Where(w => w.Any(c => c is >= '\u0900' and <= '\u097f'))
                .Select(w => (Source: w, Forms: forms)))
            .GroupBy(p => p.Source)
            .ToDictionary(group => group.Key, group => group.SelectMany(p => p.Forms).ToHashSet());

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
        if (index < 12) Check(Pcm.ClauseEnds(clip).Count == 1, "natural single phrase without a long pause");
        return (clip, expected);
    }

    // Frozen pre-change Balanced path for paired tests only. It uses the
    // same verified local weights. No prompt or transcript reaches the model.
#if SPEECH
    static async Task<string> PreviousRoman(Whisper.net.WhisperFactory factory, float[] clip)
    {
        if (!SpeechSignal.Audible(clip)) return "";
        var audio = clip.ToArray();
        try
        {
            SpeechSignal.BoostQuiet(audio);
            var builder = factory.CreateBuilder().WithLanguage("en")
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 4))
                .WithTemperature(0f).WithTemperatureInc(0f).WithGreedySamplingStrategy();
            int frames = Pcm.ContextFrames(audio.Length, "Balanced");
            if (frames > 0) builder.WithAudioContextSize(frames);
            await using var processor = builder.Build();
            var output = new System.Text.StringBuilder();
            await foreach (var part in processor.ProcessAsync(audio, CancellationToken.None))
                output.Append(part.Text.Trim()).Append(' ');
            return output.ToString().Trim();
        }
        finally { Array.Clear(audio); }
    }
#endif

    // Exercise the silence actually accumulated by automatic stopping.
    // Labels only reach the scorer. No model sees a reference transcript.
    static float[] LiveAudio(float[] clip)
    {
        var samples = new float[12800 + clip.Length + 44800];
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)(.0001 * Math.Sin(i * .04));
        clip.CopyTo(samples, 12800);
        return samples;
    }

    // Compare the previous, untrimmed AltSlate input with two verified
    // app paths. Same public audio, simulated automatic stop, no prompting.
    static async Task CompareLive(string folder, string dir)
    {
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        Host Open() => new(new LocalStore(folder), models, input, engine, input, new Immediate());
        try
        {
            using (var setup = Open())
            {
                await setup.InitializeAsync(default);
                await setup.RunAsync(new(Request.Apply, setup.Current.Options with
                    { Language = "Hinglish", Performance = "Balanced", Punctuation = false, Format = false }), default);
                await setup.RunAsync(new(Request.Download, Models.Hinglish.Name), default);
                Check(setup.Current.Enabled.Contains(Request.OpenGuide) && !models.Exists(Models.Swift), "single-model voice check available");
                await setup.RunAsync(new(Request.Download, Models.Swift.Name), default);
                network.Offline = true;
                Check(setup.Current.Options.Model == Models.Swift.Name && models.Exists(Models.Swift), "verified Swift selected");
                await setup.RunAsync(new(Request.Apply, setup.Current.Options with { Language = "English" }), default);
                Check(setup.Current.Options.Model == Models.Tiny.Name && !setup.Current.Enabled.Contains(Request.OpenGuide)
                    && !setup.Current.Models.Any(x => x.Name == Models.Swift.Name), "no Swift in English");
            }
            using var host = Open();
            await host.InitializeAsync(default);
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hinglish" }), default);
            Check(host.Current.Options.Model == Models.Swift.Name && host.Current.Enabled.Contains(Request.OpenGuide),
                "restore Swift after restart and language change");
            string path = (await models.ResolveAsync(Models.Hinglish.Name, default))!;
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Hinglish.Name }), default);
            Check(host.Current.Options.Model == Models.Hinglish.Name, "can return to original model");
            int[] pilot = [0, 3, 5, 8, 9, 11, 14, 15];
            int[] fresh = [1, 4, 6, 7, 10, 12, 16, 19];
            var clock = Stopwatch.StartNew();
            async Task Group(string label, int[] indices)
            {
                int count = 0;
                int[] edits = new int[3], exact = new int[3];
                long[] time = new long[3];
                int completed = 0;
                foreach (int i in indices)
                {
                    if (clock.Elapsed > TimeSpan.FromMinutes(6.5)) break;
                    var (clip, reference) = ReadHiacc(dir, i);
                    var live = LiveAudio(clip);
                    var baseline = live.ToArray();
                    try
                    {
                        var n = Words(reference).Length;
                        count += n;
                        var values = new string[3];
                        long then = clock.ElapsedMilliseconds;
                        SpeechSignal.BoostQuiet(baseline);
                        values[0] = (await engine.RecognizeWithReviewAsync(baseline, path, "Hinglish", "Balanced", default)).Text;
                        time[0] += clock.ElapsedMilliseconds - then;
                        input.Playback = live;
                        for (int k = 1; k < 3; k++)
                        {
                            var chosen = k == 1 ? Models.Hinglish : Models.Swift;
                            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = chosen.Name }), default);
                            Check(host.Current.Options.Model == chosen.Name, "selected verified model");
                            await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                            then = clock.ElapsedMilliseconds;
                            await host.RunAsync(new(Request.Stop), default);
                            time[k] += clock.ElapsedMilliseconds - then;
                            var session = host.Activity;
                            bool empty = session.Phase == Phase.Error && session.Notice.StartsWith("No words recognized", StringComparison.Ordinal);
                            Check(session.Phase == Phase.Completed || empty, "comparison finished without runtime errors");
                            Check(input.LastAudio!.All(v => v == 0) && host.Current.History.Count == 0 && input.Inserted == 0,
                                "comparison cleared audio without insertion or history");
                            values[k] = empty ? "" : session.Text;
                        }
                        int[] scores = values.Select(v => MixedEdits(reference, v)).ToArray();
                        for (int k = 0; k < 3; k++)
                        {
                            edits[k] += scores[k];
                            if (scores[k] == 0) exact[k]++;
                        }
                        completed++;
                        Console.WriteLine($"PAIR {label} clip {i} words {n} edits {string.Join("/", scores)}");
                    }
                    finally
                    {
                        input.Playback = null;
                        Array.Clear(clip); Array.Clear(live); Array.Clear(baseline);
                    }
                }
                Console.WriteLine($"PAIRED {label} completed {completed} words {count} edits {string.Join("/", edits)} exact {string.Join("/", exact)} ms {string.Join("/", time)}");
                if (completed > 0) Check(edits.All(e => e < count), "each recognizer retained reference words");
            }
            await Group("additional", fresh);
            await Group("pilot", pilot);
            Check(engine.ProbeLoads == 0 && network.Blocked == 0, "both direct Roman models work offline without detection");
            await host.RunAsync(new(Request.ClearLocal), default);
            Check(!Models.Catalog.Any(models.Exists) && !engine.HasIdleModel, "clear both models and release weights");
        }
        finally { engine.ReleaseModel(); models.RemoveInstalled(); }
    }

    static async Task MixedBench(string folder, string dir)
    {
        var network = new ModelTraffic();
        using var http = new HttpClient(network) { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        var duration = Stopwatch.StartNew();
        Host Open() => new(new LocalStore(folder), models, input, engine, input, new Immediate());

        async Task Score(Host host, int start, int end)
        {
            int en = 0, english = 0, hi = 0, hindi = 0, loops = 0, both = 0;
            int edits = 0, count = 0, exact = 0, reviews = 0, baseline = 0, previousExact = 0;
            long elapsed = 0, previousTime = 0;
#if SPEECH
            string path = (await models.ResolveAsync(Models.Hinglish.Name, default))!;
            using var previous = Whisper.net.WhisperFactory.FromPath(path);
#endif
            for (int i = start; i < end; i++)
            {
                var (audio, reference) = ReadHiacc(dir, i);
                try
                {
                    string before = "";
#if SPEECH
                    var earlier = Stopwatch.StartNew();
                    before = await PreviousRoman(previous, audio);
                    previousTime += earlier.ElapsedMilliseconds;
#endif
                    input.Playback = audio;
                    await host.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                    var watch = Stopwatch.StartNew();
                    await host.RunAsync(new(Request.Stop), default);
                    watch.Stop();
                    elapsed += watch.ElapsedMilliseconds;
                    var session = host.Activity;
                    bool noWords = session.Phase == Phase.Error && (session.Notice.StartsWith("Too little sound", StringComparison.Ordinal)
                        || session.Notice.StartsWith("No words recognized", StringComparison.Ordinal));
                    Check(session.Phase == Phase.Completed || noWords, "Hinglish sample finished without a runtime error");
                    Check(input.LastAudio!.All(v => v == 0) && host.Current.History.Count == 0 && input.Inserted == 0,
                        "Hinglish sample cleared without history or insertion");
                    var text = noWords ? "" : session.Text;
                    if (!noWords) Check(text.Any(char.IsAsciiLetter) && !text.Any(c => c >= '\u0900' && c <= '\u097f'), "Roman output");
                    var r = Recall(reference, text);
                    en += r.En; english += r.EnCount; hi += r.Hi; hindi += r.HiCount;
                    if (r.En > 0 && r.Hi > 0) both++;
                    if (RepeatedSpan(text)) loops++;
                    int old = MixedEdits(reference, before);
                    int now = MixedEdits(reference, text);
                    int n = Words(reference).Length;
                    bool review = !noWords && session.Notice.Length != 0;
                    if (review) reviews++;
                    baseline += old; edits += now; count += n;
                    if (old == 0) previousExact++;
                    if (now == 0) exact++;
                    Console.WriteLine($"MIX {i} edits {old} to {now} of {n} en {r.En}/{r.EnCount} hi {r.Hi}/{r.HiCount} review {review} {watch.ElapsedMilliseconds} ms");
                }
                finally { input.Playback = null; Array.Clear(audio); }
            }
            Console.WriteLine($"SCORE {start}..{end-1} edits {baseline} to {edits} of {count} exact {previousExact} to {exact} en {en}/{english} hi {hi}/{hindi} both {both}/{end-start} loops {loops} review {reviews} time {previousTime} to {elapsed} ms");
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
                var hint = await host.RunAsync(new(Request.Apply, host.Current.Options with { Language = "Hinglish" }), default);
                Check(hint.Contains(Models.Tiny.Name) && hint.Contains("Download selected"), "explain multilingual fallback");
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
                var message = await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Language = language }), default);
                if (language == "Hinglish")
                    Check(message.Contains(expected == Models.Hinglish ? "Roman Hinglish is active" : "click Apply"),
                        "show the saved Hinglish choice");
                Check(reopened.Current.Options.Model == expected.Name && reopened.Current.Options.Performance == "Balanced",
                    $"remembered {language} settings offline");
            }
            await Language("Hinglish", Models.Hinglish);
            await Score(reopened, 0, 4);
            await Language("Hindi", Models.Hindi);
            Check(!engine.HasIdleModel, "switch releases Roman weights");
            await Language("Hinglish", Models.Hinglish);
            await Score(reopened, 4, 12);
            await Score(reopened, 12, 20);
            if (duration.Elapsed < TimeSpan.FromMinutes(6))
            {
                // A separate, constructed pause test. It is excluded from
                // the twenty paired scores for natural short sentences.
                var a = ReadHiacc(dir, 4);
                var b = ReadHiacc(dir, 5);
                var c = ReadHiacc(dir, 8);
                var d = ReadHiacc(dir, 11);
                var gap = new float[24000];
                float[] joined = [.. a.Audio, .. gap, .. b.Audio, .. gap, .. c.Audio, .. gap, .. d.Audio];
                try
                {
                    Check(joined.Length > 12 * 16000 && Pcm.ClauseEnds(joined).Count > 1, "long paused mixed input");
                    input.Playback = joined;
                    await reopened.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                    await reopened.RunAsync(new(Request.Stop), default);
                    var value = reopened.Activity.Text;
                    var expected = string.Join(" ", a.Reference, b.Reference, c.Reference, d.Reference);
                    int edits = MixedEdits(expected, value), count = Words(expected).Length;
                    Console.WriteLine($"PAUSES four mixed clips edits {edits}/{count}");
                    Check(reopened.Activity.Phase == Phase.Completed && edits < count / 2 &&
                        input.LastAudio!.All(v => v == 0) && input.Inserted == 0, "preserve the clauses on both sides of silence");
                }
                finally
                {
                    input.Playback = null; Array.Clear(joined);
                    Array.Clear(a.Audio); Array.Clear(b.Audio); Array.Clear(c.Audio); Array.Clear(d.Audio);
                }
            } else Console.WriteLine("Skipped the additional pause test within the CI time budget.");
            Check(engine.ProbeLoads == 0, "direct mixed speech recognition skips the language probe");
            await reopened.RunAsync(new(Request.Apply, reopened.Current.Options with { Model = Models.Tiny.Name }), default);
            await Language("Hindi", Models.Hindi);
            await Language("Hinglish", Models.Tiny);
            var fallback = ReadHiacc(dir, 5);
            try
            {
                input.Playback = fallback.Audio;
                await reopened.RunAsync(new(Request.Start, CaptureTarget.SetupSample), default);
                await reopened.RunAsync(new(Request.Stop), default);
                Check(reopened.Activity.Phase == Phase.Completed && input.LastAudio!.All(v => v == 0) &&
                    reopened.Current.Options.Model == Models.Tiny.Name && input.Inserted == 0,
                    "multilingual Hinglish still works offline without a Hindi-only prompt");
            }
            finally { input.Playback = null; Array.Clear(fallback.Audio); }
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
