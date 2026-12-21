using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

[assembly: InternalsVisibleTo("Backend.Tests")]

namespace Voice.App;

public sealed partial class Host
{
    const string Tube = @"(?:you ?tube|यूट्यूब|यू ट्यूब)";
    const string MediaVerb = @"(?:play|watch|प्ले(?: करो)?|चलाओ)";
    const string HindiPlay = @"(?:chala(?:o| do)|play (?:karo|kar do)|चलाओ|चला दो|प्ले करो)";
    static readonly Regex TubeHome = TaskPattern(@"^(?:(?:open(?: up)?|launch|start|go to|visit|खोलो) (?:the )?" + Tube +
        @"|" + Tube + @"(?: kholo| खोलो| open karo)?)$");
    static readonly Regex TubeStandalone = TaskPattern(@"^(?:" + MediaVerb + @" (?<query>.+?) (?:on|in|using) " + Tube +
        @"|(?:open |launch )?" + Tube + @"(?: kholo| खोलो)? (?:aur|और) (?<query>.+?) " + HindiPlay +
        @"|(?:(?:open |on |in )?" + Tube + @"(?: pe| par| पर| पे| में| me| mein)?) (?:" + MediaVerb +
        @" (?<query>.+)|(?<query>.+?) " + HindiPlay + @"))$");
    static readonly Regex TubePlay = TaskPattern(@"^(?:" + MediaVerb + @"(?: (?<query>.*))?|(?<query>.+?) " + HindiPlay + @")$");
    static readonly Regex SpotifyOnly = TaskPattern(@"^(?:play|resume|pause|stop)(?: .*)? spotify(?: music| playlist)?$");
    static readonly Regex TubeFind = TaskPattern(@"^(?:search|find|look up)(?: for)? (?:on )?" + Tube + @"(?: for)? (?<query>.+)$");
    static readonly Regex FirstVideo = TaskPattern(@"^(?:play|watch|open) (?:it|that|(?:the )?(?:first|top)(?: one| result| video)?)$");

    // Work on complete clauses before the ordinary launch parser sees them.
    // A named source wins over chat context. Queries stay literal.
    ServiceOrder? VideoRequest(string[] parts, ref int i, string browser)
    {
        string current = parts[i];
        if (SpotifyOnly.IsMatch(current)) return null;
        string TakeBrowser(string words)
        {
            var suffix = ViaBrowser.Match(words);
            if (!suffix.Success) return words;
            string named = BrowserOf(suffix);
            browser = named;
            return words[..suffix.Index];
        }
        current = TakeBrowser(current);
        string query;
        if (TubeHome.IsMatch(current) && i + 1 < parts.Length && !SpotifyOnly.IsMatch(parts[i + 1]) &&
            TubePlay.Match(TakeBrowser(parts[i + 1])) is { Success: true } play)
        {
            query = play.Groups["query"].Value;
            i++;
        }
        else if (i + 1 < parts.Length && FirstVideo.IsMatch(parts[i + 1]) && TubeFind.Match(current) is { Success: true } found)
        {
            query = found.Groups["query"].Value;
            i++;
        }
        else if (TubeStandalone.Match(current) is { Success: true } direct)
            query = direct.Groups["query"].Value;
        else if (i == 0 && searchContext is { Clarifying: false } site && BrowserSearch.SiteName(site.Target) == "YouTube" &&
            TubePlay.Match(current) is { Success: true } follow)
        {
            query = follow.Groups["query"].Value;
            string previous = BrowserSearch.Handler(site.Target);
            if (browser.Length == 0 && previous is "Chrome" or "Edge" or "Brave" or "Firefox") browser = previous;
        }
        else return null;
        query = Regex.Replace(query, @"^(?:a video (?:of|by|about)|the video (?:of|by|about)) | (?:in|on) " + Tube + "$",
            "", RegexOptions.IgnoreCase).Trim();
        if (query.Length == 0 || FirstVideo.IsMatch("play " + query))
            throw new ArgumentException("Which video should I play? Say “Play” followed by a creator or title and “on YouTube”.");
        if (browser == "Firefox") throw new ArgumentException("Use Chrome, Edge or Brave for YouTube playback.");
        _ = BrowserSearch.Address("YouTube", query);
        return new(ServiceOrder.Video, browser, Subject: query);
    }
}

