using System.Windows;
using System.Windows.Controls;
using Claudive.Core;

namespace Claudive.App;

/// <summary>Settings > Brain > Camera.</summary>
public sealed partial class SettingsWindow
{
    /// <summary>Cameras for the list; the self-test sets a fixed one so no real camera is asked.</summary>
    internal static Func<Task<List<(string Id, string Name)>>> CameraList { get; set; } = WinCamera.ListAsync;

    private void CameraGroup()
    {
        Group("Camera");
        var box = new ComboBox { Width = 240 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Camera");
        var ids = new List<string> { "" };
        box.Items.Add("First camera Windows finds");
        box.SelectedIndex = 0;
        if (_s.CameraDevice.Length > 0) { ids.Add(_s.CameraDevice); box.Items.Add("The camera chosen before"); box.SelectedIndex = 1; }
        Row("Camera", "Say \u201Copen the camera\u201D, or use the camera button next to the mic. Claude gets a still picture when you ask about what you hold, never video.", box);
        _ = FillCamerasAsync(box, ids);
        _apply.Add(() => _s.CameraDevice = ids[Math.Clamp(box.SelectedIndex, 0, ids.Count - 1)]);

        int off = Math.Max(0, Array.IndexOf(AppSettings.CameraOffChoices, _s.CameraOffSeconds));
        Segments("Turn off after", "An opened camera turns off when unused this long. \u201CKeep the camera on\u201D keeps it until you turn it off.",
            AppSettings.CameraOffChoices.Select(n => (n >= 60 ? $"{n / 60} min" : $"{n} s", (string?)null)).ToList(), off,
            i => _s.CameraOffSeconds = AppSettings.CameraOffChoices[i]);
        int size = Math.Max(0, Array.FindIndex(AppSettings.CameraPictureSizes, x => x.Width == _s.CameraPictureWidth));
        Segments("Picture size", "The picture Claude gets. Larger shows more detail and uses more of your plan: about 200 to 260 tokens a picture for Small, 440 to 590 for Medium, 790 to 1,050 for Large.",
            AppSettings.CameraPictureSizes.Select(x => (x.Name, (string?)x.Note)).ToList(), size,
            i => _s.CameraPictureWidth = AppSettings.CameraPictureSizes[i].Width);
        Switch("Mirror view", "The window shows you like a mirror, as in video calls. Claude always gets the real view.", _s.CameraMirror, v => _s.CameraMirror = v);
        _page.Children.Add(Note("The camera window is never in screenshots. Pictures are not saved; the log only notes that one was sent.", new Thickness(4, 8, 0, 0)));
    }

    private async Task FillCamerasAsync(ComboBox box, List<string> ids)
    {
        var cams = await CameraList();
        string want = ids.Count > 1 ? ids[1] : "";
        if (ids.Count > 1) { ids.RemoveAt(1); box.Items.RemoveAt(1); }
        foreach (var (id, name) in cams) { ids.Add(id); box.Items.Add(name); }
        int at = want.Length > 0 ? ids.IndexOf(want) : 0;
        if (want.Length > 0 && at < 0) { ids.Add(want); box.Items.Add("The camera chosen before (not found now)"); at = ids.Count - 1; }
        box.SelectedIndex = Math.Max(0, at);
    }
}
