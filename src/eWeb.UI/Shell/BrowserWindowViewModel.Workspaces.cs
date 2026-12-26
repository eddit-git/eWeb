using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Split views, workspaces, sleeping tabs and collections.</summary>
public sealed partial class BrowserWindowViewModel
{
    private readonly List<SplitViewModel> _splits = [];
    private readonly Dictionary<long, TabSet> _parked = [];
    private long _workspaceId;

    /// <summary>The split view that the active tab belongs to.</summary>
    [ObservableProperty] public partial SplitViewModel? Split { get; private set; }

    public Workspace Workspace => Context.Workspaces.Get(_workspaceId);

    /// <summary>Every tab of the window, including those of workspaces it does not show right now.</summary>
    public IEnumerable<TabViewModel> AllTabs => _tabs.Concat(_parked.Values.SelectMany(s => s.Tabs));

    /// <summary>All tabs with the name of their workspace.</summary>
    public IEnumerable<(string Place, TabViewModel Tab)> ListTabs()
    {
        var here = IsPrivate ? "Private" : Workspace.Name;
        return _tabs.Select(t => (here, t)).Concat(_parked.Values.SelectMany(s => s.Tabs.Select(t => (Context.Workspaces.Get(s.WorkspaceId).Name, t))));
    }

    /// <summary>A tab came into the window or left it. Switching between workspaces does not count.</summary>
    public event EventHandler? AllTabsChanged;

    // ---- Split view ----

    /// <summary>Shows tabs at the same time. Any of them leaves the split view it was in.</summary>
    public void ShowTogether(IReadOnlyList<TabViewModel> tabs, SplitLayout layout)
    {
        tabs = [.. tabs.Where(_tabs.Contains).Distinct().Take(SplitGeometry.MaxPanes)];
        if (tabs.Count < 2) return;
        foreach (var tab in tabs) TakeFromSplit(tab);
        _splits.Add(new SplitViewModel(tabs, layout));
        ClearSelection();
        Activate(tabs.Contains(ActiveTab) ? ActiveTab : tabs[0]);
    }

    /// <summary>Adds a panel beside the active tab.</summary>
    /// <param name="tab">Null for a new tab.</param>
    /// <param name="layout">Null keeps the present one.</param>
    public void AddPane(TabViewModel? tab = null, SplitLayout? layout = null, bool isFirst = false)
    {
        var active = ActiveTab;
        if (tab == active || Split is { IsFull: true }) return;
        tab ??= NewTab(activate: false, index: _tabs.IndexOf(active) + 1);
        TakeFromSplit(tab);
        if (Split is { } split)
        {
            split.Add(tab, isFirst ? 0 : split.Tabs.Count);
            if (layout is { } wanted && wanted != split.Layout) split.Use(wanted);
        }
        else _splits.Add(new SplitViewModel(isFirst ? [tab, active] : [active, tab], layout ?? SplitLayout.Columns));
        Activate(tab);
        if (tab.Address == TabViewModel.NewTabAddress) FocusAddressBar();
    }

    /// <summary>Takes a tab out of its split view, which ends when only one would be left.</summary>
    public void LeaveSplit(TabViewModel tab)
    {
        TakeFromSplit(tab);
        ShowPanes();
        Shell.RequestSessionSave(Context);
    }

    public void EndSplit()
    {
        if (Split is not { } split) return;
        _splits.Remove(split);
        ShowPanes();
        Shell.RequestSessionSave(Context);
    }

    public void ArrangeSplit(SplitLayout layout)
    {
        Split?.Use(layout);
        Shell.RequestSessionSave(Context);
    }

    private void TakeFromSplit(TabViewModel tab)
    {
        if (_splits.Find(s => s.Tabs.Contains(tab)) is not { } split) return;
        split.Remove(tab);
        if (split.Tabs.Count < 2) _splits.Remove(split);
    }

    /// <summary>Decides which tabs are visible. Their pages load at once.</summary>
    private void ShowPanes()
    {
        Split = _splits.Find(s => s.Tabs.Contains(ActiveTab));
        foreach (var tab in AllTabs) tab.IsShown = tab == ActiveTab || (Split is { } split && split.Tabs.Contains(tab));
        foreach (var tab in _tabs) tab.IsInSplit = _splits.Any(s => s.Tabs.Contains(tab));
        if (Split is not null) foreach (var tab in Split.Tabs) tab.EnsureLoaded();
    }

