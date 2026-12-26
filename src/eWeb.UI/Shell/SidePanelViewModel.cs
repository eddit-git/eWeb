using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Pages;

namespace eWeb.UI.Shell;

/// <param name="Page">The internal page with everything that does not fit here, or null if there is none.</param>
public sealed record SideSection(string Name, string Title, string Glyph, string? Page);

/// <summary>One line of the side panel.</summary>
public sealed record SideEntry(string Title, string Detail, string Glyph, ImageSource? Picture, int Depth = 0)
{
    public Uri? Address { get; init; }

    /// <summary>Set for folders, which open in place.</summary>
    public long? FolderId { get; init; }

    public Bookmark? Bookmark { get; init; }

    /// <summary>What choosing the line does when it is neither an address nor a folder.</summary>
    public Action? Run { get; init; }
    public double Indent => Depth * 16;
}

/// <summary>The lists beside the page.</summary>
public sealed partial class SidePanelViewModel : ObservableObject, IDisposable
{
    private const int MaxEntries = 300;
    private readonly BrowserWindowViewModel _window;
    private readonly HashSet<long> _openFolders = [Bookmark.BarId, Bookmark.OtherId];
    private int _request;

    public SidePanelViewModel(BrowserWindowViewModel window)
    {
        _window = window;
        Sections = GetSections();
        Section = Sections[0];
        window.Context.Settings.Changed += OnSettingChanged;
        window.Context.Workspaces.Changed += OnChanged;
        window.Context.Permissions.Changed += OnOutsideChange;
        window.Context.Vault.Changed += OnOutsideChange;
        window.AllTabsChanged += OnTabsChanged;
        window.Context.Bookmarks.Changed += OnChanged;
        window.Context.ReadingList.Changed += OnChanged;
        window.Context.History.Changed += OnChanged;
    }

    public static IReadOnlyList<SideSection> AllSections { get; } =
    [
        new("bookmarks", "Bookmarks", "\uE734", "bookmarks"), new("history", "History", "\uE81C", "history"),
        new("downloads", "Downloads", "\uE896", "downloads"), new("reading", "Reading list", "\uE736", "reading"),
        new("workspaces", "Workspaces", "\uE821", "workspaces"), new("tabs", "Open tabs", "\uE8A9", "tabs"), new("notes", "Notes", "\uE70B", null), new("vault", "Passwords of this site", "\uE8D7", "passwords"),
        new("privacy", "Blocked on this page", "\uEA18", "privacy"), new("permissions", "Permissions of this site", "\uE72E", "permissions"), new("tools", "Developer tools", "\uEC7A", null), new("panels", "Web panels", "\uE774", null),
    ];

    /// <summary>The ones the user wants to see.</summary>
    [ObservableProperty] public partial IReadOnlyList<SideSection> Sections { get; private set; }

    public BrowserWindowViewModel Window => _window;

