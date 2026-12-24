using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Claudive.Core.Input;

public enum MouseButton { Left, Right, Middle }

/// <summary>
/// Sends mouse and keyboard input. Every event carries a marker so the safety hooks can tell
/// Claudive's own input from the real user's.
/// </summary>
public sealed class InputDriver
{
    /// <summary>Marker placed in dwExtraInfo of every injected event ("CLDV").</summary>
    public const long Marker = 0x434C4456;

    /// <summary>Time for one cursor glide. 0 jumps at once.</summary>
    public int MoveDurationMs { get; set; } = 160;
    /// <summary>Pause after each small batch of typed characters.</summary>
    public int TypePauseMs { get; set; } = 6;

    /// <summary>Raised with real desktop pixels each time Claudive clicks, for the overlay ripple.</summary>
    public event Action<int, int>? Clicked;

    /// <summary>Shows the click mark for a control that was pressed without the mouse.</summary>
    public void ShowPressed(int x, int y) => Clicked?.Invoke(x, y);

    private static readonly int InputSize = Marshal.SizeOf<Native.INPUT>();

    public (int X, int Y) CursorPosition()
    {
        Native.GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public void MoveTo(int x, int y, CancellationToken ct)
    {
        var (sx, sy) = CursorPosition();
        int duration = MoveDurationMs;
        double dist = Math.Sqrt((x - sx) * (double)(x - sx) + (y - sy) * (double)(y - sy));
        if (duration > 0 && dist > 3)
        {
            // Short hops get a shorter glide so small moves do not feel slow.
            duration = (int)Math.Clamp(duration * Math.Min(1.0, dist / 400.0 + 0.35), 30, duration);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < duration)
            {
                ct.ThrowIfCancellationRequested();
                double t = sw.ElapsedMilliseconds / (double)duration;
                double e = t * t * (3 - 2 * t); // smoothstep
                SendMove((int)Math.Round(sx + (x - sx) * e), (int)Math.Round(sy + (y - sy) * e));
                Thread.Sleep(8);
            }
        }
        ct.ThrowIfCancellationRequested();
        SendMove(x, y);
    }

    public void Click(int x, int y, MouseButton button, int count, IReadOnlyList<ushort> modifiers, CancellationToken ct)
    {
        MoveTo(x, y, ct);
        Thread.Sleep(30);
        var (down, up) = button switch
        {
            MouseButton.Right => (Native.MOUSEEVENTF_RIGHTDOWN, Native.MOUSEEVENTF_RIGHTUP),
            MouseButton.Middle => (Native.MOUSEEVENTF_MIDDLEDOWN, Native.MOUSEEVENTF_MIDDLEUP),
            _ => (Native.MOUSEEVENTF_LEFTDOWN, Native.MOUSEEVENTF_LEFTUP),
        };
        foreach (var m in modifiers) SendKey(m, false);
        try
        {
            Clicked?.Invoke(x, y);
            for (int i = 0; i < Math.Clamp(count, 1, 3); i++)
            {
                ct.ThrowIfCancellationRequested();
                SendMouse(down);
                Thread.Sleep(20);
                SendMouse(up);
                if (i < count - 1) Thread.Sleep(70);
            }
        }
        finally
        {
            foreach (var m in modifiers.Reverse()) SendKey(m, true);
        }
    }

    public void Drag(int x1, int y1, int x2, int y2, CancellationToken ct)
    {
        MoveTo(x1, y1, ct);
        Thread.Sleep(40);
        SendMouse(Native.MOUSEEVENTF_LEFTDOWN);
        try
        {
            Thread.Sleep(80);
            int saved = MoveDurationMs;
            MoveDurationMs = Math.Max(saved, 220); // a drag that jumps is ignored by many apps
            try { MoveTo(x2, y2, ct); }
            finally { MoveDurationMs = saved; }
            Thread.Sleep(80);
        }
        finally
        {
            SendMouse(Native.MOUSEEVENTF_LEFTUP);
        }
    }

