using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Claudive.Core;
using Claudive.Core.Brain;
using Claudive.Core.Tools;

namespace Claudive.App;

/// <summary>Brain > Usage, and Safety's blocked-app chips, log keeping and Recent actions.</summary>
public sealed partial class SettingsWindow
{
    private readonly UsageLink? _usage;

    /// <summary>Periods offered for the CSV download, in days (0 is everything kept).</summary>
    internal static readonly (string Name, int Days)[] LogPeriods = [("Today", 1), ("Last 7 days", 7), ("Last 30 days", 30), ("Everything kept", 0)];

    // ================================================================= Brain > Usage

    private void UsageGroup()
    {
        Group("Usage");
        if (_usage != null)
        {
            var plan = _usage.Plan;
            string planText = plan.Summary() ?? "Not known yet";
            string planNote;
            if (plan.Seen is { } seen)
            {
                var first = plan.Windows.OrderBy(w => w.Id == "five_hour" ? 0 : 1).FirstOrDefault();
                planNote = $"Your Claude plan's use, as Claude reported it at {seen.ToLocalTime():h:mm tt}. It counts all your Claude use, not only Claudive's."
                           + (first != null ? " The " + PlanUsage.Label(first.Id) + " window: " + plan.ResetText(first).Replace("It resets", "resets") : "");
            }
            else planNote = "Shows after Claudive's first request. Claude reports it with each request.";
            Row("Plan use", planNote, new TextBlock { Text = planText, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

            var today = _usage.Meter.Today;
            Row("Claudive today", "Claudive's own share, counted from Claude's replies.",
                new TextBlock { Text = $"{UsageMeter.Format(today.Billable)} tokens, {_usage.Meter.TodayTurns} requests", VerticalAlignment = VerticalAlignment.Center });
        }
        static string Pct(int n) => n == 0 ? "Off" : $"{n}%";
        Segments("Tell me at", "A caption shows when the 5-hour or weekly use reaches this. Once for each window.",
            AppSettings.UsageNoticeChoices.Select(n => (Pct(n), (string?)null)).ToList(),
            Math.Max(0, Array.IndexOf(AppSettings.UsageNoticeChoices, _s.UsageNoticeAt)), i => _s.UsageNoticeAt = AppSettings.UsageNoticeChoices[i]);
        Segments("Pause and ask at", "Before a new request, Claudive asks whether to go on. A yes holds until that window resets.",
            AppSettings.UsageAskChoices.Select(n => (Pct(n), (string?)null)).ToList(),
            Math.Max(0, Array.IndexOf(AppSettings.UsageAskChoices, _s.UsageAskAt)), i => _s.UsageAskAt = AppSettings.UsageAskChoices[i]);
        NumberRow("Daily token budget", "Claudive stops for the day when its own use reaches this. 0 for no limit.", (int)Math.Min(int.MaxValue, _s.DailyTokenBudget), v => _s.DailyTokenBudget = v, "tokens");
    }

    // ================================================================= Safety > Blocked apps

    private static Button SmallX(string name, Action remove)
    {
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
            Width = 18, Height = 18, Margin = new Thickness(6, 0, 0, 0), Foreground = Theme.Brush("Muted"), Background = Brushes.Transparent,
            ToolTip = name, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = face },
        };
        x.MouseEnter += (_, _) => { x.Background = Theme.Brush("Hover"); x.Foreground = Theme.Brush("Ink"); };
        x.MouseLeave += (_, _) => { x.Background = Brushes.Transparent; x.Foreground = Theme.Brush("Muted"); };
        System.Windows.Automation.AutomationProperties.SetName(x, name);
        x.Click += (_, e) => { remove(); e.Handled = true; };
        return x;
    }

