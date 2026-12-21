namespace Claudive.Core.Input;

/// <summary>
/// A shortcut that can be set more than one way. Each option is a set of keys held together
/// (AND); any one option will do (OR). Written as text like "Left Shift or Right Shift" or
/// "Ctrl + Alt + Space or F9". Left and right modifiers are told apart; a plain "Shift" means either.
/// </summary>
public sealed class KeyBinding
{
    public const ushort LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5, LWin = 0x5B, RWin = 0x5C;
    public const int MaxKeys = 4, MaxOptions = 4;

    public IReadOnlyList<IReadOnlyList<ushort>> Options { get; }

    public KeyBinding(IEnumerable<IEnumerable<ushort>> options) =>
        Options = options.Select(o => (IReadOnlyList<ushort>)Order(o.Distinct())).Where(o => o.Count > 0).ToList();

    private static readonly Dictionary<string, ushort> Sided = new(StringComparer.OrdinalIgnoreCase)
    {
        ["leftshift"] = LShift, ["lshift"] = LShift, ["rightshift"] = RShift, ["rshift"] = RShift,
        ["leftctrl"] = LCtrl, ["lctrl"] = LCtrl, ["leftcontrol"] = LCtrl, ["rightctrl"] = RCtrl, ["rctrl"] = RCtrl, ["rightcontrol"] = RCtrl,
        ["leftalt"] = LAlt, ["lalt"] = LAlt, ["rightalt"] = RAlt, ["ralt"] = RAlt, ["altgr"] = RAlt,
        ["leftwin"] = LWin, ["lwin"] = LWin, ["rightwin"] = RWin, ["rwin"] = RWin,
        ["pause"] = 0x13, ["scrolllock"] = 0x91, ["numlock"] = 0x90,
    };

