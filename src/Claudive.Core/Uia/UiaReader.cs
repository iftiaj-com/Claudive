using System.Drawing;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Claudive.Core.Uia;

/// <summary>How a direct press went.</summary>
public enum PressResult
{
    /// <summary>The app took the press.</summary>
    Pressed,
    /// <summary>The press was handed over, but the app has not come back from it: often a pop-up it opened. Never press again.</summary>
    Held,
    /// <summary>The control cannot be pressed this way and nothing was done. The mouse can be used.</summary>
    NotSupported,
    /// <summary>The control is gone, turned off, or has another name now. Nothing was done.</summary>
    Changed,
    /// <summary>The app reported a problem after the press was handed over. It may or may not have worked. Never press again.</summary>
    Unsure,
}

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
    // Every control found in the last read, for finding one by name. Claude's list is cut short; this is not.
    private (nint Window, DateTime At, List<(UiElementInfo Info, AutomationElement Element)> Rows)? _all;
    private nint _lastWindow;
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
            try { return ReadCore(hwnd, clip); }
            catch { return new List<(UiElementInfo Info, AutomationElement Element)>(); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });

        if (!task.Wait(timeoutMs)) { timedOut = true; return []; }

        var all = task.Result;
        var found = all.Take(max).ToList();
        lock (_lock)
        {
            _all = (hwnd, DateTime.UtcNow, all);
            _lastWindow = hwnd;
            _last = found.ToDictionary(f => f.Item1.Id, f => f, StringComparer.OrdinalIgnoreCase);
        }
        return found.Select(f => f.Item1).ToList();
    }

    /// <summary>
    /// Every named control of a window, with no limit on how many, for finding one by name. A read made
    /// a moment ago (while the user's speech was turned into text) is used again. The ids Claude was
    /// given stay as they are. Null when the window did not answer in time.
    /// </summary>
    public List<(UiElementInfo Info, AutomationElement Element)>? ReadAll(nint hwnd, Rectangle clip, int timeoutMs, bool fresh)
    {
        if (!fresh)
        {
            lock (_lock)
                if (_all is { } a && a.Window == hwnd && (DateTime.UtcNow - a.At).TotalSeconds < 2) return a.Rows;
        }
        if (hwnd == 0 || Interlocked.Exchange(ref _busy, 1) == 1) return null;
        var task = Task.Run(() =>
        {
            try { return ReadCore(hwnd, clip); }
            catch { return null; }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
        return task.Wait(timeoutMs) ? task.Result : null;
    }

    private List<(UiElementInfo Info, AutomationElement Element)> ReadCore(nint hwnd, Rectangle clip)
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

    /// <summary>The window the current ids belong to.</summary>
    public nint WindowOfIds { get { lock (_lock) return _lastWindow; } }

    /// <summary>Presses a control from the latest list by its id. See <see cref="PressAsync(UiElementInfo, AutomationElement, int, CancellationToken)"/>.</summary>
    public Task<PressResult> PressAsync(string id, int timeoutMs, CancellationToken ct)
    {
        (UiElementInfo Info, AutomationElement Element) v;
        lock (_lock) if (!_last.TryGetValue(id.Trim(), out v)) return Task.FromResult(PressResult.Changed);
        return PressAsync(v.Info, v.Element, timeoutMs, ct);
    }

    /// <summary>
    /// Tells a control to press itself, with no mouse: Invoke for buttons, links and menu items, Toggle
    /// for tick boxes, Select for radio buttons and tabs. The control is read again first, in case it
    /// changed. Some apps hold the call until a pop-up they opened is closed, so it runs on its own
    /// thread with a time limit. Once a press was handed over it is never repeated.
    /// </summary>
    public async Task<PressResult> PressAsync(UiElementInfo info, AutomationElement el, int timeoutMs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int handedOver = 0; // 0 not yet, 1 handed over, 2 called off
        var task = Task.Run(() =>
        {
            try
            {
                // Read fresh, not from the cache of the list.
                if (Clean(el.Properties.Name.Value) != info.Name || !el.Properties.IsEnabled.Value) return PressResult.Changed;
                Action? press = info.Role switch
                {
                    "Button" or "SplitButton" or "Hyperlink" or "MenuItem" when el.Patterns.Invoke.PatternOrDefault is { } p => p.Invoke,
                    "CheckBox" when el.Patterns.Toggle.PatternOrDefault is { } p => () => p.Toggle(),
                    "RadioButton" or "TabItem" when el.Patterns.SelectionItem.PatternOrDefault is { } p => p.Select,
                    _ => null,
                };
                if (press == null) return PressResult.NotSupported;
                if (Interlocked.CompareExchange(ref handedOver, 1, 0) != 0) return PressResult.Changed;
                press();
                // Choosing twice does no harm, so a choice that did not take can go to the mouse.
                if (info.Role is "RadioButton" or "TabItem")
                {
                    for (int i = 0; i < 5; i++)
                    {
                        if (el.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault) return PressResult.Pressed;
                        Thread.Sleep(20);
                    }
                    return PressResult.NotSupported;
                }
                return PressResult.Pressed;
            }
            catch (FlaUI.Core.Exceptions.ElementNotEnabledException) { return PressResult.Changed; }
            catch (Exception)
            {
                // A control that vanishes on being pressed (a menu item, a dialog's button) can end up here.
                return Volatile.Read(ref handedOver) == 1 ? PressResult.Unsure : PressResult.Changed;
            }
        }, CancellationToken.None);

        var first = await Task.WhenAny(task, Task.Delay(timeoutMs, ct)).ConfigureAwait(false);
        if (first == task) return await task.ConfigureAwait(false);
        // Out of time, or stopped. If the press was not handed over yet, it is called off for good.
        bool calledOff = Interlocked.CompareExchange(ref handedOver, 2, 0) == 0;
        ct.ThrowIfCancellationRequested();
        return calledOff ? PressResult.Changed : PressResult.Held;
    }

    /// <summary>Where a control is now, or null when it is gone. Used before the mouse stands in for a direct press.</summary>
    public static Point? CenterNow(AutomationElement el)
    {
        try
        {
            var b = el.Properties.BoundingRectangle.Value;
            return b.Width < 1 || b.Height < 1 || el.Properties.IsOffscreen.ValueOrDefault ? null : new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        }
        catch { return null; }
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
