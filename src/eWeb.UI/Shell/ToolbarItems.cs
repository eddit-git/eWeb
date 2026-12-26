using System.Windows.Controls.Primitives;

namespace eWeb.UI.Shell;

/// <summary>Something that can stand in the toolbar: one of its own parts, or any command as a button.</summary>
public sealed record ToolbarItem(string Id, string Title, string Glyph)
{
    /// <summary>Without these nobody could get around or undo a mistake.</summary>
    public bool IsFixed => Id is ToolbarItems.Address or ToolbarItems.Menu;
}

public static class ToolbarItems
{
    public const string Address = "address";
    public const string Menu = "menu";

    private static readonly IReadOnlyList<ToolbarItem> Parts =
    [
        new(Address, "Address bar", "\uE721"), new("downloads", "Downloads", "\uE896"), new("addons", "Add-ons", "\uEA86"),
        new("shield", "eWeb Shield", "\uEA18"), new("youtube", "YouTube Shield", "\uEA18"), new("profile", "Profiles", "\uE77B"), new(Menu, "Menu", "\uE712"),
    ];

    /// <summary>Everything that can be placed. Commands without a picture would be empty buttons.</summary>
    public static IReadOnlyList<ToolbarItem> All { get; } =
    [
        .. Parts,
        .. BrowserCommands.All.Where(c => c is { IsListed: true, Glyph.Length: > 0 } && c.Id is not ("page.stop" or "app.downloads" or "app.addons"))
            .Select(c => new ToolbarItem(c.Id, c.Title, c.Glyph)),
    ];

    private static readonly Dictionary<string, ToolbarItem> ById = All.ToDictionary(i => i.Id);

    public static ToolbarItem? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>Leaves out what this version does not know, so a layout from another version still works.</summary>
    public static IReadOnlyList<ToolbarItem> Parse(string value) => [.. value.Split(',').Select(Find).OfType<ToolbarItem>()];

    public static string Write(IEnumerable<ToolbarItem> items) => string.Join(',', items.Select(i => i.Id));
}

/// <summary>A part of the toolbar with a popup, which must open away from the edge of the window.</summary>
public interface IToolbarPart
{
    void OpenTo(PlacementMode side);
}