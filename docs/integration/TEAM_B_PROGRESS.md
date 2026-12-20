# Team B progress

## One-tap Assistant · 20 December 2026

- Replaced the approval instructions and multiple button rows with a microphone and one request field in `AssistantView.xaml`. Writing and translation controls remain in the collapsed **Writing tools** section. Enter submits a typed request. A second tap cancels listening.
- Updated `Shell.cs`, `Presentation.cs` and `DesktopUI.Tests` for direct requests, pause detection and cancellation. The Windows UI suite passed 120 checks, including compact and full-size layouts. The earlier two-recording approval flow described below is superseded.

## Assistant command previews · 20 December 2026

- Updated `AssistantView.xaml`, `Presentation.cs` and `Shell.cs`. A recognized spoken command now shows a preview and approval instructions. A separate recording of “Run” can approve the displayed command. Editing the input clears approval. A new instruction replaces the previous recording.
- Added a Calculator example and parameter hint. The preview shows the arithmetic and local answer. The completion message reports whether Windows Calculator displayed that result.
- Checked 117 offscreen UI cases. The integrated shell tests also cover two separate recordings, cancellation by editing, duplicate approvals, unrecognized speech and the confirmation dialog for saving a note.

## Routines and app control · 20 December 2026

- Connected the production Routines screen, including an optional two-step starter, saved voice triggers, parameter hints, an ordered editor, testing, removal, review, progress, cancellation, reminders, session activity and window undo. Assistant shows the proposed steps and text before approval. A reminder banner appears in the main window.
- Modified `frontend/src/DesktopUI/Workflows/RoutinesView.xaml`, `Assistant/AssistantView.xaml`, `Views/MainView.xaml`, `ViewModels/Presentation.cs` and `ViewModels/Shell.cs`. Updated the separate simulated host and UI tests. No new UI packages. See the [handoff](TEAM_B_HANDOFF.md) for the integrated request contracts and the [Team A report](TEAM_A_PROGRESS.md) for engine changes.
- Verified compact and desktop layouts, starter and custom drafts, testing without execution, cancellation, removal, approval invalidation and review navigation. The integrated Windows shell uses a temporary profile, test confirmation responses and intercepted application effects. Manually review screen readers, real window ownership and spoken Hindi commands before release.

## Assistant integration · 20 December 2026

