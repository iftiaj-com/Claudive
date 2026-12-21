using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Claudive.Core;
using Claudive.Core.Camera;

namespace Claudive.App;

/// <summary>Settings > Camera: which camera, a live test, and how the camera and its window behave.</summary>
public sealed partial class SettingsWindow
{
    /// <summary>Cameras for the list; the self-test sets a fixed one so no real camera is asked.</summary>
    internal static Func<Task<List<(string Id, string Name)>>> CameraList { get; set; } = WinCamera.ListAsync;
    /// <summary>The camera the Test button opens; the self-test sets a test card.</summary>
    internal static Func<ICameraSource> CameraForTest { get; set; } = () => new WinCamera();
    /// <summary>The self-test takes a picture of the test view; normally it is kept out of screenshots.</summary>
    internal static bool TestViewCapturable { get; set; }

    /// <summary>Claudive's camera, so a test can turn it off first (two apps cannot share a camera).</summary>
    public CameraHub? Camera { get; init; }

    private ComboBox? _cameraBox;
    private readonly List<string> _cameraIds = [""];
    private TextBlock? _cameraCount, _cameraTestText;
    private Button? _cameraTestButton;
    private Border? _cameraTestFrame;
    private Image? _cameraTestView;
    private WriteableBitmap? _cameraTestBitmap;
    private ICameraSource? _cameraTest;
    private int _cameraTestPending;
    private bool _resetCameraPlace;

    private void BuildCamera()
    {
        Page("Camera", "\uE714");
        Group("Input");
        CameraPicker();
        int off = Math.Max(0, Array.IndexOf(AppSettings.CameraOffChoices, _s.CameraOffSeconds));
        Segments("Turn off after", "\u201COpen the camera\u201D turns it off when unused this long. \u201CKeep the camera on\u201D keeps it on until you turn it off.",
            AppSettings.CameraOffChoices.Select(n => (n >= 60 ? $"{n / 60} min" : $"{n} s", (string?)null)).ToList(), off,
            i => _s.CameraOffSeconds = AppSettings.CameraOffChoices[i]);
        Switch("Camera hotkey", "Turns the camera on, or off when it is on, from any app.", _s.CameraHotkeyOn, v => _s.CameraHotkeyOn = v);
        KeyRow("Camera hotkey keys", "Used when the camera hotkey is on.", _s.CameraHotkey, v => _s.CameraHotkey = v, AppSettings.DefaultCameraHotkey);
        _page.Children.Add(Note("You can also say \u201Copen the camera\u201D, \u201Ckeep the camera on\u201D, \u201Chide the camera\u201D, \u201Cshow the camera\u201D or \u201Cclose the camera\u201D, or use the camera button next to the mic.", new Thickness(4, 8, 0, 0)));

        Group("Pictures");
        Switch("Open the camera when I ask", "When you ask what you hold or how you look, the camera opens and Claude gets a picture. Off: pictures are sent only while the camera is already on.",
            _s.CameraAutoPicture, v => _s.CameraAutoPicture = v);
        int size = Math.Max(0, Array.FindIndex(AppSettings.CameraPictureSizes, x => x.Width == _s.CameraPictureWidth));
        Segments("Picture size", "The picture Claude gets. Larger shows more detail and uses more of your plan: about 200 to 260 tokens a picture for Small, 440 to 590 for Medium, 790 to 1,050 for Large.",
            AppSettings.CameraPictureSizes.Select(x => (x.Name, (string?)x.Note)).ToList(), size,
            i => _s.CameraPictureWidth = AppSettings.CameraPictureSizes[i].Width);

        Group("Window");
        Switch("Show the window", "The floating camera window shows when the camera turns on. Off: the camera works hidden until you say \u201Cshow the camera\u201D.",
            _s.CameraShowWindow, v => _s.CameraShowWindow = v);
        Switch("Mirror view", "The window shows you like a mirror, as in video calls. Claude always gets the real view.", _s.CameraMirror, v => _s.CameraMirror = v);
        var place = new Button { Content = "Put it back", MinWidth = 110 };
        place.Click += (_, _) => { _resetCameraPlace = true; place.Content = "Done"; place.IsEnabled = false; };
        Row("Window position", "Moves the window back to the lower right corner of the screen.", place);
        _apply.Add(() => { if (_resetCameraPlace) { _s.CameraLeft = null; _s.CameraTop = null; } });
        _page.Children.Add(Note("Claude's screenshots never include the camera window or the test view. Your own recordings show the camera window only when Appearance > Show Claudive in screen recordings is on. Pictures are not saved; the log only notes that one was sent.", new Thickness(4, 8, 0, 0)));

        Closed += (_, _) => _ = StopCameraTestAsync();
    }

