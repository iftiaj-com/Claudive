using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Claudive.App;

/// <summary>
/// The practice window for the speed benchmark. It runs as its own process, shows one scene, and
/// writes what happened, with times, to a file. The same seed always shows the same content, so
/// every model gets the same task.
/// </summary>
public sealed class BenchPadWindow : Window
{
    public const string PadTitle = "Claudive Speed Test";
    public const int GridSize = 14, GridTargets = 10;

    private static readonly string[] People = ["Maya", "Oscar", "Lena", "Ravi", "Nora", "Theo", "Ines", "Hugo"];
    private static readonly string[] Cities = ["Lisbon", "Dhaka", "Oslo", "Quito", "Cairo", "Perth", "Kyoto", "Turin"];
    private static readonly string[] Items = ["Pencils", "Notebooks", "Staplers", "Folders", "Markers", "Envelopes", "Rulers"];

    private readonly string _stateFile;
    private readonly List<long> _shown = [];
    private readonly List<long> _hits = [];
    private readonly List<int[]> _cells = [];
    private int _misses;
    private bool _done;
    private long _doneAt;

    public sealed record Puzzle(string Person, string City, string Code, (string Item, int Count)[] Stock, string Lowest);

    public static Puzzle For(int seed)
    {
        var r = new Random(seed * 7919 + 17);
        var counts = Enumerable.Range(20, 70).OrderBy(_ => r.Next()).Take(Items.Length).ToArray();
        var stock = Items.OrderBy(_ => r.Next()).Zip(counts, (i, c) => (i, c)).ToArray();
        return new(People[r.Next(People.Length)], Cities[r.Next(Cities.Length)],
            $"{(char)('A' + r.Next(8))}{(char)('P' + r.Next(8))}{r.Next(2000, 9999)}", stock, stock.MinBy(s => s.Item2).i);
    }

