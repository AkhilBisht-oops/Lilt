# Lilt

Offline-first voice typing for Windows 11 x64. This branch includes the desktop app, local speech recognition and voice commands. See the [Windows build guide](backend/README.md#build-and-run) or [offline workspace setup](START-HERE.md). The separate UI preview uses simulated data.

## Where to work

| Folder | Owner | Contents |
| --- | --- | --- |
| [frontend/](frontend/) | Team B | WPF library, UI preview, website, installer configuration, design and frontend tests |
| [backend/](backend/) | Team A | Destination for the production Windows host, service contracts, engines, storage, APIs and backend tests |
| [docs/integration/](docs/integration/) | Both teams | [Team A handoff](docs/integration/TEAM_B_HANDOFF.md) and [Team B progress](docs/integration/TEAM_B_PROGRESS.md) |

Both teams work from the same repository. Start a branch from the latest `main`, keep changes in the appropriate folder and coordinate shared contracts through the handoff. The folders organize code ownership. Repository access applies to both folders.

![Windows preview with sample data](frontend/website/public/desktop.png)

## Run the preview

Use a .NET 10 SDK on Windows. Run these commands from the repository root.

```powershell
dotnet run --project frontend/tests/DesktopUI.Tests
dotnet run --project frontend/tools/UIPreview
```

With the preview focused, press **F8** for simulated dictation, **Esc** to cancel, **F9** for the tray menu or **F10** to cycle overlay states. Clipboard and file exports have real local effects. Use sample data.

## Run the website

Use Node.js and npm. The [integration guide](docs/integration/TEAM_B_HANDOFF.md) covers the production build and browser checks.

```powershell
Set-Location frontend/website
npm.cmd ci
npm.cmd run dev
```

See the [design review](frontend/docs/design/REVIEW.md) and [installer checklist](frontend/installer/README.md). The repository contains source and review assets. The installer and public beta are pending.
