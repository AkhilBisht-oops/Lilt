using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

public interface IBrowserPlanner
{
    Task<WritingResult> ChoosePageAsync(string goal, string options, CancellationToken token);
}

internal static partial class BrowserSearch
{
    // Page IDs are scoped to the site explicitly requested. Only these fixed
    // routes can be chosen by the local model. A page never receives free text.
    internal sealed record Page(string Site, string Name, string Id, string Path, string Aliases, string Purpose,
        string? SearchPath = null)
    {
        public string Target => Site + " " + Name;
        public string Url => Home(Site) + Path;
        public bool Matches(string text) => Aliases.Split('|').Contains(text, StringComparer.OrdinalIgnoreCase);
    }

    static readonly Page[] Pages =
    [
        new("LinkedIn", "Home", "feed", "feed/", "feed|news feed|फीड", "read updates and posts from people you follow"),
        new("LinkedIn", "Jobs", "jobs", "jobs/", "job|jobs|careers|job board|job listings|जॉब्स|नौकरियां", "find vacancies and opportunities", "jobs/search/?keywords="),
        new("LinkedIn", "Messaging", "messages", "messaging/", "messages|messaging|inbox|chats|chat|dms|मेसिज|मैसेज", "read private conversations and direct messages"),
        new("LinkedIn", "Network", "network", "mynetwork/", "network|connections|contacts|invites|invitations|नेटवर्क", "view professional contacts and invitations"),
        new("LinkedIn", "Notifications", "notifications", "notifications/", "notifications|alerts|नोटिफिकेशन", "see alerts about recent activity"),
        new("LinkedIn", "Profile", "profile", "in/me/", "profile|प्रोफाइल|प्रोफ़ाइल", "see my personal profile and work experience"),
        new("LinkedIn", "People", "people", "search/results/people/", "people|profiles|members", "find a person by name", "search/results/people/?keywords="),
        new("LinkedIn", "Posts", "posts", "search/results/content/", "posts|post|articles|content", "search for published articles by topic", "search/results/content/?keywords="),
        new("LinkedIn", "Companies", "companies", "search/results/companies/", "companies|company|organizations", "look up an employer or business", "search/results/companies/?keywords="),
        new("GitHub", "Home", "home", "", "", "start page and activity feed"),
        new("GitHub", "Notifications", "notifications", "notifications", "notifications|inbox|alerts", "read recent activity and mentions"),
        new("GitHub", "Issues", "issues", "issues", "issues|tickets", "track bugs and reported problems"),
        new("GitHub", "Pull Requests", "pulls", "pulls", "pull requests|prs", "review proposed code changes"),
        new("GitHub", "Explore", "explore", "explore", "explore|discover", "discover new open source projects"),
        new("YouTube", "Home", "home", "", "feed|recommendations", "recommended videos"),
        new("YouTube", "Subscriptions", "subscriptions", "feed/subscriptions", "subscriptions|subscribed channels", "new videos from channels you follow"),
        new("YouTube", "History", "history", "feed/history", "history|watch history", "videos watched in the past"),
        new("YouTube", "Watch Later", "later", "playlist?list=WL", "watch later|watch later playlist", "videos saved for later"),
        new("YouTube", "Playlists", "playlists", "feed/playlists", "playlists", "your collections of videos"),
        new("YouTube", "Shorts", "shorts", "shorts/", "shorts", "short vertical videos")
    ];

    static readonly Regex HomeWords = Pattern(@"^(?:home|home ?page|dash ?board|main(?: page| screen)?|start page|डैशबोर्ड|होम)$");
    static readonly Regex Possession = Pattern(@"^(?:the |my |our |apna |mera |मेरी |मेरा |ka |ki |ke |का |की |के )+");
    static readonly Regex PageEnd = Pattern(@" (?:page|section|tab|screen|area|panel|खोलो|kholo|open karo)$");
    static readonly Regex PersonWords = Pattern(@"^(?:people|profiles?|person|members?|प्रोफाइल|प्रोफ़ाइल)(?: |$)");
    static readonly Regex GoalWords = Pattern(@"(?:^| )(?:where|place|section|area|screen|page|tab|i can|i could|i want|my|mera|meri|मेरी|मेरा|जहाँ)(?: |$)");
    static readonly Regex BlockedGoal = Pattern(@"(?:^| )(?:don['’]?t|do not|never|instead of|without|send|post a|message him|message her|delete|remove|connect with|follow this|install|upload|download|pay|buy|apply for|unsubscribe|password|clipboard|submit)(?: |$)");
    internal static Page[] Options(string site) => Pages.Where(p => p.Site == site).ToArray();
    static Page? Lookup(string name) => Pages.FirstOrDefault(p => p.Target == name);
    static string Base(string target) => target.Split(" via ", StringSplitOptions.None)[0];
    public static string SiteName(string target) => Lookup(Base(target))?.Site ?? Base(target);
    public static bool IsHome(string target) => Lookup(Base(target))?.Name == "Home" || Sites.ContainsKey(Base(target));
    public static bool IsPage(string name) => name.StartsWith("Browse ", StringComparison.Ordinal) && ValidPage(name[7..]);
    public static bool IsAction(string name) => IsSearch(name) || IsPage(name);
    static bool ValidPage(string target)
    {
        string[] parts = target.Split(" via ", StringSplitOptions.None);
        return (parts.Length == 1 || parts.Length == 2 && Providers.ContainsKey(parts[1])) &&
            (Lookup(parts[0]) != null || Sites.ContainsKey(parts[0]));
    }
    public static bool IsChoice(string name) => name.StartsWith("Choose ", StringComparison.Ordinal) &&
        ValidPage(name[7..]) && Sites.ContainsKey(Base(name[7..]));
    internal static StepDraft Visit(Page page, string requestTarget) =>
        new("Browse " + Target(Handler(requestTarget), page.Target), "");
    public static string Context(string target) =>
        Lookup(Base(target)) is { SearchPath: null } page ? Target(Handler(target), page.Site) : target;

