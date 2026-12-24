# Windows dictation backend · Team A

This development branch connects the Windows application to Team B’s [WPF library](../frontend/src/DesktopUI). It includes the production host, local speech path and tests. The separate UI preview still uses simulated inputs.

## Offline Hinglish notes

Use **Ctrl+Shift+F9** to record and press it again to review. Start in the field where you want to paste. The regular dictation shortcut keeps its existing behavior. **Notes** in the header shows the shortcut status and the last 100 saved notes. If another program owns the shortcut, free it and restart Lilt.

The preview shows a single editable paragraph. Expand **Original transcript** to compare or restore Tara's output. **Save note** writes only the reviewed text, a host-generated ID and the timestamp to the notes table in the existing voice.db. Windows protects each payload for the current user. Clearing dictation history or resetting the profile keeps saved notes. **Paste** uses the original verified field with no clipboard fallback. A focus change, an unsupported field or an uncertain delivery leaves the preview available for saving. **Discard** and closing the preview abandon it. No action is selected by default.

### Local setup

Install Tara and the existing Qwen3-1.7B Assistant weights first. From the repository root, run the following once in PowerShell 7 with Lilt closed. Supply `-ProfileDir` if using a custom Lilt data folder.

```powershell
./backend/tools/InstallNotes.ps1
```

