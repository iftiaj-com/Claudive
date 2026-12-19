namespace Claudive.Core.Input;

/// <summary>A key press with modifiers, as virtual-key codes.</summary>
public sealed record KeyChord(IReadOnlyList<ushort> Modifiers, ushort Key)
{
    public bool HasModifier(ushort vk) => Modifiers.Contains(vk);
}

/// <summary>Turns text like "ctrl+shift+s" or "alt+f4 enter" into key codes. Pure logic, no Win32 calls.</summary>
public static class KeyParser
{
    public const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B;
    public const ushort VK_RETURN = 0x0D, VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_BACK = 0x08, VK_DELETE = 0x2E;

    private static readonly Dictionary<string, ushort> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = VK_CONTROL, ["control"] = VK_CONTROL,
        ["shift"] = VK_SHIFT,
        ["alt"] = VK_MENU, ["option"] = VK_MENU,
        ["win"] = VK_LWIN, ["windows"] = VK_LWIN, ["meta"] = VK_LWIN, ["super"] = VK_LWIN, ["cmd"] = VK_LWIN,
    };

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = VK_RETURN, ["return"] = VK_RETURN,
        ["tab"] = VK_TAB,
        ["esc"] = VK_ESCAPE, ["escape"] = VK_ESCAPE,
        ["space"] = VK_SPACE, ["spacebar"] = VK_SPACE,
        ["backspace"] = VK_BACK, ["bksp"] = VK_BACK,
        ["delete"] = VK_DELETE, ["del"] = VK_DELETE,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["capslock"] = 0x14, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C,
        ["apps"] = 0x5D, ["menu"] = 0x5D,
        ["plus"] = 0xBB, ["equals"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE, ["dot"] = 0xBE,
        ["slash"] = 0xBF, ["backslash"] = 0xDC, ["semicolon"] = 0xBA, ["quote"] = 0xDE, ["backtick"] = 0xC0,
        ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD, ["playpause"] = 0xB3,
        // A bare modifier can also be the main key, for example "win" to open Start.
        ["win"] = VK_LWIN, ["windows"] = VK_LWIN, ["ctrl"] = VK_CONTROL, ["shift"] = VK_SHIFT, ["alt"] = VK_MENU,
    };

    private static readonly Dictionary<char, ushort> Punctuation = new()
    {
        [';'] = 0xBA, ['='] = 0xBB, [','] = 0xBC, ['-'] = 0xBD, ['.'] = 0xBE, ['/'] = 0xBF, ['`'] = 0xC0,
        ['['] = 0xDB, ['\\'] = 0xDC, [']'] = 0xDD, ['\''] = 0xDE,
    };

    /// <summary>Keys that take the "extended" flag when injected.</summary>
    public static bool IsExtended(ushort vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D;

    /// <summary>Parses one or more chords separated by spaces. Throws FormatException on a key it does not know.</summary>
    public static List<KeyChord> ParseSequence(string text)
    {
        var result = new List<KeyChord>();
        foreach (var part in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            result.Add(ParseChord(part));
        if (result.Count == 0) throw new FormatException("No key was given.");
        return result;
    }

    public static KeyChord ParseChord(string text)
    {
        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) throw new FormatException($"Unknown key \"{text}\".");

        var mods = new List<ushort>();
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            if (!Modifiers.TryGetValue(tokens[i], out var m))
                throw new FormatException($"\"{tokens[i]}\" is not a modifier. Use ctrl, shift, alt or win.");
            if (!mods.Contains(m)) mods.Add(m);
        }
        return new KeyChord(mods, ParseKey(tokens[^1]));
    }

    public static ushort ParseKey(string name)
    {
        if (Named.TryGetValue(name, out var vk)) return vk;
        if (name.Length == 1)
        {
            char c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
            if (Punctuation.TryGetValue(name[0], out vk)) return vk;
        }
        if ((name[0] is 'f' or 'F') && int.TryParse(name.AsSpan(1), out int n) && n is >= 1 and <= 24)
            return (ushort)(0x70 + n - 1);
        throw new FormatException($"Unknown key \"{name}\".");
    }

    /// <summary>Chords Claudive refuses to send, with the reason. Null means the chord is fine.</summary>
    public static string? BlockedReason(KeyChord chord)
    {
        if (chord.HasModifier(VK_LWIN) && chord.Key == 'L') return "Locking the PC is left to the user.";
        if (chord.HasModifier(VK_CONTROL) && chord.HasModifier(VK_MENU) && chord.Key == VK_DELETE)
            return "Ctrl+Alt+Delete is left to the user.";
        return null;
    }

    public static string Describe(KeyChord chord)
    {
        static string Name(ushort vk) => vk switch
        {
            VK_CONTROL => "Ctrl", VK_SHIFT => "Shift", VK_MENU => "Alt", VK_LWIN => "Win",
            VK_RETURN => "Enter", VK_TAB => "Tab", VK_ESCAPE => "Esc", VK_SPACE => "Space",
            VK_BACK => "Backspace", VK_DELETE => "Delete",
            >= 0x70 and <= 0x87 => "F" + (vk - 0x70 + 1),
            >= 0x30 and <= 0x5A => ((char)vk).ToString(),
            _ => Named.FirstOrDefault(kv => kv.Value == vk).Key ?? $"0x{vk:X2}",
        };
        return string.Join("+", chord.Modifiers.Select(Name).Append(Name(chord.Key)));
    }
}