    [ObservableProperty] public partial bool IsOpen { get; private set; }
    [ObservableProperty] public partial SideSection Section { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SideEntry> Entries { get; private set; } = [];
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsList))] public partial DownloadList? Downloads { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsList))] public partial NotesViewModel? Notes { get; private set; }

    /// <summary>The website shown in the panel itself, or null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsList))] public partial IBrowserView? Panel { get; private set; }

    [ObservableProperty] public partial bool HasPanels { get; private set; }
    public bool ShowsList => Downloads is null && Notes is null && Panel is null;

    /// <summary>The list as last asked for, so tests can wait for it.</summary>
    internal Task Loaded { get; private set; } = Task.CompletedTask;

    /// <summary>In device-independent pixels. The window reports it when the user is done dragging.</summary>
    public double Width { get; private set; } = 290;

    public event EventHandler? WidthChanged;

    /// <summary>Each workspace remembers what its side panel showed.</summary>
    public void FollowWorkspace()
    {
        if (_window.IsPrivate) return;
        var workspace = _window.Workspace;
        Width = workspace.SideWidth;
        WidthChanged?.Invoke(this, EventArgs.Empty);
        if (Sections.FirstOrDefault(s => s.Name == workspace.SideSection) is { } section)
        {
            Section = section;
            IsOpen = true;
            Refresh();
        }
        else Hide();
    }

    public void KeepWidth(double width)
    {
        Width = width;
        Remember();
    }

    private void Remember()
    {
        if (_window.IsPrivate) return;
        var workspace = _window.Workspace;
        var changed = workspace with { SideSection = IsOpen ? Section.Name : "", SideWidth = Width };
        if (changed != workspace) _ = _window.Context.Workspaces.UpdateAsync(changed);
    }

    public void Toggle(string? section = null)
    {
        var wanted = Sections.FirstOrDefault(s => s.Name == section);
        if (IsOpen && (wanted is null || wanted == Section)) { Close(); return; }
        if (wanted is not null) Section = wanted;
        IsOpen = true;
        Refresh();
        Remember();
    }

    public void Dispose()
    {
        Hide();
        _window.Context.Bookmarks.Changed -= OnChanged;
        _window.Context.ReadingList.Changed -= OnChanged;
        _window.Context.History.Changed -= OnChanged;
        _window.Context.Settings.Changed -= OnSettingChanged;
        _window.Context.Workspaces.Changed -= OnChanged;
        _window.Context.Permissions.Changed -= OnOutsideChange;
        _window.Context.Vault.Changed -= OnOutsideChange;
        _window.AllTabsChanged -= OnTabsChanged;
    }

    /// <summary>The window shows another tab, or the tab another page.</summary>
    internal void Follow()
    {
        if (IsOpen && Section.Name is "tabs" or "vault" or "privacy" or "permissions" or "tools") Refresh();
    }

    public void Open(SideEntry entry, bool inNewTab)
    {
        if (entry.Run is { } run) run();
        else if (entry.FolderId is { } folder)
        {
            if (!_openFolders.Remove(folder)) _openFolders.Add(folder);
            Refresh();
        }
        else if (entry.Address is { } address)
        {
            if (inNewTab) _window.NewTab(address, activate: false);
            else _window.ActiveTab.Open(address);
        }
    }

    [RelayCommand]
    private void Close()
    {
        Hide();
        Remember();
    }

    private void Hide()
    {
        IsOpen = false;
        CloseParts();
        Entries = [];
    }

    private void CloseParts(string except = "")
    {
        if (except != "downloads") { Downloads?.Dispose(); Downloads = null; }
        if (except != "notes") { Notes?.Dispose(); Notes = null; }
        if (except != "panels") ClosePanel();
        HasPanels = except == "panels";
    }

    [RelayCommand] private void OpenPage() { if (Section.Page is { } page) _window.OpenInternal(page); }

    // ---- Websites in the panel ----

    private void ShowPanel(WebPanel panel)
    {
        ClosePanel();
        try { Panel = _window.Context.Engine.CreateView(new Uri(panel.Address), _window.IsPrivate); }
        catch (InvalidOperationException) { EmptyText = "The browser engine is not running."; return; }
        // A side panel has no room for more pages, so links that want a new one get a tab.
        Panel.NewPageRequested += OnPanelOpensPage;
    }

    private void OnPanelOpensPage(object? sender, NewPageRequest request) => _window.AddOpenedPage(_window.ActiveTab, request);

    [RelayCommand]
    private void ClosePanel()
    {
        if (Panel is not { } panel) return;
        panel.NewPageRequested -= OnPanelOpensPage;
        Panel = null;
        panel.Dispose();
    }

    /// <summary>Keeps the active page as a panel.</summary>
    [RelayCommand]
    private void AddPanel()
    {
        var settings = _window.Context.Settings;
        var panels = WebPanels.Get(settings);
        var tab = _window.ActiveTab;
        if (tab.Address.Scheme is not ("http" or "https")) { EmptyText = "Open a website first. It is then added here."; return; }
        if (panels.Any(p => p.Address == tab.Address.AbsoluteUri)) return;
        if (panels.Count >= WebPanels.Most) { EmptyText = $"There is room for {WebPanels.Most} websites. Remove one first."; return; }
        WebPanels.Set(settings, [.. panels, new WebPanel(tab.Title.Length > 0 ? tab.Title : tab.Address.Host, tab.Address.AbsoluteUri)]);
    }

    internal void RemovePanel(Uri address) => WebPanels.Set(_window.Context.Settings, WebPanels.Get(_window.Context.Settings).Where(p => p.Address != address.AbsoluteUri));

    // ---- Following changes ----

    private IReadOnlyList<SideSection> GetSections()
    {
        var names = _window.Context.Settings.Get(BrowserSettings.SideSections).Split(',');
        IReadOnlyList<SideSection> shown = [.. names.Select(n => AllSections.FirstOrDefault(s => s.Name == n)).OfType<SideSection>().Where(s => !_window.IsPrivate || s.Name != "workspaces")];
        return shown.Count > 0 ? shown : [AllSections[0]];
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.WebPanels) Refresh();
        if (setting != BrowserSettings.SideSections) return;
        var sections = GetSections();
        // A list box forgets its selection when the lists change, so the new one is set first.
        var section = sections.Contains(Section) ? Section : sections[0];
        Sections = sections;
        Section = section;
    }

    private void OnTabsChanged(object? sender, EventArgs e) => Follow();

    // The vault and the permissions may change on another thread.
    private void OnOutsideChange(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(Follow);
        else Follow();
    }

    partial void OnSectionChanged(SideSection value)
    {
        // The list box reports no selection for a moment while its lists change.
        if (value is null) return;
        if (Query.Length > 0) Query = "";
        else Refresh();
        if (IsOpen) Remember();
    }

    partial void OnQueryChanged(string value) => Refresh();

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (IsOpen) Loaded = LoadAsync(++_request);
    }

    private async Task LoadAsync(int request)
    {
        var context = _window.Context;
        var query = Query.Trim();
        CloseParts(Section.Name);
        if (Section.Name == "notes")
        {
            (Entries, EmptyText) = ([], "");
            Notes ??= new NotesViewModel(context.Notes, _window.Shell.Dialogs);
            return;
        }
        if (Section.Name == "downloads")
        {
            Entries = [];
            Downloads ??= CreateDownloads();
            EmptyText = Downloads.IsEmpty ? "Nothing has been downloaded yet." : "";
            return;
        }
        IReadOnlyList<SideEntry> entries = Section.Name switch
        {
            "history" => [.. (await context.History.GetVisitsAsync(new HistoryQuery(query, Limit: MaxEntries))).DistinctBy(v => v.Address).Select(v =>
                new SideEntry(v.Title.Length > 0 ? v.Title : v.Host, FormatTime(v.Time), "\uE774", Pictures.OfSite(context, v.Host)) { Address = new Uri(v.Address) })],
            "reading" => [.. context.ReadingList.Items.Where(i => query.Length > 0 ? ReadingListViewModel.Matches(i, query) : i.ReadAt is null).Select(i =>
                new SideEntry(i.Title, i.Minutes > 0 ? $"{i.Minutes} min" : i.Host, "\uE736", Pictures.OfSite(context, i.Host)) { Address = new Uri(i.Address) })],
            "bookmarks" => GetBookmarks(context, query),
            _ => [.. GetLines().Where(e => query.Length == 0 || e.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) || e.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase))],
        };
        if (request != _request || !IsOpen) return;
        Entries = entries;
        EmptyText = entries.Count > 0 ? "" : query.Length > 0 ? "Nothing matches." : Section.Name switch
        {
            "history" => "No visited pages.", "reading" => "Nothing is waiting to be read.", "privacy" => "Nothing was blocked on this page.", "panels" => "Open a website and add it here. It then opens beside your tabs.",
            "vault" => context.Vault.IsLocked ? "eWeb Vault is locked." : "No password is saved for this site.", "permissions" => "Only websites have permissions.", _ => "",
        };
    }

    private IEnumerable<SideEntry> GetLines()
    {
        var context = _window.Context;
        var tab = _window.ActiveTab;
        switch (Section.Name)
        {
            case "workspaces":
                return context.Workspaces.All.Select(w => new SideEntry(w.Name, w.Id == _window.Workspace.Id ? "Open" : _window.CountTabs(w.Id) is > 0 and var count ? $"{count}" : "", w.Glyph, null) { Run = () => _window.OpenWorkspace(w.Id) });
            case "tabs":
                return _window.Tabs.Select(t => new SideEntry(t.Title, t == tab ? "Active" : t.Group?.Name ?? "", t.Glyph, t.Favicon, Math.Min(t.Depth, 6)) { Run = () => _window.Activate(t) });
            case "vault":
                return context.Vault.IsLocked || SiteOrigin.Of(tab.Address) is not { } own ? [] :
                    context.Vault.Credentials.Where(c => c.Origin == own).Select(c => new SideEntry(c.UserName.Length > 0 ? c.UserName : "(no user name)", "", "\uE77B", null) { Run = () => _window.OpenInternal("passwords") });
            case "privacy":
                return (tab.View?.Blocked ?? []).GroupBy(b => b.Address.Host).OrderByDescending(g => g.Count()).Select(g => new SideEntry(g.Key, $"{g.Count()}", "\uE8F8", null) { Run = () => _window.OpenInternal("privacy") });
            case "permissions":
                return tab.Content != TabContent.Page || SiteOrigin.Of(tab.Address) is not { } origin ? [] :
                    PermissionInfo.All.Select(p => new SideEntry(p.Title, PermissionRow.Describe(context.Permissions.GetOwn(p.Kind, origin, _window.IsPrivate) ?? context.Permissions.GetDefault(p.Kind)), p.Glyph, null) { Run = () => _window.OpenInternal("permissions") });
            case "tools":
                return new[] { "page.devTools", "page.sniffer", "page.toolkit", "app.audioMixer", "page.reloadFresh", "page.screenshot", "page.screenshotFull", "page.savePdf", "app.cookies", "app.storage" }.Select(BrowserCommands.Get).Where(c => c.CanRun(_window))
                    .Select(c => new SideEntry(c.Title, _window.Context.Keys.GetText(c.Id), c.Glyph, null) { Run = () => c.Run(_window) });
            default:
                return WebPanels.Get(context.Settings).Select(p => new SideEntry(p.Name, "", "\uE774", Pictures.OfSite(context, new Uri(p.Address).Host)) { Address = new Uri(p.Address), Run = () => ShowPanel(p) });
        }
    }

    private DownloadList CreateDownloads()
    {
        var list = new DownloadList(_window.Context, _window.Shell.Dialogs, _window.IsPrivate);
        foreach (var row in list.Rows) _ = row.CheckFileAsync();
        return list;
    }

    private List<SideEntry> GetBookmarks(ProfileContext context, string query)
    {
        var entries = new List<SideEntry>();
        if (query.Length > 0)
        {
            entries.AddRange(context.Bookmarks.Search(query).Where(b => !b.IsFolder).Take(MaxEntries).Select(b => Create(b, 0)));
            return entries;
        }
        foreach (var root in context.Bookmarks.All.Where(b => b.IsFixed)) Add(root, 0);
        return entries;

        void Add(Bookmark bookmark, int depth)
        {
            entries.Add(Create(bookmark, depth));
            if (!bookmark.IsFolder || !_openFolders.Contains(bookmark.Id)) return;
            foreach (var child in context.Bookmarks.GetChildren(bookmark.Id)) Add(child, depth + 1);
        }

        SideEntry Create(Bookmark bookmark, int depth)
        {
            var entry = BookmarkEntry.From(context, bookmark);
            return new(bookmark.Title, "", bookmark.IsFolder ? _openFolders.Contains(bookmark.Id) ? "\uE838" : "\uE8B7" : entry.Glyph, entry.Picture, depth)
            {
                Bookmark = bookmark, FolderId = bookmark.IsFolder ? bookmark.Id : null, Address = bookmark.IsFolder ? null : new Uri(bookmark.Address),
            };
        }
    }

    private static string FormatTime(DateTimeOffset time)
    {
        var local = time.LocalDateTime;
        return local.Date == DateTime.Now.Date ? local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : local.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
    }
}
