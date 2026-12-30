using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>One browser window: its tabs and the actions that work on them.</summary>
public sealed partial class BrowserWindowViewModel : ObservableObject, IDisposable
{
    private static readonly double[] ZoomSteps = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

    private const int ManyTabs = 15;

    private readonly ObservableCollection<TabViewModel> _tabs = [];
    private bool _closing;

    public BrowserWindowViewModel(ProfileContext context, IWindowManager shell, bool isPrivate)
    {
        Context = context;
        Shell = shell;
        IsPrivate = isPrivate;
        // A new window goes on in the workspace of the one used last.
        _workspaceId = (shell.Windows.LastOrDefault(w => w.Context == context && !w.IsPrivate)?.Workspace ?? context.Workspaces.All[0]).Id;
        Tabs = new ReadOnlyObservableCollection<TabViewModel>(_tabs);
        Strip = new ReadOnlyObservableCollection<object>(_strip);
        Omnibox = new OmniboxViewModel(this);
        Find = new FindViewModel(this);
        Palette = new PaletteViewModel(this);
        Shield = new Pages.ShieldMenuViewModel(this);
        Fill = new FillViewModel(this);
        Site = new SiteMenuViewModel(this);
        Sniffer = new SnifferViewModel(this);
        Addons = new Pages.AddonMenuViewModel(this);
        Downloads = new Pages.DownloadMenuViewModel(this);
        PageFacts = new DeveloperBarViewModel(this);
        Tests = new TestBarViewModel(this);
        Star = new StarViewModel(this);
        BookmarkBar = new BookmarkBarViewModel(this);
        Side = new SidePanelViewModel(this);
        context.Settings.Changed += OnSettingChanged;
        context.Workspaces.Changed += OnWorkspacesChanged;
    }

    public ProfileContext Context { get; }
    public IWindowManager Shell { get; }
    public bool IsPrivate { get; }
    public ReadOnlyObservableCollection<TabViewModel> Tabs { get; }
    public OmniboxViewModel Omnibox { get; }
    public FindViewModel Find { get; }
    public PaletteViewModel Palette { get; }
    public Pages.ShieldMenuViewModel Shield { get; }
    public FillViewModel Fill { get; }
    public SiteMenuViewModel Site { get; }
    public SnifferViewModel Sniffer { get; }
    public Pages.AddonMenuViewModel Addons { get; }
    public Pages.DownloadMenuViewModel Downloads { get; }
    public StarViewModel Star { get; }
    public DeveloperBarViewModel PageFacts { get; }
    public TestBarViewModel Tests { get; }
    public BookmarkBarViewModel BookmarkBar { get; }
    public SidePanelViewModel Side { get; }

    /// <summary>Set before the window is shown, and never null afterwards.</summary>
    [ObservableProperty] public partial TabViewModel ActiveTab { get; private set; } = null!;

    /// <summary>Full screen chosen by the user rather than by a page.</summary>
    [ObservableProperty] public partial bool IsFullScreen { get; set; }

    /// <summary>Shows only the page and its title.</summary>
    [ObservableProperty] public partial bool IsFocusMode { get; set; }

