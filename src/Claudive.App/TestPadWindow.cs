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

    public TestPadWindow(string stateFile)
    {
        _stateFile = stateFile;
        Title = "Claudive TestPad";
        Width = 470;
        Height = 330;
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
            secretLength = _secret.Password.Length,
        });
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { File.WriteAllText(_stateFile, json); return; }
            catch (IOException) { Thread.Sleep(20); } // the test may be reading it
        }
    }
}
