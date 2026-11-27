namespace Watchtower.Core.Hotkeys;

/// <summary>Global hotkey actions, in display order.</summary>
public enum HotkeyAction
{
    RoshanKilled,
    TormentorKilled,
    Undo,
    Mute,
    DraftRescan,
    InteractiveMode,
}

/// <summary>Modifier flags; values match Win32 MOD_ALT / MOD_CONTROL / MOD_SHIFT / MOD_WIN.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>A key combination such as "Ctrl+Shift+F9".</summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, string Key, uint VirtualKey)
{
    /// <summary>Canonical text, modifiers in fixed order: "Ctrl+Alt+Shift+Win+Key".</summary>
    public override string ToString() => Format(Modifiers, Key);

    public static string Format(HotkeyModifiers modifiers, string key)
    {
        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(key);
        return string.Join("+", parts);
    }

    /// <summary>Parses "Ctrl+Shift+F9" (case-insensitive; aliases like "Control", "Num1", "PgUp" accepted).</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture, out string? error)
    {
        gesture = default;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "No key combination given.";
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        string? key = null;
        uint virtualKey = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0)
            {
                error = $"\"{text}\" is not a key combination.";
                return false;
            }

            var modifier = raw.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Win,
                _ => HotkeyModifiers.None,
            };
            if (modifier != HotkeyModifiers.None)
            {
                modifiers |= modifier;
                continue;
            }

            if (key is not null)
            {
                error = $"\"{text}\" has more than one main key.";
                return false;
            }

            if (!HotkeyKeys.TryGetVirtualKey(raw, out virtualKey, out var canonical))
            {
                error = $"\"{raw}\" is not a supported key.";
                return false;
            }

            key = canonical;
        }

        if (key is null)
        {
            error = "Add a main key, not just modifiers (for example Ctrl+Shift+F9).";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key, virtualKey);
        return true;
    }
}

/// <summary>Rules that keep hotkeys from breaking Dota controls or typing.</summary>
public static class HotkeyRules
{
    /// <summary>Keys that are safe on their own because no game or text input uses them.</summary>
    private static readonly HashSet<string> SafeWithoutModifier = new(StringComparer.OrdinalIgnoreCase)
    {
        "F13", "F14", "F15", "F16", "F17", "F18", "F19", "F20", "F21", "F22", "F23", "F24", "Pause", "ScrollLock",
    };

    /// <summary>Returns an error (the gesture is refused) or a warning (allowed, but worth knowing).</summary>
    public static (string? Error, string? Warning) Check(HotkeyGesture gesture)
    {
        var modifiers = gesture.Modifiers & ~HotkeyModifiers.Shift;
        if (modifiers == HotkeyModifiers.None && !SafeWithoutModifier.Contains(gesture.Key))
        {
            return ($"{gesture} would stop Dota (and chat) from receiving that key. Add Ctrl or Alt.", null);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control) && gesture.Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            return (null, "Ctrl+Alt is AltGr on many European keyboards, so this may clash with typing special characters.");
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            return (null, "Windows reserves many Win-key shortcuts; this one may not be available.");
        }

        return (null, null);
    }
}

/// <summary>Supported key names and their Windows virtual-key codes.</summary>
public static class HotkeyKeys
{
    private static readonly Dictionary<string, uint> ByName = Build();
    private static readonly Dictionary<uint, string> ByCode = ByName
        .GroupBy(pair => pair.Value)
        .ToDictionary(group => group.Key, group => group.First().Key);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PgUp"] = "PageUp",
        ["PgDn"] = "PageDown",
        ["PageDn"] = "PageDown",
        ["Del"] = "Delete",
        ["Ins"] = "Insert",
        ["Scroll"] = "ScrollLock",
        ["Break"] = "Pause",
        ["Equals"] = "Plus",
        ["Return"] = "Enter",
    };

    public static bool TryGetVirtualKey(string name, out uint virtualKey, out string canonical)
    {
        var lookup = Aliases.TryGetValue(name, out var alias) ? alias : name;
        if (lookup.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && !lookup.StartsWith("Numpad", StringComparison.OrdinalIgnoreCase))
        {
            lookup = "Numpad" + lookup[3..];
        }

        foreach (var (key, code) in ByName)
        {
            if (string.Equals(key, lookup, StringComparison.OrdinalIgnoreCase))
            {
                virtualKey = code;
                canonical = key;
                return true;
            }
        }

        virtualKey = 0;
        canonical = string.Empty;
        return false;
    }

    /// <summary>Name for a virtual-key code (used by the hotkey recorder), or null if unsupported.</summary>
    public static string? NameFor(uint virtualKey) => ByCode.GetValueOrDefault(virtualKey);

    private static Dictionary<string, uint> Build()
    {
        var keys = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (uint i = 0; i < 24; i++)
        {
            keys[$"F{i + 1}"] = 0x70 + i;
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            keys[c.ToString()] = c;
        }

        for (uint i = 0; i < 10; i++)
        {
            keys[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = 0x30 + i;
            keys[$"Numpad{i}"] = 0x60 + i;
        }

        keys["NumpadMultiply"] = 0x6A;
        keys["NumpadAdd"] = 0x6B;
        keys["NumpadSubtract"] = 0x6D;
        keys["NumpadDecimal"] = 0x6E;
        keys["NumpadDivide"] = 0x6F;
        keys["Insert"] = 0x2D;
        keys["Delete"] = 0x2E;
        keys["Home"] = 0x24;
        keys["End"] = 0x23;
        keys["PageUp"] = 0x21;
        keys["PageDown"] = 0x22;
        keys["Up"] = 0x26;
        keys["Down"] = 0x28;
        keys["Left"] = 0x25;
        keys["Right"] = 0x27;
        keys["Pause"] = 0x13;
        keys["ScrollLock"] = 0x91;
        keys["Space"] = 0x20;
        keys["Enter"] = 0x0D;
        keys["Minus"] = 0xBD;
        keys["Plus"] = 0xBB;
        keys["Comma"] = 0xBC;
        keys["Period"] = 0xBE;
        keys["Semicolon"] = 0xBA;
        keys["Slash"] = 0xBF;
        keys["Backquote"] = 0xC0;
        keys["OpenBracket"] = 0xDB;
        keys["Backslash"] = 0xDC;
        keys["CloseBracket"] = 0xDD;
        keys["Quote"] = 0xDE;
        return keys;
    }
}
