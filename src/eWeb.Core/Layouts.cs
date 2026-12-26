using System.Text.Json;
using System.Text.Json.Nodes;

namespace eWeb.Core;

/// <summary>An arrangement of the window: one value for every setting in <see cref="Layouts.Parts"/> that differs from the default.</summary>
public sealed record Layout(string Name, string Description, IReadOnlyDictionary<SettingDefinition, object> Values);

public static class Layouts
{
    public const string DefaultToolbar = "window.sidebar,page.back,page.forward,page.reload,address,downloads,addons,shield,youtube,profile,menu";
    public const string DefaultSections = "bookmarks,history,downloads,reading,workspaces,tabs,notes,vault,privacy,permissions,tools,panels";
    private const string Bare = "page.back,page.reload,address,menu";
    private const int MaxToolbarItems = 30;

    /// <summary>What a layout decides. Everything else stays as it is when a layout is chosen.</summary>
    public static IReadOnlyList<SettingDefinition> Parts { get; } =
    [
        BrowserSettings.TabPosition, BrowserSettings.SideTabsWidth, BrowserSettings.NestTabs, BrowserSettings.ToolbarPosition, BrowserSettings.Toolbar,
        BrowserSettings.BookmarkBar, BrowserSettings.BookmarkBarPosition, BrowserSettings.SidePanelPosition, BrowserSettings.SideSections,
        BrowserSettings.ShowStatusBar, BrowserSettings.ShowDeveloperBar, BrowserSettings.Density,
    ];

    public static IReadOnlyList<Layout> BuiltIn { get; } =
    [
        Create("Standard", "Tabs and buttons at the top"),
        Create("Chrome-like", "Tabs at the top, buttons where Chrome has them", (BrowserSettings.Toolbar, "page.back,page.forward,page.reload,address,addons,downloads,shield,profile,menu"), (BrowserSettings.BookmarkBar, BookmarkBarMode.Always)),
        Create("Vivaldi-like", "Side panel button, home, many tools and a status bar", (BrowserSettings.Toolbar, "window.sidebar,page.back,page.forward,page.reload,page.home,address,shield,addons,downloads,split.add,page.screenshot,profile,menu"),
            (BrowserSettings.BookmarkBar, BookmarkBarMode.Always), (BrowserSettings.ShowStatusBar, true)),
        Create("Vertical productivity", "Nested tabs at the left and the side panel at the right", (BrowserSettings.TabPosition, TabPosition.Left), (BrowserSettings.SideTabsWidth, 250), (BrowserSettings.SidePanelPosition, PanelSide.Right),
            (BrowserSettings.Toolbar, "page.back,page.forward,page.reload,address,page.readLater,split.add,downloads,addons,shield,profile,window.sidebar,menu"), (BrowserSettings.BookmarkBar, BookmarkBarMode.Never)),
        Create("Developer", "Sniffer and developer tools at hand, facts about the page below it", (BrowserSettings.Toolbar, "page.back,page.forward,page.reload,page.reloadFresh,address,page.devTools,page.sniffer,page.screenshot,downloads,addons,shield,profile,menu"),
            (BrowserSettings.ShowDeveloperBar, true), (BrowserSettings.ShowStatusBar, true), (BrowserSettings.Density, InterfaceDensity.Compact)),
        Create("Minimal", "Only what is needed to get around", (BrowserSettings.Toolbar, Bare), (BrowserSettings.BookmarkBar, BookmarkBarMode.Never)),
        Create("Ultra compact", "Narrow tabs at the side and one thin bar", (BrowserSettings.TabPosition, TabPosition.Left), (BrowserSettings.SideTabsWidth, 56), (BrowserSettings.Toolbar, Bare), (BrowserSettings.BookmarkBar, BookmarkBarMode.Never),
            (BrowserSettings.Density, InterfaceDensity.Compact)),
    ];

    public static bool IsToolbar(string value)
    {
        var items = value.Split(',');
        return items.Length <= MaxToolbarItems && items.All(i => i.Length is > 0 and <= 60) && items.Distinct().Count() == items.Length && items.Contains("address") && items.Contains("menu");
    }

