using System.Windows.Input;

namespace eWeb.UI.Shell;

/// <summary>A key combination, written like <c>Ctrl+Shift+P</c>.</summary>
public readonly record struct Shortcut(Key Key, ModifierKeys Modifiers)
{
    private static readonly Dictionary<string, Key> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // The first name of a key is the one shown.
        [","] = Key.OemComma, ["."] = Key.OemPeriod, ["-"] = Key.OemMinus,
        ["Plus"] = Key.OemPlus, ["Minus"] = Key.OemMinus, ["Comma"] = Key.OemComma, ["Period"] = Key.OemPeriod,
        ["PageUp"] = Key.PageUp, ["PageDown"] = Key.PageDown, ["Esc"] = Key.Escape,
    };

    public bool IsModifier => Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System;

    public static Shortcut? TryParse(string text)
    {
        var modifiers = ModifierKeys.None;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        foreach (var part in parts[..^1])
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": modifiers |= ModifierKeys.Control; break;
                case "SHIFT": modifiers |= ModifierKeys.Shift; break;
                case "ALT": modifiers |= ModifierKeys.Alt; break;
                default: return null;
            }
        }
        var name = parts[^1];
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) return new(Key.D0 + (name[0] - '0'), modifiers);
        if (Names.TryGetValue(name, out var named)) return new(named, modifiers);
        return name.Length > 0 && !char.IsAsciiDigit(name[0]) && Enum.TryParse<Key>(name, ignoreCase: true, out var key) ? new(key, modifiers) : null;
    }

    public static Shortcut Parse(string text) => TryParse(text) ?? throw new FormatException($"'{text}' is not a key combination.");

    /// <summary>The combination being pressed, with number pad digits treated like the top row.</summary>
    public static Shortcut FromEvent(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is >= Key.NumPad0 and <= Key.NumPad9) key = Key.D0 + (key - Key.NumPad0);
        return new(key switch { Key.Add => Key.OemPlus, Key.Subtract => Key.OemMinus, _ => key }, Keyboard.Modifiers);
    }

    public override string ToString()
    {
        var key = Key;
        var name = Names.FirstOrDefault(n => n.Value == key).Key
            ?? (key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString());
        return (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "")
            + (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + name;
    }
}
