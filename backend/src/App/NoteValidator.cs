using System.Text;
using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

public static class NoteValidator
{
    // Permit punctuation, whitespace, case and a few standalone hesitations only.
    // Protect units, decimals, phone prefixes, dates, mail addresses and both scripts.
    static readonly Regex Tokens = new(
        @"[\p{L}\p{M}\p{Nd}]+(?:[-_./:@,'’+][\p{L}\p{M}\p{Nd}]+)*|[.,:]\p{Nd}+|[^\s.,!?।…;:“”""]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    static IEnumerable<string> Words(string text) =>
        Tokens.Matches(text.Normalize(NormalizationForm.FormC)).Select(m => m.Value);

    public static string Finish(string accepted)
    {
        var text = Regex.Replace(accepted.Trim(), @" {2,}", " ");
        if (text.Length >= NoteDraft.Limit) return text;
        char last = text[^1];
        if (last is >= '\u0900' and <= '\u0963') return text + "।";
        if (char.IsAsciiLetter(last)) return text + ".";
        return text;
    }

    public static bool Accept(string raw, string? cleaned)
    {
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length > NoteDraft.Limit ||
            cleaned.Any(char.IsControl) || cleaned.Length > raw.Length * 2 + 12) return false;
        using var result = Words(cleaned).GetEnumerator();
        bool more = result.MoveNext(), kept = false;
        foreach (string word in Words(raw))
        {
            if (more && string.Equals(word, result.Current, StringComparison.OrdinalIgnoreCase))
            {
                more = result.MoveNext();
                kept = true;
            }
            else if (word is not ("um" or "uh" or "umm" or "uhh")) return false;
        }
        return kept && !more;
    }
}
