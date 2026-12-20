using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using DesktopUI;
using Voice.Contracts;

namespace Voice.App;

public enum AssistantEffect { Copy, Note, Notepad, Calculator, Paint, Explorer, Settings, Website, OpenNote }
public interface IAssistantActions
{
    string NotesDirectory { get; }
    void Execute(AssistantEffect effect, string content, string id);
}

internal sealed class WindowsAssistantActions(string root) : IAssistantActions
{
    public string NotesDirectory { get; } = Path.Combine(root, "Notes");

    public void Execute(AssistantEffect effect, string content, string id)
    {
        if (effect == AssistantEffect.Copy) { Clipboard.SetText(content); return; }
        if (effect == AssistantEffect.Note)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
            Directory.CreateDirectory(NotesDirectory);
            using var file = new FileStream(Path.Combine(NotesDirectory, id + ".txt"), FileMode.CreateNew, FileAccess.Write);
            file.Write(Encoding.UTF8.GetBytes(content));
            return;
        }
        if (effect == AssistantEffect.OpenNote)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
            string file = Path.Combine(NotesDirectory, id + ".txt");
            if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The reviewed note is no longer available.");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            start.ArgumentList.Add(file);
            using var noteProcess = Process.Start(start) ?? throw new IOException();
            return;
        }
        if (effect is AssistantEffect.Settings or AssistantEffect.Website)
        {
            string address = effect == AssistantEffect.Settings ? "ms-settings:" :
                CommandParser.Validate(new(CommandParser.Site, content)).Parameter;
            using var launched = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            return;
        }
        if (effect == AssistantEffect.Paint && !File.Exists(Path.Combine(Environment.SystemDirectory, "mspaint.exe")))
        {
            // Current Windows builds ship Paint as a packaged application.
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var start = new ProcessStartInfo(explorer) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            start.ArgumentList.Add(@"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App");
            using var launched = Process.Start(start) ?? throw new IOException();
            return;
        }
        var exe = effect switch
        {
            AssistantEffect.Notepad => "notepad.exe",
            AssistantEffect.Calculator => "calc.exe",
            AssistantEffect.Paint => "mspaint.exe",
            AssistantEffect.Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            _ => throw new NotSupportedException()
        };
        // The command selects one built-in app. No arguments or shell input.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        if (process == null) throw new IOException();
    }
}

// All requests arrive on the owner context. One immutable proposal owns its
// original input, displayed output and effect until cancellation or consumption.
public sealed partial class Host
{
    sealed record Proposal(string Id, AssistantInput Input, AssistantEffect Effect, string Text);
    readonly IAssistantService writer;
    readonly IAssistantActions actions;
    Proposal? proposal;
    string? heardFor;
    readonly TimeProvider clock;
    long preparedAt;
    bool VoiceRunnable => (proposal?.Effect is AssistantEffect.Notepad or AssistantEffect.Calculator or AssistantEffect.Paint
        || pendingPlan is { Steps.Length: <= 3 } plan && plan.Steps.All(op => op.Step.Name is
            CommandParser.Calculate or "Open Calculator" or "Open Notepad" or "Open Paint"))
        && clock.GetElapsedTime(preparedAt) <= TimeSpan.FromSeconds(90);

    async Task<string> RunSpokenAsync(AssistantApproval approval, CancellationToken token)
    {
        var armed = heardFor;
        heardFor = null;
        if (armed == null || armed != approval.Id || Current.PendingApprovalId != approval.Id ||
            !VoiceRunnable ||
            Activity is not { Target: CaptureTarget.AssistantPrompt, Phase: Phase.Completed } ||
            !dictation.UneditedAssistantSpeech || !AssistantInput.IsRun(Activity.Text))
            return "Voice approval did not match a recent preview. Review it and use the on-screen button.";
        dictation.ForgetAssistantInput();
        return pendingPlan != null ? await RunPlanAsync(approval, token) : Approve(approval, token);
    }
    string response = "", taskDetail = "";
    CancellationTokenSource? drafting;
    static readonly Regex Note = new(
        @"^(?:save (?:a )?note|take a note|note banao|नोट बनाओ)(?:[.:,।]?\s+|:\s*|[.।]?$)(?<body>[\s\S]*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));

    // Flag likely changes rather than rewriting a translation from a guessed date.
    static readonly string[] CalendarWords =
    [
        "monday|सोमवार|somvaar|somvar", "tuesday|मंगलवार|mangalvaar|mangalvar",
        "wednesday|बुधवार|budhvaar|budhvar", "thursday|गुरुवार|बृहस्पतिवार|guruvaar|guruvar",
        "friday|शुक्रवार|shukravar|shukravaar", "saturday|शनिवार|shanivar|shanivaar",
        "sunday|रविवार|ravivar|ravivaar", "today|आज|aaj", "yesterday|tomorrow|कल|kal"
    ];

    static string DraftReview(AssistantInput input, string result)
    {
        if (LocalWriter.Language(input.Instruction) == "") return "Check the draft before replacing the Windows clipboard.";
        static IEnumerable<string> Numbers(string value) => Regex.Matches(value, @"\d+")
            .Select(m => string.Concat(m.Value.Select(c => (char)('0' + (int)char.GetNumericValue(c))))).Order(StringComparer.Ordinal);
        static bool Contains(string value, string pattern) => Regex.IsMatch(value,
            @"(?<![\p{L}\p{M}])(?:" + pattern + @")(?![\p{L}\p{M}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!Numbers(input.Source).SequenceEqual(Numbers(result)) ||
            CalendarWords.Any(p => Contains(input.Source, p) != Contains(result, p)))
            return "Check dates and numbers. The translation may have changed them. Copy replaces the Windows clipboard.";
        return "Check names, times and meaning before replacing the Windows clipboard.";
    }

    void ResetAssistant()
    {
        if (executing != null) { executing.Cancel(); return; }
        heardFor = null;
        pendingPlan = null;
        planVisible = false;
        planText = "";
        drafting?.Cancel();
        if (!disposed) dictation.ForgetAssistantInput();
        proposal = null;
        response = taskDetail = "";
    }

    string Prepare(AssistantInput input, AssistantEffect effect, string text, bool truncated = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192 || text.Contains('\0'))
            return AssistantError("No usable result. Try a shorter instruction.");
        preparedAt = clock.GetTimestamp();
        proposal = new(Guid.NewGuid().ToString("N"), input, effect, text);
        response = text;
        taskDetail = effect switch
        {
            AssistantEffect.Copy => (truncated ? "Output limit reached. This draft may be incomplete. " : "") +
                DraftReview(input, text),
            AssistantEffect.Note => "Save a new plain text file at " + Path.Combine(actions.NotesDirectory, proposal.Id + ".txt"),
            _ => "Open " + effect + " on this PC without arguments."
        };
        Refresh();
        return "";
    }

