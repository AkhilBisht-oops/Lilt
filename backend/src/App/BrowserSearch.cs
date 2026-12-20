using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

// Only a named browser and an explicit search verb can create one of these
// steps. Neither the address nor a process argument can come from the query.
internal static class BrowserSearch
{
    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Dictionary<string, string> Providers = new(StringComparer.Ordinal)
    {
        ["Chrome"] = "https://www.google.com/search?q=",
        ["Edge"] = "https://www.bing.com/search?q=",
        ["Firefox"] = "https://www.google.com/search?q=",
        ["Brave"] = "https://search.brave.com/search?q="
    };

    static readonly Dictionary<string, (string Home, string Search)> Sites = new(StringComparer.Ordinal)
    {
        ["YouTube"] = ("https://www.youtube.com/", "https://www.youtube.com/results?search_query="),
        ["GitHub"] = ("https://github.com/", "https://github.com/search?q="),
        ["Wikipedia"] = ("https://en.wikipedia.org/", "https://en.wikipedia.org/wiki/Special:Search?search="),
        ["Google Maps"] = ("https://www.google.com/maps", "https://www.google.com/maps/search/?api=1&query="),
        ["Google"] = ("https://www.google.com/", "https://www.google.com/search?q=")
    };
    static readonly Regex NamedSite = new(@"^(?:on |in )?(?<site>you ?tube|git ?hub|wiki(?:pedia)?|google maps|maps|google) for (?<query>.+)$",
        Flags, TimeSpan.FromMilliseconds(100));
    public static IEnumerable<string> SiteNames => Sites.Keys;
    public static string? Home(string name) => Sites.TryGetValue(name, out var site) ? site.Home : null;

    // A site may use the default browser or an explicitly named browser.
    public static string Handler(string target) => target.Split(" via ", StringSplitOptions.None)[^1];
    static string? Endpoint(string target)
    {
        if (Providers.TryGetValue(target, out string? engine)) return engine;
        var parts = target.Split(" via ", StringSplitOptions.None);
        if (parts.Length > 2 || parts.Length == 2 && !Providers.ContainsKey(parts[1])) return null;
        return Sites.TryGetValue(parts[0], out var site) ? site.Search : null;
    }
    static readonly Regex Prefix = new(
        @"^(?:please )?(?:search(?: the web)?(?: for)?|look up|सर्च करो|search karo)(?:[,:]?\s+|$)(?<query>.*)$",
        Flags, TimeSpan.FromMilliseconds(100));
    static readonly Regex Suffix = new(
        @"^(?<query>.+?)\s+(?:search|सर्च)\s+(?:karo|kar do|करो|कर दो)$", Flags, TimeSpan.FromMilliseconds(100));
    static readonly Regex InBrowser = new(
        @"^(?<query>.+?)\s+(?:on|in|using)\s+(?<app>[\p{L}\p{M} ]{1,40})$", Flags, TimeSpan.FromMilliseconds(100));

    public static bool IsSearch(string name) =>
        name.StartsWith("Search ", StringComparison.Ordinal) && Endpoint(name[7..]) != null;
    public static bool IsBrowser(string? app) => app != null && Endpoint(app) != null;
    public static bool StartsQuery(string text) => Prefix.IsMatch(text);
    public static string Address(string browser, string query)
    {
        if (Endpoint(browser) is not string url || string.IsNullOrWhiteSpace(query) ||
            query.Length > 400 || query.Any(char.IsControl) || !query.Any(char.IsLetterOrDigit))
            throw new ArgumentException("Say the browser and up to 400 characters to search for.");
        return url + Uri.EscapeDataString(query);
    }

    public static StepDraft? Read(string words, string? browser)
    {
        var match = Prefix.Match(words);
        if (!match.Success) match = Suffix.Match(words);
        if (!match.Success) return null;
        string query = match.Groups["query"].Value.Trim();
        var prefix = NamedSite.Match(query);
        var suffix = InBrowser.Match(query);
        var service = prefix.Success ? DesktopApps.Resolve(prefix.Groups["site"].Value)
            : suffix.Success ? DesktopApps.Resolve(suffix.Groups["app"].Value) : null;
        if (service != null && Sites.ContainsKey(service))
        {
            if (browser != null && !Providers.ContainsKey(browser) && browser != service)
                throw new ArgumentException("Choose one search destination. No steps ran.");
            browser = browser != null && Providers.ContainsKey(browser) ? service + " via " + browser : service;
            query = (prefix.Success ? prefix : suffix).Groups["query"].Value.Trim();
        }
        else if (browser == null)
        {
            var named = suffix;
            if (named.Success && DesktopApps.Resolve(named.Groups["app"].Value) is string name && IsBrowser(name))
            {
                browser = name;
                query = named.Groups["query"].Value.Trim();
            }
        }
        if (!IsBrowser(browser))
            throw new ArgumentException("Name the browser, for example “Open Chrome and search for ChatGPT”. No steps ran.");
        if (Regex.IsMatch(query, @"^(?:for|this|it|that|the clipboard|my clipboard|the source|the result|my last message|your answer|the answer|my last answer|karo|करो)$", Flags))
            throw new ArgumentException("Say the words to search for. No steps ran.");
        return new("Search " + browser, query);
    }
}
