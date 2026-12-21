using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Claudive.Core;
using Claudive.Core.Camera;

namespace Claudive.App;

/// <summary>
/// Claudive's floating camera window: the live view with a red "LIVE" dot, how long it stays on,
/// and Hide and Close. It never takes the keyboard, can be dragged, and is always kept out of
/// screenshots, so the screen pictures Claude gets never show it.
/// </summary>
public sealed class CameraWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Image _view = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _state = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xD5, 0xCC)), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _waiting = new() { Text = "Starting the camera\u2026", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(16) };
    private WriteableBitmap? _bitmap;
    private int _pending;
    private nint _hwnd;

    public event Action? HideClicked;
    public event Action? CloseClicked;

    public CameraWindow(AppSettings settings)
    {
        _settings = settings;
        Title = "Claudive camera";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Width = 336;
        Height = 286;

        var frame = new Border
        {
            CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1E, 0x1C)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x38, 0x34)), BorderThickness = new Thickness(1), Padding = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45 },
            Margin = new Thickness(8),
        };
        var dock = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 6), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        var live = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        live.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        live.Children.Add(new TextBlock { Text = "LIVE", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        live.Children.Add(_state);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(HeadButton("\uE921", "Hide the camera window (the camera stays on)", () => HideClicked?.Invoke()));
        buttons.Children.Add(HeadButton("\uE711", "Turn off the camera", () => CloseClicked?.Invoke()));
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(live);
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch (InvalidOperationException) { } Remember(); } };
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        var screen = new Grid { Background = Brushes.Black, ClipToBounds = true };
        screen.Children.Add(_view);
        screen.Children.Add(_waiting);
        screen.Clip = null;
        dock.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = screen, Background = Brushes.Black });
        frame.Child = dock;
        Content = frame;
        _view.RenderTransformOrigin = new Point(0.5, 0.5);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
            // Out of recordings unless Settings > Appearance lets Claudive show in them. Claude's screenshots
            // leave it out either way: Claude gets the camera as its own picture, never inside the screen one.
            ApplyCaptureSetting();
        };
        Place();
    }

    private static Button HeadButton(string glyph, string tip, Action click)
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.AppendChild(content);
        var b = new Button
        {
            Content = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Width = 26, Height = 24,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xD5, 0xCC)), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip,
            Focusable = false, Template = new ControlTemplate(typeof(Button)) { VisualTree = face }, Margin = new Thickness(2, 0, 0, 0),
        };
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>For the self-test's picture only: lets screenshots show the window for a moment.</summary>
    internal void AllowCaptureForTest(bool allow)
    {
        if (allow) Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_NONE);
        else ApplyCaptureSetting();
    }

    public void ApplyCaptureSetting()
    {
        if (_hwnd != 0) Native.SetWindowDisplayAffinity(_hwnd, _settings.HideFromCapture ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);
    }

    /// <summary>The window's handle, for the self-test.</summary>
    internal nint Handle => _hwnd;

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        bool fits = _settings.CameraLeft is double left && _settings.CameraTop is double top
                    && left >= SystemParameters.VirtualScreenLeft && top >= SystemParameters.VirtualScreenTop
                    && left + Width <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
                    && top + Height <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        Left = fits ? _settings.CameraLeft!.Value : area.Right - Width - 16;
        Top = fits ? _settings.CameraTop!.Value : area.Bottom - Height - 16;
    }

    private void Remember()
    {
        _settings.CameraLeft = Left;
        _settings.CameraTop = Top;
        try { _settings.Save(); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Shows the mode and the time left, e.g. "Turns off in 45 s" or "Kept on".</summary>
    public void SetState(CameraMode mode, int? secondsLeft, string? problem)
    {
        _state.Text = mode == CameraMode.KeptOn ? "Kept on" : secondsLeft is { } s ? $"Turns off in {s} s" : "On";
        if (problem != null) { _waiting.Text = problem; _waiting.Visibility = Visibility.Visible; }
    }

    /// <summary>Called on any thread when the camera has a new frame. Draws at most one at a time.</summary>
    public void OnFrame(ICameraSource source)
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            if (source.Latest is not { } f) return;
            if (_bitmap == null || _bitmap.PixelWidth != f.Width || _bitmap.PixelHeight != f.Height)
            {
                _bitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);
                _view.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), f.Bgra, f.Width * 4, 0);
            _view.RenderTransform = _settings.CameraMirror ? new ScaleTransform(-1, 1) : Transform.Identity;
            _waiting.Visibility = Visibility.Collapsed;
        });
    }

    /// <summary>Clears the picture, for the next time it opens.</summary>
    public void Reset()
    {
        _view.Source = null;
        _bitmap = null;
        _waiting.Text = "Starting the camera\u2026";
        _waiting.Visibility = Visibility.Visible;
    }
}
