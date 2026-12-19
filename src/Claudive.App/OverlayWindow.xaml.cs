using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Claudive.Core;
using Claudive.Core.Tools;
using Drawing = System.Drawing;

namespace Claudive.App;

/// <summary>
/// A see-through, click-through window over one monitor. Claude draws on it: a halo round
/// the cursor, a ripple on each click, circles and arrows when teaching, and captions.
/// Mouse clicks pass straight through it to the apps below.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly Drawing.Rectangle _bounds; // real pixels
    private readonly bool _hideFromCapture;
    private readonly DispatcherTimer _haloTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _captionTimer = new();
    private readonly List<(UIElement Element, DateTime Until)> _marks = [];
    private readonly DispatcherTimer _markTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private nint _hwnd;
    private bool _acting;
    private int _ripples;

    public Drawing.Rectangle ScreenBounds => _bounds;

    public OverlayWindow(Drawing.Rectangle bounds, bool hideFromCapture)
    {
        _bounds = bounds;
        _hideFromCapture = hideFromCapture;
        InitializeComponent();
        _haloTimer.Tick += (_, _) => MoveHalo();
        _captionTimer.Tick += (_, _) => { _captionTimer.Stop(); CaptionBox.Visibility = Visibility.Collapsed; UpdateVisibility(); };
        _markTimer.Tick += (_, _) => ExpireMarks();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE,
            (nint)(ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED));
        if (_hideFromCapture) Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        Cover();
    }

    /// <summary>Sizes the window to its monitor in real pixels, whatever the display scaling is.</summary>
    private void Cover() =>
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, Native.SWP_NOACTIVATE);

    /// <summary>Real desktop pixels to this window's own units.</summary>
    private Point ToLocal(int x, int y)
    {
        var source = PresentationSource.FromVisual(this);
        var m = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return m.Transform(new Point(x - _bounds.X, y - _bounds.Y));
    }

    private Rect ToLocal(Drawing.Rectangle r)
    {
        var a = ToLocal(r.Left, r.Top);
        var b = ToLocal(r.Right, r.Bottom);
        return new Rect(a, b);
    }

    private void EnsureShown()
    {
        if (!IsVisible)
        {
            Show();
            Cover();
        }
    }

    private void UpdateVisibility()
    {
        bool needed = _acting || _ripples > 0 || _marks.Count > 0 || CaptionBox.Visibility == Visibility.Visible;
        if (needed) EnsureShown();
        else if (IsVisible) Hide();
    }

    // ------------------------------------------------------------ acting

    /// <param name="acting">Claude is working.</param>
    /// <param name="edge">Draw the line around the screen as well (a setting, off by default).</param>
    public void SetActing(bool acting, bool edge = false)
    {
        _acting = acting;
        Glow.Visibility = acting && edge ? Visibility.Visible : Visibility.Collapsed;
        if (acting) { _haloTimer.Start(); MoveHalo(); }
        else { _haloTimer.Stop(); Halo.Visibility = Visibility.Collapsed; }
        UpdateVisibility();
    }

    private void MoveHalo()
    {
        if (!Native.GetCursorPos(out var p) || !_bounds.Contains(p.X, p.Y))
        {
            Halo.Visibility = Visibility.Collapsed;
            return;
        }
        var local = ToLocal(p.X, p.Y);
        Canvas.SetLeft(Halo, local.X - Halo.Width / 2);
        Canvas.SetTop(Halo, local.Y - Halo.Height / 2);
        Halo.Visibility = Visibility.Visible;
    }

    public void Ripple(int x, int y)
    {
        if (!_bounds.Contains(x, y)) return;
        EnsureShown();
        var local = ToLocal(x, y);
        var ring = new Ellipse
        {
            Width = 28, Height = 28, Stroke = Brush("#D97757"), StrokeThickness = 3,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.4, 0.4),
        };
        Canvas.SetLeft(ring, local.X - 14);
        Canvas.SetTop(ring, local.Y - 14);
        Marks.Children.Add(ring);

        var grow = new DoubleAnimation(0.4, 2.6, TimeSpan.FromMilliseconds(420)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(420));

        // The window stays up until the ripple is gone. A timer takes the ring away, because an
        // animation's own "done" signal does not come while the window is hidden.
        _ripples++;
        var remove = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(460) };
        remove.Tick += (_, _) =>
        {
            remove.Stop();
            Marks.Children.Remove(ring);
            _ripples--;
            UpdateVisibility();
        };
        remove.Start();
        ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        ring.BeginAnimation(OpacityProperty, fade);
    }

    // ------------------------------------------------------------ captions

    public void ShowCaption(string text)
    {
        CaptionText.Text = text;
        CaptionBox.Visibility = Visibility.Visible;
        _captionTimer.Stop();
        _captionTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(2.5 + text.Length * 0.06, 3, 12));
        _captionTimer.Start();
        UpdateVisibility();
    }

    public void HideCaption()
    {
        _captionTimer.Stop();
        CaptionBox.Visibility = Visibility.Collapsed;
        UpdateVisibility();
    }

    // ------------------------------------------------------------ teaching marks

    public void ClearMarks()
    {
        foreach (var (el, _) in _marks) Marks.Children.Remove(el);
        _marks.Clear();
        _markTimer.Stop();
        UpdateVisibility();
    }

    public void AddMark(Annotation a, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        var stroke = Brush(ColorHex(a.Color));
        void Keep(UIElement el) { Marks.Children.Add(el); _marks.Add((el, until)); }

        var rect = ToLocal(a.Bounds);
        Point labelAt = new(rect.Left, rect.Bottom + 8);
        bool labelAbove = a.Type is "circle" or "box" or "highlight"; // above the mark, so the control below it stays readable

        switch (a.Type)
        {
            case "circle":
            {
                var el = new Ellipse { Width = Math.Max(rect.Width, 20), Height = Math.Max(rect.Height, 20), Stroke = stroke, StrokeThickness = 4 };
                Canvas.SetLeft(el, rect.Left);
                Canvas.SetTop(el, rect.Top);
                Keep(el);
                break;
            }
            case "box" or "highlight":
            {
                var el = new Rectangle
                {
                    Width = Math.Max(rect.Width, 8), Height = Math.Max(rect.Height, 8), RadiusX = 6, RadiusY = 6,
                    Stroke = stroke, StrokeThickness = a.Type == "box" ? 4 : 2,
                    Fill = a.Type == "highlight" ? WithAlpha(stroke, 70) : null,
                };
                Canvas.SetLeft(el, rect.Left);
                Canvas.SetTop(el, rect.Top);
                Keep(el);
                break;
            }
            case "arrow" when a.To is { } to:
            {
                var from = rect.TopLeft;
                var tip = ToLocal(to.X, to.Y);
                var v = tip - from;
                if (v.Length < 1) break;
                v.Normalize();
                var n = new Vector(-v.Y, v.X);
                var basePoint = tip - v * 20;
                Keep(new Line { X1 = from.X, Y1 = from.Y, X2 = basePoint.X, Y2 = basePoint.Y, Stroke = stroke, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round });
                Keep(new Polygon { Points = [tip, basePoint + n * 10, basePoint - n * 10], Fill = stroke });
                labelAt = new Point(from.X + 8, from.Y - 34);
                break;
            }
            case "label":
                labelAt = rect.TopLeft;
                break;
        }

        if (!string.IsNullOrWhiteSpace(a.Text))
        {
            var label = new Border
            {
                Background = Brush("#F01F1E1D"), BorderBrush = stroke, BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 6, 11, 7), MaxWidth = 420,
                Child = new TextBlock { Text = a.Text, Foreground = Brush("#F5F4EF"), FontSize = 16, TextWrapping = TextWrapping.Wrap },
            };
            // Keep the label on screen.
            label.Measure(new Size(420, 400));
            if (labelAbove && rect.Top - label.DesiredSize.Height - 8 >= 8)
                labelAt = new Point(rect.Left, rect.Top - label.DesiredSize.Height - 8);
            double x =Math.Clamp(labelAt.X, 8, Math.Max(8, ActualWidth - label.DesiredSize.Width - 8));
            double y = Math.Clamp(labelAt.Y, 8, Math.Max(8, ActualHeight - label.DesiredSize.Height - 8));
            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, y);
            Keep(label);
        }

        _markTimer.Start();
        UpdateVisibility();
    }

    private void ExpireMarks()
    {
        var now = DateTime.UtcNow;
        foreach (var (el, _) in _marks.Where(m => m.Until <= now).ToList()) Marks.Children.Remove(el);
        _marks.RemoveAll(m => m.Until <= now);
        if (_marks.Count == 0) { _markTimer.Stop(); UpdateVisibility(); }
    }

    private static string ColorHex(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "red" => "#E0645C",
        "green" => "#7BB662",
        "blue" => "#6BA6E0",
        "yellow" => "#E5B94E",
        var s when s.StartsWith('#') && s.Length is 7 or 9 => s,
        _ => "#D97757",
    };

    private static SolidColorBrush Brush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch (FormatException) { return new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57)); }
    }

    private static SolidColorBrush WithAlpha(SolidColorBrush b, byte alpha) =>
        new(Color.FromArgb(alpha, b.Color.R, b.Color.G, b.Color.B));
}
