namespace eWeb.Core;

public enum LinkHealth
{
    Unknown,
    Good,

    /// <summary>The server said that the page does not exist.</summary>
    Missing,

    /// <summary>No answer. The site may be gone, or only offline for now.</summary>
    Unreachable,
}

/// <summary>A bookmark or a folder of them.</summary>
public sealed record Bookmark
{
    public const long BarId = 1;
    public const long OtherId = 2;

    public long Id { get; init; }

    /// <summary>Null for the two fixed folders.</summary>
    public long? ParentId { get; init; }

    public bool IsFolder { get; init; }
    public string Title { get; init; } = "";
    public string Address { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsFavorite { get; init; }
    public DateTimeOffset AddedAt { get; init; }

    /// <summary>A picture chosen by the user, as PNG. Null shows the icon of the site.</summary>
    public byte[]? Icon { get; init; }

    public LinkHealth Health { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];

    public bool IsFixed => ParentId is null;
}

public enum BookmarkOrder { Title, Address, NewestFirst, OldestFirst }

/// <summary>A bookmark or folder that came from a file, with what is inside it.</summary>
public sealed record BookmarkNode(string Title, string? Address, string Description, DateTimeOffset? AddedAt, IReadOnlyList<string> Tags, IReadOnlyList<BookmarkNode> Children)
{
    public bool IsFolder => Address is null;

    /// <summary>Whether this is the folder that its browser showed as a bar.</summary>
    public bool IsBar { get; init; }
}

/// <summary>
/// The bookmarks of one profile. Everything is kept in memory, so reading is immediate. Changes are stored first.
/// </summary>
public interface IBookmarkService
{
    event EventHandler? Changed;

    Task StartAsync();

    /// <summary>In the order of their folders.</summary>
    IReadOnlyList<Bookmark> All { get; }

    IReadOnlyList<Bookmark> GetChildren(long folderId);
    Bookmark? Get(long id);

    /// <summary>The first bookmark of an address, ignoring a fragment or a closing slash.</summary>
    Bookmark? Find(Uri address);

    /// <summary>Matches titles, addresses, descriptions and tags. Every word has to match. <c>#tag</c> matches only tags.</summary>
    IReadOnlyList<Bookmark> Search(string text);

    /// <summary>Bookmarks that share their address with another one, grouped.</summary>
    IReadOnlyList<IReadOnlyList<Bookmark>> GetDuplicates();

    IReadOnlyList<string> Tags { get; }

    /// <param name="bookmark">Its id is ignored.</param>
    /// <param name="index">The place within the folder, or null for the end.</param>
    /// <returns>The stored bookmark.</returns>
    Task<Bookmark> AddAsync(Bookmark bookmark, int? index = null);

    /// <summary>Stores everything except the place.</summary>
    Task UpdateAsync(Bookmark bookmark);

    /// <exception cref="ArgumentException">A folder cannot go into itself, and the fixed folders stay where they are.</exception>
    Task MoveAsync(IReadOnlyCollection<long> ids, long folderId, int index);

    /// <summary>Deletes bookmarks, and folders with everything in them. The fixed folders stay.</summary>
    Task DeleteAsync(IReadOnlyCollection<long> ids);

    Task SortAsync(long folderId, BookmarkOrder order);
    Task SetHealthAsync(IReadOnlyDictionary<long, LinkHealth> health);

    /// <returns>How many bookmarks were added.</returns>
    Task<int> ImportAsync(IReadOnlyList<BookmarkNode> nodes, long folderId);
}

/// <summary>Finds out which addresses no longer lead anywhere.</summary>
public interface ILinkChecker
{
    /// <param name="report">Called for every address as soon as its answer is known.</param>
    Task CheckAsync(IReadOnlyCollection<Uri> addresses, Action<Uri, LinkHealth> report, CancellationToken cancellationToken);
}

/// <summary>Small pictures of visited and bookmarked sites.</summary>
public interface IIconStore
{
    event EventHandler? Changed;
    Task StartAsync();

    /// <returns>PNG bytes, or null.</returns>
    byte[]? Find(string host);

    /// <summary>Keeps a picture if the site is in the history, the bookmarks or the reading list.</summary>
    Task SaveAsync(string host, byte[] icon);
}

public enum ArticleBlockKind { Paragraph, Heading, Quote, Code, ListItem }

public sealed record ArticleBlock(ArticleBlockKind Kind, string Text);

/// <summary>The readable text of a page without anything around it.</summary>
public sealed record Article(string Title, string Byline, IReadOnlyList<ArticleBlock> Blocks)
{
    private const int WordsPerMinute = 220;

    public string Excerpt => Blocks.FirstOrDefault(b => b.Kind == ArticleBlockKind.Paragraph)?.Text is { } text ? text.Length > 240 ? text[..239].TrimEnd() + "…" : text : "";
    public int Minutes => Math.Max(1, (int)Math.Round(Blocks.Sum(b => b.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length) / (double)WordsPerMinute));
}

public sealed class ReadingItem
{
    public long Id { get; init; }
    public string Address { get; init; } = "";
    public string Host { get; init; } = "";
    public string Title { get; init; } = "";
    public string Excerpt { get; init; } = "";

    /// <summary>Time to read the saved text, or 0 without one.</summary>
    public int Minutes { get; init; }

    public DateTimeOffset AddedAt { get; init; }
    public DateTimeOffset? ReadAt { get; init; }
    public bool HasArticle { get; init; }
}

public interface IReadingList
{
    event EventHandler? Changed;
    Task StartAsync();

    /// <summary>Newest first.</summary>
    IReadOnlyList<ReadingItem> Items { get; }

    ReadingItem? Find(Uri address);

    /// <summary>Adds a page, or replaces what is stored for it and marks it unread.</summary>
    /// <param name="article">Its text, kept for reading without a connection.</param>
    Task<ReadingItem> AddAsync(Uri address, string title, Article? article);

    Task SetReadAsync(long id, bool isRead);
    Task DeleteAsync(IReadOnlyCollection<long> ids);
    Task<Article?> GetArticleAsync(long id);
}
