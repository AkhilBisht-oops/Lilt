# Team A development record · 19 December 2026

**Status** · Integrated source and tests on `team-a/backend`. The original preview and website are unchanged. No public release, installer, account integration, personal recordings or build artifacts were produced for distribution.

## Implemented

- Added [backend/Backend.slnx](../../backend/Backend.slnx), contracts, core processing, a native speech adapter, the Windows host and backend tests. [Build instructions](../../backend/README.md) cover the full and SDK-only configurations.
- Connected the host through [IPresentationHost](../../frontend/src/DesktopUI/ViewModels/Presentation.cs). The host coordinates model installation, recording, recognition, confirmation, tray actions, privacy settings, dictionary, snippets and usage. Future actions stay outside the enabled request set.
- Added the [Windows verification workflow](../../.github/workflows/verify-speech.yml). It has read-only repository permissions, a 12-minute timeout and no artifact upload. The push trigger is limited to changes to that workflow file on this branch.

## Evidence

| Check | Result and scope |
| --- | --- |
| [GitHub Actions run 50456676804](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50456676804) at [aae735c](https://github.com/AkhilBisht-oops/Lilt/commit/aae735cfcdaea6ddc177a5190683771502eb12a2) | Windows build with speech dependencies completed with zero warnings and errors. The first 56 checks passed. The optional public sample run passed 58 checks in total, including recognizing the word “country” with the verified multilingual model. |
| Follow-up local Windows build | After the CI run, the global shortcut was gated on setup completion, local reset now unregisters it, and a cancelled mutation is rejected. The SDK-only build passed 61 checks and the hidden host startup test exited with code 0. Local NuGet network access was blocked. These changes have not had a second hosted speech run. |
| Team B regression tests | 87 desktop preview checks passed. The production application references the WPF library only. The tests and preview remain separate. |

## Local Windows integration · 19 December 2026

The full Release build ran locally with the speech packages restored from a local NuGet feed. The workflow file was unchanged. The model, sample audio, app binaries and test profiles stay outside Git.

| Check | Observed result |
| --- | --- |
| Speech-enabled build | Zero errors and warnings. 111 checks passed with the public audio and local model. The hidden desktop startup check returned 0. |
| WPF setup | The production shell used a temporary profile, playback input and test shortcut registration. Missing-model blocking, import, sample transcription, shortcut collision and recovery, hold release, cancellation, pause and resume passed. |
| Offline speech | The [11-second public sample](https://github.com/ggml-org/whisper.cpp/blob/master/samples/jfk.wav) scored 0 edits across 22 normalized English words in each of three timed runs. Stop-to-result times were 2,038, 1,491 and 1,498 ms. Peak test process working set was 274.3 MiB. |
| Model access | Holding the verified model open reduced the observed start delay from 297–615 ms to 0–3 ms in playback fixtures. This excludes device startup and first-time verification. Blocking external writes, reinstall, removal and rejection of a corrupt replacement passed. |
| Interactive Windows checks | The test shortcut delivered `Hello नमस्ते` to two WPF fields and a Chrome input. Moving focus blocked delivery. Read-only and password boxes refused capture in WPF. Chrome blocked a switch to the password input. |
| Notepad | A keystroke-based run lost three Devanagari characters. After changing the verified editor to a single selection replacement, all 12 characters appeared in three consecutive runs. One Undo cleared each result. |
| Separate builds | The speech-disabled build passed 64 checks. The desktop preview passed its 87 offscreen checks. |

Counts overlap. The single English clip cannot predict recognition accuracy on other speech. The interactive test sends a fixed Unicode phrase and establishes text delivery only. No microphone was opened. No real messages or private documents were used as destinations.

## Next acceptance work

1. Run two physical microphone tests with English, Hindi and mixed speech. Measure short-phrase latency, check silence in noisy rooms and confirm device disconnect recovery. Hinglish currently selects automatic language detection. Roman-script output is not guaranteed.
2. Test physical toggle and hold modes, reserved shortcuts, tray exit, rapid cancellations, UI Automation timeouts and permission boundaries. Verify Word, VS Code and an isolated unsent messaging draft before claiming wider app support. Review the clipboard wording and fallback behavior with Team B.
3. Check setup on a clean offline computer with a locally imported model. Test denied permissions, corrupt profiles, interrupted downloads and storage exhaustion. Verify explicit opt-in, history deletion and exported-file handling.
4. Assess longer histories, lower-end CPU performance, accessibility and installation. The native recognizer still loads the model for each dictation. Formatting uses rules and model punctuation. Advanced grammar correction, account services, synchronization, billing, assistant execution, automation, signed releases and the hosted ASP.NET Core service are separate work.
