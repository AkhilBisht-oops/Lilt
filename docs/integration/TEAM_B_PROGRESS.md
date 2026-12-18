# Team B progress
## 19 December 2026 · Windows local time

## Decision

**Ready for private interface review. Public beta blocked.** The initial inspection found no shared repository, production entry point, service definitions or solution. No Team A files, global dependency configuration or credentials were created or changed. The provisional name is Lilt, configured in [brand.json](../design/brand.json). This is a single development session covering the frontend part of the five-day plan. No release dates are certified.

## Completed work and screens

- Created the WPF component library with constructor-injected host and prompts, MVVM commands, a navigation shell, per-section controls, reusable styles, light/dark/system preference, status and error surfaces, reduced movement and a separate sample application. The sample application has no recording, insertion, model, database or automation engine.
- Built Home, nine setup stages, the floating overlay, History, Dictionary, Snippets and Settings across General, Audio, Dictation, Models, Privacy, Account, Updates and About. History is off by default. Tray menu actions are supplied as a WPF component. System tray registration belongs to Team A.
- Prepared optional Assistant and Routines sections for sample context, prompts, response review, parameters, step sequences, permissions, progress, cancellation and activity. Production account, authentication, subscription, activation, device, update and undo actions require supported services. This review has no connected providers.
- Built ten website routes for home, features, download status, pricing, guide, FAQ, privacy, terms, support and releases. The site includes the actual WPF preview screenshot and clearly labelled scripted English, Hindi and Hinglish examples. Pricing is provisional. Public download, sales and support contact remain unconfigured.
- Supplied a per-user installer configuration with a staging-only wrapper. Prepared a portable website review copy and an unsigned self-contained Windows UI archive outside the source tree. The source handoff includes the [design notes](../design/DESIGN_SYSTEM.md), [screenshots](../design/REVIEW.md) and [integration guide](TEAM_B_HANDOFF.md).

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

The initial progress note was updated at session end. All other files in the inventory were created in this session. No pre-existing project files were modified. Build outputs, SDK, caches and node_modules are outside the source handoff.

```text
docs/design/brand.json
docs/design/DESIGN_SYSTEM.md
docs/design/REVIEW.md
docs/design/screens/dark.png
docs/design/screens/editor.png
docs/design/screens/overlay.png
docs/design/screens/records.png
docs/design/screens/setup-4.png
docs/design/screens/web-1440.png
docs/design/screens/web-320.png
docs/integration/TEAM_B_HANDOFF.md
docs/integration/TEAM_B_PROGRESS.md
installer/.gitignore
installer/Build.ps1
installer/README.md
installer/Windows.iss
src/DesktopUI/.gitignore
src/DesktopUI/Assistant/AssistantView.xaml
src/DesktopUI/Assistant/AssistantView.xaml.cs
src/DesktopUI/Controls.cs
src/DesktopUI/Dashboard/DashboardView.xaml
src/DesktopUI/Dashboard/DashboardView.xaml.cs
src/DesktopUI/DesktopUI.csproj
src/DesktopUI/Dictionary/EntriesView.xaml
src/DesktopUI/Dictionary/EntriesView.xaml.cs
src/DesktopUI/History/HistoryView.xaml
src/DesktopUI/History/HistoryView.xaml.cs
src/DesktopUI/Onboarding/SetupView.xaml
src/DesktopUI/Onboarding/SetupView.xaml.cs
src/DesktopUI/Overlay/ListeningWindow.xaml
src/DesktopUI/Overlay/ListeningWindow.xaml.cs
src/DesktopUI/Settings/SettingsView.xaml
src/DesktopUI/Settings/SettingsView.xaml.cs
src/DesktopUI/Styles/System.xaml
src/DesktopUI/ViewModels/Presentation.cs
src/DesktopUI/ViewModels/Shell.cs
src/DesktopUI/Views/DesktopWindow.cs
src/DesktopUI/Views/MainView.xaml
src/DesktopUI/Views/MainView.xaml.cs
src/DesktopUI/Workflows/RoutinesView.xaml
src/DesktopUI/Workflows/RoutinesView.xaml.cs
tests/DesktopUI.Tests/.gitignore
tests/DesktopUI.Tests/DesktopUI.Tests.csproj
tests/DesktopUI.Tests/Program.cs
tests/Website.Tests/check.cjs
tools/UIPreview/.gitignore
tools/UIPreview/DemoHost.cs
tools/UIPreview/preview.manifest
tools/UIPreview/Program.cs
tools/UIPreview/UIPreview.csproj
website/.gitignore
website/app/[slug]/page.tsx
website/app/content.ts
website/app/Demo.tsx
website/app/globals.css
website/app/layout.tsx
website/app/page.tsx
website/app/Parts.tsx
website/next.config.mjs
website/package-lock.json
website/package.json
website/postcss.config.mjs
website/public/desktop.png
website/tsconfig.json
```
