using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Claudive.App;

/// <summary>The app's dark look, for windows that have a normal Windows frame.</summary>
public static class Theme
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource("Theme." + key);

    /// <summary>The form controls (text boxes, check boxes, drop-downs, buttons) in the app's colors.</summary>
    public static ResourceDictionary Forms() =>
        new() { Source = new Uri("/Claudive;component/ThemeForms.xaml", UriKind.Relative) };

    /// <summary>Dark window body and a dark title bar, for a window with a normal frame.</summary>
    public static void Apply(Window w)
    {
        w.Resources.MergedDictionaries.Add(Forms());
        w.Background = Brush("Window");
        w.Foreground = Brush("Ink");
        w.FontFamily = (FontFamily)Application.Current.FindResource("Theme.Font");
        w.SourceInitialized += (_, _) => DarkFrame(new WindowInteropHelper(w).Handle);
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    /// <summary>Asks Windows for a dark title bar in the app's colors. Older Windows versions ignore the colors.</summary>
    public static void DarkFrame(nint hwnd)
    {
        if (hwnd == 0) return;
        int on = 1, caption = 0x001D1E1F, border = 0x003A3B3D, text = 0x00EFF4F5; // COLORREF is 0x00BBGGRR
        try
        {
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, 4);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, 4);
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, 4);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}

/// <summary>A message in the app's colors, in place of the plain Windows message box.</summary>
public sealed class ThemedMessage : Window
{
    private ThemedMessage(string text, string title, bool warning)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Icon = AppIcon.ImageSource;
        Theme.Apply(this);

        var ok = new Button { Content = "OK", MinWidth = 96, IsDefault = true, IsCancel = true, Style = (Style)Resources["Theme.Primary"] };
        ok.Click += (_, _) => Close();
        var row = new Grid { Margin = new Thickness(22, 20, 22, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock
        {
            Text = warning ? "\uE7BA" : "\uE946",
            FontFamily = (FontFamily)Application.Current.FindResource("Theme.Icons"),
            FontSize = 20, Foreground = Theme.Brush("Accent"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
        });
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20 };
        Grid.SetColumn(message, 1);
        row.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(22, 18, 22, 18) };
        buttons.Children.Add(ok);
        var body = new StackPanel();
        body.Children.Add(row);
        body.Children.Add(buttons);
        Content = body;
    }

    public static void Show(Window? owner, string text, string title, bool warning = false)
    {
        var w = new ThemedMessage(text, title, warning);
        if (owner is { IsVisible: true }) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; w.Topmost = true; }
        w.ShowDialog();
    }
}
