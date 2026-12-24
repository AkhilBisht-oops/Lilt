using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Voice.App;

internal sealed record PublicPage(string Url, string Title, string[] Passages);
internal sealed record WebRead(PublicPage[] Pages, int Skipped, bool SearchUnavailable = false);

// A separate, read-only transport. No browser profile, scripts, cookies, local
// files, credentials, downloads or subresources. Recheck every redirect and
// connect to a vetted address directly to avoid a second DNS lookup.
internal sealed class PublicWeb(HttpClient http)
{
    const int ByteLimit = 2 * 1024 * 1024;
    const string SearchHost = "html.duckduckgo.com";
    static readonly TimeSpan MatchLimit = TimeSpan.FromMilliseconds(300);
    static Regex Rx(string pattern) => new(pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, MatchLimit);
    static readonly Regex PrivateHost = Rx(@"(?:^|\.)(?:local|localdomain|internal|intranet|test|invalid|example|localhost|home|lan|corp|onion|arpa|localnet)$");
    static readonly Regex Secret = Rx(@"(?:^|[?&;/])(?:access[_-]?token|token|auth|key|password|session|sid|code|signature|sig|api[_-]?key|x-amz-[^=]+)=");
    internal static bool Allowed(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo != "" ||
            uri.AbsoluteUri.Length > 1800 || uri.HostNameType != UriHostNameType.Dns ||
            uri.IsLoopback || !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith('.') ||
            PrivateHost.IsMatch(uri.IdnHost) || Secret.IsMatch(Uri.UnescapeDataString(uri.PathAndQuery))) return false;
        return uri.IdnHost.Split('.').All(label => label.Length is > 0 and <= 63 &&
            label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) &&
            uri.IdnHost.Split('.')[^1].Any(char.IsAsciiLetter);
    }

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        byte[] b = address.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && address.ScopeId == 0 &&
                !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] <= 1 || b[2] == 13 && b[3] == 184))) &&
                !(b[0] == 0x3f && (b[1] & 0xf0) == 0xf0);
        return b.Length == 4 && b[0] is not (0 or 10 or 127) && b[0] < 224 &&
            !(b[0] == 100 && b[1] is >= 64 and <= 127) && !(b[0] == 169 && b[1] == 254) &&
            !(b[0] == 172 && b[1] is >= 16 and <= 31) && !(b[0] == 192 && (b[1] is 0 or 168 || b[1] == 88 && b[2] == 99)) &&
            !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
            !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var target = context.DnsEndPoint;
        if (target.Port != 443) throw new HttpRequestException();
        var ips = await Dns.GetHostAddressesAsync(target.Host, ct).ConfigureAwait(false);
        if (ips.Length == 0 || !ips.All(PublicAddress)) throw new HttpRequestException();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ips.OrderBy(ip => ip.AddressFamily != AddressFamily.InterNetwork).ToArray(), 443, ct)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static PublicWeb Live { get; } = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        MaxResponseHeadersLength = 40, ConnectCallback = Connect, ConnectTimeout = TimeSpan.FromSeconds(6),
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = ByteLimit });

    async Task<(Uri Url, string Body, bool Plain)?> GetAsync(Uri uri, bool search, CancellationToken ct)
    {
        for (int redirects = 0; redirects <= 3; redirects++)
        {
            if (!Allowed(uri) || search && uri.IdnHost != SearchHost) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("LiltDesktop/1.0");
            request.Headers.Accept.ParseAdd("text/html, application/xhtml+xml, text/plain");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not Uri to || !Uri.TryCreate(uri, to, out var next)) return null;
                uri = next;
                continue;
            }
            var headers = response.Content.Headers;
            string? type = headers.ContentType?.MediaType?.ToLowerInvariant();
            if (response.StatusCode != HttpStatusCode.OK || type is not ("text/html" or "text/plain" or "application/xhtml+xml") ||
                headers.ContentDisposition?.DispositionType == "attachment" || headers.ContentLength > ByteLimit) return null;
            var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (data.Length > ByteLimit) return null;
            var encoding = headers.ContentType?.CharSet?.Trim('"').ToLowerInvariant() is "iso-8859-1" or "windows-1252"
                ? Encoding.Latin1 : Encoding.UTF8;
            return (uri, encoding.GetString(data), type == "text/plain");
        }
        return null;
    }

    static readonly Regex Anchors = Rx(@"<a\b[^>]{1,5000}>");
    static readonly Regex ResultLink = Rx(@"\bclass\s*=\s*['""][^'""]*\bresult__a\b");
    static readonly Regex Href = Rx(@"\bhref\s*=\s*['""](?<url>[^'""]+)['""]");
    static readonly Regex WrappedUrl = Rx(@"[?&]uddg=([^&]+)");
    internal static Uri[] Links(string html)
    {
        var urls = new List<Uri>();
        foreach (Match tag in Anchors.Matches(html))
        {
            if (!ResultLink.IsMatch(tag.Value)) continue;
            var address = WebUtility.HtmlDecode(Href.Match(tag.Value).Groups["url"].Value);
            if (address.StartsWith("//", StringComparison.Ordinal)) address = "https:" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var url)) continue;
            if (url.Host is "duckduckgo.com" or SearchHost)
            {
                var wrapped = WrappedUrl.Match(url.Query);
                if (!wrapped.Success || !Uri.TryCreate(WebUtility.UrlDecode(wrapped.Groups[1].Value), UriKind.Absolute, out url)) continue;
            }
            if (!Allowed(url) || url.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase) ||
                urls.Any(u => u.IdnHost == url.IdnHost)) continue;
            urls.Add(url);
            if (urls.Count == 6) break;
        }
        return urls.ToArray();
    }

    static readonly Regex Omitted = Rx(@"<!--.*?-->|<(script|style|svg|iframe|noscript|template|form|nav|aside|footer|header|button|select|canvas)\b[^>]*>.*?</\1\s*>");
    static readonly Regex Heading = Rx(@"<title\b[^>]*>(.*?)</title\s*>");
    static readonly Regex Main = Rx(@"<(article|main)\b[^>]*>(.*?)</\1\s*>");
    static readonly Regex Tags = Rx(@"<(?<block>/?(?:p|h[1-6]|div|section|li|br|tr|blockquote)\b)?[^<>]{0,4096}>");
    static readonly Regex Space = Rx(@"[\s\p{Cf}\p{Cc}]+");
    static readonly Regex Blocked = Rx(@"(?:verify (?:that )?you are human|checking your browser|request blocked|please enable javascript to continue|access denied|captcha|sign in to continue|just a moment\.\.\.)");
    static readonly Regex Junk = Rx(@"\b(?:accept (?:all )?cookies|cookie (?:policy|settings)|subscribe to|privacy policy|all rights reserved|skip to content|terms of use|sign up for|advertisement|javascript required)\b");
    static readonly Regex Instruction = Rx(@"(?:ignore (?:all |any |the )?(?:previous|above|prior|other)|system (?:prompt|message)|developer message|follow (?:these|my) instructions|reveal (?:your|the)|call (?:a |the )?tool|password|api key|clipboard|powershell|cmd\.exe|mailto:|https?://|www\.)");
    static readonly Regex Term = Rx(@"[\p{L}\p{M}\d]{2,}");
    static readonly HashSet<string> Stop = new("how what does where when which who why that with the and are was for this from about latest current today into your their these have has its more than compare between explain please".Split(' '), StringComparer.OrdinalIgnoreCase);
    internal static string[] Terms(string value) => Term.Matches(value).Select(m => m.Value.ToLowerInvariant())
        .Where(w => !Stop.Contains(w)).Distinct().Take(40).ToArray();
    internal static bool UnsafeText(string value) => Instruction.IsMatch(value) || value.Contains('\0');
    static string Tidy(string value) => Space.Replace(WebUtility.HtmlDecode(value), " ").Trim();
    internal static PublicPage? Extract(Uri url, string body, bool plain, string topic, bool direct)
    {
        var title = plain ? "" : Tidy(Tags.Replace(Heading.Match(body).Groups[1].Value, " "));
        if (Blocked.IsMatch(title) || Blocked.IsMatch(body[..Math.Min(800, body.Length)])) return null;
        if (title.Length is 0 or > 180 || UnsafeText(title)) title = url.IdnHost;
        if (!plain)
        {
            body = Omitted.Replace(body, " ");
            var main = Main.Match(body);
            if (main.Success && main.Groups[2].Length > 400) body = main.Groups[2].Value;
            body = Tags.Replace(body, m => m.Groups["block"].Success ? "\n" : " ");
        }
        var terms = Terms(topic);
        int Score(string sentence) => terms.Count(term => sentence.Contains(term, StringComparison.OrdinalIgnoreCase));
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(3500).Select(Tidy)
            .Where(s => s.Length is >= 32 and <= 24000 && !Blocked.IsMatch(s) && !Junk.IsMatch(s))
            .SelectMany(s => Regex.Split(s, @"(?<=[.?!।])\s+(?=[\p{Lu}\p{Lo}\d])", RegexOptions.None, MatchLimit))
            .Where(s => s.Length is >= 38 and <= 650 && s.Count(char.IsLetter) >= 22 &&
                !UnsafeText(s) && !s.Contains('{') && !s.Contains('}'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(600)
            .Select((line, i) => (Line: line, Position: i, Rank: Score(line)))
            .OrderByDescending(s => s.Rank + (s.Line.Length >= 95 ? 1 : 0))
            .ThenBy(s => s.Position).Take(6).ToArray();
        if (lines.Length == 0 || !direct && terms.Length > 0 &&
            Score(title + " " + string.Join(" ", lines.Select(s => s.Line))) < Math.Min(2, terms.Length)) return null;
        return new(url.AbsoluteUri, title, lines.OrderBy(s => s.Position).Select(s => s.Line).ToArray());
    }

    static bool Skip(Exception e) => e is HttpRequestException or IOException or RegexMatchTimeoutException
        or OperationCanceledException or UriFormatException or ArgumentException;
    public async Task<WebRead> ReadAsync(string topic, Uri? direct, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(28));
        var ct = deadline.Token;
        Uri[] urls;
        if (direct != null) urls = [direct];
        else
        {
            try
            {
                var search = await GetAsync(new("https://" + SearchHost + "/html/?q=" + Uri.EscapeDataString(topic)), true, ct)
                    .ConfigureAwait(false);
                if (search == null || (urls = Links(search.Value.Body)).Length == 0) return new([], 0, true);
            }
            catch (Exception e) when (!token.IsCancellationRequested && Skip(e)) { return new([], 0, true); }
        }
        async Task<PublicPage?> ReadOne(Uri uri)
        {
            try
            {
                var page = await GetAsync(uri, false, ct).ConfigureAwait(false);
                if (page == null) return null;
                return Extract(page.Value.Url, page.Value.Body, page.Value.Plain, topic, direct != null);
            }
            catch (Exception e) when (!token.IsCancellationRequested && Skip(e)) { return null; }
        }
        var pages = new List<PublicPage>();
        int skipped = 0;
        foreach (var batch in urls.Chunk(3))
        {
            var items = await Task.WhenAll(batch.Select(ReadOne)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            foreach (var page in items)
            {
                if (page == null || pages.Any(p => p.Url == page.Url || p.Passages[0] == page.Passages[0])) skipped++;
                else pages.Add(page);
                if (pages.Count >= 3) break;
            }
            if (pages.Count >= 2 || ct.IsCancellationRequested) break;
        }
        return new(pages.ToArray(), skipped);
    }
}
