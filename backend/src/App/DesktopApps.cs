using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Voice.App;

// Each alias maps to a fixed operation. No spoken string is resolved as a
// filename, shell command or shortcut. Searches use a fixed HTTPS endpoint.
internal static class DesktopApps
{
    sealed record App(string Name, string[] Aliases, string? RelativePath = null, string? PerUserPath = null);

    static readonly App[] Catalog =
    [
        new("Notepad", ["note pad", "notebook", "note book", "windows notepad",
            "text editor", "नोटपैड", "नोट पैड", "नोटपेड", "नोट पेड", "नोटबुक", "नोट बुक"]),
        new("Calculator", ["calc", "कैलकुलेटर", "कैल्कुलेटर"]),
        new("Paint", ["ms paint", "m s paint", "microsoft paint", "पेंट", "एम एस पेंट"]),
        new("File Explorer", ["explorer", "windows explorer", "file manager", "files",
            "फाइल एक्सप्लोरर", "फ़ाइल एक्सप्लोरर", "फाइल मैनेजर"]),
        new("Settings", ["windows settings", "system settings", "pc settings", "setting", "सेटिंग", "सेटिंग्स"]),
        new("Downloads", ["downloads folder", "download folder", "डाउनलोड्स"]),
        new("Documents", ["documents folder", "my documents", "डॉक्यूमेंट्स"]),
        new("Pictures", ["pictures folder", "photos folder", "photos", "पिक्चर्स"]),
        new("Desktop", ["desktop folder", "डेस्कटॉप"]),
        new("Music", ["music folder"]),
        new("Videos", ["videos folder"]),
        new("YouTube", ["you tube", "यूट्यूब"]),
        new("GitHub", ["git hub"]),
        new("LinkedIn", ["linked in", "linked-in", "linked in profile", "linkedin profile", "linkedin profiles",
            "linkedin people", "लिंक्डइन", "लिंक्ड इन", "लिंकडिन", "लिंक्डइन प्रोफाइल"]),
        new("Wikipedia", ["wiki", "विकिपीडिया"]),
        new("Google Maps", ["maps", "गूगल मैप्स"]),
        new("Google", ["गूगल"]),
        new("Chrome", ["google chrome", "chrome browser", "google chrome browser", "क्रोम", "गूगल क्रोम"],
            @"Google\Chrome\Application\chrome.exe", @"Google\Chrome\Application\chrome.exe"),
        new("Edge", ["microsoft edge", "edge browser", "माइक्रोसॉफ्ट एज"],
            @"Microsoft\Edge\Application\msedge.exe"),
        new("Brave", ["brave browser", "ब्रेव", "ब्रेव ब्राउजर"],
            @"BraveSoftware\Brave-Browser\Application\brave.exe", @"BraveSoftware\Brave-Browser\Application\brave.exe"),
        new("Firefox", ["mozilla firefox", "fire fox", "फायरफॉक्स"], @"Mozilla Firefox\firefox.exe"),
        new(EditorProject.Editor, ["antigravity", "antigravity i d e", "google antigravity", "google antigravity ide", "एंटीग्रैविटी", "एंटी ग्रेविटी"],
            @"Antigravity IDE\Antigravity IDE.exe", @"Programs\Antigravity IDE\Antigravity IDE.exe"),
        new("VS Code", ["vscode", "v s code", "visual studio code", "वी एस कोड", "वीएस कोड"],
            @"Microsoft VS Code\Code.exe", @"Programs\Microsoft VS Code\Code.exe"),
        new("Word", ["ms word", "m s word", "microsoft word", "एम एस वर्ड", "माइक्रोसॉफ्ट वर्ड"],
            @"Microsoft Office\root\Office16\WINWORD.EXE"),
        new("Excel", ["ms excel", "m s excel", "microsoft excel", "एक्सेल", "एम एस एक्सेल"],
            @"Microsoft Office\root\Office16\EXCEL.EXE"),
        new("PowerPoint", ["power point", "microsoft powerpoint", "ms powerpoint", "ppt", "पावर पॉइंट", "पावरपॉइंट"],
            @"Microsoft Office\root\Office16\POWERPNT.EXE")
    ];

