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

    static readonly Regex Prefix = new(
        @"^(?:please )?(?:search(?: the web)?(?: for)?|look up|सर्च करो|search karo)(?:[,:]?\s+|$)(?<query>.*)$",
        Flags, TimeSpan.FromMilliseconds(100));
    static readonly Regex Suffix = new(
        @"^(?<query>.+?)\s+(?:search|सर्च)\s+(?:karo|kar do|करो|कर दो)$", Flags, TimeSpan.FromMilliseconds(100));
    static readonly Regex InBrowser = new(
        @"^(?<query>.+?)\s+(?:on|in|using)\s+(?<app>[\p{L}\p{M} ]{1,40})$", Flags, TimeSpan.FromMilliseconds(100));

    public static bool IsSearch(string name) =>
        name.StartsWith("Search ", StringComparison.Ordinal) && Providers.ContainsKey(name[7..]);
    public static bool IsBrowser(string? app) => app != null && Providers.ContainsKey(app);
    public static bool StartsQuery(string text) => Prefix.IsMatch(text);
    public static string Address(string browser, string query)
    {
        if (!Providers.TryGetValue(browser, out var url) || string.IsNullOrWhiteSpace(query) ||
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
        if (browser == null)
        {
            var named = InBrowser.Match(query);
            if (named.Success && DesktopApps.Resolve(named.Groups["app"].Value) is string name && IsBrowser(name))
            {
                browser = name;
                query = named.Groups["query"].Value.Trim();
            }
        }
        if (!IsBrowser(browser))
            throw new ArgumentException("Name the browser, for example “Open Chrome and search for ChatGPT”. No steps ran.");
        if (Regex.IsMatch(query, @"^(?:for|this|it|that|the clipboard|my clipboard|the source|the result|karo|करो)$", Flags))
            throw new ArgumentException("Say the words to search for. No steps ran.");
        return new("Search " + browser, query);
    }
}
