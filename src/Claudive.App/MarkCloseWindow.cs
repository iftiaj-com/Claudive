using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Claudive.Core;

namespace Claudive.App;

/// <summary>
/// The small × next to one of Claude's drawings. A window of its own, because the overlay lets
/// every click through. It never takes the keyboard. Claudive never clicks its own windows.
/// </summary>
public sealed class MarkCloseWindow : Window
{
    private readonly bool _hideFromCapture;
    private nint _hwnd;
    public event Action? Clicked;

    public MarkCloseWindow(bool hideFromCapture)
    {
        _hideFromCapture = hideFromCapture;
        Title = "Remove drawing";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Width = 26;
        Height = 26;
        var button = new Button
        {
            Width = 24, Height = 24, Focusable = false, Cursor = Cursors.Hand, ToolTip = "Remove this drawing (or say \u201Cclear the drawings\u201D)",
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF4, 0xEF)) },
            Template = Round(),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "Remove drawing");
        button.Click += (_, _) => Clicked?.Invoke();
        Button = button;
        Content = button;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
            if (_hideFromCapture) Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    internal Button Button { get; }

    /// <summary>Shows it with its top-left corner at a point in real pixels.</summary>
    public void ShowAt(int x, int y)
    {
        Show();
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        Screen = new System.Drawing.Point(x, y);
    }

    /// <summary>Where it was put, in real pixels.</summary>
    internal System.Drawing.Point Screen { get; private set; }

    private static ControlTemplate Round()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        bd.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0xF0, 0x1F, 0x1E, 0x1D)));
        bd.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57)));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57)), "bd"));
        t.Triggers.Add(hover);
        return t;
    }
}
