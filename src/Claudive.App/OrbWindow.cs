using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Claudive.Core;
using Claudive.Core.Agent;

namespace Claudive.App;

/// <summary>
/// The small floating form of Claudive: a round orb that can sit anywhere on the screen.
/// Its ring shows what is going on (listening, thinking, working, waiting for an OK), and a
/// short label under it shows the words being heard or the state. Click it to open the full
/// bar, drag it to move it, right-click it for the menu.
/// </summary>
public sealed class OrbWindow : Window
{
    public event Action? ExpandRequested;
    public event Action? StopRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;
    public event Action<string>? VoiceModeChosen;

    private const double CoreSize = 46, RingSize = 60;

    private static readonly Color Accent = Rgb("#D97757"), AccentDeep = Rgb("#B8573A"), Ink = Rgb("#F5F4EF"),
        Green = Rgb("#7BB662"), Amber = Rgb("#E5B94E"), Blue = Rgb("#6BA6E0"), Purple = Rgb("#A78BDA"), Grey = Rgb("#77756E");

    private readonly AppSettings _settings;
    private readonly Ellipse _ring = new() { Width = RingSize, Height = RingSize, StrokeThickness = 2.5 };
    private readonly Path _arc = new() { StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Ellipse _core = new() { Width = CoreSize, Height = CoreSize };
    private Path _mark = null!;
    // The chosen avatar picture, used for every choice but the flat Claudive mark.
    private readonly Image _avatar = new() { Width = AvatarSize, Height = AvatarSize, IsHitTestVisible = false };
    private readonly Grid _figure = new() { IsHitTestVisible = false };
    private readonly TranslateTransform _float = new();
    private const double AvatarSize = 66;
    private readonly Border _badge = new();
    private readonly Border _label = new();
    private readonly TextBlock _labelText = new();
    private readonly ScaleTransform _ringScale = new(1, 1);
    private readonly RotateTransform _arcSpin = new(0);
    private readonly DispatcherTimer _anim = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _labelTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private AgentState _state = AgentState.Idle;
    private bool _capturing;
    private float _level;
    private double _phase;
    private Point _downAt;
    private bool _dragged;
    private nint _hwnd;

    public OrbWindow(AppSettings settings)
    {
        _settings = settings;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // the empty corners let clicks through to the app below
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Claudive";
        Icon = AppIcon.ImageSource;

        Content = Build();
        _anim.Tick += (_, _) => Animate();
        IsVisibleChanged += (_, _) => UpdateAnimation();
        _labelTimer.Tick += (_, _) => { _labelTimer.Stop(); if (_state == AgentState.Idle && !_capturing) SetLabel(""); };
        SetState(AgentState.Idle);
        SetLabel("");
        ApplyAvatar();
    }

    /// <summary>Shows the avatar chosen in Settings, in 2D or 3D, and starts or stops the float.</summary>
    public void ApplyAvatar()
    {
        bool mark = _settings.Avatar == "claudive" && _settings.AvatarStyle != "3d";
        var image = mark ? null : Avatars.Image(_settings.Avatar, _settings.AvatarStyle, _settings.AvatarTurn);
        if (image == null) mark = true;
        _avatar.Source = image;
        // Claudive's ball fills its picture, so it gets the flat mark's size; a hero's figure needs more room.
        _avatar.Width = _avatar.Height = _settings.Avatar == "claudive" ? CoreSize + 4 : AvatarSize;
        _avatar.Visibility = mark ? Visibility.Collapsed : Visibility.Visible;
        _core.Visibility = _mark.Visibility = mark ? Visibility.Visible : Visibility.Collapsed;
        AvatarName = mark ? "Claudive" : Avatars.Find(_settings.Avatar).Name;
        Floating = _settings.AvatarFloat;
        if (Floating)
        {
            // A slow bob of a few pixels, eased at both ends, like something hanging in water.
            var bob = new DoubleAnimation(-2.5, 2.5, TimeSpan.FromSeconds(1.8))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            _float.BeginAnimation(TranslateTransform.YProperty, bob);
        }
        else
        {
            _float.BeginAnimation(TranslateTransform.YProperty, null);
            _float.Y = 0;
        }
    }

    /// <summary>The name of the avatar shown now (for the self-test).</summary>
    internal string AvatarName { get; private set; } = "Claudive";
    internal bool Floating { get; private set; }
    internal ImageSource? AvatarImage => _avatar.Visibility == Visibility.Visible ? _avatar.Source : null;

    private UIElement Build()
    {
        // The ring and the spinner arc sit around the core.
        _ring.RenderTransformOrigin = new Point(0.5, 0.5);
        _ring.RenderTransform = _ringScale;

        var arcGeometry = new PathGeometry([new PathFigure(new Point(RingSize / 2, 1.5),
            [new ArcSegment(new Point(RingSize - 1.5, RingSize / 2), new Size(RingSize / 2 - 1.5, RingSize / 2 - 1.5), 0, false, SweepDirection.Clockwise, true)], false)]);
        _arc.Data = arcGeometry;
        _arc.Width = _arc.Height = RingSize;
        _arc.RenderTransformOrigin = new Point(0.5, 0.5);
        _arc.RenderTransform = _arcSpin;

        _core.Fill = new RadialGradientBrush(Accent, AccentDeep)
        {
            GradientOrigin = new Point(0.35, 0.3),
            Center = new Point(0.45, 0.4),
            RadiusX = 0.75,
            RadiusY = 0.75,
        };
        _core.Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black };

        // Two chevrons, the same mark as the tray icon: the "dive".
        var mark = _mark = new Path
        {
            Data = Geometry.Parse("M 15,15 L 23,23 L 31,15 M 15,23 L 23,31 L 31,23"),
            Stroke = new SolidColorBrush(Ink),
            StrokeThickness = 3.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = CoreSize,
            Height = CoreSize,
            IsHitTestVisible = false,
        };

        // A small "open" badge that shows on hover.
        _badge.Width = _badge.Height = 18;
        _badge.CornerRadius = new CornerRadius(9);
        _badge.Background = new SolidColorBrush(Rgb("#FF2B2A27"));
        _badge.BorderBrush = new SolidColorBrush(Rgb("#55FFFFFF"));
        _badge.BorderThickness = new Thickness(1);
        _badge.HorizontalAlignment = HorizontalAlignment.Right;
        _badge.VerticalAlignment = VerticalAlignment.Top;
        _badge.Opacity = 0;
        _badge.IsHitTestVisible = false;
        _badge.Child = new TextBlock
        {
            Text = "\uE740",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 9,
            Foreground = new SolidColorBrush(Ink),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var orb = new Grid { Width = RingSize + 8, Height = RingSize + 8, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        orb.Children.Add(Center(_ring));
        orb.Children.Add(Center(_arc));
        // The figure (the mark or the avatar) sits inside the ring, and floats on its own when asked.
        _figure.Children.Add(Center(_core));
        _figure.Children.Add(Center(mark));
        _avatar.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.5, Color = Colors.Black };
        RenderOptions.SetBitmapScalingMode(_avatar, BitmapScalingMode.HighQuality);
        _figure.Children.Add(Center(_avatar));
        _figure.RenderTransform = _float;
        orb.Children.Add(Center(_figure));
        orb.Children.Add(_badge);
        orb.ToolTip = "Claudive. Click to open, drag to move, right-click for more.";
        orb.MouseEnter += (_, _) => _badge.Opacity = 1;
        orb.MouseLeave += (_, _) => _badge.Opacity = 0;
        orb.MouseLeftButtonDown += Orb_MouseDown;
        orb.MouseLeftButtonUp += Orb_MouseUp;
        orb.MouseMove += Orb_MouseMove;
        orb.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };

        _labelText.Foreground = new SolidColorBrush(Ink);
        _labelText.FontSize = 12;
        _labelText.TextTrimming = TextTrimming.CharacterEllipsis;
        _labelText.TextAlignment = TextAlignment.Center;
        _labelText.MaxWidth = 210;
        _label.Child = _labelText;
        _label.Background = new SolidColorBrush(Rgb("#E61F1E1D"));
        _label.BorderBrush = new SolidColorBrush(Rgb("#33FFFFFF"));
        _label.BorderThickness = new Thickness(1);
        _label.CornerRadius = new CornerRadius(10);
        _label.Padding = new Thickness(9, 3, 9, 4);
        _label.Margin = new Thickness(0, 2, 0, 0);
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _label.IsHitTestVisible = false;

        var stack = new StackPanel { Margin = new Thickness(6) };
        stack.Children.Add(orb);
        stack.Children.Add(_label);
        // A fixed width keeps the orb in place when the label grows or shrinks.
        return new Grid { Width = 230, Children = { stack } };
    }

