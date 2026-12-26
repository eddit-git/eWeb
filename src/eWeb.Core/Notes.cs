using System.Text.Json;

namespace eWeb.Core;

public sealed record Note(long Id, string Text, DateTimeOffset ChangedAt)
{
    /// <summary>The first line with something in it.</summary>
    public string Title => Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } line ? line.Length > 80 ? line[..80] + "…" : line : "Empty note";
}

/// <summary>Short texts of the user, stored on this PC only.</summary>
public interface INoteStore
{
    /// <summary>The latest first.</summary>
    IReadOnlyList<Note> All { get; }

    event EventHandler? Changed;

    Task StartAsync();
    Task<Note> AddAsync(string text);
    Task UpdateAsync(long id, string text);
    Task DeleteAsync(long id);
}

public enum SiteDarkness
{
    /// <summary>Whatever the settings say for all websites.</summary>
    General = 0,
    Darkened = 1,
    Original = 2,
}

/// <summary>How the user wants one site to look.</summary>
/// <param name="Css">Rules that the user wrote or approved for this site. Empty for none.</param>
public sealed record SiteLook(string Host, SiteDarkness Darkness, string Css)
{
    public const int MaxCss = 200_000;

    public bool IsEmpty => Darkness == SiteDarkness.General && Css.Length == 0;
}

public interface ISiteLookStore
{
    IReadOnlyList<SiteLook> All { get; }

    event EventHandler? Changed;

    Task StartAsync();

    /// <returns>The look of exactly this host, or null.</returns>
    SiteLook? Find(string host);

    /// <summary>Stores a look, or forgets it when there is nothing in it.</summary>
    Task SetAsync(SiteLook look);
}

/// <summary>A site that is shown in the side panel.</summary>
public sealed record WebPanel(string Name, string Address);

public static class WebPanels
{
    public const int Most = 20;

    public static IReadOnlyList<WebPanel> Get(ISettingsService settings) => Read(settings.Get(BrowserSettings.WebPanels)) ?? [];

    public static void Set(ISettingsService settings, IEnumerable<WebPanel> panels) => settings.Set(BrowserSettings.WebPanels, panels.ToList() is { Count: > 0 } list ? JsonSerializer.Serialize(list) : "");

    internal static IReadOnlyList<WebPanel>? Read(string text)
    {
        if (text.Length == 0) return [];
        try
        {
            return JsonSerializer.Deserialize<List<WebPanel>>(text) is { Count: <= Most } panels && panels.All(p => p is { Name.Length: > 0 } && Uri.TryCreate(p.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https") ? panels : null;
        }
        catch (JsonException) { return null; }
    }
}