using System.IO;
using System.Net.Http;
using DesktopUI;
using Voice.App;
using Voice.Core;
using Voice.Speech;

namespace Backend.Tests;

static partial class Program
{
    sealed class FakeWindows : IWindowControl
    {
        public AppWindow[] Matches = [new("Notepad", 12, 100, 1234)];
        public string Mode = "Restore";
        public int Changes;
        public AppWindow[] Find(string app) => Matches.Where(w => w.App == app).ToArray();
        public string State(AppWindow w) => Matches.Contains(w) ? Mode : throw new IOException();
        public Task ChangeAsync(AppWindow w, string state, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _ = State(w);
            Changes++; Mode = state;
            return Task.CompletedTask;
        }
    }

    // Only use public or synthetic fixtures, 16 kHz mono signed PCM, never a microphone.
    static async Task AgentVoiceChecks(string folder, string root, string sounds)
    {
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(root, "Models"), http);
        var input = new Fixture();
        var speech = new WindowsSpeech();
        var actions = new ActionRecorder();
        using var host = new Host(new LocalStore(folder), models, input, speech, input, new Immediate(),
            new TestWriter { Installed = false }, actions, new FakeWindows());
        await host.InitializeAsync(default);
        await host.RunAsync(new(Request.SaveRoutine, new Routine("Work mode", [new("Open Calculator", ""), new("Open Paint", "")])), default);
        string[][] expected = [["Open Notepad", "Open Calculator"], ["Open Calculator", "Open Paint"],
            ["Maximize Notepad"], ["Open Paint", "Open Calculator"], ["Local reminder in 10 min"]];
        int total = 0, matched = 0;
        foreach (string language in new[] { "English", "Hinglish", Models.Roman })
        {
            await host.RunAsync(new(Request.Apply, host.Current.Options with { Model = Models.Tara.Name, Language = language,
                WritingMode = "Intelligent", Performance = "Balanced" }), default);
            for (int voice = 0; voice < 2; voice++)
            for (int i = 0; i < expected.Length; i++)
            {
                string path = Path.Combine(sounds, $"{voice}-{i}.pcm");
                if (!File.Exists(path) && voice == 1) continue;
                byte[] pcm = File.ReadAllBytes(path);
                input.Playback = Enumerable.Range(0, pcm.Length / 2).Select(n => BitConverter.ToInt16(pcm, 2 * n) / 32768f).ToArray();
                await host.RunAsync(new(Request.Start, CaptureTarget.AssistantPrompt), default);
                await host.RunAsync(new(Request.Stop), default);
                Check(host.Current.PendingApprovalId == null && input.Inserted == 0 && host.Current.History.Count == 0 &&
                    host.Activity.Target == CaptureTarget.AssistantPrompt, "spoken command awaits submission");
                string transcript = host.Activity.Text;
                await host.RunAsync(new(Request.SendPrompt, new AssistantInput(transcript, "", "")), default);
                string[] steps = host.Current.Conversation.Split('\n');
                bool correct = host.Current.PendingApprovalId != null && steps.Length == expected[i].Length &&
                    steps.Zip(expected[i]).All(p => p.First.Contains(p.Second, StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"{language} {voice}-{i} {(correct ? "ok" : "miss")} {transcript}");
                total++;
                if (correct) matched++;
                await host.RunAsync(new(Request.CancelTask), default);
                Array.Clear(pcm); Array.Clear(input.Playback); input.Playback = null;
            }
        }
        Console.WriteLine($"Recognized {matched}/{total} synthetic plans");
        Check(total >= 15 && matched == total && actions.Done.Count == 0 && host.Current.Reminders.Count == 0,
            "synthetic agent plans verified without running them");
    }

