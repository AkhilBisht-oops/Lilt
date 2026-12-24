using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using DesktopUI;
using Voice.Contracts;
using Voice.Core;
using Voice.Speech;
using Microsoft.Win32;

namespace Voice.App;

public sealed partial class Host : IPresentationHost, IDisposable
{
    readonly ILocalStore store;
    readonly Models models;
    readonly WindowsSpeech? engine;
    readonly IAudioDeviceService devices;
    readonly Dictation dictation;
    readonly ITextInsertion insertion;
    readonly SynchronizationContext ui;
    readonly HashSet<string> installed = [];
    IReadOnlyList<InputDevice> inputs = [];
    Profile profile;
    bool paused, disposed, shortcutUnavailable;
    CancellationTokenSource? busy;
    public IShortcutRegistration? Shortcut { get; set; }
    public Action? OpenWindow { get; set; }
    public bool IsPreview => false;
    public Snapshot Current { get; private set; }
    public Session Activity { get; private set; } = new();
    public event Action? DataChanged;
    public event Action<Session>? ActivityChanged;

    public Host(ILocalStore store, Models models, IAudioDeviceService devices, ISpeechService speech,
        ITextInsertion insertion, SynchronizationContext context, IAssistantService? assistant = null,
        IAssistantActions? assistantActions = null, IWindowControl? windowControl = null, ICalculator? calculatorService = null, IAgentBrain? agentBrain = null)
    {
        windows = windowControl ?? new WindowControl();
        calculator = calculatorService ?? new WindowsCalculator(windows);
        writer = assistant ?? new LocalWriter(models.ProfileRoot);
        actions = assistantActions ?? new WindowsAssistantActions(models.ProfileRoot);
        AppCatalog = actions is WindowsAssistantActions ? new WindowsAppCatalog() : null;
        notesRuntime = new NotesRuntime(models.ProfileRoot);
        Notes = new(notesRuntime, store as INoteStore, insertion);
        agent = agentBrain ?? new AgentBrain(notesRuntime);
        offlineOnly = agent.Available;
        this.store = store; this.models = models; this.devices = devices; this.insertion = insertion; ui = context;
        engine = speech as WindowsSpeech;
        if (engine != null) engine.ResolveProbe = ct => models.ResolveAsync(Models.Tiny.Name, ct);
        var loaded = Profile.Read(store);
        profile = loaded.Prune(DateTime.Now);
        if (profile.History.Length != loaded.History.Length) profile.Write(store);
        dictation = new Dictation(devices, speech, models, insertion, item => Save(profile.Append(item, DateTime.Now)), ui);
        dictation.Changed += Forward;
        RefreshDevices();
        Current = Snapshot();
    }
    public bool NeedsSetup => !profile.Ready;
    public bool Active => Notes.Active || Activity.Active || Activity.NeedsReview || busy != null;
    public void RefreshDevices()
    {
        try { inputs = devices.Enumerate(); } catch { inputs = []; }
        var match = inputs.FirstOrDefault(d => d.Id == profile.DeviceId);
        if (string.IsNullOrEmpty(profile.DeviceId)) match = inputs.FirstOrDefault();
        profile = profile with { Settings = profile.Settings with { Microphone = match?.Label ?? "" }, DeviceId = match?.Id ?? profile.DeviceId };
    }
    public async Task InitializeAsync(CancellationToken ct)
    {
        foreach (var spec in Models.Catalog)
            if (await models.ResolveAsync(spec.Name, ct) != null) installed.Add(spec.Name);
        if (profile.Ready && Shortcut != null) shortcutUnavailable = !Shortcut.Set(profile.Settings.Shortcut, profile.Settings.Hold);
        RegisterNotes();
        Refresh();
        if (shortcutUnavailable) Report(new(Phase.Error, Notice: "Shortcut in use. Choose another in Settings → Dictation."));
    }
    public void RefreshAvailability()
    {
        if (Active) return;
        var alarm = Due;
        if (alarm != null && notifiedReminder != alarm.Id)
        {
            notifiedReminder = alarm.Id;
            Refresh();
            OpenWindow?.Invoke();
        }
        var trimmed = profile.Prune(DateTime.Now);
        if (trimmed.History.Length != profile.History.Length) Save(trimmed);
        var old = inputs; RefreshDevices();
        if (!old.SequenceEqual(inputs) || Current.WriterAvailable != writer.Available) Refresh();
    }
    Snapshot Snapshot()
    {
        var s = profile.Settings;
        var choices = Models.Catalog.Where(m => m.Supports(s.Language)).Select(m =>
        {
            bool ready = installed.Contains(m.Name);
            string status = ready ? (m.Name == s.Model ? "Active · Verified locally" : "Verified locally") : "Needs installation";
            if (m == Models.Tara)
                status += !models.TaraReady ? " · Run InstallTara.ps1 first" : " · English, Hindi and Hinglish";
            if (m == Models.Hindi) status += " · Recommended for Hindi";
            if (m == Models.Swift) status += " · Compare with Roman Hinglish in About";
            if (m == Models.Hinglish) status += " · Hindi + English in Roman letters";
            return new ModelItem(m.Name, m.DisplaySize, status, true, ready);
        }).ToArray();
        var enabled = new HashSet<Request>{Request.Notes,Request.Apply,Request.Finish,Request.Pause,Request.Cancel,Request.Review,Request.Confirm,
            Request.AddEntry,Request.RemoveEntry,Request.ClearHistory,Request.RemoveHistory,Request.Copy,Request.ClearLocal,
            Request.ImportEntries,Request.ExportEntries,Request.ExportHistory,Request.PermissionSettings,
            Request.SendPrompt, Request.CancelTask, Request.RecallTurn, Request.Authorise, Request.SaveAssistantStyle,
            Request.ConnectOnline, Request.DisconnectOnline, Request.VisitCitation, Request.OpenGeminiKeys,
            Request.SubmitSpeech, Request.AskAssistant, Request.ToggleWeb, Request.SaveReply, Request.DraftReply,
            Request.SaveRoutine, Request.TestRoutine, Request.RemoveRoutine, Request.Undo, Request.ClearActivity, Request.DismissReminder};
        if (WindowsSpeech.Compiled) enabled.UnionWith([Request.Start, Request.Stop, Request.TestInput, Request.ImportModel, Request.Download]);
        if (WindowsSpeech.Compiled && engine != null && (s.Language is "Hinglish" or Models.Roman) && installed.Contains(s.Model))
            enabled.Add(Request.OpenGuide);
        var availability = !WindowsSpeech.Compiled ? "Build without speech components" : shortcutUnavailable ? "Shortcut unavailable" :
            !installed.Contains(s.Model) ? "Model required" : string.IsNullOrEmpty(s.Microphone) ? "Microphone required" : "Ready offline";
        var minutes = Math.Max(0, profile.Words / 40d - TimeSpan.FromTicks(profile.SpokenTicks).TotalMinutes);
        return new(s with { }, "", "0.1.0-dev", availability, "Local development build", profile.Words.ToString("N0"),
            $"{minutes:0.#} min", profile.Sessions.ToString("N0"), inputs.Select(d => d.Label).ToArray(), choices,
            s.History ? profile.History : [], profile.Entries, enabled)
        {
            AssistantStyle = profile.AssistantStyle,
            WriterAvailable = writer.Available,
            AgentAvailable = agent.Available || Cloud.Connected,
            OnlineConnected = Cloud.Connected,
            OfflineOnly = offlineOnly,
            CanDeliverReply = CanDeliverReply,
            PendingApprovalId = pendingInternships?.Id ?? pendingResearch?.Id ?? pendingPlan?.Id ?? proposal?.Id,
            Findings = researchSpans,
            IsResearchQuery = pendingResearch != null,
            WebSources = webSources,
            IsInternshipSearch = pendingInternships != null,
            InternshipSources = internshipSources,
            Routines = profile.Routines.Select(r => r.Trigger).ToArray(),
            Steps = CommandParser.Steps.Where(DesktopApps.Available).ToArray(),
            RoutineLog = string.Join("\n", activityLog.Reverse()),
            DryRun = dryRun,
            IsPlan = planVisible,
            PlanText = planText,
            RunningPlan = executing != null,
            UndoId = undo?.Id ?? "",
            UndoLabel = undo == null ? "" : $"Undo {undo.After.ToLowerInvariant()} · {undo.Target.App}",
            Reminders = profile.Reminders.OrderBy(r => r.Due).ToArray(),
            ReminderId = Due?.Id ?? "",
            ReminderMessage = Due?.Text ?? "",
            Conversation = response,
            Chat = chat.AsEnumerable().Reverse().ToArray(),
            TaskInfo = taskDetail,
            TaskPercent = executing != null ? progress : drafting == null ? null : 0,
            ApprovalLabel = pendingInternships != null ?
                (pendingInternships.Task.Pad ? "Search and write in Notepad" : pendingInternships.Task.Letter ? "Search and draft" : "Search internships") :
                pendingResearch != null ?
                (pendingResearch.Goal.Pad ? "Read and write in Notepad" : pendingResearch.Goal.Page != null ? "Read page" : "Search and read") :
                pendingPlan?.Application != null ? "Fill reviewed fields" :
                pendingPlan?.Steps.Any(s => s.Step.Name is ServiceOrder.Mail or ServiceOrder.Chat) == true ? "Open draft" :
                pendingPlan != null ? "Run plan" : proposal?.Effect switch
            {
                AssistantEffect.SavedNote => "Save to Notes",
                AssistantEffect.Note => "Save note",
                AssistantEffect.Copy => "Copy result",
                _ => "Open app"
            },
            Languages = installed.Contains(Models.Tara.Name)
                ? ["English", "Hindi", "Hinglish", Models.Roman] : ["English", "Hindi", "Hinglish"],
            Permissions = "Audio is processed on this PC. Turning history off deletes saved transcripts. Up to 500 are retained while enabled. Diagnostics are unavailable.",
            AccountInfo = "Local profile",
            PlanInfo = "Local use only",
            ReleaseInfo = "Development build · automatic updates unavailable.",
            Licences = "Microsoft .NET, NAudio, Whisper.net and whisper.cpp. Optional Hindi Base by Collabora, Q8 conversion by WinShades (CC BY 4.0). Optional Roman Hinglish by AltSlate and Swift by Oriserve, Q8 conversion by anish2305 (Apache 2.0). Optional Qwen3-1.7B by Qwen (Apache 2.0), Tara by Trelis (Apache 2.0), PyTorch and Transformers. See backend/README.md."
        };
    }
    void Refresh() { Current = Snapshot(); DataChanged?.Invoke(); }
    void Save(Profile next)
    {
        // Each specialist is opt-in. Neither replaces the general model.
        if (installed.Contains(next.Settings.Model))
        {
            if (Models.Catalog.Any(m => m.Name == next.Settings.Model && m.OnlyLanguage == null))
                next = next with { LastMultilingual = next.Settings.Model };
            if (next.Settings.Language == "Hindi")
                next = next with { PreferHindiBase = next.Settings.Model == Models.Hindi.Name };
            if (next.Settings.Language == "Hinglish")
                next = next with
                {
                    PreferRomanHinglish = next.Settings.Model == Models.Hinglish.Name,
                    PreferSwift = next.Settings.Model == Models.Swift.Name
                };
        }
        var trimmed = next.Prune(DateTime.Now);
        trimmed.Write(store);
        if (trimmed.Settings.Model != profile.Settings.Model) engine?.ReleaseModel();
        profile = trimmed; Refresh();
    }
    void Report(Session value) { if (disposed) return; Activity = value; ActivityChanged?.Invoke(value); }
    void Forward(State state)
    {
        if (state.Target == Destination.Note)
        {
            if (state.Stage == Stage.Completed) { _ = PrepareNoteAsync(state); return; }
            if (state.Stage is Stage.Error or Stage.NoInput or Stage.NoModel or Stage.Cancelled) Notes.Cancel();
        }
        var phase = state.Stage switch
        {
            Stage.Starting => Phase.Initialising,
            Stage.Speech => Phase.SpeechDetected,
            Stage.NoInput => Phase.MicrophoneUnavailable,
            Stage.NoModel => Phase.ModelUnavailable,
            Stage.Review => Phase.AwaitingConfirmation,
            Stage.Listening => Phase.Listening,
            Stage.Processing => Phase.Processing,
            Stage.Inserting => Phase.Inserting,
            Stage.Completed => Phase.Completed,
            Stage.Error => Phase.Error,
            Stage.Cancelled => Phase.Cancelled,
            _ => Phase.Idle
        };
        var target = state.Target switch { Destination.Note => CaptureTarget.Note, Destination.Setup => CaptureTarget.SetupSample, Destination.Assistant => CaptureTarget.AssistantPrompt, _ => CaptureTarget.External };
        Report(new(phase, state.Level, null, state.Notice, state.Text, paused, target));
        if (phase == Phase.AwaitingConfirmation) OpenWindow?.Invoke();
    }
    Options Configuration()
    {
        var s = profile.Settings;
        return new(string.IsNullOrEmpty(s.Microphone) ? "" : profile.DeviceId, s.Model, s.Language, s.Punctuation, s.Format, s.VoiceDetection, s.Performance,
            profile.Entries.Select(e => new Rule(e.Phrase, e.Result, e.Language, e.Enabled, e.Type == "Snippet", e.Type == Shell.AfterDelete)).ToArray(), s.WritingMode);
    }
    public async Task OnShortcutAsync(bool release = false)
    {
        if (Notes.Active || (Activity.Active && Activity.Target == CaptureTarget.Note)) return;
        if (!profile.Ready || shortcutUnavailable || paused || busy != null || disposed || !WindowsSpeech.Compiled) return;
        if (release && Activity.Phase == Phase.Initialising) { dictation.Cancel(); return; }
        if (Activity.Recording) { if (release || Shortcut?.Hold != true) await dictation.StopAsync(default); return; }
        if (release || Active) return;
        writer.Release();
        var field = insertion.Capture();
        var config = Configuration();
        // Holding the key is explicit intent to keep listening across pauses.
        if (Shortcut?.Hold == true) config = config with { DetectSilence = false };
        await dictation.StartAsync(config, Destination.External, field, default);
    }
    void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) run.SetValue("LiltVoiceDesktop", "\"" + Environment.ProcessPath + "\"");
        else run.DeleteValue("LiltVoiceDesktop", false);
    }
    static void CheckLanguage(string name, string language)
    {
        var model = Models.Catalog.FirstOrDefault(m => m.Name == name) ?? throw new InvalidDataException();
        if (!model.Supports(language))
            throw new InvalidDataException($"Select {model.OnlyLanguage} under Dictation before using this model.");
    }

    Preferences ForLanguage(Preferences s)
    {
        var old = profile.Settings;
        if (s.Language == Models.Roman && installed.Contains(Models.Tara.Name))
            s = s with { Model = Models.Tara.Name };
        else if (old.Language != s.Language && old.Model == s.Model && s.Model != Models.Tara.Name)
        {
            if (s.Language == "Hindi" && profile.PreferHindiBase && installed.Contains(Models.Hindi.Name))
                s = s with { Model = Models.Hindi.Name };
            else if (s.Language == "Hinglish" && profile.PreferSwift && installed.Contains(Models.Swift.Name))
                s = s with { Model = Models.Swift.Name };
            else if (s.Language == "Hinglish" && profile.PreferRomanHinglish && installed.Contains(Models.Hinglish.Name))
                s = s with { Model = Models.Hinglish.Name };
            else if (Models.Catalog.Any(m => m.Name == s.Model && !m.Supports(s.Language)))
            {
                var general = Models.Catalog.Where(m => m.OnlyLanguage == null && installed.Contains(m.Name));
                var previous = general.FirstOrDefault(m => m.Name == profile.LastMultilingual) ?? general.FirstOrDefault();
                s = s with { Model = previous?.Name ?? Models.Tiny.Name };
            }
        }
        CheckLanguage(s.Model, s.Language);
        return s;
    }

    void Update(Preferences s, bool finish)
    {
        s = ForLanguage(s);
        var input = inputs.FirstOrDefault(d => d.Label == s.Microphone);
        if (s.WritingMode is not ("Standard" or "Intelligent" or "Verbatim") || !Current.Languages.Contains(s.Language) ||
            (finish && (!installed.Contains(s.Model) || input == null))) throw new InvalidDataException();
        KeyChord.Parse(s.Shortcut);
        var old = profile.Settings;
        bool changedKey = (profile.Ready || finish) && (!profile.Ready || s.Shortcut != old.Shortcut || s.Hold != old.Hold || shortcutUnavailable);
        if (changedKey && Shortcut != null && !Shortcut.Set(s.Shortcut, s.Hold)) throw new ArgumentException("Shortcut unavailable.");
        try
        {
            if (s.AutoStart != old.AutoStart) SetStartup(s.AutoStart);
            shortcutUnavailable = false;
            Save(profile with { Settings = s with { Diagnostics = false }, DeviceId = input?.Id ?? profile.DeviceId, Ready = profile.Ready || finish });
            RegisterNotes();
        }
        catch
        {
            if (changedKey)
            {
                if (!profile.Ready) Shortcut?.Clear();
                else shortcutUnavailable = Shortcut?.Set(old.Shortcut, old.Hold) == false;
            }
            if (s.AutoStart != old.AutoStart) SetStartup(old.AutoStart);
            throw;
        }
    }

    // Test the endpoint selected in the UI. Bluetooth can re-enumerate while it
    // changes profiles. A matching friendly name alone cannot authorize a switch.
    async Task<string> TestMicrophoneAsync(string? label, CancellationTokenSource op)
    {
        string Failed(string message)
        {
            Report(new(Phase.MicrophoneUnavailable, Notice: message, Paused: paused));
            return message;
        }

        var selected = inputs.FirstOrDefault(d => d.Label == label);
        for (int attempt = 0; ; attempt++)
        {
            op.Token.ThrowIfCancellationRequested();
            var old = inputs;
            RefreshDevices();
            if (!old.SequenceEqual(inputs)) Refresh();
            if (selected == null || !inputs.Any(d => d.Id == selected.Id && d.Label == label))
                return Failed("Reconnect the earbuds, then select the microphone again.");

            Report(new(Phase.Initialising, Notice: "Connecting to the selected microphone…", Paused: paused));
            try
            {
                using var mic = devices.Open(selected.Id);
                var sound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool showing = true;
                try
                {
                    mic.Start(rms =>
                    {
                        if (rms >= SpeechSignal.Floor) sound.TrySetResult();
                        ui.Post(_ =>
                        {
                            if (!showing || busy != op || op.IsCancellationRequested) return;
                            // A linear scale makes quiet headset audio look flat.
                            double meter = SpeechSignal.Meter(rms);
                            Report(new(Phase.Listening, meter, Notice: "Speak into the selected microphone.", Paused: paused));
                        }, null);
                    }, () => lost.TrySetResult());

                    // Let a headset wake up even if the driver first returns silence.
                    // Once sound arrives, keep the meter visible for another 2.6 s.
                    await Task.WhenAny(sound.Task, lost.Task, Task.Delay(3400, op.Token));
                    op.Token.ThrowIfCancellationRequested();
                    if (!lost.Task.IsCompleted)
                        await Task.WhenAny(lost.Task, Task.Delay(2600, op.Token));
                    op.Token.ThrowIfCancellationRequested();
                    showing = false;
                    if (lost.Task.IsCompleted)
                        return Failed("Microphone disconnected. Reconnect it and select it again.");

                    var samples = await mic.StopAsync(op.Token);
                    try
                    {
                        op.Token.ThrowIfCancellationRequested();
                        if (samples.Length == 0)
                            return Failed("No audio arrived. Reconnect the earbuds and retry.");
                        if (!SpeechSignal.Audible(samples))
                            return Failed("No sound detected. Check mute and Windows input volume.");
                        const string message = "Sound detected on the selected microphone.";
                        Report(new(Phase.Completed, Notice: message, Paused: paused));
                        return message;
                    }
                    finally { Array.Clear(samples); }
                }
                finally { showing = false; }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005))
            {
                return Failed("Allow desktop microphone access in Windows Settings.");
            }
            catch (Exception ex) when (attempt == 0 && (ex is IOException or System.Runtime.InteropServices.COMException))
            {
                Report(new(Phase.Initialising, Notice: "Retrying the same microphone…", Paused: paused));
                await Task.Delay(600, op.Token);
            }
            catch (Exception)
            {
                return Failed("Cannot open the microphone. Close other audio apps and retry.");
            }
        }
    }

    public async Task<string> RunAsync(ActionRequest action, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var p = action.Payload;
        if (!Current.Enabled.Contains(action.Kind)) throw new NotSupportedException();
        token.ThrowIfCancellationRequested();
        if (action.Kind == Request.CancelTask)
        {
            ResetAssistant(keepReply: p is "editing" or "cancel");
            Refresh();
            return "";
        }
        if (action.Kind == Request.Cancel)
        {
            busy?.Cancel();
            dictation.Cancel();
            if (Notes.Active) { Notes.Cancel(); Report(new(Phase.Cancelled, Paused: paused)); }
            return "Cancelled.";
        }
        if (Notes.Active && action.Kind != Request.Pause) return "Finish or discard the open note first.";
        if (busy != null) throw new InvalidOperationException();
        if ((Activity.Active || Activity.NeedsReview) && action.Kind is not (Request.Stop or Request.Confirm or Request.Review or Request.Pause))
            return "Finish or cancel the active session first.";
        switch (action.Kind)
        {
            case Request.ConnectOnline:
                return await ConnectOnlineAsync(p, token);
            case Request.DisconnectOnline:
                DisconnectOnline();
                return "";
            case Request.ToggleWeb:
                if (!Cloud.Connected && !agent.Available && !offlineOnly) return "Install the local agent first.";
                ResetAssistant();
                unfinished = null;
                searchContext = null;
                offlineOnly = !offlineOnly;
                Refresh();
                return "";
            case Request.SaveReply:
            case Request.DraftReply:
                if (!CanDeliverReply || p is not AssistantInput original)
                    return "Choose a reply first.";
                return await DeliverReplyAsync(original, response, action.Kind == Request.SaveReply, token);
            case Request.Notes: OpenNotes?.Invoke(); return "";
            case Request.RecallTurn:
                if (p is not int number) return "Choose a turn from this conversation.";
                ResetAssistant(keepReply: true);
                return Recall(chat.FirstOrDefault(t => t.Number == number), false);
            case Request.SendPrompt:
                return await SubmitAsync((AssistantInput)p!, token);
            case Request.AskAssistant:
                return await SubmitAsync((AssistantInput)p!, token, direct: true);
            case Request.SubmitSpeech:
                // Consume only the current, unmodified Assistant recording. A stale
                // event, a snippet or external dictation must never trigger an action.
                if (p is not AssistantInput spoken ||
                    Activity is not { Target: CaptureTarget.AssistantPrompt, Phase: Phase.Completed, Notice.Length: 0 } ||
                    !dictation.UneditedAssistantSpeech || spoken.Instruction != Activity.Text.Trim())
                    return "Check what I heard and edit the request before sending it.";
                return await SubmitAsync(spoken, token, direct: true);
            case Request.OpenGeminiKeys:
                if (actions is WindowsAssistantActions)
                {
                    using var keys = Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
                    return "Choose a Free Tier project with billing disabled.";
                }
                return "Google AI Studio preview only.";
            case Request.VisitCitation:
                if (p is not string url || (!internshipSources && !webSources && (offlineOnly || !Cloud.Connected)) || !PublicLink(url) ||
                    !researchSpans.Any(s => s.Url == url)) return "This citation is no longer available.";
                if (actions is WindowsAssistantActions)
                {
                    using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                    return "Requested source in your default browser.";
                }
                return "Source preview only.";
            case Request.Authorise:
                if (pendingInternships != null) return await ApproveInternshipsAsync((AssistantApproval)p!, token);
                if (pendingResearch != null) return await ContinueResearchAsync((AssistantApproval)p!, token);
                return pendingPlan != null ? await RunPlanAsync((AssistantApproval)p!, token) : Approve((AssistantApproval)p!, token);
            case Request.TestRoutine or Request.SaveRoutine or Request.RemoveRoutine or Request.DismissReminder or Request.ClearActivity:
                return ManageRoutine(action.Kind, p);
            case Request.Undo:
                return await UndoWindowAsync((string)p!, token);
            case Request.SaveAssistantStyle:
                if (p is not string style || style.Length > 160 || style.Any(char.IsControl))
                    throw new ArgumentException("Invalid writing style.");
                ResetAssistant(keepReply: true);
                Save(profile with { AssistantStyle = style.Trim() });
                return style.Trim().Length == 0 ? "Saved style cleared." : "Writing style saved on this PC.";
            case Request.Start:
                if (p is CaptureTarget.Note) { await OnNoteShortcutAsync(); return ""; }
                if (paused) return "Resume dictation first.";
                writer.Release();
                var target = p switch { CaptureTarget.SetupSample => Destination.Setup, CaptureTarget.AssistantPrompt => Destination.Assistant, _ => Destination.External };
                var options = Configuration();
                if (target == Destination.Assistant)
                {
                    ResetAssistant(keepReply: true);
                    Refresh();
                    // Ordinary dictation can transform words into commands. For
                    // Assistant, keep the original transcript and always detect pauses.
                    options = options with { DetectSilence = true, WritingMode = "Verbatim", Rules = [] };
                }
                await dictation.StartAsync(options, target, null, token);
                return Activity.Notice;
            case Request.Stop: await dictation.StopAsync(token); return Activity.Notice;
            case Request.Pause:
                Notes.Cancel(); dictation.Cancel(); paused = !paused;
                if (paused) { engine?.ReleaseModel(); writer.Release(); ResetAssistant(keepReply: false); Refresh(); }
                Report(new(Paused: paused)); return paused ? "Paused." : "Resumed.";
            case Request.Review: OpenWindow?.Invoke(); return "Confirm to copy this text to the clipboard.";
            case Request.Confirm:
                if (p is not Session session || session != Activity || !Activity.NeedsReview || dictation.Current.Stage != Stage.Review)
                    throw new InvalidOperationException();
                Clipboard.SetText(session.Text); dictation.Confirm(dictation.Current.Sequence); return "Copied to clipboard.";
            case Request.PermissionSettings:
                Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true }); return "";
            case Request.Apply:
            case Request.Finish:
                try { Update((Preferences)p!, action.Kind == Request.Finish); }
                catch (ArgumentException) { Report(new(Phase.Error, Notice: "Choose a free shortcut such as Ctrl+Shift+Space.")); throw; }
                if (((Preferences)p!).Diagnostics) return "Saved. Optional diagnostics remain off.";
                if (profile.Settings.Model == Models.Tara.Name)
                {
                    if (!models.TaraReady) return "Run backend/tools/InstallTara.ps1 and restart Lilt.";
                    if (!installed.Contains(Models.Tara.Name)) return "Open Models and choose Download selected to install Tara.";
                    return profile.Settings.Language == "Hinglish"
                        ? "Tara uses Hindi script with English words. Choose Hinglish (Roman) for Latin letters."
                        : $"Tara is active for {profile.Settings.Language}.";
                }
                if (profile.Settings.Language == "Hindi")
                {
                    string selected = profile.Settings.Model;
                    if (selected == Models.Hindi.Name) return $"Hindi is set to {selected}.";
                    string choose = installed.Contains(Models.Hindi.Name)
                        ? "select Hindi Base and apply" : "select Hindi Base and click Download selected";
                    return $"Hindi is set to {selected}. For Hindi dictation, open Models, {choose}.";
                }
                if (profile.Settings.Language == "Hinglish")
                {
                    string selected = profile.Settings.Model;
                    if (selected == Models.Swift.Name)
                        return "Hinglish Swift is active. Check the same sentence in About → Guide and support.";
                    if (selected == Models.Hinglish.Name)
                        return "Roman Hinglish is active. Compare your microphone and recognition in About → Guide and support.";
                    if (installed.Contains(Models.Swift.Name) && !installed.Contains(Models.Hinglish.Name))
                        return $"Hinglish uses {selected}. For mixed sentences, select Hinglish Swift in Models and click Apply.";
                    string actionLabel = installed.Contains(Models.Hinglish.Name) ? "Apply" : "Download selected";
                    return $"Hinglish uses {selected}. To mix languages within a sentence, open Models, select Roman Hinglish and click {actionLabel}.";
                }
                return "Saved on this PC.";
            case Request.AddEntry: Save(profile.Put((Entry)p!)); return "Entry saved.";
            case Request.RemoveEntry: Save(profile with { Entries = profile.Entries.Where(e => e.Id != ((Entry)p!).Id).ToArray() }); return "Entry removed.";
            case Request.Copy: Clipboard.SetText(profile.History.Single(t => t.Id == ((Transcript)p!).Id).Text); return "Copied.";
            case Request.RemoveHistory: Save(profile with { History = profile.History.Where(t => t.Id != ((Transcript)p!).Id).ToArray() }); return "Removed.";
            case Request.ClearHistory: Save(profile with { History = [] }); return "History cleared.";
            case Request.ClearLocal:
                DisconnectOnline();
                if (profile.Settings.AutoStart) SetStartup(false);
                ResetAssistant(keepReply: false); activityLog.Clear(); undo = null; dryRun = ""; writer.RemoveModel();
                engine?.ReleaseModel(); models.RemoveInstalled(); installed.Clear();
                NoteShortcut?.Clear(); NotesRegistered = false;
                Shortcut?.Clear(); shortcutUnavailable = false; Save(new()); RefreshDevices(); Refresh();
                return "Local profile and installed models cleared. Run Setup to start again.";
        }
        using var op = CancellationTokenSource.CreateLinkedTokenSource(token);
        busy = op;
        try
        {
            if (action.Kind == Request.OpenGuide)
            {
                if (paused) return "Resume dictation before checking your voice.";
                writer.Release();
                var s = profile.Settings;
                if (string.IsNullOrEmpty(s.Microphone) || string.IsNullOrEmpty(profile.DeviceId))
                    return "Select and apply a microphone in Settings → Audio first.";
                var path = await models.ResolveAsync(s.Model, op.Token);
                if (path == null || engine == null) return "Select a verified Hinglish model first.";
                var first = new HinglishCheck.Choice(s.Model, path, "Balanced");
                var second = new HinglishCheck.Choice(s.Model, path, "Accuracy");
                var other = s.Model == Models.Hinglish.Name ? Models.Swift : Models.Hinglish;
                if (s.Model == Models.Tara.Name)
                {
                    first = first with { Mode = s.Performance, Language = s.Language };
                    second = second with { Language = s.Language, Mode = s.Performance == "Accuracy" ? "Balanced" : "Accuracy" };
                    var comparison = installed.Contains(Models.Hinglish.Name) ? Models.Hinglish : Models.Swift;
                    if (installed.Contains(comparison.Name) && await models.ResolveAsync(comparison.Name, op.Token) is string reference)
                        second = new(comparison.Name, reference, s.Performance);
                }
                if ((s.Model == Models.Hinglish.Name || s.Model == Models.Swift.Name) &&
                    installed.Contains(other.Name) && await models.ResolveAsync(other.Name, op.Token) is string alternate)
                {
                    first = first with { Mode = s.Performance };
                    second = new(other.Name, alternate, s.Performance);
                }
                op.Token.ThrowIfCancellationRequested();
                var dialog = new HinglishCheck(devices, engine, profile.DeviceId, s.Microphone, first, second, op);
                dialog.ShowDialog();
                if (dialog.Selected is not { } chosen || disposed || token.IsCancellationRequested)
                    return "Voice check closed. No setting changed.";
                Save(profile with { Settings = s with { Model = chosen.Model, Performance = chosen.Mode, Language = chosen.Language } });
                return $"Saved {chosen.Model} · {chosen.Mode}.";
            }
            if (action.Kind is Request.Download or Request.ImportModel)
            {
                var local = (p as Shell.Transfer)?.Path;
                var name = action.Kind == Request.Download ? (string)p! :
                    Models.Catalog.FirstOrDefault(m => string.Equals(m.File, Path.GetFileName(local), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(m.SourceFile, Path.GetFileName(local), StringComparison.OrdinalIgnoreCase))?.Name
                    ?? profile.Settings.Model;
                CheckLanguage(name, profile.Settings.Language);
                if (name == Models.Tara.Name && !models.TaraReady)
                    return "Install the Tara runtime with backend/tools/InstallTara.ps1 and restart Lilt.";
                if (action.Kind == Request.ImportModel && string.IsNullOrWhiteSpace(local)) throw new InvalidDataException();
                var progress = new Progress<int>(i => { if (busy == op) Report(new(Phase.Processing, Percent: i, Notice: "Installing model")); });
                Report(new(Phase.Processing, Percent: 0, Notice: "Verifying model"));
                engine?.ReleaseModel();
                await models.InstallAsync(name, local, progress, op.Token);
                if (await models.ResolveAsync(name, op.Token) == null) throw new InvalidDataException();
                installed.Add(name); Save(profile with { Settings = profile.Settings with { Model = name } }); Report(new());
                if (name == Models.Tara.Name)
                    return "Tara is active. Choose Hinglish for mixed script or Hinglish (Roman) for Latin letters.";
                if (name == Models.Swift.Name)
                    return "Hinglish Swift is active. Open About → Guide and support to compare your voice.";
                return "Model verified and installed.";
            }
            if (action.Kind == Request.TestInput) return await TestMicrophoneAsync(p as string, op);
            var file = (Shell.Transfer)p!;
            if (!string.Equals(Path.GetExtension(file.Path), ".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            if (action.Kind == Request.ImportEntries)
            {
                using var input = File.OpenRead(file.Path);
                if (input.Length > 3_000_000) throw new InvalidDataException();
                var entries = await JsonSerializer.DeserializeAsync<Entry[]>(input, cancellationToken: op.Token) ?? throw new InvalidDataException();
                if (entries.Length > 500) throw new InvalidDataException();
                var draft = profile;
                foreach (var e in entries)
                {
                    if (e == null || file.Snippets != (e.Type == "Snippet")) throw new InvalidDataException();
                    draft = draft.Put(e, true);
                }
                op.Token.ThrowIfCancellationRequested();
                Save(draft); return $"Imported {entries.Length} entries.";
            }
            byte[] data = action.Kind switch
            {
                Request.ExportEntries => JsonSerializer.SerializeToUtf8Bytes(profile.Entries.Where(e => file.Snippets == (e.Type == "Snippet"))),
                Request.ExportHistory when profile.Settings.History => JsonSerializer.SerializeToUtf8Bytes(profile.History.Where(t => file.Ids.Contains(t.Id))),
                _ => throw new InvalidOperationException()
            };
            string tmp = file.Path + "." + Guid.NewGuid().ToString("N") + ".part";
            try { await File.WriteAllBytesAsync(tmp, data, op.Token); op.Token.ThrowIfCancellationRequested(); File.Move(tmp, file.Path, true); }
            finally { File.Delete(tmp); }
            return "Exported local JSON. Keep this file private.";
        }
        catch (OperationCanceledException) { Report(new(Phase.Cancelled, Paused: paused)); throw; }
        catch (Exception)
        {
            Report(new(Phase.Error, Notice: action.Kind switch
            {
                Request.OpenGuide => "Couldn’t open the voice check. Verify your microphone and model.",
                Request.Download or Request.ImportModel => "Choose the matching language and import an original model from the catalog, or check your connection.",
                _ => "Check the file, duplicate entries and folder permissions."
            })); throw;
        }
        finally { busy = null; }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; ResetAssistant(keepReply: false); Current = Current with { Chat = [], Conversation = "", TaskInfo = "" }; writer.Dispose(); busy?.Cancel(); dictation.Changed -= Forward;
        Cloud.Dispose();
        Notes.Cancel(); notesRuntime.Dispose();
        dictation.Dispose();
        if (engine != null) { engine.ResolveProbe = null; engine.ReleaseModel(); }
        store.Dispose();
    }
}
