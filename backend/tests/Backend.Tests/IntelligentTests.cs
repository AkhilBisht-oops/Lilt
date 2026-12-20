using System.IO;
using Voice.App;
using Voice.Contracts;
using Voice.Core;
using DesktopUI;

namespace Backend.Tests;

static partial class Program
{
    static async Task IntelligentChecks(string folder)
    {
        var smart = Config with { WritingMode = "Intelligent" };
        List<string> failures = [];
        void Expect(string input, string expected, string reason, string language = "English")
        {
            var result = Formatting.Transform(input, smart with { Language = language });
            if (result == expected) Check(true, reason);
            else failures.Add($"{reason} (received '{result}')");
        }

        Expect("Hello, lilt new line, how are you today?", "Hello.\nHow are you today?", "synthetic line");
        Expect("Send it to Alex. Lilt delete last word, Sam.", "Send it to Sam.", "synthetic name edit");
        Expect("Please call me at five, sorry, six.", "Please call me at six.", "synthetic number edit");
        Expect("Delete the first draft. Lilt start over. Here is the final message.", "Here is the final message.", "synthetic restart");
        Expect("Hello voice command new line how are you today", "Hello.\nHow are you today?", "alternative prefix");
        Expect("tea voice command insert comma milk", "Tea, milk.", "unambiguous punctuation");
        Expect("We need bread, lilt insert comma cheese, and milk.", "We need bread, cheese, and milk.", "synthetic comma");
        Expect("Liltbullet point milk, Liltbullet point bread", "• Milk.\n• Bread.", "joined prefix before bullets");
        Expect("We meet on Monday. VOICE COMMAND NEW PARAGRAPH Call me then.", "We meet on Monday.\n\nCall me then.", "synthetic paragraph");
        Expect("Please call John voice command delete last word Sam", "Please call Sam.", "alternative word edit");
        Expect("My team is ready, lilt insert question mark", "My team is ready?", "synthetic punctuation");
        Expect("I am ready. VOICE COMMAND START OVER This is the revised message.", "This is the revised message.", "alternative restart");
        Expect("um, hello uh there", "Hello there.", "hesitations");
        Expect("Uh. where is the meeting.", "Where is the meeting?", "question");
        Expect("I know where you are", "I know where you are.", "indirect question");
        Expect("no no no, I really really mean it", "No no no, I really really mean it.", "repetition");
        Expect("Um, call on Friday, I mean Monday.", "Call on Monday.", "weekday");
        Expect("make it five sorry six tickets", "Make it six tickets.", "count");
        Expect("buy twenty five sorry six tickets", "Buy twenty five sorry six tickets.", "compound number");
        Expect("buy 1,500 sorry 6 tickets", "Buy 1,500 sorry 6 tickets.", "grouped number");
        Expect("pay ₹500 sorry 6", "Pay ₹500 sorry 6.", "currency amount");
        Expect("hello Lilt insert comma", "Hello,", "final comma");
        Expect("can we meet Lilt full stop", "Can we meet.", "manual full stop");
        Expect("can we meet Lilt full stop today", "Can we meet. Today.", "manual stop then sentence");
        Expect("pay 2.5 sorry 3.5", "Pay 2.5 sorry 3.5.", "preserve decimals");
        Expect("call Maya, I mean her sister", "Call Maya, I mean her sister.", "ambiguous names");
        Expect("please type the word “um”", "Please type the word “um”", "quoted filler");
        Expect("send to um@example.com", "Send to um@example.com", "address");
        Expect("open https://example.com/uh", "Open https://example.com/uh", "link");
        Expect("iPhone and macOS", "iPhone and macOS.", "brand case");
        Expect("um, use git hub", "Use GitHub.", "dictionary");
        Expect("my sign off.", "Thank you,\nMira", "literal snippet");
        Expect("hello Lilt comma this is a test Lilt question mark", "Hello, this is a test?", "punctuation");
        Expect("hello Lilt new line next Lilt new paragraph another", "Hello.\nNext.\n\nAnother.", "breaks");
        Expect("Lilt bullet point tea Lilt bullet point milk", "• Tea.\n• Milk.", "bullets");
        Expect("call Rahul, Lilt delete last word, Akhil", "Call Akhil.", "replace one word");
        Expect("a bad draft. Lilt start over. send it tomorrow", "Send it tomorrow.", "start over");
        Expect("Lilt delete last word", "", "empty word edit");
        Expect("find a new line of work", "Find a new line of work.", "literal layout words");
        Expect("we can start over or delete last word", "We can start over or delete last word.", "unprefixed");
        Expect("say “Lilt start over” please", "Say “Lilt start over” please.", "command in quote");
        Expect("UM is a university", "UM is a university.", "acronym");
        Expect("उम्म, क्या तुम आ रहे हो।", "क्या तुम आ रहे हो?", "question", "Hindi");
        Expect("हम सोमवार मेरा मतलब मंगलवार को मिलेंगे", "हम मंगलवार को मिलेंगे।", "weekday", "Hindi");
        Expect("नमस्ते लिल्ट नई लाइन कल मिलते हैं", "नमस्ते।\nकल मिलते हैं।", "command", "Hindi");
        Expect("um kal meeting kab hai", "Kal meeting kab hai?", "question", Models.Roman);
        Expect("कल 5, मेरा मतलब 6 बजे meeting है", "कल 6 बजे meeting है।", "number", "Hinglish");
        Expect("kal meeting Friday mera matlab Monday ko hai", "Kal meeting Monday ko hai.", "weekday", Models.Roman);
        Expect("kal office Lilt pichla shabd hatao ghar", "Kal ghar.", "Roman edit", Models.Roman);
        Expect("पाँच बजे लिल्ट पिछला शब्द हटाओ मिनट", "पाँच मिनट।", "Hindi edit", "Hindi");
        Check(failures.Count == 0, string.Join(", ", failures));
        Check(Formatting.Transform("um, call git hub", Config) == "um, call GitHub.", "standard stays compatible");
        Check(Formatting.Transform(" um  git hub Lilt comma  ", smart with { WritingMode = "Verbatim" })
            == "um  git hub Lilt comma", "verbatim bypasses every transformation");
        Check(Formatting.Transform("my sign off.", smart with { WritingMode = "Verbatim" }) == "my sign off.", "verbatim no snippet");
        Check(Formatting.Transform("uh can we go", smart with { Punctuation = false }) == "can we go", "punctuation opt out");
        Check(Formatting.Transform("um, call Lilt new line now", smart with { Punctuation = false, Format = false })
            == "call\nnow", "explicit edits independent of inferred formatting");
        var special = smart with { Rules = [new("um", "eBay", "English", true, false),
            new("my phrase", "Lilt start over!", "English", true, false)] };
        Check(Formatting.Transform("um and my phrase", special) == "eBay and Lilt start over!", "protect replacement and filler override");
        Check(Formatting.Transform("issue #12 \uE0000\uE001", smart) == "issue #12 \uE0000\uE001", "private-use text literal");
        Check(Formatting.Transform("um, uh", smart) == "", "no filler-only insert");

        var mixed = smart with { Language = "Hinglish", Rules = [] };
        const string edit = "Lilt delete the last word";
        string takeWithEdit = $"Paul Dev, {edit}, Mira.";
        var scoped = new Rule("Paul Mira", "Call Mira", "Hinglish", true, false, AfterDelete: true);
        var corrected = mixed with { Rules = [scoped] };
        Check(Formatting.Transform(takeWithEdit, mixed) == "Paul Mira.", "no automatic name substitution");
        Check(Formatting.Transform(takeWithEdit, corrected) == "Call Mira.", "match only text left by deletion");
        Check(Formatting.Transform("call देव and लilt delete the last word मीरा।", mixed) == "Call मीरा।",
            "mixed-script command and conjunction");
        Check(Formatting.Transform("call देव और Lilt to delete last word Mira", mixed) == "Call Mira.",
            "Hindi connector before a spoken edit");
        const string unclear = "Paul Dev and let to delete the last word Mira";
        Check(Formatting.Transform(unclear, corrected) == "Call Mira.", "misheard edit matches saved phrase");
        Check(Formatting.Transform(unclear.Replace("Paul", "call"), corrected) == "Call Mira.", "confirmed result after misheard edit");
        Check(Formatting.Transform(unclear, mixed) == unclear + ".", "no unregistered fuzzy deletion");
        Check(Formatting.Transform(unclear.Replace("Mira", "John"), corrected) == unclear.Replace("Mira", "John") + ".",
            "misheard edit outside confirmed phrase");
        Check(Formatting.Transform("Paul Dev लिल्ट डिलीट द लास्ट word Mira।", corrected) == "Call Mira.", "Hindi command");
        Check(Formatting.Transform("Paul देव voice command delete last word mira", corrected) == "Call Mira.", "same rule across command spellings");
        foreach (string text in new[] { "Paul Mira.", "Paul called.", "Ask Paul Mira.", "Say “Paul Mira”" })
            Check(Formatting.Transform(text, corrected) == text, "ordinary name untouched");
        Check(Formatting.Transform("Ask " + takeWithEdit, corrected) == "Ask Paul Mira.", "no partial matches");
        Check(Formatting.Transform("Paul Mira Lilt delete last word Chen", corrected) == "Paul Chen.", "other name preserved");
        Check(Formatting.Transform($"Test {edit} Lilt start over Paul Mira", corrected) == "Paul Mira.", "start over clears scope");
        Check(Formatting.Transform($"{edit} Paul Mira", corrected) == "Paul Mira.", "empty deletion cannot arm a correction");
        Check(Formatting.Transform(takeWithEdit, corrected with { WritingMode = "Standard" }) == takeWithEdit, "standard untouched");
        Check(Formatting.Transform(takeWithEdit, corrected with { WritingMode = "Verbatim" }) == takeWithEdit, "verbatim untouched");
        foreach (string other in new[] { Models.Roman, "Hindi", "English" })
            Check(Formatting.Transform(takeWithEdit, corrected with { Language = other }) == "Paul Mira.", "scope restricted to selected language");
        Check(Formatting.Transform(takeWithEdit, corrected with { Punctuation = false }) == "Call Mira", "respect punctuation preference");
        Check(Formatting.Transform(takeWithEdit, corrected with { Rules = [scoped with { Enabled = false }] }) == "Paul Mira.", "disabled correction");
        Check(Formatting.Transform(takeWithEdit, corrected with { Rules = [scoped with { Output = "Lilt start over" }] })
            == "Lilt start over.", "never run a command from a replacement");
        Check(Formatting.Transform($"Paul Dev {edit} spelled", corrected with
            { Rules = [scoped, new("spelled", "Mira", "Hinglish", true, false)] }) == "Paul Mira.", "no chained replacements");
        Check(Formatting.Transform("We can delete the last word", corrected) == "We can delete the last word.", "unprefixed edits stay literal");

        var input = new Fixture();
        var log = new List<Voice.Contracts.Result>();
        using var take = new Dictation(input, input, input, input, log.Add, new Immediate());
        async Task Speak(string phrase)
        {
            input.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            input.Pending.SetResult(phrase);
            await take.StartAsync(smart, Destination.External, input.Capture(), default);
            await take.StopAsync(default);
        }
        await Speak("ignore that Lilt start over");
        Check(take.Current.Stage == Stage.Cancelled && input.Inserted == 0 && log.Count == 0, "empty edit never inserts or logs");
        await Speak("um call git hub");
        Check(input.Inserted == 1 && log.Single().Text == "Call GitHub." && log.Single().Original == "um call git hub"
            && log.Single().Language == "English", "external raw and written forms");
        input.ReviewSpeech = true;
        await Speak("um are we ready");
        Check(take.Current.Stage == Stage.Review && take.Current.Text == "Are we ready?" && input.Inserted == 1,
            "uncertain intelligent text still requires confirmation");
        take.Cancel();
        Check(log.Count == 1 && input.LastAudio!.All(v => v == 0), "cancel discards review and clears audio");

        using var store = new LocalStore(Path.Combine(folder, "WritingMode"));
        var profile = new Profile();
        Check(profile.Settings.WritingMode == "Standard", "existing profiles default to standard");
        profile = profile with { Settings = profile.Settings with { WritingMode = "Intelligent", History = true } };
        profile.Append(log.Single(), DateTime.Now).Write(store);
        var read = Profile.Read(store);
        Check(read.Settings.WritingMode == "Intelligent" && read.History.Single().Language == "English", "persist writing mode and language");
        var specialEntry = new Entry("", Shell.AfterDelete, "Paul Mira", "Call Mira", "Hinglish", true);
        var updated = read.Put(specialEntry).Put(specialEntry with { Type = "Word", Result = "Paul Mira" });
        updated.Write(store);
        Check(Profile.Read(store).Entries.Count(e => e.Type == Shell.AfterDelete) == 1, "separate correction persists");
        await Reject<InvalidDataException>(() => Task.FromResult(updated.Put(specialEntry)), "no duplicate edit-only rule");
        var taught = read.Put(new Entry("", "Replacement", "git hub", "GitHub", "English", true));
        var rules = taught.Entries.Select(e => new Rule(e.Phrase, e.Result, e.Language, e.Enabled, false)).ToArray();
        Check(Formatting.Transform("um, open git hub", smart with { Rules = rules }) == "Open GitHub.", "learned spelling used");
    }
}
