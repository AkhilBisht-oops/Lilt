# Test Lilt on Windows

For a fresh checkout with a system .NET 10 SDK, follow the [backend build instructions](backend/README.md#build-and-run). Use the commands below for the self-contained Windows development setup.

## Prepare an offline development copy

1. Open [Lilt.code-workspace](Lilt.code-workspace) from the repository root. Lilt can also open this workspace in Antigravity IDE.
2. Use a local .NET 10 x64 SDK in `.local\sdk` and a populated NuGet package feed in `.local\feed`. The launcher looks for `.local\sdk\dotnet.exe`.
3. Copy [global.json](backend/tools/offline/global.json) and [NuGet.Config](backend/tools/offline/NuGet.Config) from `backend\tools\offline` into the repository root for this setup only. The templates select the offline SDK and feed. Keep the root copies out of Git.
4. The offline speech test needs the public `.local\jfk.wav` sample and the verified `.local\ggml-tiny.bin` model. The SDK, packages, models, recordings and user profiles are excluded from the repository.

## Start the app

Choose **Terminal → New Terminal** in VS Code and run the following command.

```powershell
.\run.cmd
```

In a separate PowerShell window, change to the repository root first. If Lilt is already open, use the system tray to bring it back. Quit from the tray before rebuilding after a code change.

1. Choose a language and microphone in Setup. The **Test microphone** button listens briefly to show the input level.
2. If no model is installed, use **Download selected** or **Import local model** and select `.local\ggml-tiny.bin`.
3. At **Try voice typing**, select **Start dictation**, speak a short phrase, then select **Stop dictation**. The sample appears in Setup. It stays out of history.
4. Finish setup to enable **Ctrl + Shift + Space**. Focus a blank Notepad tab, press the shortcut, speak, then press it again to stop. For unsupported fields, review the text before choosing whether to copy it.
5. Use the tray menu to quit completely. Leave launch at sign-in disabled for this development copy so it always starts with the workspace environment.

## Other commands

| Command | Purpose |
| --- | --- |
| `.\run.cmd test` | Run the offline checks with public audio and a temporary profile, then check app startup. It does not open the microphone. |
| `.\run.cmd build` | Build the backend solution in Release mode. |
| `.\run.cmd smoke` | Build the desktop app, check startup in a temporary profile, and exit. |

The VS Code command **Tasks: Run Task** also offers Open, Test and Build actions. The commands work without a C# extension.

## Local files

- `backend\Backend.slnx` is the .NET solution. `frontend\src\DesktopUI` contains the shared WPF interface.
- `.local` contains .NET 10, packages, the Tiny model, test audio, caches and local user data. It is hidden in VS Code and excluded from Git. Keep it private.
- The launcher sets `LILT_DATA_DIR` to the absolute path of `.local\profile` in this workspace. History starts off.
- The launcher restores from the offline packages you provided. No global .NET installation or online account is needed.