    private static Border Chip(UIElement content, bool suggestion = false) => new()
    {
        Background = suggestion ? Brushes.Transparent : Theme.Brush("Field"),
        BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 4, suggestion ? 11 : 5, 4), Margin = new Thickness(0, 0, 6, 6),
        Child = content,
    };

    /// <summary>Open programs with a window, by process name, for the suggestions.</summary>
    private static List<string> OpenApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.ProcessName is { Length: > 0 } n && !n.StartsWith("Claudive", StringComparison.OrdinalIgnoreCase)) names.Add(n); }
            catch (InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        names.ExceptWith(["explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost"]);
        return [.. names];
    }

    private void BlockedAppsRow()
    {
        var apps = _s.BlockedApps.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var open = OpenApps();
        var panel = new StackPanel();
        var chips = new WrapPanel();
        var (addView, addBox) = Hinted("", "App name, e.g. Signal", "App to block", 240, max: 60);
        var add = new Button { Content = "Add app", MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        addRow.Children.Add(addView);
        addRow.Children.Add(add);
        var suggestTitle = Note("Open now:", new Thickness(0, 10, 0, 6));
        var suggest = new WrapPanel();

        void Show()
        {
            chips.Children.Clear();
            foreach (var a in apps)
            {
                var c = new StackPanel { Orientation = Orientation.Horizontal };
                c.Children.Add(new TextBlock { Text = a, VerticalAlignment = VerticalAlignment.Center });
                string name = a;
                c.Children.Add(SmallX("Remove " + a, () => { apps.Remove(name); Show(); }));
                chips.Children.Add(Chip(c));
            }
            if (apps.Count == 0) chips.Children.Add(Note("No apps are blocked.", new Thickness(2, 0, 0, 8)));
            suggest.Children.Clear();
            foreach (var o in open.Where(o => !apps.Any(a => o.Contains(a, StringComparison.OrdinalIgnoreCase))).Take(10))
            {
                var b = new Button { Content = "+ " + o, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Block " + o };
                System.Windows.Automation.AutomationProperties.SetName(b, "Block " + o);
                string name = o;
                b.Click += (_, _) => { apps.Add(name); Show(); };
                suggest.Children.Add(b);
            }
            suggestTitle.Visibility = suggest.Visibility = suggest.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Add()
        {
            string name = addBox.Text.Trim().Trim(',');
            if (name.Length > 0 && !apps.Contains(name, StringComparer.OrdinalIgnoreCase)) apps.Add(name);
            addBox.Text = "";
            Show();
        }
        add.Click += (_, _) => Add();
        addBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        Show();

        panel.Children.Add(chips);
        panel.Children.Add(addRow);
        panel.Children.Add(suggestTitle);
        panel.Children.Add(suggest);
        Row("Blocked apps", "Painted over in screenshots and never clicked or typed into. A name matches any program whose name contains it.", panel, wide: true);
        _apply.Add(() =>
        {
            if (addBox.Text.Trim().Length > 0) Add();
            _s.BlockedApps = [.. apps];
        });
    }

    // ================================================================= Safety > Activity log

    private void LogGroup()
    {
        Group("Activity log");
        int keep = Math.Max(0, Array.IndexOf(AppSettings.LogKeepChoices, _s.LogKeepDays));
        Segments("Keep the log for", "Older days are deleted when Claudive starts. The log holds text only: what Claude did, never pictures or sound.",
            AppSettings.LogKeepChoices.Select(d => (d switch { 0 => "Forever", 365 => "1 year", _ => $"{d} days" }, (string?)null)).ToList(),
            keep, i => _s.LogKeepDays = AppSettings.LogKeepChoices[i]);
        if (_usage == null) return;

        // Recent actions: a header that opens and closes the list, closed at first.
        var lines = LogFiles.Read(_usage.LogsDir, 1, DateTime.Now);
        var body = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0) };
        var chevron = new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Width = 18, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush("Muted") };
        var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        headerText.Children.Add(new TextBlock { Text = "Recent actions", FontSize = 13.5 });
        headerText.Children.Add(Note(lines.Count == 0 ? "Nothing yet today." : $"{lines.Count} steps today. Newest first."));
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(chevron);
        head.Children.Add(headerText);
        var toggle = new Button
        {
            Content = head, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Cursor = Cursors.Hand,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
        };
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Recent actions");
        void SetOpen(bool open)
        {
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = open ? "\uE70D" : "\uE76C";
            System.Windows.Automation.AutomationProperties.SetHelpText(toggle, open ? "Open. Click to close." : "Closed. Click to open.");
        }
        toggle.Click += (_, _) => SetOpen(body.Visibility != Visibility.Visible);
        SetOpen(false);

        var list = new StackPanel();
        foreach (var l in lines.AsEnumerable().Reverse().Take(200))
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = l.When.ToString("h:mm:ss"), Foreground = Theme.Brush("Muted"), FontFamily = new FontFamily("Consolas"), FontSize = 12 });
            var t = new TextBlock { Text = l.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            list.Children.Add(g);
        }
        if (lines.Count == 0) list.Children.Add(Note("Steps Claude takes show here."));
        body.Children.Add(new Border
        {
            Background = Theme.Brush("Field"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 6),
            Child = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list },
        });

        var tools = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var period = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var p in LogPeriods) period.Items.Add(p.Name);
        period.SelectedIndex = 1;
        System.Windows.Automation.AutomationProperties.SetName(period, "Period to download");
        var csv = new Button { Content = "Download as CSV", MinWidth = 140, Margin = new Thickness(0, 0, 8, 0) };
        var folder = new Button { Content = "Open log folder", MinWidth = 130 };
        var done = new TextBlock { Foreground = Theme.Brush("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        csv.Click += (_, _) =>
        {
            var (name, days) = LogPeriods[Math.Max(0, period.SelectedIndex)];
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Download the activity log",
                FileName = $"claudive-log-{DateTime.Now:yyyy-MM-dd}.csv",
                Filter = "CSV file (*.csv)|*.csv",
                InitialDirectory = DownloadsFolder(),
            };
            if (dialog.ShowDialog(this) != true) return;
            int n = ExportLogCsv(dialog.FileName, days);
            done.Text = n < 0 ? "Could not save the file." : $"Saved {n} steps ({name.ToLowerInvariant()}).";
        };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(_usage.LogsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_usage.LogsDir}\"") { UseShellExecute = true });
        };
        tools.Children.Add(period);
        tools.Children.Add(csv);
        tools.Children.Add(folder);
        tools.Children.Add(done);
        body.Children.Add(tools);
        body.Children.Add(Note(_s.LogKeepDays == 0 ? "\u201CEverything kept\u201D is every day in the log." : $"\u201CEverything kept\u201D is up to the last {_s.LogKeepDays} days.", new Thickness(0, 8, 0, 0)));

        var whole = new StackPanel();
        whole.Children.Add(toggle);
        whole.Children.Add(body);
        AddRow(whole);
        _logToggle = toggle;
    }

    private Button? _logToggle;

    /// <summary>Opens or closes Recent actions (for the self-test pictures).</summary>
    internal void OpenRecentActions() => _logToggle?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    /// <summary>Writes the chosen days of the log as CSV. Returns the number of steps, or -1 when it fails.</summary>
    internal int ExportLogCsv(string path, int days)
    {
        if (_usage == null) return -1;
        try
        {
            var lines = LogFiles.Read(_usage.LogsDir, days, DateTime.Now);
            File.WriteAllText(path, LogFiles.ToCsv(lines), new System.Text.UTF8Encoding(true));
            return lines.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return -1; }
    }

    private static string DownloadsFolder()
    {
        string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
