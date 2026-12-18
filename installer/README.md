# Windows installer staging

This configuration targets a per-user Windows 11 x64 install. It creates a Start menu shortcut and registers an uninstaller. It has no auto-launch or upload step. No installer has been built. A release requires Team A's production application.

## Inputs

- Use a team-approved Inno Setup 6 compiler supporting `x64os`. Check the applicable commercial terms before adoption.
- Use an isolated self-contained `win-x64` production publish with a signed application executable and `THIRD-PARTY-NOTICES.txt`. Review the publish file list and signatures explicitly. Keep credentials, debugging symbols, logs, sample data, preview binaries and test projects out of the folder. The script checks common mistakes and the executable's signature status. It does not validate every package dependency or the expected signer identity.
- Confirm the name in `../docs/design/brand.json` and approve the provisional AppId before first release. Keep that identifier constant for later upgrades.
- Supply a numeric three-component version. Run the following from the project directory after defining the production paths.

```powershell
.\installer\Build.ps1 -PublishDirectory $publishDirectory -EntryExe $executableName -Version $version -Compiler $compilerPath
```

The wrapper passes local definitions to `Windows.iss`. Staging outputs go in `installer/artifacts`. Configure release signing for the uninstaller and setup with the owner's signing process. Do not embed secrets in this project. Check the final signatures, expected publisher, version and SHA-256 against the approved build.

## Verification before release

| Test | Acceptance |
| --- | --- |
| Clean machine | Windows 11 x64 standard user can install, launch and reach first run without an SDK. Validate display name and shortcuts. |
| Offline and recovery | No required login. Verify model import, missing microphone handling, insufficient storage and interrupted installation. |
| Upgrade and rollback | Close the tray process safely, retain consent and preferences, check old file removal and exercise the rollback path. |
| Uninstall | Verify process shutdown, shortcut and binary removal. Agree retention and deletion rules with Team A. Preserve user exports. |
| Distribution | Confirm the final signed file and digest, verify the actual HTTPS download and test a clean installation from that download. |

The staging configuration has no data migration, signing credentials, bundled speech model, production icon design approval or deployment pipeline. Keep the website download disabled until the release checks and owner approval are complete.
