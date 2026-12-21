using Claudive.Core;
using Claudive.Core.Camera;
using Claudive.Core.Voice;
using Xunit;

namespace Claudive.Tests;

public class CameraPhaseTests
{
    /// <summary>A stand-in camera: a 64x48 picture, left half red and right half blue.</summary>
    private sealed class FakeCamera : ICameraSource
    {
        public int Starts, Stops;
        public string? Fail;
        public CameraFrame? Latest { get; private set; }
        public event Action? FrameArrived;
        public Task StartAsync(string? device, CancellationToken ct)
        {
            if (Fail != null) throw new CameraException(Fail);
            Devices.Add(device);
            Starts++;
            _ = Task.Run(async () =>
            {
                for (int n = 1; n <= 40 && Starts > Stops; n++)
                {
                    var px = new byte[64 * 48 * 4];
                    for (int y = 0; y < 48; y++)
                        for (int x = 0; x < 64; x++)
                        {
                            int i = (y * 64 + x) * 4;
                            if (x < 32) px[i + 2] = 255; else px[i] = 255;
                        }
                    Latest = new CameraFrame(px, 64, 48, n);
                    FrameArrived?.Invoke();
                    await Task.Delay(20);
                }
            });
            return Task.CompletedTask;
        }
        public Task StopAsync() { Stops++; Latest = null; return Task.CompletedTask; }
        public List<string?> Devices = [];
    }

    [Theory]
    [InlineData("What am I holding?", false, true)]
    [InlineData("look, see that I am holding", false, true)]
    [InlineData("Hey Claude, can you see what's in my hand", false, true)]
    [InlineData("How do I look today?", false, true)]
    [InlineData("What do you see on the camera?", false, true)]
    [InlineData("What is this?", true, true)]                      // camera on: short "this" questions
    [InlineData("What is this?", false, false)]                     // camera off: about the screen
    [InlineData("What is this button on the page?", true, false)]   // names the screen
    [InlineData("Open the camera", false, false)]                   // a command, not a question
    [InlineData("turn off the webcam", true, false)]
    [InlineData("Open the Camera app settings", false, false)]
    [InlineData("Summarize this email", true, false)]
    [InlineData("Open Notepad and type hello", true, false)]
    public void RequestsAboutSeeingAreFound(string text, bool cameraOn, bool expected) =>
        Assert.Equal(expected, CameraIntent.WantsSight(text, cameraOn));

    [Theory]
    [InlineData("open the camera", "camera:open")]
    [InlineData("turn on the webcam", "camera:open")]
    [InlineData("keep the camera on", "camera:keep")]
    [InlineData("camera always on", "camera:keep")]
    [InlineData("hide the camera", "camera:hide")]
    [InlineData("show the camera", "camera:show")]
    [InlineData("turn off the camera", "camera:off")]
    [InlineData("close the camera", "camera:off")]
    [InlineData("Turn the camera off, please.", "camera:off")]
    // Everyday wording, and what the speech model really heard on this PC.
    [InlineData("Per fact,, close the camera.", "camera:off")]
    [InlineData("Perfect, close the camera.", "camera:off")]
    [InlineData("Can you close the camera now", "camera:off")]
    [InlineData("okay thanks, close the camera window", "camera:off")]
    [InlineData("turn the webcam off please", "camera:off")]
    [InlineData("Shut the cam", "camera:off")]
    [InlineData("could you please hide the camera window", "camera:hide")]
    [InlineData("bring back the camera", "camera:show")]
    [InlineData("Alright, open the camera for me", "camera:open")]
    [InlineData("leave the webcam running", "camera:keep")]
    [InlineData("Great, thank you, clear the drawings", "drawings")]
    public void CameraPhrasesActAtOnce(string said, string key) => Assert.Equal(key, VoiceRouter.AppCommandFor(said));

    [Theory]
    [InlineData("close the camera and tell me what you saw")]   // more than a command: Claude
    [InlineData("what does the camera app do")]
    [InlineData("perfect")]
    [InlineData("thank you")]
    public void NotEveryCameraSentenceIsACommand(string said) => Assert.Null(VoiceRouter.AppCommandFor(said));

    [Fact]
    public void ACommandIsNotSentAsAPictureQuestion()
    {
        Assert.False(CameraIntent.WantsSight("Per fact,, close the camera.", true));
        Assert.False(CameraIntent.WantsSight("can you turn off the webcam", true));
        Assert.True(CameraIntent.WantsSight("can you see me", true));
    }

    private static CameraHub Hub(FakeCamera cam, Func<DateTime> now, int offSeconds = 60) =>
        new(new AppSettings { CameraOffSeconds = offSeconds, CameraPictureWidth = 512 }, cam, now, autoTimer: false) { SettleMs = 50 };

    [Fact]
    public void OpenKeepHideShowAndOff()
    {
        var cam = new FakeCamera();
        var t = new DateTime(2026, 12, 20, 10, 0, 0);
        var hub = Hub(cam, () => t);
        int changes = 0;
        hub.Changed += () => changes++;

        Assert.True(hub.OpenAsync(keepOn: false).Result);
        Assert.Equal((CameraMode.Open, true, 1), (hub.Mode, hub.WindowShown, cam.Starts));
        Assert.Equal(60, hub.SecondsLeft);
        hub.SetWindow(false);
        Assert.True(hub.IsOn && !hub.WindowShown);
        hub.SetWindow(true);
        Assert.True(hub.OpenAsync(keepOn: true).Result);              // no second start
        Assert.Equal((CameraMode.KeptOn, 1), (hub.Mode, cam.Starts));
        Assert.Null(hub.SecondsLeft);
        t = t.AddMinutes(10);
        hub.Tick();
        Assert.Equal(CameraMode.KeptOn, hub.Mode);                    // kept on ignores the quiet time
        hub.LetTurnOff();
        t = t.AddSeconds(61);
        hub.Tick();
        SpinWait.SpinUntil(() => hub.Mode == CameraMode.Off, 2000);
        Assert.Equal((CameraMode.Off, false, 1), (hub.Mode, hub.WindowShown, cam.Stops));
        Assert.True(changes >= 6);
    }

