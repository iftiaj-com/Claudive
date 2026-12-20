using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using KeyBinding = Claudive.Core.Input.KeyBinding;

namespace Claudive.App;

/// <summary>
/// Shows a shortcut as key caps ("Left Shift" or "Right Shift", "Ctrl + Alt + Space") and lets the
/// user change it: click the box and press the keys, add another choice with "+ Or", or pick keys
/// on the on-screen keyboard. Keys held together make one choice (AND); any choice will do (OR).
/// </summary>
public sealed class KeyBindingBox : StackPanel
{
    private readonly List<List<ushort>> _options;
    private readonly Border _box;
    private readonly WrapPanel _caps = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed, Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x9A, 0x86)) };
    private readonly Button _or, _reset;
    private readonly string _default;
    private readonly string _title;

    // recording
    private bool _recording, _adding;
    private readonly HashSet<ushort> _down = [];
    private readonly List<ushort> _pressed = [];

    public KeyBindingBox(string title, string value, string defaultValue)
    {
        _title = title;
        _default = defaultValue;
        _options = KeyBinding.TryParse(value, out var b) ? b.Options.Select(o => o.ToList()).ToList() : [];
        MaxWidth = 560;
        HorizontalAlignment = HorizontalAlignment.Left;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _box = new Border
        {
            Background = Theme.Brush("Field"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5, 8, 5), MinHeight = 38,
            Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = null, Child = _caps,
            ToolTip = "Click, then press the key or keys",
        };
        System.Windows.Automation.AutomationProperties.SetName(_box, title);
        _box.MouseLeftButtonUp += (_, _) => StartRecording(adding: false);
        _box.KeyDown += (_, e) => { if (!_recording && e.Key is Key.Enter or Key.Space) { StartRecording(false); e.Handled = true; } };
        _box.PreviewKeyDown += OnKeyDown;
        _box.PreviewKeyUp += OnKeyUp;
        _box.LostKeyboardFocus += (_, _) => StopRecording();
        _box.MouseEnter += (_, _) => { if (!_recording) _box.BorderBrush = Theme.Brush("Muted"); };
        _box.MouseLeave += (_, _) => { if (!_recording) _box.BorderBrush = Theme.Brush("Line"); };
        row.Children.Add(_box);

        _or = SmallButton("+ Or", "Add another key or keys that do the same", () => StartRecording(adding: true));
        _or.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(_or, 1);
        row.Children.Add(_or);

        var keyboard = SmallButton("\uE765", "Pick keys on the on-screen keyboard", OpenKeyboard);
        keyboard.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        keyboard.FontSize = 16;
        keyboard.Margin = new Thickness(6, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(keyboard, "On-screen keyboard");
        Grid.SetColumn(keyboard, 2);
        row.Children.Add(keyboard);

        _reset = SmallButton("\uE777", $"Reset to the default ({defaultValue})", ResetToDefault);
        _reset.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _reset.FontSize = 15;
        _reset.Margin = new Thickness(6, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(_reset, "Reset to default");
        Grid.SetColumn(_reset, 3);
        row.Children.Add(_reset);

        Children.Add(row);
        Children.Add(_error);
        Show();
    }

    /// <summary>The shortcut as text for settings, or a FormatException when it can't be used.</summary>
    public string Value
    {
        get
        {
            var b = new KeyBinding(_options);
            string? problem = b.Problem();
            if (problem != null) throw new FormatException($"{_title}: {problem}");
            return b.ToString();
        }
    }

    internal IReadOnlyList<IReadOnlyList<ushort>> Options => _options;
    internal bool IsRecording => _recording;

    private static Button SmallButton(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, MinWidth = 38, Height = 38, Padding = new Thickness(10, 0, 10, 0) };
        b.Click += (_, _) => click();
        b.IsEnabledChanged += (_, _) => b.Opacity = b.IsEnabled ? 1 : 0.4;
        return b;
    }

    // ------------------------------------------------------------ drawing

    private void Show()
    {
        _caps.Children.Clear();
        if (_recording)
        {
            foreach (var k in _pressed) AddCap(k, plus: _caps.Children.Count > 0);
            if (_pressed.Count == 0)
                _caps.Children.Add(Words(_adding ? "Press the other key or keys…" : "Press the key or keys…", Theme.Brush("Ink")));
            _caps.Children.Add(Words("   Esc cancels", Theme.Brush("Muted"), 11.5));
            return;
        }
        if (_options.Count == 0) { _caps.Children.Add(Words("Not set. Click to choose.", Theme.Brush("Muted"))); return; }
        for (int i = 0; i < _options.Count; i++)
        {
            int at = i;
            if (i > 0) _caps.Children.Add(Joiner(isOr: true, () => MergeAt(at)));
            var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            for (int j = 0; j < _options[i].Count; j++)
            {
                int cut = j;
                if (j > 0) group.Children.Add(Joiner(isOr: false, () => SplitAt(at, cut)));
                group.Children.Add(Cap(_options[i][j]));
            }
            if (_options.Count > 1) group.Children.Add(RemoveButton(i));
            _caps.Children.Add(group);
        }
        _or.IsEnabled = _options.Count < KeyBinding.MaxOptions;
        _reset.IsEnabled = new KeyBinding(_options).ToString() != _default;
    }

    private void AddCap(ushort vk, bool plus)
    {
        if (plus) _caps.Children.Add(Words("+", Theme.Brush("Muted"), 13, new Thickness(4, 0, 4, 0)));
        _caps.Children.Add(Cap(vk));
    }

    internal static Border Cap(ushort vk) => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x38, 0x34)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x1A, 0x19, 0x17)),
        BorderThickness = new Thickness(0, 0, 0, 2),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 2, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = KeyBinding.KeyName(vk), FontSize = 12.5, FontWeight = FontWeights.SemiBold },
    };

    /// <summary>
    /// The word between keys: "and" (held together) or "or" (either one). Clicking it swaps the two,
    /// so "Left Shift and Right Shift" becomes "Left Shift or Right Shift".
    /// </summary>
    private Border Joiner(bool isOr, Action swap)
    {
        Brush rest = isOr ? Theme.Brush("AccentSoft") : new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        var pill = new Border
        {
            Background = rest, CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0, 7, 1),
            Margin = new Thickness(isOr ? 7 : 4, 0, isOr ? 7 : 4, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            ToolTip = isOr ? "Either one works. Click to make it \u201Cand\u201D (held together)." : "Held together. Click to make it \u201Cor\u201D (either one).",
            Child = new TextBlock { Text = isOr ? "or" : "and", FontSize = 11.5, Foreground = Theme.Brush(isOr ? "Ink" : "Muted") },
        };
        System.Windows.Automation.AutomationProperties.SetName(pill, isOr ? "or, click to change to and" : "and, click to change to or");
        pill.MouseEnter += (_, _) => pill.BorderBrush = Theme.Brush("Accent");
        pill.MouseLeave += (_, _) => pill.BorderBrush = Brushes.Transparent;
        pill.MouseLeftButtonDown += (_, e) => e.Handled = true;
        pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_recording) swap(); };
        return pill;
    }

    /// <summary>"or" becomes "and": choice <paramref name="index"/> joins the one before it.</summary>
    internal void MergeAt(int index)
    {
        if (index <= 0 || index >= _options.Count) return;
        var joined = _options[index - 1].Concat(_options[index]).Distinct().ToList();
        string? problem = KeyBinding.Problem(joined);
        if (problem != null) { SetError("Can't hold these together. " + problem); return; }
        _options[index - 1] = new KeyBinding([joined]).Options[0].ToList();
        _options.RemoveAt(index);
        SetError(null);
        Show();
    }

    /// <summary>"and" becomes "or": choice <paramref name="index"/> splits before key <paramref name="cut"/>.</summary>
    internal void SplitAt(int index, int cut)
    {
        if (index < 0 || index >= _options.Count || cut <= 0 || cut >= _options[index].Count) return;
        if (_options.Count >= KeyBinding.MaxOptions) { SetError($"Use at most {KeyBinding.MaxOptions} choices."); return; }
        var first = _options[index].Take(cut).ToList();
        var second = _options[index].Skip(cut).ToList();
        string? problem = KeyBinding.Problem(first) ?? KeyBinding.Problem(second);
        if (problem != null) { SetError("Can't split these. " + problem); return; }
        _options[index] = first;
        _options.Insert(index + 1, second);
        SetError(null);
        Show();
    }

    internal void ResetToDefault()
    {
        StopRecording();
        _options.Clear();
        if (KeyBinding.TryParse(_default, out var b)) _options.AddRange(b.Options.Select(o => o.ToList()));
        SetError(null);
        Show();
    }

    private static TextBlock Words(string text, Brush brush, double size = 13, Thickness? margin = null) =>
        new() { Text = text, Foreground = brush, FontSize = size, VerticalAlignment = VerticalAlignment.Center, Margin = margin ?? new Thickness(0) };

    private Button RemoveButton(int index)
    {
        // A small, flat × (the usual button look is too heavy next to a key cap).
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var glyph = new FrameworkElementFactory(typeof(ContentPresenter));
        glyph.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.AppendChild(glyph);
        var x = new Button
        {
            Content = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8.5,
            Width = 18, Height = 18, Margin = new Thickness(5, 0, 2, 0), Foreground = Theme.Brush("Muted"), Background = Brushes.Transparent,
            ToolTip = "Remove this choice", VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = face },
        };
        x.MouseEnter += (_, _) => { x.Background = Theme.Brush("Hover"); x.Foreground = Theme.Brush("Ink"); };
        x.MouseLeave += (_, _) => { x.Background = Brushes.Transparent; x.Foreground = Theme.Brush("Muted"); };
        System.Windows.Automation.AutomationProperties.SetName(x, "Remove " + KeyBinding.Describe(_options[index]));
        x.Click += (_, e) => { _options.RemoveAt(index); SetError(null); Show(); e.Handled = true; };
        return x;
    }

    private void SetError(string? text)
    {
        _error.Text = text ?? "";
        _error.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------ recording

    internal void StartRecording(bool adding)
    {
        if (adding && _options.Count >= KeyBinding.MaxOptions) return;
        _recording = true;
        _adding = adding;
        _down.Clear();
        _pressed.Clear();
        InputHooks.Recording = true; // the shortcuts in use don't fire, or hide keys, while we listen
        _box.BorderBrush = Theme.Brush("Accent");
        _box.Background = Theme.Brush("AccentSoft");
        SetError(null);
        Show();
        _box.Focus();
        Keyboard.Focus(_box);
    }

    internal void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        InputHooks.Recording = false;
        _box.BorderBrush = Theme.Brush("Line");
        _box.Background = Theme.Brush("Field");
        Show();
    }

    private static ushort Vk(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        return (ushort)KeyInterop.VirtualKeyFromKey(key);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        ushort vk = Vk(e);
        if (vk == 0) return;
        if (vk == 0x1B && _pressed.Count == 0) { StopRecording(); return; } // Esc alone cancels
        if (_down.Add(vk) && !_pressed.Contains(vk) && _pressed.Count < KeyBinding.MaxKeys) _pressed.Add(vk);
        Show();
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        _down.Remove(Vk(e));
        if (_down.Count > 0 || _pressed.Count == 0) return;
        Commit(_pressed.ToList(), _adding);
    }

    /// <summary>Takes one choice (keys held together) as the whole shortcut, or as one more "or".</summary>
    internal void Commit(List<ushort> option, bool adding)
    {
        StopRecording();
        string? problem = KeyBinding.Problem(option);
        if (problem != null) { SetError(problem); return; }
        var tidy = new KeyBinding([option]).Options[0].ToList();
        if (!adding) _options.Clear();
        if (!_options.Any(o => o.SequenceEqual(tidy))) _options.Add(tidy);
        SetError(null);
        Show();
    }

    private void OpenKeyboard()
    {
        StopRecording();
        var pick = new KeyboardPicker(_title, canAdd: _options.Count is > 0 and < KeyBinding.MaxOptions) { Owner = Window.GetWindow(this) };
        if (pick.ShowDialog() == true && pick.Keys.Count > 0) Commit(pick.Keys.ToList(), pick.AddAsOr);
    }
}
