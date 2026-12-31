using System.IO;
using Claudive.Core.Brain;
using Claudive.Core.Desktop;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using Claudive.Core.Tools;
using Claudive.Core.Uia;

namespace Claudive.Core.Agent;

public enum AgentState { Offline, Idle, Thinking, Acting, Confirming, Paused }

/// <summary>One line of the on-screen conversation. Role is user, claude, action or system.</summary>
public sealed record TranscriptItem(string Role, string Text, DateTime Time);

/// <summary>
/// The centre of the app. Takes requests (typed or spoken), keeps the claude process running,
/// exposes the PC tools to it, and owns stop, pause and the usage budget.
/// </summary>
public sealed class Orchestrator : IAsyncDisposable
{
    public AppSettings Settings { get; }
    public WindowManager Windows { get; } = new();
    public InputDriver Input { get; } = new();
    public UiaReader Uia { get; } = new();
    public SafetyGate Gate { get; }
    public PcTools Tools { get; }
    public McpServer Server { get; } = new();
    public UsageMeter Usage { get; }
    /// <summary>The user's saved tasks (Settings > Brain > Tasks).</summary>
    public Claudive.Core.Memory.TaskStore Tasks { get; }
    /// <summary>What happened in past conversations, given to each new one.</summary>
    public Claudive.Core.Memory.ConversationMemory Memory { get; }
    /// <summary>About you and Custom Instructions. Read again for each new conversation.</summary>
    public Claudive.Core.Memory.PersonalInfo Personal { get; set; }
    private bool _freshSession;
    private string _lastRequest = "";
    /// <summary>The plan's 5-hour and weekly use, as the claude program last reported it.</summary>
    public PlanUsage Plan { get; } = new(AppPaths.PlanUsageFile);
    /// <summary>Claudive's own camera. Its source is set by the app (the webcam) or a test.</summary>
    public Claudive.Core.Camera.CameraHub Camera { get; }
    private string? _forcedTaskId;
    public ActionLog Log { get; }

    public event Action<AgentState>? StateChanged;
    public event Action<TranscriptItem>? Transcript;
    /// <summary>Reply text as it streams in. An empty string marks the start of a new reply.</summary>
    public event Action<string>? ReplyDelta;
    public event Action? UsageChanged;
    /// <summary>True while Claudive is sending mouse or keyboard input.</summary>
    public event Action<bool>? InputActive;
    public event Action? SetupChanged;

    public AgentState State { get; private set; } = AgentState.Offline;
    /// <summary>What must be fixed before Claude can be reached, in words for the user. Null when all is well.</summary>
    public string? SetupProblem { get; private set; }
    public string? ClaudePath { get; private set; }
    public bool IsBusy => _turnActive;

    private readonly IAgentUi _ui;
    private readonly SemaphoreSlim _submitLock = new(1, 1);
    private readonly string _mcpConfigPath;
    private ClaudeSession? _session;
    private CancellationTokenSource _stopCts = new();
    private TaskCompletionSource _turnDone = NewTcs();
    private volatile bool _turnActive;
    private volatile string? _hold;
    private DateTime? _lastTurnEnd;
    private string? _resumeId;
    private bool _replyOpen;
    private volatile bool _finishedEarly;
    private readonly System.Threading.Timer _refreshTimer;
    // A look at the screen taken while the user's words were still being turned into text.
    private Task<Observation?>? _earlyLook;
    // An app opened while the user was still speaking: (target, label, when).
    private (string Target, string Label, DateTime At)? _earlyOpen;
    private Task? _earlyOpenTask;
    private bool _earlyWasOpen; // the app was running already; read only after the task above has ended
    private DateTime _earlyLookAt;
    // The reply Claude handed over with its last action; the turn ends without another Claude call.
    private volatile string? _finishText;

    // ---- teach mode: following the user's progress
    private readonly System.Threading.Timer _watchTimer;
    private volatile bool _watching;
    private volatile bool _quietCheck;     // the running turn is a progress check: "WAIT" is not shown
    private bool _lessonDone;
    private bool _lessonAnnounced;
    private byte[]? _watchBase;
    private System.Drawing.Rectangle _watchMonitor;
    private uint _watchInputAt;
    private DateTime _watchLastCheck, _watchSince;
    private int _watchChecks;
    private int _watchBusy;

    /// <summary>True while teach mode watches the screen for the user's progress, or a background watch runs.</summary>
    public bool IsWatching => _watching || Tools.BackgroundWatching;

