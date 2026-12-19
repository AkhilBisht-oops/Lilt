using System.Text.RegularExpressions;
using Voice.Contracts;

namespace Voice.Core;

public static class Formatting
{
    // Never reinterpret user-supplied replacements as regular expressions or substitute them twice.
    public static string Transform(string raw, Options options)
    {
        var text = raw.Trim();
        if (text.Length == 0) return "";
        var rules = options.Rules.Where(r => r.Enabled && r.Language == options.Language && r.Trigger.Length > 0)
            .OrderByDescending(r => r.Trigger.Length).ToArray();
        var phrase = text.TrimEnd('.', '!', '?', '।').Trim();
        var snippet = rules.FirstOrDefault(r => r.Snippet && r.Trigger.Equals(phrase, StringComparison.OrdinalIgnoreCase));
        if (snippet != null) return snippet.Output;
        if (options.Format)
        {
            text = Regex.Replace(text, @"[ \t]+", " ");
            text = Regex.Replace(text, @" +([,.!?।])", "$1");
        }
        var words = rules.Where(r => !r.Snippet)
            .DistinctBy(r => r.Trigger, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.Trigger, r => r.Output, StringComparer.OrdinalIgnoreCase);
        if (words.Count > 0)
        {
            string pattern = @"(?<![\p{L}\p{M}\p{N}_])(?:" + string.Join("|", words.Keys.Select(Regex.Escape))
                + @")(?![\p{L}\p{M}\p{N}_])";
            text = Regex.Replace(text, pattern, m => words.GetValueOrDefault(m.Value, m.Value),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        if (text.Length > 0 && options.Punctuation && !".!?।…:;\"”’".Contains(text[^1]))
            text += options.Language == "Hindi" ? "।" : ".";
        return text;
    }

    public static int WordCount(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

public sealed class SilenceGate
{
    private int voiceFrames;
    private TimeSpan last;
    public bool HeardSpeech => voiceFrames >= 3;
    public bool Observe(double level, TimeSpan elapsed, bool detect)
    {
        if (level >= .017) { voiceFrames++; last = elapsed; }
        return elapsed.TotalSeconds >= 120 || (detect && HeardSpeech && (elapsed - last).TotalSeconds >= 1.8);
    }
}
