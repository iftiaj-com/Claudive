using Claudive.Core.Agent;
using Xunit;
namespace Claudive.Tests;
public class TeachThumbProbe
{
    [Fact]
    public void Thumb_of_the_main_screen_works()
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var t = TeachWatch.Thumb(b);
        Assert.Equal(TeachWatch.ThumbWidth * TeachWatch.ThumbHeight, t.Length);
    }
}
