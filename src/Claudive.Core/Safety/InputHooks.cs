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
    /// <summary>Any Esc press by the user (stops a send countdown).</summary>
    public event Action? Escape;
    /// <summary>Push-to-talk key went down (true) or up (false).</summary>
    public event Action<bool>? PushToTalk;
    /// <summary>Push to talk was spoiled by another key (Shift held to type a capital): drop what was heard.</summary>
    public event Action? PushToTalkCancelled;
    /// <summary>The open-or-stop shortcut was pressed.</summary>
    public event Action? Hotkey;

    /// <summary>While a shortcut is being recorded in Settings, keys are left alone and nothing fires.</summary>
    public static volatile bool Recording;

    /// <summary>Only raise <see cref="UserActivity"/> while Claude is sending input.</summary>
    public volatile bool WatchUser;
    private readonly object _keysLock = new();
    private HotkeyMatcher? _ptt, _hotkey, _camKey;

    /// <summary>The camera on-or-off shortcut was pressed.</summary>
    public event Action? CameraHotkey;

    /// <summary>The camera on-or-off shortcut, or null to turn it off.</summary>
    public KeyBinding? CameraHotkeyBinding
    {
        set { lock (_keysLock) _camKey = value == null ? null : new HotkeyMatcher(value, HotkeyKind.Press); }
    }
    private Timer? _holdTimer;
    private bool _wasRecording;

    /// <summary>The push-to-talk shortcut, or null to turn it off.</summary>
    public KeyBinding? PushToTalkBinding
    {
        set { lock (_keysLock) { if (_ptt?.HoldActive == true) Raise(() => PushToTalk?.Invoke(false)); _ptt = value == null ? null : new HotkeyMatcher(value, HotkeyKind.Hold); } }
    }

    /// <summary>The open-or-stop shortcut, or null to turn it off.</summary>
    public KeyBinding? HotkeyBinding
    {
        set { lock (_keysLock) _hotkey = value == null ? null : new HotkeyMatcher(value, HotkeyKind.Press); }
    }

    private nint _kbHook, _mouseHook;
    private Native.HookProc? _kbProc, _mouseProc; // kept in fields so the GC does not collect them
    private long _lastEscTicks;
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
                if ((down || up) && Shortcuts((ushort)k.vkCode, down)) return 1; // a shortcut's key is kept from other apps

                if (down && k.vkCode == KeyParser.VK_ESCAPE)
                {
                    Raise(() => Escape?.Invoke());
                    long now = Environment.TickCount64;
                    if (now - _lastEscTicks < 600) { _lastEscTicks = 0; Raise(() => DoubleEscape?.Invoke()); }
                    else _lastEscTicks = now;
                }

                if (down && WatchUser) Raise(() => UserActivity?.Invoke());
            }
        }
        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    /// <returns>True when the key belongs to a shortcut and other apps should not see it.</returns>
    private bool Shortcuts(ushort vk, bool down)
    {
        lock (_keysLock)
        {
            bool recording = Recording;
            if (recording || _wasRecording)
            {
                if (!_wasRecording || !recording) { _ptt?.Reset(); _hotkey?.Reset(); _camKey?.Reset(); }
                _wasRecording = recording;
                if (recording) return false;
            }
            long now = Environment.TickCount64;
            bool swallow = false;
            foreach (var m in new[] { _ptt, _hotkey, _camKey })
            {
                if (m == null) continue;
                bool isCamera = ReferenceEquals(m, _camKey);
                m.Prune(v => v == vk || (Native.GetAsyncKeyState(v) & 0x8000) != 0);
                var (signal, keep) = m.OnKey(vk, down, now);
                swallow |= keep;
                switch (signal)
                {
                    case HotkeySignal.Pressed: if (isCamera) Raise(() => CameraHotkey?.Invoke()); else Raise(() => Hotkey?.Invoke()); break;
                    case HotkeySignal.HoldStart: Raise(() => PushToTalk?.Invoke(true)); break;
                    case HotkeySignal.HoldEnd: Raise(() => PushToTalk?.Invoke(false)); break;
                    case HotkeySignal.HoldCancel: Raise(() => PushToTalkCancelled?.Invoke()); break;
                }
                if (m.HoldPending)
                {
                    var matcher = m;
                    _holdTimer?.Dispose();
                    _holdTimer = new Timer(_ =>
                    {
                        lock (_keysLock)
                            if (matcher.Tick(Environment.TickCount64) == HotkeySignal.HoldStart) Raise(() => PushToTalk?.Invoke(true));
                    }, null, m.HoldDelayMs + 10, Timeout.Infinite);
                }
            }
            return swallow;
        }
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
        _holdTimer?.Dispose();
        if (_kbHook != 0) { Native.UnhookWindowsHookEx(_kbHook); _kbHook = 0; }
        if (_mouseHook != 0) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = 0; }
    }
}
