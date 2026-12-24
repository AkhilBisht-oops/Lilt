using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

// Destinations come from the local catalog. Search text is always a literal
// value in one URL, never executable input or an additional argument.
internal static partial class BrowserSearch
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
        ["LinkedIn"] = ("https://www.linkedin.com/", "https://www.linkedin.com/search/results/all/?keywords="),
        ["GitHub"] = ("https://github.com/", "https://github.com/search?q="),
        ["Wikipedia"] = ("https://en.wikipedia.org/", "https://en.wikipedia.org/wiki/Special:Search?search="),
        ["Google Maps"] = ("https://www.google.com/maps", "https://www.google.com/maps/search/?api=1&query="),
        ["Google"] = ("https://www.google.com/", "https://www.google.com/search?q=")
    };
    public static IEnumerable<string> SiteNames => Sites.Keys;
    public static string? Home(string name) => Sites.TryGetValue(name, out var site) ? site.Home : null;

    // A site may use the default browser or an explicitly named browser.
    public static string Handler(string target)
    {
        var parts = target.Split(" via ", StringSplitOptions.None);
        return parts.Length == 2 ? parts[1] : SiteName(target);
    }
    static string? Endpoint(string target)
    {
        if (Providers.TryGetValue(target, out string? engine)) return engine;
        var parts = target.Split(" via ", StringSplitOptions.None);
        if (parts.Length > 2 || parts.Length == 2 && !Providers.ContainsKey(parts[1])) return null;
        if (Lookup(parts[0]) is { SearchPath: string path } page) return Home(page.Site) + path;
        return Sites.TryGetValue(parts[0], out var site) ? site.Search : null;
    }
    static Regex Pattern(string pattern) => new(pattern, Flags, TimeSpan.FromMilliseconds(120));
    const string Verb = @"(?:search(?: the web)?(?: karo| करो)?|find|look up|look for|सर्च(?: करो)?|ढूंढो|खोजो)";
    const string Open = @"(?:open(?: up)?|launch|start|go to|visit|bring up|pull up|take me to|navigate to|show me|खोलो)";
    const string Profile = @"(?:linked[ -]?in|लिंक्ड ?इन|लिंकडिन)(?: (?:people|profiles?|प्रोफाइल|प्रोफ़ाइल))?";
    const string Site = @"(?:you ?tube|यूट्यूब|git ?hub|wiki(?:pedia)?|विकिपीडिया|google maps|maps|google|गूगल मैप्स|गूगल|" + Profile + ")";
    const string On = @"(?:on|in|pe|par|में|पर|पे)";
    static readonly Regex Compact = Pattern(@"^(?:" + Open + @" )?(?<app>[\p{L}\p{M} -]{2,32}?)(?: kholo| खोलो| me| mein| में)?[, :]+(?<rest>(?:" + Verb + @"|go to|visit|take me to|navigate to|show me)\b.*)$");
    static readonly Regex InApp = Pattern(@"^(?:in |on |using )?(?<app>[\p{L}\p{M} -]{2,32}?) (?:me |mein |में |par |पे |पर |kholo |खोलो )?(?<rest>" + Site + @" (?:pe|par|पर|पे|में) .+)$");
    static readonly Regex Prefix = Pattern(@"^(?:please )?" + Verb + @"(?: for)?(?:[,:]?\s+|$)(?<query>.*)$");
    static readonly Regex Suffix = Pattern(@"^(?<query>.+?)\s+(?:(?:search|सर्च) (?:karo|kar do|करो|कर दो)|ढूंढो|खोजो)$");
    static readonly Regex SiteOnly = Pattern(@"^(?:(?:" + Open + "|" + Verb + @")(?: for)? )?(?:on |in )?(?<site>" + Site + @")(?: kholo| खोलो)?$");
    const string Network = @"(?:linked[ -]?in|लिंक्ड ?इन|लिंकडिन)";
    const string ServiceWords = @"(?:you ?tube|यूट्यूब|git ?hub|wiki(?:pedia)?|विकिपीडिया|google maps|maps|google|गूगल मैप्स|गूगल|" + Network + ")";
    static readonly Regex Front = Pattern(@"^(?:on |in |the |my )?(?<site>" + ServiceWords + @")(?:['’]s)?(?:[, :] *|$)(?<detail>.*)$");
    static readonly Regex Back = Pattern(@"^(?<detail>.+?) (?:on |in |using |at )?(?:my |the )?(?<site>" + ServiceWords + @")$");
    static readonly Regex ProfileEnd = Pattern(@"^(?<name>.+?)(?:['’]s| ka| की| का)? " + Network + @" (?:profiles?|प्रोफाइल|प्रोफ़ाइल)$");
    static readonly Regex Embedded = Pattern(@"^(?:(?:the|my|a) )?(?:section|place|page|area|tab|part|screen) (?:on|in|of) " +
        @"(?<site>" + ServiceWords + @") (?<goal>(?:where|for|to|that|with) .+)$");
    static readonly Regex Navigate = Pattern(@"^(?:please )?" + Open + @" (?<query>.+)$");
    static readonly Regex NavigateEnd = Pattern(@"^(?<query>.+?) (?:kholo|open karo|खोलो|खोल दो)$");
    static readonly Regex OnSite = Pattern(@"^(?<query>.+?)\s+(?:" + On + @"|using)\s+(?<app>[\p{L}\p{M} -]{1,40})$");
    static readonly Regex ProfileLead = Pattern(@"^(?:(?:the )?profiles? (?:of|for)|(?:a )?(?:person|people) (?:named|called)|प्रोफाइल|प्रोफ़ाइल) ");
    static readonly Regex Unspecified = Pattern(@"^(?:for|of|this|it|that|there|(?:the |my |your )?(?:clipboard|source|result|last message|answer|last answer|previous answer|password)|karo|करो|profile|people|search)$");
    static readonly Regex Continuation = Pattern(@"^(?:now |also |then |ab |अब )?(?:search(?: there| again| on the same site)?|look there|find there|वहाँ सर्च करो)(?: for)?[,:]? (?<query>.+?)$");

    public static bool IsSearch(string name) =>
        name.StartsWith("Search ", StringComparison.Ordinal) && Endpoint(name[7..]) != null;
    public static bool IsBrowser(string? app) => app != null && Endpoint(app) != null;
    static readonly Regex NamedService = Pattern(@"\b" + ServiceWords + @"\b");
    public static bool Targeted(string words) => NamedService.IsMatch(words);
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
        if (!match.Success) return null;
        string site = match.Groups["site"].Value;
        return PersonWords.IsMatch(site[(site.LastIndexOf(' ') + 1)..]) ? "LinkedIn People" : Service(site);
    }

    static string? Service(string words)
    {
        string? name = DesktopApps.Resolve(words);
        if (name != null && Sites.ContainsKey(name)) return name;
        return Regex.IsMatch(words, "^" + Profile + "$", Flags) ? "LinkedIn" : null;
    }

    public static string Address(string browser, string query)
    {
        if (query.Length == 0 && ValidPage(browser))
            return Lookup(Base(browser))?.Url ?? Home(Base(browser))!;
        if (Endpoint(browser) is not string url || string.IsNullOrWhiteSpace(query) ||
            query.Length > 400 || query.Any(char.IsControl) || !query.Any(char.IsLetterOrDigit) ||
            Unspecified.IsMatch(query.Trim()))
            throw new ArgumentException("Say the words to search for, up to 400 characters. Nothing opened.");
        return url + Uri.EscapeDataString(query);
    }

    internal sealed class NeedQuery(string destination) : ArgumentException(
        destination.StartsWith("LinkedIn People", StringComparison.Ordinal)
            ? "Who should I look for on LinkedIn? Say “Search for” followed by a name."
            : "What should I look for? Say “Search for” followed by the search words.")
    {
        public string Destination => destination;
    }

    static string Target(string? browser, string site)
    {
        if (browser == null || browser == site || browser == SiteName(site)) return site;
        if (Providers.ContainsKey(browser)) return site + " via " + browser;
        throw new ArgumentException("Choose one search destination. No steps ran.");
    }

    public static StepDraft? Read(string words, string? browser, string? scope = null)
    {
        var match = Prefix.Match(words);
        if (!match.Success) match = Suffix.Match(words);
        bool opening = !match.Success;
        if (opening) match = Navigate.Match(words);
        if (!match.Success) match = NavigateEnd.Match(words);
        if (!match.Success) return null;
        string query = match.Groups["query"].Value.Trim();
        var suffix = OnSite.Match(query);
        if (suffix.Success && DesktopApps.Resolve(suffix.Groups["app"].Value) is string app && Providers.ContainsKey(app))
        {
            if (browser != null && browser != app) throw new ArgumentException("Choose one browser. No steps ran.");
            browser = app;
            query = suffix.Groups["query"].Value;
        }
        if (opening && DesktopApps.Resolve(query) is string known && !Sites.ContainsKey(known)) return null;
        string? site = null;
        bool literal = false;
        var front = Front.Match(query);
        var back = Back.Match(query);
        if (opening && Embedded.Match(query) is { Success: true } inside)
        {
            site = Service(inside.Groups["site"].Value);
            query = inside.Groups["goal"].Value;
        }
        else if (ProfileEnd.Match(query) is { Success: true } profile && !front.Success)
        {
            site = "LinkedIn";
            query = "profile of " + profile.Groups["name"].Value;
        }
        else if (front.Success)
        {
            site = Service(front.Groups["site"].Value);
            query = front.Groups["detail"].Value.Trim();
            literal = query.StartsWith("for ", StringComparison.OrdinalIgnoreCase);
            query = Regex.Replace(query, @"^(?:for|pe|par|पर|पे|में) ", "", Flags);
        }
        else if (back.Success)
        {
            site = Service(back.Groups["site"].Value);
            query = back.Groups["detail"].Value;
        }
        if (scope != null && site != null && SiteName(scope) != site)
            throw new ArgumentException("Choose one site per search. No steps ran.");
        if (scope == "LinkedIn People")
        {
            var who = Target(browser, scope);
            if (query.Length == 0) throw new NeedQuery(who);
            return new("Search " + who, query);
        }
        if ((site ?? scope) is string service)
        {
            if (service == "LinkedIn" && !literal && ProfileLead.IsMatch(query))
            {
                // “Open the profile of …” asks for someone else, even with an open verb.
                query = "profile " + ProfileLead.Replace(query, "");
                opening = false;
            }
            if (opening && query.Length > 0 && !IsBrowser(browser) && browser != null)
                browser = null;
            return SiteStep(service, browser, query, opening, literal);
        }
        if (opening || browser == null && Regex.IsMatch(words, @"^(?:please )?find ", Flags))
            return null;
        if (!IsBrowser(browser))
            throw new ArgumentException("Name the browser or site, for example “Search YouTube for piano”. No steps ran.");
        return new("Search " + browser, query);
    }

    // A named page in a follow-up uses the most recent site and browser.
    // Do not turn arbitrary conversation or app names into search queries.
    public static StepDraft? NextPage(string words, string destination)
    {
        var next = Navigate.Match(Regex.Replace(words, @"^(?:now|next|then|ab|अब) ", "", Flags));
        if (!next.Success) return null;
        string text = next.Groups["query"].Value;
        string label = PageEnd.Replace(Possession.Replace(text, ""), "");
        var page = Options(SiteName(destination)).FirstOrDefault(p =>
            p.Matches(label) || p.Name == "Home" && HomeWords.IsMatch(label));
        return page == null ? null : Visit(page, destination);
    }

    public static StepDraft? Continue(string words, string destination, bool clarifying)
    {
        var follow = Continuation.Match(words);
        if (!follow.Success) return NextPage(words, destination);
        if (!clarifying && !Regex.IsMatch(words,
            @"^(?:now |also |then |ab |अब |search (?:there|again|on the same site) |look there |find there |वहाँ सर्च करो )", Flags))
            return null;
        string query = follow.Groups["query"].Value;
        if (!CommandParser.SingleSearch(query))
            throw new ArgumentException("Give one follow-up search at a time. No steps ran.");
        // Parse an explicitly named new destination as a fresh request.
        if (Front.IsMatch(query) || Back.IsMatch(query) || ProfileEnd.IsMatch(query) ||
            Scope(query) != null || OnSite.IsMatch(query)) return null;
        _ = Address(destination, query);
        return new("Search " + destination, query);
    }
}
