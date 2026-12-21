# Team A development record · 20 December 2026

**Status** · Integrated source and tests on `team-a/backend`. The separate preview remains simulated and the website is unchanged. No public release, installer, account integration, personal recordings or build artifacts were produced for distribution.

## Implemented

- Added [backend/Backend.slnx](../../backend/Backend.slnx), contracts, core processing, a native speech adapter, the Windows host and backend tests. [Build instructions](../../backend/README.md) cover the full and SDK-only configurations.
- Connected the host through [IPresentationHost](../../frontend/src/DesktopUI/ViewModels/Presentation.cs). The host coordinates model installation, recording, recognition, confirmation, tray actions, privacy settings, dictionary, snippets and usage. Future actions stay outside the enabled request set.
- Added the [Windows verification workflow](../../.github/workflows/verify-speech.yml). It has read-only repository permissions, a 12-minute timeout and no artifact upload. The push trigger is limited to changes to that workflow file on this branch.

## Evidence

| Check | Result and scope |
| --- | --- |
| [GitHub Actions run 50456676804](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50456676804) at [aae735c](https://github.com/AkhilBisht-oops/Lilt/commit/aae735cfcdaea6ddc177a5190683771502eb12a2) | Windows build with speech dependencies completed with zero warnings and errors. The first 56 checks passed. The optional public sample run passed 58 checks in total, including recognizing the word “country” with the verified multilingual model. |
| Follow-up local Windows build | After the CI run, the global shortcut was gated on setup completion, local reset now unregisters it, and a cancelled mutation is rejected. The SDK-only build passed 61 checks and the hidden host startup test exited with code 0. Local NuGet network access was blocked. These changes have not had a second hosted speech run. |
| Team B regression tests | 87 desktop preview checks passed. The production application references the WPF library only. The tests and preview remain separate. |

## Local Windows integration · 19 December 2026

The full Release build ran locally with the speech packages restored from a local NuGet feed. The workflow file was unchanged. The model, sample audio, app binaries and test profiles stay outside Git.

| Check | Observed result |
| --- | --- |
| Speech-enabled build | Zero errors and warnings. 111 checks passed with the public audio and local model. The hidden desktop startup check returned 0. |
| WPF setup | The production shell used a temporary profile, playback input and test shortcut registration. Missing-model blocking, import, sample transcription, shortcut collision and recovery, hold release, cancellation, pause and resume passed. |
| Offline speech | The [11-second public sample](https://github.com/ggml-org/whisper.cpp/blob/master/samples/jfk.wav) scored 0 edits across 22 normalized English words in each of three timed runs. Stop-to-result times were 2,038, 1,491 and 1,498 ms. Peak test process working set was 274.3 MiB. |
| Model access | Holding the verified model open reduced the observed start delay from 297–615 ms to 0–3 ms in playback fixtures. This excludes device startup and first-time verification. Blocking external writes, reinstall, removal and rejection of a corrupt replacement passed. |
| Interactive Windows checks | The test shortcut delivered `Hello नमस्ते` to two WPF fields and a Chrome input. Moving focus blocked delivery. Read-only and password boxes refused capture in WPF. Chrome blocked a switch to the password input. |
| Notepad | A keystroke-based run lost three Devanagari characters. After changing the verified editor to a single selection replacement, all 12 characters appeared in three consecutive runs. One Undo cleared each result. |
| Separate builds | The speech-disabled build passed 64 checks. The desktop preview passed its 87 offscreen checks. |

Counts overlap. The single English clip cannot predict recognition accuracy on other speech. The interactive test sends a fixed Unicode phrase and establishes text delivery only. No microphone was opened. No real messages or private documents were used as destinations.

## Offline Assistant · 20 December 2026

The Windows build now supports local drafting, translation, explanations, replies, saved style preferences and reviewed commands. See the [Assistant guide](../../backend/README.md#offline-assistant) for installation, examples, limits and privacy. Shared WPF changes are on this integration branch. [Team B’s progress record](TEAM_B_PROGRESS.md) covers the screen and preview checks.

- Added the `IAssistantService` contract, a local worker in `backend/src/App`, a pinned model installer, an approval handler and isolated tests. Dictation releases the writing worker before recognition. Writing releases the recognizer before using the local model. No language model output is interpreted as a command.
- A voice request returns to the instruction field for user review. No automatic transcript history or general file access. App launches use three fixed system executables. Notes require explicit confirmation, use unique UTF-8 files and never overwrite an existing path. Copying, saving or launching consumes the pending approval.
- The production host passed the public-audio Tara suite with 413 checks including private Assistant input. Two offline synthetic English voices exercised four commands in English, Hinglish and Hinglish (Roman) settings in a throwaway test harness. All 24 trials proposed the intended action without executing it. The name “Mira” was transcribed as “Myra” in each note. These English trials do not measure conversational Hinglish accuracy.
- Verification includes cancellation, edited inputs, stale approvals, late completions, disabled features, style resets and exact UTF-8 note handling. External programs were not actually launched and the system clipboard was left untouched during these checks.

The first verified Qwen3 run changed the timing of a Hindi message. Translation shortcuts now supply fixed bilingual examples, flag likely changes to numbers and calendar terms and convert existing Devanagari through Lilt's Roman spelling rules for Hinglish. Six short synthetic checks exercised shortening, Hindi and English translations, Roman conversion, a reply and an explanation. The first draft took 21.8 seconds on the local NVIDIA machine including verification and startup. Further short model calls took 0.6–1.5 seconds in that run. The remaining model checks rejected oversized input and cancelled an active draft. Exploratory prompts still showed incorrect Hindi and Hinglish meaning, weekday and name changes. Review all generated text. These examples are regression checks and do not measure general translation accuracy.

## Personal automation · 20 December 2026

- Integrated [voice commands and routines](../../backend/README.md#voice-commands-and-personal-routines) with the existing Assistant, Tara capture target and local profile. The offline parser accepts a limited grammar, maps exact phrases to supported operations and validates the whole sequence before approval. Writing can prepare text for later steps. Generated text never authorizes an operation.
- Added `backend/src/App/CommandParser.cs`, `Automation.cs` and `WindowControl.cs`. Updated the host, actions, profile, local updater and backend tests. Named routines, timed waits, draft review, new notes, opening the newly created note, clipboard replacement, local reminders, reviewed HTTPS destinations and app or window controls are available. App arguments are fixed except for the generated local note path. The earlier Assistant constraints on single launches have been expanded.
- Validation covered anonymous action history, duplicate triggers, malformed parameters, stale approvals, cancellation during a wait, failure before a later step, single-window identity, reminders across reopening, test-only previews and separation of generated text and action selection. A hidden single-window fixture verified native maximize, restore, minimize and restore calls with the identity check restricted to the test itself. Registration of the supported Windows app packages was checked locally. Real document windows, websites and the system clipboard were left untouched.
- The speech trial used two Windows synthetic English voices saying five phrases in English, Hinglish and Hinglish (Roman) modes. The 30 previews matched the expected action order without running the plans. The phrases were “Open Notepad then open Calculator”, “Run work mode”, “Maximize Notepad”, “Open Paint and Calculator” and “Remind me in ten minutes to take a break”. To repeat, pass `--agent-voice <profile> <directory>` to Backend.Tests with raw mono 16 kHz signed little-endian PCM files named `0-0.pcm` through `1-4.pcm` in voice and phrase order. These are English commands. Evaluate real bilingual speech separately.
- The production WPF integration test uses simulated dialog decisions and intercepted effects. Verify interactive launches, real app windows, assistive technology, multilingual speakers and reminder timing before release. Arbitrary folder search and unattended browser operations remain outside this build.

## Single-request Assistant · 20 December 2026

- The earlier version required separate recordings for the command and its approval. It also waited for manual submission of spoken questions. The production Assistant now takes a single utterance. It submits after 1.35 seconds of silence, cancels on a second tap and has independent silence detection. It bypasses dictionary and snippet expansion. Review low-confidence results in the request field before sending.
- The host consumes only the current Assistant transcript. It handles questions before parsing actions. Simple math questions use a bounded local calculation, other questions use the offline writing model. A model reply has no execution authority. Only complete supported local plans can start directly. Websites, files and clipboard effects require a preview and confirmation. Explicit review through Routines still works.
- `Backend.Tests --calculator-voice <profile> <directory>` exercises the microphone button and pause with real Tara and intercepted actions. Use only synthetic 16 kHz mono signed little-endian PCM, named `0-0.pcm` through `1-3.pcm`. The first index identifies the voice. The second selects “Open the calculator and calculate 5 multiply by 100 multiply by 60”, “How do I open the calculator?”, “What is photosynthesis?” or “What is five times one hundred times sixty?” in order. The suite runs in English, Hinglish and Roman Hinglish modes.
- The explicit `--assistant-live <profile> <directory>` check uses the same synthetic fixture directory with the installed Tara and Qwen models. It opens real Windows Calculator, verifies a result of 30,000 and checks that the knowledge question produces text without another action. `--calculator-live` exercises a typed request in isolation. Keep both live tests out of unattended runs. Physical microphones and native mixed-language phrasing need separate user testing.

## Calculator recognition and display · 20 December 2026

- The one-tap workflow previously routed an utterance with a leading hesitation to the writer and rejected a request to display a number. The parser now strips leading hesitation tokens, accepts a repeated “calculator” in place of “calculate” after an explicit Calculator launch, and requires the entire expression to parse. A display command must name Calculator. Single numbers are entered without pressing equals.
- The regular suite covers the two reported transcripts with simulated effects. The WPF flow also checks the pause, the single error message and the question-only path. The optional `Backend.Tests --calculator-examples-live` check opens two new Windows Calculator windows and verifies 383,980,746,240 and 30,000 respectively. It uses known transcripts and does not activate the microphone. For a separate Tara test, add two synthetic clips per voice to the `--calculator-voice` directory. Index 4 contains the multiplication chain with the repeated “calculator” and index 5 asks to display thirty thousand.

## Notebook and desktop actions · 20 December 2026

- Reproduced the previous rejection of “Open notebook”. App launch, note creation, lists and window control now resolve common English, Hindi and Hinglish names through `DesktopApps`. Extra apps use a fixed catalog of launch paths with no spoken arguments. The complete plan is checked before executing a prefix.
- One-tap note requests can write literal text to a new blank Notepad editor. Unverified targets fall back to the reviewed file path. Statements inside the note are never interpreted as additional commands.
- The optional `--notebook-live` check opens a real blank Notepad. The separate `--notebook-draft-live` check enters “Lilt test” in a new blank editor and leaves the unsaved draft open. For `--apps-voice <profile> <directory>` use synthetic mono 16 kHz signed little-endian PCM named `0-0.pcm` through `1-5.pcm`. The first index is the voice. The second selects “Open notebook”, “Please open the note book and then open Paint”, “Open notebook and write buy milk and call me tomorrow”, “How do I open notebook?”, “Open File Explorer and Settings” or “Open Google Chrome and Visual Studio Code”. The suite intercepts app launches and draft insertion. It measures command routing. Word-for-word accuracy needs a separate check.

## Multi-app commands and browser searches

- Reproduced “open Chrome and search ChatGPT।” failing on step two. The parser now combines a named browser and its query into one launch with a fixed HTTPS destination. Independent direct launches can overlap. Ordered requests, reviewed actions and saved routines retain their ordering.
- Run the backend test executable with `--multi-test` for isolated checks including blocked steps, URL encoding, two simultaneous launches, ordered launch barriers, cancellation and failures. The hosted desktop test adds speech and typed submissions, including uncertain recordings and questions.
- To extend `--apps-voice`, provide the original six recordings and indices 6 through 11 per synthetic voice. Use “Open Chrome and search Chat G P T”, “Open Chrome and Paint and Calculator at the same time”, “Open Google Chrome and search for weather and open Paint”, “Open Calculator and calculate five times six then open notebook”, “Open Chrome and Notepad and write test message” and “How do I open Chrome and search for weather?”.
- The two additional live checks are opt-in. With Notepad, Paint and Calculator closed, `--multi-live` opens them together and verifies 5 × 6 in Calculator. `--chrome-search-live` requests a real Google search for “ChatGPT” in Chrome. It checks the launch and browser process only. Verify page loading separately. These tests leave the windows open.

## Antigravity IDE and the Lilt workspace

- Added an IDE launch and a separate fixed Lilt workspace action. An adjacent launch of the same editor is folded into the workspace action. The installed development build looks for `Lilt.code-workspace` next to its own `backend` folder. No arbitrary file paths, scripts, flags, environment expansion or shell invocation are accepted.
- `--editor-test` checks the two observed transcripts, direct and ordered requests, questions, note text, malformed input and review mode with simulated launches. The desktop suite also covers voice and typed submission and low-confidence speech.
- `--editor-voice <profile> <clips>` uses the app speech harness and the five clip indices “Open Antigravity”, “Open Antigravity and open file of lead project in Antigravity”, “Open Antigravity and open file of lit project in Antigravity”, “Open the Lilt project in Antigravity” and “How do I open the Lilt project in Antigravity?”. Use one or two voices, each with mono 16 kHz signed little-endian PCM.
- `--editor-live` is opt-in. It opens the development workspace in the installed IDE and checks for a responding Lilt window. It leaves the IDE open and never accepts trust prompts.

## Follow-ups and local app suggestions

- The direct Assistant path can reuse one recent reply, revise or translate it and put it in an unsaved Notepad editor. The UI separates editing the next prompt from explicitly clearing context. The host treats all returned content as text.
- The assistant combines browser selection, site navigation and a search into a single URL. LinkedIn requests distinguish the home feed, messaging, jobs, contacts, notifications, profiles and topic searches. Explicit profile searches use People. Unqualified topics use general results. Profile selection and any sign-in stay in the browser. The short-lived follow-up context stores a destination only. The automated checks use synthetic names and intercept launches before any request leaves the machine.
- Each running host owns a bounded, in-memory conversation. Recent replies, earlier drafts, explicitly remembered notes and tool summaries can inform local chat. Typed and spoken turns share context. Revisit selects a reply without replaying its actions. No conversation fields are persisted in the profile. Clear chat or exit to start fresh.
- Run the memory checks in `--flow-test` against a test profile. They verify reference resolution, storage exclusion, restart and action boundaries. The `--model-tasks` fixture exercises explicit and implicit recall with the local model.
- Workspace requests can use the installed Qwen model to select a small set of tool identifiers. Only the identifiers supplied by the host are valid. The entire proposed set needs review before launch. Missing or malformed selections run nothing.
- Browser page selection uses a site-specific list from `BrowserPages.cs`. The host resolves and validates every page before launching any step. Model output can only select an offered identifier. Test the exact browser arguments separately from a live signed-in session.
- Run `--flow-test` with the backend test executable for simulated follow-ups, review, launch selection, folders and site searches. `--model-tasks <profile>` runs fixed synthetic inputs against the local Qwen model and intercepts all actions. Run the full speech and desktop checks separately. A successful response in the target script alone does not establish translation accuracy.

## Cross-app tasks

The desktop host parses a mixed request into typed actions and local writing operations. Only the user’s instructions select the destination. A locally generated draft cannot supply an executable command. Dependent operations run in order and stop on a failed verification. The assistant distinguishes requested launches from verified calculations and draft insertions. After an eligible failure a single-use retry preview can include only the unfinished portion of the plan.

Run `--chain-test` on the backend test executable for mixed actions, generated text boundaries, review, failure and retry. Run `--chain-model <profile>` with the local writer to check real drafts and workspace suggestions with simulated app launches. The optional `--chain-live` test opens Calculator and enters the verified result in a new unsaved Notepad document. Run it only during supervised testing.

## Service actions and job forms

The assistant can prepare Gmail and WhatsApp drafts, target a Spotify session, and review supported job form fields. The service layer keeps recipient selection separate from generated text. An approved draft uses a browser URL. No automatic send or submission is implemented. A form preview expires after three minutes. The host checks the same browser process, document, URL, field and empty state again before each write. Tested browser effects are simulated unless explicitly noted.

Run `--service-test` to exercise both reported failures and recipient, session and application safeguards. Use `--service-model <profile>` for synthetic topics with the offline writer and simulated apps. Only in a supervised session, `--notepad-pair` adds two unsaved test drafts and `--spotify-test` attempts playback followed by pause. Those two options stay outside the automatic suite.

## YouTube playback

YouTube playback accepts a named browser and creator or title. The desktop host sends only the requested query to YouTube. The player adapter verifies the new window, the search query, the selected HTTPS watch URL and the player’s active state. It uses accessibility control actions with no global keystrokes. Results below the fold remain eligible.

Run `--youtube-test` for simulated routing, language, context, URL and failure checks. The opt-in `--youtube-local` test opens a temporary Chrome fixture and verifies offscreen link selection and a local pause control. The separate supervised `--youtube-live` test searches YouTube for a sample creator, attempts playback and tries to pause it. It may affect browser and watch history. Neither browser test runs automatically.

## Next acceptance work

1. Run two physical microphone tests with English, Hindi and mixed speech. Measure short-phrase latency, check silence in noisy rooms and confirm device disconnect recovery. Check both mixed-script and Roman settings with Tara.
2. Test physical toggle and hold modes, reserved shortcuts, tray exit, rapid cancellations, UI Automation timeouts and permission boundaries. Verify Word, VS Code and an isolated unsent messaging draft before claiming wider app support. Review the clipboard wording and fallback behavior with Team B.
3. Check setup on a clean offline computer with a locally imported model. Test denied permissions, corrupt profiles, interrupted downloads and storage exhaustion. Verify explicit opt-in, history deletion and exported-file handling.
4. Assess longer histories, lower-end CPU performance, accessibility and installation. Exercise switching between the speech and writing models under GPU memory pressure. Review translated drafts with native speakers. Account services, synchronization, billing, unrestricted app automation, signed releases and the hosted ASP.NET Core service are separate work.
