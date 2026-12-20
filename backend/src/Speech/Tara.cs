#if SPEECH
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Voice.Contracts;

namespace Voice.Speech;

// One worker per active model. Only a verified installation path is passed
// as an argument. Requests and responses use anonymous pipes.
internal sealed class Tara : IDisposable
{
    readonly Process process;
    public string PathName { get; }
    public string Device { get; private set; } = "";
    public bool Graph { get; private set; }

    public Tara(string weights)
    {
        PathName = Path.GetFullPath(weights);
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(PathName)!, "..", "TaraRuntime"));
        var info = new ProcessStartInfo(Path.Combine(root, "Scripts", "python.exe"))
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var resource = typeof(Tara).Assembly.GetManifestResourceStream("Voice.Speech.tara_worker.py")
            ?? throw new InvalidDataException("Tara worker missing.");
        using var reader = new StreamReader(resource);
        foreach (string arg in new[] { "-I", "-B", "-u", "-X", "utf8", "-c", reader.ReadToEnd(), PathName })
            info.ArgumentList.Add(arg);
        info.Environment["HF_HUB_OFFLINE"] = "1";
        info.Environment["TRANSFORMERS_OFFLINE"] = "1";
        info.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        process = Process.Start(info) ?? throw new IOException("Tara failed to start.");
        // Libraries can issue warnings. Drain without retaining any content.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    public async Task<SpeechResult> DecodeAsync(float[] samples, string language, string performance, CancellationToken ct)
    {
        if (samples.Length is < 1600 or > 1920000) throw new ArgumentOutOfRangeException(nameof(samples));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        using var stop = token.Register(Terminate);
        var header = new byte[6];
        BinaryPrimitives.WriteInt32LittleEndian(header, samples.Length);
        header[4] = language switch { "English" => 0, "Hindi" => 1, "Hinglish" or "Hinglish (Roman)" => 2, _ => throw new ArgumentException() };
        header[5] = performance == "Accuracy" ? (byte)3 : (byte)1;
        // One cleared chunk bounds the bridge copy even for two-minute takes.
        byte[] audio = new byte[Math.Min(samples.Length, 16000) * sizeof(float)];
        try
        {
            token.ThrowIfCancellationRequested();
            var stream = process.StandardInput.BaseStream;
            await stream.WriteAsync(header, token);
            for (int offset = 0; offset < samples.Length; offset += 16000)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(16000, samples.Length - offset);
                MemoryMarshal.AsBytes(samples.AsSpan(offset, count)).CopyTo(audio);
                await stream.WriteAsync(audio.AsMemory(0, count * sizeof(float)), token);
            }
            await stream.FlushAsync(token);
            Array.Clear(audio);
            string line = await process.StandardOutput.ReadLineAsync(token)
                ?? throw new InvalidDataException("The Tara runtime stopped.");
            token.ThrowIfCancellationRequested();
            if (line.Length > 131072) throw new InvalidDataException("Unexpected Tara response size.");
            using var response = JsonDocument.Parse(line);
            var root = response.RootElement;
            var text = root.GetProperty("text").GetString()?.Trim() ?? "";
            Device = root.GetProperty("device").GetString() ?? "";
            Graph = root.TryGetProperty("graph", out var graph) && graph.GetBoolean();
            bool review = root.GetProperty("review").GetBoolean();
            if (language == "Hinglish (Roman)") text = TaraOutput.Latin(text);
            return new SpeechResult(text, review || TaraOutput.Suspect(text, samples.Length));
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        finally { Array.Clear(audio); }
    }

    void Terminate()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        Terminate();
        process.Dispose();
    }
}
#else
namespace Voice.Speech;
#endif

public static class TaraOutput
{
    public static bool IsModel(string path) =>
        string.Equals(Path.GetFileName(path), "trelis-tara-v1.safetensors", StringComparison.OrdinalIgnoreCase);

