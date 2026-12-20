using System.Text.RegularExpressions;
using Voice.Contracts;

namespace Voice.Core;

public static class Formatting
{
    // Only isolated layout cues between pieces of text. Ordinary phrases such
    // as "a new line of products" and literal snippets stay intact.
    static readonly Regex Layout = new(
        @"(?<left>[.,;:!?।])[ \t]*(?<cue>new line|new paragraph|नई लाइन|नयी लाइन|नया पैराग्राफ|नया पैराग्राफ़|न्यू लाइन|nayi line|nai line|naya paragraph)[ \t]*[.,;:!?।][ \t]*(?=\S)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    internal static string LayoutAndSpacing(string text, string language, bool punctuation)
    {
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @" +([,.!?।])", "$1");
        text = Layout.Replace(text, match =>
        {
            string cue = match.Groups["cue"].Value;
            if (language == "English" && !cue.StartsWith("new ", StringComparison.OrdinalIgnoreCase))
                return match.Value;
            string left = match.Groups["left"].Value;
            if (left is "," or ";") left = "";
            bool paragraph = cue.Contains("paragraph", StringComparison.OrdinalIgnoreCase) || cue.Contains("पैरा");
            return left + (paragraph ? "\n\n" : "\n");
        });
        if (language is "Hindi" or "Hinglish")
        {
            // Split a danda attached to the next sentence. Do not change
            // decimal points, file names or Latin abbreviations.
            text = Regex.Replace(text, @"।(?=[\p{L}\p{N}])", "। ");
            if (punctuation)
                text = Regex.Replace(text, @"(?<=[\u0900-\u0963])\.(?=\s|$)", "।");
        }
        return text;
    }

