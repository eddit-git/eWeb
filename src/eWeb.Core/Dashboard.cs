using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace eWeb.Core;

public enum WidgetKind { Logo, Greeting, Clock, Search, Frequent, SpeedDial, RecentlyClosed, Downloads, Shield, Workspaces, Notes, Calendar, Weather, System }

/// <param name="Choices">What can be chosen. Null for a text, and empty for yes or no.</param>
public sealed record WidgetOption(string Key, string Title, string Default, IReadOnlyList<string>? Choices = null);

/// <summary>What is known about a kind of widget, with sizes in cells of the grid.</summary>
public sealed record WidgetInfo(WidgetKind Kind, string Title, string Glyph, int Width, int Height, int MinWidth, int MinHeight, params IReadOnlyList<WidgetOption> Options);

/// <summary>A widget on the new tab page. Position and size are in cells.</summary>
public sealed record Widget(string Id, WidgetKind Kind, int X, int Y, int Width, int Height)
{
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    [JsonIgnore] public WidgetInfo Info => Dashboard.Kinds.First(k => k.Kind == Kind);

    public string Get(string option) => Options.GetValueOrDefault(option) ?? Info.Options.First(o => o.Key == option).Default;
    public bool Is(string option) => Get(option) == "yes";
    public Widget With(string option, string value) => this with { Options = new Dictionary<string, string>(Options) { [option] = value } };
    internal bool Overlaps(Widget other) => X < other.X + other.Width && other.X < X + Width && Y < other.Y + other.Height && other.Y < Y + Height;
}

/// <summary>The widgets of the new tab page on a grid with 12 columns. They never overlap.</summary>
public static class Dashboard
{
    public const int Columns = 12;
    private const int MaxRows = 1000;
    private const int MaxWidgets = 40;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private static readonly IReadOnlyList<string> YesOrNo = [];

    public static IReadOnlyList<WidgetInfo> Kinds { get; } =
    [
        new(WidgetKind.Logo, "Logo", "\uE774", 12, 2, 2, 1, new WidgetOption("animated", "Move gently", "yes", YesOrNo)),
        new(WidgetKind.Greeting, "Greeting", "\uE76E", 12, 1, 3, 1, new WidgetOption("time", "Add the time and date", "yes", YesOrNo), new WidgetOption("name", "Your name", ""), new WidgetOption("text", "Own text instead of the greeting", "")),
        new(WidgetKind.Clock, "Time and date", "\uE917", 4, 2, 2, 2, new WidgetOption("seconds", "Show seconds", "no", YesOrNo), new WidgetOption("date", "Show the date", "yes", YesOrNo), new WidgetOption("zone", "Time zone, such as Asia/Tokyo. Empty for this PC", "")),
        new(WidgetKind.Search, "Search", "\uE721", 8, 1, 4, 1),
        new(WidgetKind.Frequent, "Frequent websites", "\uE81C", 8, 3, 3, 2, new WidgetOption("count", "How many", "8", ["4", "8", "12", "16"])),
        new(WidgetKind.SpeedDial, "Speed dial", "\uE7C3", 8, 3, 3, 2),
        new(WidgetKind.RecentlyClosed, "Recently closed tabs", "\uE7A7", 4, 4, 3, 2, new WidgetOption("count", "How many", "6", ["3", "6", "10", "20"])),
        new(WidgetKind.Downloads, "Latest downloads", "\uE896", 4, 4, 3, 2),
        new(WidgetKind.Shield, "Shield statistics", "\uEA18", 4, 2, 3, 2, new WidgetOption("days", "Days", "30", ["1", "7", "30", "365"])),
        new(WidgetKind.Workspaces, "Workspaces", "\uE821", 4, 3, 3, 2),
        new(WidgetKind.Notes, "Notes", "\uE70B", 4, 4, 3, 3),
        new(WidgetKind.Calendar, "Calendar", "\uE787", 4, 5, 3, 5),
        new(WidgetKind.Weather, "Weather", "\uE753", 4, 3, 3, 3, new WidgetOption("place", "Place", ""), new WidgetOption("unit", "Unit", "Celsius", ["Celsius", "Fahrenheit"])),
        new(WidgetKind.System, "This PC", "\uE950", 4, 2, 3, 2),
    ];

