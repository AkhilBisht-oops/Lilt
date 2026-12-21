using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using DesktopUI;

namespace Voice.App;

// A snapshot contains only the identity of the job form and empty fields.
// The page cannot supply instructions. It never chooses the values to enter.
public sealed record ApplicationField(string Id, string Label);
public sealed record ApplicationPage(string Id, string Url, string Title, ApplicationField[] Fields);
public interface IApplicationForm
{
    Task<ApplicationPage> InspectAsync(CancellationToken token);
    Task FillAsync(ApplicationPage page, ApplicationField field, string value, CancellationToken token);
}

internal static class WindowsJobForm
{
    sealed record Surface(ApplicationPage Page, Dictionary<string, AutomationElement> Editors);
    static string Id(AutomationElement e) => string.Join(".", e.GetRuntimeId());
    static bool Editable(AutomationElement field, out ValuePattern? pattern)
    {
        pattern = null;
        var info = field.Current;
        if (info.IsOffscreen || info.IsPassword || !info.IsEnabled || !info.IsKeyboardFocusable ||
            info.BoundingRectangle.IsEmpty || !field.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) ||
            raw is not ValuePattern value || value.Current.IsReadOnly || value.Current.Value.Length != 0) return false;
        pattern = value;
        return true;
    }

    static IEnumerable<Surface> Find(CancellationToken token)
    {
        foreach (string browser in new[] { "Chrome", "Edge" })
        {
            string action = "Open " + browser;
            if (!DesktopApps.Available(action)) continue;
            string path = DesktopApps.StartInfo(action).FileName;
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"));
            foreach (AutomationElement window in windows)
            {
                token.ThrowIfCancellationRequested();
                if (window.Current.IsOffscreen) continue;
                using var p = Process.GetProcessById(window.Current.ProcessId);
                if (!path.Equals(p.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                var docs = window.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                // Only top-level pages. Never fill embedded third-party frames.
                var visible = docs.Cast<AutomationElement>().Where(d => !d.Current.IsOffscreen).ToArray();
                if (visible.Length != 1) continue;
                var page = visible[0];
                if (!page.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
                    pattern is not ValuePattern address || !JobFields.Supported(address.Current.Value)) continue;
                string url = address.Current.Value;
                var fields = new List<ApplicationField>();
                var controls = new Dictionary<string, AutomationElement>();
                var edits = page.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                foreach (AutomationElement editor in edits)
                {
                    token.ThrowIfCancellationRequested();
                    string label = editor.Current.Name;
                    if (JobFields.Key(label) == null || !Editable(editor, out _)) continue;
                    string key = Id(editor);
                    controls.Add(key, editor);
                    fields.Add(new(key, label));
                }
                if (fields.Count == 0) continue;
                yield return new(new($"{p.Id}/{p.StartTime.Ticks}/{Id(window)}/{Id(page)}", url,
                    page.Current.Name, fields.ToArray()), controls);
            }
        }
    }

    static Surface Unique(CancellationToken token)
    {
        var candidates = Find(token).Take(2).ToArray();
        if (candidates.Length != 1) throw new InvalidOperationException();
        return candidates[0];
    }
    public static Task<ApplicationPage> InspectAsync(CancellationToken token) =>
        Task.Run(() => Unique(token).Page, token);

    public static Task FillAsync(ApplicationPage expected, ApplicationField field, string text, CancellationToken token) =>
        Task.Run(() =>
        {
            var current = Unique(token);
            if (current.Page.Id != expected.Id || current.Page.Url != expected.Url || current.Page.Title != expected.Title ||
                !current.Page.Fields.Contains(field) || !current.Editors.TryGetValue(field.Id, out var editor) ||
                !Editable(editor, out var value) || editor.Current.Name != field.Label)
                throw new InvalidOperationException();
            token.ThrowIfCancellationRequested();
            value!.SetValue(text);
            if (value.Current.Value.ReplaceLineEndings() != text.ReplaceLineEndings())
                throw new InvalidOperationException();
        }, token);
}

internal static class JobFields
{
    public static bool Supported(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        return uri.Host switch
        {
            "jobs.lever.co" => Regex.IsMatch(uri.AbsolutePath, @"^/[\w-]+/[\w-]+/apply/?$"),
            "boards.greenhouse.io" or "job-boards.greenhouse.io" =>
                Regex.IsMatch(uri.AbsolutePath, @"^/[\w-]+/jobs/[0-9]+/?$"),
            "www.linkedin.com" => Regex.IsMatch(uri.AbsolutePath, @"^/jobs/view/[\w-]+/?$"),
            _ => false
        };
    }
    public static string? Key(string label) => label.Trim().TrimEnd('*', ' ', ':').ToLowerInvariant() switch
    {
        "full name" or "name" => "Full name",
        "first name" or "given name" => "First name",
        "last name" or "surname" or "family name" => "Last name",
        "email" or "email address" => "Email",
        "phone number" or "phone" or "mobile phone number" or "mobile" => "Phone",
        "linkedin profile" or "linkedin url" or "linkedin" => "LinkedIn",
        "portfolio" or "portfolio url" => "Portfolio",
        "cover letter" or "additional information" or "add a cover letter or anything else you want to share" => "Cover letter",
        _ => null
    };

    public static Dictionary<string, string> Values(string source)
    {
        var values = new Dictionary<string, string>();
        bool letter = false;
        foreach (var line in source.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.Length == 0) continue;
            int colon = line.IndexOf(':');
            if (letter && colon < 0) { values["Cover letter"] += "\n" + line; continue; }
            if (colon < 1 || Key(line[..colon]) is not string label || !values.TryAdd(label, line[(colon + 1)..].Trim()))
                throw new ArgumentException("Use one labeled value per line in Source text, such as “First name: Alex” and “Email: alex@example.org”.");
            letter = label == "Cover letter";
        }
        if (!values.ContainsKey("Full name") && values.ContainsKey("First name") && values.ContainsKey("Last name"))
            values["Full name"] = values["First name"] + " " + values["Last name"];
        foreach (var (label, value) in values)
            if (string.IsNullOrWhiteSpace(value) || value.Length > (label == "Cover letter" ? 3000 : 240) ||
                value.Any(c => char.IsControl(c) && c != '\n') ||
                label == "Email" && !ServiceOrder.EmailAddress(value) ||
                label == "Phone" && !Regex.IsMatch(value, @"^\+?[0-9 ()-]{7,24}$") ||
                label is "Portfolio" or "LinkedIn" && (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                    uri.Scheme != "https" || uri.UserInfo.Length != 0))
                throw new ArgumentException("Check the supplied value for " + label + ".");
        return values;
    }
}

