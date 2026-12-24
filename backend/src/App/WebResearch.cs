using System.Text.RegularExpressions;
using DesktopUI;

namespace Voice.App;

public sealed partial class Host
{
    // No Gemini grounding or URL-fetching tools. Only links in a source the
    // user provided can become clickable. A model reply cannot mint a link.
    internal static bool PublicLink(string url) => url.Length <= 1800 && !url.Any(c => c > 126 || char.IsWhiteSpace(c) ||
        char.IsControl(c) || c is '"' or '\\') && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo == "" && uri.IsWellFormedOriginalString() &&
        uri.HostNameType == UriHostNameType.Dns && !uri.IsLoopback && uri.Host.Contains('.') &&
        !uri.Host.EndsWith(".local") && !uri.Host.EndsWith(".internal") && !uri.Host.EndsWith(".localhost");

    static ResearchSpan[] SourceLinks(string source) =>
        Regex.Matches(source, @"https://[^\s<>""']+", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(120))
            .Select(match => match.Value.TrimEnd('.', ',', ')', ']', ';', '।'))
            .Where(PublicLink).Distinct().Take(10)
            .Select(url => new ResearchSpan(" [" + new Uri(url).IdnHost + "] ", url)).ToArray();

    sealed record ResearchRequest(string Id, AssistantInput Input, StepDraft Search, DateTimeOffset Expires);
    ResearchRequest? pendingResearch;
    ResearchSpan[] researchSpans = [];

    string ReviewResearch(AssistantInput input, string browser, string query)
    {
        if (offlineOnly || !Cloud.Connected) return AssistantError(WebDisabled);
        var target = "Google" + (browser.Length == 0 ? "" : " via " + browser);
        var step = CommandParser.ValidateAll([new("Search " + target, query)], transient: true).Single();
        pendingResearch = new(Guid.NewGuid().ToString("N"), input, step, DateTimeOffset.UtcNow.AddMinutes(3));
        response = query;
        planVisible = true;
        taskDetail = "Review this search on " + target +
            ". Lilt can open the results. Paste public text in Writing tools to use it with Gemini.";
        Refresh();
        return "";
    }

    async Task<string> ContinueResearchAsync(AssistantApproval approval, CancellationToken token)
    {
        var request = pendingResearch ?? throw new InvalidOperationException();
        if (request.Id != approval.Id || request.Input != approval.Input || request.Search.Parameter != response)
            throw new InvalidOperationException("Review the current search first.");
        pendingResearch = null;
        planVisible = false;
        response = "";
        if (!Cloud.Connected || offlineOnly || request.Expires <= DateTimeOffset.UtcNow)
            return AssistantError("Search approval expired. Ask again.");

        // Reuse the local browser executor. Never transmit a second AI request
        // or pretend that the browser's results have already been read.
        var status = await PreparePlanAsync(request.Input, [request.Search], token, runNow: true);
        if (status.Length == 0 && !disposed && !token.IsCancellationRequested &&
            taskDetail.StartsWith("Requested a search", StringComparison.Ordinal))
        {
            taskDetail += "\nTo continue, paste public text under Writing tools and resend your request.";
            Refresh();
        }
        return status;
    }
}
