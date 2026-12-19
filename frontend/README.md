# Frontend · Team B

This folder contains the Windows interface and product website. Run the following commands from `frontend/` on Windows with a .NET 10 SDK.

```powershell
dotnet build src/DesktopUI/DesktopUI.csproj -c Release
dotnet run --project tests/DesktopUI.Tests
dotnet run --project tools/UIPreview
```

The [preview](tools/UIPreview/) uses simulated input. Production services belong in [backend/](../backend/). Use the [integration guide](../docs/integration/TEAM_B_HANDOFF.md) for the adapter contract and the browser test commands.

## Website

From `frontend/`, use Node.js and npm to build the static site.

```powershell
Set-Location website
npm.cmd ci
npm.cmd run build
npm.cmd run typecheck
```

Keep [brand.json](docs/design/brand.json) with this folder when building the website, desktop library or installer. See the [design review](docs/design/REVIEW.md), [installer checklist](installer/README.md) and [test results](../docs/integration/TEAM_B_PROGRESS.md).
