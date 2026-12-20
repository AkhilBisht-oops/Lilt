using System.Text;
using System.Text.RegularExpressions;
using Voice.Contracts;

namespace Voice.Core;

// Opt-in editing of this one transcript. No access to the target app, keys,
// clipboard, previous recordings or the profile. Never execute replacement text.
internal static class IntelligentDictation
{
    const RegexOptions Flags = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(250);
    static Regex Pattern(string pattern) => new(pattern, Flags, Budget);

    // Reserve quoted speech, inline code, addresses, filenames and paths before
    // interpreting cues. A dictionary expansion is likewise one literal span.
    const string Literals = """
        (?:“[^”\r\n]+”|"[^"\r\n]+"|`[^`\r\n]+`|(?<!\w)'[^'\r\n]+'(?!\w)|(?:https?://|www\.|[a-z]:\\)\S+|[\w.+-]+@[\w.-]+\.\w+|[\w-]+(?:\.[\p{L}_][\w-]*)+)
        """;
    static readonly Regex Slot = Pattern("\uE000([0-9]+)\uE001");
    static readonly Regex Filler = Pattern(
        @"(?<![^\s,;:!?।.])(?:uh+m*|um+|erm+|उम्म+|अम्म+)(?![^\s,;:!?।.]|[.]\S)[,;:]?[ \t]*");
    static readonly Regex Correction = Pattern(
        @"(?<!\d,)(?<![\p{L}\p{M}\p{N}_./:+$€£₹-])(?<old>[\p{L}\p{M}\p{N}]+)[,.।]? +"
      + @"(?:i mean|sorry|मेरा मतलब(?: है)?|mera matlab(?: hai)?|सॉरी),? +"
      + @"(?<new>[\p{L}\p{M}\p{N}]+)(?![\p{L}\p{M}\p{N}_/+:-]|[.,]\d)");
    static readonly HashSet<string> Days = new(StringComparer.OrdinalIgnoreCase) {
        "monday","tuesday","wednesday","thursday","friday","saturday","sunday",
        "सोमवार","मंगलवार","बुधवार","गुरुवार","शुक्रवार","शनिवार","रविवार",
        "somvar","somwar","mangalwar","budhwar","guruwar","shukrawar","shanivar","ravivar"
    };
    static readonly HashSet<string> Numbers = new(StringComparer.OrdinalIgnoreCase) {
        "one","two","three","four","five","six","seven","eight","nine","ten","eleven","twelve",
        "एक","दो","तीन","चार","पाँच","पांच","छह","सात","आठ","नौ","दस","ग्यारह","बारह",
        "ek","do","teen","char","chaar","paanch","panch","chhe","saat","aath","nau","das","gyarah","barah"
    };
    const string Prefix = @"(?:lilt|लिल्ट|लilt|voice command|वॉइस कमांड)[,:.।]?[ \t]+";
    const string Delete = @"(?:delete (?:the )?last word|पिछला शब्द हटाओ|pichla shabd hatao|डिलीट (?:द )?लास्ट (?:वर्ड|word))";
    static readonly Regex Cue = Pattern(
        @"(?<![\p{L}\p{M}\p{N}_-])(?:"
      // A conjunction immediately introducing the edit is not the word to delete.
      + @"(?:(?:and|और|aur)[,]?[ \t]+)?" + Prefix + @"(?:to |insert )?(?<delete>" + Delete + ")"
      + @"|(?:" + Prefix + @"|lilt(?=bullet point))(?:insert )?"
      + @"(?<action>new paragraph|new line|next line|bullet point|start over|"
      + @"comma|full stop|question mark|exclamation mark|colon|नई लाइन|नया पैराग्राफ़?|नई पंक्ति|"
      + @"nayi line|nai line|naya paragraph|फिर से शुरू करो|"
      + @"कॉमा|पूर्ण विराम|प्रश्न चिह्न))(?![\p{L}\p{M}\p{N}_-])[,.!?।:;]?[ \t]*");
    // "Let to" can be a misheard prefix. It is never itself an active
    // command. Consider just one repair, gated by an exact saved phrase.
    static readonly Regex UnclearDelete = Pattern(
        @"(?<=\s)(?:and|aur|और) let to (?=delete (?:the )?last word[,.।]?\s+\S)");
    static readonly Regex Start = Pattern(@"(^• |^|[.!?।]\uE002?\s+|\n+)([a-z]+)(?![\p{L}\p{M}\p{N}_-])");
    static readonly Regex EnglishQuestion = Pattern(
        @"^(?:(?:what|where|when|why|how|who|which) (?:is|are|am|was|were|can|did|do|does|will|would|should|time|many|much)|"
      + @"(?:can|could|will|would|do|did|are|have|should) (?:i|you|we|they)|is (?:there|this|that|it))\s+\S");
    static readonly Regex IndicQuestion = Pattern(
        @"^(?:क्या|kya|कहाँ|कहां|कब|kaise|kahan|kab)\s+\S|(?:^|\s)(?:कब|कहाँ|कहां|क्यों|kab|kahan|kyun|kya|क्या)\s+(?:है|हैं|हो|होगा|hai|hain|ho|hoga)$");