    public static IReadOnlyList<Widget> Default { get; } =
    [
        new("logo", WidgetKind.Logo, 0, 0, 12, 2), new("greeting", WidgetKind.Greeting, 0, 2, 12, 1) , new("search", WidgetKind.Search, 2, 3, 8, 1),
        new("frequent", WidgetKind.Frequent, 2, 4, 8, 4), new("closed", WidgetKind.RecentlyClosed, 2, 8, 8, 3) { Options = new Dictionary<string, string> { ["count"] = "3" } },
    ];

    /// <summary>Everything that is not needed for searching is left out.</summary>
    public static IReadOnlyList<Widget> Minimal { get; } = [new("clock", WidgetKind.Clock, 4, 0, 4, 3), new("search", WidgetKind.Search, 2, 3, 8, 1)];

    /// <returns>Null if the text cannot be used.</returns>
    public static IReadOnlyList<Widget>? Read(string text)
    {
        if (text.Length == 0) return Default;
        try
        {
            if (JsonSerializer.Deserialize<List<Widget?>>(text, Json) is not { Count: <= MaxWidgets } widgets || widgets.Any(w => w is null || string.IsNullOrEmpty(w.Id) || w.Options is null || !Enum.IsDefined(w.Kind)) || widgets.DistinctBy(w => w!.Id).Count() != widgets.Count) return null;
            IReadOnlyList<Widget> result = [];
            foreach (var widget in widgets.OrderBy(w => w!.Y)) result = Place(result, widget!);
            return result;
        }
        catch (JsonException) { return null; }
    }

    public static string Write(IReadOnlyList<Widget> widgets) => JsonSerializer.Serialize(widgets, Json);

    /// <summary>Puts a widget where it is wanted. Whatever is in its way moves down.</summary>
    public static IReadOnlyList<Widget> Place(IReadOnlyList<Widget> widgets, Widget widget)
    {
        var info = widget.Info;
        var width = Math.Clamp(widget.Width, info.MinWidth, Columns);
        widget = widget with { Width = width, Height = Math.Clamp(widget.Height, info.MinHeight, 12), X = Math.Clamp(widget.X, 0, Columns - width), Y = Math.Clamp(widget.Y, 0, MaxRows) };
        var settled = new List<Widget> { widget };
        foreach (var other in widgets.Where(w => w.Id != widget.Id).OrderBy(w => w.Y).ThenBy(w => w.X))
        {
            var moved = other;
            while (settled.Where(moved.Overlaps).Select(s => s.Y + s.Height).DefaultIfEmpty(-1).Max() is >= 0 and var below) moved = moved with { Y = below };
            settled.Add(moved);
        }
        return [.. settled.OrderBy(w => w.Y).ThenBy(w => w.X)];
    }

    /// <summary>Adds a widget at the first free place.</summary>
    public static IReadOnlyList<Widget> Add(IReadOnlyList<Widget> widgets, WidgetKind kind)
    {
        if (widgets.Count >= MaxWidgets) return widgets;
        var info = Kinds.First(k => k.Kind == kind);
        for (var y = 0; ; y++)
            for (var x = 0; x <= Columns - info.Width; x++)
            {
                var widget = new Widget(Guid.NewGuid().ToString("N"), kind, x, y, info.Width, info.Height);
                if (!widgets.Any(widget.Overlaps)) return Place(widgets, widget);
            }
    }
}

/// <summary>A website or a folder of them on the new tab page.</summary>
public sealed record DialTile(string Id, string Title, string Address = "")
{
    public IReadOnlyList<DialTile> Children { get; init; } = [];

    [JsonIgnore] public bool IsFolder => Address.Length == 0;
}

public static class SpeedDial
{
    private const int Most = 200;

