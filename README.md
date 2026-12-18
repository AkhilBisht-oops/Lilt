# Lilt

Offline-first voice typing for Windows 11 x64. This repository contains the **Team B interface preview** and the integration guide for Team A. The sample runs without a microphone, model, account or production service.

**[Start with the Team A handoff](docs/integration/TEAM_B_HANDOFF.md)** · [Test results and open issues](docs/integration/TEAM_B_PROGRESS.md) · [Design review](docs/design/REVIEW.md)

![Windows preview with sample data](website/public/desktop.png)

## Run the preview

Use a .NET 10 SDK on Windows. Run these commands from the repository root.

```powershell
dotnet run --project tests/DesktopUI.Tests
dotnet run --project tools/UIPreview
```

With the preview focused, press **F8** for simulated dictation, **Esc** to cancel, **F9** for the tray menu or **F10** to cycle overlay states. Clipboard and file exports have real local effects. Use sample data.

## Run the website

Use Node.js and npm. The [integration guide](docs/integration/TEAM_B_HANDOFF.md) covers the production build and browser checks.

```powershell
Set-Location website
npm.cmd ci
npm.cmd run dev
```

## Integration ownership

| Area | Next action |
| --- | --- |
| Team A | Add the shared contracts, composition root and production services. Keep the original text target under host control. |
| Team B | Connect the WPF presentation adapter to the agreed contracts, then verify the user flows with real services. |

The production app should reference [DesktopUI](src/DesktopUI) only. Keep [UIPreview](tools/UIPreview) isolated. The [installer configuration](installer/README.md) is for staging a signed production build when available. No speech model, installer, release binary, credentials or public deployment is included.