    static async Task AutomationChecks(string folder)
    {
        var root = Path.Combine(folder, "Automation");
        using var http = new HttpClient(new ModelTraffic { Offline = true });
        using var models = new Models(Path.Combine(root, "Models"), http);
        var input = new Fixture();
        var actions = new ActionRecorder();
        var windows = new FakeWindows();
        var writer = new TestWriter();
        using (var host = new Host(new LocalStore(root), models, input, input, input, new Immediate(), writer, actions, windows))
        {
            Task<string> Run(Request action, object? data = null) => host.RunAsync(new(action, data), default);
            async Task<AssistantApproval> Prepare(string instruction, string source = "")
            {
                var command = new AssistantInput(instruction, source, "");
                await Run(Request.SendPrompt, command);
                return new(host.Current.PendingApprovalId ?? throw new Exception("No preview for " + instruction), command);
            }
            async Task Block(string instruction, string source = "")
            {
                int before = actions.Done.Count;
                await Run(Request.SendPrompt, new AssistantInput(instruction, source, ""));
                Check(host.Current.PendingApprovalId == null && actions.Done.Count == before, "reject " + instruction);
            }
            await host.InitializeAsync(default);
            Check(host.Current.Steps.Contains("Open Paint") && host.Current.Enabled.Contains(Request.Undo), "agent actions visible");
            var arithmetic = await Prepare(CalculatorPrompt);
            Check(host.Current.Conversation.Contains("5 × 100 × 60 = 30,000") &&
                writer.Last == null, "spoken arithmetic routes to Calculator without the writer");
            var refused = await Run(Request.SubmitSpeech, arithmetic.Input);
            Check(refused.Contains("Check what I heard") && host.Current.PendingApprovalId == arithmetic.Id,
                "no action from a fabricated recording");
            await Run(Request.CancelTask);
            foreach (var command in new[] { "Calculate five multiplied by one hundred times sixty.",
                "Could you please open the calculator and calculate 5 x 100 x 60?",
                "Calculate ५ गुना १०० गुना ६०।", "Open Calculator then calculate 5*100*60" })
            {
                await Prepare(command);
                Check(host.Current.Conversation.Contains("5 × 100 × 60 = 30,000"), "equivalent calculator phrase");
            }
            foreach (var (words, keys, expected) in new[] {
                (RepeatedCalculator, LongProduct, 383980746240m),
                ("a open calculator and calculator five multiply by seventy-six multiply by sixty-eight multiply by fifty-four multiply by thirty-six multiply by ninety-eight multiply by seventy-eight", LongProduct, 383980746240m),
                ("अ: open calculator and calculator 5 times 76 times 68 times 54 times 36 times 98 times 78।", LongProduct, 383980746240m),
                ("Uh, please open Calculator and calculate thirty thousand divided by six.", "30000/6", 5000m),
                (ShowNumber, "30000", 30000m),
                ("Display 30,000 in Calculator.", "30000", 30000m),
                ("Um, open the calculator and show me the number 30 thousand.", "30000", 30000m),
                ("Open Calculator and enter thirty-one thousand two hundred and six", "31206", 31206m),
                ("Open calculator and show one million six thousand and seven", "1006007", 1006007m),
                ("Calculator kholo aur display ३००००।", "30000", 30000m)
            })
            {
                await Prepare(words);
                Check(writer.Last == null && host.Current.Conversation.Contains(new Calculation(keys, expected).Display),
                    "fully parsed Calculator command " + words);
            }
            await Prepare("Open Calculator and display thirty thousand then launch Paint");
            Check(host.Current.Conversation.Contains("30,000") && host.Current.Conversation.Contains("2.  Open Paint"),
                "valid action after a complete calculation");
            await Block("Open Calculator and display thirty thousand then delete files");
            await Block("Open Calculator and display one thousand thousand");
            await Block("Uh, open Calculator and calculator 5 times");
            await Block("Open Calculator and display the number");
            await Block("Open calculator and display three thousand and");
            await Block("Open calculator and display one million two billion");
            await Block("Open calculator and display five thousand apples");
            await Prepare("Calculate 1.25 plus 7 minus 3.");
            Check(host.Current.Conversation.Contains("= 5.25"), "decimal arithmetic");
            await Prepare("Calculate 100 divided by 2.");
            Check(host.Current.Conversation.Contains("= 50"), "division");
            await Block("Calculate 1 / 0");
            await Block("Calculate 1+2 and delete files");
            await Block("Calculate 2 plus 3 times 5");
            await Block("Calculate 999999999999999 times 999999999999999");
            await Block("Calculate 5 * 100 arbitrary text");
            await Block("Run the command.");
            await Prepare("Can you open the calculator?");
            Check(host.Current.ApprovalLabel == "Open app", "polite command with article");
            await Prepare("Open the file explorer.");
            Check(host.Current.PendingApprovalId != null, "explicit review leaves the plan pending");
            var pauses = new SilenceGate();
            Check(!pauses.EndOfRequest(0, TimeSpan.FromSeconds(3)), "initial silence is never a request");
            for (int i = 0; i < 4; i++) pauses.EndOfRequest(.1, TimeSpan.FromMilliseconds(3050 + i * 50));
            Check(!pauses.EndOfRequest(.005, TimeSpan.FromSeconds(4.4)), "short pause preserves the sentence");
            Check(pauses.EndOfRequest(.005, TimeSpan.FromSeconds(4.6)), "end of request above a low background hum");
            await Run(Request.CancelTask);
            var plan = await Prepare("Please open Notepad, then open Calculator.");
            Check(host.Current.IsPlan && host.Current.Conversation.Contains("2.  Open Calculator") && actions.Done.Count == 0, "review before launch");
            await Reject<InvalidOperationException>(() => Run(Request.Authorise, plan with { Input = plan.Input with { Source = "changed" } }),
                "prevent changed command");
            await Run(Request.Authorise, plan);
            Check(actions.Done.Select(s => s.Effect).SequenceEqual(new[] { AssistantEffect.Notepad, AssistantEffect.Calculator }), "execution order");
            Check(host.Current.TaskPercent == null && host.Current.RoutineLog.Contains("Completed"), "completed activity");
            await Reject<InvalidOperationException>(() => Run(Request.Authorise, plan), "reject duplicate plan approval");
            await Block("Open Notepad then send a message");
            await Block("Open Calculator then open cmd.exe");
            await Block("Open Notepad with a file");
            await Block("Run a routine that does not exist");
            await Block("Open Paint then wait 70 seconds");
            await Block("Open Calculator and Paint", "do not mix");
            await Block(string.Join(" then ", Enumerable.Repeat("open Paint", 9)));
            await Block("run https://example.org");
            await Block("Open Notepad then maximize it");
            var other = await Prepare("Notepad kholo phir calculator kholo!");
            Check(host.Current.Conversation.Contains("2.  Open Calculator"), "Hinglish sequence");
            var hindi = await Prepare("नोटपैड खोलो और फिर पेंट खोलो।");
            Check(host.Current.Conversation.Contains("2.  Open Paint"), "Hindi sequence");
            await Reject<InvalidOperationException>(() => Run(Request.Authorise, other), "new plan replaces old");
            await Run(Request.CancelTask);
            await Reject<InvalidOperationException>(() => Run(Request.Authorise, hindi), "discarded plan");
            var macro = new Routine("Work mode", [new("Open Calculator", ""), new("Open Paint", "")]);
            await Run(Request.SaveRoutine, macro);
            macro.Steps[0] = new("Unknown", "");
            await Run(Request.TestRoutine, "Work mode");
            Check(actions.Done.Count == 2 && host.Current.DryRun.Contains("Open Calculator") && host.Current.PendingApprovalId == null,
                "test without execution and no mutable saved steps");
            await Run(Request.SaveRoutine, new Routine("WORK MODE", [new("Open Notepad", "")]));
            Check(host.Current.Routines.Count == 1, "reject duplicate trigger");
            foreach (var step in new[] { new StepDraft("Run script", ""), new("Open website","file:///C:/notes"),
                new("Open website","https://user:password@example.org"), new("Open website","https://example.org/?token=foo"),
                new("Open Notepad", "extra"), new("Maximize","browser") })
            {
                await Run(Request.SaveRoutine, new Routine("Blocked", [step]));
                Check(!host.Current.Routines.Contains("Blocked"), "blocked routine step");
            }
            var saved = await Prepare("Run work mode.");
            await Run(Request.Authorise, saved);
            Check(actions.Done.Count == 4 && actions.Done.Last().Effect == AssistantEffect.Paint, "run saved command");
            await Run(Request.SaveRoutine, new Routine("Research", [new("Open website","https://example.org/guide")]));
            var website = await Prepare("Run Research");
            Check(host.Current.Conversation.Contains("https://example.org/guide"), "display exact destination");
            await Run(Request.Authorise, website);
            Check(actions.Done.Last().Effect == AssistantEffect.Website && actions.Done.Last().Text == "https://example.org/guide",
                "saved browser destination only");
            var pause = await Prepare("Open Calculator then wait three seconds then open Paint");
            var executing = Run(Request.Authorise, pause);
            while (host.Current.TaskPercent == 0 && !executing.IsCompleted) await Task.Delay(25);
            await Run(Request.CancelTask);
            await executing;
            Check(actions.Done.Count == 6 && host.Current.TaskInfo.Contains("Stopped after 1") && !host.Active, "cancel between steps");
            actions.Fail = true;
            var fail = await Prepare("open notepad and calculator");
            await Run(Request.Authorise, fail);
            actions.Fail = false;
            Check(actions.Done.Count == 6 && host.Current.TaskInfo.Contains("Stopped at step 1"), "stop after failure");
            var resize = await Prepare("Maximize Notepad");
            await Run(Request.Authorise, resize);
            Check(windows.Mode == "Maximize" && host.Current.UndoLabel != "", "resize one reviewed app");
            await Run(Request.Undo, "stale");
            Check(windows.Mode == "Maximize" && host.Current.UndoId != "", "stale undo rejected");
            await Run(Request.Undo, host.Current.UndoId);
            Check(windows.Mode == "Restore" && host.Current.UndoLabel == "", "undo window state once");
            var stale = await Prepare("Minimize Notepad then open Paint");
            windows.Matches = [windows.Matches[0] with { Started = 9000 }];
            await Run(Request.Authorise, stale);
            Check(windows.Changes == 2 && actions.Done.Count == 6, "refuse a replaced window and skip remaining steps");
            windows.Matches = [windows.Matches[0], windows.Matches[0] with { Handle = 13 }];
            await Block("Maximize Notepad");
            await Block("Shorten this then copy it");
            writer.Result = "Open Calculator then open Paint";
            var draft = await Prepare("Shorten this then save as a note", "Private sample");
            Check(host.Current.PlanText == writer.Result && host.Current.Conversation.Contains(".txt"), "review generated note and path");
            await Run(Request.Authorise, draft);
            Check(actions.Done.Count == 7 && actions.Done.Last().Effect == AssistantEffect.Note &&
                actions.Done.Last().Text == writer.Result, "writing result stays data");
            var note = await Prepare("Save note meet Alex then open Paint");
            Check(!host.Current.IsPlan && host.Current.Conversation.EndsWith("open Paint"), "do not parse note content");
            var alarm = await Prepare("open calculator then remind me in ten minutes to call Alex and Mira");
            Check(host.Current.Reminders.Count == 0, "no early reminder");
            await Run(Request.Authorise, alarm);
            Check(host.Current.Reminders.Single().Text == "call Alex and Mira" && !host.Current.RoutineLog.Contains("Alex"), "reminder text private");
            var literal = await Prepare("Open Notepad and type get milk then open Paint.");
            Check(host.Current.Conversation.Contains("get milk then open Paint.") &&
                host.Current.Conversation.Contains("2.  Open new note in Notepad"), "review both file creation and application");
            int before = actions.Done.Count;
            await Run(Request.Authorise, literal);
            Check(actions.Done.Count == before + 2 && actions.Done[^2].Effect == AssistantEffect.Note &&
                actions.Done[^1].Effect == AssistantEffect.OpenNote && actions.Done[^1].Id == actions.Done[^2].Id &&
                actions.Done[^2].Text == "get milk then open Paint.", "only open the file created by this pair");
            await Block("Open new note in Notepad");
            await Block("Open Notepad and write this");
            await Block("Close Paint");
            var file = await Prepare("Save note then open it in Notepad", "Hello there");
            Check(host.Current.PlanText == "Hello there" && host.Current.IsPlan, "review source text before creating a note");
            await Run(Request.CancelTask);
            await Run(Request.SaveRoutine, new Routine("Email review",
                [new("Draft email", ""), new("Save note", ""), new("Open new note in Notepad", "")]));
            var mail = await Prepare("Run email review", "Please confirm a meeting at six.");
            Check(host.Current.PlanText == writer.Result && host.Current.Conversation.Contains("3.  Open new note in Notepad"),
                "email draft is text and cannot add steps");
            await Run(Request.RemoveRoutine, "Email review");
            await Reject<InvalidOperationException>(() => Run(Request.Authorise, mail), "removing routine invalidates its approval");
            await Run(Request.ClearActivity);
            Check(host.Current.RoutineLog == "", "clear session activity");
        }
        using (var db = new LocalStore(root))
        {
            var saved = Profile.Read(db);
            Check(saved.Routines.Length == 2 && saved.Reminders.Length == 1 && saved.History.Length == 0, "persist explicit routines only");
            (saved with { Reminders = [saved.Reminders[0] with { Due = DateTimeOffset.UtcNow.AddMinutes(-1) }] }).Write(db);
        }
        using (var reopened = new Host(new LocalStore(root), models, input, input, input, new Immediate(), writer, actions, windows))
        {
            int notices = 0;
            reopened.OpenWindow = () => notices++;
            reopened.RefreshAvailability(); reopened.RefreshAvailability();
            Check(notices == 1 && reopened.Current.ReminderMessage.Contains("Alex"), "overdue local reminder restored once");
            await reopened.RunAsync(new(Request.DismissReminder, reopened.Current.ReminderId), default);
            Check(reopened.Current.Reminders.Count == 0, "dismiss reminder");
            await reopened.RunAsync(new(Request.RemoveRoutine, "Work mode"), default);
            Check(reopened.Current.Routines.Count == 1, "remove saved command");
            await reopened.RunAsync(new(Request.ClearLocal), default);
            Check(reopened.Current.Routines.Count == 0 && reopened.Current.Reminders.Count == 0, "reset personal agent");
        }
        File.Delete(Path.Combine(root, "voice.db"));
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
    }
}