public sealed partial class Host
{
    sealed record FormValue(ApplicationField Field, string Text);
    sealed record ApplicationReview(ApplicationPage Page, FormValue[] Entries, DateTimeOffset Expires);
    static readonly Regex FormRequest = TaskPattern(
        @"^(?:apply (?:for|to) (?:this|the current|the selected) (?:role|position|job|job posting)|" +
        @"(?:fill|fill in|fill out|complete|prepare) (?:the |my |this |the current )?(?:job )?application(?: form)?)" +
        @"(?: (?:in|on) (?:chrome|edge))?(?<draft> (?:using|with) (?:the |my |this )?(?:last )?(?:draft|cover letter))?$");

    async Task<string> PrepareFormAsync(AssistantInput input, bool draft, CancellationToken token)
    {
        var supplied = JobFields.Values(input.Source);
        if (draft)
        {
            var letter = chat.LastOrDefault(turn => turn.Kind == "Draft");
            if (letter == null || !UsableDraft(letter.Reply) || letter.Reply.Length > 3000 || !supplied.TryAdd("Cover letter", letter.Reply))
                return AssistantError("Prepare a short draft first, or give one cover letter in Source text.");
        }
        if (supplied.Count == 0)
            return AssistantError("Open a job application in Chrome or Edge. In Writing tools → Source text, enter a field per line, e.g. “First name: Alex” and “Email: alex@example.org”. Then ask “Fill this job application”. You submit it yourself.");
        if (actions is not IApplicationForm form) return AssistantError("Application forms aren’t available here.");
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        op.CancelAfter(TimeSpan.FromSeconds(12));
        drafting = busy = op;
        try
        {
            taskDetail = "Looking for a single supported application form with empty fields…";
            Refresh();
            var page = await form.InspectAsync(op.Token).WaitAsync(op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (disposed || !JobFields.Supported(page.Url)) throw new InvalidOperationException();
            var entries = page.Fields.GroupBy(field => JobFields.Key(field.Label))
                .Where(group => group.Key != null && supplied.ContainsKey(group.Key) && group.Count() == 1)
                .Select(group => new FormValue(group.Single(), supplied[group.Key!])).ToArray();
            if (entries.Length == 0) return AssistantError("No unique empty fields matched your details. Check the visible labels. Nothing entered.");
            string target = new Uri(page.Url).GetLeftPart(UriPartial.Path);
            response = target + "\n" + string.Join("\n", entries.Select(e => JobFields.Key(e.Field.Label) + " · " + e.Text));
            taskDetail = "Review the job URL and each value. The site can see fields as they are filled. Attach your résumé and submit yourself.";
            planVisible = true;
            pendingPlan = new(Guid.NewGuid().ToString("N"), input, [], "", response,
                Application: new(page, entries, DateTimeOffset.UtcNow.AddMinutes(3)));
            return "";
        }
        catch { return AssistantError("Open one visible Lever, Greenhouse or LinkedIn job form in Chrome or Edge. I couldn’t verify a supported page with empty fields. Nothing entered."); }
        finally { drafting = busy = null; if (!disposed) Refresh(); }
    }

    async Task<string> FillFormAsync(ApplicationReview review, CancellationToken token)
    {
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        op.CancelAfter(TimeSpan.FromSeconds(30));
        executing = busy = op;
        int filled = 0;
        try
        {
            if (review.Expires <= DateTimeOffset.UtcNow || actions is not IApplicationForm form) throw new InvalidOperationException();
            foreach (var entry in review.Entries)
            {
                taskDetail = $"Filling field {filled + 1} of {review.Entries.Length}…";
                Refresh();
                op.Token.ThrowIfCancellationRequested();
                await form.FillAsync(review.Page, entry.Field, entry.Text, op.Token);
                filled++;
            }
            taskDetail = $"Verified {filled} fields. Check the application, attach your résumé and submit it in the browser. Nothing submitted by Lilt.";
        }
        catch { taskDetail = $"Verified {filled} of {review.Entries.Length} fields. I stopped. Review the form for changes. Nothing submitted by Lilt."; }
        finally
        {
            executing = busy = null;
            response = "";
            planVisible = false;
            if (!disposed) Refresh();
        }
        return "";
    }
}
