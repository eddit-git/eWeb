using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace eWeb.Core;

public enum ThemeSwitching { Fixed, Windows, Schedule }
public enum InterfaceDensity { Compact, Comfortable, Touch }
public enum WindowMaterial { None, Mica, Acrylic }

public enum ThemeColor
{
    Background, SecondaryBackground, Surface, ElevatedSurface, HoverSurface, Accent, SecondaryAccent, Highlight, OnAccent,
    Text, SecondaryText, MutedText, Success, Warning, Error, Border,
    GradientStart, GradientEnd, BackdropStart, BackdropEnd, Window, Toolbar, Tab, ActiveTab, ActiveTabText, Sidebar,
}

public enum ThemeNumber { CornerRadius, GlassOpacity, Blur, Shadow, FontSize, Spacing, AnimationSpeed, IconSize, ToolbarHeight, TabHeight }

/// <param name="Fallback">The color used when a theme does not mention this one.</param>
public sealed record ThemeColorInfo(ThemeColor Color, string Title, string Group, ThemeColor? Fallback = null);

public sealed record ThemeNumberInfo(ThemeNumber Number, string Title, double Minimum, double Maximum, double Step, double Default);

/// <summary>Colors and measures of the interface. Whatever a theme does not mention comes from Midnight Glass.</summary>
public sealed record Theme(string Id, string Name, bool IsDark, IReadOnlyDictionary<ThemeColor, string> Colors)
{
    public const string DefaultFont = "Segoe UI Variable Text";

    public IReadOnlyDictionary<ThemeNumber, double> Numbers { get; init; } = new Dictionary<ThemeNumber, double>();
    public string Font { get; init; } = DefaultFont;

    public static IReadOnlyList<ThemeColorInfo> ColorParts { get; } =
    [
        new(ThemeColor.Accent, "Primary accent", "Accents"), new(ThemeColor.SecondaryAccent, "Secondary accent", "Accents"), new(ThemeColor.Highlight, "Links and focus", "Accents"), new(ThemeColor.OnAccent, "Text on accents", "Accents"),
        new(ThemeColor.GradientStart, "Accent gradient, start", "Accents", ThemeColor.Accent), new(ThemeColor.GradientEnd, "Accent gradient, end", "Accents", ThemeColor.SecondaryAccent),
        new(ThemeColor.Window, "Window", "Window", ThemeColor.Background), new(ThemeColor.Toolbar, "Toolbar", "Window", ThemeColor.Window), new(ThemeColor.Tab, "Tabs", "Window", ThemeColor.Window),
        new(ThemeColor.ActiveTab, "Active tab", "Window", ThemeColor.ElevatedSurface), new(ThemeColor.ActiveTabText, "Title of the active tab", "Window", ThemeColor.Text), new(ThemeColor.Sidebar, "Side panel", "Window", ThemeColor.SecondaryBackground),
        new(ThemeColor.Background, "Pages of eWeb", "Surfaces"), new(ThemeColor.SecondaryBackground, "Lists and menus", "Surfaces"), new(ThemeColor.Surface, "Cards and fields", "Surfaces"), new(ThemeColor.ElevatedSurface, "Buttons", "Surfaces"),
        new(ThemeColor.HoverSurface, "Under the pointer", "Surfaces"), new(ThemeColor.Border, "Borders", "Surfaces"), new(ThemeColor.BackdropStart, "New tab gradient, start", "Surfaces", ThemeColor.Background), new(ThemeColor.BackdropEnd, "New tab gradient, end", "Surfaces", ThemeColor.ElevatedSurface),
        new(ThemeColor.Text, "Text", "Text and signs"), new(ThemeColor.SecondaryText, "Secondary text", "Text and signs"), new(ThemeColor.MutedText, "Hints", "Text and signs"), new(ThemeColor.Success, "Success", "Text and signs"), new(ThemeColor.Warning, "Warnings", "Text and signs"), new(ThemeColor.Error, "Errors", "Text and signs"),
    ];

