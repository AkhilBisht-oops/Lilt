using System.Globalization;
using System.Text.RegularExpressions;

namespace Voice.App;

// A deliberately small arithmetic grammar. No code evaluator and no raw tokens
// are sent to another application. Only the normalized keys can be invoked.
public sealed record Calculation(string Keys, decimal Answer)
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    public string Display => Keys.Replace("*", " × ").Replace("/", " ÷ ").Replace("+", " + ").Replace("-", " − ")
        + " = " + Answer.ToString("#,0.############################", Invariant);
    const string Hint = "Try “Open Calculator and calculate 5 times 100 times 60”. Use numbers and simple arithmetic only.";
    static readonly Regex Command = new(
        @"^(?:(?:open|launch|start|run|ओपन) (?:the |my )?(?:calculator|कैलकुलेटर)(?: app)?[.।,:]?\s+(?:(?:and then|and|then|aur|phir|और|फिर)\s+)?|(?:calculator|कैलकुलेटर) (?:kholo|खोलो|open karo)[.।,:]?\s+(?:(?:and|aur|phir|और|फिर)\s+)?)?(?:calculate|compute|work out|solve|कैलकुलेट|गणना करो)(?:\s+|[,:]\s*)(?:what is |the result of )?(?<body>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    public static Calculation? FromCommand(string instruction)
    {
        var m = Command.Match(instruction);
        return m.Success ? Parse(m.Groups["body"].Value) : null;
    }

    // A math question returns the local answer without opening an app.
    public static Calculation? FromQuestion(string instruction)
    {
        var match = Regex.Match(instruction.Trim(),
            @"^(?:what is|what['’]s|how much is|what does)\s+(.+?)(?:\s+equal)?[?.!।]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        try { return Parse(match.Groups[1].Value); }
        catch (ArgumentException) { return null; }
    }

    static string ReadNumber(string word)
    {
        if (Regex.IsMatch(word, @"^\d{1,3}(,\d{3})+(\.\d+)?$")) word = word.Replace(",", "");
        if (Regex.IsMatch(word, @"^[0-9]+(?:\.[0-9]+)?$"))
        {
            if (word.Replace(".", "").Length > 15) throw new ArgumentException("Use at most 15 digits per number.");
            return decimal.Parse(word, Invariant).ToString("0.###############", Invariant);
        }
        string[] units = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
            "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        string[] tens = ["twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        string[] parts = word.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = 0, i = 0;
        if (parts.Length >= 2 && parts[1] == "hundred" && Array.IndexOf(units, parts[0]) is >= 1 and <= 9)
        {
            n = 100 * Array.IndexOf(units, parts[0]); i = 2;
        }
        if (i < parts.Length)
        {
            int digit = Array.IndexOf(units, parts[i]);
            int ten = Array.IndexOf(tens, parts[i]);
            if (digit >= 0 && i + 1 == parts.Length) n += digit;
            else if (ten >= 0 && i + 2 >= parts.Length)
            {
                n += 10 * (ten + 2);
                if (i + 1 < parts.Length)
                {
                    int last = Array.IndexOf(units, parts[i + 1]);
                    if (last is < 1 or > 9) throw new ArgumentException(Hint);
                    n += last;
                }
            }
            else throw new ArgumentException(Hint);
        }
        if (parts.Length == 0) throw new ArgumentException(Hint);
        return n.ToString(Invariant);
    }

    public static Calculation Parse(string expression)
    {
        if (expression.Length > 240) throw new ArgumentException("Use a shorter calculation.");
        string s = expression.Trim().TrimEnd('.', '।', '?', '!').ToLowerInvariant();
        for (int i = 0; i < 10; i++) s = s.Replace((char)('०' + i), (char)('0' + i));
        s = Regex.Replace(s, @"(?<=[a-z])-(?=[a-z])", " ");
        s = Regex.Replace(s, @"\b(?:multiply|multiplied|multiplying)(?:\s+(?:by|with))?\b|\b(?:times|into|x)\b|(?<=\d)x(?=\d)|×|गुणा|गुना|मल्टीप्लाई(?: बाय)?", "*");
        s = Regex.Replace(s, @"\b(?:divide|divided)(?:\s+by)?\b|÷|भाग(?: दो)?", "/");
        s = Regex.Replace(s, @"\b(?:plus|add)\b|प्लस", "+");
        s = Regex.Replace(s, @"\b(?:minus|subtract)\b|माइनस|−", "-");
        var tokens = Regex.Split(s, @"([+*/-])");
        if (tokens.Length is < 3 or > 19) throw new ArgumentException(Hint);
        if (s.IndexOfAny(['+', '-']) >= 0 && s.IndexOfAny(['*', '/']) >= 0)
            throw new ArgumentException("Use addition and subtraction, or multiplication and division, in one calculation.");
        string keys = ReadNumber(tokens[0].Trim());
        decimal result = decimal.Parse(keys, Invariant);
        for (int i = 1; i < tokens.Length; i += 2)
        {
            string next = ReadNumber(tokens[i + 1].Trim());
            decimal number = decimal.Parse(next, Invariant);
            keys += tokens[i] + next;
            if ((tokens[i] == "*" && number > 1 && Math.Abs(result) > 999_999_999_999_999m / number) ||
                (tokens[i] == "/" && number is > 0 and < 1 && Math.Abs(result) > 999_999_999_999_999m * number))
                throw new ArgumentException("This calculation exceeds the supported display range.");
            result = tokens[i] switch
            {
                "+" => result + number,
                "-" => result - number,
                "*" => result * number,
                "/" when number != 0 => result / number,
                "/" => throw new ArgumentException("Cannot divide by zero."),
                _ => throw new ArgumentException(Hint)
            };
            if (keys.Length > 64 || Math.Abs(result) > 999_999_999_999_999m)
                throw new ArgumentException("This calculation exceeds the supported display range.");
        }
        return new(keys, result);
    }
}