    static StepDraft SiteStep(string site, string? browser, string detail, bool opening, bool literal)
    {
        var siteTarget = Target(browser, site);
        detail = detail.Trim();
        if (BlockedGoal.IsMatch(detail) && !literal)
            throw new ArgumentException("I can open a page or search for something. No steps ran.");
        var pages = Options(site);
        string label = PageEnd.Replace(Possession.Replace(detail, ""), "");
        if (detail.Length == 0 || !literal && HomeWords.IsMatch(label))
            return new("Browse " + Target(browser, pages.FirstOrDefault(p => p.Name == "Home")?.Target ?? site), "");

        // An explicit search for a topic takes precedence over a page title.
        if (!literal)
        {
            if (site == "LinkedIn" && !opening && PersonWords.IsMatch(detail) &&
                !detail.StartsWith("my ", StringComparison.OrdinalIgnoreCase))
            {
                var person = PersonWords.Replace(detail, "");
                person = Regex.Replace(person, @"^(?:named|called|for|of|search(?: for)?)\s+", "", Flags).Trim();
                var target = Target(browser, "LinkedIn People");
                if (person.Length == 0) throw new NeedQuery(target);
                return new("Search " + target, person);
            }
            var page = pages.FirstOrDefault(p => p.Matches(label));
            if (page != null) return new("Browse " + Target(browser, page.Target), "");
            foreach (var category in pages.Where(p => p.SearchPath != null))
            {
                foreach (string alias in category.Aliases.Split('|'))
                {
                    if (!detail.StartsWith(alias + " ", StringComparison.OrdinalIgnoreCase)) continue;
                    string query = Regex.Replace(detail[(alias.Length + 1)..], @"^(?:for|about|on|related to|named|of) ", "", Flags);
                    return new("Search " + Target(browser, category.Target), query);
                }
            }
            if (pages.Length > 0 && (opening || GoalWords.IsMatch(detail)))
                return new("Choose " + siteTarget, detail);
        }
        return new("Search " + siteTarget, detail);
    }
}

public sealed partial class Host
{
    // Resolve every uncertain page before starting any step. The model cannot
    // change the site, browser, arguments or number of operations.
    async Task<StepDraft[]?> ResolvePagesAsync(StepDraft[] source, CancellationToken token)
    {
        if (writer is not IBrowserPlanner planner || !writer.Available)
            throw new ArgumentException("I need the offline model to identify that page. Try naming the page directly.");
        var steps = source.ToArray();
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        try
        {
            engine?.ReleaseModel();
            taskDetail = "Finding the page on this PC…";
            Refresh();
            for (int i = 0; i < steps.Length; i++)
            {
                if (!BrowserSearch.IsChoice(steps[i].Name)) continue;
                string target = steps[i].Name[7..];
                string site = BrowserSearch.SiteName(target);
                var pages = BrowserSearch.Options(site);
                var choices = string.Join("\n", pages.Select(p => p.Id + " = " + p.Purpose));
                var answer = await planner.ChoosePageAsync(steps[i].Parameter, choices, op.Token);
                op.Token.ThrowIfCancellationRequested();
                var match = pages.FirstOrDefault(p => p.Id == answer.Text.Trim());
                if (match == null || answer.Truncated)
                    throw new ArgumentException($"I couldn’t identify a page on {site}. Try naming the page or asking for a search. No steps ran.");
                steps[i] = BrowserSearch.Visit(match, target);
            }
            return CommandParser.ValidateAll(steps, transient: true);
        }
        catch (ArgumentException) { throw; }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return null; }
        catch { throw new ArgumentException("I couldn’t check the page with the local model. No steps ran."); }
        finally { drafting = busy = null; if (!disposed) Refresh(); }
    }
}
