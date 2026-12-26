using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One workspace. Every change is stored at once.</summary>
public sealed partial class WorkspaceRow(Workspace workspace, WorkspacesViewModel page) : ObservableObject
{
    /// <summary>The choice that means the ordinary bookmarks bar.</summary>
    public const long SharedBookmarks = 0;

    public Workspace Workspace { get; private set; } = workspace;
    public long Id => Workspace.Id;
    public IReadOnlyList<string> Glyphs => Workspace.Glyphs;
    public IReadOnlyList<TabColor> Colors => TabColors.All;
    public IReadOnlyList<FolderChoice> Folders => page.Folders;

    public string Name
    {
        get => Workspace.Name;
        set
        {
            var name = value.Trim();
            if (WorkspacesViewModel.ValidateName(name) is null) Save(Workspace with { Name = name });
            OnPropertyChanged();
        }
    }

    public string? Glyph
    {
        get => Workspace.Glyph;
        set { if (value is not null) Save(Workspace with { Glyph = value }); }
    }

    public string? Color
    {
        get => Workspace.Color;
        set { if (value is not null) Save(Workspace with { Color = value }); }
    }

    public long BookmarkFolder
    {
        get => Workspace.BookmarkFolderId is { } folder && page.Folders.Any(f => f.Id == folder) ? folder : SharedBookmarks;
        set => Save(Workspace with { BookmarkFolderId = value == SharedBookmarks ? null : value });
    }

    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial bool IsHere { get; private set; }

    internal void Show(Workspace current, string detail, bool isHere)
    {
        (Detail, IsHere) = (detail, isHere);
        if (Workspace == current) return;
        Workspace = current;
        OnPropertyChanged("");
    }

    private void Save(Workspace changed)
    {
        if (changed != Workspace) _ = page.SaveAsync(changed);
    }
}

/// <summary>eweb://workspaces: creates, describes, orders and deletes workspaces.</summary>
public sealed partial class WorkspacesViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly IWorkspaceStore _store;

    public WorkspacesViewModel(TabViewModel tab)
    {
        _tab = tab;
        _store = tab.Context.Workspaces;
        Folders = [new FolderChoice(WorkspaceRow.SharedBookmarks, "The same as everywhere", 0), .. FolderChoice.All(tab.Context.Bookmarks).Where(f => f.Id is not (Bookmark.BarId or Bookmark.OtherId))];
        _store.Changed += OnChanged;
        Refresh();
    }

    public IReadOnlyList<FolderChoice> Folders { get; }

    [ObservableProperty] public partial IReadOnlyList<WorkspaceRow> Rows { get; private set; } = [];

    /// <summary>Ready-made workspaces that do not exist yet.</summary>
    [ObservableProperty] public partial IReadOnlyList<Workspace> Suggestions { get; private set; } = [];

    public void Dispose() => _store.Changed -= OnChanged;

    /// <summary>Asks for a name, makes the workspace, and either opens it or sends the given tabs there.</summary>
    public static async Task CreateAsync(BrowserWindowViewModel window, IReadOnlyList<TabViewModel> tabs)
    {
        if (window.IsPrivate || window.Shell.Dialogs.Ask("New workspace", "A workspace has its own tabs, groups and side panel. Cookies and sign-ins stay the same in all of them.", "", "Create", ValidateName) is not { } name) return;
        var store = window.Context.Workspaces;
        var known = Workspace.Templates.FirstOrDefault(t => t.Name.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase));
        var added = await store.AddAsync(new Workspace(0, name.Trim(), known?.Glyph ?? Workspace.Glyphs[store.All.Count % Workspace.Glyphs.Count], known?.Color ?? TabColors.Unused(store.All.Select(w => w.Color))));
        if (tabs.Count > 0) window.SendTo(tabs, added.Id);
        else window.OpenWorkspace(added.Id);
    }

    internal static string? ValidateName(string name) => name.Trim().Length switch { 0 => "Enter a name.", > 30 => "Use at most 30 characters.", _ => null };

    internal Task SaveAsync(Workspace workspace) => _store.UpdateAsync(workspace);

    [RelayCommand] private Task Create() => CreateAsync(_tab.Owner!, []);
    [RelayCommand] private Task AddSuggestion(Workspace template) => _store.AddAsync(template);
    [RelayCommand] private void Open(WorkspaceRow row) => _tab.Owner?.OpenWorkspace(row.Id);
    [RelayCommand] private Task MoveUp(WorkspaceRow row) => MoveAsync(row, -1);
    [RelayCommand] private Task MoveDown(WorkspaceRow row) => MoveAsync(row, 1);

    [RelayCommand]
    private async Task Delete(WorkspaceRow row)
    {
        if (_tab.Owner is not { } window) return;
        if (_store.All.Count == 1)
        {
            window.Shell.Dialogs.Inform("This is the only workspace", "Create another one before deleting it.");
            return;
        }
        var count = CountTabs(row.Id);
        if (!window.Shell.Dialogs.Confirm($"Delete {row.Name}?", (count > 0 ? $"Its {count} {(count == 1 ? "tab closes" : "tabs close")}. " : "") + "Bookmarks, history and cookies are not touched.", "Delete", isDangerous: true)) return;
        // This page may be one of the tabs that close, so nothing here relies on it afterwards.
        var (context, store, id) = (_tab.Context, _store, row.Id);
        foreach (var other in window.Shell.Windows.Where(w => w.Context == context).ToList()) other.DropWorkspace(id);
        await store.DeleteAsync(id);
    }

    private Task MoveAsync(WorkspaceRow row, int step) => _store.MoveAsync(row.Id, Rows.ToList().IndexOf(row) + step);

    private int CountTabs(long id) => _store.CountStored(id) + (_tab.Owner?.Shell.Windows.Where(w => w.Context == _tab.Context && !w.IsPrivate).Sum(w => w.CountTabs(id)) ?? 0);

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var rows = _store.All.Select(w => Rows.FirstOrDefault(r => r.Id == w.Id) ?? new WorkspaceRow(w, this)).ToList();
        foreach (var (row, workspace) in rows.Zip(_store.All))
        {
            var (count, isHere) = (CountTabs(workspace.Id), workspace.Id == _tab.Owner?.Workspace.Id);
            row.Show(workspace, $"{count} {(count == 1 ? "tab" : "tabs")}" + (isHere ? ", open in this window" : ""), isHere);
        }
        if (!rows.SequenceEqual(Rows)) Rows = rows;
        Suggestions = [.. Workspace.Templates.Where(t => _store.All.All(w => !w.Name.Equals(t.Name, StringComparison.CurrentCultureIgnoreCase)))];
    }
}