    public static IReadOnlyList<ThemeNumberInfo> NumberParts { get; } =
    [
        new(ThemeNumber.CornerRadius, "Rounded corners", 0, 20, 1, 10), new(ThemeNumber.GlassOpacity, "Opacity of glass", 0.3, 1, 0.05, 0.75), new(ThemeNumber.Blur, "Blur of the new tab picture", 0, 40, 1, 0), new(ThemeNumber.Shadow, "Shadows", 0, 1, 0.05, 0.45),
        new(ThemeNumber.FontSize, "Text size", 11, 17, 0.5, 13), new(ThemeNumber.IconSize, "Icon size", 11, 20, 0.5, 14), new(ThemeNumber.Spacing, "Spacing", 0.7, 1.5, 0.05, 1),
        new(ThemeNumber.ToolbarHeight, "Height of the toolbar buttons", 28, 48, 1, 34), new(ThemeNumber.TabHeight, "Height of the tabs", 28, 48, 1, 36), new(ThemeNumber.AnimationSpeed, "Speed of animations", 0.25, 2, 0.25, 1),
    ];

    public string Get(ThemeColor color)
    {
        if (Colors.TryGetValue(color, out var value)) return value;
        return ColorParts.First(p => p.Color == color).Fallback is { } fallback ? Get(fallback) : Themes.Default.Colors[color];
    }

    public double Get(ThemeNumber number) => Numbers.TryGetValue(number, out var value) ? value : NumberParts.First(p => p.Number == number).Default;

    public Theme With(ThemeColor color, string? value) => this with { Colors = Change(Colors, color, value) };
    public Theme With(ThemeNumber number, double? value) => this with { Numbers = Change(Numbers, number, value is { } set && set != NumberParts.First(p => p.Number == number).Default ? set : null) };

    private static Dictionary<TKey, string> Change<TKey>(IReadOnlyDictionary<TKey, string> values, TKey key, string? value) where TKey : notnull
    {
        var changed = new Dictionary<TKey, string>(values);
        if (value is null) changed.Remove(key);
        else changed[key] = value;
        return changed;
    }

    private static Dictionary<TKey, double> Change<TKey>(IReadOnlyDictionary<TKey, double> values, TKey key, double? value) where TKey : notnull
    {
        var changed = new Dictionary<TKey, double>(values);
        if (value is { } set) changed[key] = set;
        else changed.Remove(key);
        return changed;
    }

    /// <summary>The contrast between two colors as WCAG defines it, from 1 to 21.</summary>
    public static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static bool IsColor(string text) => text.Length == 7 && text[0] == '#' && text.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;

    private static double Luminance(string color)
    {
        return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);