    internal static bool IsList(string value) => value.Length <= 1000 && value.Split(',') is var items && items.Distinct().Count() == items.Length;

    public static Layout Capture(ISettingsService settings, string name) =>
        new(name, "", Parts.Where(p => !settings.GetValue(p).Equals(p.DefaultValue)).ToDictionary(p => p, settings.GetValue));

    public static void Apply(ISettingsService settings, Layout layout)
    {
        foreach (var part in Parts) settings.SetValue(part, layout.Values.GetValueOrDefault(part, part.DefaultValue));
    }

    public static bool IsApplied(ISettingsService settings, Layout layout) => Parts.All(p => settings.GetValue(p).Equals(layout.Values.GetValueOrDefault(p, p.DefaultValue)));

    public static IReadOnlyList<Layout> GetOwn(ISettingsService settings) => LayoutFile.ReadList(settings.Get(BrowserSettings.OwnLayouts)) ?? [];

    /// <summary>Adds a layout of the user or replaces the one with the same name.</summary>
    public static void Keep(ISettingsService settings, Layout layout) =>
        settings.Set(BrowserSettings.OwnLayouts, LayoutFile.WriteList([.. GetOwn(settings).Where(l => l.Name != layout.Name), layout]));

    public static void Delete(ISettingsService settings, string name) =>
        settings.Set(BrowserSettings.OwnLayouts, LayoutFile.WriteList([.. GetOwn(settings).Where(l => l.Name != name)]));

    private static Layout Create(string name, string description, params (SettingDefinition Setting, object Value)[] values) => new(name, description, values.ToDictionary(v => v.Setting, v => v.Value));
}

/// <summary>The versioned JSON file of a layout.</summary>
public static class LayoutFile
{
    private const string Format = "eweb-layout";
    private const int Version = 1;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Write(Layout layout) => new JsonObject { ["format"] = Format, ["version"] = Version, ["layout"] = ToJson(layout) }.ToJsonString(Indented);

    /// <exception cref="FormatException">The text is not a layout that this version can read.</exception>
    public static Layout Read(string text)
    {
        if (Parse(text) is not JsonObject root || (root["format"] as JsonValue)?.ToString() != Format) throw new FormatException("This file is not an eWeb layout.");
        if (root["version"] is not JsonValue value || !value.TryGetValue(out int version) || version > Version) throw new FormatException("This layout was made for a newer version of eWeb.");
        return FromJson(root["layout"]) ?? throw new FormatException("This layout has no name.");
    }

    internal static string WriteList(IReadOnlyList<Layout> layouts) => layouts.Count == 0 ? "" : new JsonArray([.. layouts.Select(ToJson)]).ToJsonString();

    internal static IReadOnlyList<Layout>? ReadList(string text) =>
        text.Length == 0 ? [] : Parse(text) is JsonArray array ? [.. array.Select(FromJson).OfType<Layout>()] : null;

    private static JsonObject ToJson(Layout layout) => new()
    {
        ["name"] = layout.Name,
        ["values"] = new JsonObject(layout.Values.Select(v => KeyValuePair.Create(v.Key.Key, JsonNode.Parse(SettingJson.Write(v.Key, v.Value))))),
    };

    /// <summary>Takes only settings that belong to layouts, so a file cannot change anything else.</summary>
    private static Layout? FromJson(JsonNode? node)
    {
        if (node is not JsonObject json || (json["name"] as JsonValue)?.ToString().Trim() is not { Length: > 0 and <= 60 } name) return null;
        var values = new Dictionary<SettingDefinition, object>();
        foreach (var (key, value) in json["values"] as JsonObject ?? [])
            if (Layouts.Parts.FirstOrDefault(p => p.Key == key) is { } part && value is not null && SettingJson.Read(part, value.ToJsonString()) is { } usable) values[part] = usable;
        return new Layout(name, "", values);
    }

    private static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }
}