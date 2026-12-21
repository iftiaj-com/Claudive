namespace Claudive.Core.Screen;

/// <summary>
/// Claudive's own windows and screen capture. With Settings > Appearance > "Show Claudive in screen
/// recordings and screenshots" on, they show in the user's recordings; Claude's own screenshots
/// still leave them out, by hiding them from capture for the moment each screenshot is taken.
/// </summary>
public static class OwnWindows
{
    private static readonly uint OwnPid = (uint)Environment.ProcessId;

    /// <summary>The visible top-level windows of this process.</summary>
    public static List<nint> List()
    {
        var found = new List<nint>();
        Native.EnumWindows((h, _) =>
        {
            if (Native.IsWindowVisible(h))
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == OwnPid) found.Add(h);
            }
            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Leaves Claudive's windows out of capture until disposed, then puts back what each had.
    /// Does nothing (and costs nothing) when they are all left out already.
    /// </summary>
    public static IDisposable HideForCapture()
    {
        var changed = new List<nint>();
        foreach (var h in List())
        {
            if (Native.GetWindowDisplayAffinity(h, out uint a) && a == Native.WDA_NONE && Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE))
                changed.Add(h);
        }
        if (changed.Count == 0) return Nothing.Instance;
        Native.DwmFlush(); // the next composed frame no longer has them
        return new Restore(changed);
    }

    private sealed class Restore(List<nint> windows) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            foreach (var h in windows) Native.SetWindowDisplayAffinity(h, Native.WDA_NONE);
        }
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();
        public void Dispose() { }
    }
}