    [Fact]
    public void AnOpenedCameraTurnsOffWhenUnused()
    {
        var cam = new FakeCamera();
        var t = new DateTime(2026, 12, 20, 10, 0, 0);
        var hub = Hub(cam, () => t, offSeconds: 30);
        hub.OpenAsync(false).Wait();
        t = t.AddSeconds(29);
        hub.Tick();
        Assert.True(hub.IsOn);
        Assert.Equal(1, hub.SecondsLeft);
        t = t.AddSeconds(2);
        hub.Tick();
        SpinWait.SpinUntil(() => !hub.IsOn, 2000);
        Assert.False(hub.IsOn);
    }

    [Fact]
    public async Task APictureOpensTheCameraWhenAskedAndIsSmall()
    {
        var cam = new FakeCamera();
        var hub = Hub(cam, () => DateTime.Now);
        Assert.Null(await hub.PictureAsync(openIfOff: false));        // off, and not allowed to open
        var lines = new List<string>();
        hub.Activity += lines.Add;
        var jpeg = await hub.PictureAsync(openIfOff: true);
        Assert.NotNull(jpeg);
        Assert.Equal(CameraMode.Open, hub.Mode);
        Assert.Equal(0xFF, jpeg![0]);
        Assert.Equal(0xD8, jpeg[1]);                                    // a JPEG
        Assert.Contains(lines, l => l.StartsWith("camera: picture sent (64x48"));
        Assert.DoesNotContain(lines, l => l.Contains("base64"));
        await hub.TurnOffAsync();
    }

    [Fact]
    public async Task AFailedStartIsExplained()
    {
        var cam = new FakeCamera { Fail = "Another app is using the camera. Close it and try again." };
        var hub = Hub(cam, () => DateTime.Now);
        Assert.False(await hub.OpenAsync(false));
        Assert.Equal(CameraMode.Off, hub.Mode);
        Assert.StartsWith("Another app", hub.Problem);
        Assert.Null(await hub.PictureAsync(openIfOff: true));
    }

    [Fact]
    public void ClaudeGetsTheRealViewAndTheWindowCanMirror()
    {
        var px = new byte[4 * 2 * 4];
        for (int y = 0; y < 2; y++) { int i = y * 16; px[i + 2] = 255; px[i + 12] = 255; } // left red, right blue
        var f = new CameraFrame(px, 4, 2, 1);
        using var real = new System.Drawing.Bitmap(new MemoryStream(CameraHub.ToJpeg(f, 768, mirror: false)));
        using var mirrored = new System.Drawing.Bitmap(new MemoryStream(CameraHub.ToJpeg(f, 768, mirror: true)));
        Assert.True(real.GetPixel(0, 0).R > real.GetPixel(0, 0).B);
        Assert.True(mirrored.GetPixel(0, 0).B > mirrored.GetPixel(0, 0).R);
        var big = new CameraFrame(new byte[1280 * 720 * 4], 1280, 720, 1);
        using var scaled = new System.Drawing.Bitmap(new MemoryStream(CameraHub.ToJpeg(big, 512, mirror: false)));
        Assert.Equal((512, 288), (scaled.Width, scaled.Height));
    }

    [Fact]
    public void CameraSettingsFallBackToDefaults()
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-cam-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, """{"CameraOffSeconds":7,"CameraPictureWidth":99}""");
            var s = AppSettings.Load(f);
            Assert.Equal((60, 768, true), (s.CameraOffSeconds, s.CameraPictureWidth, s.CameraMirror));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task AChangedCameraIsUsedAtOnceAndKeepsItsMode()
    {
        var cam = new FakeCamera();
        var settings = new AppSettings();
        var hub = new CameraHub(settings, cam, autoTimer: false);
        Assert.True(await hub.OpenAsync(keepOn: true));
        settings.CameraDevice = "usb-2";
        await hub.SwitchDeviceAsync();
        Assert.Equal((CameraMode.KeptOn, 2, 1), (hub.Mode, cam.Starts, cam.Stops));
        Assert.Equal(new string?[] { null, "usb-2" }, cam.Devices);

        cam.Fail = "That camera is not plugged in.";
        await hub.SwitchDeviceAsync();
        Assert.Equal((CameraMode.Off, "That camera is not plugged in."), (hub.Mode, hub.Problem));

        await hub.SwitchDeviceAsync();          // off: nothing to switch
        Assert.Equal(2, cam.Stops);
    }

    [Fact]
    public async Task TheWindowCanStartHidden()
    {
        var settings = new AppSettings { CameraShowWindow = false };
        var hub = new CameraHub(settings, new FakeCamera(), autoTimer: false);
        Assert.True(await hub.OpenAsync(keepOn: false));
        Assert.Equal((true, false), (hub.IsOn, hub.WindowShown));
        Assert.True(await hub.OpenAsync(keepOn: false));   // "open the camera" again shows it
        Assert.True(hub.WindowShown);
    }

    [Fact]
    public void NewCameraSettingsHaveSafeDefaults()
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-cam-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, """{"CameraHotkey":"not a key"}""");
            var s = AppSettings.Load(f);
            Assert.Equal((false, "Ctrl + Alt + C", true, true), (s.CameraHotkeyOn, s.CameraHotkey, s.CameraAutoPicture, s.CameraShowWindow));
        }
        finally { File.Delete(f); }
    }
}