    // ---- Workspaces ----

    /// <summary>Whether the window has the tabs of a workspace, shown or not.</summary>
    public bool Holds(long workspaceId) => !IsPrivate && (_workspaceId == workspaceId || _parked.ContainsKey(workspaceId));

    /// <summary>How many tabs a workspace has in this window.</summary>
    public int CountTabs(long workspaceId) => workspaceId == _workspaceId ? _tabs.Count : _parked.TryGetValue(workspaceId, out var set) ? set.Tabs.Count : 0;

    /// <summary>Shows a workspace: here, or in the window that already shows it.</summary>
    public void OpenWorkspace(long id)
    {
        if (IsPrivate || id == _workspaceId) return;
        if (!_parked.ContainsKey(id) && OtherWindows().FirstOrDefault(w => w._workspaceId == id) is { } open)
        {
            Shell.Activate(open);
            return;
        }
        Obtain(id);
        Switch(id);
    }

    public void CycleWorkspaces(int step)
    {
        var all = Context.Workspaces.All;
        OpenWorkspace(all[(all.ToList().FindIndex(w => w.Id == _workspaceId) + step + all.Count) % all.Count].Id);
    }

    /// <summary>Moves tabs to another workspace without showing it.</summary>
    public void SendTo(IReadOnlyList<TabViewModel> tabs, long id)
    {
        if (IsPrivate || id == _workspaceId) return;
        var target = _parked.ContainsKey(id) ? null : OtherWindows().FirstOrDefault(w => w._workspaceId == id);
        if (target is null) Obtain(id);
        foreach (var tab in tabs.ToList())
        {
            tab.Group = null;
            tab.ParentId = null;
            tab.IsSelected = false;
            Remove(tab);
            if (target is not null) target.Insert(tab, target._tabs.Count);
            else
            {
                Attach(tab);
                var set = _parked[id];
                set.Tabs.Add(tab);
                set.Active ??= tab;
                AllTabsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        OnPropertyChanged(nameof(Workspace));
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Lets go of a workspace that is being deleted. Its tabs can still be reopened.</summary>
    public void DropWorkspace(long id)
    {
        if (!Holds(id)) return;
        if (_workspaceId == id)
        {
            var next = Context.Workspaces.All.First(w => w.Id != id).Id;
            if (!_parked.ContainsKey(next)) _parked[next] = new TabSet(next);
            Switch(next);
        }
        var set = _parked[id];
        _parked.Remove(id);
        if (set.Active is { } active) Context.RecentlyClosed.Add(new ClosedItem(active.ToState(), 0, set.ToState()));
        foreach (var tab in set.Tabs)
        {
            Detach(tab);
            tab.Dispose();
        }
        AllTabsChanged?.Invoke(this, EventArgs.Empty);
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Brings back what the workspace of a new window had when it was last put away.</summary>
    public void LoadStored()
    {
        if (IsPrivate || _tabs.Count > 0 || OtherWindows().Any(w => w.Holds(_workspaceId)) || Context.Workspaces.Take(_workspaceId) is not { Windows: [var first, ..] }) return;
        Restore(first with { Parked = [] });
    }

    private IEnumerable<BrowserWindowViewModel> OtherWindows() => Shell.Windows.Where(w => w != this && w.Context == Context && !w.IsPrivate);

    /// <summary>Gets the tabs of a workspace into this window, from another one or from where they were stored.</summary>
    private void Obtain(long id)
    {
        if (_parked.ContainsKey(id)) return;
        if (OtherWindows().FirstOrDefault(w => w._parked.ContainsKey(id)) is { } other)
        {
            var set = other._parked[id];
            other._parked.Remove(id);
            foreach (var tab in set.Tabs) other.Detach(tab);
            other.AllTabsChanged?.Invoke(other, EventArgs.Empty);
            Park(set);
            return;
        }
        var stored = Context.Workspaces.Take(id)?.Windows ?? [];
        Park(stored.Count > 0 ? TabSet.Load(Context, isPrivate: false, stored[0] with { WorkspaceId = id, Parked = [] }) : new TabSet(id));
        foreach (var window in stored.Skip(1)) Shell.OpenWindow(Context, isPrivate: false, window with { Parked = [] });
    }

    private void Park(TabSet set)
    {
        foreach (var tab in set.Tabs) Attach(tab);
        _parked[set.WorkspaceId] = set;
        AllTabsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Switch(long id)
    {
        ClearSelection();
        var left = new TabSet(_workspaceId) { Active = ActiveTab };
        left.Tabs.AddRange(_tabs);
        left.Groups.AddRange(_groups);
        left.Splits.AddRange(_splits);
        var shown = _parked[id];
        _parked.Remove(id);
        _parked[_workspaceId] = left;
        _workspaceId = id;
        Show(shown);
        OnPropertyChanged(nameof(Workspace));
        Side.FollowWorkspace();
        BookmarkBar.FollowWorkspace();
        Shell.RequestSessionSave(Context);
    }

    private void Show(TabSet set)
    {
        _tabs.Clear();
        foreach (var tab in set.Tabs) _tabs.Add(tab);
        _groups.Clear();
        _groups.AddRange(set.Groups);
        _splits.Clear();
        _splits.AddRange(set.Splits);
        if (_tabs.Count == 0) NewTab();
        else
        {
            Arrange();
            Activate(set.Active is { } active && _tabs.Contains(active) ? active : _tabs[0]);
        }
    }

    private void OnWorkspacesChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Workspace));
        BookmarkBar.FollowWorkspace();
    }

    // ---- Sleep ----

    /// <summary>Puts tabs to sleep, or unloads them, when they have not been looked at for as long as the settings say.</summary>
    public void RestTabs(DateTimeOffset now)
    {
        var sleep = ResourceCare.GetSleepMinutes(Context.Settings, ResourceCare.IsSavingEnergy(Context.Settings));
        var unload = Context.Settings.Get(BrowserSettings.UnloadHours);
        if (sleep == 0 && unload == 0) return;
        foreach (var tab in AllTabs.Where(CanRest).ToList())
        {
            var idle = now - tab.LastActive;
            if (unload > 0 && idle >= TimeSpan.FromHours(unload)) tab.Unload();
            else if (sleep > 0 && !tab.IsAsleep && idle >= TimeSpan.FromMinutes(sleep)) _ = tab.SleepAsync();
        }
    }

    /// <summary>Whether nothing would be interrupted if this tab stopped.</summary>
    internal bool CanRest(TabViewModel tab) =>
        tab is { Content: TabContent.Page, IsShown: false, IsLoading: false, IsAudible: false, Capturing: CaptureDevices.None } && tab.Prompts.Items.Count == 0
        && !(tab.IsPinned && Context.Settings.Get(BrowserSettings.KeepPinnedAwake))
        && !SiteList.Contains(Context.Settings.Get(BrowserSettings.AwakeSites), tab.Address)
        && !Context.Downloads.Items.Any(d => d.IsActive && d.Page == tab.Address);

    // ---- Collections ----

    /// <summary>Keeps tabs under a name, so that they can be closed now and opened again any time.</summary>
    public async Task SaveCollectionAsync(IReadOnlyList<TabViewModel> tabs)
    {
        if (IsPrivate || tabs.Count == 0) return;
        var suggestion = tabs[0].Group is { Name.Length: > 0 } group && tabs.All(t => t.Group == group) ? group.Name : "";
        if (Shell.Dialogs.Ask(tabs.Count == 1 ? "Save this tab" : $"Save {tabs.Count} tabs", "Enter a name for the collection.", suggestion, "Save", text => text.Trim().Length == 0 ? "Enter a name." : null) is not { } name) return;
        var set = new TabSet(_workspaceId) { Active = tabs[0] };
        set.Tabs.AddRange(tabs);
        set.Groups.AddRange(_groups);
        await Context.Sessions.SaveCollectionAsync(name.Trim(), new SessionState([set.ToState()]));
        ActiveTab.Notice = $"Saved as {name.Trim()}. You find it on the Tabs page.";
    }

    /// <summary>Opens the tabs of a collection behind the present ones.</summary>
    public void OpenCollection(SavedSession collection)
    {
        TabViewModel? first = null;
        foreach (var window in collection.State.Windows)
        {
            var set = TabSet.Load(Context, IsPrivate, window);
            _groups.AddRange(set.Groups);
            foreach (var tab in set.Tabs)
            {
                Insert(tab, _tabs.Count);
                first ??= tab;
            }
        }
        if (first is not null) Activate(first);
    }
}
