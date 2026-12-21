using System.Net.Http;
using System.Windows.Automation;
using System.IO;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Contracts;

namespace Backend.Tests;

static partial class Program
{
    const string VideoQuery = "सौरभ जोशी";
    // Opt-in desktop integration. Local fixture only, with controls below
    // the viewport. The live YouTube command uses a separate explicit switch.
    static async Task LocalPlayerCheck(string folder)
    {
        var chrome = DesktopApps.StartInfo("Open Chrome");
        var prior = YouTubePlayer.Windows(chrome.FileName).Select(w => w.Current.NativeWindowHandle).ToHashSet();
        var file = Path.Combine(folder, "lilt-player-demo.html");
        File.WriteAllText(file, """
            <!doctype html><meta charset=utf-8><title>Lilt offline playback check</title>
            <meta http-equiv="x-dns-prefetch-control" content="off">
            <h1>Local test only</h1>
            <a href="https://www.youtube.com/@channel">A channel</a>
            <a href="https://www.youtube.com/shorts/abcdefgh_-3">A short</a>
            <button aria-label="Pause (k)" onclick="this.setAttribute('aria-label','Play (k)')">Local control</button>
            <div style="height:200vh"></div>
            <h3><a id="video-title" href="https://www.youtube.com/watch?v=abcdefgh_-1">First video</a></h3>
            <a href="https://www.youtube.com/watch?v=abcdefgh_-2">Another video</a>
            """);
        chrome.ArgumentList.Add("--new-window");
        chrome.ArgumentList.Add(new Uri(file).AbsoluteUri);
        using var process = System.Diagnostics.Process.Start(chrome);
        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(500);
            foreach (var window in YouTubePlayer.Windows(chrome.FileName))
            {
                if (prior.Contains(window.Current.NativeWindowHandle) || !window.Current.Name.Contains("Lilt offline playback check")) continue;
                var (page, _) = YouTubePlayer.Read(window);
                if (page == null || !page.Current.Name.Contains("Lilt offline playback check")) continue;
                var pick = YouTubePlayer.FirstVideoLink(page);
                Check(pick is { Id: "abcdefgh_-1" } && pick.Value.Link.Current.IsOffscreen, "first watch link below the fold");
                var pause = YouTubePlayer.Button(page, true);
                Check(pause != null && YouTubePlayer.Invoke(pause, default), "operate only the local test button");
                await Task.Delay(400);
                Check(YouTubePlayer.Button(page, false) != null, "confirm a paused control");
                Console.WriteLine("Found the offscreen video below channel and Shorts links. Confirmed the local pause control.");
                if (window.Current.Name.Contains("Lilt offline playback check") &&
                    window.TryGetCurrentPattern(WindowPattern.Pattern, out var win) && win is WindowPattern control) control.Close();
                return;
            }
        }
        throw new IOException("Offline fixture unavailable.");
    }

    sealed class PlayerProbe(bool live) : IAssistantActions
    {
        public string NotesDirectory => "";
        public bool Fail;
        public readonly List<ServiceOrder> Services = [];
        public readonly List<string> Other = [];
        public void Execute(AssistantEffect effect, string content, string id) => throw new InvalidOperationException();
        public async Task LaunchAsync(AssistantEffect effect, string target, string parameter, string id, CancellationToken token)
        {
            if (effect != AssistantEffect.Service) { Other.Add(target); return; }
            var order = ServiceOrder.Read(new(target, parameter));
            Services.Add(order);
            if (Fail) throw new YouTubeFailure("Test player unavailable.");
            if (!live) return;
            Check(Services.Count == 1 && order.Kind == ServiceOrder.Video && order.Subject == VideoQuery &&
                order.Browser == "", "one approved video query");
            await YouTubePlayer.PlayAsync("Chrome", order.Subject, token, pauseAfterCheck: true, report: Console.WriteLine);
        }
    }

    static async Task YouTubeChecks(string folder, bool live = false)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "VideoModels"), http);
        var fixture = new Fixture();
        var effects = new PlayerProbe(live);
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(Path.Combine(folder, "Video")), models, fixture, fixture, fixture,
            new Immediate(), writer, effects, new FakeWindows(), new TestCalculator());
        async Task Ask(string request, bool reset = true)
        {
            if (reset) await host.RunAsync(new(Request.CancelTask), default);
            effects.Services.Clear();
            effects.Other.Clear();
            await host.RunAsync(new(Request.AskAssistant, new AssistantInput(request, "", "")), default);
        }
        await Ask("open YouTube and play " + VideoQuery);
        Console.WriteLine(host.Current.TaskInfo);
        Check(effects.Other.Count == 0 && effects.Services.Count == 1 && effects.Services.Single().Kind == ServiceOrder.Video &&
            effects.Services.Single().Address == "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(VideoQuery) &&
            host.Current.PendingApprovalId == null && writer.Last == null && host.Current.TaskInfo.Contains("player active"),
            "single YouTube action and verified player receipt");
        if (live) return;
        foreach (var (words, expected, browser) in new[]
        {
            ("Open Chrome, open YouTube and play ocean sounds", "ocean sounds", "Chrome"),
            ("Play jazz and blues on YouTube", "jazz and blues", ""),
            ("play an interview with a founder on YouTube in Edge", "an interview with a founder", "Edge"),
            ("YouTube pe पुराने गाने chalao", "पुराने गाने", ""),
            ("यूट्यूब पर बारिश के गाने चलाओ।", "बारिश के गाने", ""),
            ("YouTube kholo aur play cool jazz", "cool jazz", ""),
            ("Open You Tube and play rock & roll #1", "rock & roll #1", ""),
            ("Open YouTube in Brave then play live coding", "live coding", "Brave"),
            ("Search YouTube for pottery then play the first result", "pottery", ""),
            ("Open YouTube play indie music", "indie music", ""),
            ("YouTube kholo aur मेरा पसंदीदा गाना chalao", "मेरा पसंदीदा गाना", ""),
            ("Open YouTube and play a video by Jane Doe", "Jane Doe", "")
        })
        {
            await Ask(words);
            Check(effects.Other.Count == 0 && effects.Services.Count == 1 && effects.Services[0].Kind == ServiceOrder.Video &&
                effects.Services[0].Subject == expected && effects.Services[0].Browser == browser &&
                effects.Services[0].Address.EndsWith(Uri.EscapeDataString(expected)), words + " · " + host.Current.TaskInfo);
        }
        await Ask("Open Chrome and open YouTube");
        await Ask("Play relaxing music", reset: false);
        Check(effects.Services.Single().Browser == "Chrome", "YouTube context keeps the selected browser");
        await Ask("Play relaxing music");
        Check(effects.Services.Count == 0, "clear discards prior media source");
        await Ask("Open YouTube and play Spotify");
        Check(effects.Other.Count == 1 && effects.Services.Single().Kind == ServiceOrder.Play, "explicit Spotify remains separate");
        await Ask("Open YouTube and play piano then open Documents");
        Check(effects.Services.Single().Subject == "piano" && effects.Other.Single() == "Open Documents", "mixed task");
        await Ask("Open YouTube and play piano then delete all files");
        Check(effects.Other.Count == 0 && effects.Services.Count == 0, "preflight every clause");
        await Ask("How do I open YouTube and play music?");
        Check(effects.Other.Count == 0 && effects.Services.Count == 0, "questions stay local");
        await Ask("Don't open YouTube and play music");
        Check(effects.Other.Count == 0 && effects.Services.Count == 0, "negation stays local");
        await Ask("Open YouTube and play");
        Check(effects.Other.Count == 0 && effects.Services.Count == 0 && host.Current.TaskInfo.Contains("Which video"), "empty query");
        await Ask("Search YouTube for jazz and blues");
        Check(effects.Other.Count == 1 && effects.Services.Count == 0, "a search alone never starts playback");
        effects.Fail = true;
        await Ask("Open YouTube and play piano");
        Check(host.Current.TaskInfo.Contains("Test player unavailable") && !host.Current.TaskInfo.Contains("player active"),
            "a browser launch cannot imply playback");
        const string origin = "https://www.youtube.com";
        Check(YouTubePlayer.SearchPage(origin + "/results?search_query=rock+%26+roll", "rock & roll") &&
            !YouTubePlayer.SearchPage(origin + "/results?search_query=rock", "jazz"), "exact window query");
        Check(YouTubePlayer.WatchId(origin + "/watch?v=abcdefgh_-1&list=abc") == "abcdefgh_-1", "video URL");
        foreach (string invalid in new[] { origin + "/@creator", origin + "/shorts/abcdefgh_-1",
            "https://www.youtube.com.example.org/watch?v=abcdefgh_-1", "http://www.youtube.com/watch?v=abcdefgh_-1",
            origin + "/watch?v=abcd", origin + "/watch?v=abcdefgh_-1&v=abcdefgh_-2",
            origin + "/redirect?q=https://www.youtube.com/watch?v=abcdefgh_-1" })
            Check(YouTubePlayer.WatchId(invalid) == null, "reject non-video results");
        Check(YouTubePlayer.IsButton("Pause (k)", true) && YouTubePlayer.IsButton("चलाएं (k)", false) &&
            !YouTubePlayer.IsButton("Play all", false) && !YouTubePlayer.IsButton("Pause watch history", true),
            "only player controls");
        Console.WriteLine("Verified scoped playback, Hindi and English titles, site context, safeguards and failure receipts.");
    }
}
