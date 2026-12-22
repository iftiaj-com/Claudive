using System.IO;
using Claudive.Core;
using Xunit;

namespace Claudive.Tests;

public class ModelUpgradeTests
{
    [Theory]
    [InlineData("""{"model":"claude-sonnet-5-5"}""", "claude-sonnet-5-6")]
    [InlineData("""{"model":"claude-opus-5-5"}""", "claude-opus-5-6")]
    [InlineData("""{"model":"claude-haiku-5-5"}""", "claude-haiku-5-5")]
    [InlineData("""{"model":"my-own-model"}""", "my-own-model")]
    public void ASavedModelMovesUpOnce(string json, string expected)
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-model-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, json);
            Assert.Equal(expected, AppSettings.Load(f).Model);
        }
        finally { File.Delete(f); }
    }

    [Theory]
    [InlineData("balanced", "fast")]       // the old default moves to the new one
    [InlineData("deliberate", "deliberate")]
    public void ASavedSpeedMovesOnce(string saved, string expected)
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-speed-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, $$"""{"actionSpeed":"{{saved}}"}""");
            var s = AppSettings.Load(f);
            Assert.Equal(expected, s.ActionSpeed);
            s.SetActionSpeed("balanced");
            s.Save(f);
            Assert.Equal("balanced", AppSettings.Load(f).ActionSpeed); // chosen after the move, so it stays
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void AnOlderModelChosenLaterStays()
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-model-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new AppSettings { Model = "claude-sonnet-5-5" }.Save(f);
            Assert.Equal("claude-sonnet-5-5", AppSettings.Load(f).Model);
        }
        finally { File.Delete(f); }
    }
}
