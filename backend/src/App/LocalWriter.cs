using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Voice.Contracts;
using DesktopUI;
using Voice.Speech;

namespace Voice.App;

// One private pipe pair per worker. Only the model directory is passed on
// the command line. Cancel stops a running model load or generation.
public sealed class LocalWriter(string profileRoot) : IAssistantService, IWorkspacePlanner, IBrowserPlanner, IConversationWriter
{
    readonly string directory = Path.Combine(profileRoot, "Assistant", "Qwen3-1.7B");
    readonly string python = Path.Combine(profileRoot, "TaraRuntime", "Scripts", "python.exe");
    static readonly string[] Assets = ["config.json", "tokenizer_config.json", "tokenizer.json",
        "LICENSE", "model-00001-of-00002.safetensors"];
    readonly object sync = new();
    Process? worker;
    Timer? timer;
    long version;
    bool running, disposed;
    public bool Available => File.Exists(python) && Assets.All(n => File.Exists(Path.Combine(directory, n)));

    Process Launch()
    {
        var info = new ProcessStartInfo(python)
        {
            WorkingDirectory = directory, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        using var resource = typeof(LocalWriter).Assembly.GetManifestResourceStream("Voice.App.assistant_worker.py")
            ?? throw new IOException("Missing local worker.");
        using var reader = new StreamReader(resource);
        foreach (string arg in new[] { "-I", "-B", "-u", "-X", "utf8", "-c", reader.ReadToEnd(), directory })
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new IOException("Cannot start the writing model.");
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        return process;
    }

    static void Stop(Process? process)
    {
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    void Drop()
    {
        version++;
        timer?.Dispose();
        timer = null;
        Stop(worker);
        worker?.Dispose();
        worker = null;
    }
    public void Release() { lock (sync) Drop(); }
    public void Dispose() { lock (sync) { disposed = true; Drop(); } }
    public void RemoveModel()
    {
        lock (sync)
        {
            Drop();
            foreach (string file in Assets)
            {
                var path = Path.Combine(directory, file);
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".part")) File.Delete(path + ".part");
            }
        }
    }

    internal static string Language(string instruction)
    {
        string value = instruction.Trim().TrimEnd('.', '।');
        bool Match(string preset, string target) =>
            value.Equals(preset.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) ||
            value.Equals("translate to " + target, StringComparison.OrdinalIgnoreCase) ||
            value.Equals("translate into " + target, StringComparison.OrdinalIgnoreCase);
        if (Match(AssistantInput.ToHindi, "Hindi")) return "hi";
        if (Match(AssistantInput.ToEnglish, "English")) return "en";
        if (Match(AssistantInput.ToHinglish, "Hinglish")) return "mix";
        return "";
    }

    public Task<WritingResult> DraftAsync(WritingRequest input, CancellationToken token) => GenerateAsync(input, false, token);
    Task<WritingResult> IWorkspacePlanner.SuggestAsync(string goal, string options, CancellationToken token) =>
        GenerateAsync(new(goal, options, ""), true, token);

    Task<WritingResult> IBrowserPlanner.ChoosePageAsync(string goal, string options, CancellationToken token) =>
        GenerateAsync(new(goal, options, ""), false, token, page: true);

    Task<WritingResult> IConversationWriter.ReplyAsync(WritingRequest request, IReadOnlyList<ChatTurn> history, CancellationToken token) =>
        GenerateAsync(request, false, token, history: history);

    Task<WritingResult> GenerateAsync(WritingRequest input, bool workspace, CancellationToken token, bool page = false,
        IReadOnlyList<ChatTurn>? history = null) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        string language = Language(input.Instruction);
        if (language != "" && string.IsNullOrWhiteSpace(input.Source)) throw new ArgumentException("Missing source.");
        if (language == "mix" && input.Source.Any(c => c is >= '\u0905' and <= '\u0939'))
        {
            // Mixed Hindi already has the right word order. Only change script.
            var latin = TaraOutput.Latin(input.Source).Replace('।', '.').Replace('॥', '.');
            for (int i = 0; i <= 9; ++i) latin = latin.Replace((char)('०' + i), (char)('0' + i));
            return new WritingResult(latin);
        }
        Process process;
        bool cold;
        long lease;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running || !Available) throw new InvalidOperationException();
            if (worker?.HasExited == true) Drop();
            timer?.Dispose();
            timer = null;
            lease = ++version;
            cold = worker == null;
            process = worker ??= Launch();
            running = true;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        using var cancel = ct.Register(() => Stop(process));
        bool keep = false;
        try
        {
            if (cold)
            {
                using var first = await Read(process, ct);
                if (first.RootElement.GetProperty("status").GetString() != "ready") throw new InvalidDataException();
            }
            var line = JsonSerializer.Serialize(new { instruction = input.Instruction, source = input.Source, style = input.Style, language, workspace, page, history });
            await process.StandardInput.WriteLineAsync(line.AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
            using var response = await Read(process, ct);
            ct.ThrowIfCancellationRequested();
            var root = response.RootElement;
            switch (root.GetProperty("status").GetString())
            {
                case "long": keep = true; throw new ArgumentException("Shorten the source or instruction.");
                case "ok":
                    string text = root.GetProperty("text").GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(text) || text.Contains('\0') || text.Length > 8192)
                        throw new InvalidDataException();
                    bool truncated = root.GetProperty("truncated").GetBoolean();
                    keep = true;
                    return new WritingResult(text, truncated);
                default: throw new InvalidDataException();
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally
        {
            lock (sync)
            {
                running = false;
                if (version == lease)
                {
                    if (!keep || ct.IsCancellationRequested) Drop();
                    else ArmExpiry(lease);
                }
            }
        }
    }, token);

    void ArmExpiry(long lease) => timer = new Timer(_ =>
    {
        lock (sync) if (lease == version && !running) Drop();
    }, null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);

    static async Task<JsonDocument> Read(Process process, CancellationToken ct)
    {
        string? line = await process.StandardOutput.ReadLineAsync(ct);
        if (line == null || line.Length > 98304) throw new InvalidDataException();
        return JsonDocument.Parse(line);
    }
}