    public BenchPadWindow(string stateFile, string scene, int seed)
    {
        _stateFile = stateFile;
        Title = PadTitle;
        Left = 160;
        Top = 200;
        Width = 580;
        Height = 590;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        FontSize = 16;
        var c = For(seed);
        Content = scene switch
        {
            "read" => ReadScene(c),
            "click" => ClickScene(),
            "form" => FormScene(c),
            "steps" => StepsScene(c),
            "grid" => GridScene(seed),
            _ => throw new ArgumentException("unknown scene " + scene),
        };
        Loaded += (_, _) => { Activate(); Write(); };
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void Finish(bool ok)
    {
        if (!ok) { _misses++; Write(); return; }
        if (!_done) { _done = true; _doneAt = Now; }
        Write();
    }

    private static StackPanel Page(string title)
    {
        var p = new StackPanel { Margin = new Thickness(28) };
        p.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        return p;
    }

    private static Button Btn(string text) =>
        new() { Content = text, Padding = new Thickness(20, 8, 20, 8), Margin = new Thickness(0, 14, 12, 0), HorizontalAlignment = HorizontalAlignment.Left };

    private static TextBox Field(Panel into, string label)
    {
        into.Children.Add(new TextBlock { Text = label });
        var box = new TextBox { Padding = new Thickness(5), Margin = new Thickness(0, 3, 0, 12), Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(box, label);
        into.Children.Add(box);
        return box;
    }

    private UIElement ReadScene(Puzzle c)
    {
        var p = Page("Stock list");
        foreach (var (item, count) in c.Stock)
        {
            var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5), Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
            var n = new TextBlock { Text = count.ToString() };
            DockPanel.SetDock(n, Dock.Right);
            row.Children.Add(n);
            row.Children.Add(new TextBlock { Text = item });
            p.Children.Add(row);
        }
        return p;
    }

    private UIElement ClickScene()
    {
        var p = Page("Pick a color");
        foreach (var name in new[] { "Red", "Green", "Blue", "Yellow" })
        {
            var b = Btn(name);
            b.Click += (_, _) => { if (name == "Green") b.Content = "Green picked"; Finish(name == "Green"); };
            p.Children.Add(b);
        }
        return p;
    }

    private UIElement FormScene(Puzzle c)
    {
        var p = Page("Guest card");
        var name = Field(p, "Name");
        var city = Field(p, "City");
        var window = new RadioButton { Content = "Window seat", Margin = new Thickness(0, 4, 0, 4) };
        var aisle = new RadioButton { Content = "Aisle seat", Margin = new Thickness(0, 4, 0, 10) };
        var veg = new CheckBox { Content = "Vegetarian meal" };
        var save = Btn("Save card");
        var status = new TextBlock { Margin = new Thickness(0, 14, 0, 0) };
        save.Click += (_, _) =>
        {
            bool ok = name.Text.Trim() == c.Person && city.Text.Trim() == c.City && window.IsChecked == true && veg.IsChecked == true;
            status.Text = ok ? "Card saved." : "Something is missing or wrong.";
            Finish(ok);
        };
        foreach (UIElement e in new UIElement[] { window, aisle, veg, save, status }) p.Children.Add(e);
        return p;
    }

    /// <summary>The code shows only after the first click, so it cannot be done in one go.</summary>
    private UIElement StepsScene(Puzzle c)
    {
        var host = new ContentControl();
        var first = Page("Step 1 of 3");
        first.Children.Add(new TextBlock { Text = "Press the button to see the code." });
        var show = Btn("Show code");
        first.Children.Add(show);
        show.Click += (_, _) =>
        {
            var second = Page("Step 2 of 3");
            second.Children.Add(new TextBlock { Text = "The code is " + c.Code, FontSize = 20 });
            second.Children.Add(new TextBlock { Text = "It is not shown on the next page." });
            var next = Btn("Next page");
            second.Children.Add(next);
            next.Click += (_, _) =>
            {
                var third = Page("Step 3 of 3");
                var box = Field(third, "Code");
                var check = Btn("Check code");
                var status = new TextBlock { Margin = new Thickness(0, 14, 0, 0) };
                check.Click += (_, _) =>
                {
                    bool ok = box.Text.Trim().Equals(c.Code, StringComparison.OrdinalIgnoreCase);
                    status.Text = ok ? "Correct. All done." : "Not the right code.";
                    Finish(ok);
                };
                third.Children.Add(check);
                third.Children.Add(status);
                host.Content = third;
            };
            host.Content = second;
        };
        host.Content = first;
        return host;
    }

    /// <summary>A blue square that moves when it is clicked. It is drawn, not a control, so it has to be found by sight.</summary>
    private UIElement GridScene(int seed)
    {
        const double cell = 34;
        var r = new Random(seed * 104729 + 5);
        var p = new StackPanel { Margin = new Thickness(28, 12, 0, 0) };
        var info = new TextBlock { Text = $"Clicked 0 of {GridTargets}", Margin = new Thickness(0, 0, 0, 8) };
        var canvas = new Canvas { Width = cell * GridSize, Height = cell * GridSize, Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1d, 0x26)), HorizontalAlignment = HorizontalAlignment.Left };
        var line = new SolidColorBrush(Color.FromRgb(0x4b, 0x60, 0x7c));
        for (int i = 0; i <= GridSize; i++)
        {
            canvas.Children.Add(new System.Windows.Shapes.Line { X1 = i * cell, X2 = i * cell, Y2 = cell * GridSize, Stroke = line });
            canvas.Children.Add(new System.Windows.Shapes.Line { Y1 = i * cell, Y2 = i * cell, X2 = cell * GridSize, Stroke = line });
        }
        var square = new System.Windows.Shapes.Rectangle { Width = cell - 2, Height = cell - 2, Fill = new SolidColorBrush(Color.FromRgb(0x3b, 0x9b, 0xff)) };
        canvas.Children.Add(square);
        int cx = -1, cy = -1;
        void Next()
        {
            int nx, ny;
            do { nx = r.Next(GridSize); ny = r.Next(GridSize); } while (Math.Abs(nx - cx) + Math.Abs(ny - cy) < 4);
            (cx, cy) = (nx, ny);
            Canvas.SetLeft(square, cx * cell + 1);
            Canvas.SetTop(square, cy * cell + 1);
            _cells.Add([cx, cy]);
            _shown.Add(Now);
        }
        Next();
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (_done) return;
            var at = e.GetPosition(canvas);
            if ((int)(at.X / cell) != cx || (int)(at.Y / cell) != cy) { Finish(false); return; }
            _hits.Add(Now);
            if (_hits.Count >= GridTargets)
            {
                square.Visibility = Visibility.Hidden;
                info.Text = "Finished";
                Finish(true);
                return;
            }
            info.Text = $"Clicked {_hits.Count} of {GridTargets}";
            Next();
            Write();
        };
        p.Children.Add(info);
        p.Children.Add(canvas);
        return p;
    }

    private void Write()
    {
        string json = JsonSerializer.Serialize(new { ready = true, done = _done, doneAt = _doneAt, misses = _misses, shown = _shown, hits = _hits, cells = _cells });
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { File.WriteAllText(_stateFile, json); return; }
            catch (IOException) { Thread.Sleep(10); } // the runner may be reading it
        }
    }
}
