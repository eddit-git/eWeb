namespace eWeb.Core;

/// <summary>
/// A set of tabs for one purpose. It only sorts things: all workspaces of a profile share cookies, history and passwords.
/// Keeping those apart takes a separate <see cref="Profile"/>.
/// </summary>
public sealed record Workspace(long Id, string Name, string Glyph, string Color)
{
    /// <summary>A folder of bookmarks that takes the place of the bookmarks bar, or null.</summary>
    public long? BookmarkFolderId { get; init; }

    /// <summary>The list that the side panel shows here, or empty when it is closed.</summary>
    public string SideSection { get; init; } = "";

    public double SideWidth { get; init; } = 290;

    /// <summary>Suggestions for a new workspace.</summary>
    public static IReadOnlyList<Workspace> Templates { get; } =
    [
        new(0, "Personal", "\uE77B", "#1E90FF"), new(0, "Work", "\uE821", "#7064FF"), new(0, "Development", "\uE943", "#34D399"),
        new(0, "Entertainment", "\uE768", "#F472B6"), new(0, "Research", "\uE82D", "#FBBF24"),
    ];

    public static IReadOnlyList<string> Glyphs { get; } =
    [
        "\uE77B", "\uE821", "\uE943", "\uE768", "\uE82D", "\uE80F", "\uE7BF", "\uE7FC", "\uE8D6", "\uE722", "\uE734", "\uE709",
        "\uE715", "\uE787", "\uE790", "\uE774", "\uEB51", "\uE7BE", "\uE8F1", "\uE945",
    ];
}

/// <summary>The workspaces of one profile. Reading is immediate, and every change is stored at once.</summary>
public interface IWorkspaceStore
{
    /// <summary>In the order chosen by the user. Never empty.</summary>
    IReadOnlyList<Workspace> All { get; }

    event EventHandler? Changed;

    Task StartAsync();

    /// <returns>The workspace, or the first one if it no longer exists.</returns>
    Workspace Get(long id);

    Task<Workspace> AddAsync(Workspace workspace);
    Task UpdateAsync(Workspace workspace);
    Task MoveAsync(long id, int index);

    /// <exception cref="InvalidOperationException">It is the last one.</exception>
    Task DeleteAsync(long id);

    /// <summary>Keeps the windows of a workspace that nobody shows any more.</summary>
    Task StoreAsync(long id, SessionState state);

    /// <returns>How many tabs are waiting.</returns>
    int CountStored(long id);

    /// <summary>Hands out the stored windows. They are forgotten, because whoever takes them shows them now.</summary>
    SessionState? Take(long id);
}
