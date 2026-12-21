using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Claudive.Core;

namespace Claudive.App;

/// <summary>
/// The "may I?" question, in a window of its own. It stays above every other window until it is
/// answered, whatever the bar, the orb or the pin are doing. It does not take the keyboard when it
/// appears, so a key pressed in another app cannot answer it by accident. Claude cannot click it:
/// it belongs to Claudive, and Claudive's own windows are off limits to Claude's clicks.
/// </summary>
public sealed class ConfirmWindow : Window
{
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xF5, 0xF4, 0xEF));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0xA8, 0xA6, 0x9E));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
    private static readonly Brush Card = new SolidColorBrush(Color.FromRgb(0x26, 0x25, 0x22));

    private readonly AppSettings _settings;
    private readonly TextBlock _question = new() { Foreground = Ink, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _heard = new() { Foreground = Accent, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _countdownText = new() { Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Border _timeBar = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = Accent, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _timeTrack = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private TaskCompletionSource<bool>? _pending;
    private DateTime _deadline;
    private int _seconds;
    private bool _countdown;
    private readonly TextBlock _headerText = new() { Foreground = Muted, FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private nint _hwnd;

    public ConfirmWindow(AppSettings settings)
    {
        _settings = settings;
        Title = "Claudive asks";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = true;
        ShowActivated = false;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;

        var deny = MakeButton("Deny", solid: false);
        deny.Click += (_, _) => Answer(false);
        var allow = MakeButton("Allow", solid: true);
        allow.Margin = new Thickness(8, 0, 0, 0);
        allow.Click += (_, _) => Answer(true);
        AllowButton = allow;
        DenyButton = deny;

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock { Text = "\uE7BA", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Accent, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        _headerText.Text = "Claude asks before going on";
        header.Children.Add(_headerText);

        _timeTrack.Child = _timeBar;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(deny);
        buttons.Children.Add(allow);

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(_question);
        body.Children.Add(_heard);
        body.Children.Add(_countdownText);
        body.Children.Add(_timeTrack);
        body.Children.Add(buttons);

        Content = new Border
        {
            Margin = new Thickness(18),   // room for the shadow
            Padding = new Thickness(20, 16, 20, 16),
            CornerRadius = new CornerRadius(14),
            Background = Card,
            BorderBrush = Accent,
            BorderThickness = new Thickness(1.5),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.55, Color = Colors.Black },
            Child = body,
        };

        _timer.Tick += (_, _) => Tick();
        // Esc answers no; there is no key that answers yes, so a stray Enter cannot allow anything.
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Answer(false); e.Handled = true; } };
        // Dragging the card moves it. A press anywhere on a button (its text or its shape) is left to the button.
        MouseLeftButtonDown += (_, e) => { if (!IsOnButton(e.OriginalSource as DependencyObject)) try { DragMove(); } catch (InvalidOperationException) { } };
        SourceInitialized += (_, _) => { _hwnd = new WindowInteropHelper(this).Handle; ApplyCaptureSetting(); };
    }

    public bool Pending => _pending != null;

    /// <summary>True while a send countdown runs.</summary>
    public bool CountingDown => _pending != null && _countdown;

    /// <summary>The question was answered (allow) or ran out of time (timedOut, which counts as no).</summary>
    public event Action<bool, bool>? Answered;

    /// <summary>The Allow and Deny buttons, for the self-test's real clicks.</summary>
    internal Button AllowButton { get; private set; } = null!;
    internal Button DenyButton { get; private set; } = null!;

    private static bool IsOnButton(DependencyObject? d)
    {
        for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
        return false;
    }

    /// <summary>The question shown now, or null.</summary>
    public string? Question => _pending != null ? _question.Text : null;

    public void ApplyCaptureSetting()
    {
        if (_hwnd != 0)
            Native.SetWindowDisplayAffinity(_hwnd, _settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    /// <summary>Shows the question and waits for Allow or Deny. No answer in time counts as no. Cancelling takes it down.</summary>
    public Task<bool> Ask(string question, int seconds, CancellationToken ct) => Open(question, seconds, countdown: false, ct);

    /// <summary>
    /// Shows what is about to be sent, and counts down. True when the time runs out with no stop, or on
    /// Send now. Cancel, Esc, a spoken "stop" or "no", and cancelling all stop it.
    /// </summary>
    public Task<bool> Countdown(string question, int seconds, CancellationToken ct) => Open(question, seconds, countdown: true, ct);

    private Task<bool> Open(string question, int seconds, bool countdown, CancellationToken ct)
    {
        _pending?.TrySetResult(false);
        _countdown = countdown;
        _headerText.Text = countdown ? "Claude is about to send" : "Claude asks before going on";
        DenyButton.Content = countdown ? "Cancel" : "Deny";
        AllowButton.Content = countdown ? "Send now" : "Allow";
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;
        _seconds = Math.Max(1, seconds);
        _deadline = DateTime.UtcNow.AddSeconds(_seconds);
        _question.Text = question;
        _heard.Visibility = Visibility.Collapsed;
        Tick();

        if (!IsVisible) Show();
        PlaceOnActiveScreen();
        Topmost = false; // re-assert, so it lands above other topmost windows too
        Topmost = true;
        _timer.Start();
        try { SystemSounds.Exclamation.Play(); } catch { }

        ct.Register(() => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(_pending, tcs)) { Close(tcs); tcs.TrySetCanceled(ct); }
        }));
        return tcs.Task;
    }

    /// <summary>Shows what the microphone heard while the question waits, so a misheard answer is not silent.</summary>
    public void ShowHeard(string text)
    {
        if (_pending == null) return;
        _heard.Text = $"I heard “{text.Trim().TrimEnd('.', '!', '?', ',')}”. Was that a yes or a no?";
        _heard.Visibility = Visibility.Visible;
    }

    /// <summary>The "heard" line shown now, or null (for the self-test).</summary>
    internal string? HeardLine => _heard.Visibility == Visibility.Visible ? _heard.Text : null;

    public void Answer(bool allow) => Answer(allow, timedOut: false);

    private void Answer(bool allow, bool timedOut)
    {
        var tcs = _pending;
        if (tcs == null) return;
        Close(tcs);
        tcs.TrySetResult(allow);
        Answered?.Invoke(allow, timedOut);
    }

    private void Close(TaskCompletionSource<bool> tcs)
    {
        if (!ReferenceEquals(_pending, tcs)) return;
        _pending = null;
        _timer.Stop();
        Hide();
    }

    private void Tick()
    {
        double left = Math.Max(0, (_deadline - DateTime.UtcNow).TotalSeconds);
        _countdownText.Text = _countdown
            ? $"Sending in {Math.Ceiling(left):0} s. Press Esc, click Cancel or say \u201Cstop\u201D to stop it."
            : $"No answer in {Math.Ceiling(left):0} s counts as no. You can also just say yes or no, in your own words.";
        double track = _timeTrack.ActualWidth > 0 ? _timeTrack.ActualWidth : Width - 76;
        _timeBar.Width = track * left / _seconds;
        // A countdown that runs out goes ahead; a question that runs out counts as no.
        if (left <= 0 && _pending != null) Answer(_countdown, timedOut: !_countdown);
    }

    /// <summary>Upper middle of the screen that holds the window in front, so it is seen where the user is looking.</summary>
    private void PlaceOnActiveScreen()
    {
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        try
        {
            var fg = Native.GetForegroundWindow();
            if (fg != 0 && Native.GetWindowRect(fg, out var r))
            {
                var screen = System.Windows.Forms.Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                var source = PresentationSource.FromVisual(this);
                double sx = source?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
                var w = screen.WorkingArea;
                area = new Rect(w.Left / sx, w.Top / sy, w.Width / sx, w.Height / sy);
            }
        }
        catch { }
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + area.Height * 0.22;
    }

    private static Button MakeButton(string text, bool solid)
    {
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "Bd";
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        bd.SetValue(Border.PaddingProperty, new Thickness(20, 0, 20, 0));
        bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        bd.AppendChild(cp);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = bd };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85, "Bd"));
        template.Triggers.Add(hover);

        return new Button
        {
            Content = text,
            Template = template,
            Height = 36,
            MinWidth = 96,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand,
            Focusable = false,
            Foreground = solid ? Brushes.White : Ink,
            Background = solid ? Accent : new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            BorderBrush = solid ? Accent : new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
        };
    }
}
