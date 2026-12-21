using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Claudive.Core;
using Claudive.Core.Agent;
using Claudive.Core.Brain;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using Claudive.Core.Screen;
using Claudive.Core.Tools;
using Claudive.Core.Voice;

namespace Claudive.App;

/// <summary>
/// Puts the pieces together: the bar, the overlays, the voice input, the safety hooks and the
/// orchestrator. It is also the "UI" the tools talk to (captions, marks, confirm prompts).
/// </summary>
public sealed class AppHost : IAgentUi, IAsyncDisposable
{
    public AppSettings Settings { get; }
    public CommandBar Bar { get; }
    /// <summary>The small floating form of the bar.</summary>
    public OrbWindow Orb { get; }
    /// <summary>The "may I?" question, in a window of its own that stays on top until answered.</summary>
    public ConfirmWindow Confirm { get; }
    public ToastWindow Toast { get; }
    public Orchestrator Orchestrator { get; }
    public VoiceController Voice { get; }

    /// <summary>Set by the self-test to answer confirm prompts without a person.</summary>
    public Func<string, bool>? AutoConfirm { get; set; }

    private readonly Dispatcher _ui;
    private readonly List<OverlayWindow> _overlays = [];
    private readonly Speaker _speaker = new();
    private readonly InputHooks? _hooks;
    private readonly TrayIcon? _tray;
    private readonly DispatcherTimer _foregroundTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _wasBusy;
    private bool _dictationShown;

    public AppHost(AppSettings settings, bool withTray = true, bool withHooks = true, Claudive.Core.Camera.ICameraSource? camera = null)
    {
        Settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        Bar = new CommandBar(settings) { Icon = AppIcon.ImageSource };
        Orb = new OrbWindow(settings);
        Confirm = new ConfirmWindow(settings);
        Toast = new ToastWindow(settings);
        Confirm.Answered += OnQuestionAnswered;
        Orchestrator = new Orchestrator(settings, this);
        Voice = new VoiceController(settings)
        {
            IsBusy = () => Orchestrator.IsBusy,
            IsConfirmPending = () => Confirm.Pending,
            IsPaused = () => Orchestrator.State == AgentState.Paused,
            IsMuted = () => _speaker.IsSpeaking,
            SpokenText = () => _speaker.SpokenText,
        };
        ApplyVoice();

        Orchestrator.Camera.Source = camera ?? new WinCamera();
        WireOrchestrator();
        WireCamera();
        WireBar();
        WireVoice();
        WireOrb();

        if (withHooks)
        {
            _hooks = new InputHooks();
            _hooks.UserActivity += () => Orchestrator.UserTookOver();
            _hooks.DoubleEscape += () => { if (Orchestrator.IsBusy || Orchestrator.IsWatching || Orchestrator.State == AgentState.Paused || Orchestrator.Camera.IsOn) Stop(); };
            _hooks.Escape += () => OnUi(() => { if (Confirm.CountingDown) AnswerQuestion(false, "pressed Esc"); });
            _hooks.PushToTalk += down => Voice.SetPushToTalk(down);
            _hooks.PushToTalkCancelled += () => Voice.CancelPushToTalk();
            _hooks.Hotkey += () => OnUi(Bar.RaiseHotkey);
            _hooks.HotkeyBinding = Keys.Read(Settings.Hotkey);
            _hooks.CameraHotkey += () => OnUi(() => _ = CameraCommandAsync(Orchestrator.Camera.IsOn ? "off" : "open"));
            _hooks.CameraHotkeyBinding = Settings.CameraHotkeyOn ? Keys.Read(Settings.CameraHotkey) : null;
            _hooks.Install();
        }

        if (withTray)
        {
            _tray = new TrayIcon(settings);
            _tray.ShowRequested += () => Expand(focus: true);
            _tray.SettingsRequested += OpenSettings;
            _tray.QuitRequested += () => Application.Current.Shutdown();
            _tray.VoiceModeChosen += mode => _ = ApplyVoiceModeAsync(mode);
            _tray.PinToggled += () => { Bar.SetPinned(!Settings.AlwaysOnTop); TrySave(); };
        }

        _foregroundTimer.Tick += (_, _) =>
        {
            Orchestrator.Windows.NoteForeground();
            if (_dictationShown && !Voice.Router.Dictating) ShowDictation(false); // ended after a quiet spell
        };
        _foregroundTimer.Start();
    }

