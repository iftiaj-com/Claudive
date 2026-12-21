using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using KeyBinding = Claudive.Core.Input.KeyBinding;

namespace Claudive.App;

/// <summary>
/// An on-screen keyboard for picking a shortcut. Click keys to select them (they are held together);
/// pressing a real key selects it too. Left and right Shift, Ctrl, Alt and Win are separate keys.
/// </summary>
public sealed class KeyboardPicker : Window
{
    private const double U = 40, Gap = 4;
    private readonly List<ushort> _picked = [];
    private readonly Dictionary<ushort, Border> _keys = [];
    private readonly WrapPanel _preview = new() { VerticalAlignment = VerticalAlignment.Center, MinHeight = 28 };
    private readonly TextBlock _problem = new() { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x9A, 0x86)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _use, _add;

    public IReadOnlyList<ushort> Keys => _picked;
    public bool AddAsOr { get; private set; }

    // x position (in key units), width, label, virtual-key code. One list per row.
    private static readonly (double X, double W, string Label, ushort Vk)[][] Rows =
    [
        [(0, 1, "Esc", 0x1B), (2, 1, "F1", 0x70), (3, 1, "F2", 0x71), (4, 1, "F3", 0x72), (5, 1, "F4", 0x73), (6.5, 1, "F5", 0x74), (7.5, 1, "F6", 0x75), (8.5, 1, "F7", 0x76), (9.5, 1, "F8", 0x77),
         (11, 1, "F9", 0x78), (12, 1, "F10", 0x79), (13, 1, "F11", 0x7A), (14, 1, "F12", 0x7B), (15.4, 1, "PrtSc", 0x2C), (16.4, 1, "ScrLk", 0x91), (17.4, 1, "Pause", 0x13)],
        [(0, 1, "`", 0xC0), (1, 1, "1", 0x31), (2, 1, "2", 0x32), (3, 1, "3", 0x33), (4, 1, "4", 0x34), (5, 1, "5", 0x35), (6, 1, "6", 0x36), (7, 1, "7", 0x37), (8, 1, "8", 0x38), (9, 1, "9", 0x39), (10, 1, "0", 0x30),
         (11, 1, "-", 0xBD), (12, 1, "=", 0xBB), (13, 2, "Backspace", 0x08), (15.4, 1, "Ins", 0x2D), (16.4, 1, "Home", 0x24), (17.4, 1, "PgUp", 0x21)],
        [(0, 1.5, "Tab", 0x09), (1.5, 1, "Q", 0x51), (2.5, 1, "W", 0x57), (3.5, 1, "E", 0x45), (4.5, 1, "R", 0x52), (5.5, 1, "T", 0x54), (6.5, 1, "Y", 0x59), (7.5, 1, "U", 0x55), (8.5, 1, "I", 0x49), (9.5, 1, "O", 0x4F), (10.5, 1, "P", 0x50),
         (11.5, 1, "[", 0xDB), (12.5, 1, "]", 0xDD), (13.5, 1.5, "\\", 0xDC), (15.4, 1, "Del", 0x2E), (16.4, 1, "End", 0x23), (17.4, 1, "PgDn", 0x22)],
        [(0, 1.75, "Caps", 0x14), (1.75, 1, "A", 0x41), (2.75, 1, "S", 0x53), (3.75, 1, "D", 0x44), (4.75, 1, "F", 0x46), (5.75, 1, "G", 0x47), (6.75, 1, "H", 0x48), (7.75, 1, "J", 0x4A), (8.75, 1, "K", 0x4B), (9.75, 1, "L", 0x4C),
         (10.75, 1, ";", 0xBA), (11.75, 1, "'", 0xDE), (12.75, 2.25, "Enter", 0x0D)],
        [(0, 2.25, "Left Shift", KeyBinding.LShift), (2.25, 1, "Z", 0x5A), (3.25, 1, "X", 0x58), (4.25, 1, "C", 0x43), (5.25, 1, "V", 0x56), (6.25, 1, "B", 0x42), (7.25, 1, "N", 0x4E), (8.25, 1, "M", 0x4D),
         (9.25, 1, ",", 0xBC), (10.25, 1, ".", 0xBE), (11.25, 1, "/", 0xBF), (12.25, 2.75, "Right Shift", KeyBinding.RShift), (16.4, 1, "\u2191", 0x26)],
        [(0, 1.5, "Left Ctrl", KeyBinding.LCtrl), (1.5, 1.25, "Win", KeyBinding.LWin), (2.75, 1.5, "Left Alt", KeyBinding.LAlt), (4.25, 5.5, "Space", 0x20), (9.75, 1.5, "Right Alt", KeyBinding.RAlt),
         (11.25, 1.25, "Right Win", KeyBinding.RWin), (12.5, 1, "Menu", 0x5D), (13.5, 1.5, "Right Ctrl", KeyBinding.RCtrl), (15.4, 1, "\u2190", 0x25), (16.4, 1, "\u2193", 0x28), (17.4, 1, "\u2192", 0x27)],
    ];

