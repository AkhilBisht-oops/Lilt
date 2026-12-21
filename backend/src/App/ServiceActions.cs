using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopUI;
using Voice.Contracts;
using static Voice.App.CommandParser;

namespace Voice.App;

// A service request has a fixed operation and a separately validated destination.
// The offline writer can supply only the body. Never parse its output as instructions.
internal sealed record ServiceOrder(string Kind, string Browser = "", string To = "",
    string Person = "", string Subject = "", string Body = "")
{
    public const string Mail = "Gmail draft", Chat = "WhatsApp draft", Inbox = "Gmail inbox",
        Chats = "WhatsApp Web", Music = "Spotify app", Play = "Resume Spotify", Pause = "Pause Spotify",
        Tracks = "Spotify search", Video = "Play YouTube";
    public bool NeedsReview => Kind is Mail or Chat;
    public string Via => Browser.Length > 0 ? " via " + Browser : "";
    public static bool Known(string name) => name is Mail or Chat or Inbox or Chats or Music or Play or Pause or Tracks or Video;
    public static bool EmailAddress(string value) => Regex.IsMatch(value,
        @"\A[A-Za-z0-9_+%-]+(?:\.[A-Za-z0-9_+%-]+)*@(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,24}\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static ServiceOrder Read(StepDraft step)
    {
        var order = JsonSerializer.Deserialize<ServiceOrder>(step.Parameter) ?? throw new ArgumentException("Missing action.");
        if (order.Kind != step.Name || !Known(order.Kind) || order.Browser is not ("" or "Chrome" or "Edge" or "Brave" or "Firefox") ||
            order.To.Length > 254 || order.Person.Length > 100 || order.Subject.Length > (order.Kind == Video ? 400 : 180) ||
            (order.Person + order.Subject + order.To).Any(char.IsControl) ||
            order.Body.Length > 4000 || order.Body.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            order.NeedsReview && string.IsNullOrWhiteSpace(order.Body) ||
            order.To.Length > 0 && !(order.Kind == Mail && EmailAddress(order.To) ||
                order.Kind == Chat && Regex.IsMatch(order.To, @"\A[1-9][0-9]{7,14}\z")))
            throw new ArgumentException("Check the recipient and use a shorter message. No steps ran.");
        if (order.Address.Length > 7600) throw new ArgumentException("The draft is too long to open in a browser. Shorten it first.");
        return order;
    }

    public StepDraft Step() => new(Kind, JsonSerializer.Serialize(this));
    static string Encode(string text) => Uri.EscapeDataString(text);
    public string Address => Kind switch
    {
        Video => BrowserSearch.Address("YouTube", Subject),
        Mail => "https://mail.google.com/mail/?view=cm&fs=1&to=" + Encode(To) + "&su=" + Encode(Subject) + "&body=" + Encode(Body),
        Chat => "https://wa.me/" + To + "?text=" + Encode(Body),
        Inbox => "https://mail.google.com/mail/",
        Chats => "https://web.whatsapp.com/",
        Tracks => "https://open.spotify.com/search/" + Encode(Subject),
        Play or Pause or Music => "",
        _ => throw new ArgumentException("Unsupported service.")
    };
    public string Recipient => To.Length > 0 ? (Person.Length > 0 ? Person + " · " : "") + (Kind == Chat ? "+" : "") + To :
        (Kind == Chat ? "Choose the WhatsApp contact" : "Enter the email address") +
        (Person.Length == 0 ? "" : " for " + Person);
    public string Preview => Kind + Via + (NeedsReview ? " · " + Recipient +
        (Kind == Mail ? "\nSubject · " + Subject : "") + "\n" + Body : Kind is Tracks or Video ? " · " + Subject : "");
    public string Outcome => Kind switch
    {
        Video => "YouTube player active · " + Subject,
        Play => "Verified Spotify playback",
        Pause => "Verified Spotify is paused",
        Mail or Chat => "Requested " + Kind + Via + " · " + Recipient + ". Review and send in the app. Nothing sent by Lilt.",
        Tracks => "Requested Spotify results for “" + Subject + "”. Choose a track to play.",
        _ => "Requested " + Kind + Via
    };

    public async Task LaunchAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Kind == Video) { await YouTubePlayer.PlayAsync(Browser, Subject, token); return; }
        if (Kind is Play or Pause) { await SpotifyPlayer.SetPlayingAsync(Kind == Play, token); return; }
        if (Kind == Music) { SpotifyPlayer.Open(); return; }
        var start = Browser.Length == 0 ? new ProcessStartInfo(Address) { UseShellExecute = true }
            : DesktopApps.StartInfo("Open " + Browser);
        if (Browser.Length > 0) start.ArgumentList.Add(Address);
        using var process = Process.Start(start);
        if (!start.UseShellExecute && process == null) throw new IOException();
    }
}

