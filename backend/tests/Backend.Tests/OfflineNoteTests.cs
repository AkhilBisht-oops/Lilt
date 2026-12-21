using System.IO;
using System.Net.Http;
using Voice.Speech;
using System.Text;
using DesktopUI;
using Voice.App;
using Voice.Contracts;
using Voice.Core;

namespace Backend.Tests;

static partial class Program
{
    sealed class NoteModel(Func<string, Task<string>> run) : INoteCleaner
    {
        public int Calls;
        public Task<string> CleanAsync(string input, CancellationToken ct) { Calls++; return run(input); }
    }

    static readonly string[] NotesSamples =
    [
        "um कल Priya Sharma को 10:30 AM पर call करना",
        "Aman Kumar चौबे को ₹1,250.50 भेजने हैं Friday तक",
        "Akhil से meeting 21/12/2026 को है reference ID AX-007",
        "राहुल का phone +91 90000 12345 है",
        "kal Riya se 5 baje मिलना है"
    ];

    static async Task NoteChecks(string folder)
    {
        foreach (var phrase in NotesSamples)
        {
            Check(NoteValidator.Accept(phrase, phrase + "।"), "retain mixed speech");
            Check(!NoteValidator.Accept(phrase, phrase + " 90"), "reject invented number");
            Check(!NoteValidator.Accept(phrase, "Here is your note " + phrase), "reject wrappers");
        }
        foreach (var (raw, drift) in new[] {
            ("₹1,000", "₹1000"), ("Akhil", "Aman"), ("कल", "kal"), ("+91 55", "91 55"),
            ("12:30", "1230"), ("Riya", "रीया"), ("1.24", "1.42"), ("०९", "09"),
            ("No change", "change"), ("25%", "25"), ("₹200", "$200"), ("-12", "12"),
            ("ID 007", "ID 7"), ("call me", "call\nme"), ("06/09/2026", "09/06/2026"),
            ("Amar Akhil", "Akhil Amar"), ("meet", ""), ("hi", "  "), ("1.2", "1 2") })
            Check(!NoteValidator.Accept(raw, drift), "reject altered content");
        const string cleaned = "कल Priya Sharma को 10:30 AM पर call करना।";
        var rawText = NotesSamples[0];
        Check(NoteValidator.Accept(rawText, cleaned), "punctuation and hesitation cleanup");
        Check(NoteValidator.Finish("कल  मिलना है") == "कल मिलना है।" &&
            NoteValidator.Finish("Call Sam") == "Call Sam." && NoteValidator.Finish("ID 007") == "ID 007",
            "punctuation and spaces without changing identifiers");
        var source = new Fixture { Pending = new() };
        source.Pending.SetResult(rawText);
        int remembered = 0;
        using var speech = new Dictation(source, source, source, source, _ => remembered++, new Immediate());
        State? completed = null;
        speech.Changed += s => { if (s.Stage == Stage.Completed) completed = s; };
        var options = NoteCoordinator.CaptureOptions(Config with { WritingMode = "Intelligent", DetectSilence = true });
        Check(options is { Language: "Hinglish", Rules.Length: 0, DetectSilence: false, WritingMode: "Verbatim" } &&
            options.Model == Models.Tara.Name && Config.Language == "English", "separate Tara options");
        Check(NoteCoordinator.CaptureOptions(Config with { Language = Models.Roman }).Language == Models.Roman, "Roman preference");
        await speech.StartAsync(options, Destination.Note, null, default);
        await speech.StopAsync(default);
        Check(completed?.Text == rawText && completed.Target == Destination.Note && speech.Current.Text == "" &&
            remembered == 0 && source.Inserted == 0 && !speech.UneditedAssistantSpeech, "no insertion, chat or history");
        var path = Path.Combine(folder, "NoteTest");
        using (var db = new LocalStore(path))
        {
            var model = new NoteModel(_ => Task.FromResult(cleaned));
            var notes = new NoteCoordinator(model, db, source);
            notes.CaptureTarget();
            await notes.PrepareAsync(rawText, false);
            var first = notes.Pending!;
            Check(first.Original == rawText && first.Text == cleaned && first.Warning == "" &&
                source.Inserted == 0 && db.RecentNotes().Count == 0, "preview alone has no effects");
            Check(notes.Decide(Guid.NewGuid(), NoteDecision.Save, cleaned) != "", "reject stale id");
            Check(notes.Decide(first.Id, NoteDecision.Save, "") != "", "reject empty edit");
            Check(notes.Decide(first.Id, NoteDecision.Discard, "") == "" && !notes.Active, "discard");
            Check(notes.Decide(first.Id, NoteDecision.Paste, cleaned) != "" && source.Inserted == 0, "discarded draft cannot paste");
            notes.CaptureTarget();
            await notes.PrepareAsync(rawText, false);
            var paste = notes.Pending!.Id;
            Check(notes.Decide(paste, NoteDecision.Paste, cleaned) == "" && source.Inserted == 1 && db.RecentNotes().Count == 0,
                "confirmed paste does not save");
            Check(notes.Decide(paste, NoteDecision.Paste, cleaned) != "" && source.Inserted == 1, "no duplicate paste");
            source.SameFocus = false;
            notes.CaptureTarget();
            await notes.PrepareAsync(rawText, false);
            var final = notes.Pending!.Id;
            Check(notes.Decide(final, NoteDecision.Paste, cleaned) != "" && notes.Active, "changed target fails closed");
            source.SameFocus = true;
            Check(notes.Decide(final, NoteDecision.Paste, cleaned) != "" && source.Inserted == 1, "no uncertain retry");
            Check(notes.Decide(final, NoteDecision.Save, "Edited " + cleaned) == "" && source.Inserted == 1, "explicit save only");
            Check(notes.Decide(final, NoteDecision.Save, cleaned) != "", "no duplicate save");
            await notes.PrepareAsync(rawText, true);
            Check(notes.Pending!.Text == rawText && model.Calls == 3, "uncertain speech bypasses generation");
            notes.Cancel();
            var wait = new TaskCompletionSource<string>();
            var late = new NoteCoordinator(new NoteModel(_ => wait.Task), db, source);
            var pending = late.PrepareAsync(rawText, false);
            late.Cancel(); wait.SetResult(cleaned); await pending;
            Check(!late.Active && late.Pending == null, "ignore late model response after cancellation");
            using var missing = new NotesRuntime(path);
            foreach (INoteCleaner bad in new INoteCleaner[] { missing, new NoteModel(_ => throw new TimeoutException()),
                new NoteModel(_ => throw new InvalidDataException()), new NoteModel(_ => Task.FromResult("send to Paul")),
                new NoteModel(_ => Task.FromResult("")) })
            {
                var fallback = new NoteCoordinator(bad, db, source);
                await fallback.PrepareAsync(rawText, false);
                Check(fallback.Pending is { Warning.Length: > 0 } d && d.Text == rawText &&
                    d.Original == rawText && source.Inserted == 1, "exact raw fallback without effects");
            }
            Check(db.Read() == null, "notes independent of profile and history");
        }
        using (var reopened = new LocalStore(path))
        {
            Check(reopened.RecentNotes().Single().Text == "Edited " + cleaned, "only approved edit after restart");
        }
        string file = Path.Combine(path, "voice.db");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("Priya"), "no cleartext content on disk");
        File.Delete(file);
        Directory.Delete(path);
    }

    static async Task NoteSpeechCheck(string folder, string profile, string clips)
    {
        var network = new ModelTraffic { Offline = true };
        using var http = new HttpClient(network);
        using var models = new Models(Path.Combine(profile, "Models"), http);
        var input = new Fixture();
        var engine = new WindowsSpeech();
        var shortcut = new ShortcutProbe();
        var db = new LocalStore(folder);
        new Profile { Ready = true, DeviceId = "id" }.Write(db);
        using var host = new Host(db, models, input, engine, input, new Immediate())
            { Shortcut = new ShortcutProbe(), NoteShortcut = shortcut };
        await host.InitializeAsync(default);
        Check(shortcut.Registrations == 1 && !shortcut.Hold, "registered dedicated toggle");
        var before = host.Current.Options;
        var (clip, reference) = ReadHiacc(clips, 4);
        input.Playback = LiveAudio(clip);
        TaskCompletionSource<NoteDraft> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Notes.Ready += d => ready.TrySetResult(d);
        await host.OnNoteShortcutAsync();
        Check(host.Activity is { Recording: true, Target: CaptureTarget.Note }, "shortcut starts note capture");
        await host.OnShortcutAsync();
        Check(host.Activity.Recording, "ordinary dictation key cannot stop a note");
        await host.OnNoteShortcutAsync();
        Check(host.Activity.Phase is Phase.Processing or Phase.Completed, "speech service returned text");
        var draft = await ready.Task.WaitAsync(TimeSpan.FromSeconds(80));
        Console.WriteLine($"Tara reference edits {MixedEdits(reference, draft.Original)}/{Words(reference).Length} · {engine.TaraDevice}");
        Console.WriteLine($"Public speech preview · {draft.Text} {draft.Warning}");
        Check(draft.Original.Any(char.IsAsciiLetter) && draft.Original.Any(c => c >= '\u0905' && c <= '\u0939') &&
            NoteValidator.Accept(draft.Original, draft.Text), "mixed speech preserved in preview");
        Check(before == host.Current.Options && host.Activity.Text == "" && host.Current.History.Count == 0 &&
            input.Inserted == 0 && db.RecentNotes().Count == 0 && network.Blocked == 0, "no history, effects, settings change or downloads");
        host.Notes.Decide(draft.Id, NoteDecision.Discard, "");
        Check(!host.Notes.Active, "discard after recognition");
        Array.Clear(clip);
        Array.Clear(input.Playback);
        Console.WriteLine($"{checks} public speech checks passed.");
    }

    static async Task NoteModelChecks(string folder, string profile)
    {
        await NoteChecks(folder);
        using var runtime = new NotesRuntime(profile);
        int accepted = 0;
        foreach (var raw in NotesSamples)
        {
            string candidate = await runtime.CleanAsync(raw, default);
            var coordinator = new NoteCoordinator(new NoteModel(_ => Task.FromResult(candidate)), null, new Fixture());
            await coordinator.PrepareAsync(raw, false);
            var draft = coordinator.Pending!;
            Check(NoteValidator.Accept(raw, draft.Text), "names, numbers and script survive");
            if (draft.Warning == "") accepted++;
            Console.WriteLine($"Synthetic preview • {draft.Text} {draft.Warning}");
            if (draft.Warning.Length > 0) Console.WriteLine($"Rejected synthetic result • {candidate}");
        }
        Check(accepted > 0, "at least one cleaned model result");
        Console.WriteLine($"{checks} checks passed. Accepted {accepted}/{NotesSamples.Length} model outputs.");
    }
}
