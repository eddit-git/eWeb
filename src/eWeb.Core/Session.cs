namespace eWeb.Core;

public sealed record TabState(string Address, string Title)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public bool IsPinned { get; init; }
    public bool IsMuted { get; init; }
    public double Zoom { get; init; } = 1;
    public Guid? GroupId { get; init; }

    /// <summary>The tab it came from, below which it stands.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>Whether the tabs below it are hidden.</summary>
    public bool IsFolded { get; init; }

    /// <summary>What the tab tells websites about the browser, or empty for the truth.</summary>
    public string UserAgent { get; init; } = "";
}

public sealed record TabGroup(Guid Id, string Name, string Color)
{
    public bool IsCollapsed { get; init; }

    /// <summary>Whether the tabs share a single place in the strip.</summary>
    public bool IsStacked { get; init; }
}

/// <summary>The tabs of one workspace in one window, and where the window was.</summary>
public sealed record SavedWindow(IReadOnlyList<TabState> Tabs, int ActiveTab)
{
    public long WorkspaceId { get; init; }
    public IReadOnlyList<TabGroup> Groups { get; init; } = [];
    public IReadOnlyList<SplitState> Splits { get; init; } = [];

    /// <summary>Other workspaces the window has open without showing them. These have no place of their own.</summary>
    public IReadOnlyList<SavedWindow> Parked { get; init; } = [];

    public double Left { get; init; }
    public double Top { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public bool IsMaximized { get; init; }

    /// <summary>A copy whose tabs and groups can live beside the originals.</summary>
    public SavedWindow WithNewIds()
    {
        var ids = new Dictionary<Guid, Guid>();
        foreach (var id in Tabs.Select(t => t.Id).Concat(Groups.Select(g => g.Id))) ids[id] = Guid.NewGuid();
        Guid? Renew(Guid? id) => id is { } old && ids.TryGetValue(old, out var renewed) ? renewed : null;
        return this with
        {
            Tabs = [.. Tabs.DistinctBy(t => t.Id).Select(t => t with { Id = ids[t.Id], GroupId = Renew(t.GroupId), ParentId = Renew(t.ParentId) })],
            Groups = [.. Groups.DistinctBy(g => g.Id).Select(g => g with { Id = ids[g.Id] })],
            Splits = [.. Splits.Select(s => s with { Tabs = [.. s.Tabs.Select(t => Renew(t)).OfType<Guid>()] })],
        };
    }
}

/// <summary>Everything needed to bring back a set of windows. Private windows are never part of one.</summary>
public sealed record SessionState(IReadOnlyList<SavedWindow> Windows)
{
    /// <summary>The same tabs sorted by workspace, including those no window was showing.</summary>
    public IReadOnlyDictionary<long, SessionState> ByWorkspace() =>
        Windows.SelectMany(w => w.Parked.Prepend(w with { Parked = [] })).Where(w => w.Tabs.Count > 0).GroupBy(w => w.WorkspaceId).ToDictionary(g => g.Key, g => new SessionState([.. g]));
}

public enum SessionKind
{
    /// <summary>The running session, replaced continuously.</summary>
    Current,

    /// <summary>Kept automatically from earlier runs.</summary>
    Snapshot,

    /// <summary>Saved and named by the user.</summary>
    Named,

    /// <summary>Some tabs kept under a name, to be opened in any window.</summary>
    Collection,
}

public sealed record SavedSession(long Id, SessionKind Kind, string Name, DateTimeOffset SavedAt, SessionState State);

public interface ISessionManager
{
    /// <summary>The session the previous run left behind, or null if there was none.</summary>
    SessionState? Previous { get; }

    /// <summary>True when the previous run ended without closing properly.</summary>
    bool PreviousRunCrashed { get; }

    /// <summary>Loads the previous session and marks this run as active. Call once, before the first save.</summary>
    Task BeginAsync();

    Task SaveCurrentAsync(SessionState state);

    /// <summary>Records a proper shutdown.</summary>
    Task EndAsync();

    Task<SavedSession> SaveNamedAsync(string name, SessionState state);
    Task<IReadOnlyList<SavedSession>> GetSavedAsync();

    /// <summary>Keeps some tabs apart from the saved sessions.</summary>
    Task<SavedSession> SaveCollectionAsync(string name, SessionState state);

    Task<IReadOnlyList<SavedSession>> GetCollectionsAsync();
    Task DeleteAsync(long id);
}
