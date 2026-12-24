using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Voice.App;

// The transcript is never a URL, an instruction for a site, or an API payload.
// Only fixed field names and country codes leave the device. Extra words
// (including a requested employer or city) are filters applied on this PC.
internal sealed record InternshipQuery(string Field, string Country, string Code, string[] Filters, bool Remote)
{
    static readonly (string Search, string Pattern)[] Fields =
    [
        ("AI", @"ai|a i|genai|artificial intelligence|machine learning|ml|deep learning|एआई"),
        ("data science", @"data scien(?:ce|tist)"),
        ("data analyst", @"data analy(?:st|tics|sis)"),
        ("software", @"software|swe|sde"),
        ("marketing", "marketing"), ("design", @"design(?:er)?"), ("finance", "finance"),
        ("product", "product"), ("research", "research"), ("engineering", @"engineer(?:ing)?"),
        ("developer", @"developer|development"), ("sales", "sales"), ("HR", "hr|human resources")
    ];
    static readonly (string Name, string Code, string Pattern)[] Countries =
    [
        ("India", "IN", "india|भारत|इंडिया"), ("United States", "US", "united states|usa|us"),
        ("United Kingdom", "GB", "united kingdom|uk"), ("Canada", "CA", "canada"),
        ("Germany", "DE", "germany"), ("Singapore", "SG", "singapore"), ("Australia", "AU", "australia")
    ];
    internal static Regex Pattern(string text) => new(@"(?<![\p{L}\p{M}\d])(?:" + text + @")(?![\p{L}\p{M}\d])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Noise = Pattern(
        @"an?|the|me|for|in|from|of|at|on|and|or|some|any|please|best|top|new|most|recent|latest|current|available|open|active|suitable|real|today|public|remote|online|listing[s]?|opportunit(?:y|ies)|position[s]?|role[s]?|job[s]?|vacanc(?:y|ies)|opening[s]?|intern(?:ship)?s?|mein|me|ke|liye|ek|में|इंटर्नशिप");
    public static InternshipQuery From(string subject)
    {
        string words = subject.ToLowerInvariant().Replace("bangalore", "bengaluru");
        bool remote = Pattern("remote").IsMatch(words);
        var country = Countries.FirstOrDefault(c => Pattern(c.Pattern).IsMatch(words));
        if (country.Code == null) country = Countries[0];
        words = Pattern(country.Pattern).Replace(words, " ");
        var field = Fields.FirstOrDefault(f => Pattern(f.Pattern).IsMatch(words));
        if (field.Search != null) words = Pattern(field.Pattern).Replace(words, " ");
        var filters = Regex.Matches(Noise.Replace(words, " "), @"[\p{L}\p{M}\d]+")
            .Select(m => m.Value).Distinct().ToArray();
        return new(field.Search ?? "", country.Name, country.Code, filters, remote);
    }
    public string Label => string.Join(" ", new[] { Field }.Concat(Filters).Where(w => w.Length > 0)
        .Append("internships").Append("in " + Country)) + (Remote ? " · Remote" : "");
    public bool Matches(Opening role)
    {
        if (!Pattern("intern|internship").IsMatch(role.Title) || Remote && !role.Remote) return false;
        if (Field != "" && !Pattern(Fields.First(f => f.Search == Field).Pattern).IsMatch(role.Title)) return false;
        string local = (role.Title + " " + role.Employer + " " + role.Location).ToLowerInvariant()
            .Replace("bangalore", "bengaluru");
        return Filters.All(w => Pattern(Regex.Escape(w)).IsMatch(local));
    }
}

internal sealed record Opening(string Title, string Employer, string Location, bool Remote, DateTimeOffset Posted,
    string Url, string Source, string Description = "");
internal sealed record SearchResults(Opening[] Jobs, int Failed);

internal sealed class InternshipSearch(HttpClient http)
{
    static readonly (string Id, string Company)[] Boards =
        [("karya", "Karya"), ("enterpret", "Enterpret"), ("instawork", "Instawork"), ("cloudsek", "CloudSEK")];
    const string Himalayas = "https://himalayas.app";
    const string Greenhouse = "https://boards-api.greenhouse.io/v1/boards/";
    static readonly Regex Path = new(@"^https://himalayas\.app/companies/[a-z0-9_-]+/jobs/[a-z0-9_-]+\z");
    static readonly Regex Tags = new(@"<[^>]{1,2048}>", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(180));
    static readonly Regex India = InternshipQuery.Pattern("india|bengaluru|bangalore|mumbai|pune|new delhi|gurugram|hyderabad|chennai");
    static readonly Regex Closed = InternshipQuery.Pattern(
        "no longer (?:accepting applications|available)|applications (?:are |have )?closed|position (?:has been filled|is closed)|job (?:has )?expired");