public sealed partial class Host
{
    sealed record ServiceIntent(ServiceOrder Order, string Topic = "", bool Reuse = false);
    const string BrowserName = @"(?:(?:a|the|my) )?(?<browser>(?:google )?chrome|(?:microsoft )?edge|brave|firefox)(?: browser)?";
    static readonly Regex StartBrowser = TaskPattern(@"^(?:open|launch|start) " + BrowserName + "$");
    static readonly Regex ViaBrowser = TaskPattern(@" (?:in|on|using|via|with) " + BrowserName + "$");
    static readonly Regex OpenService = TaskPattern(@"^(?:open|go to|visit|launch|start|bring up) (?:my |the )?(?<app>g ?mail|google mail|mail|e-?mail|whats ?app(?: web)?|spotify)(?: app| inbox)?$");
    static readonly Regex Playback = TaskPattern(@"^(?<mode>resume|play|pause|stop)(?: (?:my )?(?:music|songs?|playlist)(?: on| in)?)? spotify(?: music| playlist)?$");
    static readonly Regex Track = TaskPattern(@"^(?:play|find|search for|look up) (?<query>.+?) (?:on|in) spotify$");
    static readonly Regex Compose = TaskPattern(
        @"^(?:(?:write|draft|prepare|compose|create|send)(?: me)? (?:(?:an?|the|new|short|quick|professional|formal|brief|polite) )*" +
        @"(?<kind>whats ?app(?: (?:message|text))?|message|text|e-?mail|mail|g ?mail)|(?<kind>e-?mail|mail|message|whats ?app|text|tell))" +
        @"(?: (?:to |for )?(?<rest>.+))?$");
    static readonly Regex WithChannel = TaskPattern(@" (?:on|in|via|using|through) (?<app>whats ?app(?: web)?|g ?mail|mail|email)(?=$| (?:about|regarding|asking|saying|that|telling|to say|to) )");
    static readonly Regex ReuseDraft = TaskPattern(@"^(?:send|put|paste|open|share|email|mail|message|whats ?app|forward) (?:it|this|that|(?:the |my )?(?:last )?(?:draft|answer|message|application|result|reply))(?: (?:to|for) (?<to>.+))?$");
    static readonly Regex Details = TaskPattern(@"^(?:(?<person>.+?)(?:[, ]+|$))?(?<mode>about|regarding|asking|saying|that says|to say|telling|that|:)\s*(?<topic>.*)$");
    static readonly Regex ApplyRole = TaskPattern(@"^(?:apply(?: for| to)|help me apply for) (?:an? |the )?(?<role>.+?)(?: on linked ?in)?$");

    static string BrowserOf(System.Text.RegularExpressions.Match match) =>
        DesktopApps.Resolve(match.Groups["browser"].Value) ?? "";
    static string ChooseChannel(string word) => word.StartsWith("whats", StringComparison.OrdinalIgnoreCase)
        ? ServiceOrder.Chat : ServiceOrder.Mail;