    static readonly Regex Scale = Pattern(
        @"^(?:[0-9०-९]+|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand|million|lakh|crore|सौ|हज़ार|हजार|लाख|करोड़|sau|hazaar|hazar|point|दशमलव)$");

    static string Correct(Match match, string source, bool indic)
    {
        var from = match.Groups["old"].Value;
        var to = match.Groups["new"].Value;
        bool Number(string word) => word.All(char.IsDigit) || (Numbers.Contains(word)
            && (indic || !word.Equals("do", StringComparison.OrdinalIgnoreCase)
                && !word.Equals("teen", StringComparison.OrdinalIgnoreCase)
                && !word.Equals("char", StringComparison.OrdinalIgnoreCase)));
        if (Days.Contains(from) && Days.Contains(to)) return to;
        if (!Number(from) || !Number(to)) return match.Value;
        // Leave compound amounts and digit groups intact. The adjacent word
        // can change the meaning of a superficially simple number correction.
        var left = source.AsSpan(0, match.Index).TrimEnd();
        var right = source.AsSpan(match.Index + match.Length).TrimStart();
        int i = left.Length, j = 0;
        while (i > 0 && !char.IsWhiteSpace(left[i - 1])) i--;
        while (j < right.Length && !char.IsWhiteSpace(right[j])) j++;
        string before = left[i..].ToString(), after = right[..j].ToString().TrimEnd('.', ',', '!', '?', '।');
        if (Scale.IsMatch(before) || Scale.IsMatch(after) || NumberWord(before) || NumberWord(after)) return match.Value;
        return to;

        bool NumberWord(string word) => word.Length > 0 && Number(word);
    }

    static string Commands(string text, out bool deleted)
    {
        deleted = false;
        var buffer = new StringBuilder(text.Length);
        int offset = 0;
        foreach (Match match in Cue.Matches(text))
        {
            buffer.Append(text, offset, match.Index - offset);
            offset = match.Index + match.Length;
            while (buffer.Length > 0 && buffer[^1] is ' ' or '\t' or ',') buffer.Length--;
            if (match.Groups["delete"].Success)
            {
                int end = buffer.Length;
                while (buffer.Length > 0 && !char.IsWhiteSpace(buffer[^1])) buffer.Length--;
                deleted |= end != buffer.Length;
                continue;
            }
            string action = match.Groups["action"].Value.ToLowerInvariant();
            switch (action)
            {
                case "start over": case "फिर से शुरू करो":
                    buffer.Clear();
                    deleted = false;
                    break;
                case "new paragraph": case "नया पैराग्राफ": case "नया पैराग्राफ़": case "naya paragraph":
                    if (buffer.Length > 0) buffer.Append("\n\n");
                    break;
                case "new line": case "next line": case "नई लाइन": case "नई पंक्ति": case "nayi line": case "nai line":
                    if (buffer.Length > 0) buffer.Append('\n');
                    break;
                case "bullet point":
                    if (buffer.Length > 0 && buffer[^1] != '\n') buffer.Append('\n');
                    buffer.Append("• ");
                    break;
                default:
                    if (buffer.Length > 0 && buffer[^1] is '.' or '।') buffer.Length--;
                    if (buffer.Length == 0 || buffer[^1] == '\n') break;
                    char mark = action switch
                    {
                        "comma" or "कॉमा" => ',',
                        "question mark" or "प्रश्न चिह्न" => '?',
                        "exclamation mark" => '!',
                        "colon" => ':',
                        "पूर्ण विराम" => '।',
                        _ => '.'
                    };
                    // An explicit full stop wins over question inference.
                    buffer.Append(mark);
                    if (mark is '.' or '।') buffer.Append('\uE002');
                    buffer.Append(' ');
                    break;
            }
        }
        return buffer.Append(text, offset, text.Length - offset).ToString().Trim();
    }