        double Part(int index)
        {
            var value = int.Parse(color.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}

public static class Themes
{
    public static Theme Default { get; } = Create("midnight-glass", "Midnight Glass", true, "#0B1019 #101826 #141E2D #1B2A3D #24354B #1E90FF #7064FF #38BDF8 #FFFFFF #E8F0FC #94A7BF #64748B #34D399 #FBBF24 #F87171 #26364C",
        (ThemeColor.BackdropEnd, "#14243B"));

    /// <summary>Nord, Solarized and Dracula use the published colors of those palettes. See THIRD_PARTY_NOTICES.md.</summary>
    public static IReadOnlyList<Theme> BuiltIn { get; } =
    [
        Default,
        Create("deep-ocean", "Deep Ocean", true, "#04151F #071E2B #0A2636 #103447 #17455C #14B8C4 #2F7DE1 #5EEAD4 #04151F #E0F4F7 #8FB7C2 #5F8A97 #4ADE9A #F6C453 #FB7F7F #16404F"),
        Create("amoled-black", "AMOLED Black", true, "#000000 #060606 #0D0D0D #181818 #262626 #3D8BFF #9B6BFF #66B2FF #FFFFFF #F2F2F2 #A3A3A3 #757575 #3DDC97 #FFC53D #FF6B6B #242424", (ThemeColor.BackdropEnd, "#000000")),
        Create("arctic-frost", "Arctic Frost", false, "#EAF1F8 #F4F8FC #FFFFFF #DCE7F2 #CBDAE9 #1769C2 #5A4FCF #0B62B8 #FFFFFF #12243A #435972 #60748A #0B7A4B #8A5A00 #C22F2F #BFD0E1"),
        Create("cyber-violet", "Cyber Violet", true, "#0F0820 #170D2E #1E123B #2B1A52 #3A246D #A855F7 #EC4899 #F0ABFC #FFFFFF #F3E8FF #B9A3D9 #8A74AD #4ADE80 #FACC15 #FB7185 #3A2663"),
        Create("emerald-night", "Emerald Night", true, "#06140F #0A1D16 #0E261D #163629 #1F4938 #10B981 #22A6B8 #6EE7B7 #04130D #E3F7EE #8FBBA7 #628A78 #4ADE80 #FBBF24 #F87171 #1C4031"),
        Create("crimson-noir", "Crimson Noir", true, "#120A0C #1A0F12 #221418 #321C22 #45262E #E5484D #B83280 #FF8F92 #FFFFFF #FBEBED #C6A2A8 #94727A #4ADE80 #FBBF24 #FF7B72 #40242B"),
        Create("nord", "Nord", true, "#2E3440 #343B49 #3B4252 #434C5E #4C566A #88C0D0 #B48EAD #8FBCBB #2E3440 #ECEFF4 #CBD3E1 #97A3B8 #A3BE8C #EBCB8B #E58C95 #4C566A"),
        Create("solarized-dark", "Solarized Dark", true, "#002B36 #04313D #073642 #0D4250 #15505F #268BD2 #6C71C4 #2AA198 #FDF6E3 #EEE8D5 #93A1A1 #839496 #9DB300 #D6A000 #F0605B #16505F"),
        Create("dracula", "Dracula", true, "#282A36 #2E303E #343746 #44475A #535770 #BD93F9 #FF79C6 #8BE9FD #282A36 #F8F8F2 #C3C6DA #8F9BC7 #50FA7B #F1FA8C #FF7A7A #4B4F66"),
        Create("minimal-light", "Minimal Light", false, "#F6F7F9 #FFFFFF #FFFFFF #ECEEF2 #DFE3E9 #2563EB #7C3AED #1D4ED8 #FFFFFF #171A21 #4B5563 #6B7280 #067647 #92600A #B42318 #D5DAE1"),
    ];

    private static Theme Create(string id, string name, bool isDark, string colors, params (ThemeColor Color, string Value)[] more)
    {
        // In the order of the first members of ThemeColor.
        var values = colors.Split(' ').Select((value, index) => ((ThemeColor)index, value[..7])).Concat(more.Select(m => (m.Color, m.Value)));
        return new Theme(id, name, isDark, values.ToDictionary(v => v.Item1, v => v.Item2));
    }

    public static IReadOnlyList<Theme> GetOwn(ISettingsService settings) => ThemeFile.ReadList(settings.Get(BrowserSettings.OwnThemes)) ?? [];

    public static IReadOnlyList<Theme> GetAll(ISettingsService settings) => [.. BuiltIn, .. GetOwn(settings)];

    public static Theme Find(ISettingsService settings, string id) => GetAll(settings).FirstOrDefault(t => t.Id == id) ?? Default;

    /// <summary>Adds a theme of the user or replaces the one with the same id.</summary>
    public static void Keep(ISettingsService settings, Theme theme)
    {
        var own = GetOwn(settings).ToList();
        var index = own.FindIndex(t => t.Id == theme.Id);
        if (index < 0) own.Add(theme);
        else own[index] = theme;
        settings.Set(BrowserSettings.OwnThemes, ThemeFile.WriteList(own));
    }

    public static void Delete(ISettingsService settings, string id)
    {
        settings.Set(BrowserSettings.OwnThemes, ThemeFile.WriteList([.. GetOwn(settings).Where(t => t.Id != id)]));
        foreach (var setting in new[] { BrowserSettings.Theme, BrowserSettings.LightTheme })
            if (settings.Get(setting) == id) settings.Reset(setting);
    }

    /// <summary>The theme that applies now.</summary>
    public static Theme GetCurrent(ISettingsService settings, TimeSpan time, bool isWindowsLight)
    {
        var isLight = settings.Get(BrowserSettings.ThemeMode) switch
        {
            ThemeSwitching.Windows => isWindowsLight,
            ThemeSwitching.Schedule => IsDay(time.TotalHours, settings.Get(BrowserSettings.DayStart), settings.Get(BrowserSettings.NightStart)),
            _ => false,
        };
        return Find(settings, settings.Get(isLight ? BrowserSettings.LightTheme : BrowserSettings.Theme));
    }

    /// <summary>Works for days that end after midnight too.</summary>
    internal static bool IsDay(double hour, int start, int end) => start <= end ? hour >= start && hour < end : hour >= start || hour < end;
}

/// <summary>The versioned JSON file of a theme.</summary>
public static class ThemeFile
{
    private const string Format = "eweb-theme";
    private const int Version = 1;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Write(Theme theme) =>
        new JsonObject { ["format"] = Format, ["version"] = Version, ["theme"] = ToJson(theme) }.ToJsonString(Indented);

    /// <exception cref="FormatException">The text is not a theme that this version can read.</exception>
    public static Theme Read(string text)
    {
        var root = Parse(text) as JsonObject;
        if (Text(root?["format"]) != Format) throw new FormatException("This file is not an eWeb theme.");
        if (Number(root!["version"]) is not { } version || version > Version) throw new FormatException("This theme was made for a newer version of eWeb.");
        return FromJson(root["theme"]) ?? throw new FormatException("This theme has no name or contains a color that cannot be read.");
    }

    internal static string WriteList(IReadOnlyList<Theme> themes) => themes.Count == 0 ? "" : new JsonArray([.. themes.Select(ToJson)]).ToJsonString();

    /// <returns>Null when the text is damaged.</returns>
    internal static IReadOnlyList<Theme>? ReadList(string text)
    {
        if (text.Length == 0) return [];
        return Parse(text) is JsonArray array ? [.. array.Select(FromJson).OfType<Theme>()] : null;
    }

    private static JsonObject ToJson(Theme theme) => new()
    {
        ["id"] = theme.Id, ["name"] = theme.Name, ["dark"] = theme.IsDark, ["font"] = theme.Font,
        ["colors"] = new JsonObject(theme.Colors.Select(c => KeyValuePair.Create(c.Key.ToString(), (JsonNode?)c.Value))),
        ["measures"] = new JsonObject(theme.Numbers.Select(n => KeyValuePair.Create(n.Key.ToString(), (JsonNode?)n.Value))),
    };

    private static Theme? FromJson(JsonNode? node)
    {
        if (node is not JsonObject json || Text(json["name"])?.Trim() is not { Length: > 0 and <= 60 } name) return null;
        var colors = new Dictionary<ThemeColor, string>();
        foreach (var (key, value) in json["colors"] as JsonObject ?? [])
        {
            // Names that a later version added are left out, broken colors are an error.
            if (!Enum.TryParse<ThemeColor>(key, out var color) || !Enum.IsDefined(color)) continue;
            if (Text(value) is not { } text || !Theme.IsColor(text)) return null;
            colors[color] = text.ToUpperInvariant();
        }
        var numbers = new Dictionary<ThemeNumber, double>();
        foreach (var (key, value) in json["measures"] as JsonObject ?? [])
        {
            if (!Enum.TryParse<ThemeNumber>(key, out var number) || Theme.NumberParts.FirstOrDefault(p => p.Number == number) is not { } part) continue;
            if (Number(value) is { } measure) numbers[number] = Math.Clamp(measure, part.Minimum, part.Maximum);
        }
        var id = Text(json["id"]) is { Length: > 0 and <= 60 } given && Themes.BuiltIn.All(t => t.Id != given) ? given : Guid.NewGuid().ToString("N");
        return new Theme(id, name, json["dark"] is JsonValue dark && dark.TryGetValue(out bool isDark) && isDark, colors)
        {
            Numbers = numbers, Font = Text(json["font"])?.Trim() is { Length: > 0 and <= 80 } font ? font : Theme.DefaultFont,
        };
    }

    private static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number) ? number : null;
}