    static readonly HttpClient PublicHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 3 * 1024 * 1024 };
    internal static InternshipSearch Live { get; } = new(PublicHttp);
    sealed record Candidate(Opening Listing, string Detail, string Id, string Board);
    static string Text(JsonElement obj, string key) => obj.TryGetProperty(key, out var val) &&
        val.ValueKind == JsonValueKind.String ? val.GetString()?.Trim() ?? "" : "";
    static string Clean(string html)
    {
        if (html.Length > 160000) return "";
        string plain = WebUtility.HtmlDecode(Tags.Replace(WebUtility.HtmlDecode(html), " "));
        return Regex.Replace(plain, @"[\s\p{Cc}\p{Cf}]+", " ", RegexOptions.None, TimeSpan.FromMilliseconds(150)).Trim();
    }
    static bool Simple(string s) => s.Length is > 0 and <= 160 && !s.Any(c => char.IsControl(c) ||
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format || c is '<' or '>' or '\\' or '@') &&
        !s.Contains("://");
    static long Seconds(JsonElement row, string key) => row.TryGetProperty(key, out var time) &&
        time.TryGetInt64(out var n) && n is > 0 and < 253402300800L ? n : 0;

    // Do not follow an advertised application link, page redirect, or HTML asset.
    // Reconstruct the read endpoint from a validated public posting identifier.
    static Candidate? Read(JsonElement row, InternshipQuery query, string board, DateTimeOffset now)
    {
        string title = Text(row, "title");
        if (!Simple(title)) return null;
        Opening listing;
        string detail, id;
        if (board == "")
        {
            string url = Text(row, "guid");
            string company = Text(row, "companyName");
            if (!Path.IsMatch(url) || url.Length > 440 || !Simple(company) || Text(row, "employmentType") != "Intern" ||
                Seconds(row, "expiryDate") <= now.ToUnixTimeSeconds()) return null;
            var countries = row.GetProperty("locationRestrictions").EnumerateArray().Select(c => c.GetString());
            if (!countries.Any(c => c == query.Country || c == query.Code)) return null;
            var date = DateTimeOffset.FromUnixTimeSeconds(Seconds(row, "pubDate"));
            listing = new(title, company, query.Country + " · Remote", true, date, url, "Himalayas");
            detail = Himalayas + "/jobs/api" + url[Himalayas.Length..];
            id = url;
        }
        else
        {
            string location = Text(row.GetProperty("location"), "name");
            if (!Simple(location) || query.Code != "IN" || !India.IsMatch(location) ||
                !DateTimeOffset.TryParse(Text(row, "first_published"), out var date) ||
                !row.GetProperty("id").TryGetInt64(out var number) || number < 1) return null;
            id = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string path = board + "/jobs/" + id;
            string url = "https://job-boards.greenhouse.io/" + path;
            if (Text(row, "absolute_url").Split('?')[0] != url) return null;
            listing = new(title, Boards.First(b => b.Id == board).Company, location,
                InternshipQuery.Pattern("remote").IsMatch(location), date, url, "Greenhouse");
            detail = Greenhouse + path;
        }
        if (listing.Posted > now.AddMinutes(5) || listing.Posted < now.AddDays(-120) || !query.Matches(listing)) return null;
        return new(listing, detail, id, board);
    }

    async Task<JsonDocument> Fetch(string endpoint, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, endpoint);
        message.Headers.Accept.ParseAdd("application/json");
        message.Headers.UserAgent.ParseAdd("LiltDesktop/1.0");
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
            new JsonDocumentOptions { MaxDepth = 48 });
    }

    static bool BadData(Exception e) => e is JsonException or KeyNotFoundException or InvalidOperationException
        or FormatException or RegexMatchTimeoutException;
    public async Task<SearchResults> FindAsync(InternshipQuery query, CancellationToken ct)
    {
        int failures = 0;
        var now = DateTimeOffset.UtcNow;
        async Task<Candidate[]> List(string endpoint, string board = "")
        {
            var list = new List<Candidate>();
            try
            {
                using var doc = await Fetch(endpoint, ct).ConfigureAwait(false);
                foreach (var row in doc.RootElement.GetProperty("jobs").EnumerateArray().Take(400))
                {
                    ct.ThrowIfCancellationRequested();
                    try { if (Read(row, query, board, now) is { } item) list.Add(item); }
                    catch (Exception e) when (BadData(e)) { /* Skip a malformed listing. */ }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) when (BadData(e) || e is HttpRequestException or OperationCanceledException)
            { Interlocked.Increment(ref failures); }
            return list.ToArray();
        }
        async Task<Opening?> Detail(Candidate item)
        {
            try
            {
                using var doc = await Fetch(item.Detail, ct).ConfigureAwait(false);
                var row = item.Board == "" ? doc.RootElement.GetProperty("job") : doc.RootElement;
                var confirmed = Read(row, query, item.Board, DateTimeOffset.UtcNow);
                if (confirmed == null || confirmed.Id != item.Id || confirmed.Listing.Employer != item.Listing.Employer ||
                    confirmed.Listing.Title != item.Listing.Title) return null;
                var body = Clean(Text(row, item.Board == "" ? "description" : "content"));
                if (body.Length < 100 || Closed.IsMatch(body)) return null;
                return confirmed.Listing with { Description = body };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) when (BadData(e) || e is HttpRequestException or OperationCanceledException)
            { Interlocked.Increment(ref failures); return null; }
        }

        var sources = new List<Task<Candidate[]>>();
        foreach (string term in query.Field == "AI" ? new[] { "AI", "machine learning" } : new[] { query.Field })
            sources.Add(List(Himalayas + "/jobs/api/search?country=" + query.Code +
                "&employment_type=Intern&sort=recent" + (term == "" ? "" : "&q=" + Uri.EscapeDataString(term))));
        if (query.Code == "IN")
            sources.AddRange(Boards.Select(b => List(Greenhouse + b.Id + "/jobs", b.Id)));
        var candidates = (await Task.WhenAll(sources).ConfigureAwait(false)).SelectMany(s => s)
            .OrderByDescending(c => c.Listing.Posted).DistinctBy(c => c.Listing.Url)
            .DistinctBy(c => (c.Listing.Employer, c.Listing.Title, c.Listing.Location)).Take(6);
        var results = new List<Opening>();
        foreach (var batch in candidates.Chunk(3))
        {
            var verified = await Task.WhenAll(batch.Select(Detail)).ConfigureAwait(false);
            results.AddRange(verified.OfType<Opening>());
            if (results.Count > 0) break;
        }
        ct.ThrowIfCancellationRequested();
        return new(results.OrderByDescending(r => r.Posted).ToArray(), failures);
    }
}
