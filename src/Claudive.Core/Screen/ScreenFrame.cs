using System.Drawing;

namespace Claudive.Core.Screen;

/// <summary>
/// One monitor as Claude sees it: a real pixel rectangle on the desktop and the scale of the
/// image sent to the model. All mapping between image pixels and real pixels happens here.
/// </summary>
public readonly record struct ScreenFrame(int Index, int Left, int Top, int Width, int Height, double Scale)
{
    public int ImageWidth => Math.Max(1, (int)Math.Round(Width * Scale));
    public int ImageHeight => Math.Max(1, (int)Math.Round(Height * Scale));
    public Rectangle Bounds => new(Left, Top, Width, Height);

    /// <summary>Scale is chosen so the longer image edge is at most maxEdge. Images are never enlarged.</summary>
    public static ScreenFrame Create(int index, Rectangle bounds, int maxEdge)
    {
        int longEdge = Math.Max(bounds.Width, bounds.Height);
        double scale = longEdge <= maxEdge || longEdge == 0 ? 1.0 : (double)maxEdge / longEdge;
        return new ScreenFrame(index, bounds.Left, bounds.Top, bounds.Width, bounds.Height, scale);
    }

    /// <summary>Image pixel to real desktop pixel, clamped to the monitor.</summary>
    public Point ToPhysical(double imageX, double imageY)
    {
        int x = Left + (int)Math.Round(imageX / Scale);
        int y = Top + (int)Math.Round(imageY / Scale);
        return new Point(Math.Clamp(x, Left, Left + Width - 1), Math.Clamp(y, Top, Top + Height - 1));
    }

    /// <summary>Real desktop pixel to image pixel.</summary>
    public Point ToImage(int physicalX, int physicalY) =>
        new((int)Math.Round((physicalX - Left) * Scale), (int)Math.Round((physicalY - Top) * Scale));

    public Rectangle ToImage(Rectangle physical)
    {
        var a = ToImage(physical.Left, physical.Top);
        var b = ToImage(physical.Right, physical.Bottom);
        return Rectangle.FromLTRB(a.X, a.Y, b.X, b.Y);
    }

    public Rectangle ToPhysicalRect(double x1, double y1, double x2, double y2)
    {
        var a = ToPhysical(Math.Min(x1, x2), Math.Min(y1, y2));
        var b = ToPhysical(Math.Max(x1, x2), Math.Max(y1, y2));
        return Rectangle.FromLTRB(a.X, a.Y, Math.Max(b.X, a.X + 1), Math.Max(b.Y, a.Y + 1));
    }
}
