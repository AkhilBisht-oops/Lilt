# Backend · Team A

Add the production code in this directory. The initial handoff contains the frontend preview only.

Start with the [integration guide](../docs/integration/TEAM_B_HANDOFF.md). When bringing in an existing checkout, copy its source files into this folder and keep Git metadata, secrets, generated output and model weights out of the commit.

## Suggested layout

| Path relative to this folder | Responsibility |
| --- | --- |
| `src/App/` | Windows entry point, dependency injection and tray lifecycle |
| `src/Contracts/` | Service interfaces, data types and events |
| `src/` | Audio, speech, text processing, storage, Windows integration and other core services |
| `api/` | ASP.NET Core services |
| `tests/` | Backend and integration tests |

The Windows host can reference [DesktopUI](../frontend/src/DesktopUI/DesktopUI.csproj). Keep the preview host and simulated services in the frontend development tools. Team A owns contract definitions and production composition. Coordinate changes to the [UI adapter](../frontend/src/DesktopUI/ViewModels/Presentation.cs) with Team B.

To start from a fresh clone, run these commands from the repository root.

```powershell
git switch -c team-a/backend
Set-Location backend
```

After adding the production files, review the staged paths and open a pull request against `main`. Keep Team B's work in [frontend/](../frontend/).
