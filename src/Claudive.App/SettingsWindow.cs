using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Claudive.Core;
using Claudive.Core.Input;

namespace Claudive.App;

/// <summary>
/// Settings, in sections down the left side. Each section is a few cards of rows: a name and a
/// short note on the left, its control on the right. Nothing changes until Save is pressed.
/// Everything here is also in settings.json.
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly AppSettings _s;
    private readonly List<Action> _apply = [];
    private readonly StackPanel _nav = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock _pageTitle = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(32, 26, 32, 14) };
    private readonly Dictionary<string, (RadioButton Nav, StackPanel Page)> _pages = [];
    private StackPanel _page = null!;
    private StackPanel _card = null!;

    private static readonly Brush CardBrush = Frozen(Color.FromRgb(0x27, 0x26, 0x23));
    private static readonly Brush CardEdge = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush RowLine = Frozen(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SideBrush = Frozen(Color.FromRgb(0x1A, 0x19, 0x18));

    public SettingsWindow(AppSettings settings, string speechEngine)
    {
        _s = settings;
        Title = "Claudive settings";
        Width = 860;
        Height = 640;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        Icon = AppIcon.ImageSource;
        FontSize = 13;
        Theme.Apply(this);
        UseLayoutRounding = true;

        BuildVoice(speechEngine);
        BuildClaude();
        BuildToasts();
        BuildSafety();
        BuildPersonalization();
        BuildLook();

        // ---- side: the sections, and the data folder at the foot
        var side = new DockPanel { Background = SideBrush, Width = 220 };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 22, 18, 18) };
        brand.Children.Add(new Image { Source = AppIcon.ImageSource, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new TextBlock { Text = "Settings", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(brand, Dock.Top);
        side.Children.Add(brand);
        var folder = new Button { Margin = new Thickness(10, 0, 10, 14), Content = NavLabel("\uE838", "Open data folder") };
        folder.Template = NavButtonTemplate();
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true });
        DockPanel.SetDock(folder, Dock.Bottom);
        side.Children.Add(folder);
        _nav.Margin = new Thickness(10, 0, 10, 0);
        side.Children.Add(_nav);

        // ---- main: the title, the section, and Save / Cancel
        var cancel = new Button { Content = "Cancel", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var save = new Button { Content = "Save", MinWidth = 96, IsDefault = true, Style = (Style)Resources["Theme.Primary"] };
        save.Click += (_, _) => Save();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(32, 12, 32, 14) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        var footer = new Border { BorderBrush = CardEdge, BorderThickness = new Thickness(0, 1, 0, 0), Child = buttons };

        var main = new DockPanel();
        DockPanel.SetDock(_pageTitle, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        main.Children.Add(_pageTitle);
        main.Children.Add(footer);
        main.Children.Add(_scroll);

        var root = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        root.Children.Add(side);
        root.Children.Add(main);
        Content = root;

        ShowPage(PageNames[0]);
    }

    /// <summary>The sections, in order (for the self-test's pictures).</summary>
    internal List<string> PageNames => [.. _pages.Keys];

    internal void ShowPage(string name)
    {
        var (nav, page) = _pages[name];
        nav.IsChecked = true;
        _pageTitle.Text = name;
        _scroll.Content = page;
        _scroll.ScrollToTop();
    }

    // ================================================================= sections

    private void BuildVoice(string speechEngine)
    {
        Page("Voice", "\uE720");
        Group("Input");
        Microphone();
        TextRow("Wake phrases", "Start a request with one of these. Separate them with commas.", string.Join(", ", _s.WakePhrases),
            v => _s.WakePhrases = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), wide: true);
        TextRow("Push-to-talk key", "Hold it while you speak. Other apps don't see this key while push-to-talk is on.", _s.PushToTalkKey,
            v => { KeyParser.ParseKey(v); _s.PushToTalkKey = v; }, width: 150);
        TextRow("Hotkey to open or stop", "For example Ctrl+Alt+Space.", _s.Hotkey, v => { KeyParser.ParseChord(v); _s.Hotkey = v; }, width: 150);

        Group("Speech");
        Switch("Read replies aloud", "Claude's replies are spoken with the Windows voice.", _s.SpeakReplies, v => _s.SpeakReplies = v);
        Switch("Show words while I speak", "Live text in the bar. Needs a local speech model.", _s.LiveText, v => _s.LiveText = v);
        TextRow("Speech model folder", $"In use now: {speechEngine}. Leave it empty to use the models folder in the data folder.",
            _s.SpeechModelDir ?? "", v => _s.SpeechModelDir = v.Length == 0 ? null : v, wide: true);
    }

    private void BuildClaude()
    {
        Page("Claude", "\uE8BD");
        Group("Model");
        TextRow("Model", "Any name the claude program accepts, such as claude-sonnet-5-5 or claude-opus-5-5.", _s.Model, v =>
        {
            if (v.Trim().Length == 0) throw new FormatException("Give a model name.");
            _s.Model = v.Trim();
        }, width: 220);
        Choice("Effort", "Low answers fastest and uses the least of your plan.", [.. AppSettings.Efforts],
            Math.Max(0, Array.IndexOf(AppSettings.Efforts.ToArray(), _s.Effort)), i => _s.Effort = AppSettings.Efforts.ElementAt(i), 150);
        NumberRow("New conversation after", "Seconds of quiet before the next request starts fresh.", _s.FollowUpSeconds, v => _s.FollowUpSeconds = v, "s");

        Group("Speed");
        Switch("Send a screenshot with each request", "Saves Claude a step at the start of each task.", _s.AttachScreenToCommand, v => _s.AttachScreenToCommand = v);
        Switch("Open apps at once", "A plain \"open Notepad\" is done right away, with no Claude step.", _s.QuickOpen, v => _s.QuickOpen = v);
        Segments("Screenshot size", "What Claude sees of your screen. Large shows small text better.",
            AppSettings.ScreenshotSizes.Select(z => (z.Name, (string?)z.Note)).ToList(), AppSettings.ScreenshotSizeIndex(_s.ScreenshotMaxEdge),
            i => _s.ScreenshotMaxEdge = AppSettings.ScreenshotSizes[i].Edge);
        NumberRow("Cursor glide time", "How long the pointer takes to move. 0 jumps at once.", _s.CursorMoveMs, v => _s.CursorMoveMs = v, "ms");

        Group("Teach mode");
        Switch("Follow along", "Watch my progress and give the next step when this one is mostly done.", _s.TeachFollowAlong, v => _s.TeachFollowAlong = v);
    }

    private void BuildToasts()
    {
        Page("Toasts", "\uEA8F");
        Group(null);
        Switch("Show toasts", "Claude's short replies appear near the bottom of the screen. They're always kept in the bar too.", _s.ShowToasts, v => _s.ShowToasts = v);

        Group("How long a toast stays");
        var modes = new (string Key, string Name, string Note, double Value, double Default, bool UntilNext, Action<double> Set)[]
        {
            ("do", "Do", "Claude works for you. Toasts are short, like “Opened WhatsApp.”", _s.ToastDo, 1, false, v => _s.ToastDo = v),
            ("teach", "Teach", "Claude shows you each step. Give yourself time to read it.", _s.ToastTeach, 5, true, v => _s.ToastTeach = v),
            ("ask", "Ask", "Claude answers questions about your screen.", _s.ToastAsk, 3, true, v => _s.ToastAsk = v),
        };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var tabBar = new Border { Background = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left, Child = tabs };
        var body = new Grid();
        foreach (var m in modes)
        {
            var tab = new RadioButton { Content = m.Name, GroupName = "toastmode", Style = (Style)Resources["Theme.Segment"] };
            tabs.Children.Add(tab);

            double[] steps = [0.5, 1, 1.5, 2, 2.5, 3, 3.5, 4, 4.5, 5];
            var options = steps.Select(x => (Value: x, Label: Secs(x) + (x == m.Default ? "  (default)" : ""))).ToList();
            if (m.UntilNext) options.Add((AppSettings.UntilNextToast, "Until the next toast"));
            var box = new ComboBox { Width = 210, VerticalAlignment = VerticalAlignment.Center };
            foreach (var o in options) box.Items.Add(o.Label);
            box.SelectedIndex = Math.Max(0, options.FindIndex(o => o.Value == m.Value));
            _apply.Add(() => m.Set(options[Math.Max(0, box.SelectedIndex)].Value));

            var panel = new Grid { Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
            words.Children.Add(new TextBlock { Text = $"In {m.Name} mode", FontSize = 13.5 });
            words.Children.Add(Note(m.Note));
            panel.Children.Add(words);
            Grid.SetColumn(box, 1);
            panel.Children.Add(box);
            body.Children.Add(panel);

            tab.Checked += (_, _) => { foreach (UIElement p in body.Children) p.Visibility = p == panel ? Visibility.Visible : Visibility.Collapsed; };
            if (m.Key == (_s.WorkMode is "teach" or "ask" ? _s.WorkMode : "do")) tab.IsChecked = true;
        }
        var stack = new StackPanel();
        stack.Children.Add(tabBar);
        stack.Children.Add(body);
        AddRow(stack);
        _page.Children.Add(Note("A toast stays while the mouse rests on it. Close one early with its × button, or say “close the message”.", new Thickness(4, 10, 0, 0)));
    }

    private void BuildSafety()
    {
        Page("Safety", "\uE72E");
        Group("Asking first");
        Switch("Ask before risky steps", "Send, delete, buy and install wait for your yes.", _s.ConfirmRiskyActions, v => _s.ConfirmRiskyActions = v);
        NumberRow("Time to answer", "No answer in this time counts as no.", _s.ConfirmTimeoutSeconds, v => _s.ConfirmTimeoutSeconds = v, "s");
        Switch("Pause when I use the mouse or keyboard", "Claude stops acting the moment you take over.", _s.PauseOnUserInput, v => _s.PauseOnUserInput = v);

        Group("Privacy and limits");
        TextRow("Blocked apps", "Painted over in screenshots and never clicked or typed into. Separate them with commas.", string.Join(", ", _s.BlockedApps),
            v => _s.BlockedApps = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), wide: true);
        Switch("Hide Claudive from screenshots", "Claudive's own windows don't show in captures or screen sharing.", _s.HideFromCapture, v => _s.HideFromCapture = v);
        NumberRow("Daily token budget", "Claudive pauses when today's use reaches this. 0 for no limit.", (int)Math.Min(int.MaxValue, _s.DailyTokenBudget), v => _s.DailyTokenBudget = v, "tokens");
    }

    private void BuildPersonalization()
    {
        Page("Personalization", "\uE77B");
        Group("Orb");
        var tiles = new List<(RadioButton Tile, Image Pic, Avatar Who)>();
        string style = _s.AvatarStyle;
        int turn = _s.AvatarTurn;
        Slider facing = null!;
        void Redraw() { foreach (var t in tiles) t.Pic.Source = Avatars.Image(t.Who.Id, style, turn); }
        Segments("Style", "How avatars are drawn.", [("2D", null), ("3D", null)], style == "3d" ? 1 : 0, i => _s.AvatarStyle = i == 1 ? "3d" : "2d",
            onPick: i =>
            {
                style = i == 1 ? "3d" : "2d";
                if (facing != null) facing.IsEnabled = style == "3d";
                Redraw();
            });
        facing = FacingRow(turn, v => { turn = v; Redraw(); });
        facing.IsEnabled = style == "3d";
        _apply.Add(() => _s.AvatarTurn = (int)Math.Round(facing.Value));
        Switch("Floating animation", "The avatar floats gently in the orb.", _s.AvatarFloat, v => _s.AvatarFloat = v);

        Group("Avatar");
        var wrap = new WrapPanel();
        foreach (var a in Avatars.All)
        {
            var pic = new Image { Width = 64, Height = 64, Source = Avatars.Image(a.Id, style, turn) };
            RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
            var content = new StackPanel();
            content.Children.Add(pic);
            content.Children.Add(new TextBlock { Text = a.Name, FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 82 });
            var tile = new RadioButton { GroupName = "avatar", Style = (Style)Resources["Theme.Tile"], Content = content, IsChecked = a.Id == _s.Avatar, ToolTip = a.Name };
            System.Windows.Automation.AutomationProperties.SetName(tile, a.Name);
            wrap.Children.Add(tile);
            tiles.Add((tile, pic, a));
        }
        if (!tiles.Any(t => t.Tile.IsChecked == true)) tiles[0].Tile.IsChecked = true;
        AddRow(wrap);
        _apply.Add(() => _s.Avatar = tiles.First(t => t.Tile.IsChecked == true).Who.Id);
        _page.Children.Add(Note("The avatar shows when Claudive is shrunk to the floating orb. Claudive's heroes come from the Amaze game.", new Thickness(4, 10, 0, 0)));
    }

    private void BuildLook()
    {
        Page("Appearance", "\uE790");
        Group(null);
        Switch("Start as the floating orb", "The small orb in place of the full bar.", _s.Compact, v => _s.Compact = v);
        Switch("Orange line while Claude works", "A thin line round the screen while Claude has control.", _s.ShowScreenEdge, v => _s.ShowScreenEdge = v);
    }

    // ================================================================= building blocks

    private void Page(string name, string icon)
    {
        _page = new StackPanel { Margin = new Thickness(32, 0, 32, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
        var nav = new RadioButton { GroupName = "settingsnav", Style = (Style)Resources["Theme.Nav"], Content = NavLabel(icon, name) };
        nav.Checked += (_, _) => ShowPage(name);
        _nav.Children.Add(nav);
        _pages[name] = (nav, _page);
    }

    private static StackPanel NavLabel(string icon, string text)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)Application.Current.FindResource("Theme.Icons"), FontSize = 15, Width = 22, VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    private static ControlTemplate NavButtonTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(HeightProperty, 36.0);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(MarginProperty, new Thickness(12, 0, 10, 0));
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), "bd"));
        t.Triggers.Add(hover);
        return t;
    }

    /// <summary>Starts a card on the current page, with an optional small heading above it.</summary>
    private void Group(string? title)
    {
        if (title != null)
            _page.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, _page.Children.Count == 0 ? 0 : 22, 0, 8) });
        else if (_page.Children.Count > 0)
            _page.Children.Add(new Border { Height = 14 });
        _card = new StackPanel();
        _page.Children.Add(new Border { Background = CardBrush, BorderBrush = CardEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = _card });
    }

    private void AddRow(UIElement content)
    {
        var row = new Border
        {
            Padding = new Thickness(18, 14, 18, 14),
            BorderBrush = RowLine,
            BorderThickness = new Thickness(0, _card.Children.Count == 0 ? 0 : 1, 0, 0),
            Child = content,
        };
        _card.Children.Add(row);
    }

    private static TextBlock Note(string text, Thickness? margin = null) => new()
    {
        Text = text, FontSize = 12, Foreground = Theme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0, 2, 0, 0),
    };

    /// <summary>A row: name and note on the left, the control on the right; or, when wide, the control under them.</summary>
    private void Row(string title, string? note, FrameworkElement control, bool wide = false)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (note != null) words.Children.Add(Note(note));
        if (wide)
        {
            control.Margin = new Thickness(0, 10, 0, 0);
            words.Children.Add(control);
            AddRow(words);
            return;
        }
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        words.Margin = new Thickness(0, 0, 24, 0);
        g.Children.Add(words);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        AddRow(g);
    }

    private void Switch(string title, string? note, bool value, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)Resources["Theme.Switch"] };
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        var state = new TextBlock { Foreground = Theme.Brush("Muted"), Width = 26, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        void Show() => state.Text = box.IsChecked == true ? "On" : "Off";
        box.Checked += (_, _) => Show();
        box.Unchecked += (_, _) => Show();
        Show();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(state);
        right.Children.Add(box);
        Row(title, note, right);
        _apply.Add(() => set(box.IsChecked == true));
    }

    private void TextRow(string title, string? note, string value, Action<string> set, double width = 0, bool wide = false)
    {
        var box = new TextBox { Text = value };
        if (!wide) box.Width = width > 0 ? width : 200;
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        Row(title, note, box, wide);
        _apply.Add(() =>
        {
            try { set(box.Text.Trim()); }
            catch (FormatException ex) { throw new FormatException($"{title}: {ex.Message}"); }
        });
    }

    private void NumberRow(string title, string? note, int value, Action<int> set, string unit)
    {
        var box = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 96, TextAlignment = TextAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(box);
        right.Children.Add(new TextBlock { Text = unit, Foreground = Theme.Brush("Muted"), Width = 46, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Row(title, note, right);
        _apply.Add(() =>
        {
            if (!int.TryParse(box.Text.Trim(), out int n) || n < 0) throw new FormatException($"{title}: a whole number is needed.");
            set(n);
        });
    }

    /// <summary>The 3D avatar's facing: a slider from Left through Front to Right, in half turns.</summary>
    private Slider FacingRow(int value, Action<int> changed)
    {
        var slider = new Slider
        {
            Minimum = 0, Maximum = AppSettings.AvatarTurns - 1, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true,
            SmallChange = 1, LargeChange = 1, Width = 240, Style = (Style)Resources["Theme.Slider"],
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, "Facing");
        slider.ValueChanged += (_, e) => changed((int)Math.Round(e.NewValue));
        // The cues under the slider, each one clickable.
        var cues = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        foreach (var (text, at, align) in new[] { ("Left", 0, HorizontalAlignment.Left), ("Front", 2, HorizontalAlignment.Center), ("Right", 4, HorizontalAlignment.Right) })
        {
            var cue = new TextBlock { Text = text, FontSize = 11.5, Foreground = Theme.Brush("Muted"), HorizontalAlignment = align, Cursor = System.Windows.Input.Cursors.Hand, Padding = new Thickness(2, 0, 2, 0) };
            cue.MouseLeftButtonUp += (_, _) => { if (slider.IsEnabled) slider.Value = at; };
            cues.Children.Add(cue);
        }
        void Mark()
        {
            int v = (int)Math.Round(slider.Value);
            foreach (TextBlock c in cues.Children)
                c.Foreground = (c.Text, v) is ("Left", 0) or ("Front", 2) or ("Right", 4) ? Theme.Brush("Ink") : Theme.Brush("Muted");
        }
        slider.ValueChanged += (_, _) => Mark();
        Mark();
        var both = new StackPanel { Width = 240 };
        both.Children.Add(slider);
        both.Children.Add(cues);
        Row("Facing", "Which way a 3D avatar looks.", both);
        return slider;
    }

    /// <summary>A row with a few side-by-side choices, each with an optional small note under its name.</summary>
    private void Segments(string title, string? note, IList<(string Name, string? Note)> options, int selected, Action<int> set, Action<int>? onPick = null)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var host = new Border { Background = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = bar };
        string group = "seg" + Guid.NewGuid().ToString("N");
        var buttons = new List<RadioButton>();
        for (int i = 0; i < options.Count; i++)
        {
            var (name, sub) = options[i];
            object content = name;
            if (sub != null)
            {
                var two = new StackPanel();
                two.Children.Add(new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center });
                two.Children.Add(new TextBlock { Text = sub, FontSize = 11, FontWeight = FontWeights.Normal, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center });
                content = two;
            }
            var b = new RadioButton { Content = content, GroupName = group, Style = (Style)Resources["Theme.Segment"], IsChecked = i == selected, MinWidth = sub != null ? 92 : 64 };
            if (sub != null) b.Height = 44;
            System.Windows.Automation.AutomationProperties.SetName(b, sub != null ? $"{name} ({sub})" : name);
            int index = i;
            b.Checked += (_, _) => onPick?.Invoke(index);
            bar.Children.Add(b);
            buttons.Add(b);
        }
        Row(title, note, host);
        _apply.Add(() => set(Math.Max(0, buttons.FindIndex(b => b.IsChecked == true))));
    }

    private void Choice(string title, string? note, IList<string> items, int selected, Action<int> set, double width)
    {
        var box = new ComboBox { Width = width };
        foreach (var i in items) box.Items.Add(i);
        box.SelectedIndex = selected;
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        Row(title, note, box);
        _apply.Add(() => set(Math.Max(0, box.SelectedIndex)));
    }

    private void Microphone()
    {
        const string def = "Windows default";
        List<string> mics;
        try { mics = Claudive.Core.Voice.MicCapture.ListDevices(); } catch { mics = []; }
        var box = new ComboBox { Width = 280 };
        box.Items.Add(def);
        foreach (var m in mics) box.Items.Add(m);
        string? saved = string.IsNullOrWhiteSpace(_s.Microphone) ? null : _s.Microphone;
        if (saved != null && !mics.Contains(saved)) box.Items.Add(saved + " (not plugged in)");
        box.SelectedIndex = saved == null ? 0 : Math.Max(0, box.Items.IndexOf(mics.Contains(saved) ? saved : saved + " (not plugged in)"));
        System.Windows.Automation.AutomationProperties.SetName(box, "Microphone");
        Row("Microphone", mics.Count switch
        {
            0 => "No microphone was found.",
            1 => "One was found. Others show here when plugged in; reopen Settings to see them.",
            _ => $"{mics.Count} were found. A Bluetooth headset can take a second to start.",
        }, box);
        _apply.Add(() =>
        {
            string pick = box.SelectedItem as string ?? def;
            if (pick == def) _s.Microphone = null;
            else if (pick.EndsWith(" (not plugged in)")) { } // keep the saved one
            else _s.Microphone = pick;
        });
    }

    private static string Secs(double x) => x.ToString("0.#", CultureInfo.InvariantCulture) + (x == 1 ? " second" : " seconds");

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private void Save()
    {
        try
        {
            foreach (var apply in _apply) apply();
            _s.Save();
            // Load() clamps odd values, so the form's limits and the file's limits are the same.
            DialogResult = true;
        }
        catch (FormatException ex)
        {
            ThemedMessage.Show(this, ex.Message, "Claudive settings", warning: true);
        }
    }
}
