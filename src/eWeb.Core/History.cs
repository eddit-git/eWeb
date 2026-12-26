namespace eWeb.Core;

public sealed class HistoryEntry
{
    public long Id { get; init; }
    public string Address { get; init; } = "";
    public string Title { get; init; } = "";
    public string Host { get; init; } = "";
    public int VisitCount { get; init; }
    public DateTimeOffset LastVisit { get; init; }
}

/// <summary>One visit to a page. The same page can appear many times.</summary>
public sealed class HistoryVisit
{
    public long Id { get; init; }
    public string Address { get; init; } = "";
    public string Title { get; init; } = "";
    public string Host { get; init; } = "";

    /// <summary>How often the page was visited altogether.</summary>
    public int VisitCount { get; init; }

    public DateTimeOffset Time { get; init; }
}

/// <summary>A visit that another browser remembered.</summary>
public sealed record ImportedVisit(Uri Address, string Title, DateTimeOffset Time);

public sealed class VisitedSite
{
    public string Host { get; init; } = "";
    public int VisitCount { get; init; }
    public int PageCount { get; init; }
    public DateTimeOffset LastVisit { get; init; }
}

public sealed record HistoryQuery(string Text = "", string? Host = null, DateTimeOffset? From = null, DateTimeOffset? To = null, int Limit = 200, int Offset = 0);

/// <summary>Visited pages of one profile. Callers must never pass it private browsing.</summary>
public interface IHistoryService
{
    event EventHandler? Changed;

    Task RecordVisitAsync(Uri address, string title);
    Task UpdateTitleAsync(Uri address, string title);

    /// <summary>Visits that match, newest first.</summary>
    Task<IReadOnlyList<HistoryVisit>> GetVisitsAsync(HistoryQuery query);

    /// <summary>Visited sites, the most visited or the most recent first.</summary>
    Task<IReadOnlyList<VisitedSite>> GetSitesAsync(string text, bool byVisits, int limit);

    /// <summary>Best matches for address bar text: frequent and recent pages first.</summary>
    Task<IReadOnlyList<HistoryEntry>> SuggestAsync(string text, int limit);

    Task<IReadOnlyList<HistoryEntry>> GetMostVisitedAsync(int limit);

    /// <summary>Forgets single visits, and a page with its last one.</summary>
    Task DeleteVisitsAsync(IReadOnlyCollection<long> ids);

    /// <summary>Forgets every visit that matches, whatever the limit of the query.</summary>
    Task DeleteMatchingAsync(HistoryQuery query);

    Task DeleteHostAsync(string host);
    Task DeleteRangeAsync(DateTimeOffset from, DateTimeOffset to);

    /// <summary>Adds visits from another browser. One that is already known at the same moment is not added again.</summary>
    /// <returns>How many were new.</returns>
    Task<int> ImportAsync(IReadOnlyList<ImportedVisit> visits);

    /// <summary>Applies the retention setting.</summary>
    Task ExpireAsync();
}