    public async Task StartAsync()
    {
        PruneLogs();
        RefreshUsage();
        Bar.SetNote("Starting…");
        await Orchestrator.StartAsync();
        OnUi(() =>
        {
            Bar.ShowSetup(Orchestrator.SetupProblem);
            Bar.SetState(Orchestrator.State);
            Orb.SetState(Orchestrator.State);
            if (Orchestrator.SetupProblem != null && Settings.Compact) ShowBarForNow(); // the notice needs the bar
        });
        await ApplyVoiceModeAsync(Settings.VoiceMode, save: false);
    }

    private void OnUi(Action action)
    {
        if (_ui.CheckAccess()) action();
        else _ui.BeginInvoke(action);
    }

    // ------------------------------------------------------------ wiring

    private void WireOrchestrator()
    {
        Orchestrator.StateChanged += state => OnUi(() =>
        {
            Bar.SetState(state);
            Orb.SetState(state);
            bool busy = state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming;
            ApplyActing(busy);
            if (busy && !Settings.Compact && !Bar.IsVisible) Bar.Show();
            if (_wasBusy && !busy && Settings.VoiceMode == "wake") Voice.Router.OpenFollowUp(); // a reply invites a follow-up
            _wasBusy = busy;
        });
        Orchestrator.Transcript += item => OnUi(() =>
        {
            if (item.Role == "user") Bar.BeginReply();
            if (item.Role == "action") { Bar.SetActivity(item.Text); Orb.SetActivity(item.Text); }
            if (item.Role == "claude" && Settings.Compact) Orb.SetLabel(item.Text);
            Bar.AddLog(item);
        });
        Orchestrator.ReplyDelta += delta => OnUi(() => Bar.AppendReply(delta));
        Orchestrator.UsageChanged += () => OnUi(RefreshUsage);
        Orchestrator.SetupChanged += () => { OnUi(() => Bar.ShowSetup(Orchestrator.SetupProblem)); _account?.RaiseChanged(); };
        Orchestrator.InputActive += active => { if (_hooks != null) _hooks.WatchUser = active && Settings.PauseOnUserInput; };
    }

    private void RefreshUsage()
    {
        Bar.SetUsage(UsageLabel(Settings, Orchestrator.Usage.Today.Billable, Orchestrator.Plan.Windows.FirstOrDefault(w => w.Id == "five_hour")?.Used));
    }

    /// <summary>The bar's usage text, as Settings > Appearance asks: tokens, plan %, both, or nothing.</summary>
    internal static string UsageLabel(AppSettings s, long tokens, double? planUsed)
    {
        var parts = new List<string>();
        if (s.ShowTokenUsage)
            parts.Add($"{UsageMeter.Format(tokens)} tokens today" + (s.DailyTokenBudget > 0 ? $" of {UsageMeter.Format(s.DailyTokenBudget)}" : ""));
        if (s.ShowPlanPercent && planUsed is { } used) parts.Add($"plan {PlanUsage.Percent(used)}");
        return string.Join(" \u00B7 ", parts);
    }

