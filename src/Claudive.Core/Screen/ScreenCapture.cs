using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace Claudive.Core.Screen;

/// <summary>Screen capture through GDI. Windows marked "exclude from capture" (Claudive's own) do not show up.</summary>
public static class ScreenCapture
{
    public static IReadOnlyList<Rectangle> MonitorBounds()
    {
        var screens = WinForms.Screen.AllScreens;
        // Primary first, then left to right, so screen 1 is always the main one.
        return screens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.Left).Select(s => s.Bounds).ToList();
    }

    /// <summary>Grabs a desktop rectangle and scales it to the wanted size in one pass.</summary>
    public static Bitmap CaptureScaled(Rectangle src, Size dst, bool highQuality = true)
    {
        nint screenDc = Native.GetDC(0);
        nint memDc = Native.CreateCompatibleDC(screenDc);
        nint hBmp = Native.CreateCompatibleBitmap(screenDc, dst.Width, dst.Height);
        nint old = Native.SelectObject(memDc, hBmp);
        try
        {
            Native.SetStretchBltMode(memDc, highQuality ? Native.HALFTONE : Native.COLORONCOLOR);
            Native.SetBrushOrgEx(memDc, 0, 0, 0);
            Native.StretchBlt(memDc, 0, 0, dst.Width, dst.Height, screenDc, src.X, src.Y, src.Width, src.Height,
                Native.SRCCOPY | Native.CAPTUREBLT);
            Native.SelectObject(memDc, old);
            return Image.FromHbitmap(hBmp);
        }
        finally
        {
            Native.DeleteObject(hBmp);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(0, screenDc);
        }
    }

    public static Bitmap Capture(ScreenFrame frame) =>
        CaptureScaled(frame.Bounds, new Size(frame.ImageWidth, frame.ImageHeight));

    /// <summary>Paints over areas that must never reach the model (blocked apps).</summary>
    public static void Blackout(Bitmap bmp, IEnumerable<Rectangle> imageRects)
    {
        using var g = Graphics.FromImage(bmp);
        using var brush = new SolidBrush(Color.FromArgb(24, 24, 24));
        using var pen = new Pen(Color.FromArgb(90, 90, 90), 2);
        foreach (var r in imageRects)
        {
            var c = Rectangle.Intersect(r, new Rectangle(0, 0, bmp.Width, bmp.Height));
            if (c.Width <= 0 || c.Height <= 0) continue;
            g.FillRectangle(brush, c);
            g.DrawRectangle(pen, c);
        }
    }

    public static byte[] ToJpeg(Bitmap bmp, int quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
        using var ms = new MemoryStream();
        bmp.Save(ms, codec, ep);
        return ms.ToArray();
    }

    // ---- settle detection ----

    private static readonly Size ThumbSize = new(96, 54);

    /// <summary>A tiny copy of the screen used only to tell whether it is still changing.</summary>
    public static byte[] Thumb(Rectangle src)
    {
        using var bmp = CaptureScaled(src, ThumbSize, highQuality: false);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            // GDI bitmaps are often stored bottom-up. Then the stride is negative and Scan0 is the last row in memory.
            int stride = Math.Abs(data.Stride);
            var buf = new byte[stride * data.Height];
            nint start = data.Stride < 0 ? data.Scan0 + data.Stride * (data.Height - 1) : data.Scan0;
            Marshal.Copy(start, buf, 0, buf.Length);
            return buf;
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>Share of pixels (0 to 1) that changed clearly between two thumbs.</summary>
    public static double Difference(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 1;
        int changed = 0, pixels = a.Length / 4;
        for (int i = 0; i < a.Length; i += 4)
        {
            int d = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
            if (d > 36) changed++;
        }
        return (double)changed / pixels;
    }

    /// <summary>
    /// The part of the screen that changed between two thumbs, in desktop pixels, or null when
    /// almost nothing changed. Small changes such as a few typed letters may not show.
    /// </summary>
    public static Rectangle? ChangedArea(byte[] a, byte[] b, Rectangle bounds)
    {
        if (a.Length != b.Length || a.Length == 0) return bounds;
        int w = ThumbSize.Width, h = a.Length / 4 / w;
        int minX = w, minY = h, maxX = -1, maxY = -1, changed = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                int d = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
                if (d <= 36) continue;
                changed++;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        if (changed < 3) return null;
        double sx = (double)bounds.Width / w, sy = (double)bounds.Height / h;
        return Rectangle.FromLTRB(bounds.Left + (int)(minX * sx), bounds.Top + (int)(minY * sy),
            bounds.Left + (int)Math.Ceiling((maxX + 1) * sx), bounds.Top + (int)Math.Ceiling((maxY + 1) * sy));
    }

    /// <summary>
    /// Waits until the screen stops changing, instead of sleeping a fixed time.
    /// Returns the milliseconds waited.
    /// </summary>
    public static async Task<int> WaitForSettleAsync(Rectangle bounds, int minMs, int maxMs, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(minMs, ct).ConfigureAwait(false);
        var prev = Thumb(bounds);
        while (sw.ElapsedMilliseconds < maxMs)
        {
            await Task.Delay(70, ct).ConfigureAwait(false);
            var cur = Thumb(bounds);
            if (Difference(prev, cur) < 0.004) break;
            prev = cur;
        }
        return (int)sw.ElapsedMilliseconds;
    }
}
