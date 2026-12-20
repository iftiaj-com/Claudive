using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Claudive.Core.Memory;

namespace Claudive.App;

/// <summary>About you (Personalization), Custom Instructions, memory and Tasks (Brain).</summary>
public sealed partial class SettingsWindow
{
    private readonly PersonalLink? _personal;
    private StackPanel? _taskList;
    private Border? _taskAdd;

    /// <summary>A text box with grey example text that shows while it is empty.</summary>
    private static (FrameworkElement View, TextBox Box) Hinted(string value, string hint, string name, double width = 0, int lines = 1, int max = 0)
    {
        var box = new TextBox { Text = value, VerticalContentAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center };
        if (lines > 1) box.Padding = new Thickness(0, 6, 0, 6);
        if (width > 0) box.Width = width;
        if (max > 0) box.MaxLength = max;
        if (lines > 1)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 22 * lines + 12;
            box.MaxHeight = 22 * (lines + 4) + 12;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        System.Windows.Automation.AutomationProperties.SetHelpText(box, hint);
        var ghost = new TextBlock
        {
            Text = hint, Foreground = Theme.Brush("Muted"), Opacity = 0.75, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(9, lines > 1 ? 7 : 0, 9, 0), VerticalAlignment = lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        void Sync() => ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        var g = new Grid();
        if (width > 0) g.Width = width;
        g.Children.Add(box);
        g.Children.Add(ghost);
        return (g, box);
    }

    // ================================================================= Personalization > About you

    private void AboutYou()
    {
        if (_personal == null) return;
        var me = _personal.Personal;
        Group("About you");
        var (nameView, name) = Hinted(me.Name, "e.g. Ifty", "Name", 280, max: 80);
        Row("Name", "Who \u201CI\u201D and \u201Cme\u201D are when Claude writes for you.", nameView);
        var (signView, sign) = Hinted(me.SignOff, "e.g. Best regards, Ifty", "Sign-off", 280, max: 120);
        Row("Sign-off", "Added to the end of emails Claude writes for you.", signView);
        var (howView, how) = Hinted(me.HowIWrite, "e.g. Short and friendly. Formal with clients. No emojis in emails.", "How I write", lines: 2, max: PersonalInfo.MaxNote);
        Row("How I write", "The tone Claude uses in your messages and emails.", howView, wide: true);
        _page.Children.Add(Note("Kept encrypted on this PC. Claude gets it at the start of each conversation.", new Thickness(4, 8, 0, 0)));
        _apply.Add(() => { me.Name = name.Text; me.SignOff = sign.Text; me.HowIWrite = how.Text; });
    }

    // ================================================================= Brain > Custom Instructions and memory

    private void CustomInstructions()
    {
        if (_personal == null) return;
        var me = _personal.Personal;
        Group("Custom Instructions");
        var (view, box) = Hinted(me.CustomInstructions,
            "Things Claude should always do, one per line. For example:\nUse Chrome for web searches.\nMy work email is in Outlook, my personal email is in Gmail.\nReply to my mom in Bangla.",
            "Custom Instructions", lines: 4, max: PersonalInfo.MaxInstructions);
        Row("Custom Instructions", $"Read at the start of each conversation. Safety rules still come first. Up to {PersonalInfo.MaxInstructions} characters.", view, wide: true);
        _apply.Add(() => me.CustomInstructions = box.Text);

        // Memory: each new conversation starts with the story so far.
        var clear = new Button { Content = "Clear memory", MinWidth = 120 };
        var memoryNote = new TextBlock();
        string Count() => _personal.Memory.Count == 0 ? "Nothing is kept yet." : $"{_personal.Memory.Count} entries kept.";
        Row("Remember earlier conversations",
            $"Each new conversation starts with what was asked, done and said in the last {ConversationMemory.KeepDays} days. Kept encrypted on this PC. {Count()}",
            clear);
        clear.Click += (_, _) =>
        {
            _personal.Memory.Clear();
            clear.Content = "Cleared";
            clear.IsEnabled = false;
        };
    }

    // ================================================================= Brain > Tasks

    private void TasksGroup()
    {
        if (_personal == null) return;
        Group("Tasks");
        _taskList = new StackPanel();
        _card.Children.Add(_taskList);
        var add = new Button { Content = "+ New task", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(add, "New task");
        add.Click += (_, _) => EditTask(new UserTask(), isNew: true);
        _taskAdd = new Border { Padding = new Thickness(18, 12, 18, 14), BorderBrush = RowLine, BorderThickness = new Thickness(0, 1, 0, 0), Child = add };
        _card.Children.Add(_taskAdd);
        _page.Children.Add(Note("Say \u201Ccreate a task \u2026\u201D while Claude helps you, and it fills these in from the conversation. Say the trigger to run one. Changes here are saved at once. Kept encrypted on this PC.",
            new Thickness(4, 8, 0, 0)));
        ShowTasks();
    }

    private Border TaskRow(UIElement content) => new()
    {
        Padding = new Thickness(18, 12, 18, 12),
        BorderBrush = RowLine,
        BorderThickness = new Thickness(0, _taskList!.Children.Count == 0 ? 0 : 1, 0, 0),
        Child = content,
    };

    /// <summary>The list of tasks, each with an on/off switch and Run, Edit and Delete.</summary>
    private void ShowTasks()
    {
        if (_taskList == null || _personal == null) return;
        _taskList.Children.Clear();
        if (_taskAdd != null) _taskAdd.Visibility = Visibility.Visible;
        var all = _personal.Tasks.All();
        if (all.Count == 0)
        {
            _taskList.Children.Add(TaskRow(Note("No tasks yet.")));
            return;
        }
        foreach (var t in all)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            words.Children.Add(new TextBlock { Text = t.Name, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = t.Enabled ? 1 : 0.55 });
            var bits = new List<string>();
            if (t.Triggers.FirstOrDefault() is { } trig) bits.Add($"Say \u201C{trig.ToLowerInvariant()}\u201D");
            if (t.Platform.Length > 0) bits.Add(UserTask.PlatformName(t.Platform));
            if (t.Contact.Length > 0) bits.Add(t.Contact);
            if (!t.Enabled) bits.Add("off");
            words.Children.Add(Note(string.Join(" \u00B7 ", bits)));
            g.Children.Add(words);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var on = new CheckBox { IsChecked = t.Enabled, Style = (Style)Resources["Theme.Switch"], Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "On or off" };
            System.Windows.Automation.AutomationProperties.SetName(on, $"{t.Name} on");
            on.Click += (_, _) => { _personal.Tasks.SetEnabled(t.Id, on.IsChecked == true); ShowTasks(); };
            right.Children.Add(on);
            if (_personal.Run != null && t.Enabled)
            {
                var run = new Button { Content = "Run", MinWidth = 60, Margin = new Thickness(0, 0, 6, 0) };
                run.Click += (_, _) => { _personal.Run(t.Id); Close(); };
                right.Children.Add(run);
            }
            var edit = new Button { Content = "Edit", MinWidth = 60, Margin = new Thickness(0, 0, 6, 0) };
            edit.Click += (_, _) => EditTask(t, isNew: false);
            right.Children.Add(edit);
            var del = new Button { Content = "Delete", MinWidth = 66 };
            Border row = null!;
            del.Click += (_, _) => AskDelete(row, t);
            right.Children.Add(del);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            row = TaskRow(g);
            _taskList.Children.Add(row);
        }
    }

    private void AskDelete(Border row, UserTask t)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = $"Delete \u201C{t.Name}\u201D? This cannot be undone.", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var yes = new Button { Content = "Delete", MinWidth = 80, Style = (Style)Resources["Theme.Primary"] };
        cancel.Click += (_, _) => ShowTasks();
        yes.Click += (_, _) => { _personal!.Tasks.Delete(t.Id); ShowTasks(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(yes);
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);
        row.Child = g;
    }

    /// <summary>The form for one task, in place of the list. Saved at once with Save task.</summary>
    internal void EditTask(UserTask t, bool isNew)
    {
        if (_taskList == null || _personal == null) return;
        _taskList.Children.Clear();
        if (_taskAdd != null) _taskAdd.Visibility = Visibility.Collapsed;
        var form = new StackPanel();
        form.Children.Add(new TextBlock { Text = isNew ? "New task" : "Edit task", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });

        TextBox Field(string label, string note, string value, string hint, int lines = 1)
        {
            form.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 0) });
            form.Children.Add(Note(note));
            var (view, box) = Hinted(value, hint, label, lines: lines, max: lines > 1 ? 1500 : 200);
            view.Margin = new Thickness(0, 6, 0, 0);
            form.Children.Add(view);
            return box;
        }

        var name = Field("Name", "Short, the way you say it.", t.Name, "e.g. Follow up on Tabby Migration");
        var triggers = Field("Voice triggers", "Phrases that start it. Separate them with commas. Close mishearings still count.",
            string.Join(", ", t.Triggers), "e.g. follow up on tabby migration, tabby follow up");
        form.Children.Add(new TextBlock { Text = "Platform", Margin = new Thickness(0, 8, 0, 0) });
        var platform = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var p in UserTask.Platforms) platform.Items.Add(p.Name);
        platform.SelectedIndex = Math.Max(0, Array.FindIndex(UserTask.Platforms, p => p.Id == t.Platform));
        System.Windows.Automation.AutomationProperties.SetName(platform, "Platform");
        form.Children.Add(platform);
        var contact = Field("Contact", "One person or group, and how to find them.", t.Contact, "e.g. Mahim (WhatsApp chat name) or name@example.com");
        var from = Field("Send from", "Your own email account, for email tasks. Claude opens Chrome as the profile signed in with it.", t.SendFrom, "e.g. you@gmail.com");
        var why = Field("Why", "The goal, in one sentence.", t.Why, "e.g. Get Mahim to confirm the Tabby migration date");
        var soFar = Field("What happened so far", "A short dated brief. Claude adds a line after each run.", t.SoFar,
            "e.g. Dec 20: asked Mahim for the migration date. No reply yet.", lines: 3);
        var steps = Field("Extra steps", "Optional notes or steps, in plain words.", t.Steps, "e.g. Mention the invoice if he asks about costs.", lines: 2);

        var problem = new TextBlock { Foreground = Theme.Brush("Accent"), Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        form.Children.Add(problem);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Save task", MinWidth = 100, Style = (Style)Resources["Theme.Primary"] };
        cancel.Click += (_, _) => ShowTasks();
        save.Click += (_, _) =>
        {
            if (name.Text.Trim().Length == 0) { problem.Text = "Give the task a name."; problem.Visibility = Visibility.Visible; return; }
            t.Name = name.Text.Trim();
            t.Triggers = triggers.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (t.Triggers.Count == 0) t.Triggers.Add(t.Name);
            t.Platform = UserTask.Platforms[Math.Max(0, platform.SelectedIndex)].Id;
            t.Contact = contact.Text.Trim();
            t.SendFrom = from.Text.Trim();
            t.Why = why.Text.Trim();
            t.SoFar = soFar.Text.Trim();
            t.Steps = steps.Text.Trim();
            _personal.Tasks.Save(t);
            ShowTasks();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        form.Children.Add(buttons);
        _taskList.Children.Add(new Border { Padding = new Thickness(18, 14, 18, 14), Child = form });
    }
}
