using System.Diagnostics;
using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    static async Task AppSpeech(string folder, string root, string clips, SynchronizationContext ui, bool editor = false)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(root, "Models"), http);
        var device = new Fixture();
        var writer = new TestWriter();
        var effects = new ActionRecorder();
        var calc = new TestCalculator();
        using var speech = new MatrixSpeech();
        using var host = new Host(new LocalStore(folder), models, device, speech, device, ui,
            writer, effects, new FakeWindows(), calc);
        using var vm = new Shell(host, new LocalImport(""));
        await host.InitializeAsync(default);
        vm.Navigate("Assistant");
        int passed = 0, total = 0;
        foreach (string lang in new[] { "English", "Hinglish", Models.Roman })
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Tara.Name,
                Language = lang, Performance = "Balanced", WritingMode = "Intelligent" }), default);
            for (int voice = 0; voice < 2; voice++)
            {
                if (!File.Exists(Path.Combine(clips, $"{voice}-0.pcm"))) continue;
                int cases = editor ? 5 : File.Exists(Path.Combine(clips, $"{voice}-6.pcm")) ? 12 : 6;
                for (int index = 0; index < cases; index++)
                {
                    await vm.RunAsync("ClearAssistant");
                    writer.Last = null;
                    effects.Done.Clear();
                    effects.Drafts.Clear();
                    calc.Completed.Clear();
                    var pcm = File.ReadAllBytes(Path.Combine(clips, $"{voice}-{index}.pcm"));
                    device.Playback = Enumerable.Range(0, pcm.Length / 2).Select(n => BitConverter.ToInt16(pcm, 2 * n) / 32768f).ToArray();
                    try { await SpeakOnce(vm, device); }
                    finally { Array.Clear(pcm); Array.Clear(device.Playback); device.Playback = null; }
                    var actual = string.Join(",", effects.Done.Select(e => e.Effect == AssistantEffect.DesktopApp ? e.Text : e.Effect.ToString()));
                    bool correct = editor ? index switch
                    {
                        0 => actual == "Open Antigravity IDE",
                        1 or 2 or 3 => actual == "Open Lilt workspace in Antigravity IDE",
                        _ => actual == "" && writer.Last != null && !vm.Data.IsPlan
                    } : index switch
                    {
                        0 => actual == "Notepad",
                        1 => actual == "Notepad,Paint",
                        2 => actual == "" && effects.Drafts.Count == 1 && effects.Drafts[0].Contains("milk", StringComparison.OrdinalIgnoreCase),
                        3 => actual == "" && writer.Last != null && !vm.Data.IsPlan,
                        4 => actual == "Explorer,Settings",
                        5 => actual == "Open Chrome,Open VS Code",
                        6 => actual == "WebSearch" && effects.Done[0].Text.StartsWith("https://www.google.com/search?q=")
                            && effects.Done[0].Text.Contains("chat", StringComparison.OrdinalIgnoreCase),
                        7 => actual == "Open Chrome,Paint,Calculator",
                        8 => actual == "WebSearch,Paint" && effects.Done[0].Text.EndsWith("weather", StringComparison.OrdinalIgnoreCase),
                        9 => actual == "Notepad" && calc.Completed.Count == 1 && calc.Completed[0].Answer == 30,
                        10 => actual == "Open Chrome" && effects.Drafts.Count == 1,
                        _ => actual == "" && writer.Last != null && !vm.Data.IsPlan
                    };
                    if (editor) correct &= !vm.CanApprove && effects.Drafts.Count == 0 &&
                        calc.Completed.Count == 0 && (index == 4 || writer.Last == null);
                    else correct &= !vm.CanApprove && (index is 3 or 11 || writer.Last == null) &&
                        (index is 2 or 10 || effects.Drafts.Count == 0) && (index == 9 || calc.Completed.Count == 0);
                    if (correct) passed++;
                    total++;
                    Console.WriteLine($"{lang} {voice}.{index} {(correct ? "ok" : "miss")} {vm.Prompt} => {actual} {vm.Data.TaskInfo}");
                }
            }
        }
        Console.WriteLine($"Verified {passed}/{total} app requests.");
        Check(passed == total && total >= (editor ? 15 : 18) && device.Inserted == 0 && host.Current.History.Count == 0, "one-tap app requests");
    }

    // Opt-in only. Use a fixed harmless sample in a new blank editor.
    // Never approve a fallback file or close any window.
    static async Task NotebookDraftLive(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var input = new Fixture();
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(folder), models, input, input, input, new Immediate(), writer);
        await host.RunAsync(new(Request.AskAssistant, new AssistantInput("Open notebook and write Lilt test", "", "")), default);
        Console.WriteLine(host.Current.TaskInfo);
        Check(host.Current.TaskInfo.StartsWith("Entered the text") && writer.Last == null &&
            host.Current.PendingApprovalId == null && !Directory.Exists(Path.Combine(folder, "Notes")),
            "entered a new unsaved Notepad draft");
    }

    // Opt in to a single real launch. Inspect only the process/window handle.
    // Do not inspect a document, enter text or close the window.
    static async Task NotebookLaunch(string folder, bool live = false)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var input = new Fixture();
        var writer = new TestWriter();
        var recorder = new ActionRecorder();
        using var host = new Host(new LocalStore(folder), models, input, input, input, new Immediate(),
            writer, live ? null : recorder);
        static bool Visible()
        {
            bool seen = false;
            foreach (var process in Process.GetProcessesByName("notepad"))
            {
                using (process)
                {
                    try { seen |= !process.HasExited && process.MainWindowHandle != IntPtr.Zero; }
                    catch (InvalidOperationException) { }
                }
            }
            return seen;
        }
        if (live && Visible()) throw new InvalidOperationException("Existing Notepad window. Live test skipped.");
        await host.RunAsync(new(Request.AskAssistant, new AssistantInput("Open notebook.", "", "")), default);
        Console.WriteLine($"Open notebook · {host.Current.TaskInfo} · writer used = {writer.Last != null}");
        Check(writer.Last == null && host.Current.PendingApprovalId == null &&
            host.Current.TaskInfo.Contains("Notepad"), "notebook resolves to Notepad");
        if (!live)
        {
            Check(recorder.Done.Single().Effect == AssistantEffect.Notepad, "direct Notepad launch");
            return;
        }
        for (int i = 0; i < 60 && !Visible(); i++) await Task.Delay(200);
        Check(Visible(), "new Notepad window visible");
        Console.WriteLine("Verified a new Windows Notepad window.");
    }
}