    /// <summary>Scrolls in wheel notches. Positive dy scrolls down, positive dx scrolls right.</summary>
    public void Scroll(int x, int y, int dx, int dy, CancellationToken ct)
    {
        MoveTo(x, y, ct);
        Thread.Sleep(30);
        for (int i = 0; i < Math.Abs(dy); i++)
        {
            ct.ThrowIfCancellationRequested();
            SendMouse(Native.MOUSEEVENTF_WHEEL, dy > 0 ? -120 : 120);
            Thread.Sleep(12);
        }
        for (int i = 0; i < Math.Abs(dx); i++)
        {
            ct.ThrowIfCancellationRequested();
            SendMouse(Native.MOUSEEVENTF_HWHEEL, dx > 0 ? 120 : -120);
            Thread.Sleep(12);
        }
    }

    public void TypeText(string text, CancellationToken ct)
    {
        var batch = new List<Native.INPUT>(40);
        void Flush()
        {
            if (batch.Count == 0) return;
            Native.SendInput((uint)batch.Count, batch.ToArray(), InputSize);
            batch.Clear();
            Thread.Sleep(TypePauseMs);
        }

        foreach (char c in text)
        {
            ct.ThrowIfCancellationRequested();
            switch (c)
            {
                case '\r': continue;
                case '\n':
                    Flush();
                    Tap(KeyParser.VK_RETURN);
                    continue;
                case '\t':
                    Flush();
                    Tap(KeyParser.VK_TAB);
                    continue;
            }
            batch.Add(UnicodeInput(c, false));
            batch.Add(UnicodeInput(c, true));
            if (batch.Count >= 32) Flush();
        }
        Flush();
    }

    public void PressChord(KeyChord chord, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var m in chord.Modifiers) SendKey(m, false);
        try
        {
            Thread.Sleep(15);
            SendKey(chord.Key, false);
            Thread.Sleep(25);
            SendKey(chord.Key, true);
        }
        finally
        {
            foreach (var m in chord.Modifiers.Reverse()) SendKey(m, true);
        }
        Thread.Sleep(30);
    }

    /// <summary>Lets go of every modifier and mouse button. Called on stop so nothing stays held down.</summary>
    public void ReleaseAll()
    {
        foreach (ushort vk in new[] { KeyParser.VK_CONTROL, KeyParser.VK_SHIFT, KeyParser.VK_MENU, KeyParser.VK_LWIN })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) SendKey(vk, true);
        if ((GetAsyncKeyState(0x01) & 0x8000) != 0) SendMouse(Native.MOUSEEVENTF_LEFTUP);
        if ((GetAsyncKeyState(0x02) & 0x8000) != 0) SendMouse(Native.MOUSEEVENTF_RIGHTUP);
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private void Tap(ushort vk)
    {
        SendKey(vk, false);
        Thread.Sleep(10);
        SendKey(vk, true);
        Thread.Sleep(10);
    }

    private static void SendMove(int x, int y)
    {
        int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
        var input = new Native.INPUT { type = Native.INPUT_MOUSE };
        input.U.mi = new Native.MOUSEINPUT
        {
            dx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1)),
            dy = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1)),
            dwFlags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK,
            dwExtraInfo = (nint)Marker,
        };
        Native.SendInput(1, [input], InputSize);
    }

    private static void SendMouse(uint flags, int data = 0)
    {
        var input = new Native.INPUT { type = Native.INPUT_MOUSE };
        input.U.mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = unchecked((uint)data), dwExtraInfo = (nint)Marker };
        Native.SendInput(1, [input], InputSize);
    }

    private static void SendKey(ushort vk, bool up)
    {
        var input = new Native.INPUT { type = Native.INPUT_KEYBOARD };
        uint flags = up ? Native.KEYEVENTF_KEYUP : 0;
        if (KeyParser.IsExtended(vk)) flags |= Native.KEYEVENTF_EXTENDEDKEY;
        input.U.ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = flags, dwExtraInfo = (nint)Marker };
        Native.SendInput(1, [input], InputSize);
    }

    private static Native.INPUT UnicodeInput(char c, bool up)
    {
        var input = new Native.INPUT { type = Native.INPUT_KEYBOARD };
        input.U.ki = new Native.KEYBDINPUT
        {
            wScan = c,
            dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0),
            dwExtraInfo = (nint)Marker,
        };
        return input;
    }
}