    public bool ShowDeveloperBar => Context.Settings.Get(BrowserSettings.ShowDeveloperBar);
    public bool ShowStatusBar => Context.Settings.Get(BrowserSettings.ShowStatusBar);
    public string EngineDescription => $"eWeb v{typeof(BrowserWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.9.1"}";
    public bool CanReopen => !IsPrivate && Context.RecentlyClosed.Items.Count > 0;

    [ObservableProperty] public partial string MemoryStatus { get; private set; } = "";

    private DateTime _memoryMessageUntil;

    public async Task RefreshMemoryAsync()
    {
        if (!ShowStatusBar || DateTime.UtcNow < _memoryMessageUntil) return;
        try
        {
            var reading = await Context.Resources.MeasureAsync();
            if (DateTime.UtcNow >= _memoryMessageUntil) MemoryStatus = $"· {FormatMegabytes(reading.Memory)}";
        }
        catch { }
    }

    [RelayCommand]
    public async Task CleanMemoryAsync()
    {
        var slept = 0;
        var tasks = new List<Task<bool>>();
        foreach (var window in Shell.Windows.Where(w => w.Context == Context).ToList())
        {
            foreach (var tab in window.AllTabs.ToList())
            {
                if (tab == window.ActiveTab || tab.IsShown || tab.IsAsleep || !window.CanRest(tab)) continue;
                tasks.Add(SleepTabAsync(tab));
            }
        }
        if (tasks.Count > 0) slept = (await Task.WhenAll(tasks)).Count(ok => ok);
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        try
        {
            var reading = await Context.Resources.MeasureAsync();
            var ram = FormatMegabytes(reading.Memory);
            _memoryMessageUntil = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            MemoryStatus = slept > 0
                ? $"· Slept {slept} {(slept == 1 ? "tab" : "tabs")} · {ram}"
                : $"· RAM clean · {ram}";
        }
        catch
        {
            _memoryMessageUntil = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            MemoryStatus = slept > 0 ? $"· Slept {slept} {(slept == 1 ? "tab" : "tabs")}" : "· RAM clean";
        }

        static async Task<bool> SleepTabAsync(TabViewModel tab)
        {
            await tab.SleepAsync();
            return tab.IsAsleep;
        }
    }

    private static string FormatMegabytes(long bytes) => $"{Math.Max(1, bytes / (1024 * 1024))} MB";

    /// <summary>Where the window is, filled in by the view for session saving.</summary>
    public Func<SavedWindow, SavedWindow>? AddPlacement { get; set; }

    public event EventHandler? AddressBarFocusRequested;
    public event EventHandler? PageFocusRequested;
    public event EventHandler<AddonPageRequest>? AddonPageRequested;
    public event EventHandler<NewPageRequest>? PopupPageRequested;

    // ---- Opening ----

    public void Restore(SavedWindow state)
    {
        _workspaceId = Context.Workspaces.Get(state.WorkspaceId).Id;
        var set = TabSet.Load(Context, IsPrivate, state);
        foreach (var tab in set.Tabs) Attach(tab);
        // A workspace is never in two places, so one that another window has by now stays there.
        foreach (var other in IsPrivate ? [] : state.Parked.Where(p => Context.Workspaces.All.Any(w => w.Id == p.WorkspaceId) && !Holds(p.WorkspaceId) && !OtherWindows().Any(w => w.Holds(p.WorkspaceId))))
        {
            Context.Workspaces.Take(other.WorkspaceId);
            Park(TabSet.Load(Context, isPrivate: false, other));
        }
        if (!IsPrivate) Context.Workspaces.Take(_workspaceId);
        Show(set);
        OnPropertyChanged(nameof(Workspace));
        Side.FollowWorkspace();
        BookmarkBar.FollowWorkspace();
        AllTabsChanged?.Invoke(this, EventArgs.Empty);
    }

    public TabViewModel NewTab(Uri? address = null, bool activate = true, int? index = null)
    {
        var afterCurrent = _tabs.Count > 0 && Context.Settings.Get(BrowserSettings.NewTabPosition) == NewTabPosition.AfterCurrent;
        var tab = new TabViewModel(Context, IsPrivate, new TabState((address ?? TabViewModel.NewTabAddress).AbsoluteUri, ""));
        Insert(tab, index ?? (afterCurrent ? _tabs.IndexOf(ActiveTab) + 1 : _tabs.Count));
        if (activate || ActiveTab is null)
        {
            Activate(tab);
            if (address is null) FocusAddressBar();
        }
        return tab;
    }

    /// <summary>Opens a link of a page, next to that page and in its group.</summary>
    public TabViewModel OpenLink(TabViewModel opener, Uri address, bool activate)
    {
        var tab = new TabViewModel(Context, IsPrivate, new TabState(address.AbsoluteUri, "")) { Group = opener.Group, ParentId = opener.IsPinned ? null : opener.Id };
        Insert(tab, _tabs.IndexOf(opener) + 1);
        if (activate) Activate(tab);
        return tab;
    }

    /// <summary>Opens the HTML of the active page in a tab of its own.</summary>
    public async Task ShowSourceAsync()
    {
        if (ActiveTab is not { Content: TabContent.Page, View: { } view } tab) return;
        var (address, source) = (tab.Address, await view.GetSourceAsync());
        if (source is null) { tab.Notice = "The engine no longer has the source of this page. Reload it and try again."; return; }
        OpenInternal("source");
        (ActiveTab.Element as Pages.SourceViewModel)?.Show(address, source);
    }

    public void OpenInternal(string name)
    {
        var address = InternalPages.Address(name);
        var host = address.Host;
        if (_tabs.FirstOrDefault(t => InternalPages.IsInternal(t.Address) && t.Address.Host == host) is { } open)
        {
            if (open.Address != address) open.Open(address);
            Activate(open);
        }
        else if (ActiveTab.Address == TabViewModel.NewTabAddress) ActiveTab.Open(address);
        else NewTab(address);
    }

    public void OpenSettings(SettingDefinition setting)
    {
        OpenInternal("settings");
        (ActiveTab.Element as Pages.SettingsViewModel)?.Reveal(setting);
    }

    /// <summary>Shows the text of a page in a tab of its own.</summary>
    public void OpenReader(Uri page, Article article)
    {
        var tab = new TabViewModel(Context, IsPrivate, new TabState(Pages.ReaderViewModel.AddressOf(page).AbsoluteUri, article.Title)) { Article = article };
        Insert(tab, _tabs.IndexOf(ActiveTab) + 1);
        Activate(tab);
    }

    /// <summary>Reads the text of the active page and shows only that.</summary>
    public async Task ReadAsync()
    {
        var tab = ActiveTab;
        var address = tab.Address;
        if (tab.View is not { } view) return;
        if (await view.GetArticleAsync() is { } article && tab.Address == address) OpenReader(address, article);
        else tab.Notice = "This page has no article that could be shown on its own.";
    }

    /// <summary>Adds the active page to the reading list, with its text if the settings say so.</summary>
    public async Task ReadLaterAsync()
    {
        var (tab, address, title) = (ActiveTab, ActiveTab.Address, ActiveTab.Title);
        if (address.Scheme is not ("http" or "https")) return;
        var article = tab.View is { } view && Context.Settings.Get(BrowserSettings.SaveArticles) ? await view.GetArticleAsync() : null;
        if (tab.Address != address) return;
        await Context.ReadingList.AddAsync(address, title, article);
        await tab.KeepIconAsync();
        tab.Notice = article is null ? "Added to the reading list." : "Added to the reading list. Its text can be read without a connection.";
    }

    public async Task DownloadAsync(Uri address)
    {
        var tab = ActiveTab;
        try { await Context.Downloads.DownloadAsync(address, tab.Address, IsPrivate); }
        catch (DownloadException ex) { tab.Notice = ex.Message; }
    }

    public void EditBookmark(Bookmark bookmark)
    {
        OpenInternal("bookmarks");
        (ActiveTab.Element as Pages.BookmarksViewModel)?.Edit(bookmark);
    }

    /// <summary>Opens everything directly in a folder.</summary>
    public void OpenAll(Bookmark folder)
    {
        var pages = Context.Bookmarks.GetChildren(folder.Id).Where(b => !b.IsFolder).ToList();
        if (pages.Count > ManyTabs && !Shell.Dialogs.Confirm($"Open {pages.Count} tabs?", "This can take a while and use much memory.", "Open them")) return;
        foreach (var page in pages) NewTab(new Uri(page.Address), activate: page == pages[0], _tabs.Count);
    }

    public void ToggleBookmarkBar() => Context.Settings.Set(BrowserSettings.BookmarkBar, BookmarkBar.IsShown ? BookmarkBarMode.Never : BookmarkBarMode.Always);

    /// <summary>Saves a picture of the page into the folder for downloads.</summary>
    public Task TakePictureAsync(bool wholePage) => SavePageAsync(".png", async (view, path) =>
    {
        var picture = await view.TakePictureAsync(wholePage);
        await File.WriteAllBytesAsync(path, picture.Png);
        return picture.IsCut ? "Saved the beginning of the page, which is too long for one picture: " : "Picture saved: ";
    });

    public Task SavePdfAsync() => SavePageAsync(".pdf", async (view, path) =>
    {
        await view.SavePdfAsync(path);
        return "PDF saved: ";
    });

    private async Task SavePageAsync(string extension, Func<IBrowserView, string, Task<string>> save)
    {
        var tab = ActiveTab;
        if (tab.View is not { } view) return;
        try
        {
            var folder = Context.Settings.Get(BrowserSettings.DownloadFolder) is { Length: > 0 } own ? own : ShellFiles.DownloadFolder;
            Directory.CreateDirectory(folder);
            var path = GetFreePath(folder, tab.Title.Length > 0 ? tab.Title : tab.Address.Host, extension);
            tab.Notice = await save(view, path) + path;
        }
        catch (Exception ex) when (ex is PageActionException or IOException or UnauthorizedAccessException) { tab.Notice = ex.Message; }
    }

    internal static string GetFreePath(string folder, string title, string extension)
    {
        var name = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        name = name.Length == 0 ? "Page" : name.Length > 80 ? name[..80].TrimEnd() : name;
        return Enumerable.Range(1, 10_000).Select(n => Path.Combine(folder, n == 1 ? name + extension : $"{name} ({n}){extension}")).First(p => !File.Exists(p));
    }

    /// <summary>Shows the popup or the options of an add-on in a small window.</summary>
    public void ShowAddonPage(InstalledAddon addon, bool isOptions)
    {
        if ((isOptions ? addon.Options : addon.Popup) is { } address) AddonPageRequested?.Invoke(this, new(address, addon.Manifest.Name, isOptions));
    }

    /// <summary>Shows a page that another page opened, next to its opener — or in its own dialog window for sized OAuth popups.</summary>
    internal void AddOpenedPage(TabViewModel opener, NewPageRequest request)
    {
        if (request.IsDialog && PopupPageRequested is not null)
        {
            PopupPageRequested.Invoke(this, request);
            return;
        }
        var tab = new TabViewModel(Context, request.Page, request.Address) { Group = opener.Group, ParentId = opener.IsPinned ? null : opener.Id };
        Insert(tab, _tabs.IndexOf(opener) + 1);
        if (!request.InBackground) Activate(tab);
    }

    public void GoHome()
    {
        var home = AddressParser.Parse(Context.Settings.Get(BrowserSettings.HomePage)) ?? TabViewModel.NewTabAddress;
        ActiveTab.Open(home);
    }

    // ---- Selecting ----

    public void Activate(TabViewModel tab)
    {
        if (_parked.Values.FirstOrDefault(s => s.Tabs.Contains(tab)) is { } set)
        {
            set.Active = tab;
            Switch(set.WorkspaceId);
            return;
        }
        if (!_tabs.Contains(tab)) return;
        var previous = ActiveTab;
        if (previous is not null)
        {
            previous.IsActive = false;
            foreach (var shown in AllTabs.Where(t => t.IsShown)) shown.LastActive = DateTimeOffset.UtcNow;
        }
        tab.IsActive = true;
        tab.LastActive = DateTimeOffset.UtcNow;
        ActiveTab = tab;
        ShowPanes();
        ShowStrip();
        tab.EnsureLoaded();
        Omnibox.ShowAddress();
        Find.OnTabChanged(previous);
        Fill.OnTabChanged(tab);
        Sniffer.Follow();
        PageFacts.Follow();
        Tests.Follow();
        Side.Follow();
        Star.Follow();
        BookmarkBar.Follow();
        NotifyCommands();
        PageFocusRequested?.Invoke(this, EventArgs.Empty);
        Shell.RequestSessionSave(Context);
    }

    /// <param name="index">Counted among the tabs that the strip shows.</param>
    public void SelectTab(int index)
    {
        if (_strip.OfType<TabViewModel>().ElementAtOrDefault(index) is { } tab) Activate(tab);
    }

    public void SelectLastTab() => Activate(_strip.OfType<TabViewModel>().Last());

    /// <summary>Goes through all tabs except those of collapsed groups.</summary>
    public void CycleTabs(int step)
    {
        var open = _tabs.Where(t => t == ActiveTab || t.Group is not { IsCollapsed: true }).ToList();
        Activate(open[(open.IndexOf(ActiveTab) + step + open.Count) % open.Count]);
    }

    public void FocusAddressBar() => AddressBarFocusRequested?.Invoke(this, EventArgs.Empty);
    public void FocusPage() => PageFocusRequested?.Invoke(this, EventArgs.Empty);
    public void SearchTabs() => Palette.Open("@tabs ");

    // ---- Closing ----

    public void CloseTab(TabViewModel tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0 || _closing) return;

        if (!IsPrivate) Context.RecentlyClosed.Add(new ClosedItem(tab.ToState(), index));
        Remove(tab);
        tab.Dispose();
    }

    /// <summary>Closes a tab that never showed anything, so it is not worth remembering.</summary>
    internal void Discard(TabViewModel tab)
    {
        if (!_tabs.Contains(tab) || _closing) return;
        Remove(tab);
        tab.Dispose();
    }

    public void CloseOthers(TabViewModel keep) => CloseAll(_tabs.Where(t => t != keep && !t.IsPinned));
    public void CloseLeftOf(TabViewModel tab) => CloseAll(_tabs.Take(_tabs.IndexOf(tab)).Where(t => !t.IsPinned));
    public void CloseRightOf(TabViewModel tab) => CloseAll(_tabs.Skip(_tabs.IndexOf(tab) + 1).Where(t => !t.IsPinned));

    /// <summary>Keeps one tab per address: the active one, otherwise the first.</summary>
    public void CloseDuplicates() => CloseAll(_tabs.GroupBy(t => t.Address)
        .SelectMany(group => group.OrderByDescending(t => t == ActiveTab).ThenByDescending(t => t.IsPinned).Skip(1)));

    public void ReopenClosed(ClosedItem? item = null)
    {
        if (IsPrivate || Context.RecentlyClosed.Take(item) is not { } closed) return;
        if (closed.Window is { } window) Shell.OpenWindow(Context, isPrivate: false, window);
        else
        {
            var tab = new TabViewModel(Context, IsPrivate, closed.Tab with { Id = Guid.NewGuid() }) { Group = _groups.Find(g => g.Id == closed.Tab.GroupId) };
            Insert(tab, Math.Min(closed.Index, _tabs.Count));
            Activate(tab);
        }
        OnPropertyChanged(nameof(CanReopen));
    }

    // ---- Arranging ----

    public void Duplicate(TabViewModel tab)
    {
        var copy = new TabViewModel(Context, IsPrivate, tab.ToState() with { Id = Guid.NewGuid(), IsFolded = false }) { Group = tab.Group };
        Insert(copy, _tabs.IndexOf(tab) + 1);
        Activate(copy);
    }

    public void TogglePin(TabViewModel tab)
    {
        tab.IsPinned = !tab.IsPinned;
        (tab.Group, tab.ParentId) = (null, null);
        LiftChildren(tab);
        // The tab itself is still counted at its old position, so pinned tabs always stay in front.
        Move(tab, _tabs.Count(t => t.IsPinned && t != tab));
    }

    /// <summary>Moves a tab, keeping pinned tabs ahead of the rest.</summary>
    public void Move(TabViewModel tab, int index)
    {
        var pinned = _tabs.Count(t => t.IsPinned && t != tab);
        index = tab.IsPinned ? Math.Clamp(index, 0, pinned) : Math.Clamp(index, pinned, _tabs.Count - 1);
        var current = _tabs.IndexOf(tab);
        if (current < 0) return;
        if (current != index) _tabs.Move(current, index);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Takes a tab out without closing its page, so that another window can adopt it.</summary>
    public void Release(TabViewModel tab)
    {
        TakeFromSplit(tab);
        (tab.Group, tab.ParentId, tab.IsSelected) = (null, null, false);
        if (_tabs.Count == 1 && _parked.Values.All(s => s.Tabs.Count == 0))
        {
            _tabs.Clear();
            ShowStrip();
            AllTabsChanged?.Invoke(this, EventArgs.Empty);
            Detach(tab);
            Shell.Close(this);
        }
        else Remove(tab);
    }

    /// <summary>Adds a tab released by another window of the same profile and privacy mode.</summary>
    public void Adopt(TabViewModel tab, int index)
    {
        if (!CanAdopt(tab)) throw new InvalidOperationException("A tab cannot move between profiles or in and out of private browsing.");
        Insert(tab, index);
        Activate(tab);
    }

    public bool CanAdopt(TabViewModel tab) => tab.Context == Context && tab.IsPrivate == IsPrivate;

    public void UnloadBackgroundTabs()
    {
        foreach (var tab in AllTabs.Where(t => t is { IsShown: false, IsAudible: false, Capturing: CaptureDevices.None })) tab.Unload();
    }

    // ---- Page actions ----

    public void ChangeZoom(int direction)
    {
        var current = ActiveTab.Zoom;
        ActiveTab.Zoom = direction > 0
            ? ZoomSteps.FirstOrDefault(z => z > current + 0.001, ZoomSteps[^1])
            : ZoomSteps.LastOrDefault(z => z < current - 0.001, ZoomSteps[0]);
    }

    public void CopyTitleAndAddress() => Clipboard.SetText($"{ActiveTab.Title}\n{ActiveTab.Address.AbsoluteUri}");

    public void CopyCleanAddress() => Clipboard.SetText(Context.Shield.RemoveTrackingParameters(ActiveTab.Address).AbsoluteUri);

    [RelayCommand(CanExecute = nameof(CanRunCommand))]
    private void Run(string id)
    {
        var command = BrowserCommands.Get(id);
        if (command.CanRun(this)) command.Run(this);
    }

    // A button asks before its style has told it which command it is for.
    private bool CanRunCommand(string? id) => id is not null && ActiveTab is not null && BrowserCommands.Get(id).CanRun(this);

    // ---- Lifetime ----

    public SavedWindow ToState()
    {
        var state = new SavedWindow([.. _tabs.Select(t => t.ToState())], Math.Max(0, _tabs.IndexOf(ActiveTab)))
        {
            WorkspaceId = _workspaceId, Groups = [.. _groups.Select(g => g.ToState())], Splits = [.. _splits.Select(s => s.ToState())],
            Parked = [.. _parked.Values.Where(s => s.Tabs.Count > 0).Select(s => s.ToState())],
        };
        return AddPlacement?.Invoke(state) ?? state;
    }

    public void Dispose()
    {
        _closing = true;
        Sniffer.Close();
        Addons.Dispose();
        Downloads.Dispose();
        Star.Dispose();
        BookmarkBar.Dispose();
        Side.Dispose();
        Fill.OnTabChanged(null);
        Context.Settings.Changed -= OnSettingChanged;
        Context.Workspaces.Changed -= OnWorkspacesChanged;
        Omnibox.Cancel();
        foreach (var tab in AllTabs.ToArray())
        {
            Detach(tab);
            tab.Dispose();
        }
        _tabs.Clear();
        _parked.Clear();
    }

    private void CloseAll(IEnumerable<TabViewModel> tabs)
    {
        foreach (var tab in tabs.ToList()) CloseTab(tab);
    }

    private void Insert(TabViewModel tab, int index)
    {
        Attach(tab);
        var pinned = _tabs.Count(t => t.IsPinned);
        _tabs.Insert(tab.IsPinned ? Math.Clamp(index, 0, pinned) : Math.Clamp(index, pinned, _tabs.Count), tab);
        ApplyRule(tab);
        Arrange();
        AllTabsChanged?.Invoke(this, EventArgs.Empty);
        Shell.RequestSessionSave(Context);
    }

    private void Remove(TabViewModel tab)
    {
        var index = _tabs.IndexOf(tab);
        var wasActive = tab == ActiveTab;
        // The next tab is chosen before removal, so the window never has no active tab.
        if (wasActive && _tabs.Count > 1) Activate(ChooseAfterClosing(tab, index));
        Detach(tab);
        LiftChildren(tab);
        _tabs.Remove(tab);
        TakeFromSplit(tab);
        if (_tabs.Count == 0) NewTab();
        else
        {
            Arrange();
            ShowPanes();
        }
        AllTabsChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(CanReopen));
        NotifyCommands();
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Tabs below one that goes away move up to its place.</summary>
    private void LiftChildren(TabViewModel tab)
    {
        foreach (var child in _tabs.Where(t => t.ParentId == tab.Id)) child.ParentId = tab.ParentId;
    }

    private TabViewModel ChooseAfterClosing(TabViewModel closing, int index) =>
        Context.Settings.Get(BrowserSettings.CloseTabFocus) == CloseTabFocus.LastUsed
            ? _tabs.Where(t => t != closing).MaxBy(t => t.LastActive)!
            : _tabs[index + 1 < _tabs.Count ? index + 1 : index - 1];

    private void Attach(TabViewModel tab)
    {
        tab.Owner = this;
        tab.NavigationChanged += OnNavigationChanged;
        tab.PropertyChanged += OnTabPropertyChanged;
        tab.Loaded += OnTabLoaded;
        tab.PageFocused += OnTabPageFocused;
    }

    private void Detach(TabViewModel tab)
    {
        tab.Loaded -= OnTabLoaded;
        tab.PageFocused -= OnTabPageFocused;
        tab.Owner = null;
        tab.IsActive = false;
        tab.NavigationChanged -= OnNavigationChanged;
        tab.PropertyChanged -= OnTabPropertyChanged;
    }

    private void OnNavigationChanged(object? sender, EventArgs e)
    {
        if (sender == ActiveTab)
        {
            Omnibox.OnAddressChanged();
            Find.OnPageChanged();
            Sniffer.Follow();
            PageFacts.Follow();
            Side.Follow();
            Star.Follow();
            BookmarkBar.Follow();
            NotifyCommands();
        }
    }

    private async void OnTabLoaded(object? sender, EventArgs e)
    {
        // Most pages still draw for a moment after they count as loaded.
        await Task.Delay(700);
        if (Context.Settings.Get(BrowserSettings.TabPreviews)) await ((TabViewModel)sender!).CaptureAsync();
    }

    private void OnTabPageFocused(object? sender, EventArgs e)
    {
        // A click into another panel of the split view makes it the active one.
        if (sender is TabViewModel { IsShown: true } tab && tab != ActiveTab) Activate(tab);
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.Address) or nameof(TabViewModel.Title) or nameof(TabViewModel.IsMuted) or nameof(TabViewModel.Zoom) or nameof(TabViewModel.IsPinned))
            Shell.RequestSessionSave(Context);
        if (sender == ActiveTab && e.PropertyName == nameof(TabViewModel.TestScale)) Tests.ShowNotes();
        if (e.PropertyName == nameof(TabViewModel.Address)) ApplyRule((TabViewModel)sender!);
        if (sender == ActiveTab && e.PropertyName is nameof(TabViewModel.IsLoading) or nameof(TabViewModel.Content)) NotifyCommands();
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.ShowDeveloperBar) { OnPropertyChanged(nameof(ShowDeveloperBar)); PageFacts.Follow(); }
        else if (setting == BrowserSettings.ShowStatusBar) OnPropertyChanged(nameof(ShowStatusBar));
        else if (setting == BrowserSettings.ShowFullAddress) Omnibox.ShowAddress();
        else if (setting == BrowserSettings.TabPosition || setting == BrowserSettings.NestTabs) { Arrange(); OnPropertyChanged(nameof(HasSideTabs)); }
    }

    private void NotifyCommands() => RunCommand.NotifyCanExecuteChanged();
}

public sealed record AddonPageRequest(Uri Address, string Name, bool IsOptions);