- The production Assistant screen now accepts typed or spoken instructions, optional source text and a writing preference. Users can narrow a pasted passage to a highlight, inspect a proposed action, cancel generation, discard results or use a result as the next source. Automatic capture of other windows, general app control, sending and routines remain outside this phase.
- Updated `frontend/src/DesktopUI/Assistant/AssistantView.xaml`, its code-behind, `ViewModels/Presentation.cs` and `ViewModels/Shell.cs`. Synchronized `frontend/tools/UIPreview/DemoHost.cs` and `frontend/tests/DesktopUI.Tests/Program.cs`. The integrated host on `team-a/backend` supplies [typed actions and approvals](TEAM_B_HANDOFF.md). The production host accepts an instruction and a separate approval. Editing a draft invalidates any previous approval.
- No new UI packages. The [optional offline model](../../backend/README.md#offline-assistant) uses the existing Tara runtime. A missing model leaves only local note and app actions available in production. The separate preview uses examples only.
- All 107 offscreen Windows preview checks passed, including compact layout, private instruction capture, selection, style saving, follow-up drafts and rejected stale approvals. Manually test keyboard navigation, large fonts, screen readers, headset speech and draft quality before release. The integrated build is for local development.

## 19 December 2026 · Windows local time

## Repository split · 19 December 2026

- The original Team B source, tests, preview, website, installer and design files now live in [frontend/](../../frontend/). The 62 moved files are byte-for-byte identical to the previous upload. Only documentation was added or edited.
- [backend/](../../backend/) is reserved for Team A. Its README identifies the integration boundary and proposed folder layout. No backend source was present in the original commit.
- Added the two team READMEs, updated the root README and kept the [handoff](TEAM_B_HANDOFF.md) and this report at their original shared URLs. No dependencies, contracts, permissions, application code or build settings changed.
- The relocated desktop library built in Release mode with no warnings or errors. All 87 desktop checks passed. The installer wrapper parsed successfully and rejected the preview. All 42 relative documentation links and three project references or resources resolved.
- The relocated Next.js site compiled with the cached dependencies. The Windows test environment needed a temporary native path resolver for Node.js. This local helper is outside the repository. The outstanding production service and release checks below still apply.
- Team A can now branch from the updated main branch and place its host, contracts, engines and tests inside the backend folder. Team B continues implementation in the frontend folder.

## Initial interface delivery

**Ready for private interface review. Public beta blocked.** The initial inspection found no shared repository, production entry point, service definitions or solution. No Team A files, global dependency configuration or credentials were created or changed. The provisional name is Lilt, configured in [brand.json](../../frontend/docs/design/brand.json). This is a single development session covering the frontend part of the five-day plan. No release dates are certified.

## Completed work and screens

- Created the WPF component library with constructor-injected host and prompts, MVVM commands, a navigation shell, per-section controls, reusable styles, light/dark/system preference, status and error surfaces, reduced movement and a separate sample application. The sample application has no recording, insertion, model, database or automation engine.
- Built Home, nine setup stages, the floating overlay, History, Dictionary, Snippets and Settings across General, Audio, Dictation, Models, Privacy, Account, Updates and About. History is off by default. Tray menu actions are supplied as a WPF component. System tray registration belongs to Team A.
- Prepared optional Assistant and Routines sections for sample context, prompts, response review, parameters, step sequences, permissions, progress, cancellation and activity. Production account, authentication, subscription, activation, device, update and undo actions require supported services. This review has no connected providers.
- Built ten website routes for home, features, download status, pricing, guide, FAQ, privacy, terms, support and releases. The site includes the actual WPF preview screenshot and clearly labelled scripted English, Hindi and Hinglish examples. Pricing is provisional. Public download, sales and support contact remain unconfigured.
- Supplied a per-user installer configuration with a staging-only wrapper. Prepared a portable website review copy and an unsigned self-contained Windows UI archive outside the source tree. The source handoff includes the [design notes](../../frontend/docs/design/DESIGN_SYSTEM.md), [screenshots](../../frontend/docs/design/REVIEW.md) and [integration guide](TEAM_B_HANDOFF.md).

## Dependencies and tools

| Scope | Added or used |
| --- | --- |
| Desktop | .NET SDK 10.0.405 in the workspace and Windows Desktop runtime 10.0.16 for win-x64. Framework WPF and Windows APIs. No extra desktop NuGet library references. |
| Site | Next.js 16.5.3, React and React DOM 19.3.1. TypeScript 5.9.3, Tailwind CSS and its PostCSS plugin 4.3.5. Node and React type packages pinned by the website lockfile. |
| Tests | Custom STA WPF executable, Playwright 1.66.1 with local Chromium, @axe-core/playwright 4.13.0. |
| Local preparation | Prettier 3.6.2 and dotnet format for layout. Python, Beautiful Soup and lxml for local source preparation, review export and packaging only. No Python runtime is needed in the product. |
| Distribution | PowerShell and proposed Inno Setup 6. No compiler, code signing service or paid service was installed or activated for distribution. |

## Verification results

| Check | Result |
| --- | --- |
| Desktop build and self-contained publish | Passed for Windows x64. WPF project builds separately from the preview. |
| Desktop tests | 87 checks passed. Offscreen rendering at 1120 × 730 and a compact 740 × 540 view, both light and dark previews, settings categories, setup steps, disabled history and filters, dictionary updates, model workflow, simulated recording, stale approvals, isolated sample destinations, cancellation, tray structure and all twelve state values. No binding errors reported by the harness. |
| Overlay | Checked Win32 no-activation style and WPF flags. Showed the transparent test window without activation, checked a missing-input state and verified hiding on Idle. External target focus through a real insertion is still untested. |
| Windows archive | ZIP integrity check passed for 405 entries. Launched the extracted executable in hidden smoke mode. It rendered the main window and exited with code 0. The archive is unsigned and for internal evaluation only. |
| Next.js production build and separate typecheck | Passed. Next.js logged a warning about ignoring an unrelated home-directory lockfile. No change was made outside this project to address that warning. |
| Browser tests | Ten pages passed at 1440, 390 and 320 CSS pixels in Chromium. Checked link targets, anchors, screenshot decoding, overflow, mobile navigation and the three demo interactions. No violations reported by the selected WCAG 2.0/2.1 A and AA axe rules at 1440 px. Accessibility sign-off still requires manual testing. |
| Standalone review HTML | Ten local routes, three timed examples, embedded screenshot, mobile menu and zero HTTP requests passed in Chromium. |
| Installer | PowerShell syntax passed and the preview was rejected by the production packaging guard. No compiler or signed production publish was available. No installation, upgrade, uninstall, public download or signature verification of a release has been performed. |

## Issues and remaining risks

Fixed a null window source during native overlay setup, hidden-history application label leakage, premature model selection, stale approval handling and missing setup/assistant input isolation. The checks above passed after those fixes. They do not establish a bug-free release.

- There is no end-to-end speech result, verified language accuracy, real hotkey, system tray registration, persistent data, offline model installation or tested third-party application insertion. The preview uses fixed sample shortcuts and in-memory data. Some controls are disabled until host capabilities are supplied.
- Storage estimates and compatibility depend on service data. The interface language currently offers English. Model, dictionary and snippet interchange formats, keyboard conflict handling and user-facing error mappings require final agreement.
- Physical mixed-DPI monitors, focus restoration across real applications, OS theme changes while running, very large histories, Narrator, high contrast, keyboard-only review, physical phones and non-Chromium browsers remain unverified.
- Final branding, plan entitlements, public policies, support address, licensing review, compiler choice and release signing are open. Do not use the internal review build as the production download.

## Required integration and next work

Team A should provide the checkout and final signatures for IDictationService, IAudioDeviceService, ISpeechModelService, ISettingsService, IHistoryService, IDictionaryService, ISnippetService, IUsageStatisticsService, IAccountService, ILicenseService, IUpdateService, IAssistantService and IAutomationService, or their equivalents. The presentation host here is local to DesktopUI. See the [adapter and payload mapping](TEAM_B_HANDOFF.md) before connecting the production dependency graph.

Next, map the V1 capabilities, run real first-use and interruption tests, then complete the accessibility and display matrix. Test a signed production installer on clean Windows machines, verify the final download and obtain owner approval for publication. Leave future modules disabled in V1 until their respective services pass acceptance.

## Files created and modified

The following inventory lists the initial delivery at its current paths. The repository split also added frontend/README.md and backend/README.md and updated the root README.md. Build outputs, SDK, caches and node_modules are outside the source handoff.

```text
frontend/docs/design/brand.json
frontend/docs/design/DESIGN_SYSTEM.md
frontend/docs/design/REVIEW.md
frontend/docs/design/screens/dark.png
frontend/docs/design/screens/editor.png
frontend/docs/design/screens/overlay.png
frontend/docs/design/screens/records.png
frontend/docs/design/screens/setup-4.png
frontend/docs/design/screens/web-1440.png
frontend/docs/design/screens/web-320.png
docs/integration/TEAM_B_HANDOFF.md
docs/integration/TEAM_B_PROGRESS.md
frontend/installer/.gitignore
frontend/installer/Build.ps1
frontend/installer/README.md
frontend/installer/Windows.iss
frontend/src/DesktopUI/.gitignore
frontend/src/DesktopUI/Assistant/AssistantView.xaml
frontend/src/DesktopUI/Assistant/AssistantView.xaml.cs
frontend/src/DesktopUI/Controls.cs
frontend/src/DesktopUI/Dashboard/DashboardView.xaml
frontend/src/DesktopUI/Dashboard/DashboardView.xaml.cs
frontend/src/DesktopUI/DesktopUI.csproj
frontend/src/DesktopUI/Dictionary/EntriesView.xaml
frontend/src/DesktopUI/Dictionary/EntriesView.xaml.cs
frontend/src/DesktopUI/History/HistoryView.xaml
frontend/src/DesktopUI/History/HistoryView.xaml.cs
frontend/src/DesktopUI/Onboarding/SetupView.xaml
frontend/src/DesktopUI/Onboarding/SetupView.xaml.cs
frontend/src/DesktopUI/Overlay/ListeningWindow.xaml
frontend/src/DesktopUI/Overlay/ListeningWindow.xaml.cs
frontend/src/DesktopUI/Settings/SettingsView.xaml
frontend/src/DesktopUI/Settings/SettingsView.xaml.cs
frontend/src/DesktopUI/Styles/System.xaml
frontend/src/DesktopUI/ViewModels/Presentation.cs
frontend/src/DesktopUI/ViewModels/Shell.cs
frontend/src/DesktopUI/Views/DesktopWindow.cs
frontend/src/DesktopUI/Views/MainView.xaml
frontend/src/DesktopUI/Views/MainView.xaml.cs
frontend/src/DesktopUI/Workflows/RoutinesView.xaml
frontend/src/DesktopUI/Workflows/RoutinesView.xaml.cs
frontend/tests/DesktopUI.Tests/.gitignore
frontend/tests/DesktopUI.Tests/DesktopUI.Tests.csproj
frontend/tests/DesktopUI.Tests/Program.cs
frontend/tests/Website.Tests/check.cjs
frontend/tools/UIPreview/.gitignore
frontend/tools/UIPreview/DemoHost.cs
frontend/tools/UIPreview/preview.manifest
frontend/tools/UIPreview/Program.cs
frontend/tools/UIPreview/UIPreview.csproj
frontend/website/.gitignore
frontend/website/app/[slug]/page.tsx
frontend/website/app/content.ts
frontend/website/app/Demo.tsx
frontend/website/app/globals.css
frontend/website/app/layout.tsx
frontend/website/app/page.tsx
frontend/website/app/Parts.tsx
frontend/website/next.config.mjs
frontend/website/package-lock.json
frontend/website/package.json
frontend/website/postcss.config.mjs
frontend/website/public/desktop.png
frontend/website/tsconfig.json
```
