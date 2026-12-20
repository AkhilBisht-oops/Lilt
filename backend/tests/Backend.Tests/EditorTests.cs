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
    const string EditorRequest = "open antigravity and open file of lead project in antigravity";
    const string LitRequest = "open antigravity and open file of lit project in antigravity";

    static async Task EditorChecks(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var device = new Fixture();
        var writer = new TestWriter();
        var recorder = new ActionRecorder();
        using var host = new Host(new LocalStore(folder), models, device, device, device, new Immediate(),
            writer, recorder, new FakeWindows(), new TestCalculator());
        Task<string> Ask(string text) => host.RunAsync(new(Request.AskAssistant, new AssistantInput(text, "", "")), default);
        await Ask(EditorRequest);
        Console.WriteLine($"{EditorRequest} · {host.Current.TaskInfo} · launches {recorder.Done.Count}");
        Check(recorder.Done.Count == 1 && host.Current.PendingApprovalId == null && writer.Last == null,
            "one request to open the Lilt workspace in Antigravity IDE");
        const string openWorkspace = "Open Lilt workspace in Antigravity IDE";
        Check(recorder.Done.Single().Text == openWorkspace && host.Current.TaskInfo.Contains("Lilt.code-workspace"),
            "workspace action rather than an empty editor");
        foreach (var phrase in new[] { LitRequest, "Open Antigravity and open file of lid project in Antigravity.", "Open the Lilt project in Antigravity IDE.",
            "Open the Lilt project in anti-gravity.", "Open Lilt workspace in Anti‑Gravity IDE",
            "Open Antigravity, then open the Lilt project.", "Open Lilt.code-workspace in Anti Gravity",
            "Open Anti Gravity and open the file of the Lilt project in Anti Gravity.",
            "Antigravity kholo aur Lilt project kholo", "Antigravity mein Lilt project kholo",
            "Open my Lilt project folder with Google Antigravity." })
        {
            recorder.Done.Clear();
            await Ask(phrase);
            Check(recorder.Done.Count == 1 && recorder.Done[0].Text == openWorkspace && writer.Last == null &&
                host.Current.PendingApprovalId == null, "one editor and one workspace for " + phrase);
        }
        recorder.Done.Clear();
        await Ask("Open Antigravity and Paint");
        Check(recorder.Done.Count == 2 && recorder.Done[0].Text == "Open Antigravity IDE" &&
            recorder.Done[1].Effect == AssistantEffect.Paint, "plain launch works alongside another app");
        recorder.Done.Clear();
        await Ask("Open Chrome and " + EditorRequest + " then open Calculator");
        Check(recorder.Done.Count == 3 && recorder.Done[0].Text == "Open Chrome" &&
            recorder.Done[1].Text == openWorkspace && recorder.Done[2].Effect == AssistantEffect.Calculator,
            "project inside a longer request");
        recorder.Done.Clear();
        foreach (var phrase in new[] { "Open lead in Antigravity", "Open Antigravity and open file of budget project in Antigravity",
            "Open Antigravity then open a file of some other project", "Open lit project in Chrome",
            "Open Antigravity and open ../Lilt.code-workspace", "Open Antigravity and open Lilt.code-workspace --extensions-dir x",
            "Open Antigravity then open Lilt project then delete files", "Open Antigravity and open https://example.org/",
            "Open Paint then open unknown project in Antigravity", "Open Antigravity then open lead project in VS Code" })
        {
            await Ask(phrase);
            Check(recorder.Done.Count == 0 && host.Current.PendingApprovalId == null && writer.Last == null,
                "no partial or untrusted editor launch for " + phrase);
        }
        await Ask("How do I open the Lilt project in Antigravity?");
        Check(writer.Last != null && recorder.Done.Count == 0, "question stays in chat");
        await Ask("Do not open Antigravity and open the Lilt project.");
        Check(recorder.Done.Count == 0, "negative request cannot launch editor");
        await Ask("Open Notepad and write " + EditorRequest);
        Check(recorder.Done.Count == 0 && recorder.Drafts.Single() == EditorRequest, "note contents stay literal");
        await host.RunAsync(new(Request.SaveRoutine, new Routine("Untrusted path",
            [new(openWorkspace, "../another.code-workspace")])), default);
        Check(host.Current.Routines.Count == 0, "no workspace arguments in saved steps");
        await host.RunAsync(new(Request.SendPrompt, new AssistantInput(EditorRequest, "", "")), default);
        Check(host.Current.PendingApprovalId != null && recorder.Done.Count == 0 &&
            host.Current.Conversation.Contains(openWorkspace), "explicit review shows the combined action");
    }

    // Opt-in. Only open the workspace belonging to this installed development
    // build. Do not accept a trust dialog, run an agent, or read editor content.
    static async Task LiveEditor(string folder)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(folder, "Models"), http);
        var device = new Fixture();
        var writer = new TestWriter();
        using var host = new Host(new LocalStore(folder), models, device, device, device, new Immediate(), writer);
        static bool WorkspaceVisible()
        {
            bool found = false;
            foreach (var process in Process.GetProcessesByName("Antigravity IDE"))
                using (process)
                    try
                    {
                        found |= process.MainWindowHandle != IntPtr.Zero && process.Responding &&
                            process.MainWindowTitle.Contains("Lilt", StringComparison.OrdinalIgnoreCase);
                    }
                    catch (InvalidOperationException) { }
            return found;
        }
        Check(!WorkspaceVisible(), "workspace already visible, skip live test");
        await host.RunAsync(new(Request.AskAssistant, new AssistantInput(EditorRequest, "", "")), default);
        Console.WriteLine(host.Current.TaskInfo);
        Check(host.Current.TaskInfo.Contains("Lilt.code-workspace") && writer.Last == null &&
            host.Current.PendingApprovalId == null, "IDE launch with the Lilt workspace");
        for (int i = 0; i < 100; i++)
        {
            if (WorkspaceVisible())
            {
                Console.WriteLine("Verified a responding Antigravity IDE window for Lilt.");
                return;
            }
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Could not confirm the Lilt workspace window. Check for a first-run prompt.");
    }
}
