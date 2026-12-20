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
/// Claude's short replies, shown near the bottom of the screen the mouse is on. A small window of
/// its own, so its close button can be clicked (the overlay lets clicks through). It never takes
/// the keyboard. It goes after the time set in Settings, unless the mouse rests on it.
/// </summary>
public sealed class ToastWindow : Window
{
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xF5, 0xF4, 0xEF));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0xA8, 0xA6, 0x9E));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57));
    private static readonly Brush Card = new SolidColorBrush(Color.FromArgb(0xF2, 0x1F, 0x1E, 0x1D));

    private readonly AppSettings _settings;
    private readonly TextBlock _text = new() { Foreground = Ink, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560 };
    private readonly DispatcherTimer _timer = new();
    private nint _hwnd;

    public ToastWindow(AppSettings settings)
    {
        _settings = settings;
        Title = "Claudive";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;

        CloseButton = new Button
        {
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = Muted },
            Width = 22, Height = 22, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Focusable = false,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Close (or say \"close the message\")",
            Template = CloseTemplate(),
        };
        CloseButton.Click += (_, _) => Dismiss();

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(CloseButton, Dock.Right);
        row.Children.Add(CloseButton);
        row.Children.Add(_text);

        Content = new Border
        {
            Margin = new Thickness(14),   // room for the shadow
            Padding = new Thickness(14, 8, 8, 8),
            CornerRadius = new CornerRadius(10),
            Background = Card,
            BorderBrush = Accent,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
            Child = row,
        };

        _timer.Tick += (_, _) => { if (!IsMouseOver) Dismiss(); };
        // While the mouse rests on it, it stays; it goes a moment after the mouse leaves.
        MouseLeave += (_, _) => { if (IsVisible) Restart(); };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
            ApplyCaptureSetting();
        };
    }

    /// <summary>The close button, for the self-test's real click.</summary>
    internal Button CloseButton { get; }

    /// <summary>The text shown now, or null when no toast is up.</summary>
    public string? Shown => IsVisible ? _text.Text : null;

    public void ApplyCaptureSetting()
    {
        if (_hwnd != 0)
            Native.SetWindowDisplayAffinity(_hwnd, _settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    /// <summary>
    /// Shows the text for the time set in Settings: near the bottom of the given screen area (real
    /// pixels), or next to <paramref name="near"/> (where Claude is working) when that is given.
    /// </summary>
    public void Show(string text, System.Drawing.Rectangle screen, System.Drawing.Point? near = null)
    {
        if (!_settings.ShowToasts || string.IsNullOrWhiteSpace(text)) return;
        _text.Text = text.Trim();
        _text.FontSize = _settings.CaptionFontSize;
        _text.MaxWidth = _settings.CaptionFontSize > 15 ? 680 : 560;
        _text.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_settings.CaptionHex));
        if (!IsVisible) Show();
        UpdateLayout();
        // Place it by real pixels, so it lands right on any monitor and at any display scaling.
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = ActualWidth * dpi.DpiScaleX, h = ActualHeight * dpi.DpiScaleY;
        var (x, y) = Place(screen, w, h, near, dpi.DpiScaleY);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        Placed = new System.Drawing.Rectangle(x, y, (int)w, (int)h);
        Restart();
    }

    /// <summary>Where the toast was put last, in real pixels (for the self-test).</summary>
    internal System.Drawing.Rectangle Placed { get; private set; }

    /// <summary>
    /// The top-left corner in real pixels. Next to a point: just below and to the right of it, so the
    /// spot itself stays in view; above it when there is no room below; always inside the screen.
    /// </summary>
    internal static (int X, int Y) Place(System.Drawing.Rectangle screen, double w, double h, System.Drawing.Point? near, double scale)
    {
        if (near is not { } p || !screen.Contains(p))
            return ((int)(screen.X + (screen.Width - w) / 2), (int)(screen.Bottom - h - 70 * scale));
        double gap = 26 * scale;
        double x = p.X - 20 * scale;
        double y = p.Y + gap;
        if (y + h > screen.Bottom - 8 * scale) y = p.Y - gap - h;
        x = Math.Clamp(x, screen.X + 8 * scale, Math.Max(screen.X + 8 * scale, screen.Right - w - 8 * scale));
        y = Math.Clamp(y, screen.Y + 8 * scale, Math.Max(screen.Y + 8 * scale, screen.Bottom - h - 8 * scale));
        return ((int)x, (int)y);
    }

    private void Restart()
    {
        _timer.Stop();
        double seconds = _settings.ToastSecondsFor(_settings.WorkMode);
        if (seconds <= 0) return; // "until the next toast": the next one, the × or "close the message" takes it down
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        _timer.Start();
    }

    /// <summary>Takes the toast down now.</summary>
    public void Dismiss()
    {
        _timer.Stop();
        if (IsVisible) Hide();
    }

    private static ControlTemplate CloseTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), "bd"));
        t.Triggers.Add(hover);
        return t;
    }
}
