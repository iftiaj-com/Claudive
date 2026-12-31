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
public sealed partial class SettingsWindow : Window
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

    private readonly ClaudeAccountLink? _account;

    public SettingsWindow(AppSettings settings, string speechEngine, ClaudeAccountLink? account = null, PersonalLink? personal = null, UsageLink? usage = null)
    {
        _usage = usage;
        _s = settings;
        _account = account;
        _personal = personal;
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

        BuildVoice();
        BuildLanguage(speechEngine);
        BuildCamera();
        BuildBrain();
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

    private void BuildVoice()
    {
        Page("Voice", "\uE720");
        Group("Input");
        Microphone();
        TextRow("Wake phrases", "Start a request with one of these. Separate them with commas.", string.Join(", ", _s.WakePhrases),
            v => _s.WakePhrases = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), wide: true);
        int awake = Array.IndexOf(AppSettings.AwakeChoices, _s.AwakeMinutes);
        if (awake < 0) awake = Array.IndexOf(AppSettings.AwakeChoices, 2);
        Choice("Stay awake for", "After a wake phrase, keep listening without it for this long. Each request starts the time again. Say \u201Cgo to sleep\u201D to stop sooner.",
            AppSettings.AwakeChoices.Select(m => m == 1 ? "1 minute" : $"{m} minutes").ToList(), awake, i => _s.AwakeMinutes = AppSettings.AwakeChoices[i], 150);
        KeyRow("Push-to-talk key", "Hold it while you speak, when the mic is set to Push to talk. Shift starts after a short hold, so typing capitals never opens the mic.",
            _s.PushToTalkKey, v => _s.PushToTalkKey = v, AppSettings.DefaultPushToTalk);
        KeyRow("Hotkey to open or stop", "Opens the bar, or stops Claude while it works.", _s.Hotkey, v => _s.Hotkey = v, AppSettings.DefaultHotkey);
        _page.Children.Add(Note("Click a box and press the keys. Keys held together count as one shortcut. Click \u201Cand\u201D or \u201Cor\u201D to swap them. \u201C+ Or\u201D adds another key that does the same thing.", new Thickness(4, 8, 0, 0)));

        Group("Speech");
        Switch("Read replies aloud", "Claude's replies are spoken with the Windows voice. Speak over it, or say \u201Cstop\u201D, to cut it short.", _s.SpeakReplies, v => _s.SpeakReplies = v);
        ReplyVoice();
        Switch("Show words while I speak", "Live text in the bar. Needs a local speech model.", _s.LiveText, v => _s.LiveText = v);
    }

    private static readonly (string Id, string Label)[] SpeechModels =
        [("tinyasr", "TinyASR (13 languages)"), ("sherpa", "Moonshine (English only)"), ("windows", "Windows built-in (basic)")];

    /// <summary>The model that turns speech into text, and the language it listens for.</summary>
    private void BuildLanguage(string speechEngine)
    {
        Page("Language", "\uE774");
        Group("Speech model");
        var model = new ComboBox { Width = 240 };
        foreach (var m in SpeechModels) model.Items.Add(m.Label);
        model.SelectedIndex = Math.Max(0, Array.FindIndex(SpeechModels, m => m.Id == _s.SttEngine));
        System.Windows.Automation.AutomationProperties.SetName(model, "Speech model");
        Row("Speech model", $"Turns your voice into text on this PC. In use now: {speechEngine}.", model);
        _apply.Add(() => _s.SttEngine = SpeechModels[Math.Max(0, model.SelectedIndex)].Id);
        TextRow("Speech model folder", "Leave it empty to use the models that came with Claudive.",
            _s.SpeechModelDir ?? "", v => _s.SpeechModelDir = v.Length == 0 ? null : v, wide: true);

        Group("Language");
        Switch("Detect language automatically", "Finds the language of each sentence you say. Very short ones are read in the language heard last.",
            _s.DetectLanguage, v => _s.DetectLanguage = v);
        var languages = Claudive.Core.Voice.VoiceLanguages.All;
        Choice("Language", "The language you speak. With detection on, this is the one it starts with.", languages.Select(l => l.Name).ToList(),
            Math.Max(0, languages.ToList().FindIndex(l => l.Code == _s.SpeechLanguage)), i => _s.SpeechLanguage = languages[i].Code, 240);
        var card = _card;
        var note = Note("", new Thickness(4, 10, 0, 0));
        _page.Children.Add(note);
        void Show()
        {
            bool tiny = model.SelectedIndex == 0;
            card.IsEnabled = tiny;
            card.Opacity = tiny ? 1 : 0.45;
            note.Text = tiny
                ? "\u201CHey Claude\u201D, stop, continue, yes and no work in every language here. Other quick commands, such as \u201Copen the bar\u201D, are in English."
                : "Choosing a language needs TinyASR. " + (model.SelectedIndex == 1 ? "Moonshine hears English only." : "The Windows engine uses the Windows speech language.");
        }
        model.SelectionChanged += (_, _) => Show();
        Show();
    }

    private void BuildBrain()
    {
        Page("Brain", "\uE8BD");
        Group("Claude account");
        AccountRow();

        Group("Model");
        ModelRow();
        Choice("Effort", "Low answers fastest and uses the least of your plan.", [.. AppSettings.Efforts],
            Math.Max(0, Array.IndexOf(AppSettings.Efforts.ToArray(), _s.Effort)), i => _s.Effort = AppSettings.Efforts.ElementAt(i), 150);
        NumberRow("New conversation after", "Seconds of quiet before the next request starts fresh.", _s.FollowUpSeconds, v => _s.FollowUpSeconds = v, "s");

        Group("Speed");
        Segments("Action speed", "How fast Claude moves the pointer and types, and how sharp its screenshots are.",
            AppSettings.ActionSpeeds.Select(p => (p.Name, (string?)p.Note)).ToList(),
            Math.Max(0, Array.FindIndex(AppSettings.ActionSpeeds, p => p.Id == _s.Speed.Id)),
            i => _s.SetActionSpeed(AppSettings.ActionSpeeds[i].Id));

        UsageGroup();
        CustomInstructions();

        Group("Teach mode");
        Switch("Follow along", "Watch my progress and give the next step when this one is mostly done.", _s.TeachFollowAlong, v => _s.TeachFollowAlong = v);

        TasksGroup();
    }

    /// <summary>The models offered by name. Any other name the claude program accepts goes in "Other".</summary>
    private static readonly (string Id, string Label)[] Models =
        [("claude-sonnet-5-6", "Sonnet 5.6 (recommended)"), ("claude-opus-5-6", "Opus 5.6"), ("claude-haiku-5-5", "Haiku 5.5")];

    private void ModelRow()
    {
        var box = new ComboBox { Width = 220 };
        foreach (var m in Models) box.Items.Add(m.Label);
        box.Items.Add("Other\u2026");
        int known = Array.FindIndex(Models, m => m.Id.Equals(_s.Model, StringComparison.OrdinalIgnoreCase));
        var other = new TextBox { Width = 220, Text = known < 0 ? _s.Model : "", Margin = new Thickness(0, 8, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(box, "Model");
        System.Windows.Automation.AutomationProperties.SetName(other, "Other model name");
        box.SelectionChanged += (_, _) => other.Visibility = box.SelectedIndex == Models.Length ? Visibility.Visible : Visibility.Collapsed;
        box.SelectedIndex = known < 0 ? Models.Length : known;
        other.Visibility = known < 0 ? Visibility.Visible : Visibility.Collapsed;
        var both = new StackPanel();
        both.Children.Add(box);
        both.Children.Add(other);
        Row("Model", "Sonnet is quick and sharp. Opus thinks deeper but is slower. Haiku is the quickest.", both);
        _apply.Add(() =>
        {
            if (box.SelectedIndex < Models.Length) { _s.Model = Models[Math.Max(0, box.SelectedIndex)].Id; return; }
            string name = other.Text.Trim();
            if (name.Length == 0) throw new FormatException("Model: give a model name, or pick one from the list.");
            _s.Model = name;
        });
    }

    /// <summary>
    /// Who Claudive is signed in as, with Sign in, Sign out and Switch account. These act at once,
    /// not on Save. The sign-in is Claudive's own, so it never touches Claude Code's.
    /// </summary>
    private void AccountRow()
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var state = new TextBlock { FontSize = 13.5 };
        var detail = Note("");
        var words = new StackPanel();
        words.Children.Add(state);
        words.Children.Add(detail);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(dot);
        left.Children.Add(words);

        var signIn = new Button { Content = "Sign in", MinWidth = 96, Style = (Style)Resources["Theme.Primary"] };
        var switchAcc = new Button { Content = "Switch account", MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
        var signOut = new Button { Content = "Sign out", MinWidth = 96 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(switchAcc);
        buttons.Children.Add(signOut);
        buttons.Children.Add(signIn);

        // Signing out asks once, inside the row.
        var ask = new TextBlock { Text = "Sign out of Claude? Claudive stops working until you sign in again.", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var no = new Button { Content = "Cancel", MinWidth = 88, Margin = new Thickness(0, 0, 8, 0) };
        var yes = new Button { Content = "Sign out", MinWidth = 96, Style = (Style)Resources["Theme.Primary"] };
        var askButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        askButtons.Children.Add(no);
        askButtons.Children.Add(yes);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        grid.Children.Add(ask);
        Grid.SetColumn(askButtons, 1);
        grid.Children.Add(askButtons);
        AddRow(grid);
        AccountView = grid;

        bool asking = false, busy = false, switching = false;
        void Show()
        {
            var a = _account?.Current();
            bool waiting = _account?.Waiting() == true;
            left.Visibility = buttons.Visibility = asking ? Visibility.Collapsed : Visibility.Visible;
            ask.Visibility = askButtons.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
            if (_account == null || a == null || busy)
            {
                dot.Fill = Theme.Brush("Muted");
                state.Text = busy ? "Signing out\u2026" : "Checking\u2026";
                detail.Text = "";
                signIn.Visibility = switchAcc.Visibility = signOut.Visibility = Visibility.Collapsed;
                return;
            }
            if (a.LoggedIn)
            {
                dot.Fill = Frozen(Color.FromRgb(0x4C, 0xC2, 0x7A));
                state.Text = "Connected";
                detail.Text = string.Join(" \u00B7 ", new[] { a.Plan, a.Email }.Where(x => !string.IsNullOrEmpty(x)));
                if (detail.Text.Length == 0) detail.Text = "Signed in to Claude.";
                signIn.Visibility = Visibility.Collapsed;
                switchAcc.Visibility = signOut.Visibility = Visibility.Visible;
            }
            else
            {
                dot.Fill = waiting ? Theme.Brush("Accent") : Theme.Brush("Muted");
                state.Text = waiting ? "Waiting for you to sign in\u2026" : "Not connected";
                detail.Text = waiting ? "Finish in your browser. Claudive connects by itself." : "Sign in with your Claude account. This sign-in is used by Claudive only.";
                signIn.Content = waiting ? "Open sign-in again" : "Sign in";
                signIn.Visibility = Visibility.Visible;
                switchAcc.Visibility = signOut.Visibility = Visibility.Collapsed;
            }
        }

        async Task DoSignOut()
        {
            busy = true; asking = false; Show();
            try { await _account!.SignOut(); }
            finally { busy = false; }
            if (switching) { switching = false; _account!.SignIn(); }
            Show();
        }
        signIn.Click += (_, _) => { _account?.SignIn(); Show(); };
        signOut.Click += (_, _) => { switching = false; asking = true; ask.Text = "Sign out of Claude? Claudive stops working until you sign in again."; yes.Content = "Sign out"; Show(); };
        switchAcc.Click += (_, _) => { switching = true; asking = true; ask.Text = "Switch to another Claude account? Claudive signs out, then opens the sign-in."; yes.Content = "Switch"; Show(); };
        no.Click += (_, _) => { asking = false; switching = false; Show(); };
        yes.Click += async (_, _) => await DoSignOut();
        if (_account != null)
        {
            void Changed() => Dispatcher.BeginInvoke(Show);
            _account.Changed += Changed;
            Closed += (_, _) => _account.Changed -= Changed;
        }
        Show();
    }

    /// <summary>The account row (for the self-test's pictures).</summary>
    internal FrameworkElement? AccountView { get; private set; }

    private void BuildToasts()
    {
        Page("Captions", "\uEA8F");
        Group(null);
        Switch("Show captions", "Claude's short replies appear on screen. They're always kept in the bar too.", _s.ShowToasts, v => _s.ShowToasts = v);

        Group("Look");
        Segments("Where they show", "Next to Claude's work puts the caption by the spot it last clicked or drew on.",
            [("Bottom of the screen", null), ("Next to Claude's work", null)], _s.CaptionPlace == "near" ? 1 : 0, i => _s.CaptionPlace = i == 1 ? "near" : "bottom");
        Segments("Text size", "Or say \u201Cmake the captions bigger\u201D.",
            AppSettings.CaptionSizes.Select(x => (x.Name, (string?)null)).ToList(), Math.Max(0, Array.FindIndex(AppSettings.CaptionSizes, x => x.Id == _s.CaptionSize)),
            i => _s.CaptionSize = AppSettings.CaptionSizes[i].Id);
        Segments("Text color", "Or say \u201Cmake the captions yellow\u201D.",
            AppSettings.CaptionColors.Select(x => (x.Name, (string?)null)).ToList(), Math.Max(0, Array.FindIndex(AppSettings.CaptionColors, x => x.Id == _s.CaptionColor)),
            i => _s.CaptionColor = AppSettings.CaptionColors[i].Id);

        Group("How long a caption stays");
        var modes = new (string Key, string Name, string Note, double Value, double Default, bool UntilNext, Action<double> Set)[]
        {
            ("do", "Do", "Claude works for you. Captions are short, like “Opened WhatsApp.”", _s.ToastDo, 1, false, v => _s.ToastDo = v),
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
            if (m.UntilNext) options.Add((AppSettings.UntilNextToast, "Until the next caption"));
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
        _page.Children.Add(Note("A caption stays while the mouse rests on it. Close one early with its × button, or say “close the message”.", new Thickness(4, 10, 0, 0)));
    }

    private void BuildSafety()
    {
        Page("Safety", "\uE72E");
        Group("Asking first");
        Switch("Ask before risky steps", "Send, delete, buy and install wait for your yes.", _s.ConfirmRiskyActions, v => _s.ConfirmRiskyActions = v);
        NumberRow("Time to answer", "No answer in this time counts as no.", _s.ConfirmTimeoutSeconds, v => _s.ConfirmTimeoutSeconds = v, "s");

        Group("Before sending");
        var countdownRows = new List<UIElement>();
        void ShowCountdownRows(bool on) { foreach (var r in countdownRows) r.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
        Segments("Messages and emails", "Ask me shows the question and waits for your yes. Count down shows the message and sends it after a few seconds, unless you stop it.",
            [("Ask me", null), ("Count down", null)], _s.BeforeSending == "countdown" ? 1 : 0,
            i => _s.BeforeSending = i == 1 ? "countdown" : "ask", i => ShowCountdownRows(i == 1));
        int secs = Math.Max(0, Array.IndexOf(AppSettings.CountdownChoices, _s.CountdownSeconds));
        Segments("Countdown", "Press Esc, click Cancel or say \u201Cstop\u201D to stop it.",
            AppSettings.CountdownChoices.Select(n => ($"{n} s", (string?)null)).ToList(), secs, i => _s.CountdownSeconds = AppSettings.CountdownChoices[i]);
        countdownRows.Add(_card.Children[^1]);
        Switch("Always ask before deleting", "Deleting and removing still wait for your yes, even with the countdown on.", _s.AlwaysAskDelete, v => _s.AlwaysAskDelete = v);
        countdownRows.Add(_card.Children[^1]);
        ShowCountdownRows(_s.BeforeSending == "countdown");
        _page.Children.Add(Note("Buying, paying and installing always ask, whatever is chosen here.", new Thickness(4, 8, 0, 0)));

        Group("When I take over");
        Switch("Pause when I use the mouse or keyboard", "Claude stops acting the moment you take over.", _s.PauseOnUserInput, v => _s.PauseOnUserInput = v);
        Segments("After a pause", $"\u201CResume when I stop\u201D carries on once the mouse and keyboard rest for {AppSettings.ResumeIdleSeconds} seconds.",
            [("Wait for \u201Ccontinue\u201D", null), ("Resume when I stop", null)], _s.AfterTakeover == "idle" ? 1 : 0,
            i => _s.AfterTakeover = i == 1 ? "idle" : "say");

        Group("Privacy and limits");
        BlockedAppsRow();
        LogGroup();
    }

    private void BuildPersonalization()
    {
        Page("Personalization", "\uE77B");
        AboutYou();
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
        Switch("Glow around Claude's pointer", "A ring follows the pointer while Claude works, so you can see where it is.", _s.PointerGlow, v => _s.PointerGlow = v);
        Switch("Show Claudive in screen recordings and screenshots",
            "The bar, orb, captions, drawings, pointer glow, messages and camera window show in your recordings, screenshots and screen sharing. Off: they stay out of them. Claude's own screenshots leave them out either way.",
            !_s.HideFromCapture, v => _s.HideFromCapture = !v);

        Group("Usage on the bar");
        Switch("Show tokens used", "Today's token count on the bar, such as \u201C12.4k tokens today\u201D.", _s.ShowTokenUsage, v => _s.ShowTokenUsage = v);
        Switch("Show plan %", "How much of your plan's 5-hour window is used, such as \u201Cplan 42%\u201D. Settings > Brain > Usage shows both windows either way.", _s.ShowPlanPercent, v => _s.ShowPlanPercent = v);

        Group("Drawings");
        Segments("Color", "Used when Claude does not pick one.",
            AppSettings.DrawColors.Select(x => (x.Name, (string?)null)).ToList(), Math.Max(0, Array.FindIndex(AppSettings.DrawColors, x => x.Id == _s.DrawColor)),
            i => _s.DrawColor = AppSettings.DrawColors[i].Id);
        Choice("How long they stay", "When Claude does not say.",
            AppSettings.DrawChoices.Select(x => x == 0 ? "Until I clear them" : $"{x} seconds" + (x == 10 ? "  (default)" : "")).ToList(),
            Math.Max(0, Array.IndexOf(AppSettings.DrawChoices, _s.DrawSeconds)), i => _s.DrawSeconds = AppSettings.DrawChoices[i], 210);
        _page.Children.Add(Note("Each drawing has an × to remove it. Say \u201Cclear the drawings\u201D to remove them all.", new Thickness(4, 10, 0, 0)));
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

    private void KeyRow(string title, string note, string value, Action<string> set, string defaultValue)
    {
        var box = new KeyBindingBox(title, value, defaultValue);
        Row(title, note, box, wide: true);
        _apply.Add(() => set(box.Value));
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
        }, MicMeter(box));
        _apply.Add(() =>
        {
            string pick = box.SelectedItem as string ?? def;
            if (pick == def) _s.Microphone = null;
            else if (pick.EndsWith(" (not plugged in)")) { } // keep the saved one
            else _s.Microphone = pick;
        });
    }

    private Claudive.Core.Voice.MicCapture? _meterMic;
    private Border? _meterFill;
    private TextBlock? _meterText;
    private float _meterPeak;
    private Claudive.Core.Voice.Speaker? _tester;

    /// <summary>A live level bar under the microphone choice, so the user can see the mic hears them.</summary>
    private FrameworkElement MicMeter(ComboBox box)
    {
        _meterFill = new Border { Height = 6, Width = 0, CornerRadius = new CornerRadius(3), Background = Frozen(Color.FromRgb(0x4C, 0xC2, 0x7A)), HorizontalAlignment = HorizontalAlignment.Left };
        var bar = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(new Border { Height = 6, Width = 280, CornerRadius = new CornerRadius(3), Background = Theme.Brush("Muted"), Opacity = 0.25, HorizontalAlignment = HorizontalAlignment.Left });
        bar.Children.Add(_meterFill);
        _meterText = new TextBlock { FontSize = 11.5, Foreground = Theme.Brush("Muted"), Margin = new Thickness(0, 4, 0, 0), Text = "Speak to test it." };
        System.Windows.Automation.AutomationProperties.SetName(bar, "Microphone level");
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(bar);
        panel.Children.Add(_meterText);

        void Open()
        {
            _meterMic?.Dispose();
            _meterMic = null;
            string pick = box.SelectedItem as string ?? "";
            var mic = new Claudive.Core.Voice.MicCapture { DeviceName = pick == "Windows default" || pick.EndsWith(" (not plugged in)") ? null : pick };
            mic.Frame += f =>
            {
                float level = Math.Min(1f, Claudive.Core.Voice.EnergyVad.Rms(f) * 12f);
                Dispatcher.BeginInvoke(() => ShowLevel(level));
            };
            try { mic.Start(); _meterMic = mic; _meterText.Text = "Speak to test it."; }
            catch (Exception ex) { mic.Dispose(); _meterText.Text = "The microphone could not be opened: " + ex.Message; }
        }
        Loaded += (_, _) => Open();
        box.SelectionChanged += (_, _) => { if (IsLoaded) Open(); };
        Closed += (_, _) => { _meterMic?.Dispose(); _meterMic = null; _tester?.Dispose(); };
        return panel;
    }

    private void ShowLevel(float level)
    {
        if (_meterFill == null || _meterText == null) return;
        _meterFill.Width = 280 * Math.Clamp(level, 0, 1);
        _meterPeak = Math.Max(level, _meterPeak * 0.97f);
        if (_meterPeak > 0.12f) _meterText.Text = "It hears you.";
    }

    /// <summary>The Windows voice for replies and its speed, with a Test button.</summary>
    private void ReplyVoice()
    {
        const string def = "Windows default";
        var voices = Claudive.Core.Voice.Speaker.InstalledVoices();
        var box = new ComboBox { Width = 210 };
        box.Items.Add(def);
        foreach (var v in voices) box.Items.Add(v);
        box.SelectedIndex = _s.SpeakVoice is { } sv && voices.Contains(sv) ? box.Items.IndexOf(sv) : 0;
        System.Windows.Automation.AutomationProperties.SetName(box, "Reply voice");
        var test = new Button { Content = "Test", MinWidth = 70, Margin = new Thickness(8, 0, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(box);
        row.Children.Add(test);
        Row("Reply voice", voices.Count == 0 ? "No Windows voices were found." : "The voices installed in Windows.", row);
        int speed = Math.Max(0, Array.FindIndex(AppSettings.SpeakSpeeds, x => x.Id == _s.SpeakSpeed));
        int picked = speed;
        Segments("Reading speed", null, AppSettings.SpeakSpeeds.Select(x => (x.Name, (string?)null)).ToList(), speed,
            i => _s.SpeakSpeed = AppSettings.SpeakSpeeds[i].Id, i => picked = i);
        test.Click += (_, _) =>
        {
            _tester ??= new Claudive.Core.Voice.Speaker();
            _tester.VoiceName = box.SelectedItem as string is { } n && n != def ? n : null;
            _tester.Rate = AppSettings.SpeakSpeeds[picked].Rate;
            _tester.Speak("Hi, I'm Claude. This is how your replies will sound.");
        };
        _apply.Add(() => _s.SpeakVoice = box.SelectedItem as string is { } n && n != def ? n : null);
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
            if (_personal != null) _personal.Personal.Save(_personal.PersonalPath);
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