    public static IReadOnlyList<DialTile>? Read(string text)
    {
        if (text.Length == 0) return [];
        try
        {
            return JsonSerializer.Deserialize<List<DialTile>>(text) is { } tiles && tiles.All(t => IsUsable(t) && t.Children.All(c => IsUsable(c) && !c.IsFolder)) && tiles.Sum(t => 1 + t.Children.Count) <= Most ? tiles : null;
        }
        catch (JsonException) { return null; }
    }

    public static string Write(IReadOnlyList<DialTile> tiles) => tiles.Count == 0 ? "" : JsonSerializer.Serialize(tiles);

    public static DialTile? Find(IReadOnlyList<DialTile> tiles, string id) => tiles.Concat(tiles.SelectMany(t => t.Children)).FirstOrDefault(t => t.Id == id);

    public static IReadOnlyList<DialTile> Remove(IReadOnlyList<DialTile> tiles, string id) =>
        [.. tiles.Where(t => t.Id != id).Select(t => t.Children.Any(c => c.Id == id) ? t with { Children = [.. t.Children.Where(c => c.Id != id)] } : t)];

    public static IReadOnlyList<DialTile> Replace(IReadOnlyList<DialTile> tiles, DialTile tile) =>
        [.. tiles.Select(t => t.Id == tile.Id ? tile : t with { Children = [.. t.Children.Select(c => c.Id == tile.Id ? tile : c)] })];

    /// <summary>Puts a tile before another one, or at the end.</summary>
    /// <param name="folderId">The folder to put it in, or null for outside of folders. A folder never goes into another.</param>
    public static IReadOnlyList<DialTile> Place(IReadOnlyList<DialTile> tiles, DialTile tile, string? beforeId, string? folderId)
    {
        if (tile.Id == beforeId || tile.IsFolder && folderId is not null) return tiles;
        var rest = Remove(tiles, tile.Id);
        if (folderId is null) return Insert(rest);
        return [.. rest.Select(t => t.Id == folderId ? t with { Children = Insert(t.Children) } : t)];

        IReadOnlyList<DialTile> Insert(IReadOnlyList<DialTile> list)
        {
            var result = list.ToList();
            var index = result.FindIndex(t => t.Id == beforeId);
            result.Insert(index < 0 ? result.Count : index, tile);
            return result;
        }
    }

    private static bool IsUsable(DialTile? tile) =>
        tile is { Id.Length: > 0, Title: not null, Address: not null, Children: not null } && (tile.IsFolder || Uri.TryCreate(tile.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "eweb");
}

public sealed record WeatherPlace(string Name, double Latitude, double Longitude);

/// <param name="Code">Of the World Meteorological Organization, table 4677.</param>
public sealed record Weather(double Temperature, double FeelsLike, int Humidity, double Wind, int Code, bool IsDay, IReadOnlyList<WeatherDay> Days);

public sealed record WeatherDay(DateOnly Day, int Code, double Highest, double Lowest);

/// <summary>Asks Open-Meteo, which needs no account. Only used after the user put the weather on the new tab page.</summary>
public interface IWeatherClient
{
    /// <returns>Null if there is no such place.</returns>
    /// <exception cref="HttpRequestException">The service could not be reached or gave no usable answer.</exception>
    Task<WeatherPlace?> FindAsync(string name, CancellationToken cancellationToken);

    /// <exception cref="HttpRequestException">The service could not be reached or gave no usable answer.</exception>
    Task<Weather> GetAsync(WeatherPlace place, bool isFahrenheit, CancellationToken cancellationToken);
}

public static class WeatherCodes
{
    public static string Describe(int code) => code switch
    {
        0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Cloudy", 45 or 48 => "Fog", >= 51 and <= 57 => "Drizzle", >= 61 and <= 67 => "Rain", >= 71 and <= 77 => "Snow",
        >= 80 and <= 82 => "Showers", 85 or 86 => "Snow showers", >= 95 and <= 99 => "Thunderstorm", _ => string.Create(CultureInfo.InvariantCulture, $"Code {code}"),
    };
}