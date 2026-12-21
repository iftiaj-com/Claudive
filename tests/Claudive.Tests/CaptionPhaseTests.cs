using Claudive.Core;
using Claudive.Core.Voice;
using Xunit;

namespace Claudive.Tests;

public class CaptionPhaseTests
{
    [Fact]
    public void DefaultsKeepTodaysLook()
    {
        var s = new AppSettings();
        Assert.Equal("bottom", s.CaptionPlace);
        Assert.Equal(13.5, s.CaptionFontSize);
        Assert.Equal("#F5F4EF", s.CaptionHex);
        Assert.Equal("orange", s.DrawColor);
        Assert.Equal(10, s.DrawSeconds);
        Assert.True(s.PointerGlow);
    }

    [Fact]
    public void SizeStepsStopAtTheEnds()
    {
        var s = new AppSettings();
        Assert.False(s.StepCaptionSize(-1));
        Assert.True(s.StepCaptionSize(1)); Assert.Equal("large", s.CaptionSize);
        Assert.True(s.StepCaptionSize(1)); Assert.Equal("larger", s.CaptionSize);
        Assert.False(s.StepCaptionSize(1)); Assert.Equal("larger", s.CaptionSize);
    }

    [Fact]
    public void BadValuesAreResetOnLoad()
    {
        string file = Path.Combine(Path.GetTempPath(), "claudive-cap-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{\"CaptionPlace\":\"moon\",\"CaptionSize\":\"huge\",\"CaptionColor\":\"pink\",\"DrawColor\":\"teal\",\"DrawSeconds\":7}");
        try
        {
            var s = AppSettings.Load(file);
            Assert.Equal(("bottom", "normal", "white", "orange", 10), (s.CaptionPlace, s.CaptionSize, s.CaptionColor, s.DrawColor, s.DrawSeconds));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("make the captions bigger", "caption:bigger")]
    [InlineData("Make your text bigger please.", "caption:bigger")]
    [InlineData("smaller captions", "caption:smaller")]
    [InlineData("make the captions yellow", "caption:color:yellow")]
    [InlineData("clear the drawings", "drawings")]
    [InlineData("remove the marks", "drawings")]
    [InlineData("make the text bigger", null)]   // most likely the page in front: goes to Claude
    [InlineData("bigger", null)]
    public void CaptionAndDrawingPhrases(string said, string? key) =>
        Assert.Equal(key, VoiceRouter.AppCommandFor(said));
}
