using System.Text.Json;
using Dapper;
using eWeb.Core;
using Microsoft.Data.Sqlite;

namespace eWeb.Storage;

public sealed class ReadingList(ProfileDatabase database, TimeProvider time) : IReadingList
{
    private const string Columns = "Id, Address, Host, Title, Excerpt, Minutes, AddedAt, ReadAt, Article IS NOT NULL AS HasArticle";

    public event EventHandler? Changed;
    public IReadOnlyList<ReadingItem> Items { get; private set; } = [];

    public async Task StartAsync() => Items = await database.ReadAsync(Load);

    public ReadingItem? Find(Uri address) => ToKey(address) is var key ? Items.FirstOrDefault(i => i.Address == key) : null;

    public async Task<ReadingItem> AddAsync(Uri address, string title, Article? article)
    {
        if (address.Scheme is not ("http" or "https")) throw new ArgumentException("Only web pages can be added.", nameof(address));
        await ChangeAsync(c =>
        {
            c.Execute("""
                INSERT INTO ReadingList (Address, Host, Title, Excerpt, Minutes, AddedAt, Article) VALUES (@Address, @Host, @title, @Excerpt, @Minutes, @now, @json)
                ON CONFLICT (Address) DO UPDATE SET Title = @title, AddedAt = @now, ReadAt = NULL, Excerpt = CASE WHEN @json IS NULL THEN Excerpt ELSE @Excerpt END,
                    Minutes = CASE WHEN @json IS NULL THEN Minutes ELSE @Minutes END, Article = COALESCE(@json, Article)
                """, new { Address = ToKey(address), address.Host, title, Excerpt = article?.Excerpt ?? "", Minutes = article?.Minutes ?? 0, now = time.GetUtcNow(), json = article is null ? null : JsonSerializer.Serialize(article) });
        });
        return Find(address)!;
    }

    public Task SetReadAsync(long id, bool isRead) => ChangeAsync(c =>
    {
        c.Execute("UPDATE ReadingList SET ReadAt = @at WHERE Id = @id", new { id, at = isRead ? time.GetUtcNow().ToUnixTimeMilliseconds() : (long?)null });
    });

    public Task DeleteAsync(IReadOnlyCollection<long> ids) => ChangeAsync(c =>
    {
        c.Execute("DELETE FROM ReadingList WHERE Id IN @ids", new { ids });
        IconStore.Prune(c);
    });

    public async Task<Article?> GetArticleAsync(long id)
    {
        var json = await database.ReadAsync(c => c.ExecuteScalar<string?>("SELECT Article FROM ReadingList WHERE Id = @id", new { id }));
        try { return json is null ? null : JsonSerializer.Deserialize<Article>(json); }
        catch (JsonException) { return null; }
    }

    private async Task ChangeAsync(Action<SqliteConnection> change)
    {
        Items = await database.WriteAsync(c =>
        {
            change(c);
            return Load(c);
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static IReadOnlyList<ReadingItem> Load(SqliteConnection connection) => connection.Query<ReadingItem>($"SELECT {Columns} FROM ReadingList ORDER BY AddedAt DESC, Id DESC").ToList();

    private static string ToKey(Uri address) => address.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
}

public sealed class DownloadStore(ProfileDatabase database) : IDownloadStore
{
    internal const int MaxEntries = 2000;

    public Task<IReadOnlyList<DownloadItem>> GetAsync() => database.ReadAsync<IReadOnlyList<DownloadItem>>(c =>
        [.. c.Query<Row>("SELECT * FROM DownloadEntries ORDER BY StartedAt DESC, Id DESC LIMIT @MaxEntries", new { MaxEntries }).Where(r => Uri.TryCreate(r.Address, UriKind.Absolute, out _)).Select(r => new DownloadItem
        {
            Id = r.Id, Address = new Uri(r.Address), Page = Uri.TryCreate(r.Page, UriKind.Absolute, out var page) ? page : null, Path = r.Path, MimeType = r.MimeType, State = (DownloadState)r.State,
            Received = r.Received, Total = r.Total, StartedAt = r.StartedAt, EndedAt = r.EndedAt, Problem = r.Problem,
        })]);

    public async Task SaveAsync(DownloadItem item)
    {
        var values = new
        {
            item.Id, Address = Shorten(item.Address), Page = item.Page?.AbsoluteUri, item.Path, item.MimeType, State = (int)item.State, item.Received, item.Total,
            item.StartedAt, EndedAt = item.EndedAt?.ToUnixTimeMilliseconds(), item.Problem,
        };
        if (item.Id != 0)
        {
            await database.WriteAsync(c => { c.Execute("UPDATE DownloadEntries SET Path = @Path, State = @State, Received = @Received, Total = @Total, EndedAt = @EndedAt, Problem = @Problem WHERE Id = @Id", values); });
            return;
        }
        item.Id = await database.WriteAsync(c => c.ExecuteScalar<long>("""
            INSERT INTO DownloadEntries (Address, Page, Path, MimeType, State, Received, Total, StartedAt, EndedAt, Problem)
            VALUES (@Address, @Page, @Path, @MimeType, @State, @Received, @Total, @StartedAt, @EndedAt, @Problem) RETURNING Id
            """, values));
    }

    public Task DeleteAsync(IReadOnlyCollection<long> ids) => database.WriteAsync(c => { c.Execute("DELETE FROM DownloadEntries WHERE Id IN @ids", new { ids }); });

    // A data: address holds the whole file.
    private static string Shorten(Uri address) => address.Scheme == "data" ? "data:," : address.AbsoluteUri;

    private sealed class Row
    {
        public long Id { get; init; }
        public string Address { get; init; } = "";
        public string? Page { get; init; }
        public string Path { get; init; } = "";
        public string MimeType { get; init; } = "";
        public int State { get; init; }
        public long Received { get; init; }
        public long? Total { get; init; }
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? EndedAt { get; init; }
        public string Problem { get; init; } = "";
    }
}

public sealed class IconStore(ProfileDatabase database, TimeProvider time) : IIconStore
{
    private const int MaxBytes = 100_000;
    private const string KnownHosts = "SELECT Host FROM HistoryEntries UNION SELECT Host FROM Bookmarks UNION SELECT Host FROM ReadingList";
    private readonly Dictionary<string, byte[]> _icons = [];

    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        foreach (var (host, icon) in await database.ReadAsync(c => c.Query<(string, byte[])>("SELECT Host, Icon FROM SiteIcons").ToList())) _icons[host] = icon;
    }

    public byte[]? Find(string host) => _icons.GetValueOrDefault(host);

    public async Task SaveAsync(string host, byte[] icon)
    {
        if (host.Length == 0 || icon.Length is 0 or > MaxBytes) return;
        // Asked in the database, because deleting history also deletes pictures.
        if (await database.ReadAsync(c => c.ExecuteScalar<byte[]?>("SELECT Icon FROM SiteIcons WHERE Host = @host", new { host })) is { } known && known.AsSpan().SequenceEqual(icon)) return;
        var isSaved = await database.WriteAsync(c => c.Execute($"""
            INSERT INTO SiteIcons (Host, Icon, SavedAt) SELECT @host, @icon, @now WHERE @host IN ({KnownHosts})
            ON CONFLICT (Host) DO UPDATE SET Icon = @icon, SavedAt = @now
            """, new { host, icon, now = time.GetUtcNow() }) > 0);
        if (!isSaved) return;
        _icons[host] = icon;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets pictures of sites that nothing refers to any more.</summary>
    internal static void Prune(SqliteConnection connection) => connection.Execute($"DELETE FROM SiteIcons WHERE Host NOT IN ({KnownHosts})");
}
