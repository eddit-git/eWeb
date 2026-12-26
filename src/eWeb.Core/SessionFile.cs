using System.Text.Json;

namespace eWeb.Core;

/// <summary>A session as a file, for another PC or another profile.</summary>
public static class SessionFile
{
    private const string Format = "eWeb session";
    private const int MaxTabs = 5000;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Write(string name, SessionState state) => JsonSerializer.Serialize(new Content(Format, 1, name, state), Options);

    /// <summary>Reads a file that may come from anywhere. Only addresses that eWeb would open by itself are taken.</summary>
    /// <returns>Null if this is not a session.</returns>
    public static (string Name, SessionState State)? Read(string json)
    {
        Content? content;
        try { content = JsonSerializer.Deserialize<Content>(json); }
        catch (JsonException) { return null; }
        if (content is not { Format: Format, Version: 1, State.Windows: { } windows }) return null;
        // The workspaces belong to another profile or PC, so each of them becomes a window.
        var kept = windows.Where(w => w is not null).SelectMany(w => (w.Parked ?? []).Where(p => p is not null).Select(p => p with { Parked = [] }).Prepend(w)).Select(Clean).OfType<SavedWindow>().ToList();
        return kept.Count == 0 || kept.Sum(w => w.Tabs.Count) > MaxTabs ? null : (content.Name ?? "", new SessionState(kept));
    }

    private static SavedWindow? Clean(SavedWindow window)
    {
        var tabs = (window.Tabs ?? []).Where(t => t is not null && Uri.TryCreate(t.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "eweb").DistinctBy(t => t.Id).ToList();
        if (tabs.Count == 0) return null;
        return new SavedWindow([.. tabs.Select(t => new TabState(t.Address, t.Title ?? "")
        {
            Id = t.Id, IsPinned = t.IsPinned, IsMuted = t.IsMuted, IsFolded = t.IsFolded, GroupId = t.GroupId, ParentId = t.ParentId,
            Zoom = double.IsFinite(t.Zoom) ? Math.Clamp(t.Zoom, 0.25, 5) : 1,
        })], Math.Clamp(window.ActiveTab, 0, tabs.Count - 1))
        {
            Left = window.Left, Top = window.Top, Width = window.Width, Height = window.Height, IsMaximized = window.IsMaximized,
            Groups = [.. (window.Groups ?? []).Where(g => g is not null && TabColors.IsColor(g.Color)).Select(g => g with { Name = g.Name ?? "" })],
            Splits = [.. (window.Splits ?? []).Where(s => s?.Tabs is not null && Enum.IsDefined(s.Layout)).Select(s => s with { Sizes = s.Sizes ?? [] })],
        }.WithNewIds();
    }

    private sealed record Content(string? Format, int Version, string? Name, SessionState? State);
}
