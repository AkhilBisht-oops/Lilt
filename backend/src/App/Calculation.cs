using System.Globalization;
using System.Text.RegularExpressions;

namespace Voice.App;

// A deliberately small arithmetic grammar. No code evaluator and no raw tokens
// are sent to another application. Only the normalized keys can be invoked.
public sealed record Calculation(string Keys, decimal Answer)
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    public bool NumberOnly => Keys.IndexOfAny(['+', '-', '*', '/']) < 0;
    public string Display => (NumberOnly ? "" :
        Keys.Replace("*", " × ").Replace("/", " ÷ ").Replace("+", " + ").Replace("-", " − ") + " = ")
        + Answer.ToString("#,0.############################", Invariant);
    const string Hint = "I couldn’t read the full calculation. Try “Calculate 5 times 60” or “Open Calculator and display 30,000”.";
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string App = @"(?:the |my )?(?:calculator|कैलकुलेटर|कैल्कुलेटर)(?: app)?";
    // Tara may render the leading “uh” as “a”. Resolve that ambiguity
    // only inside a complete Calculator request.
    static readonly Regex Launch = new(
        @"^(?:(?:(?:a[,.:]? )?open|launch|start|run|ओपन) " + App +
        @"|(?:calculator|कैलकुलेटर) (?:kholo|खोलो|open karo))[.।,:]?\s+(?:(?:and then|and|then|aur|phir|और|फिर)\s+)?",
        Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex Compute = new(
        @"^(?:calculate|compute|work out|solve|कैलकुलेट|गणना करो)(?:\s+|[,:]\s*)(?:what is |the result of )?(?<body>.+)$",
        Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex Show = new(
        @"^(?:display|show|enter|type|put)\s+(?:me )?(?:the )?(?:number |value )?(?<body>.+)$",
        Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex OnCalculator = new(@" (?:in|on|into) " + App + "$", Flags, TimeSpan.FromMilliseconds(150));

    public static Calculation? FromCommand(string instruction)
    {
        var launch = Launch.Match(instruction);
        string tail = instruction[launch.Length..];
        var calculate = Compute.Match(tail);
        if (calculate.Success) return Parse(calculate.Groups["body"].Value, allowNumber: false);

        // Speech can turn “calculate” into a repeated “calculator”. Require
        // the explicit launch and a complete expression with an operator.
        if (launch.Success && Regex.Match(tail, @"^(?:calculator|कैलकुलेटर|कैल्कुलेटर)[,:]?\s+", Flags)
            is { Success: true } repeated)
            return Parse(tail[repeated.Length..], allowNumber: false);

        var show = Show.Match(tail);
        if (!show.Success) return null;
        string body = show.Groups["body"].Value;
        var end = OnCalculator.Match(body);
        if (!launch.Success && !end.Success) return null;
        return Parse(end.Success ? body[..end.Index] : body);
    }

    // A math question returns the local answer without opening an app.
    public static Calculation? FromQuestion(string instruction)
    {
        var match = Regex.Match(instruction.Trim(),
            @"^(?:what is|what['’]s|how much is|what does)\s+(.+?)(?:\s+equal)?[?.!।]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        try { return Parse(match.Groups[1].Value, allowNumber: false); }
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
        // Scale words must descend and every group must be consumed.
        // “Thirty thousand” and “30 thousand” share the same numeric path.
        string[] parts = Regex.Replace(word, @"\s+", " ").Split(' ');
        long total = 0, previousScale = long.MaxValue;
        int start = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            long scale = parts[i].TrimEnd(',') switch
            {
                "billion" => 1_000_000_000, "million" => 1_000_000,
                "thousand" => 1_000, _ => 0
            };
            if (scale == 0) continue;
            if (scale >= previousScale) throw new ArgumentException(Hint);
            int group = SmallNumber(parts[start..i]);
            if (group == 0) throw new ArgumentException(Hint);
            total += group * scale;
            previousScale = scale;
            start = i + 1;
        }
        if (start == parts.Length) return total.ToString(Invariant);
        if (start > 0 && parts[start] == "and") start++;
        int tail = SmallNumber(parts[start..]);
        if (total > 0 && tail == 0) throw new ArgumentException(Hint);
        return (total + tail).ToString(Invariant);
    }

    static int SmallNumber(string[] parts)
    {
        if (parts.Length == 0) throw new ArgumentException(Hint);
        if (parts.Length == 1 && Regex.IsMatch(parts[0], @"^[0-9]{1,3}$"))
            return int.Parse(parts[0], Invariant);
        string[] units = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
            "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        string[] tens = ["twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        int n = 0, i = 0;
        if (parts.Length >= 2 && parts[1] == "hundred" && Array.IndexOf(units, parts[0]) is >= 1 and <= 9)
        {
            n = 100 * Array.IndexOf(units, parts[0]); i = 2;
            if (parts.Length > 3 && parts[i] == "and") i++;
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
        return n;
    }

    public static Calculation Parse(string expression, bool allowNumber = true)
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
        if ((!allowNumber && tokens.Length < 3) || tokens.Length > 19) throw new ArgumentException(Hint);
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