    private void WireBar()
    {
        Bar.Submitted += text =>
        {
            // A typed reply while a question waits is read as an answer, like a spoken one.
            if (Confirm.Pending)
            {
                switch (Claudive.Core.Voice.ConfirmIntent.Classify(text))
                {
                    case Claudive.Core.Voice.Intent.Yes: AnswerQuestion(true, "typed"); return;
                    case Claudive.Core.Voice.Intent.No: AnswerQuestion(false, "typed"); return;
                    case Claudive.Core.Voice.Intent.Unclear: Confirm.ShowHeard(text); return;
                }
            }
            // "Close the message" and Claudive's other own commands, typed like spoken.
            // Typed: closing the message, caption size and color, and clearing drawings act here at once.
            if (Claudive.Core.Voice.VoiceRouter.AppCommandFor(text) is { } typedKey && (typedKey == "toast:close" || typedKey == "drawings" || typedKey.StartsWith("caption:") || typedKey.StartsWith("camera:"))) { RunAppCommand(typedKey); return; }

            // "Stop", "that's enough", "keep going": typed while Claude works, they act at once like spoken ones.
            bool paused = Orchestrator.State == AgentState.Paused;
            if (Orchestrator.IsBusy || paused)
            {
                switch (Claudive.Core.Voice.ControlIntent.Classify(text, paused))
                {
                    case Claudive.Core.Voice.Control.Stop: Stop(); return;
                    case Claudive.Core.Voice.Control.Resume: _ = Orchestrator.ResumeAsync(); return;
                }
            }
            _ = Orchestrator.SubmitAsync(text);
        };
        Bar.StopRequested += Stop;
        Bar.ResumeRequested += () => _ = Orchestrator.ResumeAsync();
        Bar.WorkModeChosen += mode => { Settings.WorkMode = mode; TrySave(); Bar.RefreshLabels(); };
        Bar.VoiceModeChosen += mode => _ = ApplyVoiceModeAsync(mode);
        Bar.ModelChosen += model => { Settings.Model = model; TrySave(); Bar.SetNote($"Model set to {AppSettings.ModelLabel(model)}. It applies from the next request."); };
        Bar.EffortChosen += effort => { Settings.Effort = effort; TrySave(); Bar.SetNote($"Effort set to {effort}. It applies from the next request."); };
        Bar.CollapseRequested += Collapse;
        Bar.SettingsRequested += OpenSettings;
        Bar.NewSessionRequested += () => { Orchestrator.NewSession(); Bar.BeginReply(); Bar.SetNote("New session started."); };
        Bar.QuitRequested += () => Application.Current.Shutdown();
        Bar.CheckSetupRequested += () => _ = Orchestrator.CheckSetupAsync();
        Bar.LoginRequested += OpenLoginTerminal;
        Bar.HotkeyPressed += () =>
        {
            if (Orchestrator.IsBusy || Orchestrator.IsWatching) Stop();
            else Expand(focus: true);
        };
    }

    private void WireVoice()
    {
        Voice.Heard += text => OnUi(() =>
        {
            Bar.SetHeard(text);
            Orb.SetLabel("“" + text + "”");
            if (Confirm.Pending)
            {
                // Text only, never audio. If it was an answer the window closes a moment later; if not, the user sees why.
                Orchestrator.Log.Write($"confirm: heard \"{(text.Length > 60 ? text[..57] + "..." : text)}\"");
                Dispatcher.CurrentDispatcher.BeginInvoke(() => { if (Confirm.Pending) Confirm.ShowHeard(text); }, System.Windows.Threading.DispatcherPriority.Background);
            }
        });
        Voice.Partial += text => OnUi(() => { Bar.SetLive(text); if (text.Length > 0) Orb.SetLabel(text, sticky: true); });
        Voice.Command += text => _ = Orchestrator.SubmitAsync(text);
        // Read the screen while the words are turned into text, so a spoken request does not wait for it.
        // Not while dictating or answering a question: those never need a look.
        Voice.SpeechEnded += () => { if (!Voice.Router.Dictating && !Confirm.Pending) Orchestrator.PrepareLook(); };
        // Start a plain "open X" at the first pause, before the sentence is final.
        Voice.Settling += soFar => { if (!Confirm.Pending && Voice.RequestSoFar(soFar) is { } req) Orchestrator.OpenEarly(req); };
        // Speaking over Claudive's voice (or holding the talk key) silences it.
        Voice.CutIn += () => _speaker.Silence();
        Voice.StopRequested += Stop;
        Voice.ResumeRequested += () => _ = Orchestrator.ResumeAsync();
        Voice.ConfirmAnswered += allow => OnUi(() => AnswerQuestion(allow, "said"));
        Voice.Woke += () => OnUi(() => Bar.SetNote($"Listening for {Minutes(Settings.AwakeMinutes)}. Say what you need, or \u201Cgo to sleep\u201D."));
        Voice.Slept += () => OnUi(() => Bar.SetNote("Sleeping. Say \u201CHey Claude\u201D to wake me."));
        Voice.AppCommand += key => OnUi(() => RunAppCommand(key));
        Voice.DictationChanged += on => OnUi(() =>
        {
            if (on && Orchestrator.IsBusy)
            {
                Voice.Router.EndDictation();
                Note("Claude is working. Dictation can start when it is done.");
                return;
            }
            if (on) Orchestrator.Tools.ResetDictation();
            ShowDictation(on);
        });
        Voice.Dictate += text =>
        {
            if (Orchestrator.IsBusy) { OnUi(() => Note("Claude is working, so nothing was typed.")); return; }
            string? problem = Orchestrator.Tools.TypeDictation(text);
            if (problem != null) OnUi(() => Note("Not typed: " + problem));
        };
        Voice.DictateKey += what =>
        {
            if (Orchestrator.IsBusy) return;
            string? problem = Orchestrator.Tools.DictationKey(what);
            if (problem != null) OnUi(() => Note(problem));
        };
        Voice.Level += level => OnUi(() => { Bar.SetLevel(level); Orb.SetLevel(level); });
        Voice.Capturing += on => OnUi(() => { Bar.SetCapturing(on); Orb.SetCapturing(on); });
        Voice.Status += note => OnUi(() => Bar.SetNote(note));
    }

