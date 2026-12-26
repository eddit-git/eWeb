using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class HistoryService(ProfileDatabase database, ISettingsService settings, TimeProvider time) : IHistoryService
{
    private const string Matching = """
        FROM HistoryVisits v JOIN HistoryEntries e ON e.Id = v.EntryId
        WHERE (@Pattern IS NULL OR e.Address LIKE @Pattern ESCAPE '\' OR e.Title LIKE @Pattern ESCAPE '\')
          AND (@Host IS NULL OR e.Host = @Host)
          AND (@From IS NULL OR v.Time >= @From) AND (@To IS NULL OR v.Time < @To)
        """;

    public event EventHandler? Changed;

    public async Task RecordVisitAsync(Uri address, string title)
    {
        if (!settings.Get(BrowserSettings.RecordHistory) || address.Scheme is not ("http" or "https")) return;
        await database.WriteAsync(c =>
        {
            var id = c.ExecuteScalar<long>("""
                INSERT INTO HistoryEntries (Address, Title, Host, VisitCount, LastVisit) VALUES (@Address, @title, @Host, 1, @now)
                ON CONFLICT (Address) DO UPDATE SET VisitCount = VisitCount + 1, LastVisit = @now, Title = CASE WHEN @title = '' THEN Title ELSE @title END
                RETURNING Id
                """, new { Address = Strip(address), title, address.Host, now = time.GetUtcNow() });
            c.Execute("INSERT INTO HistoryVisits (EntryId, Time) VALUES (@id, @now)", new { id, now = time.GetUtcNow() });
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task UpdateTitleAsync(Uri address, string title) => string.IsNullOrWhiteSpace(title)
        ? Task.CompletedTask
        : database.WriteAsync(c => { c.Execute("UPDATE HistoryEntries SET Title = @title WHERE Address = @Address", new { title, Address = Strip(address) }); });

    public Task<IReadOnlyList<HistoryVisit>> GetVisitsAsync(HistoryQuery query) => database.ReadAsync<IReadOnlyList<HistoryVisit>>(c =>
        c.Query<HistoryVisit>($"SELECT v.Id, e.Address, e.Title, e.Host, e.VisitCount, v.Time {Matching} ORDER BY v.Time DESC, v.Id DESC LIMIT @Limit OFFSET @Offset", ToParameters(query)).ToList());

    public Task<IReadOnlyList<VisitedSite>> GetSitesAsync(string text, bool byVisits, int limit) => database.ReadAsync<IReadOnlyList<VisitedSite>>(c =>
        c.Query<VisitedSite>($"""
            SELECT Host, SUM(VisitCount) AS VisitCount, COUNT(*) AS PageCount, MAX(LastVisit) AS LastVisit FROM HistoryEntries
            WHERE Host LIKE @pattern ESCAPE '\' GROUP BY Host ORDER BY {(byVisits ? "VisitCount DESC, LastVisit DESC" : "LastVisit DESC")} LIMIT @limit
            """, new { pattern = Contains(text), limit }).ToList());

    // A visit today counts in full and fades to a tenth over about a month.
    public Task<IReadOnlyList<HistoryEntry>> SuggestAsync(string text, int limit) => database.ReadAsync<IReadOnlyList<HistoryEntry>>(c =>
        c.Query<HistoryEntry>("""
            SELECT * FROM HistoryEntries
            WHERE Address LIKE @contains ESCAPE '\' OR Title LIKE @contains ESCAPE '\'
            ORDER BY (Host LIKE @prefix ESCAPE '\' OR Host LIKE 'www.' || @prefix ESCAPE '\') DESC,
                     VisitCount * MAX(0.1, 1.0 - (@now - LastVisit) / 2592000000.0) DESC
            LIMIT @limit
            """, new { contains = Contains(text), prefix = Escape(text) + "%", now = time.GetUtcNow(), limit }).ToList());

    public Task<IReadOnlyList<HistoryEntry>> GetMostVisitedAsync(int limit) => database.ReadAsync<IReadOnlyList<HistoryEntry>>(c =>
        c.Query<HistoryEntry>("""
            SELECT Id, Address, Title, Host, Total AS VisitCount, LastVisit FROM (
                SELECT *, SUM(VisitCount) OVER (PARTITION BY Host) AS Total,
                       ROW_NUMBER() OVER (PARTITION BY Host ORDER BY VisitCount DESC, LENGTH(Address)) AS Position
                FROM HistoryEntries)
            WHERE Position = 1 ORDER BY Total DESC LIMIT @limit
            """, new { limit }).ToList());

    public Task DeleteVisitsAsync(IReadOnlyCollection<long> ids) => DeleteAsync("Id IN @ids", new { ids });

    public Task DeleteMatchingAsync(HistoryQuery query) => DeleteAsync($"Id IN (SELECT v.Id {Matching})", ToParameters(query));

    public Task DeleteHostAsync(string host) => DeleteAsync("EntryId IN (SELECT Id FROM HistoryEntries WHERE Host = @host)", new { host });

    public Task DeleteRangeAsync(DateTimeOffset from, DateTimeOffset to) =>
        DeleteAsync("Time >= @from AND Time < @to", new { from, to });

    public async Task<int> ImportAsync(IReadOnlyList<ImportedVisit> visits)
    {
        var oldest = settings.Get(BrowserSettings.HistoryDays) is > 0 and var days ? time.GetUtcNow().AddDays(-days) : DateTimeOffset.MinValue;
        var count = await database.WriteAsync(c =>
        {
            var added = 0;
            foreach (var page in visits.Where(v => v.Address.Scheme is "http" or "https" && v.Time >= oldest && v.Time <= time.GetUtcNow()).GroupBy(v => Strip(v.Address)))
            {
                var title = page.MaxBy(v => v.Time)!.Title;
                var id = c.ExecuteScalar<long>("""
                    INSERT INTO HistoryEntries (Address, Title, Host, VisitCount, LastVisit) VALUES (@Key, @title, @Host, 0, 0)
                    ON CONFLICT (Address) DO UPDATE SET Title = CASE WHEN Title = '' THEN @title ELSE Title END
                    RETURNING Id
                    """, new { page.Key, title, page.First().Address.Host });
                var inserted = page.Select(v => v.Time).Distinct().Sum(moment => c.Execute("INSERT INTO HistoryVisits (EntryId, Time) SELECT @id, @moment WHERE NOT EXISTS (SELECT 1 FROM HistoryVisits WHERE EntryId = @id AND Time = @moment)", new { id, moment }));
                c.Execute("UPDATE HistoryEntries SET VisitCount = VisitCount + @inserted, LastVisit = MAX(LastVisit, (SELECT MAX(Time) FROM HistoryVisits WHERE EntryId = @id)) WHERE Id = @id", new { id, inserted });
                added += inserted;
            }
            return added;
        });
        Changed?.Invoke(this, EventArgs.Empty);
        return count;
    }

    public Task ExpireAsync() => settings.Get(BrowserSettings.HistoryDays) is > 0 and var days
        ? DeleteAsync("Time < @limit", new { limit = time.GetUtcNow().AddDays(-days) })
        : Task.CompletedTask;

    /// <param name="which">A fixed condition on HistoryVisits. Values belong in <paramref name="parameters"/>.</param>
    private async Task DeleteAsync(string which, object parameters)
    {
        await database.WriteAsync(c =>
        {
            c.Execute($"""
                UPDATE HistoryEntries SET VisitCount = MAX(0, VisitCount - (SELECT COUNT(*) FROM HistoryVisits WHERE EntryId = HistoryEntries.Id AND ({which})))
                WHERE Id IN (SELECT EntryId FROM HistoryVisits WHERE {which})
                """, parameters);
            c.Execute($"DELETE FROM HistoryVisits WHERE {which}", parameters);
            c.Execute("DELETE FROM HistoryEntries WHERE NOT EXISTS (SELECT 1 FROM HistoryVisits WHERE EntryId = HistoryEntries.Id)");
            c.Execute("UPDATE HistoryEntries SET LastVisit = latest.Time FROM (SELECT EntryId, MAX(Time) AS Time FROM HistoryVisits GROUP BY EntryId) latest WHERE latest.EntryId = HistoryEntries.Id AND latest.Time <> LastVisit");
            // A site's picture would give away a visit that was meant to be forgotten.
            IconStore.Prune(c);
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static object ToParameters(HistoryQuery query) => new
    {
        Pattern = query.Text.Length == 0 ? null : Contains(query.Text), query.Host,
        From = query.From?.ToUnixTimeMilliseconds(), To = query.To?.ToUnixTimeMilliseconds(), query.Limit, query.Offset,
    };

    // Credentials in an address must not end up on disk, and the fragment only marks a place within the page.
    private static string Strip(Uri address) => address.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);

    private static string Contains(string text) => $"%{Escape(text)}%";

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
