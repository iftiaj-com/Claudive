using System.Diagnostics;
using System.Drawing;

namespace Claudive.Core.Desktop;

public sealed record WindowInfo(nint Handle, string Id, string Title, string Process, int Pid, Rectangle Bounds, bool Minimized, bool Foreground);

/// <summary>Lists and arranges top-level windows.</summary>
public sealed class WindowManager
{
    private readonly int _ownPid = Environment.ProcessId;
    private nint _lastExternal;
    private List<WindowInfo> _lastList = [];

    public int OwnPid => _ownPid;

    /// <summary>Visible top-level windows with a title, front to back.</summary>
    public List<WindowInfo> List()
    {
        var result = new List<WindowInfo>();
        nint fg = Native.GetForegroundWindow();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            string title = Native.WindowTitle(h);
            if (title.Length == 0) return true;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == _ownPid) return true;
            string proc = ProcessName((int)pid);
            if (proc is "TextInputHost" or "ShellExperienceHost" || title == "Program Manager") return true;

            result.Add(new WindowInfo(h, "w" + (result.Count + 1), title, proc, (int)pid, BoundsOf(h), Native.IsIconic(h), h == fg));
            return true;
        }, 0);
        _lastList = result;
        return result;
    }

    public static Rectangle BoundsOf(nint h)
    {
        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, 16) != 0)
            Native.GetWindowRect(h, out r);
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    public static string ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch { return ""; }
    }

    public (nint Handle, string Title, string Process, int Pid) Foreground()
    {
        nint h = Native.GetForegroundWindow();
        if (h == 0) return (0, "", "", 0);
        Native.GetWindowThreadProcessId(h, out uint pid);
        return (h, Native.WindowTitle(h), ProcessName((int)pid), (int)pid);
    }

    public bool IsOwnWindow(nint h)
    {
        if (h == 0) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        return pid == _ownPid;
    }

    /// <summary>Called on a timer. Remembers the last window in front that is not Claudive.</summary>
    public void NoteForeground()
    {
        nint h = Native.GetForegroundWindow();
        if (h != 0 && !IsOwnWindow(h)) _lastExternal = h;
    }

    /// <summary>
    /// If a Claudive window has the keyboard, hands it back to the app the user was in.
    /// Without this, typed text would land in Claudive's own text box. An app the user has
    /// minimized since then stays minimized: the next open window gets the keyboard instead.
    /// </summary>
    public bool ReturnFocusToUserApp()
    {
        if (!IsOwnWindow(Native.GetForegroundWindow())) return true;
        nint target = _lastExternal != 0 && Native.IsWindow(_lastExternal) && !Native.IsIconic(_lastExternal) ? _lastExternal : TopUserWindow();
        return target != 0 && Focus(target);
    }

    /// <summary>
    /// The app window that lies just behind Claudive's own windows. It is used when no other app
    /// has been seen in front yet, as when a request is typed right after Claudive starts.
    /// </summary>
    private nint TopUserWindow()
    {
        foreach (var w in List()) // top to bottom
        {
            if (w.Minimized || w.Bounds.Width < 160 || w.Bounds.Height < 100) continue;
            if ((Native.GetWindowLongPtr(w.Handle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0) continue; // pinned helper tools
            return w.Handle;
        }
        return 0;
    }

    /// <summary>
    /// The window the user means by "the window" or "it": the app in front, or, when a Claudive
    /// window has the keyboard, the top app window just behind it.
    /// </summary>
    public WindowInfo? FrontWindow()
    {
        nint fg = Native.GetForegroundWindow();
        var list = List();
        if (fg != 0 && !IsOwnWindow(fg) && list.FirstOrDefault(w => w.Handle == fg) is { } front) return front;
        nint behind = _lastExternal != 0 && Native.IsWindow(_lastExternal) && !Native.IsIconic(_lastExternal) ? _lastExternal : TopUserWindow();
        return list.FirstOrDefault(w => w.Handle == behind);
    }

    // Spoken names for kinds of window, and the processes (or titles) they cover.
    private static readonly Dictionary<string, string[]> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["folder"] = ["explorer"], ["folders"] = ["explorer"], ["file explorer"] = ["explorer"], ["explorer"] = ["explorer"], ["files"] = ["explorer"],
        ["file manager"] = ["explorer"], ["folder window"] = ["explorer"], ["this pc"] = ["explorer"], ["downloads"] = ["explorer"], ["documents"] = ["explorer"],
        ["browser"] = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc"], ["web browser"] = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc"],
        ["internet"] = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc"],
        ["settings"] = ["SystemSettings", "title:Settings"], ["setting"] = ["SystemSettings", "title:Settings"], ["control panel"] = ["title:Control Panel"],
        ["terminal"] = ["WindowsTerminal", "cmd", "powershell", "pwsh"], ["command prompt"] = ["cmd", "WindowsTerminal"], ["powershell"] = ["powershell", "pwsh", "WindowsTerminal"],
        ["task manager"] = ["Taskmgr"], ["calculator"] = ["CalculatorApp", "title:Calculator"], ["claude"] = ["claude", "title:Claude"],
    };

    /// <summary>
    /// The top-most open window that fits a spoken name ("whatsapp", "the folder", "browser",
    /// "claud"), matched on kind, process name and title, with room for a misheard name.
    /// </summary>
    public WindowInfo? FindSpoken(string spoken, IReadOnlyList<WindowInfo>? onlyAmong = null)
    {
        var list = onlyAmong?.ToList() ?? List(); // front to back
        string s = spoken.Trim();
        // An installed app said by its name: its own window, not another one that has the name in its title.
        if (AppFinder.Best(s, AppFinder.KnownApps.Select(a => a.Name)) is { Score: >= 0.999 } known
            && RunningApps.Find(list, "explorer.exe", "shell:AppsFolder\\" + AppFinder.KnownApps.First(a => a.Name == known.Name).AppId, AppFinder.KnownApps) is { } own)
            return own;
        if (Kinds.TryGetValue(s, out var kinds))
        {
            var hit = list.FirstOrDefault(w => kinds.Any(k => k.StartsWith("title:")
                ? w.Title.Contains(k[6..], StringComparison.OrdinalIgnoreCase)
                : w.Process.Equals(k, StringComparison.OrdinalIgnoreCase)));
            if (hit != null) return hit;
        }
        var direct = list.FirstOrDefault(w => w.Process.Contains(s.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                     ?? list.FirstOrDefault(w => w.Title.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (direct != null) return direct;
        // A misheard name: the closest process name or title word.
        WindowInfo? best = null;
        double bestScore = 0;
        foreach (var w in list)
        {
            var names = new List<string> { w.Process };
            names.AddRange(w.Title.Split([' ', '-', '|', '—', ':'], StringSplitOptions.RemoveEmptyEntries).Where(x => x.Length >= 3));
            if (AppFinder.Best(s, names) is { } m && m.Score > bestScore + 1e-9) { best = w; bestScore = m.Score; }
        }
        return best;
    }

    /// <summary>Finds a window by id from the last list ("w3") or by a part of its title or process name.</summary>
    public WindowInfo? Find(string match)
    {
        if (string.IsNullOrWhiteSpace(match)) return null;
        match = match.Trim();
        var byId = _lastList.FirstOrDefault(w => w.Id.Equals(match, StringComparison.OrdinalIgnoreCase) && Native.IsWindow(w.Handle));
        if (byId != null) return byId;
        var list = List();
        return list.FirstOrDefault(w => w.Title.Contains(match, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(w => w.Process.Contains(match, StringComparison.OrdinalIgnoreCase));
    }

    public bool Focus(nint h)
    {
        if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
        if (Native.SetForegroundWindow(h)) return true;
        // Windows refuses focus changes from background apps. A tap on Alt lifts that lock.
        var alt = new Native.INPUT { type = Native.INPUT_KEYBOARD };
        alt.U.ki = new Native.KEYBDINPUT { wVk = 0x12, dwExtraInfo = (nint)Input.InputDriver.Marker };
        var altUp = alt;
        altUp.U.ki.dwFlags = Native.KEYEVENTF_KEYUP;
        Native.SendInput(2, [alt, altUp], System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
        return Native.SetForegroundWindow(h);
    }

    public void Minimize(nint h) => Native.ShowWindow(h, Native.SW_MINIMIZE);
    public void Maximize(nint h) => Native.ShowWindow(h, Native.SW_MAXIMIZE);
    public void Restore(nint h) => Native.ShowWindow(h, Native.SW_RESTORE);
    public void Close(nint h) => Native.PostMessage(h, Native.WM_CLOSE, 0, 0);

    public void Move(nint h, Rectangle r)
    {
        if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
        Native.SetWindowPos(h, 0, r.X, r.Y, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>The top-level window under a desktop point, with its process.</summary>
    public (nint Handle, string Process, int Pid) WindowAt(int x, int y)
    {
        nint h = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
        if (h == 0) return (0, "", 0);
        nint root = Native.GetAncestor(h, Native.GA_ROOT);
        if (root != 0) h = root;
        Native.GetWindowThreadProcessId(h, out uint pid);
        return (h, ProcessName((int)pid), (int)pid);
    }
}