    /// <summary>Answers the waiting question and says back, in plain words, what happens next.</summary>
    private void AnswerQuestion(bool allow, string how)
    {
        if (!Confirm.Pending) return;
        Orchestrator.Log.Write($"confirm: answered by what the user {how}");
        Confirm.Answer(allow);
    }

    /// <summary>Says back, in plain words, what happens after a question is answered.</summary>
    private void OnQuestionAnswered(bool allow, bool timedOut)
    {
        string reply = timedOut ? "No answer came, so I didn't do it." : allow ? "Okay, going ahead." : "Okay, I won't do that.";
        Note(reply);
        if (Settings.SpeakReplies) _speaker.Speak(reply);
    }

    /// <summary>A short note in the bar, and under the orb when the orb is showing.</summary>
    private void Note(string text)
    {
        Bar.SetNote(text);
        if (Orb.IsVisible) Orb.SetLabel(text);
    }

    private void ShowDictation(bool on)
    {
        _dictationShown = on;
        if (on)
        {
            Bar.SetNote("Dictating into the app in front. Say “send” to press Enter, “delete that”, “new line”, or “stop dictating”.");
            Orb.SetLabel("Dictating…", sticky: true);
        }
        else
        {
            Bar.SetNote("Dictation ended.");
            Orb.SetLabel("Dictation ended.");
        }
    }

    /// <summary>Spoken commands for Claudive itself. They run here, at once, and use none of the plan.</summary>
    private void RunAppCommand(string key)
    {
        string[] parts = key.Split(':', 2);
        string arg = parts.Length > 1 ? parts[1] : "";
        switch (parts[0])
        {
            case "shrink":
                Collapse();
                Orb.SetLabel("Shrunk. Say “expand” to open the bar.");
                break;
            case "expand":
                Expand(focus: false);
                Bar.SetNote("Opened by voice.");
                break;
            case "model":
                Settings.Model = arg;
                TrySave();
                Note($"Model set to {AppSettings.ModelLabel(arg)}. It applies from the next request.");
                break;
            case "effort":
                Settings.Effort = arg;
                TrySave();
                Note($"Effort set to {arg}. It applies from the next request.");
                break;
            case "caption":
                if (arg is "bigger" or "smaller")
                {
                    bool moved = Settings.StepCaptionSize(arg == "bigger" ? 1 : -1);
                    TrySave();
                    ShowCaption(moved ? $"Captions are {AppSettings.CaptionSizes.First(x => x.Id == Settings.CaptionSize).Name.ToLowerInvariant()} now."
                                      : arg == "bigger" ? "Captions are already at the largest size." : "Captions are already at the normal size.", speak: false);
                }
                else if (arg.StartsWith("color:"))
                {
                    Settings.CaptionColor = arg[6..];
                    TrySave();
                    ShowCaption($"Captions are {Settings.CaptionColor} now.", speak: false);
                }
                break;
            case "drawings":
                ClearDrawings();
                Note("Drawings cleared.");
                break;
            case "newsession":
                Orchestrator.NewSession();
                Bar.BeginReply();
                Note("New session started.");
                break;
            case "pin":
            case "unpin":
                Bar.SetPinned(parts[0] == "pin");
                TrySave();
                Note(parts[0] == "pin" ? "Always on top is on." : "Always on top is off.");
                break;
            case "voice":
                _ = ApplyVoiceModeAsync(arg);
                Note(arg switch
                {
                    "off" => "Voice is off. Turn it on again from the mic button.",
                    "push" => $"Push to talk: hold {Keys.Short(Settings.PushToTalkKey)} while you speak.",
                    "wake" => "Wake word: start with “Hey Claude”.",
                    _ => "Open mic: every sentence is sent.",
                });
                break;
            case "settings":
                OpenSettings();
                break;
            case "camera":
                _ = CameraCommandAsync(arg);
                break;
            case "toast":
                bool was = Toast.Shown != null;
                Toast.Dismiss();
                if (!was) Note("There's no message on screen to close.");
                break;
            case "mode":
                Settings.WorkMode = arg;
                TrySave();
                Bar.RefreshLabels();
                Note($"Mode set to {arg}.");
                break;
        }
    }

