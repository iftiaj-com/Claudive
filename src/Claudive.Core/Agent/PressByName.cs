using System.Text;
using System.Text.RegularExpressions;
using Claudive.Core.Desktop;
using Claudive.Core.Safety;
using Claudive.Core.Uia;

namespace Claudive.Core.Agent;

/// <summary>What may happen to a control the user named, when no model is there to judge the context.</summary>
public enum PressRule
{
    /// <summary>Pressed on this PC at once.</summary>
    Press,
    /// <summary>Hard to undo and clear about it ("Send", "Delete"): pressed on this PC after the user says yes.</summary>
    AskFirst,
    /// <summary>What it does depends on the screen ("OK", "Next", "Remove"): Claude looks first.</summary>
    LeaveToClaude,
}

/// <summary>
/// "Click Save", "press the Green button", "tap Settings": finds the one control meant, by its name.
/// Anything short of one clear match is left to Claude, so a wrong button is never pressed to save time.
/// </summary>
public static partial class PressByName
{
    private static readonly string[] Pressable =
        ["Button", "SplitButton", "Hyperlink", "CheckBox", "RadioButton", "MenuItem", "TabItem", "ListItem", "TreeItem"];

    // Rows that often wrap a link or button of the same name.
    private static readonly string[] Rows = ["ListItem", "TreeItem", "DataItem"];

    // A spoken kind at the end ("the save button") and the controls it covers. None: any control.
    private static readonly Dictionary<string, string[]> Hints = new()
    {
        ["button"] = ["Button", "SplitButton"], ["link"] = ["Hyperlink"], ["tab"] = ["TabItem"], ["checkbox"] = ["CheckBox"], ["check box"] = ["CheckBox"],
        ["tick box"] = ["CheckBox"], ["radio button"] = ["RadioButton"], ["menu item"] = ["MenuItem"], ["menu"] = ["MenuItem", "Button"], ["icon"] = [], ["option"] = [],
    };

    // Words whose meaning hangs on the rest of the screen. "OK" may be the OK of "Delete this file?".
    [GeneratedRegex(@"\b(yes|no|ok|okay|next|continue|proceed|confirm|accept|agree|allow|approve|authori[sz]e|grant|apply|finish|done|don't|dont|remove|discard|reply|forward|share|comment|tweet|sign|log|logout|leave|end|subscribe|unsubscribe|overwrite|replace|reset|clear|empty|trash|bin|archive|block|report|call|join|restart|reboot|upgrade|update|upload|merge|push|commit|order|book|donate|withdraw|enable|disable|deactivate|revoke|run|execute|move|turn off)\b")]
    private static partial Regex UnclearWords();

    [GeneratedRegex(@"\(\s*(?:(?:ctrl|control|alt|shift|win)\s*\+[^)]*|f\d{1,2})\s*\)|\s(?:(?:ctrl|alt|shift|win)\+)+\S+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortcutHint();

    public static PressRule RuleFor(string label)
    {
        string n = Normalize(label);
        // The unclear words come first: "Delete and continue" is for Claude to look at.
        if (UnclearWords().IsMatch(n)) return PressRule.LeaveToClaude;
        return SafetyGate.IsRiskyLabel(n) ? PressRule.AskFirst : PressRule.Press;
    }

    /// <summary>A label as it would be said: lower case, no punctuation, without its shortcut ("Save (Ctrl+S)").</summary>
    public static string Normalize(string? label)
    {
        string t = ShortcutHint().Replace((label ?? "").Replace('\u2019', '\''), " ").ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (char c in t)
        {
            if (c == '&') continue; // "&Save" marks a shortcut letter
            sb.Append(char.IsLetterOrDigit(c) || c == '\'' ? c : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The one control meant by the spoken name, or null when there is none, or more than one.</summary>
    public static UiElementInfo? Pick(string said, IReadOnlyList<UiElementInfo> controls)
    {
        string name = Normalize(said);
        if (name.Length == 0) return null;
        var named = controls.Select(c => (Info: c, Name: Normalize(c.Name))).Where(c => c.Name.Length > 0).ToList();

        // As said first, so a control really called "Start menu" is found, then without the kind.
        var exact = named.Where(c => c.Name == name).Select(c => c.Info).ToList();
        string[] roles = [];
        if (exact.Count == 0)
        {
            foreach (var (word, kinds) in Hints.OrderByDescending(h => h.Key.Length))
            {
                if (!name.EndsWith(" " + word, StringComparison.Ordinal)) continue;
                name = name[..^(word.Length + 1)];
                roles = kinds;
                break;
            }
            exact = named.Where(c => c.Name == name).Select(c => c.Info).ToList();
        }
        if (exact.Count > 0) return One(exact, roles);

        // A misheard name. It has to sound the same and be spelled almost the same. Names with numbers
        // and names that need care must be said as they are.
        if (name.Any(char.IsDigit) || RuleFor(name) != PressRule.Press) return null;
        var close = named.Where(c => !c.Name.Any(char.IsDigit) && SoundsLike(name, c.Name)).ToList();
        if (close.Select(c => c.Name).Distinct().Count() != 1 || RuleFor(close[0].Name) != PressRule.Press) return null;
        return One(close.Select(c => c.Info).ToList(), roles);
    }

    private static UiElementInfo? One(List<UiElementInfo> found, string[] roles)
    {
        // A row and the link inside it carry the same name. The link is the one to press.
        found = found.Where(r => !Rows.Contains(r.Role)
            || !found.Any(o => o != r && !Rows.Contains(o.Role) && r.Bounds.Contains(o.Center))).ToList();
        if (roles.Length > 0 && found.Where(f => roles.Contains(f.Role)).ToList() is { Count: > 0 } ofKind) found = ofKind;
        // A text field of the same name counts too: "click Search" may mean the box.
        return found.Count == 1 && Pressable.Contains(found[0].Role) ? found[0] : null;
    }

    private static bool SoundsLike(string said, string name)
    {
        string a = AppFinder.Sound(said), b = AppFinder.Sound(name);
        if (a.Length < 3 || a != b) return false;
        int max = Math.Max(said.Length, name.Length);
        return 1.0 - (double)AppFinder.Distance(said, name) / max >= 0.7;
    }

    private static readonly HashSet<string> KeyWords =
    [
        "enter", "return", "escape", "esc", "tab", "space", "spacebar", "space bar", "backspace", "back space", "delete", "del", "insert", "home", "end",
        "page up", "page down", "left", "right", "up", "down", "left arrow", "right arrow", "up arrow", "down arrow", "arrow up", "arrow down", "arrow left", "arrow right",
        "caps lock", "print screen", "menu", "plus", "minus", "equals", "comma", "period", "dot", "slash",
    ];
    private static readonly HashSet<string> Modifiers = ["ctrl", "control", "shift", "alt", "option", "win", "windows", "command", "cmd"];

    /// <summary>"Press Enter" and "press control s" are keys, not names on the screen.</summary>
    public static bool IsKey(string target)
    {
        var words = target.Split(' ');
        return KeyWords.Contains(target) || target.EndsWith(" key", StringComparison.Ordinal) || Modifiers.Contains(words[0])
            || target.Length == 1 || (target[0] == 'f' && int.TryParse(target.AsSpan(1), out _));
    }
}
