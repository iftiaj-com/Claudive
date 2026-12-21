using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Claudive.Core;
using Claudive.Core.Agent;
using Claudive.Core.Input;

namespace Claudive.App;

public sealed class LogLine
{
    public string Who { get; init; } = "";
    public string Text { get; init; } = "";
    public Brush WhoBrush { get; init; } = Brushes.Gray;
    public Brush TextBrush { get; init; } = Brushes.White;
}

/// <summary>The small floating bar: type or speak a request, see what Claude is doing, stop it.</summary>
public partial class CommandBar : Window
{
    public event Action<string>? Submitted;
    public event Action? StopRequested;
    public event Action? ResumeRequested;
    public event Action<string>? WorkModeChosen;
    public event Action<string>? VoiceModeChosen;
    /// <summary>open | keep | hide | show | off</summary>
    public event Action<string>? CameraChosen;
    private Claudive.Core.Camera.CameraMode _cameraMode;
    private bool _cameraShown;
    public event Action<string>? ModelChosen;
    public event Action<string>? EffortChosen;
    public event Action? CollapseRequested;
    public event Action? SettingsRequested;
    public event Action? NewSessionRequested;
    public event Action? QuitRequested;
    public event Action? CheckSetupRequested;
    public event Action? LoginRequested;
    public event Action? HotkeyPressed;

    private readonly AppSettings _settings;
    private readonly ObservableCollection<LogLine> _log = [];
    private AgentState _state = AgentState.Offline;
    private string _stateText = "Starting…";
    private string _heard = "";
    private string _live = "";
    private const string PlaceholderDefault = "Tell Claude what to do…";
    private nint _hwnd;