    private void WireOrb()
    {
        Orb.ExpandRequested += () => Expand(focus: true);
        Orb.StopRequested += Stop;
        Orb.SettingsRequested += OpenSettings;
        Orb.QuitRequested += () => Application.Current.Shutdown();
        Orb.VoiceModeChosen += mode => _ = ApplyVoiceModeAsync(mode);
    }

    /// <summary>Shows the orb or the bar at start, as the user left it.</summary>
    public void ShowFirst()
    {
        if (Settings.Compact) { Orb.Place(null, null); Orb.Show(); }
        else Bar.Show();
    }

    /// <summary>Shrinks the bar to the floating orb.</summary>
    public void Collapse()
    {
        if (Confirm.Pending) return; // a question is waiting
        Settings.Compact = true;
        TrySave();
        // The orb appears where the bar's left end was, unless it was moved somewhere before.
        Orb.Place(Bar.Left, Bar.Top);
        Bar.Hide();
        Orb.Show();
    }

    /// <summary>Opens the full bar in place of the orb.</summary>
    public void Expand(bool focus)
    {
        Settings.Compact = false;
        TrySave();
        Orb.Hide();
        if (focus) Bar.FocusInput();
        else Bar.Show();
    }

    /// <summary>Cursor halo while Claude works, and the line around the screen when that setting is on.</summary>
    internal void ApplyActing(bool busy)
    {
        foreach (var o in Overlays()) o.SetActing(busy, Settings.ShowScreenEdge, Settings.PointerGlow);
    }

    internal bool ScreenEdgeShown => _overlays.Any(o => o.Glow.Visibility == Visibility.Visible);

    private void ShowBarForNow()
    {
        Orb.Hide();
        Bar.Show();
    }

    private void Stop()
    {
        _speaker.Silence();
        _ = Orchestrator.StopAsync();
    }

    // ------------------------------------------------------------ camera

    private CameraWindow? _cameraWindow;
    /// <summary>The camera window, for the self-test.</summary>
    internal CameraWindow? CameraWindowForTest => _cameraWindow;

    private void WireCamera()
    {
        var hub = Orchestrator.Camera;
        hub.Changed += () => OnUi(ShowCameraState);
        hub.Source.FrameArrived += () => _cameraWindow?.OnFrame(hub.Source);
        Bar.CameraChosen += key => _ = CameraCommandAsync(key);
    }