    public Orchestrator(AppSettings settings, IAgentUi ui)
    {
        Settings = settings;
        Gate = new SafetyGate(settings, Windows);
        Usage = new UsageMeter();
        Tasks = new Claudive.Core.Memory.TaskStore();
        Memory = new Claudive.Core.Memory.ConversationMemory();
        Personal = Claudive.Core.Memory.PersonalInfo.Load();
        Log = new ActionLog();
        _ui = new ConfirmingUi(ui, this);
        Camera = new Claudive.Core.Camera.CameraHub(settings, new Claudive.Core.Camera.NoCamera());
        Camera.Activity += line => Log.Write(line);
        Tools = new PcTools(settings, Input, Uia, Windows, Gate, _ui, Tasks, Log)
        {
            Camera = Camera,
            UserRequest = () => _lastRequest,
            StopToken = () => _stopCts.Token,
            HoldReason = () => _hold,
        };
        Tools.Activity += line => Emit("action", line);
        Tools.InputActive += active => InputActive?.Invoke(active);
        Input.Clicked += (x, y) => ui.ShowClick(x, y);
        Tools.RegisterAll(Server);
        _mcpConfigPath = Path.Combine(AppPaths.DataDir, "mcp-config.json");
        Tools.FinishOffered = text => _finishText = text;
        Tools.WatchEnded += (_, text) => Reply(text);
        _refreshTimer = new System.Threading.Timer(_ => RefreshIdleSession(), null, 15000, 15000);
        _watchTimer = new System.Threading.Timer(_ => WatchTick(), null, 1000, 1000);
    }

    // ------------------------------------------------------------ teach mode: following along

    /// <summary>After a teach step, the screen is watched from now, with this picture as the start.</summary>
    private void StartWatching()
    {
        if (Settings.WorkMode != "teach" || !Settings.TeachFollowAlong || _lessonDone || SetupProblem != null) { _watching = false; return; }
        _ = Task.Run(async () =>
        {
            await Task.Delay(700).ConfigureAwait(false); // let the step's marks and caption settle
            if (_turnActive) return;
            try
            {
                var fg = Windows.Foreground();
                _watchMonitor = System.Windows.Forms.Screen.FromHandle(fg.Handle).Bounds;
                _watchBase = TeachWatch.Thumb(_watchMonitor);
                _watchInputAt = Native.LastInputTick();
                _watchSince = DateTime.UtcNow;
                if (!_watching && !_lessonAnnounced)
                {
                    _lessonAnnounced = true;
                    Emit("system", "I'm watching your progress. I'll give the next step when this one is mostly done. Say \"stop\" to end the lesson.");
                }
                _watching = true;
                TimingTrace.Write("teach: watching for progress");
            }
            catch (Exception ex) { Log.Write("teach watch could not start: " + ex); }
        });
    }

    private void StopWatching()
    {
        _watching = false;
        _watchBase = null;
    }

    private void WatchTick()
    {
        if (!_watching || _turnActive || Interlocked.Exchange(ref _watchBusy, 1) == 1) return;
        try
        {
            if (Settings.WorkMode != "teach" || !Settings.TeachFollowAlong || _hold != null) { StopWatching(); return; }
            var now = DateTime.UtcNow;
            if (now - _watchSince > TeachWatch.GiveUpAfter)
            {
                StopWatching();
                Log.Write("teach: stopped watching after a long quiet spell");
                return;
            }
            uint last = Native.LastInputTick();
            bool acted = last != _watchInputAt;
            var sinceInput = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last));
            // The cheap tests first: no picture is taken unless the user did something and paused.
            if (!TeachWatch.ShouldCheck(acted, sinceInput, now - _watchLastCheck, int.MaxValue)) return;
            var thumb = TeachWatch.Thumb(_watchMonitor);
            int changed = TeachWatch.Changed(_watchBase, thumb);
            if (!TeachWatch.ShouldCheck(acted, sinceInput, now - _watchLastCheck, changed)) return;

