using Claudive.Core.Agent;
using Xunit;

namespace Claudive.Tests;

public class TeachWatchTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    [Fact]
    public void Checks_only_after_work_a_pause_and_a_change()
    {
        Assert.True(TeachWatch.ShouldCheck(true, TimeSpan.FromSeconds(2), Long, 500));
        Assert.False(TeachWatch.ShouldCheck(false, TimeSpan.FromSeconds(2), Long, 500));                 // the user did nothing
        Assert.False(TeachWatch.ShouldCheck(true, TimeSpan.FromSeconds(0.5), Long, 500));                // still drawing
        Assert.False(TeachWatch.ShouldCheck(true, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), 500)); // asked a moment ago
        Assert.False(TeachWatch.ShouldCheck(true, TimeSpan.FromSeconds(2), Long, 10));                   // nothing visible changed
    }

    [Theory]
    [InlineData("WAIT", true)]
    [InlineData("wait.", true)]
    [InlineData("WAIT, still drawing.", true)]
    [InlineData("Nice head! Now draw two triangles on top for the ears.", false)]
    [InlineData("Wait for Paint to open, then pick the pencil from the toolbar at the top.", false)]
    [InlineData("Waiting is fine", false)]
    public void Wait_replies_are_kept_quiet(string text, bool wait) => Assert.Equal(wait, TeachWatch.IsWait(text));

    [Fact]
    public void Lesson_done_marker_is_taken_out()
    {
        string s = "Great cat, you're finished! LESSON DONE";
        Assert.True(TeachWatch.StripDone(ref s));
        Assert.Equal("Great cat, you're finished!", s);
        string t = "Now add the whiskers.";
        Assert.False(TeachWatch.StripDone(ref t));
    }

    [Fact]
    public void Changed_counts_clear_differences_only()
    {
        var a = new byte[1000];
        var b = (byte[])a.Clone();
        for (int i = 0; i < 50; i++) b[i] = 200;  // a stroke
        for (int i = 50; i < 300; i++) b[i] = 5;  // faint noise
        Assert.Equal(50, TeachWatch.Changed(a, b));
        Assert.Equal(int.MaxValue, TeachWatch.Changed(null, b));
    }
}
