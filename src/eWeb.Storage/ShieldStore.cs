using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class ShieldStore(ProfileDatabase database, TimeProvider time) : IShieldStore
{
    /// <summary>Busy sites add hundreds of events a minute. The totals are kept separately, so old events can go.</summary>
    internal const int MaxEvents = 20_000;

    private const int TopCount = 10;

    public Task<IReadOnlyDictionary<string, bool>> GetListChoicesAsync() => database.ReadAsync<IReadOnlyDictionary<string, bool>>(c =>
        c.Query<(string Id, bool IsEnabled)>("SELECT Id, IsEnabled FROM FilterSubscriptions").ToDictionary(r => r.Id, r => r.IsEnabled));

    public Task SetListChoiceAsync(string id, bool isEnabled) => database.WriteAsync(c =>
    {
        c.Execute("""
            INSERT INTO FilterSubscriptions (Id, IsEnabled, IsCustom, Name, Address) VALUES (@id, @isEnabled, 0, '', '')
            ON CONFLICT (Id) DO UPDATE SET IsEnabled = @isEnabled
            """, new { id, isEnabled });
    });

    public Task<IReadOnlyList<FilterList>> GetCustomListsAsync() => database.ReadAsync<IReadOnlyList<FilterList>>(c =>
        [.. c.Query<(string Id, string Name, string Address)>("SELECT Id, Name, Address FROM FilterSubscriptions WHERE IsCustom = 1 ORDER BY Name")
            .Select(r => new FilterList(r.Id, r.Name, r.Address, BlockCategory.Custom, Homepage: r.Address) { IsCustom = true })]);

    public Task AddCustomListAsync(FilterList list) => database.WriteAsync(c =>
    {
        c.Execute("INSERT INTO FilterSubscriptions (Id, IsEnabled, IsCustom, Name, Address) VALUES (@Id, 1, 1, @Name, @Address)", new { list.Id, list.Name, list.Address });
    });

    public Task RemoveCustomListAsync(string id) => database.WriteAsync(c => { c.Execute("DELETE FROM FilterSubscriptions WHERE Id = @id AND IsCustom = 1", new { id }); });

    public Task<string> GetCustomRulesAsync() => database.ReadAsync(c => string.Join('\n', c.Query<string>("SELECT Rule FROM CustomFilterRules ORDER BY Position")));

    public Task SetCustomRulesAsync(string rules) => database.WriteAsync(c =>
    {
        c.Execute("DELETE FROM CustomFilterRules");
        if (rules.Length > 0) c.Execute("INSERT INTO CustomFilterRules (Position, Rule) VALUES (@Position, @Rule)", rules.Split('\n').Select((rule, i) => new { Position = i, Rule = rule }));
    });

    public Task<IReadOnlyList<SiteException>> GetExceptionsAsync() => database.ReadAsync<IReadOnlyList<SiteException>>(c =>
        [.. c.Query<(string Host, int Level)>("SELECT Host, Level FROM WebsiteExceptions").Where(r => Enum.IsDefined((ProtectionLevel)r.Level)).Select(r => new SiteException(r.Host, (ProtectionLevel)r.Level))]);

    public Task SetExceptionAsync(string host, ProtectionLevel? level) => database.WriteAsync(c =>
    {
        if (level is null) c.Execute("DELETE FROM WebsiteExceptions WHERE Host = @host", new { host });
        else c.Execute("INSERT INTO WebsiteExceptions (Host, Level) VALUES (@host, @level) ON CONFLICT (Host) DO UPDATE SET Level = @level", new { host, level });
    });

    public Task AddEventsAsync(IReadOnlyList<(BlockedEvent Event, long EstimatedBytes)> events) => database.WriteAsync(c =>
    {
        c.Execute("INSERT INTO PrivacyEvents (Time, Site, Host, Category, Kind, Rule) VALUES (@Time, @Site, @Host, @Category, @Kind, @Rule)", events.Select(e => e.Event));
        c.Execute("""
            INSERT INTO PrivacyStatistics (Day, Site, Category, Requests, EstimatedBytes) VALUES (@Day, @Site, @Category, @Requests, @Bytes)
            ON CONFLICT (Day, Site, Category) DO UPDATE SET Requests = Requests + @Requests, EstimatedBytes = EstimatedBytes + @Bytes
            """, events.GroupBy(e => (Day: ToDay(e.Event.Time), e.Event.Site, e.Event.Category))
                .Select(g => new { g.Key.Day, g.Key.Site, g.Key.Category, Requests = g.Count(), Bytes = g.Sum(e => e.EstimatedBytes) }));
    });

    public Task<ShieldStatistics> GetStatisticsAsync(DateOnly from) => database.ReadAsync(c =>
    {
        var day = Format(from);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), time.LocalTimeZone.GetUtcOffset(from.ToDateTime(TimeOnly.MinValue)));
        return new ShieldStatistics(
            [.. c.Query<(string Day, int Category, long Requests, long Bytes)>(
                "SELECT Day, Category, SUM(Requests), SUM(EstimatedBytes) FROM PrivacyStatistics WHERE Day >= @day GROUP BY Day, Category ORDER BY Day", new { day })
                .Select(r => new DailyCount(DateOnly.ParseExact(r.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (BlockCategory)r.Category, r.Requests, r.Bytes))],
            [.. c.Query<(string Name, long Count)>("SELECT Site, SUM(Requests) AS Total FROM PrivacyStatistics WHERE Day >= @day GROUP BY Site ORDER BY Total DESC, Site LIMIT @TopCount", new { day, TopCount })
                .Select(r => new NamedCount(r.Name, r.Count))],
            [.. c.Query<(string Name, long Count)>("SELECT Host, COUNT(*) AS Total FROM PrivacyEvents WHERE Time >= @start GROUP BY Host ORDER BY Total DESC, Host LIMIT @TopCount", new { start, TopCount })
                .Select(r => new NamedCount(r.Name, r.Count))]);
    });

    public Task<IReadOnlyList<BlockedEvent>> GetEventsAsync(int limit) => database.ReadAsync<IReadOnlyList<BlockedEvent>>(c =>
        [.. c.Query<(long Time, string Site, string Host, int Category, int Kind, string Rule)>("SELECT Time, Site, Host, Category, Kind, Rule FROM PrivacyEvents ORDER BY Id DESC LIMIT @limit", new { limit })
            .Select(r => new BlockedEvent(DateTimeOffset.FromUnixTimeMilliseconds(r.Time), r.Site, r.Host, (BlockCategory)r.Category, (ResourceKind)r.Kind, r.Rule))]);

    public Task ExpireAsync(int days) => database.WriteAsync(c =>
    {
        c.Execute("DELETE FROM PrivacyEvents WHERE Time < @limit", new { limit = time.GetUtcNow().AddDays(-days) });
        c.Execute("DELETE FROM PrivacyEvents WHERE Id <= (SELECT MAX(Id) FROM PrivacyEvents) - @MaxEvents", new { MaxEvents });
        c.Execute("DELETE FROM PrivacyStatistics WHERE Day < @day", new { day = Format(DateOnly.FromDateTime(time.GetLocalNow().Date).AddDays(-days)) });
    });

    public Task ClearStatisticsAsync() => database.WriteAsync(c => { c.Execute("DELETE FROM PrivacyEvents; DELETE FROM PrivacyStatistics;"); });

    // Days are the user's days, not UTC ones.
    private string ToDay(DateTimeOffset moment) => Format(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, time.LocalTimeZone).DateTime));

    private static string Format(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