    static readonly Dictionary<string, string> Names = Catalog
        .SelectMany(app => app.Aliases.Append(app.Name).Select(alias => (alias, app.Name)))
        .ToDictionary(pair => pair.alias.Normalize(), pair => pair.Name, StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, App> Extra = Catalog.Where(a => a.RelativePath != null)
        .ToDictionary(a => "Open " + a.Name, StringComparer.Ordinal);

    static readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal)
    {
        ["Open Downloads"] = "shell:Downloads", ["Open Documents"] = "shell:Personal",
        ["Open Pictures"] = "shell:My Pictures", ["Open Desktop"] = "shell:Desktop",
        ["Open Music"] = "shell:My Music", ["Open Videos"] = "shell:My Video"
    };
    public static IEnumerable<string> ExtraSteps => Extra.Keys.Concat(Folders.Keys).Concat(BrowserSearch.SiteNames.Select(s => "Open " + s)).Append(EditorProject.Step);
    public static bool IsExtra(string step) => step == EditorProject.Step || Extra.ContainsKey(step) || Folders.ContainsKey(step)
        || step.StartsWith("Open ", StringComparison.Ordinal) && BrowserSearch.Home(step[5..]) != null;
    public static string? Resolve(string words)
    {
        var text = CommandParser.Key(words).ToLowerInvariant().Normalize();
        text = Regex.Replace(text, @"\banti[-‐‑ ]gravity\b", "antigravity");
        text = Regex.Replace(text, @"^(?:the |my |a |an )?(?:new |blank )?", "");
        text = Regex.Replace(text, @"(?: app| application)?(?: for me)?(?:,? please)?$", "");
        return Names.GetValueOrDefault(text.Trim());
    }

    // Match capabilities, independent of sentence order or phrasing. An alias
    // must be a complete word, so "edge" does not match "knowledge".
    internal static string[] Mentioned(string goal)
    {
        // Prefer the longest match at each location. "Google Chrome" is
        // one destination, while "Chrome and Google" names two.
        string text = goal.Normalize();
        var hits = Names.SelectMany(pair => Regex.Matches(text, @"(?<![\p{L}\p{M}\d])" + Regex.Escape(pair.Key) +
            @"(?![\p{L}\p{M}\d])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(100)).Select(m => (m.Index, m.Length, pair.Value)));
        var result = new List<string>();
        int end = 0;
        foreach (var hit in hits.OrderBy(h => h.Index).ThenByDescending(h => h.Length))
        {
            if (hit.Index < end) continue;
            result.Add(hit.Value);
            end = hit.Index + hit.Length;
        }
        return result.Distinct().ToArray();
    }

    static string? InstalledPath(App app)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            string? relative = folder == Environment.SpecialFolder.LocalApplicationData ? app.PerUserPath : app.RelativePath;
            string root = Environment.GetFolderPath(folder);
            if (relative == null || !Path.IsPathFullyQualified(root)) continue;
            string path = Path.Combine(root, relative);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public static bool Available(string step) => step == EditorProject.Step
        ? Available(EditorProject.Launch) && EditorProject.Find() != null
        : !Extra.TryGetValue(step, out var app) || InstalledPath(app) != null;

    internal static ProcessStartInfo StartInfo(string step, string? query = null)
    {
        if (Folders.TryGetValue(step, out var folder))
        {
            if (query != null) throw new ArgumentException("A folder cannot take a query.");
            var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false };
            explorer.ArgumentList.Add(folder);
            return explorer;
        }
        if (step.StartsWith("Open ", StringComparison.Ordinal) &&
            BrowserSearch.Home(query == null ? step[5..] : BrowserSearch.Handler(step[5..])) is string home)
            return new ProcessStartInfo(query == null ? home : BrowserSearch.Address(step[5..], query))
                { UseShellExecute = true };
        string target = query != null && step.StartsWith("Open ", StringComparison.Ordinal)
            ? "Open " + BrowserSearch.Handler(step[5..]) : step;
        bool workspace = step == EditorProject.Step;
        if (!Extra.TryGetValue(workspace ? EditorProject.Launch : target, out var app) || InstalledPath(app) is not string path)
            throw new InvalidOperationException("App is unavailable.");
        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false
        };
        if (workspace)
        {
            if (query != null) throw new ArgumentException("A workspace cannot take a query.");
            start.ArgumentList.Add(EditorProject.Find() ?? throw new IOException("Lilt workspace unavailable."));
        }
        else if (query != null) start.ArgumentList.Add(BrowserSearch.Address(step[5..], query));
        return start;
    }

    public static void Open(string step, string? query = null)
    {
        var info = StartInfo(step, query);
        using var process = Process.Start(info);
        if (!info.UseShellExecute && process == null) throw new IOException();
    }
}
