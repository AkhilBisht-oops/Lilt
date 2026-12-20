using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

// Destinations come from the local catalog. Search text is always a literal
// value in one URL, never executable input or an additional argument.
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
        ["LinkedIn"] = ("https://www.linkedin.com/", "https://www.linkedin.com/search/results/people/?keywords="),
        ["GitHub"] = ("https://github.com/", "https://github.com/search?q="),
        ["Wikipedia"] = ("https://en.wikipedia.org/", "https://en.wikipedia.org/wiki/Special:Search?search="),
        ["Google Maps"] = ("https://www.google.com/maps", "https://www.google.com/maps/search/?api=1&query="),
        ["Google"] = ("https://www.google.com/", "https://www.google.com/search?q=")
    };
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
    static Regex Pattern(string pattern) => new(pattern, Flags, TimeSpan.FromMilliseconds(120));
    const string Verb = @"(?:search(?: the web)?(?: karo| करो)?|find|look up|look for|सर्च(?: करो)?|ढूंढो|खोजो)";
    const string Open = @"(?:open(?: up)?|launch|start|go to|visit|bring up|pull up|खोलो)";
    const string Profile = @"(?:linked[ -]?in|लिंक्ड ?इन|लिंकडिन)(?: (?:people|profiles?|प्रोफाइल|प्रोफ़ाइल))?";
    const string Site = @"(?:you ?tube|यूट्यूब|git ?hub|wiki(?:pedia)?|विकिपीडिया|google maps|maps|google|गूगल मैप्स|गूगल|" + Profile + ")";
    const string On = @"(?:on|in|pe|par|में|पर|पे)";
    static readonly Regex Compact = Pattern(@"^(?:" + Open + @" )?(?<app>[\p{L}\p{M} -]{2,32}?)(?: kholo| खोलो| me| mein| में)?[, :]+(?<rest>(?:" + Verb + @"|go to|visit)\b.*)$");
    static readonly Regex InApp = Pattern(@"^(?:in |on |using )?(?<app>[\p{L}\p{M} -]{2,32}?) (?:me |mein |में |par |पे |पर |kholo |खोलो )?(?<rest>" + Site + @" (?:pe|par|पर|पे|में) .+)$");
    static readonly Regex Prefix = Pattern(@"^(?:please )?" + Verb + @"(?: for)?(?:[,:]?\s+|$)(?<query>.*)$");
    static readonly Regex Suffix = Pattern(@"^(?<query>.+?)\s+(?:(?:search|सर्च) (?:karo|kar do|करो|कर दो)|ढूंढो|खोजो)$");
    static readonly Regex SiteOnly = Pattern(@"^(?:(?:" + Open + "|" + Verb + @")(?: for)? )?(?:on |in )?(?<site>" + Site + @")(?: kholo| खोलो)?$");
    static readonly Regex NamedSite = Pattern(@"^(?:on |in |the )?(?<site>" + Site + @") (?:for|of|of the|par|pe|पर|पे|में) (?<query>.+)$");
    static readonly Regex NamedPerson = Pattern(@"^(?:the )?(?:" + Profile + @")[,:]? (?:named |called |search (?:for )?)?(?<query>.+)$");
    static readonly Regex Possessive = Pattern(@"^(?<query>.+?)(?:['’]s| ka| की| का)? " + Profile + "$");
    static readonly Regex OnSite = Pattern(@"^(?<query>.+?)\s+(?:" + On + @"|using)\s+(?<app>[\p{L}\p{M} -]{1,40})$");
    static readonly Regex ProfileLead = Pattern(@"^(?:(?:the )?profiles? (?:of|for)|(?:a )?(?:person|people) (?:named|called)|प्रोफाइल|प्रोफ़ाइल) ");
    static readonly Regex Unspecified = Pattern(@"^(?:for|of|this|it|that|there|(?:the |my |your )?(?:clipboard|source|result|last message|answer|last answer|previous answer|password)|karo|करो|profile|people|search)$");
    static readonly Regex Continuation = Pattern(@"^(?:now |also |then |ab |अब )?(?:search(?: there| again| on the same site)?|look there|find there|वहाँ सर्च करो)(?: for)?[,:]? (?<query>.+?)$");

    public static bool IsSearch(string name) =>
        name.StartsWith("Search ", StringComparison.Ordinal) && Endpoint(name[7..]) != null;
    public static bool IsBrowser(string? app) => app != null && Endpoint(app) != null;
    public static bool IsQuery(string words) => Prefix.IsMatch(words) || Suffix.IsMatch(words);
    public static bool StartsQuery(string text) => Prefix.IsMatch(text) || CompactSearch(text) != null;

    static (string App, string Tail)? CompactSearch(string text)
    {
        var match = Suffix.IsMatch(text) ? InApp.Match(text) : System.Text.RegularExpressions.Match.Empty;
        if (!match.Success) match = Compact.Match(text);
        if (!match.Success || DesktopApps.Resolve(match.Groups["app"].Value) is not string app || !IsBrowser(app)) return null;
        return (app, match.Groups["rest"].Value);
    }

    // Only split an exact, known browser or site at the beginning of a clause.
    // The rest of the request may be literal content such as a note or question.
    public static IEnumerable<string> Separate(string clause)
    {
        if (CompactSearch(clause) is { } split)
        {
            yield return "Open " + split.App;
            yield return split.Tail;
        }
        else yield return clause;
    }

    public static string? Scope(string part)
    {
        var match = SiteOnly.Match(part);
        return match.Success ? Service(match.Groups["site"].Value) : null;
    }

    static string? Service(string words)
    {
        string? name = DesktopApps.Resolve(words);
        if (name != null && Sites.ContainsKey(name)) return name;
        return Regex.IsMatch(words, "^" + Profile + "$", Flags) ? "LinkedIn" : null;
    }

    public static string Address(string browser, string query)
    {
        if (Endpoint(browser) is not string url || string.IsNullOrWhiteSpace(query) ||
            query.Length > 400 || query.Any(char.IsControl) || !query.Any(char.IsLetterOrDigit) ||
            Unspecified.IsMatch(query.Trim()))
            throw new ArgumentException("Say the words to search for, up to 400 characters. Nothing opened.");
        return url + Uri.EscapeDataString(query);
    }

    internal sealed class NeedQuery(string destination) : ArgumentException(
        destination.StartsWith("LinkedIn", StringComparison.Ordinal)
            ? "Who should I look for on LinkedIn? Say “Search for” followed by a name."
            : "What should I look for? Say “Search for” followed by the search words.")
    {
        public string Destination => destination;
    }

    static string Target(string? browser, string site)
    {
        if (browser == null || browser == site) return site;
        if (Providers.ContainsKey(browser)) return site + " via " + browser;
        throw new ArgumentException("Choose one search destination. No steps ran.");
    }

    public static StepDraft? Read(string words, string? browser, string? scope = null)
    {
        var match = Prefix.Match(words);
        if (!match.Success) match = Suffix.Match(words);
        if (!match.Success) return null;
        string query = match.Groups["query"].Value.Trim();
        // A named browser at the end applies to the entire site search.
        var suffix = OnSite.Match(query);
        if (suffix.Success && DesktopApps.Resolve(suffix.Groups["app"].Value) is string app && Providers.ContainsKey(app))
        {
            if (browser != null && browser != app) throw new ArgumentException("Choose one browser. No steps ran.");
            browser = app;
            query = suffix.Groups["query"].Value;
            suffix = OnSite.Match(query);
        }
        string? service = null;
        var prefix = NamedSite.Match(query);
        if (prefix.Success)
        {
            service = Service(prefix.Groups["site"].Value);
            query = prefix.Groups["query"].Value;
        }
        else if (suffix.Success && Service(suffix.Groups["app"].Value) is string site)
        {
            service = site;
            query = suffix.Groups["query"].Value;
        }
        else if (Service(query) is string missing && (missing == "LinkedIn" || browser == null && scope == null))
            throw new NeedQuery(Target(browser, missing));
        else if (NamedPerson.Match(query) is { Success: true } person)
        {
            service = "LinkedIn";
            query = person.Groups["query"].Value;
        }
        else if (Possessive.Match(query) is { Success: true } profile)
        {
            service = "LinkedIn";
            query = profile.Groups["query"].Value;
        }
        if (scope != null && service != null && scope != service)
            throw new ArgumentException("Choose one site per search. No steps ran.");
        if ((service ?? scope) is string selected) browser = Target(browser, selected);
        if (browser == null && Regex.IsMatch(words, @"^(?:please )?find ", Flags))
            return null;
        if (!IsBrowser(browser))
            throw new ArgumentException("Name the browser or site, for example “Search YouTube for piano”. No steps ran.");
        if (browser!.StartsWith("LinkedIn", StringComparison.Ordinal))
        {
            query = ProfileLead.Replace(query, "");
            if (query.Length == 0 || query.Equals("for", StringComparison.OrdinalIgnoreCase))
                throw new NeedQuery(browser);
        }
        return new("Search " + browser, query.Trim());
    }

    public static StepDraft? Continue(string words, string destination, bool clarifying)
    {
        var follow = Continuation.Match(words);
        if (!follow.Success) return null;
        if (!clarifying && !Regex.IsMatch(words,
            @"^(?:now |also |then |ab |अब |search (?:there|again|on the same site) |look there |find there |वहाँ सर्च करो )", Flags))
            return null;
        string query = follow.Groups["query"].Value;
        if (!CommandParser.SingleSearch(query))
            throw new ArgumentException("Give one follow-up search at a time. No steps ran.");
        // Parse an explicitly named new destination as a fresh request.
        if (NamedSite.IsMatch(query) || NamedPerson.IsMatch(query) || Possessive.IsMatch(query) ||
            Scope(query) != null || OnSite.IsMatch(query)) return null;
        _ = Address(destination, query);
        return new("Search " + destination, query);
    }
}