    // Keep named people separate from addresses. An unknown name remains a
    // prompt for the user in the destination, never a guessed phone or email.
    static (string To, string Person) RecipientFor(string kind, string value)
    {
        string person = value.Trim(' ', ',', ':');
        if (kind == ServiceOrder.Chat)
        {
            if (Regex.IsMatch(person, @"^\+[0-9 ()-]+$"))
            {
                string digits = Regex.Replace(person, @"\D", "");
                if (Regex.IsMatch(digits, @"^[1-9][0-9]{7,14}$")) return (digits, "");
            }
            if (person.Any(char.IsDigit) || person.Contains('+'))
                throw new ArgumentException("Use a WhatsApp number with + and the country code, or give a name to choose in WhatsApp.");
        }
        else if (ServiceOrder.EmailAddress(person)) return (person, "");
        if (person.Length > 100 || Regex.IsMatch(person, @"[@&?#:/\\=<>;]|\b(?:at sign|at the rate|dot com)\b", RegexOptions.IgnoreCase))
            throw new ArgumentException("Give one recipient name or one complete address. No steps ran.");
        return ("", person);
    }

    static ServiceIntent? ServiceClause(string clause, string browser, string channel)
    {
        if (PadOutput.IsMatch(clause)) return null;
        var via = ViaBrowser.Match(clause);
        if (via.Success) { browser = BrowserOf(via); clause = clause[..via.Index]; }
        if (OpenService.Match(clause) is { Success: true } open)
        {
            string app = open.Groups["app"].Value;
            string name = app.Equals("spotify", StringComparison.OrdinalIgnoreCase) ? ServiceOrder.Music :
                ChooseChannel(app) == ServiceOrder.Chat ? ServiceOrder.Chats : ServiceOrder.Inbox;
            return new(new(name, name == ServiceOrder.Music ? "" : browser));
        }
        if (Playback.Match(clause) is { Success: true } playback)
            return new(new(playback.Groups["mode"].Value.ToLowerInvariant() is "pause" or "stop" ? ServiceOrder.Pause : ServiceOrder.Play));
        if (Track.Match(clause) is { Success: true } track)
            return new(new(ServiceOrder.Tracks, browser, Subject: track.Groups["query"].Value));

        var viaApp = WithChannel.Match(clause);
        if (viaApp.Success) { channel = ChooseChannel(viaApp.Groups["app"].Value); clause = clause.Remove(viaApp.Index, viaApp.Length); }
        var reuse = ReuseDraft.Match(clause);
        if (reuse.Success && clause.StartsWith("whats", StringComparison.OrdinalIgnoreCase)) channel = ServiceOrder.Chat;
        if (reuse.Success && (channel.Length > 0 || Regex.IsMatch(clause, "^(email|mail) ", RegexOptions.IgnoreCase)))
        {
            if (channel.Length == 0) channel = ServiceOrder.Mail;
            var target = RecipientFor(channel, reuse.Groups["to"].Value);
            return new(new(channel, browser, target.To, target.Person, channel == ServiceOrder.Mail ? "Follow-up" : ""), Reuse: true);
        }
        var message = Compose.Match(clause);
        if (!message.Success) return null;
        string type = message.Groups["kind"].Value.Replace(" ", "").ToLowerInvariant();
        if (type.StartsWith("whats")) channel = ServiceOrder.Chat;
        else if (type.Contains("mail")) channel = ServiceOrder.Mail;
        if (channel.Length == 0) return null;
        string rest = message.Groups["rest"].Value;
        if (rest.Length == 0 && !viaApp.Success && channel == ServiceOrder.Mail) return null;
        var details = Details.Match(rest);
        string person = details.Success ? details.Groups["person"].Value : rest;
        string mode = details.Groups["mode"].Value.ToLowerInvariant();
        string topic = details.Groups["topic"].Value;
        if (mode is "asking" or "telling") topic = mode + " " + topic;
        if (topic.Length == 0)
            throw new ArgumentException("Give a topic after “about” or dictate the exact message after “saying”. To use the previous draft say “Email it to” followed by the address.");
        var recipient = RecipientFor(channel, person);
        string subject = channel == ServiceOrder.Chat ? "" :
            topic.Length is 0 or > 110 || mode is "saying" or "that says" or "to say" or "that" or ":" ? "Follow-up" :
            char.ToUpperInvariant(topic[0]) + topic[1..];
        if (channel == ServiceOrder.Mail && mode is "about" or "regarding" && Regex.IsMatch(topic, @"^(?:a |the )?(?:job|jobs|job openings?|vacancies|employment)$", RegexOptions.IgnoreCase))
        {
            subject = "Job inquiry";
            topic = "Ask the hiring team whether they have any current openings and how to apply.";
        }
        string body = mode is "saying" or "that says" or "to say" or "that" or ":" ? topic : "";
        return new(new(channel, browser, recipient.To, recipient.Person, subject, body), topic);
    }