    private static readonly Brush Ink = Frozen("#F5F4EF"), Muted = Frozen("#A8A69E"), Accent = Frozen("#D97757"),
        Green = Frozen("#7BB662"), Amber = Frozen("#E5B94E"), Blue = Frozen("#6BA6E0"), Purple = Frozen("#A78BDA"),
        Grey = Frozen("#77756E"), Red = Frozen("#E0645C");

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }


    public CommandBar(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        LogItems.ItemsSource = _log;
        Topmost = settings.AlwaysOnTop;
        LogPanel.Visibility = settings.ShowLog ? Visibility.Visible : Visibility.Collapsed;
        PlaceWindow();
        RefreshLabels();
    }

    private void PlaceWindow()
    {
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_settings.BarLeft is double l && _settings.BarTop is double t
            && l > SystemParameters.VirtualScreenLeft - 100 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && t > SystemParameters.VirtualScreenTop - 20 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60)
        {
            Left = l;
            Top = t;
        }
        else
        {
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + 6;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyCaptureSetting();
    }

    /// <summary>Keeps the bar out of screenshots, so Claude never sees (or clicks) its own controls.</summary>
    public void ApplyCaptureSetting()
    {
        if (_hwnd != 0)
            Native.SetWindowDisplayAffinity(_hwnd, _settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    /// <summary>The open-or-stop shortcut was pressed (raised by the keyboard hook).</summary>
    public void RaiseHotkey() => HotkeyPressed?.Invoke();

    // ------------------------------------------------------------ state

    public void SetState(AgentState state)
    {
        _state = state;
        (StateDot.Fill, _stateText) = state switch
        {
            AgentState.Idle => (Green, "Ready"),
            AgentState.Thinking => (Amber, "Thinking…"),
            AgentState.Acting => (Accent, "Working on your screen…"),
            AgentState.Confirming => (Blue, "Waiting for your OK"),
            AgentState.Paused => (Purple, "Paused. You took over."),
            _ => (Grey, "Not connected"),
        };
        bool busy = state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming;
        SendText.Text = busy ? "Stop" : state == AgentState.Paused ? "Resume" : "Send";
        SendButton.Background = busy ? Red : Accent;
        SendButton.ToolTip = busy ? "Stop now (or press Esc twice)" : state == AgentState.Paused ? "Go on with the task" : "Send (Enter)";
        if (busy) _heard = "";
        RefreshStatus();
    }

    public void SetActivity(string line)
    {
        if (_state is AgentState.Acting or AgentState.Thinking) { _stateText = "Working: " + line; RefreshStatus(); }
    }

    public void SetHeard(string text)
    {
        _heard = text;
        if (_live.Length > 0) { SetLive(""); return; }
        RefreshStatus();
    }

    /// <summary>
    /// Words heard so far in the sentence being spoken. They show dimmed in the text box, like
    /// text being typed, and in the status line when the box already holds typed text.
    /// An empty string takes them away.
    /// </summary>
    public void SetLive(string text)
    {
        _live = text;
        // The box is narrow: keep the newest words in view.
        string shown = text.Length > 46 ? "…" + text[^45..] : text;
        Placeholder.Text = text.Length > 0 ? shown : PlaceholderDefault;
        Placeholder.FontStyle = text.Length > 0 ? FontStyles.Italic : FontStyles.Normal;
        RefreshStatus();
    }

    public void SetNote(string text)
    {
        _stateText = text;
        RefreshStatus();
    }

    private void RefreshStatus() =>
        StatusText.Text = _live.Length > 0 && Input.Text.Length > 0 ? $"{_stateText}  ·  Hearing: {_live}"
            : _heard.Length > 0 ? $"{_stateText}  ·  Heard: “{_heard}”" : _stateText;

    public void SetLevel(float level) => LevelBar.Width = Math.Clamp(level, 0, 1) * 46;

    public void SetCapturing(bool on) => MicGlyph.Foreground = on ? Accent : Ink;

    public void SetUsage(string text)
    {
        UsageText.Text = text;
        UsageText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public void RefreshLabels()
    {
        ModeText.Text = _settings.WorkMode switch { "teach" => "Teach", "ask" => "Ask", _ => "Do" };
        MicText.Text = _settings.VoiceMode switch
        {
            "push" => "Hold " + Keys.Short(_settings.PushToTalkKey),
            "wake" => "“Hey Claude”",
            "continuous" => "Open mic",
            _ => "Off",
        };
        MicGlyph.Opacity = _settings.VoiceMode == "off" ? 0.45 : 1;
        PinButton.Content = Topmost ? "\uE840" : "\uE718";
        PinButton.Foreground = Topmost ? Accent : Ink;
        PinButton.ToolTip = Topmost ? "Always on top is on. Click to turn it off." : "Always on top is off. Click to turn it on.";
        LogButton.Content = LogPanel.Visibility == Visibility.Visible ? "\uE70E" : "\uE70D";
    }

    // ------------------------------------------------------------ reply and log

    public void BeginReply()
    {
        ReplyText.Text = "";
        ReplyText.Visibility = Visibility.Collapsed;
    }

    public void AppendReply(string delta)
    {
        if (delta.Length == 0) { ReplyText.Text = ""; return; }
        ReplyText.Text += delta;
        ReplyText.Visibility = Visibility.Visible;
    }

    public void SetReply(string text)
    {
        ReplyText.Text = text;
        ReplyText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void AddLog(TranscriptItem item)
    {
        var (who, whoBrush, textBrush) = item.Role switch
        {
            "user" => ("You", Blue, Ink),
            "claude" => ("Claude", Accent, Ink),
            "action" => ("Did", Green, Muted),
            _ => ("Note", Amber, Muted),
        };
        _log.Add(new LogLine { Who = who, Text = item.Text, WhoBrush = whoBrush, TextBrush = textBrush });
        while (_log.Count > 200) _log.RemoveAt(0);
        LogScroll.ScrollToEnd();
        if (item.Role == "system") SetNote(item.Text);
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke();


    // ------------------------------------------------------------ setup banner

    public void ShowSetup(string? problem)
    {
        SetupPanel.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        SetupText.Text = problem ?? "";
        LoginButton.Visibility = problem != null && problem.Contains("Sign in") ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Login_Click(object sender, RoutedEventArgs e) => LoginRequested?.Invoke();
    private void CheckAgain_Click(object sender, RoutedEventArgs e) => CheckSetupRequested?.Invoke();

    // ------------------------------------------------------------ input

    public void FocusInput()
    {
        if (!IsVisible) Show();
        Activate();
        Input.Focus();
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Submit();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (Input.Text.Length > 0) Input.Clear();
            else if (_state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming) StopRequested?.Invoke();
        }
    }

    private void Submit()
    {
        string text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Clear();
        _heard = "";
        Submitted?.Invoke(text);
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        bool busy = _state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming;
        if (Input.Text.Trim().Length > 0) Submit();       // typing while Claude works steers the task
        else if (busy) StopRequested?.Invoke();
        else if (_state == AgentState.Paused) ResumeRequested?.Invoke();
        else Input.Focus();
    }

    private void Shell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        _settings.BarLeft = Left;
        _settings.BarTop = Top;
        try { _settings.Save(); } catch { }
    }

    // ------------------------------------------------------------ menus

    /// <summary>The menu opened last, for the self-test's pictures.</summary>
    internal ContextMenu? LastMenu { get; private set; }

    private void OpenMenu(Button anchor, ContextMenu menu)
    {
        LastMenu = menu;
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, bool isChecked, Action onClick, string? tip = null)
    {
        var item = new MenuItem { Header = header, IsCheckable = false, IsChecked = isChecked, ToolTip = tip };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Do: Claude carries out the task", _settings.WorkMode == "do", () => WorkModeChosen?.Invoke("do")));
        menu.Items.Add(Item("Teach: Claude points, you click", _settings.WorkMode == "teach", () => WorkModeChosen?.Invoke("teach")));
        menu.Items.Add(Item("Ask: Claude answers about the screen", _settings.WorkMode == "ask", () => WorkModeChosen?.Invoke("ask")));
        OpenMenu(ModeButton, menu);
    }

    private void MicButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item($"Push to talk (hold {Keys.Short(_settings.PushToTalkKey)})", _settings.VoiceMode == "push", () => VoiceModeChosen?.Invoke("push")));
        menu.Items.Add(Item("Wake word (say “Hey Claude”)", _settings.VoiceMode == "wake", () => VoiceModeChosen?.Invoke("wake")));
        menu.Items.Add(Item("Continuous (open mic, every sentence is sent)", _settings.VoiceMode == "continuous", () => VoiceModeChosen?.Invoke("continuous")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Voice off", _settings.VoiceMode == "off", () => VoiceModeChosen?.Invoke("off")));
        OpenMenu(MicButton, menu);
    }

    private void CameraButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        bool on = _cameraMode != Claudive.Core.Camera.CameraMode.Off;
        menu.Items.Add(Item("Open camera (turns off when unused)", _cameraMode == Claudive.Core.Camera.CameraMode.Open, () => CameraChosen?.Invoke("open")));
        menu.Items.Add(Item("Keep camera on", _cameraMode == Claudive.Core.Camera.CameraMode.KeptOn, () => CameraChosen?.Invoke("keep")));
        if (on) menu.Items.Add(Item(_cameraShown ? "Hide camera window" : "Show camera window", false, () => CameraChosen?.Invoke(_cameraShown ? "hide" : "show")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Turn off camera", !on, () => CameraChosen?.Invoke("off")));
        OpenMenu(CameraButton, menu);
    }

    /// <summary>The camera button: a slash and "Off" when off, the accent color when on.</summary>
    public void SetCamera(Claudive.Core.Camera.CameraMode mode, bool shown)
    {
        _cameraMode = mode;
        _cameraShown = shown;
        bool on = mode != Claudive.Core.Camera.CameraMode.Off;
        CameraSlash.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        CameraGlyph.Foreground = on ? (Brush)FindResource("Accent") : (Brush)FindResource("Ink");
        CameraText.Text = !on ? "Off" : mode == Claudive.Core.Camera.CameraMode.KeptOn ? "Kept on" : "On";
        if (on && !shown) CameraText.Text += " (hidden)";
        CameraButton.ToolTip = on ? "Camera is on. Click for options." : "Camera: let Claude see what you hold up";
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var models = new MenuItem { Header = "Model: " + AppSettings.ModelLabel(_settings.Model) };
        foreach (var (id, label, note) in AppSettings.KnownModels)
            models.Items.Add(Item(label, _settings.Model.Equals(id, StringComparison.OrdinalIgnoreCase), () => ModelChosen?.Invoke(id), note));
        if (!AppSettings.KnownModels.Any(m => m.Id.Equals(_settings.Model, StringComparison.OrdinalIgnoreCase)))
            models.Items.Add(Item(_settings.Model + " (from Settings)", true, () => { }));
        menu.Items.Add(models);
        var efforts = new MenuItem { Header = "Effort: " + _settings.Effort };
        foreach (var effort in AppSettings.Efforts)
            efforts.Items.Add(Item(effort, _settings.Effort == effort, () => EffortChosen?.Invoke(effort), effort switch
            {
                "low" => "Fastest replies, least of your plan. Good for clear, simple steps.",
                "medium" => "Thinks a little longer before each step.",
                "high" => "For tricky tasks. Slower.",
                _ => "Longest thinking. Slowest and heaviest on your plan.",
            }));
        menu.Items.Add(efforts);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("New session", false, () => NewSessionRequested?.Invoke(), "Forget the current conversation"));
        menu.Items.Add(Item("Settings…", false, () => SettingsRequested?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Quit Claudive", false, () => QuitRequested?.Invoke()));
        OpenMenu(MenuButton, menu);
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        _settings.AlwaysOnTop = Topmost;
        try { _settings.Save(); } catch { }
        RefreshLabels();
    }

    public void SetPinned(bool pinned)
    {
        Topmost = pinned;
        _settings.AlwaysOnTop = pinned;
        RefreshLabels();
    }

    private void LogButton_Click(object sender, RoutedEventArgs e)
    {
        LogPanel.Visibility = LogPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _settings.ShowLog = LogPanel.Visibility == Visibility.Visible;
        try { _settings.Save(); } catch { }
        RefreshLabels();
        LogScroll.ScrollToEnd();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
    }
}