internal sealed class YouTubeFailure(string message) : Exception(message);

// Only inspect a new browser window created for this request. A search page
// is not playback. Require the selected video ID and a stable player state.
internal static class YouTubePlayer
{
    static readonly string[] Chromium = ["Chrome", "Edge", "Brave"];
    static readonly Regex VideoId = new(@"^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant);
    static readonly Condition Doc = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
    static readonly Condition Links = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink);
    static readonly Condition Buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
    static readonly Condition BrowserClass = new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1");

    internal static string? Parameter(string url, string path, string parameter)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host != "www.youtube.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.AbsolutePath != path) return null;
        var values = uri.Query.TrimStart('?').Split('&').Select(s => s.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == parameter).ToArray();
        return values.Length == 1 ? Uri.UnescapeDataString(values[0][1].Replace('+', ' ')) : null;
    }

    internal static string? WatchId(string url) =>
        Parameter(url, "/watch", "v") is string id && VideoId.IsMatch(id) ? id : null;

    internal static bool SearchPage(string url, string query) =>
        Parameter(url, "/results", "search_query")?.Normalize() == query.Normalize();

    static string Value(AutomationElement e) => e.TryGetCurrentPattern(ValuePattern.Pattern, out var raw)
        && raw is ValuePattern value ? value.Current.Value : "";

    static IEnumerable<AutomationElement> Find(AutomationElement root, Condition condition) =>
        root.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>();

    internal static IEnumerable<AutomationElement> Windows(string path)
    {
        foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, BrowserClass))
        {
            bool matches = false;
            try
            {
                using var process = Process.GetProcessById(w.Current.ProcessId);
                matches = string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ElementNotAvailableException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (matches) yield return w;
        }
    }

    internal static (AutomationElement? Page, string Address) Read(AutomationElement w)
    {
        var page = Find(w, Doc).FirstOrDefault(e => !e.Current.IsOffscreen);
        if (page == null) return (null, "");
        string address = Value(page);
        if (address.StartsWith("https://", StringComparison.Ordinal)) return (page, address);
        // Some Chromium versions expose the address on the omnibox only.
        var bar = w.FindFirst(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "addressEditBox"),
            new PropertyCondition(AutomationElement.NameProperty, "Address and search bar"),
            new PropertyCondition(AutomationElement.NameProperty, "Address and search bar, search or enter web address")));
        if (bar == null || bar.Current.ControlType != ControlType.Edit || bar.Current.HasKeyboardFocus)
            return (null, "");
        address = Value(bar);
        if (address.StartsWith("youtube.com/") || address.StartsWith("www.youtube.com/"))
            address = "https://" + (address.StartsWith("www.") ? "" : "www.") + address;
        return (page, address);
    }

    // A channel header or Shorts shelf may push all full videos below the
    // viewport. Use the hyperlink's actual destination even when offscreen.
    // Never substitute a nearby screen point or an unverified search item.
    internal static string? Candidate(AutomationElement link)
    {
        if (!link.Current.IsEnabled) return null;
        return WatchId(Value(link));
    }

    internal static (AutomationElement Link, string Id)? FirstVideoLink(AutomationElement page)
    {
        foreach (var link in Find(page, Links))
        {
            if (Candidate(link) is string id && link.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                return (link, id);
        }
        return null;
    }

    internal static bool IsButton(string name, bool pause) => Regex.IsMatch(name.Trim(), pause
        ? @"^(?:pause|रोकें|रोकना|वीडियो रोकें|विराम दें)(?: \(k\))?$"
        : @"^(?:play|चलाएं|चलाएँ|वीडियो चलाएं|वीडियो चलाएँ)(?: \(k\))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static AutomationElement? Button(AutomationElement page, bool pause)
    {
        var choices = Find(page, Buttons).Where(e => e.Current.IsEnabled && IsButton(e.Current.Name, pause)).ToArray();
        return choices.FirstOrDefault(e => e.Current.Name.EndsWith("(k)", StringComparison.OrdinalIgnoreCase))
            ?? (choices.Length == 1 ? choices[0] : null);
    }

    internal static bool Invoke(AutomationElement element, CancellationToken token)
    {
        if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var value) || value is not InvokePattern action) return false;
        token.ThrowIfCancellationRequested();
        action.Invoke();
        return true;
    }

    internal static async Task PlayAsync(string browser, string query, CancellationToken token,
        bool pauseAfterCheck = false, Action<string>? report = null)
    {
        string url = BrowserSearch.Address("YouTube", query);
        if (browser == "") browser = Chromium.FirstOrDefault(name => DesktopApps.Available("Open " + name)) ?? "";
        if (!Chromium.Contains(browser))
            throw new YouTubeFailure("Use Chrome, Edge or Brave for YouTube playback.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(38));
        var ct = deadline.Token;
        string progress = "opening the browser";
        try
        {
            await Task.Run(async () =>
            {
                var start = DesktopApps.StartInfo("Open " + browser);
                var prior = Windows(start.FileName).Select(w => w.Current.NativeWindowHandle).ToHashSet();
                start.ArgumentList.Add("--new-window");
                start.ArgumentList.Add(url);
                ct.ThrowIfCancellationRequested();
                using var process = Process.Start(start) ?? throw new IOException();
                progress = "checking the YouTube results";
                report?.Invoke("Opened the search request in " + browser + ".");
                AutomationElement? window = null;
                string? video = null;
                bool pressed = false;
                int active = 0, waiting = 0;
                while (true)
                {
                    await Task.Delay(450, ct);
                    try
                    {
                        if (window == null)
                        {
                            foreach (var w in Windows(start.FileName))
                            {
                                if (prior.Contains(w.Current.NativeWindowHandle)) continue;
                                if (!SearchPage(Read(w).Address, query)) continue;
                                window = w;
                                report?.Invoke("Verified the new window and exact YouTube query.");
                                progress = "finding a video link";
                                break;
                            }
                            if (window == null) continue;
                        }
                        var (page, address) = Read(window);
                        if (page == null) continue;
                        if (video == null)
                        {
                            if (!SearchPage(address, query)) continue;
                            var best = FirstVideoLink(page);
                            if (best == null) continue;
                            var (link, id) = best.Value;
                            if (link.Current.IsOffscreen && link.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)
                                && scroll is ScrollItemPattern item)
                            {
                                ct.ThrowIfCancellationRequested();
                                item.ScrollIntoView();
                                await Task.Delay(150, ct);
                            }
                            if (!SearchPage(Read(window).Address, query) || Candidate(link) != id) continue;
                            video = id;
                            progress = "opening the selected video";
                            if (!Invoke(link, ct)) video = null;
                            else report?.Invoke("Requested the first regular video, excluding channels and external links.");
                            continue;
                        }
                        if (WatchId(address) != video)
                        {
                            if (SearchPage(address, query)) continue;
                            throw new YouTubeFailure("The YouTube page changed. I stopped without selecting another video.");
                        }
                        progress = "checking the video player";
                        if (Button(page, true) is { } pause)
                        {
                            if (++active < 2) continue;
                            if (WatchId(Read(window).Address) != video) throw new YouTubeFailure("The video changed.");
                            report?.Invoke("Verified the selected watch page and active player twice.");
                            if (pauseAfterCheck)
                            {
                                if (!Invoke(pause, ct)) throw new YouTubeFailure("The test could not pause the video.");
                                for (int i = 0; i < 12; i++)
                                {
                                    await Task.Delay(300, ct);
                                    var paused = Read(window);
                                    if (paused.Page != null && WatchId(paused.Address) == video && Button(paused.Page, false) != null)
                                    {
                                        report?.Invoke("Verified paused player after live test.");
                                        return;
                                    }
                                }
                                throw new YouTubeFailure("Pause was requested but could not be verified.");
                            }
                            return;
                        }
                        active = 0;
                        if (!pressed && ++waiting >= 4 && Button(page, false) is { } play &&
                            WatchId(Read(window).Address) == video && IsButton(play.Current.Name, false))
                            pressed = Invoke(play, ct);
                    }
                    catch (Exception e) when (e is ElementNotAvailableException or COMException or ElementNotEnabledException)
                    { /* Page updated. Reacquire the controls on the next poll. */ }
                }
            }, ct).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (YouTubeFailure) { throw; }
        catch (Exception error)
        {
            report?.Invoke("Stopped during " + progress + " (" + error.GetType().Name + ").");
            throw new YouTubeFailure("I couldn’t confirm playback while " + progress + ". Check the YouTube window and choose a video if needed.");
        }
    }
}
