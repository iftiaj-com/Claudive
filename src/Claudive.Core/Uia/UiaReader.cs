using System.Drawing;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Claudive.Core.Uia;

public sealed record UiElementInfo(string Id, string Role, string Name, Rectangle Bounds, bool IsPassword, string? Value)
{
    public Point Center => new(Bounds.Left + Bounds.Width / 2, Bounds.Top + Bounds.Height / 2);
}

/// <summary>
/// Reads the controls of a window through Windows UI Automation. This gives Claude names and
/// exact positions for buttons and fields, which is faster and steadier than guessing from pixels.
/// </summary>
public sealed class UiaReader : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly object _lock = new();
    private Dictionary<string, (UiElementInfo Info, AutomationElement Element)> _last = new(StringComparer.OrdinalIgnoreCase);
    private int _busy;

    private static readonly ControlType[] Interactive =
    [
        ControlType.Button, ControlType.Edit, ControlType.ComboBox, ControlType.CheckBox, ControlType.RadioButton,
        ControlType.Hyperlink, ControlType.MenuItem, ControlType.ListItem, ControlType.TabItem, ControlType.TreeItem,
        ControlType.SplitButton, ControlType.Slider, ControlType.Document, ControlType.DataItem,
    ];

    /// <summary>
    /// Lists the interactive controls of a window that lie inside <paramref name="clip"/>.
    /// Gives up after <paramref name="timeoutMs"/> and returns an empty list; some apps have very large trees.
    /// </summary>
    public List<UiElementInfo> ReadWindow(nint hwnd, Rectangle clip, int max, int timeoutMs, out bool timedOut)
    {
        timedOut = false;
        if (hwnd == 0 || max <= 0) return [];
        if (Interlocked.Exchange(ref _busy, 1) == 1) { timedOut = true; return []; }

        var task = Task.Run(() =>
        {
            try { return ReadCore(hwnd, clip, max); }
            catch { return new List<(UiElementInfo, AutomationElement)>(); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });

        if (!task.Wait(timeoutMs)) { timedOut = true; return []; }

        var found = task.Result;
        lock (_lock) _last = found.ToDictionary(f => f.Item1.Id, f => f, StringComparer.OrdinalIgnoreCase);
        return found.Select(f => f.Item1).ToList();
    }

    private List<(UiElementInfo, AutomationElement)> ReadCore(nint hwnd, Rectangle clip, int max)
    {
        var root = _automation.FromHandle(hwnd);
        var cf = _automation.ConditionFactory;
        ConditionBase condition = new OrCondition(Interactive.Select(t => (ConditionBase)cf.ByControlType(t)).ToArray());

        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.Full, TreeScope = TreeScope.Element };
        var props = _automation.PropertyLibrary.Element;
        cache.Add(props.Name);
        cache.Add(props.ControlType);
        cache.Add(props.BoundingRectangle);
        cache.Add(props.IsEnabled);
        cache.Add(props.IsOffscreen);
        cache.Add(props.IsPassword);

        var rows = new List<(string Role, string Name, Rectangle Bounds, bool Pwd, AutomationElement El)>();
        using (cache.Activate())
        {
            foreach (var el in root.FindAllDescendants(condition))
            {
                try
                {
                    if (el.Properties.IsOffscreen.ValueOrDefault) continue;
                    if (!el.Properties.IsEnabled.ValueOrDefault) continue;
                    var b = el.Properties.BoundingRectangle.ValueOrDefault;
                    if (b.Width < 4 || b.Height < 4) continue;
                    var rect = new Rectangle(b.X, b.Y, b.Width, b.Height);
                    if (!clip.IntersectsWith(rect)) continue;

                    var type = el.Properties.ControlType.ValueOrDefault;
                    string name = Clean(el.Properties.Name.ValueOrDefault);
                    bool isField = type is ControlType.Edit or ControlType.ComboBox or ControlType.Document;
                    if (name.Length == 0 && !isField) continue;
                    // A document that fills the window (a web page or an editor body) is still worth one entry.
                    rows.Add((type.ToString(), name, rect, el.Properties.IsPassword.ValueOrDefault, el));
                }
                catch
                {
                    // Controls vanish while being read. Skip them.
                }
            }
        }

        var ordered = rows
            .GroupBy(r => (r.Role, r.Name, r.Bounds)).Select(g => g.First())
            .OrderBy(r => r.Bounds.Top / 12).ThenBy(r => r.Bounds.Left)
            .Take(max)
            .ToList();

        var result = new List<(UiElementInfo, AutomationElement)>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            result.Add((new UiElementInfo("e" + (i + 1), r.Role, r.Name, r.Bounds, r.Pwd, null), r.El));
        }
        return result;
    }

    public UiElementInfo? Get(string id)
    {
        lock (_lock) return _last.TryGetValue(id.Trim(), out var v) ? v.Info : null;
    }

    /// <summary>Writes text straight into a field through its Value pattern. False when the control has none.</summary>
    public bool TrySetValue(string id, string text)
    {
        AutomationElement? el;
        lock (_lock) el = _last.TryGetValue(id.Trim(), out var v) ? v.Element : null;
        if (el == null) return false;
        try
        {
            var pattern = el.Patterns.Value.PatternOrDefault;
            if (pattern == null || pattern.IsReadOnly.ValueOrDefault) return false;
            pattern.SetValue(text);
            return true;
        }
        catch { return false; }
    }

    public string? ReadValue(string id)
    {
        AutomationElement? el;
        lock (_lock) el = _last.TryGetValue(id.Trim(), out var v) ? v.Element : null;
        if (el == null) return null;
        try
        {
            if (el.Patterns.Value.PatternOrDefault is { } value) return value.Value.ValueOrDefault;
            // Editors such as Notepad expose their text as a document, not as a single value.
            return el.Patterns.Text.PatternOrDefault?.DocumentRange.GetText(4000);
        }
        catch { return null; }
    }

    /// <summary>
    /// True when some part of the window shows this text, false when none does, null when the
    /// window did not answer in time. Used to wait for text on the PC instead of asking Claude.
    /// </summary>
    public bool? HasText(nint hwnd, string text, int timeoutMs)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(text)) return false;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return null;
        string want = text.Trim();
        var task = Task.Run(() =>
        {
            try
            {
                var root = _automation.FromHandle(hwnd);
                var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
                cache.Add(_automation.PropertyLibrary.Element.Name);
                using (cache.Activate())
                {
                    foreach (var el in root.FindAllDescendants())
                    {
                        try { if ((el.Properties.Name.ValueOrDefault ?? "").Contains(want, StringComparison.OrdinalIgnoreCase)) return true; }
                        catch { }
                    }
                }
                return false;
            }
            catch { return false; }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
        return task.Wait(timeoutMs) ? task.Result : null;
    }

    /// <summary>How much text the control with the keyboard holds, or null when that cannot be read.</summary>
    public int? FocusedTextLength()
    {
        try
        {
            var task = Task.Run(() =>
            {
                var el = _automation.FocusedElement();
                if (el == null) return (int?)null;
                if (el.Patterns.Text.PatternOrDefault is { } text) return text.DocumentRange.GetText(4000)?.Length;
                if (el.Patterns.Value.PatternOrDefault is { } value) return value.Value.ValueOrDefault?.Length;
                return null;
            });
            return task.Wait(600) ? task.Result : null;
        }
        catch { return null; }
    }

    /// <summary>True when the control that has the keyboard is a password box.</summary>
    public bool IsFocusedPasswordField()
    {
        try
        {
            var task = Task.Run(() => _automation.FocusedElement()?.Properties.IsPassword.ValueOrDefault ?? false);
            return task.Wait(400) && task.Result;
        }
        catch { return false; }
    }

    private static string Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'').Trim();
        return s.Length > 60 ? s[..57] + "..." : s;
    }

    public void Dispose() => _automation.Dispose();
}