    public KeyboardPicker(string title, bool canAdd)
    {
        Title = "Pick keys: " + title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Theme.Apply(this);

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock { Text = "Click the keys to use together. Click a key again to drop it.", FontSize = 13 });
        root.Children.Add(new TextBlock { Text = "You can also press keys on your keyboard. Up to four keys.", FontSize = 12, Foreground = Theme.Brush("Muted"), Margin = new Thickness(0, 2, 0, 14) });

        var board = new Canvas { Width = 18.4 * (U + Gap), Height = Rows.Length * (U + Gap) + 10 };
        for (int r = 0; r < Rows.Length; r++)
        {
            double y = r * (U + Gap) + (r > 0 ? 10 : 0); // a little space under the function row
            foreach (var (x, w, label, vk) in Rows[r])
            {
                var key = KeyCap(label, vk, w * U + (w - 1) * Gap);
                Canvas.SetLeft(key, x * (U + Gap));
                Canvas.SetTop(key, y);
                board.Children.Add(key);
            }
        }
        var boardHost = new Border { Background = Theme.Brush("Raised"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Child = board };
        root.Children.Add(boardHost);

        var previewRow = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        previewRow.Children.Add(new TextBlock { Text = "Shortcut:", Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        previewRow.Children.Add(_preview);
        root.Children.Add(previewRow);
        root.Children.Add(_problem);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var clear = new Button { Content = "Clear", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        clear.Click += (_, _) => { _picked.Clear(); Refresh(); };
        var cancel = new Button { Content = "Cancel", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        _add = new Button { Content = "Add as \u201Cor\u201D", MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed, ToolTip = "Keep the current shortcut and add these keys as another choice" };
        _add.Click += (_, _) => { AddAsOr = true; DialogResult = true; };
        _use = new Button { Content = "Use these keys", MinWidth = 120, Style = (Style)Resources["Theme.Primary"], IsDefault = true };
        _use.Click += (_, _) => { AddAsOr = false; DialogResult = true; };
        buttons.Children.Add(clear);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_add);
        buttons.Children.Add(_use);
        root.Children.Add(buttons);
        Content = root;

        PreviewKeyDown += OnRealKey;
        Loaded += (_, _) => InputHooks.Recording = true;
        Closed += (_, _) => InputHooks.Recording = false;
        Refresh();
    }

    private Border KeyCap(string label, ushort vk, double width)
    {
        var text = new TextBlock { Text = label, FontSize = label.Length > 5 ? 10.5 : 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var key = new Border
        {
            Width = width, Height = U, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1, 1, 1, 3), Child = text, ToolTip = KeyBinding.KeyName(vk),
        };
        System.Windows.Automation.AutomationProperties.SetName(key, KeyBinding.KeyName(vk));
        key.MouseLeftButtonUp += (_, _) => Toggle(vk);
        key.MouseEnter += (_, _) => { if (!_picked.Contains(vk)) key.Background = new SolidColorBrush(Color.FromRgb(0x44, 0x42, 0x3E)); };
        key.MouseLeave += (_, _) => Paint(vk);
        _keys[vk] = key;
        Paint(vk);
        return key;
    }

    private void Paint(ushort vk)
    {
        if (!_keys.TryGetValue(vk, out var key)) return;
        bool on = _picked.Contains(vk);
        key.Background = on ? Theme.Brush("Accent") : new SolidColorBrush(Color.FromRgb(0x36, 0x34, 0x31));
        key.BorderBrush = on ? new SolidColorBrush(Color.FromRgb(0xA8, 0x55, 0x3A)) : new SolidColorBrush(Color.FromRgb(0x1A, 0x19, 0x17));
        ((TextBlock)key.Child).Foreground = on ? Brushes.White : Theme.Brush("Ink");
    }

    internal void Toggle(ushort vk)
    {
        if (!_picked.Remove(vk))
        {
            if (_picked.Count >= KeyBinding.MaxKeys) return;
            _picked.Add(vk);
        }
        Refresh();
    }

    private void OnRealKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && _picked.Count == 0) return; // lets Esc close the window
        if (key == Key.Enter && _picked.Count > 0 && !_keys.ContainsKey(0x0D)) return;
        ushort vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0 || !_keys.ContainsKey(vk) || e.IsRepeat) { e.Handled = true; return; }
        Toggle(vk);
        e.Handled = true;
    }

    private void Refresh()
    {
        foreach (var vk in _keys.Keys) Paint(vk);
        _preview.Children.Clear();
        var tidy = _picked.Count == 0 ? [] : new KeyBinding([_picked]).Options[0];
        if (tidy.Count == 0) _preview.Children.Add(new TextBlock { Text = "No keys yet", Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center });
        for (int i = 0; i < tidy.Count; i++)
        {
            if (i > 0) _preview.Children.Add(new TextBlock { Text = "+", Foreground = Theme.Brush("Muted"), Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            _preview.Children.Add(KeyBindingBox.Cap(tidy[i]));
        }
        string? problem = _picked.Count == 0 ? null : KeyBinding.Problem(_picked);
        _problem.Text = problem ?? "";
        _problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        bool ok = _picked.Count > 0 && problem == null;
        _use.IsEnabled = ok;
        _add.IsEnabled = ok;
    }
}
