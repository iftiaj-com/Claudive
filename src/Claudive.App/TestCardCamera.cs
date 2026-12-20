using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Claudive.Core.Camera;

namespace Claudive.App;

/// <summary>
/// A stand-in camera for the self-test and live tests: a drawn card ("CLAUDIVE 42" over a red
/// apple shape on a desk-like color) at 15 frames a second. The real webcam is never used by tests.
/// </summary>
public sealed class TestCardCamera : ICameraSource
{
    private CancellationTokenSource? _run;
    private long _number;
    public CameraFrame? Latest { get; private set; }
    public event Action? FrameArrived;
    public int Starts { get; private set; }

    public Task StartAsync(string? device, CancellationToken ct)
    {
        Starts++;
        _run?.Cancel();
        var run = _run = new CancellationTokenSource();
        var card = Draw();
        _ = Task.Run(async () =>
        {
            while (!run.IsCancellationRequested)
            {
                Latest = card with { Number = Interlocked.Increment(ref _number) };
                FrameArrived?.Invoke();
                try { await Task.Delay(66, run.Token); } catch (OperationCanceledException) { break; }
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        _run?.Cancel();
        Latest = null;
        return Task.CompletedTask;
    }

    private static CameraFrame Draw()
    {
        const int w = 640, h = 480;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(0x9C, 0x7A, 0x55));
            using var card = new SolidBrush(Color.WhiteSmoke);
            g.FillRectangle(card, 150, 70, 340, 340);
            using var apple = new SolidBrush(Color.FromArgb(0xC8, 0x22, 0x22));
            g.FillEllipse(apple, 250, 120, 140, 130);
            using var leaf = new SolidBrush(Color.FromArgb(0x3A, 0x8C, 0x2E));
            g.FillEllipse(leaf, 318, 98, 40, 22);
            using var font = new Font("Segoe UI", 34, FontStyle.Bold);
            using var ink = new SolidBrush(Color.FromArgb(0x20, 0x20, 0x20));
            var text = "CLAUDIVE 42";
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, ink, 320 - size.Width / 2, 290);
        }
        var bytes = new byte[w * h * 4];
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try { for (int y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * w * 4, w * 4); }
        finally { bmp.UnlockBits(data); }
        return new CameraFrame(bytes, w, h, 0);
    }
}
