# Team B handoff to Team A

**Status on 19 December 2026** · Team B's preview is in [frontend/](../../frontend/). Team A should add the production host, contracts and services in [backend/](../../backend/). No production services are connected yet. Shared handoff documents stay in `docs/integration/` at the repository root.

## Single-request Assistant · 20 December 2026

The production shell sends one microphone request through `SubmitSpeech(AssistantInput)` after a pause. The Windows host checks the current recording, transcript, destination and review status. Typed requests use `AskAssistant(AssistantInput)`. Questions produce an answer without an approval ID. An allowlisted local plan runs only if every step qualifies and the source field is empty. Plans requiring a file, site or clipboard operation still use the existing review dialog. The explicit routine review entry point retains `SendPrompt`. The standalone preview simulates interactions.

The primary controls in `AssistantView.xaml` are one microphone and a request field with an Enter shortcut. The second tap cancels. Source text, writing shortcuts and style controls are in **Writing tools**. Show a new Calculator result as verified only when the display check succeeds.

## Integrated routines · 20 December 2026

The integrated Windows host accepts `SaveRoutine(Routine)`, `TestRoutine(Routine|string)`, `RemoveRoutine(string)`, `DismissReminder(string)`, `ClearActivity` and `Undo(string)`. Undo takes the current one-use ID. A dry run returns `DryRun` without an approval. **Review in Assistant** submits the named command through `SendPrompt`. Display the complete step list in `Conversation` and show `PlanText` separately. No action begins until the matching approval is consumed. `TaskPercent`, `RunningPlan` and `TaskInfo` cover progress and cancellation. See [permissions and examples](../../backend/README.md#voice-commands-and-personal-routines).

## Integrated Assistant · 20 December 2026

On `team-a/backend`, the Windows host supports `SendPrompt(AssistantInput)`, `SaveAssistantStyle(string)`, `CancelTask` and `Authorise(AssistantApproval)`. The approval includes the proposal ID and the exact instruction, user-supplied text and style. The host checks both and consumes the proposal once. `WriterAvailable` enables model shortcuts. Local app and note requests are available independently. In the production shell, a completed `AssistantPrompt` take submits the command or question automatically. The preview remains simulated and accepts the original string payloads. The subsequent routines integration is described above. See [installation and limits](../../backend/README.md#offline-assistant).

## Quick review

The separate unsigned x64 preview archive includes the .NET Windows Desktop runtime. Extract the entire archive and open `UIPreview.exe`. No account or SDK is needed for that build. The preview begins at Home so reviewers can inspect every section. Use Setup for a nine-step walkthrough. F8 starts or stops simulated input, Escape cancels it, F9 shows a sample tray menu and F10 cycles through status examples. Keys work with the preview focused. Changing the displayed shortcut does not register a hotkey. Changes last for the session. Explicit clipboard and file export commands have real local effects. Use fictitious data.

The standalone website HTML is a review copy of the ten statically generated pages with inline CSS, local navigation and scripted examples. Use the Next.js source for changes and any future deployment.

## Rebuild the frontend

Run on Windows 11 x64 with a .NET 10 SDK, Node.js with npm and a browser installation for Playwright. Start each command block from the repository root.

```powershell
Set-Location frontend
dotnet build src/DesktopUI/DesktopUI.csproj -c Release
dotnet run --project tests/DesktopUI.Tests -- "$env:TEMP\VoiceUiReview"
dotnet run --project tools/UIPreview
dotnet publish tools/UIPreview -c Release -r win-x64 --self-contained true -o "$env:TEMP\VoiceUiPreview"
```

The desktop test executable uses an STA dispatcher, renders preview views, exercises requests, fails on WPF binding errors and writes sample PNGs if given an output folder. Once screenshots have been reviewed, copy `desktop.png` into `frontend/website/public` before building the site.

```powershell
Set-Location frontend/website
npm.cmd ci
npm.cmd exec -- playwright install chromium
npm.cmd run build
npm.cmd run typecheck
node ..\tests\Website.Tests\check.cjs "$env:TEMP\VoiceWebReview"
```

`npm.cmd run dev` is for local editing. The static site is generated in `frontend/website/out`. The browser test opens a temporary loopback server. It checks routes, anchors, viewport overflow, menu interaction, the demo and desktop accessibility rules. Review builds have no analytics, accounts, third-party fonts or microphone access. Keep `frontend/docs/design/brand.json` in the build context.

## App composition

The Windows host in `backend/src/App/` should reference [frontend/src/DesktopUI/DesktopUI.csproj](../../frontend/src/DesktopUI/DesktopUI.csproj). From that host directory the relative project path is `../../../frontend/src/DesktopUI/DesktopUI.csproj`. Leave `frontend/tools/UIPreview` and the test projects outside the production dependency graph. The app owns the dispatcher, shutdown policy, global shortcut, taskbar icon, window restoration and service disposal.

```csharp
// Inside Team A's composition root, on the UI thread
var shell = new DesktopUI.Shell(adapter, new DesktopUI.Dialogs());
var main = new DesktopUI.DesktopWindow(shell);
var overlay = new DesktopUI.ListeningWindow(shell);
if (needsSetup) shell.Navigate("Setup");
main.Show();
// Create on each tray open so selection and labels are current.
var menu = DesktopUI.TrayMenu.Create(shell, restoreMain, exitApplication);
```

Keep the window and shell references until app exit. Close the overlay and dispose the shell when shutting down. Keep the production manifest per-monitor DPI aware. The sample manifest is scoped to the preview. Restoring an application for review should be an explicit user gesture. Team A owns the original focus target and all actual insertion.

## Contract requests

[Presentation.cs](../../frontend/src/DesktopUI/ViewModels/Presentation.cs) defines a UI adapter input. Team A owns the shared interfaces under `backend/src/Contracts/`. Please provide the final contracts, their versions, composition root location and a local test host. Map them once behind `IPresentationHost`. Keep `IsPreview` false for production. Do not reuse `DemoHost` in the app.

| Team A service requested | Data and actions for the UI |
| --- | --- |
| IDictationService | Start, stop, cancel, pause, review and confirm. Preserve the destination for the whole session. Return from start once recording is armed so stop stays available. |
| IAudioDeviceService | Stable device identity mapped to unique labels, selected input, permissions, disconnects, test levels and recovery. |
| ISpeechModelService | Compatible and installed models, sizes, storage, download and local import progress, cancellation, integrity and errors. |
| ISettingsService | Validated local preferences, permission summaries, actual shortcut conflicts, setup completion, privacy and deletion. |
| IHistoryService | Filterable bounded records with stable IDs, timestamps, app names, original and processed text. Respect opt-in and retention. Delete, clear, copy and export on explicit requests. |
| IDictionaryService and ISnippetService | Validate typed entries, language and rules, perform matching, import, export and persistence. |
| IUsageStatisticsService | Supply real usage and the basis for time estimates. Use a clear unavailable label when data is absent. |
| IAccountService and ILicenseService | Account creation and sign-in surfaces, sign-out, device management, activation and plan description. Keep credentials outside this UI. |
| IUpdateService | Current and available versions, release notes, progress, verification, support and licence links. |
| IAssistantService and IAutomationService | Future opt-in context, drafts, step definitions and parameters, progress, per-action permission descriptions, approval IDs, cancellation, audit history and supported undo. Keep unavailable modules disabled. |

### Adapter semantics

- `Current` returns an immutable-in-use snapshot. Send `DataChanged` after publishing a replacement. The shell clones preferences for editing. Do not mutate previously published lists or options. Supply a bounded view of history. Keep entries and app identities out of the snapshot when history is disabled. The default is off.
- `ActivityChanged` carries a Session with one of twelve phases. Level is a fraction from 0 to 1. Percent is 0 to 100 or null for unknown progress. Keep high-frequency events separate from data refresh. Send short, sanitised notices. Raise Idle when inactive. The UI dispatches events onto its owning thread.
- `Current.Enabled` lists supported requests. Establish module availability before constructing the shell. Keep `SendPrompt` and `SaveRoutine` absent from V1. Rebuild the shell if module visibility changes. Enforce permissions, licensing, file checks and approval freshness again in the service.
- `RunAsync` returns a short, user-safe success message. Honour cancellation and throw on failure. Do expensive work off the dispatcher. Avoid returning secrets, stack traces or raw transcripts in notifications. Report recoverable problems via the correct session state.
- `Start` carries `CaptureTarget`. External is for a user-approved destination. SetupSample and AssistantPrompt return text to the named surface only. Do not insert or record them in general history. Echo the target in the completion Session. Unsolicited global shortcut sessions come from the app.
- `Apply` and `Finish` carry Preferences. `TestInput` carries a device label. `Download` carries the model name. `AddEntry` carries an Entry with an empty ID on creation. Delete and copy carry the selected record. Import/export carry `Shell.Transfer` containing the chosen path, snippet scope and filtered history IDs when applicable.
- `Confirm` carries the reviewed Session. `Authorise` carries the pending approval ID. Invalidate identifiers after use or whenever the proposed action, input or scope changes. The service must verify the target and exact action atomically before execution. `SaveRoutine` carries a Routine with typed step drafts. A test can carry a selected routine label or a draft. A real execution path needs stable service IDs and a separate permission review.

## Release gates

1. Integrate real services in a shared checkout. Validate installation prerequisites, model verification and a first run without internet or an account. Test unplugged devices, denied permissions, corrupt models, insufficient space, interruption, retry and cancellation.
2. Validate physical input, focus preservation, safe text insertion, hotkeys and tray lifecycle in real Windows apps. Test Hindi, English and mixed-language output with speakers. Verify local retention, disabled history, deletion, export, telemetry consent and no unexpected network traffic.
3. Check keyboard traversal, Narrator, contrast, 100/125/150/200 percent scaling and monitor movement. Test a long history and lower-powered hardware. Verify web behavior on Edge, Firefox, Safari and mobile devices.
4. Agree on final name, licence notices, support address, privacy and distribution terms, prices and entitlements. The pricing array in `frontend/website/app/content.ts` is a proposal only. Leave release and support settings unset until ready.
5. Stage a clean, signed, self-contained Windows production publish. Follow [the installer checklist](../../frontend/installer/README.md). Test clean install, upgrade, rollback and uninstall in disposable Windows environments. Verify the signed installer hash and download from the intended hosting environment. Obtain owner approval before any public release. There is no upload or publication step in this package.