    static string Punctuate(string line, Options options)
    {
        if (line.Length == 0 || !options.Punctuation) return line;
        line = Start.Replace(line, match =>
        {
            var word = match.Groups[2].Value;
            if (word.Any(char.IsUpper)) return match.Value;
            return match.Groups[1].Value + char.ToUpperInvariant(word[0]) + word[1..];
        });
        // Only infer a question for the final sentence. Preserve explicit marks.
        if (".।".Contains(line[^1]) || char.IsLetterOrDigit(line[^1]) || line[^1] is >= '\u0900' and <= '\u0963')
        {
            string stem = line.TrimEnd('.', '।');
            int boundary = stem.LastIndexOfAny(['.', '!', '?', '।']);
            var tail = stem[(boundary + 1)..].TrimStart();
            if (EnglishQuestion.IsMatch(tail) || (options.Language != "English" && IndicQuestion.IsMatch(tail)))
                return stem + "?";
        }
        return line;
    }

    internal static string Apply(string text, Options options, string? dictionary, Dictionary<string, string> words,
        IEnumerable<Rule> corrections)
    {
        if (text.IndexOfAny(['\uE000', '\uE001', '\uE002']) >= 0 || text.Length > 32768) return text;
        List<(string Text, bool IsWord)> literals = [];
        string pattern = dictionary == null ? Literals : Literals + "|(?<word>" + dictionary + ")";
        text = Regex.Replace(text, pattern, m =>
        {
            bool isWord = words.TryGetValue(m.Value, out var replacement);
            literals.Add((replacement ?? m.Value, isWord));
            return "\uE000" + (literals.Count - 1) + "\uE001";
        }, Flags, Budget);

        bool atStart = false;
        text = Filler.Replace(text, m =>
        {
            if (m.Value.Count(char.IsUpper) > 1) return m.Value;
            atStart |= m.Index == 0;
            return "";
        }).Trim();
        if (atStart) text = text.TrimStart(' ', '\t', '.', ',', '!', '?', '।', ':', ';');
        text = Correction.Replace(text, m => Correct(m, text, options.Language != "English"));
        string candidate = text;
        bool uncertain = false;
        if (corrections.Any() && UnclearDelete.IsMatch(text) && !Cue.IsMatch(text))
        {
            candidate = UnclearDelete.Replace(text, "Lilt ", 1);
            uncertain = true;
        }
        var edited = Commands(candidate, out bool deleted);
        if (!uncertain) text = edited;
        // An edited phrase can consist of words that weren't adjacent in the
        // original transcript. Match it exactly, before restoring literal slots.
        // Neither quoted text nor replacement output can trigger another rule.
        if (deleted && edited.Length > 0 && !edited.Contains('\uE000') && !edited.Contains('\n'))
        {
            var phrase = edited.EndsWith('.') || edited.EndsWith('।') ? edited[..^1].TrimEnd() : edited;
            var key = Regex.Replace(phrase, @"[ \t]+", " ", Flags, Budget).Normalize();
            var rule = corrections.FirstOrDefault(r => r.Trigger.Normalize().Equals(key, StringComparison.OrdinalIgnoreCase)
                || (uncertain && r.Output.Normalize().Equals(key, StringComparison.OrdinalIgnoreCase)));
            if (rule != null) return Formatting.EndSentence(rule.Output, options);
        }
        if (options.Format) text = Formatting.LayoutAndSpacing(text, options.Language, options.Punctuation);
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            // Restore case-sensitive words only after capitalisation.
            var formatted = Punctuate(line, options).Replace("\uE002", "");
            bool literalTail = false;
            string result = Slot.Replace(formatted, m =>
            {
                var literal = literals[int.Parse(m.Groups[1].Value)];
                literalTail = !literal.IsWord && m.Index + m.Length == formatted.Length;
                return literal.Text;
            });
            lines[i] = literalTail || result.EndsWith(',') ? result : Formatting.EndSentence(result, options);
        }
        return string.Join("\n", lines).Trim();
    }
}
