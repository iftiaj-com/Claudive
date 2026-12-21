using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Claudive.Core.Screen;

namespace Claudive.Core.Agent;

/// <summary>
/// The rules for following along in teach mode. After a step is given, the screen is checked on
/// this PC once a second, at no cost. Claude is asked to look only when the user has worked on the
/// step (real mouse or key input, a visible change) and has paused for a moment.
/// </summary>
public static class TeachWatch
{
    public const int ThumbWidth = 480, ThumbHeight = 270;
    /// <summary>How many small-picture pixels must change to count as work on the step.</summary>
    public const int MinChangedPixels = 40;
    /// <summary>The user is taken to have paused after this long with no mouse or key input.</summary>
    public static readonly TimeSpan PauseNeeded = TimeSpan.FromSeconds(1.5);
    /// <summary>Checks are at least this far apart, so a busy user is not interrupted all the time.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(5);
    /// <summary>With no work on screen for this long, watching ends.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(10);
    /// <summary>At most this many checks per lesson, to keep usage in bounds.</summary>
    public const int MaxChecks = 40;

    public const string WaitWord = "WAIT";
    public const string DoneMarker = "LESSON DONE";

    /// <summary>Whether Claude should be asked to look now.</summary>
    public static bool ShouldCheck(bool userActed, TimeSpan sinceInput, TimeSpan sinceLastCheck, int changedPixels) =>
        userActed && sinceInput >= PauseNeeded && sinceLastCheck >= MinGap && changedPixels >= MinChangedPixels;

    /// <summary>Claude's answer means "not far enough yet": nothing is shown to the user.</summary>
    public static bool IsWait(string text)
    {
        string t = text.Trim().Trim('.', '!', '"', '\'', '*', ' ');
        if (t.Equals(WaitWord, StringComparison.OrdinalIgnoreCase)) return true;
        // "WAIT, still drawing." is a wait too; a longer sentence that starts with "wait" is a real reply.
        return t.StartsWith(WaitWord, StringComparison.OrdinalIgnoreCase) && t.Length > 4 && !char.IsLetter(t[4])
            && t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 5;
    }

    /// <summary>Takes the lesson-finished marker out of a reply. Returns whether it was there.</summary>
    public static bool StripDone(ref string text)
    {
        var m = Regex.Match(text, @"\s*\[?\s*LESSON\s+DONE\s*\]?\.?\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        text = text[..m.Index].TrimEnd();
        return true;
    }

    /// <summary>The message sent to Claude for a check.</summary>
    public static string CheckRequest(string screenText) =>
        "[mode: teach]\n[watching] Claudive saw the user work on the step you gave and pause. Look at the screen.\n" +
        "- If the step is done, or about 70% done, give the next step now with annotate and say, as before. Start with a few words on how it went, or what to fix first if something is off. Do not ask them to tell you when they are done.\n" +
        "- If they have barely started, reply with only the word WAIT. Call no tools.\n" +
        "- If the whole lesson is finished, say so in a sentence and end your reply with LESSON DONE." +
        (screenText.Length > 0 ? "\n\n[screen]\n" + screenText : "");

    /// <summary>A small grey picture of one monitor, for spotting change.</summary>
    public static byte[] Thumb(Rectangle monitor)
    {
        Bitmap bmp;
        using (Claudive.Core.Screen.OwnWindows.HideForCapture())
            bmp = ScreenCapture.CaptureScaled(monitor, new Size(ThumbWidth, ThumbHeight), highQuality: true);
        using var _ = bmp;
        return Grey(bmp);
    }

    public static byte[] Grey(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            // Row by row: a bitmap from the screen can be stored bottom-up (a negative stride).
            var row = new byte[bmp.Width * 4];
            var grey = new byte[bmp.Width * bmp.Height];
            for (int y = 0; y < bmp.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < bmp.Width; x++)
                {
                    int i = x * 4;
                    grey[y * bmp.Width + x] = (byte)((row[i] * 29 + row[i + 1] * 150 + row[i + 2] * 77) >> 8);
                }
            }
            return grey;
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>How many pixels differ clearly between two pictures of the same size.</summary>
    public static int Changed(byte[]? a, byte[]? b, int threshold = 12)
    {
        if (a == null || b == null || a.Length != b.Length) return int.MaxValue;
        int n = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > threshold) n++;
        return n;
    }
}
