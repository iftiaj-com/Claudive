using System.Drawing;
using Claudive.Core;
using Claudive.Core.Safety;
using Claudive.Core.Screen;
using Xunit;

namespace Claudive.Tests;

public class BrainPhaseTests
{
    private static AppSettings Load(string json)
    {
        string file = Path.Combine(Path.GetTempPath(), "claudive-brain-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, json);
        try { return AppSettings.Load(file); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ActionSpeedDefaultsToFastAndSetsTheRest()
    {
        var s = Load("{}");
        Assert.Equal("fast", s.ActionSpeed);
        Assert.Equal("fast", new AppSettings().Speed.Id);
        Assert.Equal(960, s.ScreenshotMaxEdge);
        Assert.Equal(60, s.CursorMoveMs);

        s.SetActionSpeed("balanced");
        Assert.Equal(1280, s.ScreenshotMaxEdge);
        Assert.Equal(160, s.CursorMoveMs);
        s.SetActionSpeed("fast");
        Assert.Equal(960, s.ScreenshotMaxEdge);
        Assert.Equal(60, s.CursorMoveMs);
        s.SetActionSpeed("deliberate");
        Assert.Equal(1600, s.ScreenshotMaxEdge);
        Assert.Equal(350, s.CursorMoveMs);
        s.SetActionSpeed("warp");
        Assert.Equal("fast", s.ActionSpeed);
    }

    [Theory]
    [InlineData(960, "fast")]
    [InlineData(1280, "fast")] // Balanced was the old default, so it moves to the new one
    [InlineData(1600, "deliberate")]
    public void OldScreenshotSizeBecomesTheNearestSpeed(int edge, string speed)
    {
        var s = Load($$"""{ "screenshotMaxEdge": {{edge}} }""");
        Assert.Equal(speed, s.ActionSpeed);
    }

    [Fact]
    public void ASavedSpeedWinsOverAnOldScreenshotSize()
    {
        var s = Load("""{ "screenshotMaxEdge": 1600, "actionSpeed": "fast" }""");
        Assert.Equal("fast", s.ActionSpeed);
        Assert.Equal(960, s.ScreenshotMaxEdge);
    }

    [Fact]
    public void SpeedSwitchesThatAreCoreStayOn()
    {
        var s = Load("""{ "attachScreenToCommand": false, "quickOpen": false }""");
        Assert.True(s.AttachScreenToCommand);
        Assert.True(s.QuickOpen);
    }

    [Fact]
    public void SafetyDefaultsAndLimits()
    {
        var s = Load("{}");
        Assert.Equal("ask", s.BeforeSending);
        Assert.Equal(3, s.CountdownSeconds);
        Assert.True(s.AlwaysAskDelete);
        Assert.Equal("say", s.AfterTakeover);

        s = Load("""{ "beforeSending": "COUNTDOWN", "countdownSeconds": 99, "afterTakeover": "idle" }""");
        Assert.Equal("countdown", s.BeforeSending);
        Assert.Equal(5, s.CountdownSeconds);
        Assert.Equal("idle", s.AfterTakeover);
        Assert.Equal(2, Load("""{ "countdownSeconds": 0 }""").CountdownSeconds);
        Assert.Equal("ask", Load("""{ "beforeSending": "yolo" }""").BeforeSending);
    }

    [Theory]
    [InlineData("send", RiskKind.Send)]
    [InlineData("Delete", RiskKind.Delete)]
    [InlineData("pay", RiskKind.Buy)]
    [InlineData("install", RiskKind.Install)]
    [InlineData(null, RiskKind.Other)]
    [InlineData("whatever", RiskKind.Other)]
    public void ConfirmKinds(string? kind, RiskKind expected) => Assert.Equal(expected, ConfirmPolicy.Parse(kind));

    [Theory]
    [InlineData("Send", RiskKind.Send)]
    [InlineData("Reply all", RiskKind.Send)]
    [InlineData("Delete message", RiskKind.Delete)]
    [InlineData("Remove", RiskKind.Delete)]
    [InlineData("Pay and send", RiskKind.Buy)]
    [InlineData("Place order", RiskKind.Buy)]
    [InlineData("Install", RiskKind.Install)]
    [InlineData("Open", RiskKind.Other)]
    public void LabelKinds(string label, RiskKind expected) => Assert.Equal(expected, ConfirmPolicy.OfLabel(label));

    [Fact]
    public void OnlySendingAndOptionallyDeletingCountDown()
    {
        var s = new AppSettings();
        foreach (RiskKind k in Enum.GetValues<RiskKind>()) Assert.False(ConfirmPolicy.UseCountdown(s, k)); // Ask me: everything asks

        s.BeforeSending = "countdown";
        Assert.True(ConfirmPolicy.UseCountdown(s, RiskKind.Send));
        Assert.False(ConfirmPolicy.UseCountdown(s, RiskKind.Delete));   // still asks by default
        Assert.False(ConfirmPolicy.UseCountdown(s, RiskKind.Buy));
        Assert.False(ConfirmPolicy.UseCountdown(s, RiskKind.Install));
        Assert.False(ConfirmPolicy.UseCountdown(s, RiskKind.Other));

        s.AlwaysAskDelete = false;
        Assert.True(ConfirmPolicy.UseCountdown(s, RiskKind.Delete));
        Assert.False(ConfirmPolicy.UseCountdown(s, RiskKind.Buy));       // money always asks
    }

    private static byte[] Thumb(Action<byte[]>? paint = null)
    {
        var b = new byte[96 * 54 * 4];
        paint?.Invoke(b);
        return b;
    }

    [Fact]
    public void ChangedAreaFindsWhereTheScreenChanged()
    {
        var bounds = new Rectangle(0, 0, 1920, 1080);
        var before = Thumb();
        Assert.Null(ScreenCapture.ChangedArea(before, Thumb(), bounds));

        // Paint a block at thumb cells x 48..57, y 10..19: the right half, near the top.
        var after = Thumb(b =>
        {
            for (int y = 10; y < 20; y++)
                for (int x = 48; x < 58; x++) { int i = (y * 96 + x) * 4; b[i] = b[i + 1] = b[i + 2] = 200; }
        });
        var area = ScreenCapture.ChangedArea(before, after, bounds)!.Value;
        Assert.Equal(960, area.Left);
        Assert.Equal(200, area.Top);
        Assert.Equal(1160, area.Right);
        Assert.Equal(400, area.Bottom);
    }
}