    /// <summary>Open, keep, hide, show or off: from the bar, a phrase, or the window's buttons.</summary>
    internal async Task CameraCommandAsync(string key)
    {
        var hub = Orchestrator.Camera;
        switch (key)
        {
            case "open":
            case "keep":
                if (key == "open" && hub.Mode == Claudive.Core.Camera.CameraMode.KeptOn) { hub.LetTurnOff(); OnUi(() => Note($"The camera turns off after {Settings.CameraOffSeconds} s unused now.")); return; }
                bool ok = await hub.OpenAsync(keepOn: key == "keep");
                OnUi(() => Note(ok ? key == "keep" ? "Camera on. It stays on until you say “turn off the camera”."
                                                   : $"Camera on. It turns off after {Settings.CameraOffSeconds} s unused. Say “keep the camera on” to keep it."
                                   : hub.Problem ?? "The camera did not start."));
                break;
            case "hide":
            case "show":
                if (!hub.IsOn && key == "show") { await CameraCommandAsync("open"); hub.SetWindow(true); return; }
                if (!hub.IsOn) { OnUi(() => Note("The camera is already off.")); return; }
                hub.SetWindow(key == "show");
                OnUi(() => Note(key == "show" ? "Camera window shown." : "Camera window hidden. The camera is still on."));
                break;
            case "off":
                bool was = hub.IsOn;
                await hub.TurnOffAsync();
                OnUi(() => Note(was ? "Camera off." : "The camera is already off."));
                break;
        }
    }

    /// <summary>
    /// Settings > Appearance > Show Claudive in screen recordings: the overlays (captions, drawings,
    /// pointer glow, screen edge), their drawing close buttons and the camera window follow at once.
    /// </summary>
    internal void ApplyCaptureEverywhere()
    {
        foreach (var o in _overlays) o.SetHideFromCapture(Settings.HideFromCapture);
        _cameraWindow?.ApplyCaptureSetting();
        uint want = Settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE;
        foreach (var h in Claudive.Core.Screen.OwnWindows.List()) Native.SetWindowDisplayAffinity(h, want);
    }

    private async Task SwitchCameraAsync()
    {
        var hub = Orchestrator.Camera;
        OnUi(() => _cameraWindow?.Reset());
        await hub.SwitchDeviceAsync();
        OnUi(() => Note(hub.IsOn ? "Switched to the camera you chose." : hub.Problem ?? "The chosen camera did not start."));
    }

    private void ShowCameraState()
    {
        var hub = Orchestrator.Camera;
        Bar.SetCamera(hub.Mode, hub.WindowShown);
        if (!hub.IsOn)
        {
            if (_cameraWindow != null) { _cameraWindow.Hide(); _cameraWindow.Reset(); }
            return;
        }
        if (_cameraWindow == null)
        {
            _cameraWindow = new CameraWindow(Settings);
            _cameraWindow.HideClicked += () => _ = CameraCommandAsync("hide");
            _cameraWindow.CloseClicked += () => _ = CameraCommandAsync("off");
        }
        _cameraWindow.SetState(hub.Mode, hub.SecondsLeft, hub.Problem);
        if (hub.WindowShown && !_cameraWindow.IsVisible) { _cameraWindow.Show(); _cameraWindow.OnFrame(hub.Source); }
        else if (!hub.WindowShown && _cameraWindow.IsVisible) _cameraWindow.Hide();
    }

    private void TrySave()
    {
        try { Settings.Save(); } catch { }
    }

    public async Task ApplyVoiceModeAsync(string mode, bool save = true)
    {
        // Loading a speech model can take a few seconds, so it runs off the UI thread.
        bool ok = await Task.Run(() => Voice.SetMode(mode));
        Settings.VoiceMode = ok ? Voice.Mode : "off";
        if (save) TrySave();
        if (_hooks != null) _hooks.PushToTalkBinding = Settings.VoiceMode == "push" ? Keys.Read(Settings.PushToTalkKey) : null;
        OnUi(() =>
        {
            Bar.RefreshLabels();
            if (Settings.VoiceMode == "off") Bar.SetLevel(0);
        });
    }

    /// <summary>The reply voice and its speed, from Settings.</summary>
    private void ApplyVoice()
    {
        _speaker.VoiceName = Settings.SpeakVoice;
        _speaker.Rate = Settings.SpeakRate;
    }