    // Deterministic transliteration, never translation. English runs, numbers,
    // names in Latin letters, punctuation and repetitions stay in place.
    public static string Latin(string mixed) =>
        System.Text.RegularExpressions.Regex.Replace(mixed.Normalize(),
            @"[\u0900-\u0963\u0971-\u097f]+", m => RomanWord(m.Value),
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    static readonly Dictionary<string, string> Common = new(StringComparer.Ordinal)
    {
        ["मैं"]="main", ["में"]="mein", ["है"]="hai", ["हैं"]="hain", ["हूँ"]="hoon", ["हूं"]="hoon",
        ["ये"]="ye", ["यह"]="yeh", ["वह"]="woh", ["एक"]="ek", ["और"]="aur", ["नहीं"]="nahi",
        ["क्यों"]="kyun", ["क्या"]="kya", ["भी"]="bhi", ["की"]="ki", ["ही"]="hi", ["तो"]="to",
        ["आप"]="aap", ["मेरा"]="mera", ["मेरी"]="meri", ["मुझे"]="mujhe", ["कैसे"]="kaise",
        ["ठीक"]="theek", ["पर"]="par", ["इस"]="is", ["उस"]="us", ["लिए"]="liye", ["कोई"]="koi",
        ["अपने"]="apne", ["अपना"]="apna", ["अपनी"]="apni", ["चाहिए"]="chahiye", ["अभी"]="abhi",
        ["कुछ"]="kuch", ["सभी"]="sabhi", ["भाई"]="bhai", ["बात"]="baat", ["साथ"]="saath"
    };

    static readonly Dictionary<char, string> Sounds = new()
    {
        ['क']="k",['ख']="kh",['ग']="g",['घ']="gh",['ङ']="ng",['च']="ch",['छ']="chh",['ज']="j",
        ['झ']="jh",['ञ']="ny",['ट']="t",['ठ']="th",['ड']="d",['ढ']="dh",['ण']="n",['त']="t",
        ['थ']="th",['द']="d",['ध']="dh",['न']="n",['प']="p",['फ']="ph",['ब']="b",['भ']="bh",
        ['म']="m",['य']="y",['र']="r",['ल']="l",['व']="v",['श']="sh",['ष']="sh",['स']="s",['ह']="h",
        ['ळ']="l",['अ']="a",['आ']="aa",['इ']="i",['ई']="i",['उ']="u",['ऊ']="oo",['ऋ']="ri",
        ['ए']="e",['ऐ']="ai",['ओ']="o",['औ']="au",['ा']="a",['ि']="i",['ी']="i",['ु']="u",
        ['ू']="oo",['ृ']="ri",['े']="e",['ै']="ai",['ो']="o",['ौ']="au",['ॉ']="o",['ॅ']="e",
        ['ँ']="n",['ं']="n",['ः']="h",['्']="",['़']="",['ऑ']="o",['ऍ']="e"
    };

    static string RomanWord(string word)
    {
        if (Common.TryGetValue(word, out var direct)) return direct;
        var result = new System.Text.StringBuilder();
        bool Consonant(char letter) => letter is >= 'क' and <= 'ह';
        for (int i = 0; i < word.Length; i++)
        {
            char c = word[i];
            string glyph = Sounds.GetValueOrDefault(c, c.ToString());
            if (Consonant(c) && i + 1 < word.Length && word[i + 1] == '़')
            {
                glyph = c switch { 'फ' => "f", 'ज' => "z", 'क' => "q", 'ड' => "d", 'ढ' => "dh", _ => glyph };
                i++;
            }
            result.Append(glyph);
            if (!Consonant(c) || i + 1 >= word.Length) continue;
            char next = word[i + 1];
            if (next is 'ं' or 'ँ' || (Consonant(next) &&
                !(i > 0 && Consonant(word[i - 1]) && i + 2 < word.Length && word[i + 2] is >= 'ा' and <= 'ौ')))
                result.Append('a');
        }
        return result.ToString();
    }

    // Do not silently paste implausibly long or looping guesses. Preserve
    // the original words for review, including intentional repetitions.
    public static bool Suspect(string text, int samples)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 7 * samples / 16000.0 + 6) return true;
        for (int span = 1; span <= 8; span++)
        {
            int matched = 0;
            for (int i = span; i < words.Length; i++)
            {
                if (string.Equals(words[i], words[i - span], StringComparison.OrdinalIgnoreCase))
                {
                    if (++matched >= Math.Max(4, 2 * span)) return true;
                }
                else matched = 0;
            }
        }
        return false;
    }
}