    // Only explicitly remembered facts are eligible. A model reply, webpage
    // or a name alone can never choose a phone number or email address.
    ServiceOrder UseSessionContact(ServiceOrder order)
    {
        if (!order.NeedsReview || order.Person.Length == 0 || order.To.Length > 0) return order;
        string label = order.Kind == ServiceOrder.Chat ? @"whats ?app(?: number)?" : @"e-?mail(?: address)?";
        var pattern = TaskPattern("^" + Regex.Escape(order.Person) + @"(?:['’]s)? " + label + @"(?: is |: )(?<address>.+)$");
        var remembered = chat.Where(t => t.Kind == "Memory").Select(t => pattern.Match(t.Reply))
            .Where(match => match.Success).Select(match => match.Groups["address"].Value.TrimEnd('.', '।'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (remembered.Length != 1) return order;
        var target = RecipientFor(order.Kind, remembered[0]);
        return order with { To = target.To };
    }

    async Task<ServiceOrder> PrepareServiceAsync(ServiceIntent intent, string context, string text, string style, CancellationToken token)
    {
        var order = UseSessionContact(intent.Order);
        if (!order.NeedsReview || order.Body.Length > 0) return order;
        if (intent.Reuse)
        {
            if (!UsableDraft(text)) throw new ArgumentException("Tell me what to write, or prepare a draft first. No steps ran.");
            return order with { Body = text };
        }
        if (!writer.Available) throw new ArgumentException("Install the offline writer, or dictate the words after “saying”.");
        engine?.ReleaseModel();
        string instruction = order.Kind == ServiceOrder.Mail
            ? "Write only the body of a short professional email. Include a greeting and closing. Omit the subject line."
            : "Write a short friendly WhatsApp message. For a proposal or a change of plans, ask whether it works for the recipient. Phrase proposals as questions. Do not claim something was done or decided. Use at most two sentences.";
        instruction += " Plain text only. Use the supplied facts. No placeholders, invented identities, dates, qualifications, achievements or addresses.";
        if (order.Kind == ServiceOrder.Mail && order.Subject == "Job inquiry")
            instruction += " This is a first inquiry. Greet the named organization. Ask the hiring team about openings and next steps. End with Thank you. No signature.";
        string source = "Topic: " + intent.Topic + (order.Person.Length > 0 ? "\nRecipient: " + order.Person : "") +
            (context.Length > 0 ? "\nContext (topic only): " + context : "");
        var result = await writer.DraftAsync(new(instruction, source, style), token);
        token.ThrowIfCancellationRequested();
        if (result.Truncated || !UsableDraft(result.Text)) throw new ArgumentException("The message was incomplete. No steps ran.");
        string body = result.Text.Trim();
        if (order.Kind == ServiceOrder.Mail)
        {
            body = Regex.Replace(body, @"(?:\r?\n\s*)+(?:(?:best regards|regards|sincerely|best|yours sincerely),?\s*)?\[(?:your |full )?name\]\s*$",
                "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)).TrimEnd();
        }
        if (Regex.IsMatch(body, @"\[[^\]\r\n]{1,80}\]"))
            throw new ArgumentException("The draft still needs details. Add the missing information or dictate your message after “saying”. No steps ran.");
        return order with { Body = body };
    }
}