    /// <summary>Reads text such as "Left Shift or Right Shift". Throws FormatException when a key is unknown.</summary>
    public static KeyBinding Parse(string text)
    {
        var options = new List<List<ushort>>();
        foreach (var part in System.Text.RegularExpressions.Regex.Split(text ?? "", @"\s+or\s+|\|", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var keys = new List<ushort>();
            foreach (var raw in part.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string name = raw.Replace(" ", "");
                keys.Add(Sided.TryGetValue(name, out var vk) ? vk : KeyParser.ParseKey(name));
            }
            if (keys.Count > 0) options.Add(keys);
        }
        if (options.Count == 0) throw new FormatException("No key was given.");
        return new KeyBinding(options);
    }

    public static bool TryParse(string text, out KeyBinding binding)
    {
        try { binding = Parse(text); return true; }
        catch (FormatException) { binding = new KeyBinding([]); return false; }
    }

    public static bool IsModifier(ushort vk) => vk is 0x10 or 0x11 or 0x12 or LShift or RShift or LCtrl or RCtrl or LAlt or RAlt or LWin or RWin;

    /// <summary>True when a key named in a shortcut is satisfied by a key Windows reports as held.</summary>
    public static bool Satisfies(ushort wanted, ushort held) => wanted == held || wanted switch
    {
        0x10 => held is LShift or RShift,
        0x11 => held is LCtrl or RCtrl,
        0x12 => held is LAlt or RAlt,
        LWin => held is RWin,   // "Win" means either Windows key
        _ => false,
    };

    /// <summary>Modifiers first (Ctrl, Alt, Shift, Win), then the rest, so "Space + Ctrl" reads as "Ctrl + Space".</summary>
    private static List<ushort> Order(IEnumerable<ushort> keys) =>
        keys.OrderBy(k => k switch
        {
            0x11 or LCtrl or RCtrl => 0, 0x12 or LAlt or RAlt => 1, 0x10 or LShift or RShift => 2, LWin or RWin => 3, _ => 4,
        }).ThenBy(k => k).ToList();

    public static string KeyName(ushort vk) => vk switch
    {
        LShift => "Left Shift", RShift => "Right Shift", LCtrl => "Left Ctrl", RCtrl => "Right Ctrl",
        LAlt => "Left Alt", RAlt => "Right Alt", LWin => "Win", RWin => "Right Win",
        0x10 => "Shift", 0x11 => "Ctrl", 0x12 => "Alt",
        0x13 => "Pause", 0x91 => "Scroll Lock", 0x90 => "Num Lock", 0x14 => "Caps Lock", 0x2C => "Print Screen",
        0x21 => "Page Up", 0x22 => "Page Down", 0x5D => "Menu",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
        0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`", 0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
        _ => Cap(KeyParser.Describe(new KeyChord([], vk))),
    };

    private static string Cap(string s) => s.Length > 1 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    public static string Describe(IReadOnlyList<ushort> option) => string.Join(" + ", option.Select(KeyName));

    /// <summary>The text stored in settings, such as "Left Shift or Right Shift".</summary>
    public override string ToString() => string.Join(" or ", Options.Select(Describe));

    /// <summary>
    /// A short form for labels: "Left Shift or Right Shift" becomes "Shift". Other bindings are
    /// shown in full.
    /// </summary>
    public string Short()
    {
        var sides = new[] { (LShift, RShift, "Shift"), (LCtrl, RCtrl, "Ctrl"), (LAlt, RAlt, "Alt") };
        if (Options.Count == 2 && Options.All(o => o.Count == 1))
            foreach (var (l, r, name) in sides)
                if (Options.Any(o => o[0] == l) && Options.Any(o => o[0] == r)) return name;
        return ToString();
    }

    // Keys used for typing. One of them alone would stop working in every other app.
    private static bool IsTypingKey(ushort vk) =>
        vk is >= 0x30 and <= 0x5A or 0x20 or 0x0D or 0x09 or 0x08 or 0x2E or 0x2D or >= 0x21 and <= 0x28
           or >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDE or >= 0x60 and <= 0x6F or 0x1B;

    /// <summary>Why one option can't be used, or null when it is fine.</summary>
    public static string? Problem(IReadOnlyList<ushort> option)
    {
        if (option.Count == 0) return "Press at least one key.";
        if (option.Count > MaxKeys) return $"Use at most {MaxKeys} keys together.";
        var plain = option.Where(k => !IsModifier(k)).ToList();
        if (plain.Count > 1) return "Use one ordinary key, with Ctrl, Alt, Shift or Win if you like.";
        if (plain.Count == 1 && option.Count == 1 && IsTypingKey(plain[0]))
            return $"{KeyName(plain[0])} alone is used for typing. Add Ctrl, Alt or Shift, or pick a key like F9.";
        if (option.Any(k => k is LWin or RWin) && option.Count == 1) return "The Windows key alone opens Start. Add another key.";
        return null;
    }

    public string? Problem() => Options.Count == 0 ? "No key is set." : Options.Count > MaxOptions ? $"Use at most {MaxOptions} choices." : Options.Select(Problem).FirstOrDefault(p => p != null);
}

public enum HotkeyKind { Press, Hold }
public enum HotkeySignal { None, Pressed, HoldStart, HoldEnd, HoldCancel }

/// <summary>
/// Watches key presses and says when a <see cref="KeyBinding"/> is used. Pure logic, fed by the
/// keyboard hook. A shortcut counts only when exactly its keys are held.
/// <list type="bullet">
/// <item>Press: fires on the key that completes it, and that key is kept from other apps. A shortcut
/// of modifiers only (such as Ctrl + Alt) fires when it is let go without another key in between,
/// so Ctrl + Alt + Delete still works.</item>
/// <item>Hold (push to talk): starts on the completing key. A shortcut of modifiers only (such as
/// Left Shift) starts after a short hold with no other key, and is cancelled if another key is
/// pressed, so typing a capital letter never opens the mic. Modifiers are never kept from other apps.</item>
/// </list>
/// </summary>
public sealed class HotkeyMatcher(KeyBinding binding, HotkeyKind kind, int holdDelayMs = 250)
{
    private readonly HashSet<ushort> _held = [];
    private int _armed = -1;       // option matched, waiting (modifiers only)
    private long _armedAt;
    private int _active = -1;      // hold under way
    private ushort _swallowUp;     // the key-up that belongs to a key kept from other apps

    public KeyBinding Binding { get; } = binding;
    public bool HoldActive => _active >= 0;
    public bool HoldPending => kind == HotkeyKind.Hold && _armed >= 0 && _active < 0;
    public int HoldDelayMs => holdDelayMs;

    private static bool ModOnly(IReadOnlyList<ushort> o) => o.All(KeyBinding.IsModifier);

    private int ExactMatch()
    {
        for (int i = 0; i < Binding.Options.Count; i++)
        {
            var o = Binding.Options[i];
            if (o.All(w => _held.Any(h => KeyBinding.Satisfies(w, h))) && _held.All(h => o.Any(w => KeyBinding.Satisfies(w, h))))
                return i;
        }
        return -1;
    }

    private bool InOption(int index, ushort vk) => index >= 0 && Binding.Options[index].Any(w => KeyBinding.Satisfies(w, vk));

    /// <returns>What happened, and whether this key event should be kept from other apps.</returns>
    public (HotkeySignal Signal, bool Swallow) OnKey(ushort vk, bool down, long nowMs)
    {
        if (down)
        {
            if (!_held.Add(vk)) return (HotkeySignal.None, _swallowUp == vk); // held down: auto-repeat

            if (kind == HotkeyKind.Hold)
            {
                if (_active >= 0)
                {
                    if (ModOnly(Binding.Options[_active]) && !InOption(_active, vk)) { _active = -1; return (HotkeySignal.HoldCancel, false); }
                    return (HotkeySignal.None, false);
                }
                _armed = -1; // a new key spoils a hold that was waiting
                int i = ExactMatch();
                if (i < 0) return (HotkeySignal.None, false);
                if (ModOnly(Binding.Options[i])) { _armed = i; _armedAt = nowMs; return (HotkeySignal.None, false); }
                _active = i;
                bool keep = !KeyBinding.IsModifier(vk);
                if (keep) _swallowUp = vk;
                return (HotkeySignal.HoldStart, keep);
            }
            else
            {
                _armed = -1;
                int i = ExactMatch();
                if (i < 0) return (HotkeySignal.None, false);
                if (ModOnly(Binding.Options[i])) { _armed = i; return (HotkeySignal.None, false); }
                if (KeyBinding.IsModifier(vk)) return (HotkeySignal.None, false); // fires on the ordinary key
                _swallowUp = vk;
                return (HotkeySignal.Pressed, true);
            }
        }

        _held.Remove(vk);
        bool swallow = _swallowUp == vk;
        if (swallow) _swallowUp = 0;
        if (kind == HotkeyKind.Hold)
        {
            if (_active >= 0 && InOption(_active, vk)) { _active = -1; return (HotkeySignal.HoldEnd, swallow); }
            if (_armed >= 0 && InOption(_armed, vk)) _armed = -1;
            return (HotkeySignal.None, swallow);
        }
        if (_armed >= 0 && InOption(_armed, vk)) { _armed = -1; return (HotkeySignal.Pressed, swallow); }
        return (HotkeySignal.None, swallow);
    }

    /// <summary>Starts a waiting hold once it has been held long enough.</summary>
    public HotkeySignal Tick(long nowMs)
    {
        if (!HoldPending || nowMs - _armedAt < holdDelayMs || ExactMatch() != _armed) return HotkeySignal.None;
        _active = _armed;
        _armed = -1;
        return HotkeySignal.HoldStart;
    }

    /// <summary>Drops keys that are no longer down (a key-up can be missed, for example at the lock screen).</summary>
    public void Prune(Func<ushort, bool> isDown) => _held.RemoveWhere(k => !isDown(k));

    public void Reset() { _held.Clear(); _armed = -1; _active = -1; _swallowUp = 0; }
}