    private static FrameworkElement Center(FrameworkElement e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        // Not a window Alt+Tab should offer, and never one that takes the keyboard.
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        ApplyCaptureSetting();
    }

    public void ApplyCaptureSetting()
    {
        if (_hwnd != 0)
            Native.SetWindowDisplayAffinity(_hwnd, _settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    /// <summary>Puts the orb where it was last left, or at the given screen point (in WPF units), kept on screen.</summary>
    public void Place(double? nearLeft, double? nearTop)
    {
        double left = _settings.OrbLeft ?? nearLeft ?? SystemParameters.WorkArea.Right - 260;
        double top = _settings.OrbTop ?? nearTop ?? SystemParameters.WorkArea.Bottom - 140;
        Left = Math.Clamp(left, SystemParameters.VirtualScreenLeft - 80, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 150);
        Top = Math.Clamp(top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 90);
    }

    // ------------------------------------------------------------ state

    public void SetState(AgentState state)
    {
        _state = state;
        var color = state switch
        {
            AgentState.Thinking => Amber,
            AgentState.Acting => Accent,
            AgentState.Confirming => Blue,
            AgentState.Paused => Purple,
            AgentState.Offline => Grey,
            _ => Green,
        };
        _ring.Stroke = new SolidColorBrush(color);
        _arc.Stroke = new SolidColorBrush(color);
        _arc.Visibility = state is AgentState.Thinking or AgentState.Acting ? Visibility.Visible : Visibility.Collapsed;
        _core.Opacity = state == AgentState.Offline ? 0.55 : 1;
        _avatar.Opacity = state == AgentState.Offline ? 0.55 : 1;

        string text = state switch
        {
            AgentState.Thinking => "Thinking…",
            AgentState.Acting => "Working…",
            AgentState.Confirming => "Waiting for your OK",
            AgentState.Paused => "Paused. Click to see why.",
            AgentState.Offline => "Not connected. Click to see why.",
            _ => "",
        };
        if (text.Length > 0 || _labelText.Text is "Thinking…" or "Working…" or "Waiting for your OK") SetLabel(text, sticky: text.Length > 0);
        UpdateAnimation();
    }

    public void SetActivity(string line)
    {
        if (_state is AgentState.Acting or AgentState.Thinking) SetLabel(line, sticky: true);
    }

    public void SetCapturing(bool on)
    {
        _capturing = on;
        if (on && _labelText.Text.Length == 0) SetLabel("Listening…", sticky: true);
        else if (!on && _labelText.Text == "Listening…") SetLabel("");
        UpdateAnimation();
    }

    public void SetLevel(float level) => _level = Math.Clamp(level, 0, 1);

    /// <summary>Text under the orb. A sticky label stays until replaced; others fade after a few seconds when idle.</summary>
    public void SetLabel(string text, bool sticky = false)
    {
        text = text.Replace('\n', ' ').Trim();
        _labelText.Text = text;
        _label.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        _labelTimer.Stop();
        if (text.Length > 0 && !sticky) _labelTimer.Start();
    }

    private void UpdateAnimation()
    {
        bool moving = _capturing || _state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming;
        if (moving && IsVisible) _anim.Start();
        else
        {
            _anim.Stop();
            _ringScale.ScaleX = _ringScale.ScaleY = 1;
            _ring.Opacity = _state == AgentState.Idle ? 0.55 : 0.9;
        }
    }


    private void Animate()
    {
        _phase += 0.033;
        if (_capturing)
        {
            // The ring breathes with the voice.
            double s = 1 + _level * 0.22;
            _ringScale.ScaleX = _ringScale.ScaleX * 0.6 + s * 0.4;
            _ringScale.ScaleY = _ringScale.ScaleX;
            _ring.Opacity = 0.7 + _level * 0.3;
        }
        else
        {
            double pulse = 1 + 0.05 * Math.Sin(_phase * (_state == AgentState.Confirming ? 6 : 3));
            _ringScale.ScaleX = _ringScale.ScaleY = pulse;
            _ring.Opacity = 0.75;
        }
        if (_arc.Visibility == Visibility.Visible) _arcSpin.Angle = (_arcSpin.Angle + (_state == AgentState.Acting ? 9 : 6)) % 360;
    }

    // ------------------------------------------------------------ mouse

    private void Orb_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _downAt = PointToScreen(e.GetPosition(this));
        _dragged = false;
        ((UIElement)sender).CaptureMouse();
    }

    private void Orb_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragged) return;
        var now = PointToScreen(e.GetPosition(this));
        if (Math.Abs(now.X - _downAt.X) + Math.Abs(now.Y - _downAt.Y) < 6) return;
        _dragged = true;
        ((UIElement)sender).ReleaseMouseCapture();
        try { DragMove(); } catch (InvalidOperationException) { }
        _settings.OrbLeft = Left;
        _settings.OrbTop = Top;
        try { _settings.Save(); } catch { }
    }

    private void Orb_MouseUp(object sender, MouseButtonEventArgs e)
    {
        ((UIElement)sender).ReleaseMouseCapture();
        if (!_dragged) ExpandRequested?.Invoke();
    }

    internal ContextMenu? LastMenu { get; private set; }

    internal void ShowMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click, bool isChecked = false)
        {
            var m = new MenuItem { Header = header, IsChecked = isChecked };
            m.Click += (_, _) => click();
            return m;
        }
        menu.Items.Add(Item("Open the bar", () => ExpandRequested?.Invoke()));
        if (_state is AgentState.Thinking or AgentState.Acting or AgentState.Confirming or AgentState.Paused)
            menu.Items.Add(Item("Stop", () => StopRequested?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"Push to talk (hold {Keys.Short(_settings.PushToTalkKey)})", () => VoiceModeChosen?.Invoke("push"), _settings.VoiceMode == "push"));
        menu.Items.Add(Item("Wake word (say “Hey Claude”)", () => VoiceModeChosen?.Invoke("wake"), _settings.VoiceMode == "wake"));
        menu.Items.Add(Item("Continuous (open mic)", () => VoiceModeChosen?.Invoke("continuous"), _settings.VoiceMode == "continuous"));
        menu.Items.Add(Item("Voice off", () => VoiceModeChosen?.Invoke("off"), _settings.VoiceMode == "off"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Settings…", () => SettingsRequested?.Invoke()));
        menu.Items.Add(Item("Quit", () => QuitRequested?.Invoke()));
        menu.PlacementTarget = this;
        LastMenu = menu;
        menu.IsOpen = true;
    }

    private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