    string AssistantError(string message)
    {
        proposal = null;
        response = "";
        taskDetail = message;
        Refresh();
        return message;
    }

    async Task<string> SubmitAsync(AssistantInput input, CancellationToken token, bool spoken = false)
    {
        ResetAssistant();
        if (string.IsNullOrWhiteSpace(input.Instruction) || input.Instruction.Length > 1500 ||
            input.Source.Length > 6000 || input.Style.Length > 160 ||
            input.Instruction.Contains('\0') || input.Source.Contains('\0') || input.Style.Contains('\0'))
            return AssistantError("Use up to 1,500 characters for the instruction, 6,000 for source text and 160 for style.");
        string instruction = input.Instruction.Trim();
        if (AssistantInput.IsRun(instruction)) return AssistantError("No pending action. Speak or type the command first.");
        try
        {
            var commands = CommandParser.Parse(instruction, profile.Routines);
            if (commands != null)
            {
                if (commands is [{ Name: "Open Notepad" or "Open Calculator" or "Open Paint" } one])
                {
                    if (!string.IsNullOrWhiteSpace(input.Source)) return AssistantError("Clear the source text before requesting an app launch.");
                    return Prepare(input, LaunchEffect(one.Name), one.Name);
                }
                if (spoken && CommandParser.IsWriting(commands[0].Name))
                    return "Instruction ready. Select Prepare response to generate your draft.";
                return await PreparePlanAsync(input, commands, token);
            }
        }
        catch (ArgumentException ex) { return AssistantError(ex.Message); }
        if (string.IsNullOrWhiteSpace(input.Source) && Regex.IsMatch(instruction,
            @"^(?:(?:lilt|please) )?(open|launch|start(?! writing\b)|send|delete|run)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return AssistantError("Use the actions listed in Routines. For messages, ask for a draft.");
        var match = Note.Match(instruction);
        if (match.Success)
        {
            var body = match.Groups["body"].Value.Trim();
            if (body.Length > 0 && !string.IsNullOrWhiteSpace(input.Source))
                return AssistantError("Use “Save note” with the source text, or clear the source and dictate the note.");
            if (body.Length == 0) body = input.Source;
            if (string.IsNullOrWhiteSpace(body)) return AssistantError("Add some text to the note first.");
            return Prepare(input, AssistantEffect.Note, body);
        }
        if (string.IsNullOrWhiteSpace(input.Source) && LocalWriter.Language(instruction) != "")
            return AssistantError("Paste or type the text you want to translate in Source text.");
        if (spoken)
            return "No app action recognized. Edit the command or choose Prepare response for a written draft.";
        if (!writer.Available)
            return AssistantError("Install the local writing model with InstallAssistant.ps1. App and note commands still work.");
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        drafting = busy = op;
        try
        {
            engine?.ReleaseModel();
            taskDetail = "Writing on this PC. The first response can take longer while the model loads.";
            Refresh();
            var result = await writer.DraftAsync(new(instruction, input.Source, input.Style), op.Token);
            op.Token.ThrowIfCancellationRequested();
            return Prepare(input, AssistantEffect.Copy, result.Text, result.Truncated);
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { return "Draft cancelled."; }
        catch (ArgumentException) { return AssistantError("The model needs a shorter instruction or source text."); }
        catch (Exception)
        {
            return AssistantError("The local model stopped. Check available memory and the model installation, then retry.");
        }
        finally
        {
            drafting = busy = null;
            if (op.IsCancellationRequested) ResetAssistant();
            if (!disposed) Refresh();
        }
    }

    string Approve(AssistantApproval approval, CancellationToken token)
    {
        var plan = proposal;
        if (plan == null || plan.Id != approval.Id || plan.Input != approval.Input)
            throw new InvalidOperationException("Review the current draft first.");
        token.ThrowIfCancellationRequested();
        proposal = null;
        try
        {
            actions.Execute(plan.Effect, plan.Text, plan.Id);
            Log("Completed · " + plan.Effect);
            taskDetail = plan.Effect switch
            {
                AssistantEffect.Copy => "Copied to the Windows clipboard.",
                AssistantEffect.Note => "Saved to " + Path.Combine(actions.NotesDirectory, plan.Id + ".txt"),
                _ => "Launch requested for " + plan.Effect + "."
            };
        }
        catch { Log("Failed · " + plan.Effect); taskDetail = "The action could not be completed. Check the destination before trying again."; }
        Refresh();
        return "";
    }
}