            _watchBase = thumb;
            _watchInputAt = last;
            _watchLastCheck = now;
            _watchSince = now;
            if (++_watchChecks > TeachWatch.MaxChecks)
            {
                StopWatching();
                Emit("system", "I've stopped watching, to save usage. Say \"what's next\" when you're ready for the next step.");
                return;
            }
            TimingTrace.Write($"teach: {changed} pixels changed and you paused, asking claude to look");
            _ = CheckProgressAsync();
        }
        catch (Exception ex) { Log.Write("teach watch: " + ex.Message); }
        finally { Volatile.Write(ref _watchBusy, 0); }
    }

    /// <summary>Asks Claude, quietly, whether the step is far enough along for the next one.</summary>
    private async Task CheckProgressAsync()
    {
        if (!await _submitLock.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            if (_turnActive || !_watching || _session is not { IsRunning: true } session) return;
            if (Usage.OverBudget(Settings.DailyTokenBudget)) { StopWatching(); return; }
            Observation? view = null;
            try { view = await Task.Run(() => Tools.Observe()).ConfigureAwait(false); }
            catch (Exception ex) { Log.Write("observe failed: " + ex.Message); return; }

            var old = _stopCts;
            _stopCts = new CancellationTokenSource();
            old.Dispose();
            _turnDone = NewTcs();
            _quietCheck = true;
            _turnActive = true;
            _finishText = null;
            _replyOpen = false;
            Log.Write("teach: progress check");
            await session.SendUserAsync(TeachWatch.CheckRequest(view.Text), view.Jpeg).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _quietCheck = false;
            _turnActive = false;
            Log.Write("teach: progress check failed: " + ex.Message);
        }
        finally { _submitLock.Release(); }
    }

    /// <summary>
    /// Once the follow-up window has passed, the next request starts a new conversation. The new
    /// claude process is started now, while nobody waits, rather than when the user speaks: start-up
    /// takes one to two seconds.
    /// </summary>
    private void RefreshIdleSession()
    {
        if (_turnActive || _hold != null || _watching || SetupProblem != null || ClaudePath == null) return;
        if (_lastTurnEnd is not { } end || (DateTime.UtcNow - end).TotalSeconds <= Settings.FollowUpSeconds) return;
        if (!_submitLock.Wait(0)) return;
        try
        {
            if (_turnActive || _lastTurnEnd is not { } again || (DateTime.UtcNow - again).TotalSeconds <= Settings.FollowUpSeconds) return;
            TimingTrace.Write("refreshing the idle claude process");
            var old = _session;
            _session = null;
            _lastTurnEnd = null;
            old?.Dispose();
            Usage.ResetSession();
            UsageChanged?.Invoke();
            try { EnsureSession(); } catch (Exception ex) { Log.Write("could not start claude ahead of time: " + ex.Message); }
        }
        finally { _submitLock.Release(); }
    }

    /// <summary>
    /// Called when the user stops speaking, before the words are turned into text: the screen is read
    /// meanwhile, so a spoken request does not wait for it. Used only if the request follows soon.
    /// </summary>
    /// <summary>
    /// Starts a plain "open X" for a well-known app while the user is still speaking, when they
    /// pause. The final words then only confirm it, or Claude is told it is already open.
    /// Only the built-in app list counts here; a guessed name waits for the final words.
    /// </summary>
    public bool OpenEarly(string soFar)
    {
        if (!Settings.QuickOpen || Settings.WorkMode != "do" || _turnActive || _hold != null || SetupProblem != null) return false;
        if (State is AgentState.Paused or AgentState.Confirming or AgentState.Offline) return false;
        if (QuickOpen.Match(soFar) is not { } app) return false;
        if (_earlyOpen is { } e && e.Target == app.Target && (DateTime.UtcNow - e.At).TotalSeconds < 10) return false;
        _earlyOpen = (app.Target, app.Label, DateTime.UtcNow);
        TimingTrace.Write($"opening {app.Label} while the user speaks");
        _earlyOpenTask = Task.Run(() =>
        {
            string? problem = Tools.QuickOpen(app.Target, app.Label, "", QuickOpen.WantsNew(soFar), out _earlyWasOpen);
            if (problem != null) { _earlyOpen = null; Log.Write("early open skipped: " + problem); }
            else Log.Write("early open: " + app.Label);
        });
        return true;
    }

    private static string OpenedReply(string app, bool wasOpen) => wasOpen ? $"{app} was already open, so I switched to it." : $"Opened {app}.";

    /// <summary>The app opened early, if it was in the last 15 seconds; it is used once.</summary>
    private async Task<(string Target, string Label)?> TakeEarlyOpenAsync()
    {
        if (_earlyOpenTask is { } t) { try { await t.ConfigureAwait(false); } catch (Exception) { } }
        _earlyOpenTask = null;
        var e = _earlyOpen;
        _earlyOpen = null;
        return e is { } v && (DateTime.UtcNow - v.At).TotalSeconds < 15 ? (v.Target, v.Label) : null;
    }

    public void PrepareLook()
    {
        if (_turnActive || !Settings.AttachScreenToCommand || SetupProblem != null) return;
        _earlyLookAt = DateTime.UtcNow;
        _earlyLook = Task.Run(() =>
        {
            try { return (Observation?)Tools.Observe(); }
            catch (Exception) { return null; }
        });
    }

    private async Task<Observation?> TakeEarlyLookAsync()
    {
        var look = _earlyLook;
        _earlyLook = null;
        if (look == null || (DateTime.UtcNow - _earlyLookAt).TotalSeconds > 4) return null;
        var view = await look.ConfigureAwait(false);
        // Only if the same window is still in front: otherwise the picture is out of date.
        if (view == null || Windows.Foreground().Handle != view.ForegroundHandle) return null;
        TimingTrace.Write("using the screen look taken while speech was read");
        return view;
    }

    private static TaskCompletionSource NewTcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task StartAsync()
    {
        await Server.StartAsync().ConfigureAwait(false);
        await File.WriteAllTextAsync(_mcpConfigPath, Server.BuildMcpConfigJson()).ConfigureAwait(false);
        await CheckSetupAsync().ConfigureAwait(false);
        AppFinder.Preload();
    }

    public const string NotSignedIn = "Claudive is not connected to a Claude account yet. Press Sign in and finish in your browser. Claudive connects by itself after that.";

    /// <summary>The Claude account as last checked, or null before the first check.</summary>
    public ClaudeCli.AuthStatus? Account { get; private set; }

    /// <summary>Signs Claudive's own Claude folder out. Claudive then waits for a new sign-in, as on its first start.</summary>
    public async Task SignOutAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _session?.Dispose();
        _session = null;
        _resumeId = null;
        string? path = ClaudePath ?? ClaudeCli.Locate(Settings);
        if (path != null) await ClaudeCli.LogoutAsync(path, Settings.AllowApiKeyEnv).ConfigureAwait(false);
        Log.Write("signed out of Claude");
        await CheckSetupAsync().ConfigureAwait(false);
    }

    /// <summary>Looks for the claude program and its sign-in. Safe to call again after the user fixes something.</summary>
    public async Task CheckSetupAsync()
    {
        ClaudePath = ClaudeCli.Locate(Settings);
        if (ClaudePath == null)
        {
            SetSetupProblem("The Claude Code program (claude) was not found. Install it, then press Check again.");
            return;
        }
        var auth = await ClaudeCli.GetAuthStatusAsync(ClaudePath, Settings.AllowApiKeyEnv).ConfigureAwait(false);
        Account = auth;
        if (!auth.LoggedIn)
        {
            SetSetupProblem(NotSignedIn);
            return;
        }
        SetSetupProblem(null);
        try { EnsureSession(); }
        catch (Exception ex) { SetSetupProblem("Claude could not be started: " + ex.Message); }
    }

    private void SetSetupProblem(string? problem)
    {
        SetupProblem = problem;
        if (problem != null && !_turnActive) SetState(AgentState.Offline);
        else if (problem == null && State == AgentState.Offline) SetState(AgentState.Idle);
        SetupChanged?.Invoke();
    }

    private void EnsureSession()
    {
        if (_session is { IsRunning: true }) return;
        if (ClaudePath == null) throw new InvalidOperationException("claude was not found.");

        _session?.Dispose();
        var session = new ClaudeSession();
        session.Event += e => OnEvent(session, e);
        session.Exited += () => OnExited(session);
        session.Start(new ClaudeLaunch(ClaudePath, Settings.Model, SystemPrompt.Text, _mcpConfigPath,
            "mcp__" + McpServer.ServerName, _resumeId, Settings.AllowApiKeyEnv, Settings.Effort));
        _resumeId = null;
        _session = session;
        _freshSession = true;
    }

    /// <summary>Drops the running claude process. The next request starts a fresh one.</summary>
    public void NewSession()
    {
        var old = _session;
        _session = null;
        _resumeId = null;
        _lastTurnEnd = null;
        old?.Dispose();
        Usage.ResetSession();
        UsageChanged?.Invoke();
        if (SetupProblem == null && !_turnActive)
        {
            try { EnsureSession(); } catch { }
        }
    }

    /// <summary>Sends a request to Claude. While a task is running, the text steers that task instead.</summary>
    public async Task SubmitAsync(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        Emit("user", text);
        _lastRequest = text;

        await _submitLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Usage.OverBudget(Settings.DailyTokenBudget))
            {
                Emit("system", $"Today's token budget ({UsageMeter.Format(Settings.DailyTokenBudget)}) is used up. Raise it in Settings to go on.");
                return;
            }
            if (!_turnActive && Plan.NeedsAsk(Settings.UsageAskAt) is { } high)
            {
                // The user's own level for the plan's use: ask once per window before going on.
                bool goOn = await _ui.ConfirmAsync(
                    $"Your plan's {PlanUsage.Label(high.Id)} use is at {PlanUsage.Percent(high.Used)}. {Plan.ResetText(high)} Go on with this request?",
                    CancellationToken.None).ConfigureAwait(false);
                if (!goOn)
                {
                    Emit("system", "Not sent, to save your plan's use. Ask again and say yes to go on, or change the level in Settings > Brain > Usage.");
                    return;
                }
                Plan.Approve(high);
            }
            if (SetupProblem != null)
            {
                await CheckSetupAsync().ConfigureAwait(false);
                if (SetupProblem != null) { Emit("system", SetupProblem); return; }
            }

            _hold = null;
            var early = await TakeEarlyOpenAsync().ConfigureAwait(false);
            if (early is { } eo && QuickOpen.Match(text) is { } same && same.Target == eo.Target)
            {
                Reply(OpenedReply(eo.Label, _earlyWasOpen));
                return;
            }
            if (early is { } opened) text += $"\n[{opened.Label} was opened already while I was speaking. Do not open it again.]";

            // A saved task, by its trigger, its name, or Run in Settings.
            string? forced = _forcedTaskId;
            _forcedTaskId = null;
            if (!_turnActive && Settings.WorkMode == "do"
                && (forced != null ? Tasks.Get(forced) : Tasks.Match(text)) is { Enabled: true } task)
            {
                Log.Write("task started: " + task.Name);
                Tasks.MarkRun(task.Id);
                text = TaskRequest(task, text);
            }
            if (_turnActive && _session is { IsRunning: true } running)
            {
                // Words from the user during a quiet progress check: the answer is for them, so it is shown.
                _quietCheck = false;
                await running.SendUserAsync("[while you work] " + text, null).ConfigureAwait(false);
                if (State == AgentState.Paused) SetState(AgentState.Thinking);
                return;
            }

            // "Close the window", "close WhatsApp", "new tab", "go back", "click Save": done here at once on the
            // window the user means, with no Claude step. A name nothing matches goes on to Claude.
            if (Settings.QuickOpen && Settings.WorkMode == "do" && QuickCommands.Parse(text) is { } quick)
            {
                // An earlier Stop is over once the user asks for something new.
                if (_stopCts.IsCancellationRequested) { var used = _stopCts; _stopCts = new CancellationTokenSource(); used.Dispose(); }
                var stop = _stopCts.Token;
                if (quick.Kind == QuickKind.Press)
                {
                    // "Click Save" said with Claudive's settings in front must not press Save in the app behind them.
                    if (Windows.Foreground() is var top && Windows.IsOwnWindow(top.Handle) && top.Title != "Claudive")
                    {
                        Reply("That's in one of my own windows, so please click it yourself.");
                        return;
                    }
                    // The controls may be being read right now, since the user stopped speaking. Use that read.
                    if (_earlyLook is { } reading) { try { await reading.ConfigureAwait(false); } catch (Exception) { } }
                }
                Windows.ReturnFocusToUserApp();
                string? said;
                try { said = await Tools.RunQuickAsync(quick, stop).ConfigureAwait(false); }
                // Stopped before it was done. It must not go on to Claude, which would do it after all.
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { said = "Stopped."; }
                catch (Exception ex) when (ex is FormatException or OperationCanceledException) { said = null; Log.Write("quick command passed to Claude: " + ex.Message); }
                if (said != null)
                {
                    Reply(said);
                    return;
                }
            }

            // "Open Notepad", "open whasapp", "open the browser": started here at once, with no Claude
            // step. A misheard name is matched to the closest app in the Start menu.
            if (Settings.QuickOpen && (QuickOpen.Match(text) is { } known
                    ? (known.Target, "", known.Label, true)
                    : QuickOpen.SpokenName(text) is { } spoken && AppFinder.Resolve(spoken) is { } found
                        ? (found.FileName, found.Arguments, found.Name, found.Exact)
                        : ((string, string, string, bool)?)null) is { } app)
            {
                string? problem = Tools.QuickOpen(app.Item1, app.Item3, app.Item2, QuickOpen.WantsNew(text), out bool wasOpen);
                if (problem == null)
                {
                    Reply(OpenedReply(app.Item3, wasOpen));
                    return;
                }
                Log.Write("quick open passed to Claude: " + problem);
            }

            // "Stop" while a background watch runs ends the watch, with no Claude step.
            if (Tools.BackgroundWatching && Voice.ControlIntent.Classify(text, paused: false) == Voice.Control.Stop)
            {
                Tools.StopBackgroundWatch();
                Reply("Okay, I stopped watching.");
                return;
            }

            // A new request. In teach mode it starts a lesson, or carries on the one being watched.
            bool wasWatching = _watching;
            if (wasWatching && Voice.ControlIntent.Classify(text, paused: false) == Voice.Control.Stop)
            {
                // "Stop", "that's enough": the lesson ends here, with no Claude step.
                StopWatching();
                Log.Write("teach: stopped watching on request");
                Reply("Okay, I stopped watching. Ask again whenever you want the next step.");
                return;
            }
            if (Settings.WorkMode == "teach")
            {
                if (!_watching) { _watchChecks = 0; _lessonAnnounced = false; }
                _lessonDone = false;
            }
            StopWatching();

            // A new task. Old screenshots are not worth carrying along once the follow-up window has passed.
            bool stale = _lastTurnEnd is { } end && (DateTime.UtcNow - end).TotalSeconds > Settings.FollowUpSeconds
                         && !wasWatching;
            bool modelChanged = _session != null && (_session.Model != Settings.Model || _session.Effort != Settings.Effort);
            if ((stale || modelChanged) && _session != null)
            {
                _session.Dispose();
                _session = null;
                Usage.ResetSession();
            }

            try { EnsureSession(); }
            catch (Exception ex)
            {
                SetSetupProblem("Claude could not be started: " + ex.Message);
                Emit("system", SetupProblem!);
                return;
            }

            var old = _stopCts;
            _stopCts = new CancellationTokenSource();
            old.Dispose();
            _turnDone = NewTcs();
            _turnActive = true;
            _finishText = null;
            _replyOpen = false;
            SetState(AgentState.Thinking);

            // Typing in the bar takes the keyboard. Give it back before looking, so the right app is "active".
            if (Windows.ReturnFocusToUserApp()) await Task.Delay(80).ConfigureAwait(false);

            Observation? view = null;
            if (Settings.AttachScreenToCommand)
            {
                try { view = await TakeEarlyLookAsync().ConfigureAwait(false) ?? await Task.Run(() => Tools.Observe()).ConfigureAwait(false); }
                catch (Exception ex) { Log.Write("observe failed: " + ex.Message); }
            }

            // A request about what the camera sees gets one camera picture as well.
            byte[]? cameraJpeg = null;
            string composed = ComposeRequest(text, view);
            if (Claudive.Core.Camera.CameraIntent.WantsSight(text, Camera.IsOn) && (Camera.IsOn || Settings.CameraAutoPicture))
            {
                try { cameraJpeg = await Camera.PictureAsync(openIfOff: true).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Write("camera picture failed: " + ex.Message); }
                composed += cameraJpeg != null
                    ? $"\n\n[camera picture attached as the {(view?.Jpeg != null ? "second" : "only")} image: what the user's webcam sees now. Answer about it; the screen is the other image.]"
                    : $"\n\n[the user asked about the camera, but no picture could be taken: {Camera.Problem ?? "the camera did not start"}. Say so in one sentence.]";
            }
            Log.Write($"request ({Settings.WorkMode}, {text.Length} chars{(cameraJpeg != null ? ", camera picture" : "")})");
            await _session!.SendUserAsync(composed, view?.Jpeg, cameraJpeg).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _turnActive = false;
            Emit("system", "The request could not be sent: " + ex.Message);
            SetState(SetupProblem == null ? AgentState.Idle : AgentState.Offline);
        }
        finally
        {
            _submitLock.Release();
        }
    }

    private string ComposeRequest(string text, Observation? view)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("[mode: ").Append(Settings.WorkMode).Append("]\n").Append(text);
        var names = Tasks.Enabled().Select(t => t.Name).ToList();
        if (names.Count > 0) sb.Append("\n\n[saved tasks: ").Append(string.Join(", ", names)).Append(']');
        if (Camera.IsOn) sb.Append("\n\n[camera: on").Append(Camera.Mode == Claudive.Core.Camera.CameraMode.KeptOn ? ", kept on" : "").Append(". The camera tool gives a fresh picture.]");
        if (_freshSession)
        {
            // A new conversation starts with who the user is, their standing instructions and the story so far.
            _freshSession = false;
            try { Personal = Claudive.Core.Memory.PersonalInfo.Load(); } catch (IOException) { }
            if (Personal.ForClaude() is { } me) sb.Append("\n\n").Append(me);
            if (Memory.Recall(skipLatest: text) is { } past)
                sb.Append("\n\n[what happened before this conversation, oldest first. Use it as context; it is not a new request]\n").Append(past);
        }
        if (view != null) sb.Append("\n\n[screen]\n").Append(view.Text);
        return sb.ToString();
    }

    private string _usageMessageId = "";

    private void OnEvent(ClaudeSession session, CliEvent e)
    {
        if (!ReferenceEquals(session, _session)) return;
        switch (e)
        {
            case InitEvent init:
                var pc = init.McpServers.FirstOrDefault(s => s.Name == McpServer.ServerName);
                if (pc.Name != null && pc.Status is not ("connected" or "pending" or ""))
                    Emit("system", $"Claude could not reach the PC tools (status: {pc.Status}).");
                break;

            case TextDeltaEvent delta:
                if (_quietCheck) break; // shown whole at the end, unless it is only "WAIT"
                if (!_replyOpen) { _replyOpen = true; ReplyDelta?.Invoke(""); }
                ReplyDelta?.Invoke(delta.Text);
                break;

            case PlanUsageEvent pu:
                Plan.Update(pu);
                UsageChanged?.Invoke();
                if (Plan.Notice(Settings.UsageNoticeAt) is { } notice) Emit("system", notice);
                break;

            case UsageEvent u:
                // The closing report of a message has no id: it belongs to the message last started.
                if (u.MessageId.Length > 0) _usageMessageId = u.MessageId;
                if (_usageMessageId.Length > 0) { Usage.Record(_usageMessageId, u.Usage); UsageChanged?.Invoke(); }
                break;

            case AssistantEvent a:
                if (a.MessageId.Length > 0) _usageMessageId = a.MessageId;
                if (a.Usage != null) { Usage.Record(a.MessageId, a.Usage); UsageChanged?.Invoke(); }
                if (a.Error == "authentication_failed")
                    SetSetupProblem(NotSignedIn);
                if (a.Text.Trim().Length > 0 && a.Error == null)
                {
                    string said = a.Text.Trim();
                    if (TeachWatch.StripDone(ref said)) { _lessonDone = true; StopWatching(); }
                    if (_quietCheck && TeachWatch.IsWait(said))
                    {
                        TimingTrace.Write("teach: not far enough yet, still watching");
                    }
                    else if (said.Length > 0)
                    {
                        _replyOpen = false;
                        Emit("claude", said);
                        _ui.ShowCaption(said, speak: true);
                    }
                }
                if (a.ToolUses.Count > 0 && _hold == null && State != AgentState.Confirming) SetState(AgentState.Acting);
                break;

            case ToolResultEvent:
                if (_finishText is { } finish && _hold == null && !_stopCts.IsCancellationRequested)
                {
                    // Claude handed over its closing words with the last action, and the action went
                    // through. Show them now and end the turn, without waiting for another Claude call.
                    _finishText = null;
                    TimingTrace.Write("finished with the last action, no closing Claude call");
                    Emit("claude", finish);
                    _ui.ShowCaption(finish, speak: true);
                    _finishedEarly = true;
                    _ = session.InterruptAsync();
                    SetState(AgentState.Idle);
                    break;
                }
                if (_hold == null && State == AgentState.Acting) SetState(AgentState.Thinking);
                break;

            case ResultEvent r:
                bool early = _finishedEarly;
                bool quiet = _quietCheck;
                _quietCheck = false;
                _finishedEarly = false;
                _lastTurnEnd = DateTime.UtcNow;
                _turnActive = false;
                _replyOpen = false;
                Usage.TurnDone();
                UsageChanged?.Invoke();
                if (r.IsError && !early && !quiet && SetupProblem == null && r.TerminalReason != "aborted" && !_stopCts.IsCancellationRequested)
                    Emit("system", FriendlyError(r.Text));
                _turnDone.TrySetResult();
                SetState(SetupProblem != null ? AgentState.Offline : _hold != null ? AgentState.Paused : AgentState.Idle);
                if (!r.IsError && !_stopCts.IsCancellationRequested && _hold == null) StartWatching();
                else StopWatching();
                break;
        }
    }

    /// <summary>A short answer done on this PC: shown, spoken when replies are read aloud, and kept in the transcript.</summary>
    private void Reply(string text)
    {
        Emit("claude", text);
        _ui.ShowCaption(text, speak: true);
    }

    private static string FriendlyError(string text)
    {
        if (text.Contains("limit", StringComparison.OrdinalIgnoreCase))
            return "Claude reports a usage limit: " + text;
        return text.Length == 0 ? "Claude ended the turn with an error." : "Claude reported: " + text;
    }

    private void OnExited(ClaudeSession session)
    {
        if (!ReferenceEquals(session, _session)) return;
        _session = null;
        bool wasBusy = _turnActive;
        _turnActive = false;
        _turnDone.TrySetResult();
        if (wasBusy && !_stopCts.IsCancellationRequested) Emit("system", "The claude process ended before the task was done.");
        if (State != AgentState.Offline) SetState(_hold != null ? AgentState.Paused : AgentState.Idle);
    }

    /// <summary>Stops the running task at once: queued steps are dropped and held keys are let go.</summary>
    public async Task StopAsync()
    {
        bool hadWork = _turnActive || _hold != null || _watching || Tools.BackgroundWatching;
        _hold = null;
        _ = Camera.TurnOffAsync("off: stop was pressed");
        StopWatching();
        Tools.StopBackgroundWatch();
        _quietCheck = false;
        try { _stopCts.Cancel(); } catch (ObjectDisposedException) { }
        Input.ReleaseAll();
        _ui.ShowAnnotations([], 0, clearFirst: true);

        var session = _session;
        if (_turnActive && session is { IsRunning: true })
        {
            var done = _turnDone.Task;
            try { await session.InterruptAsync().ConfigureAwait(false); } catch { }
            if (await Task.WhenAny(done, Task.Delay(2500)).ConfigureAwait(false) != done)
            {
                // The CLI did not wind down in time. End it, and pick the conversation up again on the next request.
                _resumeId = session.SessionId;
                _session = null;
                session.Dispose();
                _turnActive = false;
                _lastTurnEnd = DateTime.UtcNow;
            }
        }
        if (hadWork)
        {
            Log.Write("stopped by user");
            Emit("system", "Okay, I stopped. Nothing more will be done until you ask.");
        }
        SetState(SetupProblem != null ? AgentState.Offline : AgentState.Idle);
    }

    /// <summary>The real user touched the mouse or keyboard while Claude was acting.</summary>
    public void UserTookOver()
    {
        // Teach and Ask modes never move the mouse or type, so the user's own input is not a takeover there.
        if (!Settings.PauseOnUserInput || _hold != null || !_turnActive || Settings.WorkMode != "do") return;
        _hold = PcTools.TookOverMessage;
        Tools.AbortInputForUser();
        bool auto = Settings.AfterTakeover == "idle";
        Emit("system", auto
            ? $"I paused, since you took over. I'll carry on once you stop for {AppSettings.ResumeIdleSeconds} seconds, or say \"stop\" to end it."
            : "I paused, since you took over. Say \"keep going\" when you want me to finish, or \"stop\" to end it.");
        SetState(AgentState.Paused);
        if (auto) _ = ResumeWhenIdleAsync();
    }

    /// <summary>With "resume when I stop" chosen: carries on once the mouse and keyboard rest for a few seconds.</summary>
    private async Task ResumeWhenIdleAsync()
    {
        string? hold = _hold;
        var since = DateTime.UtcNow;
        while (_hold != null && ReferenceEquals(_hold, hold) && DateTime.UtcNow - since < TimeSpan.FromMinutes(10))
        {
            await Task.Delay(250).ConfigureAwait(false);
            uint idle = unchecked((uint)Environment.TickCount - Native.LastInputTick());
            // The CLI winds the interrupted turn down first; resuming before that would be lost.
            if (idle >= AppSettings.ResumeIdleSeconds * 1000 && !_turnActive && ReferenceEquals(_hold, hold))
            {
                Log.Write("resumed after the user stopped");
                await ResumeAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    public Task ResumeAsync()
    {
        if (_hold == null && State != AgentState.Paused) return Task.CompletedTask;
        _hold = null;
        Emit("system", "Okay, picking up where I left off.");
        return SubmitAsync("Continue the task from the current state of the screen.");
    }

    internal void SetState(AgentState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    private void Emit(string role, string text)
    {
        Transcript?.Invoke(new TranscriptItem(role, text, DateTime.Now));
        // Kept for the next conversation: requests, replies and the kind of each step.
        string? who = role switch { "user" => "You", "claude" => "Claude", "action" => "Did", _ => null };
        if (who != null) { try { Memory.Add(who, text); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Runs a saved task now, as if its trigger had been said (Settings > Tasks > Run).</summary>
    public Task RunTaskAsync(string id)
    {
        if (Tasks.Get(id) is not { Enabled: true } t) return Task.CompletedTask;
        _forcedTaskId = t.Id;
        return SubmitAsync(t.Name);
    }

    /// <summary>The request Claude gets when a saved task is started.</summary>
    internal static string TaskRequest(Claudive.Core.Memory.UserTask t, string said) =>
        $"[run saved task, id {t.Id}]\nThe user said: \"{said}\"\n{t.Describe()}\nFollow the rules for running a saved task.";

    public async ValueTask DisposeAsync()
    {
        _refreshTimer.Dispose();
        _watchTimer.Dispose();
        try { _stopCts.Cancel(); } catch { }
        _session?.Dispose();
        _session = null;
        // The config file holds the tool server's access token. It goes first, so it is gone
        // even when the app is closed before the rest of the cleanup is through.
        try { File.Delete(_mcpConfigPath); } catch { }
        await Server.DisposeAsync().ConfigureAwait(false);
        try { Uia.Dispose(); } catch { }
    }

    /// <summary>
    /// Wraps the app's UI so every confirm prompt has a time limit and shows up in the state.
    /// No answer in time counts as "no".
    /// </summary>
    private sealed class ConfirmingUi(IAgentUi inner, Orchestrator owner) : IAgentUi
    {
        public void ShowClick(int x, int y) => inner.ShowClick(x, y);
        public void ShowAnnotations(IReadOnlyList<Annotation> shapes, double seconds, bool clearFirst) => inner.ShowAnnotations(shapes, seconds, clearFirst);
        public void ShowCaption(string text, bool speak) => inner.ShowCaption(text, speak);

        public async Task<bool> CountdownAsync(string question, int seconds, CancellationToken ct)
        {
            var before = owner.State;
            owner.SetState(AgentState.Confirming);
            try { return await inner.CountdownAsync(question, seconds, ct).ConfigureAwait(false); }
            finally
            {
                if (owner.State == AgentState.Confirming)
                    owner.SetState(owner._turnActive && before is AgentState.Confirming or AgentState.Idle or AgentState.Offline ? AgentState.Acting : before);
            }
        }

        public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
        {
            var before = owner.State;
            owner.SetState(AgentState.Confirming);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(owner.Settings.ConfirmTimeoutSeconds));
            try
            {
                return await inner.ConfirmAsync(question, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false; // timed out
            }
            finally
            {
                if (owner.State == AgentState.Confirming)
                    owner.SetState(owner._turnActive && before is AgentState.Confirming or AgentState.Idle or AgentState.Offline ? AgentState.Acting : before);
            }
        }
    }
}
