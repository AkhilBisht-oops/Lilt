using System.Globalization;
using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

// A command is an explicit sequence of known verbs. Text from the clipboard,
// dictation history, the writing model and step arguments never enters this parser.
internal static class CommandParser
{
    public const int Limit = 8;
    public const string Calculate = "Calculate";
    public const string Site = "Open website", Wait = "Wait", Remind = "Set reminder",
        OpenNote = "Open new note in Notepad", Note = "Save note", Copy = "Copy source", Email = "Draft email", Shorten = "Shorten text",
        Explain = "Explain text", Max = "Maximize", Min = "Minimize", Restore = "Restore";
    public static readonly string[] Apps = ["Notepad", "Calculator", "Paint"];
    public static readonly string[] Steps =
    [
        "Open Notepad", "Open Calculator", "Open Paint", "Open File Explorer", "Open Settings",
        Calculate, Max, Min, Restore, Wait, Note, OpenNote, Remind, Copy, Site, Shorten, Explain, Email
    ];
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Split = new(
        @"(?:\s*[,.;।]?\s+(?:and\s+then|then|and|aur\s+phir|phir|fir|aur|और\s+फिर|फिर|और)\s*[,.:]?\s+|\s*;\s*|[.।,]\s+(?=(?:open|launch|start|maximi[sz]e|minimi[sz]e|restore|wait|save|remind)\b))",
        Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex Action = new(
        @"^(?:please\s+)?(?:(?<verb>open|launch|start|खोलो|ओपन|minimi[sz]e|maximi[sz]e|restore)\s+(?<app>.+?)|(?<app>.+?)\s+(?<verb>kholo|khol do|खोलो|खोल दो|open karo|open kar do|ओपन करो|minimi[sz]e karo|maximi[sz]e karo|restore karo))$",
        Flags, TimeSpan.FromMilliseconds(150));
    static readonly Regex WriteNote = new(
        @"^(?:please )?(?:open|launch) (?:notepad|note pad)(?:,\s*|\s+)(?:and then |and |then )?(?:type|write)(?:\s+|[:.,]\s*)(?<body>.+)$",
        Flags | RegexOptions.Singleline, TimeSpan.FromMilliseconds(150));
    static readonly Regex Delay = new(@"^(?:wait|pause)(?: for)? (\w+) (?:seconds?|secs?)$", Flags);
    static readonly Regex Reminder = new(@"^(?:remind me in|set a reminder in) (\w+) (minutes?|mins?|hours?)(?: to| for)?[,:]? (.+)$", Flags);
    static readonly Regex Run = new(@"^(?:run routine|start routine|run|चलाओ)\s+(.+)$", Flags);

    // Strip only complete leading hesitation tokens. Never search inside
    // questions, negations, notes or other text for a command to run.
    static readonly Regex Hesitation = new(
        @"^(?:(?:uh+|um+|ah+|erm+|hmm+|अ[ःं]?|आ|उह|उम|हम्म)[\s,:.।…]+)+",
        Flags, TimeSpan.FromMilliseconds(150));
    static string WithoutHesitation(string text) => Hesitation.Replace(text.Trim(), "");

    // Questions mentioning actions are text only, including quoted commands.
    // A polite imperative such as “Could you open Calculator?” is still a
    // request when the complete sentence matches the command grammar.
    public static bool IsQuestion(string text)
    {
        string words = Key(WithoutHesitation(text));
        return Regex.IsMatch(words,
            @"^(?:(?:(?:hey |hi )?(?:lilt|लिल्ट)|please|can you|could you|will you|would you)[, ]+)*(?:what|which|when|where|who|whose|why|how|tell me|show me how|describe|explain|define|is|are|was|were|does|do|did|can i|can we|could i|should|would it|kya|kaise|kyu|kyun|kaun|kab|क्या|कैसे|क्यों|कब|कौन)(?:\b|[’'])",
            Flags, TimeSpan.FromMilliseconds(150)) ||
            Regex.IsMatch(words, @"(?:^| )(?:kya hai|kaise (?:khole|kholu|kare|karen)|क्या है|कैसे खोलें|कैसे करें)(?: |$)", Flags);
    }

    public static string Key(string text) => Regex.Replace(text.Trim().TrimEnd('!', '.', '।', '?').Trim(), @"\s+", " ");
    static int Amount(string number) => number.ToLowerInvariant() switch
    {
        "a" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5,
        "six" => 6, "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10,
        "fifteen" => 15, "twenty" => 20, "thirty" => 30, "sixty" => 60,
        _ => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= 1440 ? n : 0
    };
    static string? App(string value) => Regex.Replace(value.ToLowerInvariant(), @"^(?:the |my )|(?: app| application| for me| please)$", "") switch
    {
        "notepad" or "note pad" or "नोटपैड" or "नोटपेड" => "Notepad",
        "calculator" or "कैलकुलेटर" or "कैल्कुलेटर" => "Calculator",
        "paint" or "पेंट" or "ms paint" => "Paint",
        "file explorer" or "explorer" => "File Explorer",
        "settings" or "windows settings" => "Settings",
        _ => null
    };

    public static bool IsWriting(string name) => name is Shorten or Explain or Email;
    public static bool IsControl(string name) => name is Min or Max or Restore;
    public static bool UsesSource(StepDraft step) => IsWriting(step.Name) || step.Name == Copy ||
        step.Name == Note && step.Parameter.Length == 0;

    public static StepDraft Validate(StepDraft step)
    {
        string value = step.Parameter.Trim();
        if (!Steps.Contains(step.Name) || value.Length > 1000 || value.Any(char.IsControl))
            throw new ArgumentException("Choose a listed step and use up to 1,000 characters on one line.");
        switch (step.Name)
        {
            case Calculate:
                value = Calculation.Parse(value).Keys;
                break;
            case Wait:
                int seconds = Amount(value);
                if (seconds is < 1 or > 30) throw new ArgumentException("Wait needs 1 to 30 seconds.");
                value = seconds.ToString(CultureInfo.InvariantCulture);
                break;
            case Min or Max or Restore:
                if (App(value) is not string target || !Apps.Contains(target))
                    throw new ArgumentException("Window actions need Notepad, Calculator or Paint.");
                value = target;
                break;
            case Site:
                if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    value.Any(c => c > 126 || char.IsWhiteSpace(c) || c is '\\' or '"' or '@') ||
                    !Uri.TryCreate(value, UriKind.Absolute, out var url) || url.HostNameType != UriHostNameType.Dns ||
                    !url.Host.Contains('.') || !url.IsDefaultPort || url.UserInfo != "" ||
                    url.Query != "" || url.Fragment != "" || !url.IsWellFormedOriginalString())
                    throw new ArgumentException("Use a full HTTPS address without sign-in details, query or fragment.");
                value = url.AbsoluteUri;
                break;
            case Remind:
                var parts = value.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || Amount(parts[0]) is not (>= 1 and <= 1440) || parts[1].Length > 240)
                    throw new ArgumentException("Use 1–1440 minutes followed by a short message, such as “15 Take a break”.");
                value = Amount(parts[0]).ToString(CultureInfo.InvariantCulture) + " " + parts[1];
                break;
            case Note:
                break;
            default:
                if (value != "") throw new ArgumentException(step.Name + " takes no parameter.");
                break;
        }
        return step with { Parameter = value };
    }

    public static StepDraft[] ValidateAll(StepDraft[] steps)
    {
        if (steps.Length is < 1 or > Limit) throw new ArgumentException("Use 1 to 8 steps.");
        var checkedSteps = steps.Select(Validate).ToArray();
        for (int i = 0; i < checkedSteps.Length; i++)
            if (checkedSteps[i].Name == OpenNote && (i == 0 || checkedSteps[i - 1].Name != Note))
                throw new ArgumentException("Put Save note directly before Open new note in Notepad.");
        if (checkedSteps.Skip(1).Any(s => IsWriting(s.Name)))
            throw new ArgumentException("Use one writing step at the beginning of a routine.");
        if (checkedSteps.All(s => s.Name == Wait))
            throw new ArgumentException("Add at least one action other than Wait.");
        return checkedSteps;
    }

    public static StepDraft[]? Parse(string instruction, Routine[] routines)
    {
        var normalized = Regex.Replace(WithoutHesitation(instruction),
            @"^(?:(?:(?:hey |hi )?(?:lilt|लिल्ट)|please|can you|could you|would you|will you|i want you to)[, ]+)+", "", Flags);
        if (Calculation.FromCommand(Key(normalized)) is Calculation math)
            return [new(Calculate, math.Keys)];
        var write = WriteNote.Match(normalized);
        if (write.Success)
        {
            string literal = write.Groups["body"].Value.Trim();
            if (Regex.IsMatch(literal, @"^(?:this|the source|the result|it)[.!।]?$", Flags)) literal = "";
            return ValidateAll([new(Note, literal), new(OpenNote, "")]);
        }
        string text = Key(normalized);
        var run = Run.Match(text);
        if (run.Success)
        {
            var saved = routines.FirstOrDefault(r => ("Run " + r.Trigger).Equals(text, StringComparison.OrdinalIgnoreCase))
                ?? routines.FirstOrDefault(r => r.Trigger.Equals(run.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            if (saved != null) return ValidateAll(saved.Steps);
            if (App(run.Groups[1].Value) is string builtin) return [new("Open " + builtin, "")];
            throw new ArgumentException("Unknown routine. Check the trigger under Routines.");
        }
        // Free text after a note or reminder is data, including any conjunctions.
        if (Regex.IsMatch(text, @"^save (?:a )?note (?:and |then |and then )open it in notepad$", Flags))
            return ValidateAll([new(Note, ""), new(OpenNote, "")]);
        if (Regex.IsMatch(text, @"^(?:save (?:a )?note|take a note|note banao|नोट बनाओ)(?:\s|[.:,।]|$)", Flags)) return null;
        int body = Regex.Match(text, @"\b(?:remind me in|set a reminder in)\b", Flags) is { Success: true } b ? b.Index : -1;
        var parts = Split.Split(body < 0 ? text : text[..body] + "\0");
        var steps = new List<StepDraft>();
        string? previousApp = null;
        foreach (var raw in parts)
        {
            string part = raw.Trim().TrimEnd('.', '।', '!', ',');
            if (body >= 0 && part == "\0") part = text[body..];
            var action = Action.Match(part);
            string verb = action.Groups["verb"].Value.ToLowerInvariant();
            string target = action.Groups["app"].Value;
            var app = target.Equals("it", StringComparison.OrdinalIgnoreCase) ? previousApp : App(target);
            StepDraft? step = null;
            if (action.Success && app != null)
            {
                step = verb.StartsWith("minimi", StringComparison.Ordinal) ? new(Min, app)
                    : verb.StartsWith("maximi", StringComparison.Ordinal) ? new(Max, app)
                    : verb.StartsWith("restore", StringComparison.Ordinal) ? new(Restore, app)
                    : new("Open " + app, "");
                previousApp = app;
            }
            else if (steps.LastOrDefault()?.Name.StartsWith("Open ", StringComparison.Ordinal) == true && App(part) is string next)
            {
                previousApp = next;
                step = new("Open " + next, "");
            }
            else if (Delay.Match(part) is { Success: true } delay)
                step = new(Wait, delay.Groups[1].Value);
            else if (Reminder.Match(part) is { Success: true } alarm)
            {
                int minutes = Amount(alarm.Groups[1].Value) * (alarm.Groups[2].Value.StartsWith("hour", StringComparison.OrdinalIgnoreCase) ? 60 : 1);
                step = new(Remind, minutes.ToString(CultureInfo.InvariantCulture) + " " + alarm.Groups[3].Value);
            }
            else step = part.ToLowerInvariant() switch
            {
                "save note" or "save a note" or "save as a note" or "save as note" or "save it as a note" or "note banao" or "नोट बनाओ" => new(Note, ""),
                "open it in notepad" or "open new note in notepad" => new(OpenNote, ""),
                "copy it" or "copy result" or "copy to clipboard" or "copy source" => new(Copy, ""),
                "shorten this" or "shorten text" or "shorten this text" or "summarize this" or "summarise this" => new(Shorten, ""),
                "explain this" or "explain this text" => new(Explain, ""),
                "draft email" or "draft an email" or "prepare an email" => new(Email, ""),
                _ => null
            };
            if (step == null)
            {
                if (steps.Count > 0 || Regex.IsMatch(part, @"^(?:please )?(?:calculate|compute|open|launch|close|shutdown|shut down|restart|uninstall|minimi[sz]e|maximi[sz]e|restore|wait|remind me|set a reminder)\b", Flags))
                    throw new ArgumentException("That sequence contains an unsupported step. Review the examples in Routines.");
                return null;
            }
            steps.Add(step);
        }
        return ValidateAll(steps.ToArray());
    }
}
