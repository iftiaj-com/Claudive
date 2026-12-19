using System.Runtime.InteropServices;
using Claudive.Core.Input;

namespace Claudive.Core.Safety;

/// <summary>
/// Low-level mouse and keyboard hooks. They tell the real user's input apart from Claudive's
/// own, so the user always wins: moving the mouse pauses Claude, and Esc twice stops it.
/// Install() must be called on a thread with a message loop (the UI thread).
/// </summary>
public sealed class InputHooks : IDisposable
{
    /// <summary>The real user touched the mouse or keyboard while <see cref="WatchUser"/> was on.</summary>
    public event Action? UserActivity;
    /// <summary>Esc was pressed twice quickly.</summary>
    public event Action? DoubleEscape;
    /// <summary>Push-to-talk key went down (true) or up (false).</summary>
    public event Action<bool>? PushToTalk;

    /// <summary>Only raise <see cref="UserActivity"/> while Claude is sending input.</summary>
    public volatile bool WatchUser;
    /// <summary>Virtual-key code of the push-to-talk key. 0 turns it off.</summary>
    public volatile int PushToTalkVk;

    private nint _kbHook, _mouseHook;
    private Native.HookProc? _kbProc, _mouseProc; // kept in fields so the GC does not collect them
    private long _lastEscTicks;
    private bool _pttDown;
    private Native.POINT _moveAnchor;
    private long _moveAnchorTicks;

    public void Install()
    {
        if (_kbHook != 0) return;
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
        nint module = Native.GetModuleHandle(null);
        _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, module, 0);
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
    }

    private static bool IsOurs(uint flags, uint injectedBit, nuint extra) =>
        (flags & injectedBit) != 0 || extra == (nuint)InputDriver.Marker;

    private nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            bool down = wParam == Native.WM_KEYDOWN || wParam == Native.WM_SYSKEYDOWN;
            bool up = wParam == Native.WM_KEYUP || wParam == Native.WM_SYSKEYUP;

            if (!IsOurs(k.flags, Native.LLKHF_INJECTED, k.dwExtraInfo))
            {
                int ptt = PushToTalkVk;
                if (ptt != 0 && k.vkCode == ptt)
                {
                    if (down && !_pttDown) { _pttDown = true; Raise(() => PushToTalk?.Invoke(true)); }
                    else if (up && _pttDown) { _pttDown = false; Raise(() => PushToTalk?.Invoke(false)); }
                    return 1; // the key is ours while push-to-talk is on; other apps do not see it
                }

                if (down && k.vkCode == KeyParser.VK_ESCAPE)
                {
                    long now = Environment.TickCount64;
                    if (now - _lastEscTicks < 600) { _lastEscTicks = 0; Raise(() => DoubleEscape?.Invoke()); }
                    else _lastEscTicks = now;
                }

                if (down && WatchUser) Raise(() => UserActivity?.Invoke());
            }
        }
        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && WatchUser)
        {
            var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if (!IsOurs(m.flags, Native.LLMHF_INJECTED, m.dwExtraInfo))
            {
                if (wParam == Native.WM_MOUSEMOVE)
                {
                    // Small jitters (a bumped desk) are ignored. A clear move counts.
                    long now = Environment.TickCount64;
                    if (now - _moveAnchorTicks > 400) { _moveAnchor = m.pt; _moveAnchorTicks = now; }
                    int dx = m.pt.X - _moveAnchor.X, dy = m.pt.Y - _moveAnchor.Y;
                    if (dx * dx + dy * dy > 30 * 30) { _moveAnchorTicks = 0; Raise(() => UserActivity?.Invoke()); }
                }
                else
                {
                    Raise(() => UserActivity?.Invoke()); // a button or the wheel
                }
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    // Hook callbacks must return fast or Windows drops the hook. Handlers run elsewhere.
    private static void Raise(Action a) => ThreadPool.QueueUserWorkItem(_ => { try { a(); } catch { } });

    public void Dispose()
    {
        if (_kbHook != 0) { Native.UnhookWindowsHookEx(_kbHook); _kbHook = 0; }
        if (_mouseHook != 0) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = 0; }
    }
}