    /// <summary>The camera choice, how many were found, Look again, and a live test view.</summary>
    private void CameraPicker()
    {
        _cameraBox = new ComboBox { Width = 280 };
        System.Windows.Automation.AutomationProperties.SetName(_cameraBox, "Camera");
        _cameraBox.Items.Add("First camera Windows finds");
        _cameraBox.SelectedIndex = 0;
        if (_s.CameraDevice.Length > 0) { _cameraIds.Add(_s.CameraDevice); _cameraBox.Items.Add("The camera chosen before"); _cameraBox.SelectedIndex = 1; }
        _cameraBox.SelectionChanged += (_, _) => { if (_cameraTest != null) _ = StartCameraTestAsync(); };

        _cameraTestButton = new Button { Content = "Test", MinWidth = 86, Margin = new Thickness(0, 0, 8, 0) };
        _cameraTestButton.Click += async (_, _) => { if (_cameraTest != null) await StopCameraTestAsync(); else await StartCameraTestAsync(); };
        var again = new Button { Content = "Look again", MinWidth = 100 };
        again.Click += async (_, _) => await FillCamerasAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_cameraTestButton);
        buttons.Children.Add(again);

        _cameraTestView = new Image { Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5) };
        _cameraTestFrame = new Border
        {
            Width = 280, Height = 158, Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(6), ClipToBounds = true,
            Background = Brushes.Black, Child = _cameraTestView, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left,
        };
        System.Windows.Automation.AutomationProperties.SetName(_cameraTestFrame, "Camera test view");
        _cameraTestText = new TextBlock { FontSize = 11.5, Foreground = Theme.Brush("Muted"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Text = "Press Test to see the camera here." };

        var right = new StackPanel();
        right.Children.Add(_cameraBox);
        right.Children.Add(buttons);
        right.Children.Add(_cameraTestFrame);
        right.Children.Add(_cameraTestText);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 24, 0) };
        words.Children.Add(new TextBlock { Text = "Camera", FontSize = 13.5 });
        _cameraCount = Note("Looking for cameras\u2026");
        words.Children.Add(_cameraCount);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(words);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        AddRow(g);

        _ = FillCamerasAsync();
        _apply.Add(() => _s.CameraDevice = SelectedCameraId());
    }

    private string SelectedCameraId() => _cameraBox == null ? "" : _cameraIds[Math.Clamp(_cameraBox.SelectedIndex, 0, _cameraIds.Count - 1)];

    /// <summary>Lists the cameras again, keeping the one picked. Two of the same model get a number.</summary>
    private async Task FillCamerasAsync()
    {
        if (_cameraBox == null || _cameraCount == null) return;
        string want = SelectedCameraId();
        List<(string Id, string Name)> cams;
        try { cams = await CameraList(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { cams = []; }
        _cameraIds.RemoveRange(1, _cameraIds.Count - 1);
        while (_cameraBox.Items.Count > 1) _cameraBox.Items.RemoveAt(1);
        foreach (var (id, name) in cams)
        {
            int same = cams.Count(c => c.Name == name);
            int nth = _cameraIds.Skip(1).Count(i => cams.First(c => c.Id == i).Name == name) + 1;
            _cameraIds.Add(id);
            _cameraBox.Items.Add(same > 1 ? $"{name} ({nth})" : name);
        }
        int at = _cameraIds.IndexOf(want);
        if (at < 0) { _cameraIds.Add(want); _cameraBox.Items.Add("The camera chosen before (not plugged in)"); at = _cameraIds.Count - 1; }
        _cameraBox.SelectedIndex = at;
        _cameraCount.Text = cams.Count switch
        {
            0 => "No camera was found. Plug one in and press Look again.",
            1 => "One camera was found. Plug in another and press Look again to see it here.",
            _ => $"{cams.Count} cameras were found. Pick one and press Test to see it.",
        };
    }

    private async Task StartCameraTestAsync()
    {
        await StopCameraTestAsync();
        if (_cameraTestText == null || _cameraTestButton == null || _cameraTestFrame == null) return;
        string note = "";
        if (Camera is { IsOn: true })
        {
            await Camera.TurnOffAsync("off: testing a camera in Settings");
            note = "The camera window was turned off for the test. ";
        }
        KeepOutOfScreenshots(!TestViewCapturable);
        var source = CameraForTest();
        source.FrameArrived += () => ShowTestFrame(source);
        _cameraTestText.Text = note + "Starting\u2026";
        _cameraTestFrame.Visibility = Visibility.Visible;
        _cameraTestButton.Content = "Stop test";
        _cameraTest = source;
        try
        {
            string id = SelectedCameraId();
            await source.StartAsync(id.Length > 0 ? id : null, CancellationToken.None);
            _cameraTestText.Text = note + (_s.CameraMirror ? "The camera works. Shown as a mirror here; Claude gets the real view." : "The camera works. Claude gets this view.");
        }
        catch (CameraException ex)
        {
            _cameraTest = null;
            _cameraTestFrame.Visibility = Visibility.Collapsed;
            _cameraTestButton.Content = "Test";
            _cameraTestText.Text = ex.Message;
            KeepOutOfScreenshots(false);
        }
    }

    private async Task StopCameraTestAsync()
    {
        var source = _cameraTest;
        _cameraTest = null;
        if (source != null)
        {
            try { await source.StopAsync(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        if (_cameraTestFrame != null) _cameraTestFrame.Visibility = Visibility.Collapsed;
        if (_cameraTestButton != null) _cameraTestButton.Content = "Test";
        if (_cameraTestView != null) _cameraTestView.Source = null;
        _cameraTestBitmap = null;
        if (source != null && _cameraTestText != null) _cameraTestText.Text = "Test stopped. The camera is off.";
        if (source != null) KeepOutOfScreenshots(false);
    }

    private void ShowTestFrame(ICameraSource source)
    {
        if (Interlocked.Exchange(ref _cameraTestPending, 1) == 1) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _cameraTestPending, 0);
            if (!ReferenceEquals(source, _cameraTest) || source.Latest is not { } f || _cameraTestView == null) return;
            if (_cameraTestBitmap == null || _cameraTestBitmap.PixelWidth != f.Width || _cameraTestBitmap.PixelHeight != f.Height)
            {
                _cameraTestBitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);
                _cameraTestView.Source = _cameraTestBitmap;
            }
            _cameraTestBitmap.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), f.Bgra, f.Width * 4, 0);
            _cameraTestView.RenderTransform = _s.CameraMirror ? new ScaleTransform(-1, 1) : Transform.Identity;
        });
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    /// <summary>While the test view runs, Settings is kept out of screenshots, like the camera window.</summary>
    private void KeepOutOfScreenshots(bool keepOut)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h != 0) SetWindowDisplayAffinity(h, keepOut ? 0x11u : 0u);
    }

    /// <summary>For the self-test.</summary>
    internal Task TestCameraForTest() => StartCameraTestAsync();
    internal string CameraTestTextForTest => _cameraTestText?.Text ?? "";
    internal List<string> CameraChoicesForTest => _cameraBox?.Items.Cast<string>().ToList() ?? [];
}
