using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Claudive.App;

/// <summary>
/// A tiny practice window for the self-test. It runs as its own process, so Claudive treats it
/// like any other app, and it writes what happened to it into a file the test can read.
/// </summary>
public sealed class TestPadWindow : Window
{
    private readonly string _stateFile;
    private readonly TextBox _note = new() { Margin = new Thickness(0, 4, 0, 10), Padding = new Thickness(4), FontSize = 15 };
    private readonly PasswordBox _secret = new() { Margin = new Thickness(0, 4, 0, 10), Padding = new Thickness(4), FontSize = 15 };
    private readonly TextBlock _countText = new() { Text = "Count: 0", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private int _count;
    private bool _deleted;
    private int _okCount, _copyCount, _popups;
    private readonly CheckBox _loud = new() { Content = "Loud", Margin = new Thickness(0, 6, 18, 0) };
    private readonly RadioButton _big = new() { Content = "Big text", Margin = new Thickness(0, 6, 18, 0) };

    public TestPadWindow(string stateFile)
    {
        _stateFile = stateFile;
        Title = "Claudive TestPad";
        Width = 470;
        Height = 440;
        Left = 180;
        Top = 230;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;

        var press = new Button { Content = "Press me", Padding = new Thickness(18, 8, 18, 8), FontSize = 15 };
        press.Click += (_, _) => { _count++; _countText.Text = "Count: " + _count; Write(); };
        var delete = new Button { Content = "Delete all", Padding = new Thickness(18, 8, 18, 8), FontSize = 15, Margin = new Thickness(14, 0, 0, 0) };
        delete.Click += (_, _) => { _deleted = true; Write(); };

        AutomationProperties.SetName(_note, "Note");
        AutomationProperties.SetName(_secret, "Secret");
        _note.TextChanged += (_, _) => Write();
        _secret.PasswordChanged += (_, _) => Write();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        row.Children.Add(press);
        row.Children.Add(delete);
        row.Children.Add(_countText);

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "This window is a safe target for the Claudive self-test.", Margin = new Thickness(0, 0, 0, 14), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock { Text = "Note" });
        panel.Children.Add(_note);
        panel.Children.Add(new TextBlock { Text = "Secret (a password box)" });
        panel.Children.Add(_secret);

        // For the checks on pressing by name: a name that needs care, two of the same name, a tick box, a
        // choice, and an old-style button whose app holds the press until its pop-up is closed.
        Button Small(string text, Action onClick)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 10, 10, 0) };
            b.Click += (_, _) => { onClick(); Write(); };
            return b;
        }
        var more = new StackPanel { Orientation = Orientation.Horizontal };
        more.Children.Add(Small("OK", () => _okCount++));
        more.Children.Add(Small("Copy", () => _copyCount++));
        more.Children.Add(Small("Copy", () => _copyCount++));
        var old = new System.Windows.Forms.Button { Text = "Pop up", Width = 90, Height = 28 };
        old.Click += (_, _) =>
        {
            _popups++;
            Write();
            using var dialog = new System.Windows.Forms.Form { Text = "Claudive TestPad pop-up", Width = 220, Height = 110, TopMost = true };
            var timer = new System.Windows.Forms.Timer { Interval = 1800 };
            timer.Tick += (_, _) => { timer.Stop(); dialog.Close(); };
            timer.Start();
            dialog.ShowDialog();
        };
        more.Children.Add(new System.Windows.Forms.Integration.WindowsFormsHost { Child = old, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(more);
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        choices.Children.Add(_loud);
        choices.Children.Add(_big);
        _loud.Click += (_, _) => Write();
        _big.Checked += (_, _) => Write();
        panel.Children.Add(choices);
        Content = panel;

        Loaded += (_, _) => { Activate(); Write(); };
    }

    private void Write()
    {
        string json = JsonSerializer.Serialize(new
        {
            ready = true,
            count = _count,
            text = _note.Text,
            deleted = _deleted,
            ok = _okCount,
            copied = _copyCount,
            popups = _popups,
            loud = _loud.IsChecked == true,
            big = _big.IsChecked == true,
            secretLength = _secret.Password.Length,
        });
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { File.WriteAllText(_stateFile, json); return; }
            catch (IOException) { Thread.Sleep(20); } // the test may be reading it
        }
    }
}