    // Never reinterpret user-supplied replacements as regular expressions or substitute them twice.
    public static string Transform(string raw, Options options)
    {
        string outputLanguage = options.Language;
        if (outputLanguage == Models.Roman) options = options with { Language = "Hinglish" };
        var text = raw.Trim();
        if (text.Length == 0 || options.WritingMode == "Verbatim") return text;
        // A dictated nukta consonant and its dictionary spelling can be
        // canonically identical but use different code points. Preserve the
        // user's replacement verbatim and never strip vowel signs or nuktas.
        bool normalize = options.Language is "Hindi" or "Hinglish";
        var rules = options.Rules.Where(r => r.Enabled && !r.AfterDelete && r.Language == options.Language && r.Trigger.Length > 0)
            .Select(r => normalize ? r with { Trigger = r.Trigger.Normalize() } : r)
            .OrderByDescending(r => r.Trigger.Length).ToArray();
        if (normalize && rules.Length != 0) text = text.Normalize();
        var phrase = text.TrimEnd('.', '!', '?', '।').Trim();
        var snippet = rules.FirstOrDefault(r => r.Snippet && r.Trigger.Equals(phrase, StringComparison.OrdinalIgnoreCase));
        if (snippet != null) return snippet.Output;
        var words = rules.Where(r => !r.Snippet)
            .DistinctBy(r => r.Trigger, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.Trigger, r => r.Output, StringComparer.OrdinalIgnoreCase);
        string? pattern = words.Count == 0 ? null : @"(?<![\p{L}\p{M}\p{N}_])(?:"
            + string.Join("|", words.Keys.Select(Regex.Escape)) + @")(?![\p{L}\p{M}\p{N}_])";
        if (options.WritingMode == "Intelligent")
        {
            var corrections = options.Rules.Where(r => r.Enabled && r.AfterDelete && !r.Snippet && r.Language == outputLanguage);
            try { return IntelligentDictation.Apply(text, options, pattern, words, corrections); }
            catch (RegexMatchTimeoutException) { return raw.Trim(); }
        }
        if (options.Format) text = LayoutAndSpacing(text, options.Language, options.Punctuation);
        if (pattern != null)
            text = Regex.Replace(text, pattern, m => words.GetValueOrDefault(m.Value, m.Value),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return EndSentence(text, options);
    }

    internal static string EndSentence(string text, Options options)
    {
        if (text.Length > 0 && options.Punctuation && !".!?।…:;\"”’".Contains(text[^1]))
            text += options.Language == "Hindi" ||
                (options.Language == "Hinglish" && text[^1] is >= '\u0900' and <= '\u0963') ? "।" : ".";
        return text;
    }

    public static int WordCount(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

// Shared by the live meter, pause detection and the final recording check.
// This is a signal floor, not a speech classifier.
public static class SpeechSignal
{
    public const double Floor = .003;
    public static double Meter(double rms) =>
        Math.Clamp((20 * Math.Log10(Math.Max(.0001, rms)) + 66) / 54, 0, 1);

    public static bool Audible(ReadOnlySpan<float> samples)
    {
        // Require 60 ms across 20 ms frames. A single click is insufficient.
        const int frame = 320;
        int audible = 0;
        for (int i = 0; i + frame <= samples.Length; i += frame)
        {
            double power = 0;
            foreach (float value in samples.Slice(i, frame)) power += value * value;
            if (power >= frame * Floor * Floor && ++audible >= 3) return true;
        }
        return false;
    }

    // A low-level Hindi or Hinglish recording may never cross the live meter threshold.
    // Require a sustained signal above its own background before attempting
    // recovery. This is a level check only. Results always require review.
    public static bool CanRecoverQuiet(ReadOnlySpan<float> samples)
    {
        const int frame = 320;
        int frames = samples.Length / frame;
        if (frames < 25) return false;
        var levels = new double[frames];
        try
        {
            for (int i = 0; i < frames; i++)
            {
                double power = 0;
                foreach (float value in samples.Slice(i * frame, frame)) power += value * value;
                levels[i] = Math.Sqrt(power / frame);
                if (!double.IsFinite(levels[i])) return false;
            }
            var ordered = (double[])levels.Clone();
            Array.Sort(ordered);
            double threshold = Math.Max(Floor / 16, ordered[frames / 5] * 4);
            Array.Clear(ordered);
            int active = 0, consecutive = 0, longest = 0;
            foreach (double level in levels)
            {
                if (level < threshold) { consecutive = 0; continue; }
                active++;
                longest = Math.Max(longest, ++consecutive);
            }
            return active >= 10 && longest >= 4;
        }
        finally { Array.Clear(levels); }
    }

    public static (int Start, int Length) SpeechWindow(ReadOnlySpan<float> samples, bool swift = false)
    {
        // Skip sustained near-silence at the ends. Leave 100 ms on each
        // side for AltSlate and 250 ms for Swift. Keep all internal pauses.
        const int frame = 320, minimumGap = 9600;
        int guard = swift ? 4000 : 1600;
        int first = -1, end = 0;
        for (int i = 0; i < samples.Length; i += frame)
        {
            var block = samples.Slice(i, Math.Min(frame, samples.Length - i));
            double power = 0;
            foreach (float v in block) power += v * v;
            if (power < block.Length * .0005 * .0005) continue;
            if (first < 0) first = i;
            end = i + block.Length;
        }
        if (first < 0 || end - first < 1600) return (0, samples.Length);
        int start = first >= minimumGap ? first - guard : 0;
        if (samples.Length - end >= minimumGap) end += guard;
        else end = samples.Length;
        return (start, end - start);
    }

    // Called on a disposable capture or a private comparison copy. Match
    // the two verified Roman filenames, leave other models and faint input
    // unchanged. Preserve the original recording length for the session.
    public static async Task<SpeechResult> DecodeAsync(ISpeechService engine, float[] samples,
        string path, string language, string mode, bool faint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        float[] selected = samples;
        if (language == "Hinglish" && !faint)
        {
            string name = Path.GetFileName(path);
            bool swift = name.Equals(Models.Swift.File, StringComparison.OrdinalIgnoreCase);
            if (swift || name.Equals(Models.Hinglish.File, StringComparison.OrdinalIgnoreCase))
            {
                var (start, length) = SpeechWindow(samples, swift);
                if (length < samples.Length) selected = samples.AsSpan(start, length).ToArray();
            }
        }
        try
        {
            BoostQuiet(selected, faint);
            return await engine.RecognizeWithReviewAsync(selected, path, language, mode, ct);
        }
        finally { if (!ReferenceEquals(samples, selected)) Array.Clear(selected); }
    }

    // Only after the signal check. Apply one gain to the entire clip so that
    // quiet consonants survive and pauses don't cause gain pumping.
    public static void BoostQuiet(Span<float> samples, bool recovering = false)
    {
        float peak = 0;
        foreach (float value in samples) peak = Math.Max(peak, Math.Abs(value));
        if (peak <= 0 || peak >= .35f) return;
        float gain = Math.Min(recovering ? 16f : 8f, .35f / peak);
        for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
    }
}

public sealed class SilenceGate
{
    private int voiceFrames;
    private TimeSpan last;
    public bool HeardSpeech => voiceFrames >= 3;

    double peak;
    // Assistant uses a shorter pause and adapts to a steady background below
    // the speaker's level. Leave ordinary dictation timing alone.
    public bool EndOfRequest(double level, TimeSpan elapsed)
    {
        peak = Math.Max(level, peak);
        double threshold = Math.Max(SpeechSignal.Floor, Math.Min(.025, peak * .10));
        if (level >= threshold)
        {
            if (!HeardSpeech && elapsed - last > TimeSpan.FromMilliseconds(350)) voiceFrames = 0;
            voiceFrames++;
            last = elapsed;
        }
        return HeardSpeech && elapsed - last >= TimeSpan.FromMilliseconds(1350);
    }

    public bool Observe(double level, TimeSpan elapsed, bool detect)
    {
        if (level >= SpeechSignal.Floor)
        {
            if (!HeardSpeech && (elapsed - last).TotalMilliseconds > 300) voiceFrames = 0;
            voiceFrames++;
            last = elapsed;
        }
        return elapsed.TotalSeconds >= 120 || (detect && HeardSpeech && (elapsed - last).TotalSeconds >= 2.8);
    }
}
