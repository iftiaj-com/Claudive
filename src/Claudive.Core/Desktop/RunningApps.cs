using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudive.Core.Desktop;

/// <summary>
/// An open window with what tells which app it belongs to: the id the taskbar groups it by (empty when
/// it has none), the program file, and the window class. Side is true for a window that is not the app's
/// main one, such as a dialog or a floating video.
/// </summary>
public sealed record AppWindow(WindowInfo Window, string AppId, string ExePath, string ClassName, bool Side);

/// <summary>
/// Finds the window of an app that is already running, minimized or not, so that "open Chrome" shows
/// the Chrome on the taskbar instead of starting another one. A window counts only when it belongs to
/// that very app: by the id the taskbar uses, or by its program file. A title alone is never enough.
/// </summary>
public static class RunningApps
{
    private const string AppsFolder = "shell:AppsFolder\\";

    // Short names that start a program whose windows belong to a differently named one.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wt"] = ["WindowsTerminal"], ["outlook"] = ["OUTLOOK", "olk"], ["calc"] = ["CalculatorApp"],
    };

    // The same for apps whose window belongs to a shared Windows host, known by their taskbar id.
    private static readonly Dictionary<string, string> AliasIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calc"] = "Microsoft.WindowsCalculator_", ["ms-settings:"] = "windows.immersivecontrolpanel_",
    };

    /// <summary>The front one of the windows that starting this program would open again, or null when none is open.</summary>
    public static WindowInfo? Find(IReadOnlyList<WindowInfo> frontToBack, string fileName, string arguments, IReadOnlyList<InstalledApp> apps)
        => Pick(frontToBack.Select(Describe), fileName, arguments, apps);

    /// <summary>The same choice from windows already described. Main windows go before dialogs and floating ones.</summary>
    public static WindowInfo? Pick(IEnumerable<AppWindow> frontToBack, string fileName, string arguments, IReadOnlyList<InstalledApp> apps)
        => frontToBack.Where(w => Fits(w, fileName, arguments, apps)).OrderBy(w => w.Side).FirstOrDefault()?.Window;

    /// <summary>True when the window belongs to the program that this start request names.</summary>
    public static bool Fits(AppWindow w, string fileName, string arguments, IReadOnlyList<InstalledApp> apps)
    {
        string file = fileName.Trim(), args = arguments.Trim();
        if (args.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase))
        {
            string id = args[AppsFolder.Length..];
            return apps.FirstOrDefault(a => a.AppId.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } app && Belongs(w, app, apps);
        }
        if (args.Length > 0 || file.Length == 0) return false; // a file, a profile or a page was asked for, not just the app

        if (AliasIds.TryGetValue(file, out var idStart) && w.AppId.StartsWith(idStart, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsWebApp(w.AppId)) return false; // a web page installed as an app is not the browser

        if (Path.IsPathFullyQualified(file))
            return Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) && SamePath(file, w.ExePath) && !IsExplorer(file)
                || IsExplorer(file) && IsFolderWindow(w);
        if (file.IndexOfAny(['\\', '/', ':']) >= 0) return false; // a web address or a settings page

        string name = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        if (name.Contains('.')) return false; // a document
        if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return IsFolderWindow(w);
        return (Aliases.TryGetValue(name, out var others) ? others : [name]).Contains(w.Window.Process, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when the window belongs to an app from the Start menu.</summary>
    public static bool Belongs(AppWindow w, InstalledApp app, IReadOnlyList<InstalledApp> apps)
    {
        if (w.AppId.Length > 0 && w.AppId.Equals(app.AppId, StringComparison.OrdinalIgnoreCase)) return true;
        if (app.AppId.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)) return IsFolderWindow(w);
        // Store apps ("Family!App") and web apps always carry their id, so another id means another app.
        if (app.AppId.Contains('!') || IsWebApp(app.AppId) || IsWebApp(w.AppId)) return false;
        if (app.Target.Length == 0 || w.ExePath.Length == 0) return false;

        if (!SamePath(app.Target, w.ExePath))
        {
            string file = Path.GetFileName(app.Target), dir = (Path.GetDirectoryName(app.Target) ?? "").TrimEnd('\\') + "\\";
            if (dir.Length < 4 || !w.ExePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return false;
            // Some apps start through a helper that runs the real program from a version folder below it.
            bool sameFile = Path.GetFileName(w.ExePath).Equals(file, StringComparison.OrdinalIgnoreCase);
            bool updater = file.Equals("Update.exe", StringComparison.OrdinalIgnoreCase)
                && Letters(Path.GetFileNameWithoutExtension(w.ExePath)) == Letters(app.Name);
            if (!sameFile && !updater) return false;
        }
        // Several Start menu entries for one program (Python and its help pages): the title has to say which.
        bool shared = apps.Any(a => a.AppId != app.AppId && SamePath(a.Target, app.Target));
        return !shared || Letters(w.Window.Title).Contains(Letters(app.Name), StringComparison.Ordinal);
    }

    private static bool IsWebApp(string appId) => appId.Contains("_crx_", StringComparison.OrdinalIgnoreCase);

    private static bool IsExplorer(string path) => Path.GetFileName(path).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

    // The desktop and the taskbar belong to Explorer too. Only this class is a folder window.
    private static bool IsFolderWindow(AppWindow w) => w.ClassName == "CabinetWClass";

    private static bool SamePath(string a, string b) => a.Length > 0 && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Reads what tells which app a window belongs to. Anything that cannot be read stays empty.</summary>
    public static AppWindow Describe(WindowInfo w)
    {
        string appId = WindowAppId(w.Handle), exe = "";
        nint process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)w.Pid);
        if (process != 0)
        {
            try
            {
                var path = new StringBuilder(1024);
                uint n = (uint)path.Capacity;
                if (Native.QueryFullProcessImageName(process, 0, path, ref n)) exe = path.ToString();
                if (appId.Length == 0)
                {
                    var id = new StringBuilder(256);
                    n = (uint)id.Capacity;
                    if (Native.GetApplicationUserModelId(process, ref n, id) == 0) appId = id.ToString();
                }
            }
            finally { Native.CloseHandle(process); }
        }
        var cls = new StringBuilder(256);
        Native.GetClassName(w.Handle, cls, cls.Capacity);
        bool side = Native.GetWindow(w.Handle, Native.GW_OWNER) != 0
            || (Native.GetWindowLongPtr(w.Handle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0
            || (!w.Minimized && (w.Bounds.Width < 160 || w.Bounds.Height < 100));
        return new AppWindow(w, appId, exe, cls.ToString(), side);
    }

    /// <summary>The taskbar id set on the window itself, or an empty string.</summary>
    private static string WindowAppId(nint h)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(h, ref iid, out store) != 0 || store == null) return "";
            var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 }; // System.AppUserModel.ID
            if (store.GetValue(ref key, out var value) != 0) return "";
            try { return value.vt == 31 ? Marshal.PtrToStringUni(value.pointer) ?? "" : ""; } // 31 is a text value
            finally { PropVariantClear(ref value); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return ""; }
        finally { if (store != null) Marshal.ReleaseComObject(store); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt, r1, r2, r3; public nint pointer, more; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid iid, out IPropertyStore? store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);
}