    private void OpenSettings()
    {
        bool wasCompact = Settings.Compact;
        string wasCamera = Settings.CameraDevice;
        var personal = new PersonalLink
        {
            Personal = Claudive.Core.Memory.PersonalInfo.Load(),
            Tasks = Orchestrator.Tasks,
            Memory = Orchestrator.Memory,
            Run = id => _ = Orchestrator.RunTaskAsync(id),
        };
        var usage = new UsageLink { Plan = Orchestrator.Plan, Meter = Orchestrator.Usage, LogsDir = AppPaths.LogsDir };
        var window = new SettingsWindow(Settings, Voice.EngineName, Account, personal, usage) { Topmost = Bar.Topmost || Orb.IsVisible, Camera = Orchestrator.Camera };
        if (window.ShowDialog() != true) return;
        Bar.ApplyCaptureSetting();
        Orb.ApplyCaptureSetting();
        Orb.ApplyAvatar();
        Confirm.ApplyCaptureSetting();
        Toast.ApplyCaptureSetting();
        ApplyCaptureEverywhere();
        if (Settings.Compact != wasCompact) { if (Settings.Compact) Collapse(); else Expand(focus: false); }
        ApplyActing(Orchestrator.State is AgentState.Thinking or AgentState.Acting or AgentState.Confirming);
        if (_hooks != null) _hooks.HotkeyBinding = Keys.Read(Settings.Hotkey);
        if (_hooks != null) _hooks.CameraHotkeyBinding = Settings.CameraHotkeyOn ? Keys.Read(Settings.CameraHotkey) : null;
        if (Settings.CameraDevice != wasCamera && Orchestrator.Camera.IsOn) _ = SwitchCameraAsync();
        ShowCameraState(); // mirror view and the rest take effect at once
        ApplyVoice();
        Bar.RefreshLabels();
        RefreshUsage();
        PruneLogs();
        _ = ApplyVoiceModeAsync(Settings.VoiceMode);
    }

    /// <summary>Deletes action-log days older than Settings > Safety > Keep the log for.</summary>
    private void PruneLogs()
    {
        int removed = Claudive.Core.Tools.LogFiles.Prune(AppPaths.LogsDir, Settings.LogKeepDays, DateTime.Now);
        if (removed > 0) Orchestrator.Log.Write($"removed {removed} old log day(s), keeping {Settings.LogKeepDays} days");
    }

    private ClaudeAccountLink? _account;
    private CancellationTokenSource? _signInWait;

    /// <summary>The Claude account, for the Brain page: its state, sign in and sign out.</summary>
    public ClaudeAccountLink Account => _account ??= new ClaudeAccountLink
    {
        Current = () => Orchestrator.Account,
        SignIn = OpenLoginTerminal,
        SignOut = async () =>
        {
            _signInWait?.Cancel();
            await Orchestrator.SignOutAsync();
            OnUi(() => Bar.SetNote("Signed out of Claude."));
            _account?.RaiseChanged();
        },
        Waiting = () => _signInWait is { IsCancellationRequested: false },
    };

