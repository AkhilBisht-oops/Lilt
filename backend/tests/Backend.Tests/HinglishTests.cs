using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Voice.Contracts;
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

    static async Task MixedBench(string folder, string dir)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        using var models = new Models(folder, http);
        var engine = new WindowsSpeech();
        async Task Score(string label, string path, string language, string mode, int limit)
        {
            int en = 0, english = 0, hi = 0, hindi = 0, loops = 0;
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < limit; i++)
            {
                var (audio, reference) = ReadHiacc(dir, i);
                try
                {
                    SpeechSignal.BoostQuiet(audio);
                    long t = timer.ElapsedMilliseconds;
                    var text = await engine.RecognizeAsync(audio, path, language, mode, default);
                    var r = Recall(reference, text);
                    en += r.En; english += r.EnCount; hi += r.Hi; hindi += r.HiCount;
                    if (RepeatedSpan(text)) loops++;
                    Console.WriteLine($"MIX {label} clip {i} English {r.En}/{r.EnCount} Hindi {r.Hi}/{r.HiCount} words {Words(text).Length}/{Words(reference).Length} {timer.ElapsedMilliseconds - t} ms");
                }
                finally { Array.Clear(audio); }
            }
            Console.WriteLine($"SCORE {label} English {en}/{english} Hindi {hi}/{hindi} loops {loops} {timer.ElapsedMilliseconds} ms");
        }
        try
        {
            string trial = Path.Combine(dir, "trial.bin");
            await Score("Roman-short", trial, "Hinglish (Roman)", "Balanced", 4);
            await Score("Roman-full", trial, "Hinglish (Roman)", "Accuracy", 4);
            engine.ReleaseModel();
            await models.InstallAsync(Models.Tiny.Name, null, new ProgressSink(), default);
            await models.InstallAsync(Models.Small.Name, null, new ProgressSink(), default);
            engine.ResolveProbe = ct => models.ResolveAsync(Models.Tiny.Name, ct);
            var small = await models.ResolveAsync(Models.Small.Name, default);
            await Score("Small", small!, "Hinglish", "Balanced", 4);
        }
        finally { engine.ReleaseModel(); models.RemoveInstalled(); }
    }
}