This setup fetches the pinned CPU portion of the [Ollama Windows release](https://github.com/ollama/ollama/releases/tag/v0.40.25) and the pure Python [GGUF wheel](https://pypi.org/project/gguf/0.19.0/). It verifies hashes and Windows signatures, converts the pinned local weights in a temporary directory, and imports a separate Q5 copy. Allow roughly 6 GB of free disk space during conversion. It leaves the system Ollama installation and Python packages alone.

### Data flow and limits

- The dedicated hotkey routes Tara through `Destination.Note` in Verbatim mode. It uses mixed-script Hinglish unless the selected language is Roman Hinglish. This path bypasses formatting rules, dictation history, chat, routines and automated actions.
- For each note, Lilt launches its own Ollama server on a temporary IPv4 loopback port with [cloud features disabled](https://docs.ollama.com/faq), no proxy and no redirects. It requests one JSON string and shuts down the process. The application never pulls a missing model. While ordinary Lilt features can access the network, Notes works disconnected after installation.
- Cleanup is conservative. Changes to ordered words, script, digits and protected symbols cause a return to the original text. Case, sentence punctuation, spacing and removal of a few filler sounds are allowed. A model cannot correct an incorrectly recognized name reliably. Review important details before confirming.
- Uncertain recognition, input over 1,600 characters, timeout, missing runtime, invalid JSON or rejected output return the transcript for review. The final reviewed text may be up to 4,096 characters. This feature does not recover speech when Tara produces no transcript.
- The only write tool in this flow is `saveNote` (the typed `INoteStore.SaveNote` method). It requires a matching, current preview decision. The model is given no tool, file, SQL or shell interface. Notes stay separate from the existing Assistant's other features.

### Verification

Run the tests after building. The default suite includes isolated storage, rejection, cancellation, fallback, speech routing and WPF checks. The optional checks accept a local profile for model assets and use temporary storage. They use synthetic text or the existing public HiACC fixture. No microphone or real editor is used.

```powershell
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- --notes-test
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- --notes-model $env:LILT_DATA_DIR
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- --notes-speech $env:LILT_DATA_DIR $clipDirectory
```

For the D-drive development install, exit Lilt from its tray and run `pwsh -NoProfile -File D:\Lilt\backend\tools\TestOfflineNotes.ps1`. This requires the built app and tests, the local Notes model and public HiACC fixture 4 in `.local\tara-check`. Wait for READY, disconnect Wi-Fi, and reconnect when the window says PASS or STOPPED. The script only reads physical adapter status. Use `-DryRun` to rehearse without an offline certification. It starts the desktop in an isolated smoke-test profile, then runs the separate model and speech checks. See `.local\notes-offline-check.txt` for the result. The report contains fixture output only.

For a manual editor check, start Lilt again. Try “कल Priya Sharma को 10:30 AM पर call करना” in an empty field. Verify that nothing changes before confirmation. Test Discard, Paste and Save separately. Reopen Notes after a restart and confirm only the saved version appears.

## Public web research

In **Assistant**, leave **Source text** empty. Ask for public information in your own words. No Gemini connection, API key or paid service is required. **Web actions off** shows the exact topic or link for one-time approval. Turn **Web actions** on for the session to run explicit research requests hands-free.

- “Research how solar panels work and write a short explanation in Notepad.”
- “Search the web for baking soda and baking powder and compare their uses.”
- “Look up Delhi Metro airport connections, read the websites and write a travel brief in Notepad then open Documents.”
- “Summarize https://www.energy.gov/cmei/systems/how-does-solar-energy-work” skips search and reads the given page.
- “Solar energy search karo aur Notepad mein summary likho.”

For a search, Lilt sends the topic to [DuckDuckGo HTML search](https://duckduckgo.com/duckduckgo-help-pages/features/non-javascript). Use public search terms only. Sites see the requested page and network details. Lilt tries up to six results and uses passages from up to three readable pages. For short two-item comparisons, Lilt can show a labeled excerpt for each item with its source. Other tasks use the local writer with the passages and your writing request. Check the source links, especially dates, prices and names. Relevance and number checks can miss errors. Page text cannot add actions to your request.

By default the answer stays in Lilt. Ask explicitly for a new unsaved Notepad draft, or ask to save a note or copy the result and review before confirming. If no pages are readable, Lilt stops. If local writing fails, it shows excerpts without launching apps. This reader supports public HTTPS text and HTML pages. Use direct links without query parameters or fragments. Login walls, bot checks, PDFs, JavaScript-only content and large pages can prevent reading. Lilt cannot submit forms through this reader.

The backend test executable accepts `--web-check` for simulated sites and app actions. The opt-in `--web-live` check takes a local model profile path and a quoted public research request. It uses real sites and the local writer with simulated Windows destinations.

## Automatic internship search and applications

Open **Assistant** with an empty Source text field. No Gemini connection is needed. With **Web actions off**, approve a single search when prompted. For hands-free use, turn on **Web actions** for the session before speaking.

- “Research the latest AI internship opportunity in India then prepare a professional application letter in Notepad.”
- “Find machine learning internships in Bengaluru.” This lists matches in Lilt.
- “Look for a remote marketing internship in India and draft a cover letter.” This keeps the letter in Lilt.

Lilt queries [Himalayas](https://himalayas.app/api) and, in India, public [Greenhouse job boards](https://developers.greenhouse.io/job-board.html) for Karya, Enterpret, Instawork and CloudSEK. It reads a limited set of full postings, checks their identities, location, role title, posting dates and any available expiry information, then picks the newest match it checked within 120 days. India is the default country. A listing may still close early. The source links in the result let you check the employer's terms and eligibility. The workflow cannot see private or login-only listings.

Only read-only requests to those two services are used. They can see network details, predefined search terms, country filters and public posting identifiers. Free-form speech, chat history and keys are excluded. The application body is written locally, even while Gemini is connected. If local writing is unavailable or fails validation, Lilt can quote a short relevant excerpt from the posting. If no usable listing is available it stops. It never submits an application, attaches a résumé or opens a login. Replace [Your name] and review the draft before using it.

The backend test executable accepts `--internship-check` for simulated sources, writing and app actions. The opt-in `--internship-public` check takes a local model profile path and makes live public requests with a simulated editor. `--internship-notepad` takes the same argument and opens one real unsaved Notepad draft.

## Optional Gemini Assistant

Lilt starts locally and displays the active mode above the microphone. The regular dictation shortcut, microphone recognition and Notes preview stay local even when the Assistant is connected.

1. Open **Assistant → Connect Gemini → Get a Gemini key** or visit [Google AI Studio](https://aistudio.google.com/apikey). Create a Gemini API key in a **Free Tier project with billing disabled**. Do not enable billing or add a payment method to use this setup. Lilt cannot determine the billing status of a project from its key.
2. Use the masked field and choose **Test and connect**. Only a fixed sample is sent for the test. [Gemini 3.1 Flash-Lite pricing](https://ai.google.dev/gemini-api/docs/pricing#gemini-3.1-flash-lite) covers free text generation within the project's quota. Check [your limits](https://aistudio.google.com/rate-limit) in AI Studio. A quota error stops the request. No other model, paid search tool or provider takes over.
3. Speak once and pause, or type a goal. Try “Use Calculator for 37 times 19, write the project total in Notepad and bring up Documents.” Check amounts and names in generated drafts.
4. **Web actions off** controls browser and media actions independently. You can approve a single explicit research query while keeping this setting off. Enable web actions for general browser, media and online service tasks. Sites can see queries or drafts once opened. Send messages and submit forms yourself.
5. **Clear chat** forgets local chat context. Choose **Online · Gemini connected → Disconnect** or exit from the tray to discard the session key and online planning context. Disconnecting keeps your local chat until you clear it or exit. Reconnect after restarting.

### Try a task that depends on results

- The public web workflow above runs before online planning. Explicit public lookups and the page content stay out of Gemini. A search suggested by the online planner always requires review of the proposed topic.
- To use text you supply instead, choose **Writing tools → Source text** and **Use this source with my request**. Check what you approve sharing. If Gemini times out or cannot connect while drafting from the supplied source, the installed local writer can try with the same material.
- “Calculate 45 times 3 in Calculator. Use the verified result to write a short expense summary in Notepad.” A task that needs an intermediate Windows result can perform one named low-risk action and pass the outcome back for the next decision. Lilt blocks repeated launches of that app in the remaining plan.
- “Open Paint and remind me in 15 minutes to check the design.” Review the reminder and launch together. Reminders run while Lilt is open.

Lilt can also look up a program by its exact display name in Windows Start. Try “Open” followed by a registered app name, optionally followed by “and Paint”. This lookup also works locally. It requires a unique eligible application ID, a preview, and a fresh identity check at launch. Paths, scripts and arguments are unavailable. Some shortcuts, utilities and duplicate labels cannot be used. A launch request does not confirm that the app opened. Apps can have their own network activity. Lilt keeps the catalog local.

### What the online Assistant shares

Gemini can receive Assistant prompts or locally transcribed Assistant requests, writing style, approved source text, local date, up to six recent online turns, verified calculations, supported window status and task outcomes. Lilt does not automatically attach audio, regular dictation, earlier offline chat, screen captures, local files, saved notes or clipboard contents. Google may review and use Free Tier prompts and responses for product improvement. Keep sensitive, confidential and personal information out of online requests. Use the local assistant for that work. See [Google’s unpaid service terms](https://ai.google.dev/gemini-api/terms#unpaid-services). Clearing Lilt chat affects local data only.

### Execution and verification

The Gemini client uses the [generateContent API](https://ai.google.dev/api/generate-content) with a JSON schema. Lilt validates the proposed operations before executing them. A task can use up to five Gemini requests, including intermediate decisions and a correction, and can execute up to eight supported steps. The final plan runs locally once. Lilt reports each step it can verify. If Notepad or Spotify cannot be verified, independent steps can still run. Check the receipts and any unconfirmed windows before retrying. When offered, say “Retry remaining steps” to review outstanding work.

Low-risk, named local actions can run directly. Web destinations, clipboard writes, window changes, inferred app choices and attached sources require review before execution. Browser searches open results for you to review. Mail and WhatsApp actions prepare drafts. There is no unrestricted shell, filesystem tool, auto-send or application submission. If the connection fails, disconnect to return to the local Assistant.

The backend test executable accepts `--online-assistant-test` for isolated simulated API checks. Use `--research-fallback` with a profile directory containing the local writing model to simulate a Gemini timeout with synthetic attached source text. This check runs the installed local writer and simulates the browser and Notepad. Run `--app-catalog-test` to check Windows app discovery locally without launching anything. The Windows desktop suite also covers links from attached text, Assistant speech, source consent and ordinary hotkey insertion while connected. Neither suite needs an API key. To verify a live account, use **Test and connect** in the app.

## Local agent in Assistant

Ask by voice or type a goal in **Assistant**. The local agent uses the same private Ollama installation as Notes. The Notes hotkey, its preview and the regular dictation path stay separate. Simple commands and saved routines keep their existing handlers. When the model is missing, the older command and writing paths remain available.

With the local model installed, **Web actions off** is the default at startup. Ask for an answer, a draft or a revision without naming an app. Try “I need a polite email requesting a day off on Friday” followed by “Warmer, just one sentence.” Enter text under **Writing tools** to work on a specific source. Keep important names, numbers, languages and deadlines in the request and check the result.

**Open in Notepad** puts the reply in a fresh unsaved editor. **Review for Notes** shows a preview. Only an approved save adds it to the local SQLite Notes list. “Summarize my latest saved note” uses that note as source data. Clearing chat removes session context and leaves saved notes intact. The separate Notes shortcut still previews transcription cleanup.

The model can request up to two local arithmetic or date calculations before finishing a reply. The writing loop has no desktop, account or filesystem tools. Responses can still be inaccurate. Local apps launched separately may use their own network connections. This mode restricts Assistant web actions and does not change networking on Windows.

Try a goal in your own words.

- “I need 37 times 19 worked out in Calculator, with the result in Notepad and Documents open afterwards.”
- “Get Paint and Calculator ready for me alongside Downloads.”
- “Find out which supported windows are open and put the list into Notepad.”
- “Turn my latest saved note into a short checklist in Notepad.”

For open-ended goals, the local AI interprets the intended operation, the output destination and any other apps to open. The host turns that proposal into steps, validates the full plan, and can ask for one correction before dispatch. Only the current request and availability of previous text or attached material enter this planning step. The local writer can use selected text and relevant session context later. A knowledge question cannot launch apps.

Short, fully understood commands retain their direct route. Actions involving accounts, playback, saved notes and browser tabs keep their specialized permission checks. The agent can combine supported tools, but cannot operate every website or arbitrary controls inside apps. If the model picks the wrong tool or misses a destination, you can cancel or clarify the goal.

A suggested public lookup shows its exact query and destinations before the first network request, even with web actions enabled. An explicit research command can still run hands-free with web actions enabled. Check inferred destinations before approving them. Calculator computes the value, and the window tool can count visible Notepad, Paint and Calculator windows. Other apps may report only that Windows accepted a launch request. Generated drafts and source text are data. They cannot grant permission for actions. Chat context stays in memory until you clear it or exit.

A named local destination can run directly. Click **Web actions off** to allow connected tasks for the current session, such as “Chrome mein LinkedIn par designer jobs dhundo aur Notepad mein ek short application likho.” The indicator changes to **Web actions on**. Review model-planned searches, media, message drafts, clipboard changes, window controls and inferred destinations before they run. Searches and external apps can use the internet. The model itself uses loopback only. Browser searches supply a topic. Public research reads page text using the separate web reader. Delivering a draft to an external compose window shares it with that service. Lilt does not send messages, submit applications or run arbitrary code.

You can stop a running plan. Completed steps remain in place. If Notepad delivery is uncertain, check the app first. “Retry remaining steps” offers a review of eligible unfinished steps for three minutes. Notepad uses a fresh blank editor and verifies the inserted text without using your clipboard. Review generated text and calculations before relying on them.

### Agent checks

From the repository root after a Release build, run the following with the local model installed. Adjust the profile path for a different installation.

```powershell
$tests = 'backend\tests\Backend.Tests\bin\Release\net10.0-windows\Backend.Tests.dll'
dotnet $tests --goal-check
dotnet $tests --goal-examples 'D:\Lilt\.local\profile'
dotnet $tests --offline-assistant-test
dotnet $tests --offline-writer-examples 'D:\Lilt\.local\profile'
dotnet $tests --research-fallback 'D:\Lilt\.local\profile'
dotnet $tests --local-agent-test
dotnet $tests --agent-examples 'D:\Lilt\.local\profile'
```

The first pair checks offline routing and real local writing. The second pair runs the planner with fixtures and the real model. These checks use simulated app actions and temporary profiles. The separate opt-in `--agent-local-live` switch takes the same profile path and opens Calculator, an unsaved Notepad draft and Documents for the fixed arithmetic example.

## Build and run

Use a Windows 11 x64 machine with a .NET 10 SDK. Run these commands from the repository root. The first restore uses NuGet.

```powershell
dotnet build backend/Backend.slnx -c Release
dotnet run --project backend/tests/Backend.Tests -c Release --no-build
dotnet run --project backend/src/App -c Release --no-build
```

1. Use **Setup** to select the input and language. Click **Test microphone** and speak for a few seconds. The test allows up to 3.4 seconds for the headset to wake up, then listens for 2.6 more seconds. It checks the input level locally and clears the sample. It never transcribes or saves your test.
2. Choose **Download selected** or import the original multilingual [ggml-tiny.bin](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-tiny.bin), [ggml-small.bin](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-small.bin) or [ggml-large-v3-turbo-q5_0.bin](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-large-v3-turbo-q5_0.bin). The installer checks the model digest before replacing any existing copy. The model is separate from the repository. After local installation, dictation uses the local model. Lilt verifies the file at startup and keeps a read handle open so Windows blocks external writes and deletion. Use the in-app controls to reinstall or remove it, or quit the app first.
3. Try a sample with the on-screen button. Finish setup to enable the global shortcut, which defaults to **Ctrl + Shift + Space**. Toggle mode uses one press to start and one to stop. Hold mode listens while the main key stays down.
4. Focus a plain editable text field and use the shortcut. The app checks its foreground window, process and UI Automation element before insertion. Unsupported fields, changed focus, multiline text and starts from the dashboard use review. **Confirm text** copies a reviewed result to the system clipboard. **Cancel** discards it. Clipboard history and syncing may retain an approved copy.
5. To exit completely when the tray preference is enabled, use the tray menu. A shortcut conflict can be resolved in Settings → Dictation.

The app targets standard editable Windows controls. For Windows 11 Notepad, it verifies a writable selection and the process and native window of the focused RichEdit control. It sends a single [undoable replacement](https://learn.microsoft.com/en-us/windows/win32/controls/em-replacesel) with a 500 ms timeout. Check the destination before copying reviewed text if delivery failed or timed out. Password fields and unverifiable targets do not receive automatic input. The last focus check and OS delivery are separate operations. Avoid sensitive fields while testing. There is no support for bypassing application privileges. A partial OS insertion can require manual correction.

### Quiet or misheard words

- In **Settings → Dictation**, choose **English** for English-only typing. Check the selected microphone under **Audio** and start speaking when the meter responds.
- In **Settings → Models**, keep Tiny to minimize memory use, or select **Whisper Small · multilingual** and click **Download selected** for a larger offline recognizer. This optional 488 MB download is verified locally. Change the performance preference after installation and apply it. Efficient uses greedy decoding. Balanced and Accuracy compare three and five candidate paths respectively. Small and wider searches can take longer.
- Hold-to-talk keeps recording until release or the two-minute limit. Other recordings wait for 2.8 seconds of silence after speech. Turn off **Detect pauses in speech** to stop manually. The microphone test and dictation use the same signal floor. A visible meter alone does not establish word accuracy.
- To check a change in the same room, dictate “Please start dictation and type the next sentence” and “Please solve this equation and check the answer” several times per microphone. Check missing words as well as substitutions. Use setup samples to keep results out of history.

For a separate D drive development export made from `4c8ff02`, `3c22d67`, `ee0c3c3`, `b44fb6d`, `d64b49b`, `7e55f18`, `65da380`, `d55ae3d`, `adf7b75`, `35b9921`, `515cf2b`, `c59b521`, `55e9ee9`, `6496ec2`, `1ec8eea`, `076c440`, `1d7046b`, `8915921`, `7999101`, `0a29bd7`, `e8f5012` or `a4779bd`, quit the tray app and run [UpdateLocal.ps1](tools/UpdateLocal.ps1) from a fresh checkout containing these revisions. It checks the affected source and test files before copying, backs up originals inside the export, builds and launches with the existing run.cmd. It leaves the local launcher, app data location and model files alone. A modified source file stops the update. For a normal Git checkout use your usual Git workflow.

### Optional offline Tara recognition

[Trelis Tara](https://huggingface.co/Trelis/tara) is a Whisper large-v3 model released under [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0). One set of weights covers English, Hindi and mixed Hindi and English. Existing models stay installed and keep working without Python.

1. Quit Lilt from the tray. Use Windows x64 and Python 3.12 or 3.13. The helper sets up an isolated environment under the app data directory and downloads pinned model metadata. The weights are 3.09 GB. Allow extra space for PyTorch, temporary installer files and the environment. For NVIDIA, the CUDA package alone is about 2.9 GB.
2. Run one of the following from the repository root. Use the first command for a CPU-only PC or the second command for a compatible NVIDIA GPU and driver. After setup, speech recognition runs locally. Browser searches and visiting websites use the network.

```powershell
.\backend\tools\InstallTara.ps1 -Device cpu -DownloadWeights
# Or, with an NVIDIA GPU
.\backend\tools\InstallTara.ps1 -Device cu128 -DownloadWeights
```

3. Start Lilt. In **Settings → Models**, choose **Tara · Trelis** and click **Apply settings**. In **Settings → Dictation**, choose the output language and apply. **Hinglish** keeps Hindi in Devanagari and English in Latin letters. **Hinglish (Roman)** uses the same recognizer followed by local Hindi spelling rules. Latin words, digits and repeated words stay in place during that conversion. Spellings can vary, particularly for names. To return to a different model from Roman mode, first apply **Hinglish**, then select the model.
4. Try **Balanced** first. **Efficient** and **Balanced** use a single decoding path. **Accuracy** uses three beams and may need more GPU memory. With Tara selected in either Hinglish mode, **Settings → About → Guide and support** compares the same take to an installed Roman specialist when one is available. With Tara alone it compares performance settings.

The script defaults to `%LOCALAPPDATA%\Lilt\Voice` in a regular checkout and `.local\profile` in the D drive development export. Use `-ProfileDir` to override it. To install only the runtime, omit `-DownloadWeights`, restart the app and use **Download selected** under Models. To reuse the [original safetensors file](https://huggingface.co/Trelis/tara/blob/23ff1cf8e761ffcb8eb26840c3c8d78f16d8b219/model.safetensors), pass `-Weights <path>` instead. The installer and app verify the same SHA-256 digest. Clearing local data removes the installed speech weights. The optional Python environment and tokenizer remain installed.

For a D drive development export, run the following from a fresh checkout of `team-a/backend` with full history. This updates the source and installs the runtime. If `D:\Lilt\.local\tara-stage\model.safetensors` and its metadata are present, setup verifies and reuses them. If no weights are staged it downloads them.

```powershell
.\backend\tools\UpdateLocal.ps1 -Root D:\Lilt -TaraDevice cu128
```

The embedded [worker](src/Speech/tara_worker.py) uses [PyTorch](https://pytorch.org/), [Transformers](https://github.com/huggingface/transformers), Tokenizers and Safetensors locally. Each recording is sent as 16 kHz mono audio through an anonymous pipe. The app does not write recordings to disk or send them to a remote transcription service. Tara starts loading when Lilt opens the microphone for dictation, so part of the initial wait can overlap speaking. Cancellation or an empty take releases an unused startup process. After a successful decode the process keeps the weights for up to two minutes. Audio longer than 30 seconds is split at a low-energy point near the end of each window. Check names, numbers and sentence boundaries before using the text.

On a compatible NVIDIA GPU, **Balanced** and **Efficient** reuse a CUDA graph for the repeated token step. Each phrase still computes its own audio features and language prefix. The worker clears its attention caches between windows, drops graph buffers after 20 seconds of inactivity, and frees them before **Accuracy**. The first phrase after a pause can take longer. CPU, three-beam Accuracy and unsupported graph configurations use the ordinary generator. If you hit a memory limit while loading the model itself, use a smaller model or install the CPU runtime.

The test executable accepts `--tara <profile directory> <public fixture directory>`. It uses the installed weights and a separate temporary settings profile. The fixture directory needs the pinned whisper.cpp JFK sample and output of [hinglish.py](tests/fixtures/hinglish.py). It also runs the Hindi check if the pinned FLEURS Hindi development archive is present. See [verification results](../docs/integration/ROLLOUT.md).

To compare both GPU decoders locally, run the [paired check](tests/fixtures/verify_tara_cuda.py) from the development export after generating the public HiACC fixtures. It compares text and review flags, measures memory across three idle cycles with a shorter five-second timeout, and simulates an unsupported GPU graph. It reads no microphone input.

```powershell
Set-Location D:\Lilt
.\.local\profile\TaraRuntime\Scripts\python.exe -I -B .\backend\tests\fixtures\verify_tara_cuda.py .\.local\profile\Models\trelis-tara-v1.safetensors .\.local\tara-check
```

### Offline Assistant

Open **Assistant**, tap the microphone once, speak and pause for about a second and a half. The assistant submits the request automatically. Tap again during recording to cancel. You can also type a request and press **Enter**. The global dictation shortcut still types into the focused field.

- **“What is photosynthesis?”** The local model gives a text answer. It has no live web access and can make mistakes.
- **“How do I open Calculator?”** Lilt explains without opening an app.
- **“Open Calculator and calculate 5 multiply by 100 multiply by 60.”** Lilt opens a fresh Calculator, enters the expression and checks the result.
- **“What is five times one hundred times sixty?”** Lilt answers **30,000** directly in the Assistant.

Open **Writing tools** for a source passage, translation or your preferred style. Choose a shortcut and press **Enter** or use the arrow to send it. **Clear chat** removes the request, source, response and session memory. Assistant recordings bypass dictation history, usage counts and external insertion.

| Try this | What happens |
| --- | --- |
| Paste a paragraph into **Source text**. Select a smaller part and click **Use highlight** if needed. Choose **Shorten** and press **Enter**. | Review the draft, then **Copy result** to replace the Windows clipboard or **Use as source** for a follow-up. Clipboard history or sync may retain a copy. |
| Paste an invitation, choose **Reply** and specify which time works. | Check the draft before copying. Lilt cannot send messages. |
| Choose **Explain**, **To Hindi**, **To English** or **To Hinglish**. | Review names, script, numbers and meaning. The model can make mistakes, particularly in mixed languages. |
| With an empty source, type “Open Calculator”, “Notepad kholo” or “पेंट खोलो”. | Lilt requests the app launch immediately. Lilt supports Calculator, Notepad, Paint, File Explorer and Windows Settings plus selected installed applications listed below. |
| Use “Save note” with a source or dictate “Save note call Mira at six” without one. | Confirm a new UTF-8 text file in the profile's `Notes` directory. The preview shows the exact destination. Existing files are never overwritten. |

App and note commands work without a writing model. Model output is always text. It cannot initiate commands, even when a source asks for one. Changing the instruction, source or style invalidates the action. **Cancel** stops generation. **Clear chat** starts over. Closing the window to the tray keeps the current session open. Use the tray’s **Exit** command to end it. The local writing model receives selected earlier turns in ordinary chat. Explicit source text, translation, workspace selection and page selection use separate requests. **Save style** remembers up to 160 characters in the Windows user-protected profile. Save an empty style to reset it. The three translation shortcuts use a fixed translation format independent of the saved writing style. With Hindi script already present, **To Hinglish** uses Lilt’s offline Roman spelling rules to preserve word order. For other text it requests a model translation. A basic check flags possible changes to digits and common weekday or relative day words. It cannot detect every error.

### Voice commands and personal routines

Leave **Source text** empty for standalone commands. A complete, recognized local command runs as soon as you pause or submit it. Lilt supports app launches, explicit browser searches, simple calculations, window changes, waits and local reminders. A plan that writes files, replaces the clipboard, uses the **Open website** routine step or runs an AI-suggested app list needs on-screen review. An explicit request can put generated text in an unsaved Notepad draft. Lilt never interprets generated prose as commands.

The microphone is active for one request at a time. Lilt cancels after ten seconds without detected speech or 45 seconds without a clear ending. Assistant uses its own pause detection even if regular dictation has automatic stopping disabled. It uses the original recognition result so a dictionary entry or snippet cannot trigger a command. Low-confidence speech needs review. If the transcription is wrong, correct the text and press **Enter**. You can cancel active recording by leaving the Assistant screen.

| Command | Result |
| --- | --- |
| Set me up for drawing a picture and taking notes | Qwen proposes a small list of supported apps. Review it before launching. |
| Write a thank you message to Sam for helping with my project and put it in Notepad | Compose on this PC and enter the result into a new unsaved document. |
| Make it shorter | Revise the previous reply and show the new version. |
| Translate it to Hindi | Translate the previous reply. Check names, dates and meaning. |
| Put that in Notepad | Send the most recent reply to a fresh blank document. |
| Calculate 9 times 17 and write the result in Notepad | Verify the calculation in Calculator and enter the result in a draft. |
| Open Downloads and Documents | Ask Explorer to open both known folders. |
| Search YouTube for piano music | Open the service’s results page in the default browser. |
| Open YouTube and play सौरभ जोशी | Open a new Chrome, Edge or Brave window, find the first accessible regular video for the creator or title, and check the YouTube player. |
| Play jazz and blues on YouTube in Edge | Keep the complete title and target Edge. |
| YouTube pe पुराने गाने chalao | Use the mixed Hindi and English title as the query. |
| Open Chrome and search LinkedIn jobs for data analyst then draft a short application for that role and put it in Notepad then open Documents | Draft from the spoken topic, request the search, enter the prepared text and request the folder. |
| Calculate five times sixty then calculate seven times eight then put both results in Notepad | Check both expressions in Calculator before inserting the two results together. |
| Open Chrome and search YouTube for jazz then search GitHub for WPF then put both links in Notepad | Copy the two exact search URLs into one new unsaved draft. |
| Set me up for drawing a picture and taking notes then draft a brief for a coffee shop logo in Notepad | Review the proposed apps and prepared draft together. |
| Open Chrome and search LinkedIn dashboard | Open the home feed in one Chrome tab. |
| Now open my inbox | Reuse the last site and browser to open its messaging page. |
| Search LinkedIn for climate technology | Search all results for the topic. |
| Search LinkedIn jobs for software engineer | Search in the Jobs section. |
| Take me to the place on YouTube where I can see videos I already watched | Ask the offline model to choose a page from YouTube’s supported sections. |
| Open Chrome search LinkedIn profile and search आशा वर्मा | Open LinkedIn People results in Chrome. Choose the right person in the browser. |
| Chrome mein LinkedIn pe आरव कुमार search karo | Keep the spoken name in its original script. |
| Search there for Alex Chen | After a successful single search, use the same destination with new words. |
| Open something so I can sketch a logo | Review the app suggestions from the offline model. |
| How does a battery work? → What about in winter? | The second question uses the previous reply and stays in chat. |
| Open Chrome and search GitHub for WPF | Open the service search in Chrome. |
| Open the calculator and display the thirty thousand | Enter 30,000 directly into a new Calculator window and verify the value. |
| Calculate five times one hundred times sixty | Open a fresh Calculator, enter the expression and verify the display against the local answer. |
| Open notebook | Launch Windows Notepad. “Note book”, “note pad” and “नोटबुक” refer to the same editor. |
| Open notebook, Paint and Calculator | Start the three applications together. |
| Open Antigravity | Launch Antigravity IDE. |
| Open Lilt project in Antigravity | Open this development build’s Lilt.code-workspace in the IDE. |
| Open Antigravity and open the Lilt project | Ask the IDE to open the workspace in a single launch. |
| Antigravity mein Lilt project kholo | Open the same workspace. |
| Open Chrome and search ChatGPT | Ask Chrome to open one Google search for ChatGPT. |
| Chrome kholo aur ChatGPT search karo | Request the same search in Hinglish. |
| Open Chrome and search for tea and coffee then open Paint | Send the whole query to Chrome, then launch Paint. |
| Open Chrome and Paint and Calculator and calculate five times six | Start three apps and check that the Calculator display reads 30. |
| Open Chrome and Notepad and write meeting at 3 | Open Chrome and put “meeting at 3” into a new, unsaved Notepad draft. |
| How do I open Chrome and search for weather? | Answer locally without launching a browser. |
| Open Google Chrome and Visual Studio Code | Start both applications if installed in supported locations. |
| Open Notepad then open Calculator | Launch the two apps in sequence. |
| Notebook aur Calculator kholo | Launch the same two apps using Hinglish. |
| नोटपैड खोलो और फिर पेंट खोलो | Launch Notepad and Paint. |
| Maximize Notepad then wait 5 seconds then restore it | Change the state of one verified window, wait and restore it. |
| Open notebook and write Buy milk after work | Enter the recognized words into a verified new blank Notepad editor. Check the transcription and use Ctrl+S to save. |
| Notebook kholo aur likho chai aur paani | Enter “chai aur paani” as literal text. |
| How do I open notebook? | Answer the question in Lilt. No app opens. |
| Remind me in 15 minutes to stand up | Save a local reminder. Lilt must be running to alert you. Overdue reminders appear after reopening Lilt. |
| Draft an email then save as a note then open it in Notepad | Paste the source first. Review the local draft and file path together. This never sends mail. |

**Save a personal command**

1. Go to **Routines**. Select **Use Work mode example** or name your own routine and add up to eight steps. A writing step can appear first. A blank **Save note** step uses the reviewed source or generated draft. **Open new note in Notepad** must immediately follow **Save note**.
2. **Test draft** or **Test selected** validates the structure and shows a summary. Testing does not launch apps, change windows, write files, replace the clipboard, call a model or schedule a reminder. Availability of apps and the specific target window is checked separately when preparing and running.
3. Choose **Save routine**. In Assistant say “Run work mode” to start a supported local routine. **Review in Assistant** always offers a preview first. If the routine needs a source passage, supply it in **Writing tools**. File, website and clipboard actions require confirmation.
4. Use **Cancel** in Assistant, **Stop plan** in Routines or Escape while Lilt has focus. A cancelled or failed run stops before later steps. Completed actions remain in effect. Under **Routines**, you can undo the most recent supported window change if the original window and expected state still match.

**Limits and permissions**

- Parsing is local and uses supported phrases. A generated draft, source passage or note body cannot add commands. No arbitrary executable, command line, keystroke injection, app closing, file deletion or automatic sending is supported.
- **Calculate** supports a chain of up to ten nonnegative numbers with addition and subtraction, or multiplication and division. Use digits for decimals. English groups with hundred, thousand, million and billion are supported, as are Devanagari digits. To enter a single value, name Calculator and say “display”, “show” or “enter” with the number. A question such as “How do I display thirty thousand in Calculator?” stays in the Assistant. Parentheses and mixed operator precedence are outside this grammar. Lilt invokes only recognized Calculator buttons in a fresh window and leaves other windows alone. It can stop if a window changes, a control is missing or the display cannot be verified.
- “Antigravity” and “Anti Gravity” refer to Antigravity IDE. For a project request, put `Lilt.code-workspace` beside the `backend` folder of the development build. Project commands only pass this fixed local workspace as an argument. The recognition variants “lit project”, “lead project” and “lid project” only apply when that editor is specified. A missing workspace, unsupported project name or arbitrary path stops the request. The IDE handles its own workspace trust prompts.
- Extra launch names include Antigravity IDE, Chrome, Edge, Brave, Firefox, VS Code, Word, Excel and PowerPoint. Lilt checks fixed installation paths. A plain launch has no arguments. Installations outside the supported folders may be unavailable. A browser or other app can use its own network connection or restore a previous session. If Lilt cannot match an app or locate a required installation during preparation, it runs none of the steps.
- **Email and WhatsApp** · Try “Open mail in Chrome and write an email to Google about job openings” or “Open YouTube, play Spotify, then write a WhatsApp message to Mira about moving the meeting to Monday”. The preview lists every step. **Open draft** asks for approval before sharing draft text in a browser URL with the chosen service. Browser history, process arguments, synced drafts and the service may retain this data. Avoid sensitive text. Complete sign-in if needed. Review the recipient and send yourself. Gmail is the default for “mail”.
- Give a complete email address or a WhatsApp number with + and the country code. For names alone, enter the address in Gmail or pick the contact in WhatsApp. To resolve a contact for this session, say “Remember that Mira’s email is mira@example.org”. Check the resolved address in the preview. Clear chat or quit to forget it. “Email it to Mira” reuses your last draft. “WhatsApp Mira saying I will be there at six” uses the words after “saying” as message text. [WhatsApp's link format](https://faq.whatsapp.com/5913398998672934/) supports an address or a contact picker.
- **Spotify** · “Play Spotify” and “Pause Spotify” target Spotify's Windows media session only. If necessary, sign in and start a track once. The desktop app uses a fixed Windows PowerShell helper to check the playback state. A song or artist request such as “Play piano music on Spotify” opens results for you to choose from.
- **Job applications** · “Apply for a data analyst job” requests a LinkedIn Jobs search and prepares a letter based on the topic. Pick a posting yourself. To fill supported fields, leave one visible application form open in Chrome or Edge on a supported Lever, Greenhouse or LinkedIn job URL. Use **Writing tools → Source text** and enter one labeled line per value, for example `First name: Alex`, `Last name: Example`, `Email: alex@example.org`. Ask “Fill this job application” or “Fill this job application using the last draft” to include a cover letter. Check the destination and values before choosing **Fill reviewed fields**. A site can see data as it is filled. The Windows accessibility interface must expose the HTTPS URL and uniquely labeled empty controls. Embedded forms and hidden, unsupported, duplicate or populated fields are skipped. Finish any missing details, attach files and submit yourself.
- **Mixed tasks** can combine up to eight actions and writing operations. Use “then” to separate tasks. Lilt prepares the text on your PC before starting dependent actions. It runs linked steps in order. An ordinary browser request confirms that Lilt asked Windows to open the URL. Lilt cannot read search results for a writing task or submit applications. The local writer receives your topic, so check the draft before using it.
- **YouTube playback** · “Play” with a YouTube destination uses Chrome first, then Edge or Brave when no browser is named. A plain search opens results only. Video playback uses the Windows accessibility tree for the new window, matches the original query, and looks for a regular YouTube watch link. YouTube chooses the ranking. The first result may be below the visible area. The app checks the selected video ID and looks twice for an active player control. This does not prove audible sound, distinguish an ad from the video or guarantee the requested creator. If the page asks for sign-in or consent, or Windows cannot verify the player, check the browser window. Current player labels support English and Hindi.
- Explicit app requests run directly. AI-selected apps, saving a note and replacing clipboard text require review. If an app step fails, check any window that appeared. As your next request within three minutes, say “Retry remaining steps” and review the proposed retry. It omits completed steps. Cancelled tasks and uncertain save, clipboard or reminder operations have no automatic retry. Clear chat and exit both discard the pending retry.
- **Conversation** shows the latest 32 completed exchanges or action summaries and up to 12 details explicitly saved with “Remember that…”. They stay in memory for this session. Clear chat, pause, reset or exit to forget them. Revisit restores a reply without repeating its action. App activity summaries omit the command parameters, including search terms. Ordinary chat can include up to 12 selected turns within the local model’s token limit. Earlier content may be omitted.
- Ask “What do you remember?”, “Show my first answer”, “Translate the first draft to Hindi” or “Put answer number 3 in Notepad”. Memory is independent of dictation history, saved notes and the browser’s own history. Use **Use as source** to keep working from a specific reply. A writing chain can include up to four operations. Lilt stops a chain if the model cuts off a draft or a translation appears to change a day or number. Read generated text before saving it.
- For literal dictation, use “Open notebook and type …”. For a generated draft, use “Draft an email about … in Notepad”. Direct writing requires a newly detected, blank, untitled English-language Windows Notepad editor. Lilt never sends global keys for this request. Numbered blank tabs are accepted only when a new empty editor is detected. If verification fails, the draft remains available. Independent folder launches can still complete. Check Notepad before retrying or saving a separate note. Notepad can retain unsaved tabs according to its own settings. Commands that explicitly **save** a note still require review.
- Window control supports minimize, maximize and restore for a single recognized Notepad, Calculator or Paint window. If opening an app and resizing it in one plan, start with the app closed. If a window is missing, duplicated, replaced or hosted by an unrecognized process, the action stops. For plain Notepad, Paint and Calculator launches, Lilt checks for a matching visible window. A window that was already open can satisfy that check. For other apps Lilt reports a request to Windows. A browser launch does not confirm that the results page loaded.
- A direct request can include up to eight steps. Use **and** for independent app launches and **then** for ordered requests. Waits, reminders, repeated targets and window changes preserve dependencies. Saved routines and reviewed plans are sequential. An unknown action or a missing browser detected before dispatch blocks the whole plan. If a launch fails after dispatch, other apps in that group may already have opened. Lilt reports unconfirmed actions and skips later groups.
- **Website navigation** distinguishes pages from searches. “Dashboard” opens the site’s home page. Naming a LinkedIn profile or person search opens People results. Other LinkedIn keywords use general search unless you name a section such as Jobs, Posts or Companies. “Search LinkedIn for dashboard” treats the word as a topic. Review personal results in the browser.
- For unfamiliar descriptions of a page on LinkedIn, GitHub or YouTube, the offline model can choose one page from the requested site’s catalog. It can select the wrong page. Unknown page identifiers stop the plan before launch. The model cannot supply a URL or send a message.
- **Search follow-ups** can reuse the last unambiguous search or navigation destination during the session. Say “Search there for” followed by new words. When Lilt asks for a missing name, say “Search for” followed by the name. Clear chat to forget it. This context contains only the destination, and search terms remain visible in the current request until changed or cleared.
- **Browser search** requires a named browser or destination. LinkedIn, YouTube, GitHub, Wikipedia, Google and Google Maps use fixed search addresses. Naming a specific browser sends the search to that browser. Otherwise the site opens in the default browser. Lilt sends an encoded query of up to 400 characters to Google for Chrome and Firefox, Bing for Edge or Brave Search for Brave. These searches use the internet and can appear in the browser’s own history. Browser commands only open results. Use “Research …” for automatic page reading. Lilt keeps clipboard and source text out of browser searches. The session activity log omits the query. Use **then open** to separate another action clearly. Keep notes and reminders last because everything after their content marker is literal.
- **Open website** takes an HTTPS destination entered in the routine builder. No credentials, queries, fragments or custom ports are accepted. Review the address before approval. This step opens the default browser and can use the network. Lilt does not read the page or control forms.
- Up to 30 named routines and 30 reminders live in the protected profile. Saved step parameters can include note text and URLs. Each wait accepts 1–30 seconds. Reminder parameters use a number of minutes from 1–1,440 followed by the message. Alerts are checked about every 10 seconds while idle. Use **Done** or remove a scheduled reminder from **Routines**.
- The 40 most recent action types and outcomes are available for the current session, separate from dictation history. **Clear activity** clears that list. **Clear local data** resets saved routines and reminders. Explicitly saved files remain.

### Install the writing model

Install the Tara Python runtime first. The speech weights are optional for typed requests. The following command downloads the pinned [Qwen3-1.7B](https://huggingface.co/Qwen/Qwen3-1.7B/tree/70d244cc86ccca08cf5af4e1e306ecf908b1ad5e) model files and Apache 2.0 license. The download is about 3.45 GB. The same command resumes a partial network transfer. For a local copy, add `-From` with a directory containing the five listed files in [InstallAssistant.ps1](tools/InstallAssistant.ps1). Override the default profile using `-ProfileDir` as needed.

```powershell
.\backend\tools\InstallAssistant.ps1
```

The installer and worker both verify SHA-256 hashes. The pinned model shares its input and output weights. The loader verifies that the only missing key is the tied output projection and reuses the input embedding, so it skips the redundant second shard. The model installation contains only data and the license. The existing Transformers environment loads local files with offline mode enabled. The C# host passes text over redirected process pipes. No inference server or online API is involved.

The first request verifies the files and loads the model. It uses CUDA when available with over 4,100 MiB free and falls back to CPU selection on smaller systems. A request times out after three minutes. The worker releases memory after 90 idle seconds, on cancellation or before dictation. Switching between speech and writing can increase latency. Requests allow 1,500 instruction characters and 6,000 source characters within a 2,048-token total input limit including style and formatting. A warning flags results cut off at 320 generated tokens. Split long passages into shorter sections.

Run the optional local model check against an installed profile. It uses synthetic text only and does not write to the clipboard.

```powershell
$profileDir = Join-Path $env:LOCALAPPDATA 'Lilt\Voice'
if (Test-Path .\run.cmd) { $profileDir = (Resolve-Path .\.local\profile).Path }
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- --writer $profileDir
```

### Short phrases, Hindi and Hinglish

For Devanagari text, select **Settings → Dictation → Hindi** and apply. Check the active model in **Settings → Models**. Choosing the language alone can leave a multilingual model active. Select **Hindi Base · Collabora Q8** and click **Apply** if already installed, or **Download selected** to install it. Look for **Active · Verified locally** beside Hindi Base. Alternatively, import the original [ggml-whisper-base-hindi-q8_0.bin](https://huggingface.co/winshades/whisper-base-hindi-ggml) file. The app verifies the optional 81.8 MB file before use. It replaces no existing multilingual model. Returning to English restores the previous multilingual selection when installed. Hindi and Hinglish each remember their own optional model. Selecting a multilingual model while Hindi is active turns off automatic Hindi Base selection.

Try a sentence such as “मुझे कल सुबह दस बजे घर से निकलना है” with your usual microphone. Check the first word, the time and the final verb. Compare the same sentence on the laptop microphone if words go missing with earbuds. For recurring mistakes, add a Hindi replacement in Dictionary using the misheard words as the trigger. Matching accepts equivalent Unicode spellings of nukta consonants and preserves distinct letters.

When a Hindi or Hinglish recording falls below the normal microphone threshold, Lilt checks for sustained sound above the background before trying a higher gain. Quiet recoveries always go to review. Silence, a steady low level or isolated clicks should still trigger a microphone warning. Stop manually with the shortcut if a very quiet voice fails to activate automatic pause detection.

If a Hindi Base phrase scores poorly, Lilt can try the same recording one more time with a small amount of silence around it. The retry uses memory only and may take about twice as long. Lilt clears the temporary audio when processing finishes or is canceled. For uncertain results, review the text before copying it. **Confirm text** copies to the clipboard, while **Cancel** discards the result. Confident results follow the existing insertion and focus checks. These signals can miss errors.

Hindi Base always uses the full encoder window and Accuracy decoding. Small also uses full Accuracy settings on Hindi clauses in Balanced mode to avoid the repetitions seen in short-context testing. English and other profiles retain their saved settings.

In general, Balanced and Efficient use a shorter encoder window for clips up to 12 seconds, keeping extra context and the full audio. This uses the experimental [Whisper.net audio context override](https://github.com/sandrohanea/whisper.net/blob/1.9.1/Whisper.net/WhisperProcessorBuilder.cs). Compare with Accuracy if a word goes missing. Longer phrases and Accuracy keep the default window.

**For Hindi and English in the same sentence**, select **Settings → Dictation → Hinglish** and apply. Read the confirmation to see which model is active. In **Settings → Models**, select **Roman Hinglish · AltSlate Q5**. If it needs installation, click **Download selected**. Set the performance preference to **Balanced** and apply. Look for **Active · Verified locally** beside the Roman model. The optional 175.2 MB model can also be imported from the original [ggml-q5_0.bin](https://huggingface.co/altslate/whisper-small-hinglish/blob/43dc207c15d541270444e22cc94d19b0fed5d74c/ggml-q5_0.bin). Lilt verifies the file and stores it under a distinct name. The updater and language selector never download it automatically.

Try “kal morning meeting ka time change kar do” at your natural pace. This model produces Roman letters and can switch languages within a sentence. Check the first and last words, names and numbers. A recurring substitution can be corrected in Dictionary using a Hinglish replacement. For example, enter “git hub” as the trigger and “GitHub” as its replacement. These rules run locally after transcription. The model generally emits lowercase words without punctuation, which can limit spoken formatting cues.

AltSlate in Balanced starts with a fast pass. If its token score is below 0.80, a phrase up to 11.4 seconds long can be decoded again after adding a little silence in memory. If both readings are weak and disagree, Lilt can compare a final search using four alternatives. A retry must improve the score by at least 0.01 without changing the number of words in a nonempty result. Lilt asks for review when readings differ in length, at least a third of the words differ between retries, or the selected score is invalid or below 0.78. The scores are experimental signals specific to this model. They cannot identify every mistake.

Retries can take longer. Efficient skips retries. Accuracy uses the full encoder window and skips retries too. For recordings longer than 12 seconds, Lilt can break the audio at up to three sustained quiet gaps. Each part stays bilingual. If a part has no recognized words, check the remaining text before copying.

### Check your Hinglish on the same recording

1. Apply **Hinglish** under **Settings → Dictation**. Under **Audio**, apply the microphone you want to test. Look for **Active · Verified locally** under **Models**.
2. Open **Settings → About → Guide and support**. The dialog shows the selected microphone. Click **Record sample**, say one sentence you have trouble with, then click **Stop recording**. It also stops automatically after eight seconds.
3. After recognition finishes, choose **Play original**. If the first word is cut off or the audio sounds muffled, repeat the check with your laptop microphone. If the audio is clear, compare the raw transcripts. These are the words the recognizer produced before formatting, dictionary entries or snippets.
4. With one Roman model installed, compare **Balanced** and **Accuracy**. To compare two different recognizers, select the optional **Hinglish Swift · Oriserve Q8** in **Models** and click **Download selected**. This installs and activates Swift. Keep AltSlate installed. Reopen the check to run both recognizers on the same recording using the current performance preference. You can switch back to AltSlate under **Models** at any time.
5. Choose the setting that preserves the words you spoke. If both make mistakes, **Close and discard sample** leaves the active settings alone. Choosing a performance mode changes the shared preference for other languages too. A frequent name or phrase can be corrected with a Hinglish entry in Dictionary.

The check keeps the microphone take in memory for playback. Recording again or closing clears the sample. Lilt does not put these results in the clipboard, a text field, usage counters or history. The check has no model download step. The regular **Test microphone** button still checks sound levels only.

For the two Roman models, Lilt trims sustained near-silence at the edges before decoding. It keeps all internal pauses and leaves a margin around the speech. Quiet recoveries skip trimming. For Swift, Balanced uses a single pass with full audio context. Accuracy uses a wider search. The two models can miss different words, even when the recording sounds clear.

### Intelligent dictation

Choose **Settings → Dictation → Writing mode** and select **Apply settings**. No extra download is needed.

| Mode | What happens after recognition |
| --- | --- |
| Standard | Keeps the existing punctuation, paragraph, snippet and dictionary settings. Existing profiles start here. |
| Intelligent | Recognizes commands, removes isolated hesitations such as “um” and “uh”, and handles simple weekday and number corrections. With automatic punctuation enabled it also capitalizes sentences and infers common questions. |
| Verbatim | Uses the selected model's transcript with outer whitespace trimmed. Skips commands, cleanup, dictionary and snippets. Roman output still uses the selected transliteration. |

Try these in one take each. Examples assume Intelligent mode with automatic punctuation on.

| Say | Expected text |
| --- | --- |
| Um, call on Friday, I mean Monday | Call on Monday. |
| Please call John, Lilt delete last word, Sam | Please call Sam. |
| We need bread, Lilt insert comma, milk | We need bread, milk. |
| Kal meeting kab hai | Kal meeting kab hai? |
| कल 5, मेरा मतलब 6 बजे meeting है | कल 6 बजे meeting है। |
| पुराना वाक्य लिल्ट फिर से शुरू करो नमस्ते | नमस्ते। |

Use **Lilt** or **voice command** before a command. Try **new line**, **new paragraph**, **bullet point**, **insert comma**, **full stop**, **question mark**, **colon** or **exclamation mark**. **Delete last word** removes the preceding word in this take. **Start over** clears the take up to that point. Hindi cues include “लिल्ट नई लाइन” and “लिल्ट पिछला शब्द हटाओ”. The editor works after recording stops. It never presses keys or changes previously inserted text.

The [editor](src/Core/IntelligentDictation.cs) uses local rules. A missing prefix, misheard name or unsupported correction can remain in the text. Check names and numbers before using the result. To dictate the commands themselves, switch to Verbatim. Explicit commands work independently of automatic formatting.

**Teach a spelling** by opening **History → Original speech**, selecting the mistaken word or phrase and choosing **Teach a correction**. Check the language and written form, then save the dictionary entry. Saved corrections apply to future Standard and Intelligent dictations. History is optional. With history off, use **Dictionary → Add entry → Replacement** directly. Lilt never watches what you type in other apps to learn corrections.

If the misheard phrase appears **after** you replace a word by voice, use **Dictionary → Add entry → After word deletion**. Enter the full phrase left by the edit without its final period, then enter the desired spelling and select the output language. For example, a correction from “Meat Mira” to “Meet Mira” can fix “Meat Dev, Lilt delete last word, Mira”. It does not affect an unedited “Meat Mira” or a longer sentence. Intelligent mode checks the whole phrase before automatic punctuation and keeps the written form literal. These rules distinguish Hinglish and Hinglish (Roman). A new “start over” clears the edit. If the recognizer writes “and let to delete the last word”, Lilt only treats it as an edit when the resulting phrase matches the spoken or written form of an enabled deletion rule.

### Mixed scripts and formatting

**For mixed scripts**, select an installed multilingual model while Hinglish is active and apply. This also disables automatic Roman selection. Lilt chooses Hindi or English per section. If Tiny is installed it handles language identification. Otherwise the selected model handles both steps. Lilt omits the Hindi-only prompt during mixed dictation. A pause of about one second can help mark a language change. Lilt can split at up to three sustained quiet gaps. Use Hindi for Devanagari dictation.

With formatting enabled, use a distinct cue between clauses such as “Hello, new line, see you soon” or “पहला, नई लाइन, दूसरा”. Paragraph cues include “new paragraph”, “नया पैराग्राफ” and “naya paragraph”. The cue needs punctuation on both sides in the recognized text. Snippet contents stay literal. Hindi and Hinglish use a danda after a final Devanagari word when automatic punctuation is on.

The Hindi check uses eighteen public recordings, including two readings of the same sentence, from [Google FLEURS](https://huggingface.co/datasets/google/fleurs/tree/main/data/hi_in) by Conneau et al. under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The check decodes the WAVs locally and also tests a lower-volume copy of one recording. The separate multilingual test adds a silent interval and synthetic English phrase to a Hindi sample for a controlled language switch. No recordings are committed. It also blocks the model HTTP client after installation and checks for request attempts. See the [launch capacity plan](../docs/integration/ROLLOUT.md) for the limits of these tests.

### Hindi model credits and checks

[Collabora](https://huggingface.co/collabora/whisper-base-hindi) fine-tuned the base Hindi model. [WinShades](https://huggingface.co/winshades/whisper-base-hindi-ggml) converted the weights to GGML and quantized them to Q8_0. The model is provided under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Lilt downloads the original conversion on request. No model is included in this repository. The app verifies the published SHA-256 digest for both import and download.

The manual `hindi` suite checks Hindi Base. It exercises English playback, active model selection, language switching across restart, offline use, review and reset. It measures normalized word edits on ten comparison clips plus eight additional sentences, comparing the current and previous Hindi Base input and decoding behavior on the latter. A rejected input or empty result counts as one deletion for every reference word. The manual `multilingual` suite exercises code-switching and the Turbo model.

The retry uses the average of the per-segment token scores from Whisper.net. Scores below 0.96 trigger one retry for clips up to 20 seconds. A new result must improve the score by at least 0.005, retain the original word count or more, and avoid a large expansion. A final score below 0.93 requests review for external dictation, even with a valid insertion target. These thresholds are experimental and specific to Hindi Base. The score measures the model’s preference for its output and cannot give the probability that the words are right.

### Roman Hinglish model credits and checks

[AltSlate](https://huggingface.co/altslate/whisper-small-hinglish) published the Q5_0 model under [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0). It builds on OpenAI Whisper Small with training data from [AI4Bharat IndicVoices](https://huggingface.co/datasets/ai4bharat/IndicVoices) and [LibriSpeech](https://www.openslr.org/12/). Lilt uses the original weights from revision `43dc207` with SHA-256 verification. The app sends no dictation audio to the model host.

[Oriserve Swift](https://huggingface.co/Oriserve/Whisper-Hindi2Hinglish-Swift) and the [Q8 conversion by anish2305](https://huggingface.co/anish2305/airnote-hinglish-stt-ggml) are available under [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0). Lilt checks the [81.8 MB original model file](https://huggingface.co/anish2305/airnote-hinglish-stt-ggml/blob/d4f718b3eb4f3f8026a54c315bcfc54277225b02/ggml-oriserve-hinglish-q8_0.bin) against the SHA-256 digest in [Models.cs](src/Core/Models.cs). You can import this file with Hinglish selected. Neither model is bundled.

Changes to the Windows workflow on the backend branch run `--tara-mixed` on two public clips. The separate manual `hinglish` option runs `--compare-live` on two groups of eight recordings with simulated opening and closing silence. The earlier `--hinglish` test remains available from the test executable with the same fixture folder. The source pool has twenty natural two-to-six-second clips from [Shruti Singh’s HiACC](https://zenodo.org/records/15551669), via [Trelis adult test evaluation](https://huggingface.co/datasets/Trelis/hiacc-adult-test-eval) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The [fixture script](tests/fixtures/hinglish.py) checks the source digest and converts the clips to 16 kHz mono PCM on the runner. The reference words are used only for evaluation. Audio, references and weights stay out of Git and workflow artifacts.

In the earlier test, the first twelve speakers were used for decoder comparison. The remaining eight were reserved for a paired evaluation. Both versions process the same clips. The scorer compares the sequence of words after normalizing case and punctuation. English spellings must match. For Hindi it accepts listed Roman equivalents of the Devanagari reference words. Substitutions, omissions, additional words and reordering count as edits. Zero edits means a match under this scoring convention. The spelling list lives only in the test project. The separate earlier word-match counts remain available for comparison. See [results and limitations](../docs/integration/ROLLOUT.md).

### Repeated dictation

The first phrase loads the verified model. For up to two minutes after each successful decode, Lilt keeps one model in memory for the next phrase. Each phrase starts with fresh recognition state and the current settings. Pausing, changing models, reinstalling, clearing data or exiting releases the idle model. An active decoder owns its model until processing ends. A cancelled decode cannot insert a late result.

This trades some idle memory for fewer model loads. Compute time still depends on the model and CPU. To compare on a particular PC, use `run.cmd test` in the D drive export and compare the setup, review and repeat timings for the same public sample. The private Windows check also times quiet Small-model samples. Report the first and repeat timings separately, alongside word edits.

### Earbud microphone checks

- Select the earbuds under **Settings → Audio**. After reconnecting them, wait for the input list to refresh and select the microphone again. The test checks the selected device ID and retries a temporary opening failure once on that device.
- **No audio arrived** means the input delivered no samples. Check whether Windows lists the earbuds as an input, reconnect them and retry.
- **No sound detected** means samples arrived without enough sustained signal. Check the headset mute control and input level in Windows Sound settings.
- **Sound detected** indicates audible input on the selected microphone. Test voice typing separately to assess transcription.
- If access is denied, check desktop microphone permissions. If opening still fails, close competing audio apps and retry. The test never falls back to another microphone.

## Project map

| Project | Role |
| --- | --- |
| [Contracts](src/Contracts/Services.cs) | Recording, recognition, model, storage and target abstractions |
| [Core](src/Core/) | Session transitions, cancellation, silence detection, model integrity, dictionary and snippet transformations |
| [Speech](src/Speech/) | [NAudio.Wasapi](https://www.nuget.org/packages/NAudio.Wasapi/2.3.0) input, 16 kHz mono PCM and [Whisper.net](https://www.nuget.org/packages/Whisper.net/1.9.1) with the [CPU runtime](https://www.nuget.org/packages/Whisper.net.Runtime/1.9.1) |
| [App](src/App/) | WPF composition, presentation adapter, hotkey, overlay, tray lifecycle, Windows insertion, SQLite and profile protection |
| [Backend.Tests](tests/Backend.Tests/) | Isolated local fixtures and optional public audio verification |
| [FieldCheck](tests/FieldCheck/) | Manual multi-process Windows insertion checks with a fixed phrase |

## Local data

The normal application uses `%LOCALAPPDATA%\Lilt\Voice`. Installed models are in `Models` and `voice.db` holds a Windows user-protected profile blob. Settings, dictionary entries and aggregate usage persist. The time estimate assumes typing at 40 words per minute and subtracts speech duration. Recording buffers are held in memory with a two-minute limit. No audio archive is written by the recording path.

History starts off. Enabling it stores original and formatted text for completed external dictations with an app name and timestamp. Up to 500 records are retained, subject to the selected retention period. Turning history off and applying the setting removes saved records. Setup, assistant and voice check samples are excluded. Explicit JSON exports are readable files outside the protected profile. Clearing local data removes the app’s installed models and resets the profile. This includes the writing model and saved style. Explicitly saved notes, user exports and clipboard contents remain separate.

## Verification

The normal test command uses isolated fixtures and a temporary SQLite profile. It does not start microphone capture, inject keys or change the user’s startup setting. Add a path to the public [JFK sample](https://github.com/ggml-org/whisper.cpp/blob/master/samples/jfk.wav) to run the optional speech check. With one argument the test downloads and verifies the Tiny model. With both arguments it uses a local model and additionally exercises the production WPF setup flow with a temporary profile. It checks the exact sample digest, scores normalized word edits, times recognition and checks that rejected results are kept out of history.

```powershell
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- .\jfk.wav
dotnet run --project backend/tests/Backend.Tests -c Release --no-build -- .\jfk.wav .\ggml-tiny.bin
```

For an SDK-only environment, build and test without the speech packages. This mode disables microphone and speech actions and never generates simulated transcripts in the Windows host.

```powershell
dotnet build backend/Backend.slnx -c Release -p:WithSpeech=false
dotnet backend/tests/Backend.Tests/bin/Release/net10.0-windows/Backend.Tests.dll
```

### Interactive insertion checks

Run `dotnet run --project backend/tests/FieldCheck -c Release --no-build` from a Windows desktop. This separate test uses the production shortcut and insertion code. It never opens the microphone. Use disposable inputs and keep the keyboard free during delivery.

1. Click an editable test field. Press **Ctrl + Shift + F11** once to capture, again to deliver. Release all modifiers. Check the actual field for exactly **Hello नमस्ते**. The “Sent” notice only reports OS acceptance.
2. Switch fields between presses. Neither field should change. Read-only and password fields should refuse capture.
3. To test external apps, enable the checkbox in FieldCheck. Open [LiltFieldCheck.html](tests/FieldCheck/LiltFieldCheck.html) locally in Chrome or Edge and use the first input. For Windows 11 Notepad, open a new empty file named `LiltFieldCheck.txt`. Repeat the two presses. Check the exact string and test one Undo. The external test uses English window titles and only accepts the named fixtures.
4. Close FieldCheck to release its shortcut. The main app has its own configurable shortcut and uses its own setup flow.

See the [Team A verification record](../docs/integration/TEAM_A_PROGRESS.md) for the tested scope and remaining acceptance work.
