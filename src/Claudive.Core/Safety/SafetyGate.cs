using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using Claudive.Core.Desktop;

namespace Claudive.Core.Safety;

/// <summary>
/// Rules that sit between Claude's tool calls and the PC. They run inside the app, so no
/// prompt and no CLI setting can turn them off.
/// </summary>
public sealed partial class SafetyGate(AppSettings settings, WindowManager windows)
{
    [GeneratedRegex(@"\b(send|submit|post|publish|delete|erase|format|pay|buy|purchase|place order|order now|checkout|check out|install|uninstall|transfer|wipe|empty recycle bin|factory reset|shut down|restart now)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RiskyWords();

    private static readonly string[] ShellHosts =
    [
        "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "bash", "wsl", "wt",
        "regedit", "reg", "msiexec", "schtasks", "sc", "net", "netsh", "bcdedit", "diskpart", "format",
    ];

    private static readonly string[] ScriptExtensions =
        [".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".scr", ".reg", ".msi", ".lnk", ".pif", ".com"];

    /// <summary>True when a control's label suggests a step that is hard to undo.</summary>
    public static bool IsRiskyLabel(string? label) => !string.IsNullOrWhiteSpace(label) && RiskyWords().IsMatch(label);

    public static bool IsBlockedProcess(string process, IEnumerable<string> blocked) =>
        !string.IsNullOrEmpty(process) &&
        blocked.Any(b => !string.IsNullOrWhiteSpace(b) && process.Contains(b.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Checks a target for the open tool. Returns the reason it is refused, or null when it is fine.</summary>
    /// <summary>
    /// The same rule for an app started from the Start menu: its id (which may end in the program's
    /// file name) and its shown name must not be a program that runs commands.
    /// </summary>
    public static string? CheckStartMenuApp(string name, string appId)
    {
        string idFile = Path.GetFileNameWithoutExtension(appId.Split('!')[0].TrimEnd('\\'));
        string[] words = name.ToLowerInvariant().Split([' ', '-', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        bool shell = ShellHosts.Contains(idFile, StringComparer.OrdinalIgnoreCase)
            || appId.Contains("WindowsTerminal", StringComparison.OrdinalIgnoreCase)
            || words.Any(w => w is "powershell" or "cmd" or "terminal" or "wsl" or "bash" or "ubuntu" or "debian" or "regedit" or "registry")
            || name.Contains("command prompt", StringComparison.OrdinalIgnoreCase);
        return shell ? $"\"{name}\" runs commands, so Claudive does not start it. The user can open it by hand." : null;
    }

    public static string? CheckOpenTarget(string? target, string? args)
    {
        if (string.IsNullOrWhiteSpace(target)) return "No target was given.";
        target = target.Trim().Trim('"');

        // Drive and UNC paths also parse as "file" URIs, so paths are sorted out first.
        bool isPath = Path.IsPathRooted(target) || target.StartsWith('.');
        if (!isPath && Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == "file") target = uri.LocalPath;
            else if (uri.Scheme is "http" or "https" or "ms-settings" or "mailto") return null;
            else return $"The link type \"{uri.Scheme}:\" is not allowed.";
        }

        string name = Path.GetFileNameWithoutExtension(target);
        string ext = Path.GetExtension(target).ToLowerInvariant();
        if (ShellHosts.Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"\"{name}\" runs commands, so Claudive does not start it. The user can open it by hand.";
        if (ScriptExtensions.Contains(ext))
            return $"Files of type {ext} can run code, so Claudive does not open them.";
        if (!string.IsNullOrWhiteSpace(args) && args.Length > 300)
            return "The arguments are too long.";
        return null;
    }

    [GeneratedRegex(@"\b(sk-[A-Za-z0-9_\-]{20,}|ghp_[A-Za-z0-9]{30,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9\-]{10,})\b")]
    private static partial Regex KeyLike();

    [GeneratedRegex(@"(?<!\d)(?:\d[ \-]?){13,19}(?!\d)")]
    private static partial Regex DigitRun();

    /// <summary>
    /// Why this text must not be typed by Claude (it looks like a card number or an API key),
    /// or null when it looks harmless. A guard against a model that was talked into it.
    /// </summary>
    public static string? SecretReason(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (KeyLike().IsMatch(text)) return "The text looks like an API key or token. The user must type it.";
        foreach (Match m in DigitRun().Matches(text))
        {
            string digits = new(m.Value.Where(char.IsDigit).ToArray());
            if (digits.Length is >= 13 and <= 19 && PassesLuhn(digits))
                return "The text looks like a payment card number. The user must type it.";
        }
        return null;
    }

    private static bool PassesLuhn(string digits)
    {
        int sum = 0;
        bool alt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (alt) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
            alt = !alt;
        }
        return sum % 10 == 0 && digits.Distinct().Count() > 1;
    }

    /// <summary>A question to ask before this key press, or null when none is needed.</summary>
    public static string? RiskyChordQuestion(Input.KeyChord chord) =>
        chord.Key == Input.KeyParser.VK_DELETE && chord.HasModifier(Input.KeyParser.VK_SHIFT)
            ? "Delete for good with Shift+Delete?"
            : null;

    public bool IsBlocked(string process) => IsBlockedProcess(process, settings.BlockedApps);

    /// <summary>Why a click at this desktop point is refused, or null when it is allowed.</summary>
    public string? CheckPoint(int x, int y)
    {
        var (handle, process, pid) = windows.WindowAt(x, y);
        if (handle == 0) return null;
        if (pid == windows.OwnPid) return "That point is on Claudive's own window. Claudive does not operate itself.";
        if (IsBlocked(process)) return $"\"{process}\" is on the blocked list. The user must handle it.";
        return null;
    }

    /// <summary>
    /// Why a control of this window must not be pressed, or null when it is allowed. A direct press goes
    /// to the control itself, whatever lies on top of it, so the window that owns it is what counts.
    /// </summary>
    public string? CheckWindow(nint handle)
    {
        if (handle == 0 || !Native.IsWindow(handle)) return "That window is closed. Call look again.";
        if (windows.IsOwnWindow(handle)) return "That is Claudive's own window. Claudive does not operate itself.";
        Native.GetWindowThreadProcessId(handle, out uint pid);
        string process = WindowManager.ProcessName((int)pid);
        return IsBlocked(process) ? $"\"{process}\" is on the blocked list. The user must handle it." : null;
    }

    /// <summary>Why typing into the window in front is refused, or null when it is allowed.</summary>
    public string? CheckForeground()
    {
        var fg = windows.Foreground();
        if (fg.Handle == 0) return null;
        if (fg.Pid == windows.OwnPid) return "Claudive's own window has the keyboard. Click the target app first.";
        if (IsBlocked(fg.Process)) return $"\"{fg.Process}\" is on the blocked list. The user must handle it.";
        return null;
    }

    /// <summary>Desktop rectangles of blocked apps, to be painted over in screenshots.</summary>
    public List<Rectangle> BlockedWindowRects() =>
        windows.List().Where(w => !w.Minimized && IsBlocked(w.Process)).Select(w => w.Bounds).ToList();
}
