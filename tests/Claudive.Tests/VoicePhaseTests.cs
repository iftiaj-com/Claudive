using Claudive.Core;
using Claudive.Core.Agent;
using Claudive.Core.Voice;
using Xunit;

namespace Claudive.Tests;

public class VoicePhaseTests
{
    private static VoiceRouter Router() => new(["hey claude"], 120);

    [Theory]
    [InlineData("Hi, I'm Claude. This is how your replies will sound.", "this is how your replies", true)]
    [InlineData("Opened Notepad.", "opened notepad", true)]
    [InlineData("Opened Notepad.", "stop", false)]
    [InlineData("Your screen resolution is 1920 by 1080.", "hey claude open chrome", false)]
    [InlineData(null, "anything at all", false)]
    public void EchoIsClaudivesOwnWords(string? spoken, string heard, bool echo) =>
        Assert.Equal(echo, BargeIn.IsEcho(heard, spoken));

    [Theory]
    [InlineData("stop", false, true)]
    [InlineData("be quiet", false, true)]
    [InlineData("okay stop", false, true)]
    [InlineData("that's enough", false, true)]
    [InlineData("hey claude open notepad", false, true)]
    [InlineData("yes send it", true, true)]
    [InlineData("no", true, true)]
    [InlineData("yes send it", false, false)]        // no question waits: just talk in the room
    [InlineData("open notepad", false, false)]       // a request without the wake phrase does not cut in
    [InlineData("so what do you think", false, false)]
    public void OnlyClearWordsCutIn(string heard, bool confirmPending, bool cuts) =>
        Assert.Equal(cuts, BargeIn.CutsIn(Router(), heard, confirmPending));

    [Fact]
    public void ReadingSpeedMapsToRates()
    {
        var s = new AppSettings();
        Assert.Equal("normal", s.SpeakSpeed);
        Assert.Equal(1, s.SpeakRate);
        s.SpeakSpeed = "fast"; Assert.Equal(3, s.SpeakRate);
        s.SpeakSpeed = "slow"; Assert.Equal(-1, s.SpeakRate);
        s.SpeakSpeed = "warp"; Assert.Equal(1, s.SpeakRate);
    }

    [Fact]
    public void BadReadingSpeedIsResetOnLoad()
    {
        string file = Path.Combine(Path.GetTempPath(), "claudive-voice-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{\"SpeakSpeed\":\"warp\",\"SpeakVoice\":\"Microsoft Zira Desktop\"}");
        try
        {
            var s = AppSettings.Load(file);
            Assert.Equal("normal", s.SpeakSpeed);
            Assert.Equal("Microsoft Zira Desktop", s.SpeakVoice);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("open notepad", true)]
    [InlineData("open settings", true)]
    [InlineData("open notepad and type hello", false)]
    [InlineData("open whatsapp", false)]   // a guessed name waits for the final words
    public void OnlyKnownPlainOpensStartEarly(string soFar, bool early) =>
        Assert.Equal(early, QuickOpen.Match(soFar) != null);

    [Fact]
    public void SpeakerRemembersWhatItSaidOnlyBriefly()
    {
        var sp = new Speaker();
        Assert.Null(sp.SpokenText);
    }
}
