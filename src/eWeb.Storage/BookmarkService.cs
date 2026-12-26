using Dapper;
using eWeb.Core;
using Microsoft.Data.Sqlite;

namespace eWeb.Storage;

public sealed class BookmarkService(ProfileDatabase database, TimeProvider time) : IBookmarkService
{
    private Dictionary<long, Bookmark> _byId = [];
    private ILookup<long, Bookmark> _children = Array.Empty<Bookmark>().ToLookup(_ => 0L);
    private ILookup<string, Bookmark> _byAddress = Array.Empty<Bookmark>().ToLookup(_ => "");

    public event EventHandler? Changed;

    public IReadOnlyList<Bookmark> All { get; private set; } = [];
    public IReadOnlyList<string> Tags { get; private set; } = [];

    public async Task StartAsync() => Show(await database.ReadAsync(Load));

    public IReadOnlyList<Bookmark> GetChildren(long folderId) => [.. _children[folderId]];
    public Bookmark? Get(long id) => _byId.GetValueOrDefault(id);
    public Bookmark? Find(Uri address) => _byAddress[ToKey(address.AbsoluteUri)].FirstOrDefault();

    public IReadOnlyList<Bookmark> Search(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. All.Where(b => !b.IsFixed && words.All(word => word.StartsWith('#') && word.Length > 1
            ? b.Tags.Any(t => t.StartsWith(word[1..], StringComparison.CurrentCultureIgnoreCase))
            : b.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase) || b.Address.Contains(word, StringComparison.OrdinalIgnoreCase)
                || b.Description.Contains(word, StringComparison.CurrentCultureIgnoreCase) || b.Tags.Any(t => t.Contains(word, StringComparison.CurrentCultureIgnoreCase))))];
    }

    public IReadOnlyList<IReadOnlyList<Bookmark>> GetDuplicates() => [.. _byAddress.Where(g => g.Count() > 1).Select(g => (IReadOnlyList<Bookmark>)[.. g])];

    public async Task<Bookmark> AddAsync(Bookmark bookmark, int? index = null)
    {
        long id = 0;
        await ChangeAsync(c =>
        {
            var parent = RequireFolder(c, bookmark.ParentId ?? Bookmark.OtherId);
            var count = c.ExecuteScalar<int>("SELECT COUNT(*) FROM Bookmarks WHERE ParentId = @parent", new { parent });
            var position = Math.Clamp(index ?? count, 0, count);
            var order = c.Query<long>("SELECT Id FROM Bookmarks WHERE ParentId = @parent ORDER BY Position, Id", new { parent }).ToList();
            id = Insert(c, bookmark with { ParentId = parent, AddedAt = bookmark.AddedAt == default ? time.GetUtcNow() : bookmark.AddedAt }, position);
            order.Insert(position, id);
            SetOrder(c, parent, order);
        });
        return _byId[id];
    }

    public Task UpdateAsync(Bookmark bookmark) => ChangeAsync(c =>
    {
        // A different address has not been checked yet.
        c.Execute("""
            UPDATE Bookmarks SET Health = CASE WHEN Address = @Address THEN Health ELSE 0 END, Title = @Title, Address = @Address, Host = @Host, Description = @Description, IsFavorite = @IsFavorite, Icon = @Icon
            WHERE Id = @Id AND ParentId IS NOT NULL
            """, new { bookmark.Id, bookmark.Title, bookmark.Address, Host = HostOf(bookmark.Address), bookmark.Description, bookmark.IsFavorite, bookmark.Icon });
        SetTags(c, bookmark.Id, bookmark.Tags);
    });

    public Task MoveAsync(IReadOnlyCollection<long> ids, long folderId, int index)
    {
        for (var folder = Get(folderId); folder is not null; folder = folder.ParentId is { } parent ? Get(parent) : null)
            if (ids.Contains(folder.Id)) throw new ArgumentException("A folder cannot be moved into itself.", nameof(folderId));
        if (ids.Any(id => Get(id) is not { IsFixed: false })) throw new ArgumentException("This cannot be moved.", nameof(ids));
        return ChangeAsync(c =>
        {
            RequireFolder(c, folderId);
            var order = c.Query<long>("SELECT Id FROM Bookmarks WHERE ParentId = @folderId ORDER BY Position, Id", new { folderId }).ToList();
            // The place is counted with the moved ones still in it.
            var before = order.Take(index).Count(id => !ids.Contains(id));
            order.RemoveAll(ids.Contains);
            order.InsertRange(Math.Min(before, order.Count), ids);
            SetOrder(c, folderId, order);
        });
    }

    public Task DeleteAsync(IReadOnlyCollection<long> ids) => ChangeAsync(c =>
    {
        c.Execute("DELETE FROM Bookmarks WHERE Id IN @ids AND ParentId IS NOT NULL", new { ids });
        IconStore.Prune(c);
    });

    public Task SortAsync(long folderId, BookmarkOrder order) => ChangeAsync(c =>
    {
        var children = GetChildren(folderId);
        var sorted = order switch
        {
            BookmarkOrder.Title => children.OrderByDescending(b => b.IsFolder).ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            BookmarkOrder.Address => children.OrderByDescending(b => b.IsFolder).ThenBy(b => HostOf(b.Address)).ThenBy(b => b.Address, StringComparer.OrdinalIgnoreCase),
            BookmarkOrder.NewestFirst => children.OrderByDescending(b => b.AddedAt),
            _ => children.OrderBy(b => b.AddedAt),
        };
        SetOrder(c, folderId, sorted.Select(b => b.Id));
    });

    public Task SetHealthAsync(IReadOnlyDictionary<long, LinkHealth> health) => ChangeAsync(c =>
    {
        var now = time.GetUtcNow();
        c.Execute("UPDATE Bookmarks SET Health = @health, CheckedAt = @now WHERE Id = @id", health.Select(h => new { id = h.Key, health = (int)h.Value, now }).ToList());
    });

    public async Task<int> ImportAsync(IReadOnlyList<BookmarkNode> nodes, long folderId)
    {
        var count = 0;
        await ChangeAsync(c => Add(c, nodes, RequireFolder(c, folderId)));
        return count;

        void Add(SqliteConnection c, IReadOnlyList<BookmarkNode> children, long parent)
        {
            var position = c.ExecuteScalar<int>("SELECT COALESCE(MAX(Position) + 1, 0) FROM Bookmarks WHERE ParentId = @parent", new { parent });
            foreach (var node in children)
            {
                var id = Insert(c, new Bookmark { ParentId = parent, IsFolder = node.IsFolder, Title = node.Title, Address = node.Address ?? "", Description = node.Description, AddedAt = node.AddedAt ?? time.GetUtcNow(), Tags = node.Tags }, position++);
                if (node.IsFolder) Add(c, node.Children, id);
                else count++;
            }
        }
    }

    private async Task ChangeAsync(Action<SqliteConnection> change)
    {
        Show(await database.WriteAsync(c =>
        {
            change(c);
            return Load(c);
        }));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Show(IReadOnlyList<Bookmark> bookmarks)
    {
        _byId = bookmarks.ToDictionary(b => b.Id);
        _children = bookmarks.Where(b => b.ParentId is not null).ToLookup(b => b.ParentId!.Value);
        _byAddress = bookmarks.Where(b => !b.IsFolder).ToLookup(b => ToKey(b.Address));
        Tags = [.. bookmarks.SelectMany(b => b.Tags).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
        var ordered = new List<Bookmark>(bookmarks.Count);
        foreach (var root in bookmarks.Where(b => b.IsFixed).OrderBy(b => b.Id)) Append(root);
        All = ordered;

        void Append(Bookmark bookmark)
        {
            ordered.Add(bookmark);
            foreach (var child in _children[bookmark.Id]) Append(child);
        }
    }

    private static IReadOnlyList<Bookmark> Load(SqliteConnection connection)
    {
        var tags = connection.Query<(long Id, string Tag)>("SELECT BookmarkId, Tag FROM BookmarkTags ORDER BY Tag").ToLookup(t => t.Id, t => t.Tag);
        return [.. connection.Query<Row>("SELECT * FROM Bookmarks ORDER BY ParentId, Position, Id").Select(r => new Bookmark
        {
            Id = r.Id, ParentId = r.ParentId, IsFolder = r.IsFolder, Title = r.Title, Address = r.Address, Description = r.Description, IsFavorite = r.IsFavorite,
            AddedAt = r.AddedAt, Icon = r.Icon, Health = (LinkHealth)r.Health, CheckedAt = r.CheckedAt, Tags = [.. tags[r.Id]],
        })];
    }

    private static long Insert(SqliteConnection connection, Bookmark bookmark, int position)
    {
        var id = connection.ExecuteScalar<long>("""
            INSERT INTO Bookmarks (ParentId, Position, IsFolder, Title, Address, Host, Description, IsFavorite, AddedAt, Icon, Health)
            VALUES (@ParentId, @position, @IsFolder, @Title, @Address, @Host, @Description, @IsFavorite, @AddedAt, @Icon, 0) RETURNING Id
            """, new { bookmark.ParentId, position, bookmark.IsFolder, bookmark.Title, bookmark.Address, Host = HostOf(bookmark.Address), bookmark.Description, bookmark.IsFavorite, bookmark.AddedAt, bookmark.Icon });
        SetTags(connection, id, bookmark.Tags);
        return id;
    }

    private static void SetTags(SqliteConnection connection, long id, IReadOnlyList<string> tags)
    {
        connection.Execute("DELETE FROM BookmarkTags WHERE BookmarkId = @id", new { id });
        connection.Execute("INSERT OR IGNORE INTO BookmarkTags (BookmarkId, Tag) VALUES (@id, @tag)", tags.Select(t => t.Trim().TrimStart('#')).Where(t => t.Length > 0).Select(tag => new { id, tag }));
    }

    private static void SetOrder(SqliteConnection connection, long folderId, IEnumerable<long> ids) =>
        connection.Execute("UPDATE Bookmarks SET ParentId = @folderId, Position = @position WHERE Id = @id", ids.Select((id, position) => new { folderId, id, position }).ToList());

    private static long RequireFolder(SqliteConnection connection, long id) =>
        connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Bookmarks WHERE Id = @id AND IsFolder = 1", new { id }) == 1 ? id : throw new ArgumentException("This folder no longer exists.", nameof(id));

    private static string HostOf(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : "";

    private static string ToKey(string address)
    {
        var fragment = address.IndexOf('#');
        return (fragment < 0 ? address : address[..fragment]).TrimEnd('/');
    }

    private sealed class Row
    {
        public long Id { get; init; }
        public long? ParentId { get; init; }
        public bool IsFolder { get; init; }
        public string Title { get; init; } = "";
        public string Address { get; init; } = "";
        public string Description { get; init; } = "";
        public bool IsFavorite { get; init; }
        public DateTimeOffset AddedAt { get; init; }
        public byte[]? Icon { get; init; }
        public int Health { get; init; }
        public DateTimeOffset? CheckedAt { get; init; }
    }
}