    /// <summary>
    /// Opens Claude's own sign-in for Claudive's folder, in a terminal and the browser. Claudive never
    /// handles the password. It then checks every few seconds and connects by itself once it is done.
    /// </summary>
    private void OpenLoginTerminal()
    {
        string? claude = Orchestrator.ClaudePath ?? ClaudeCli.Locate(Settings);
        if (claude == null) { Bar.SetNote("The claude program was not found."); return; }
        try
        {
            ClaudeCli.StartLogin(claude, Settings.AllowApiKeyEnv);
            Bar.SetNote("Finish signing in in your browser. Claudive connects by itself.");
        }
        catch (Exception ex)
        {
            Bar.SetNote("The sign-in could not be opened: " + ex.Message);
            return;
        }
        _signInWait?.Cancel();
        var wait = _signInWait = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Account.RaiseChanged();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!wait.IsCancellationRequested)
                {
                    await Task.Delay(3000, wait.Token);
                    var a = await ClaudeCli.GetAuthStatusAsync(claude, Settings.AllowApiKeyEnv, wait.Token);
                    if (!a.LoggedIn) continue;
                    await Orchestrator.CheckSetupAsync();
                    Orchestrator.Log.Write("signed in to Claude");
                    OnUi(() => Bar.SetNote("Connected to Claude."));
                    break;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                wait.Cancel();
                _account?.RaiseChanged();
            }
        });
    }

    // ------------------------------------------------------------ overlays

    /// <summary>The overlay on each screen (for the self-test).</summary>
    internal List<OverlayWindow> OverlaysForTest => Overlays();

    private List<OverlayWindow> Overlays()
    {
        var monitors = ScreenCapture.MonitorBounds();
        if (_overlays.Count != monitors.Count || !_overlays.Select(o => o.ScreenBounds).SequenceEqual(monitors))
        {
            foreach (var o in _overlays) o.Close();
            _overlays.Clear();
            foreach (var m in monitors) _overlays.Add(new OverlayWindow(m, Settings.HideFromCapture));
        }
        return _overlays;
    }

    private OverlayWindow OverlayAt(int x, int y)
    {
        var all = Overlays();
        return all.FirstOrDefault(o => o.ScreenBounds.Contains(x, y)) ?? all[0];
    }

    // ------------------------------------------------------------ IAgentUi

    // Where Claude last clicked or drew, for captions shown next to its work.
    private (System.Drawing.Point At, DateTime When)? _workPoint;

    public void ShowClick(int x, int y)
    {
        _workPoint = (new System.Drawing.Point(x, y), DateTime.UtcNow);
        OnUi(() => OverlayAt(x, y).Ripple(x, y));
    }

    public void ShowAnnotations(IReadOnlyList<Annotation> shapes, double seconds, bool clearFirst) => OnUi(() =>
    {
        if (clearFirst) foreach (var o in Overlays()) o.ClearMarks();
        // Each screen gets its shapes as one drawing, with one × to remove it.
        foreach (var onScreen in shapes.Select(a => a with { Color = a.Color ?? Settings.DrawColor })
                                       .GroupBy(a => OverlayAt(a.Bounds.Left + a.Bounds.Width / 2, a.Bounds.Top + a.Bounds.Height / 2)))
            onScreen.Key.AddMarks(onScreen.ToList(), seconds);
        if (shapes.Count > 0)
        {
            var b = shapes[0].Bounds;
            _workPoint = (new System.Drawing.Point(b.Left + b.Width / 2, b.Bottom), DateTime.UtcNow);
        }
    });

    /// <summary>Removes all of Claude's drawings, on every screen.</summary>
    public void ClearDrawings() => OnUi(() => { foreach (var o in Overlays()) o.ClearMarks(); });

    public void ShowCaption(string text, bool speak)
    {
        OnUi(() =>
        {
            Native.GetCursorPos(out var p);
            foreach (var o in Overlays()) o.HideCaption();
            // Next to Claude's work: where it last clicked or drew in the last 20 seconds, else the pointer.
            System.Drawing.Point? near = null;
            if (Settings.CaptionPlace == "near")
                near = _workPoint is { } wp && (DateTime.UtcNow - wp.When).TotalSeconds < 20 ? wp.At : new System.Drawing.Point(p.X, p.Y);
            var at = near ?? new System.Drawing.Point(p.X, p.Y);
            Toast.Show(text, OverlayAt(at.X, at.Y).ScreenBounds, near);
            Bar.SetReply(text);
        });
        if (speak && Settings.SpeakReplies) _speaker.Speak(text);
    }

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        if (AutoConfirm != null) return AutoConfirm(question);
        var pending = await _ui.InvokeAsync(() => Confirm.Ask(question, Settings.ConfirmTimeoutSeconds, ct));
        return await pending;
    }

    public async Task<bool> CountdownAsync(string question, int seconds, CancellationToken ct)
    {
        if (AutoConfirm != null) return AutoConfirm("countdown: " + question);
        var pending = await _ui.InvokeAsync(() => Confirm.Countdown(question, seconds, ct));
        return await pending;
    }

    public async ValueTask DisposeAsync()
    {
        _foregroundTimer.Stop();
        try { await Orchestrator.Camera.TurnOffAsync("off: Claudive closed"); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        Orchestrator.Camera.Dispose();
        _hooks?.Dispose();
        _tray?.Dispose();
        Voice.Dispose();
        _speaker.Dispose();
        foreach (var o in _overlays) o.Close();
        Orb.Close();
        Confirm.Answer(false);
        Confirm.Close();
        Toast.Close();
        await Orchestrator.DisposeAsync();
    }

    private static string Minutes(int m) => m == 1 ? "1 minute" : $"{m} minutes";
}
