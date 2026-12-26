using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>An action that shortcuts, menus, toolbar buttons and the command palette all share.</summary>
public sealed record BrowserCommand(string Id, string Title, string Glyph, Action<BrowserWindowViewModel> Run)
{
    /// <summary>Default key combinations. <see cref="KeyMap"/> knows the ones in use.</summary>
    public IReadOnlyList<Shortcut> Shortcuts { get; init; } = [];

    public Func<BrowserWindowViewModel, bool> CanRun { get; init; } = _ => true;

    /// <summary>False for numbered variants that would only clutter the command palette.</summary>
    public bool IsListed { get; init; } = true;
}

public static class BrowserCommands
{
    public static IReadOnlyList<BrowserCommand> All { get; } =
    [
        Create("tab.new", "New tab", "\uE710", w => w.NewTab(), "Ctrl+T"),
        Create("tab.close", "Close tab", "\uE711", w => w.CloseTab(w.ActiveTab), "Ctrl+W", "Ctrl+F4"),
        Create("tab.reopen", "Reopen closed tab", "\uE7A7", w => w.ReopenClosed(), "Ctrl+Shift+T") with { CanRun = w => w.CanReopen },
        Create("tab.duplicate", "Duplicate tab", "\uE8C8", w => w.Duplicate(w.ActiveTab)),
        Create("tab.pin", "Pin or unpin tab", "\uE718", w => w.TogglePin(w.ActiveTab)),
        Create("tab.mute", "Mute or unmute tab", "\uE74F", w => w.ActiveTab.IsMuted = !w.ActiveTab.IsMuted),
        Create("tab.detach", "Move tab to a new window", "\uE8A7", w => w.Shell.MoveToNewWindow(w.ActiveTab)) with { CanRun = w => w.Tabs.Count > 1 },
        Create("tab.closeOthers", "Close other tabs", "\uE711", w => w.CloseOthers(w.ActiveTab)) with { CanRun = w => w.Tabs.Count > 1 },
        Create("tab.closeDuplicates", "Close duplicate tabs", "\uE711", w => w.CloseDuplicates()),
        Create("tab.unload", "Unload background tabs", "\uE708", w => w.UnloadBackgroundTabs()),
        Create("tab.next", "Next tab", "\uE72A", w => w.CycleTabs(1), "Ctrl+Tab", "Ctrl+PageDown"),
        Create("tab.previous", "Previous tab", "\uE72B", w => w.CycleTabs(-1), "Ctrl+Shift+Tab", "Ctrl+PageUp"),
        .. Enumerable.Range(1, 8).Select(n => Create($"tab.select{n}", $"Go to tab {n}", "\uE8A9", w => w.SelectTab(n - 1), $"Ctrl+{n}") with { IsListed = false }),
        Create("tab.selectLast", "Go to the last tab", "\uE8A9", w => w.SelectLastTab(), "Ctrl+9"),
        Create("tab.group", "Put the tab into a new group", "\uE8B7", w => w.RenameGroup(w.Group(w.GetTargets(w.ActiveTab)))),
        Create("tab.groupBySite", "Group tabs by site", "\uE8B7", w => w.GroupBySite()),
        Create("tab.saveAll", "Save all tabs as a collection", "\uE74E", w => _ = w.SaveCollectionAsync(w.Tabs)) with { CanRun = w => !w.IsPrivate },

        Create("split.add", "Add a panel beside this page", "\uE89F", w => w.AddPane(), "Ctrl+Shift+S") with { CanRun = w => w.Split is not { IsFull: true } },
        Create("split.swap", "Swap with the next panel", "", w => w.Split!.Swap(w.ActiveTab, w.Split.Tabs[(w.Split.Tabs.ToList().IndexOf(w.ActiveTab) + 1) % w.Split.Tabs.Count])) with { CanRun = w => w.Split is not null },
        Create("split.leave", "Take this page out of the split view", "", w => w.LeaveSplit(w.ActiveTab)) with { CanRun = w => w.Split is not null },
        Create("split.end", "End the split view", "", w => w.EndSplit()) with { CanRun = w => w.Split is not null },

        Create("workspace.new", "New workspace", "\uE710", w => _ = Pages.WorkspacesViewModel.CreateAsync(w, [])) with { CanRun = w => !w.IsPrivate },
        Create("workspace.next", "Next workspace", "\uE821", w => w.CycleWorkspaces(1)) with { CanRun = HasWorkspaces },
        Create("workspace.previous", "Previous workspace", "\uE821", w => w.CycleWorkspaces(-1)) with { CanRun = HasWorkspaces },
        .. Enumerable.Range(1, 9).Select(n => Create($"workspace.select{n}", $"Go to workspace {n}", "\uE821", w => w.OpenWorkspace(w.Context.Workspaces.All[n - 1].Id), $"Ctrl+Shift+{n}") with { IsListed = false, CanRun = w => !w.IsPrivate && w.Context.Workspaces.All.Count >= n }),
        Create("tab.search", "Search open tabs", "\uE721", w => w.SearchTabs(), "Ctrl+Shift+A"),

        Create("window.new", "New window", "\uE78B", w => w.Shell.OpenWindow(w.Context, isPrivate: false), "Ctrl+N"),
        Create("window.private", "New private window", "\uE727", w => w.Shell.OpenWindow(w.Context, isPrivate: true), "Ctrl+Shift+N"),
        Create("window.guest", "New guest window", "\uE77B", w => _ = w.Shell.OpenTemporaryAsync("Guest")),
        Create("window.disposable", "New disposable session", "\uE74D", w => _ = w.Shell.OpenTemporaryAsync("Disposable")),
        Create("window.close", "Close window", "\uE8BB", w => w.Shell.Close(w), "Ctrl+Shift+W", "Alt+F4"),
        Create("window.fullscreen", "Full screen", "\uE740", w => w.IsFullScreen = !w.IsFullScreen, "F11"),
        Create("window.focusMode", "Hide everything but the page", "\uE890", w => w.IsFocusMode = !w.IsFocusMode, "Ctrl+Shift+F"),
        Create("app.exit", "Exit eWeb", "\uE7E8", w => _ = w.Shell.ExitAsync()),

        Create("page.back", "Back", "\uE72B", w => w.ActiveTab.GoBack(), "Alt+Left", "BrowserBack") with { CanRun = w => w.ActiveTab.CanGoBack },
        Create("page.forward", "Forward", "\uE72A", w => w.ActiveTab.GoForward(), "Alt+Right", "BrowserForward") with { CanRun = w => w.ActiveTab.CanGoForward },
        Create("page.reload", "Reload", "\uE72C", w => w.ActiveTab.Reload(ignoreCache: false), "F5", "Ctrl+R"),
        Create("page.reloadFresh", "Reload without cache", "\uE895", w => w.ActiveTab.Reload(ignoreCache: true), "Ctrl+F5", "Ctrl+Shift+R"),
        Create("page.stop", "Stop loading", "\uE711", w => w.ActiveTab.View?.StopLoading()) with { CanRun = w => w.ActiveTab.IsLoading },
        Create("page.home", "Home page", "\uE80F", w => w.GoHome(), "Alt+Home"),
        Create("page.find", "Find in page", "\uE721", w => w.Find.Open(), "Ctrl+F") with { CanRun = HasPage },
        Create("page.findNext", "Find next", "\uE70D", w => w.Find.Next(false), "F3", "Ctrl+G") with { CanRun = HasPage, IsListed = false },
        Create("page.findPrevious", "Find previous", "\uE70E", w => w.Find.Next(true), "Shift+F3", "Ctrl+Shift+G") with { CanRun = HasPage, IsListed = false },
        Create("page.zoomIn", "Zoom in", "\uE8A3", w => w.ChangeZoom(1), "Ctrl+Plus", "Ctrl+Shift+Plus") with { CanRun = HasPage },
        Create("page.zoomOut", "Zoom out", "\uE71F", w => w.ChangeZoom(-1), "Ctrl+Minus") with { CanRun = HasPage },
        Create("page.zoomReset", "Reset zoom", "\uE71E", w => w.ActiveTab.Zoom = 1, "Ctrl+0") with { CanRun = HasPage },
        Create("page.print", "Print", "\uE749", w => w.ActiveTab.View?.Print(), "Ctrl+P") with { CanRun = HasPage },
        Create("page.screenshot", "Take a picture of the visible page", "\uE722", w => _ = w.TakePictureAsync(wholePage: false), "Ctrl+Shift+X") with { CanRun = HasPage },
        Create("page.screenshotFull", "Take a picture of the whole page", "\uE7C5", w => _ = w.TakePictureAsync(wholePage: true)) with { CanRun = HasPage },
        Create("page.savePdf", "Save as PDF", "\uEA90", w => _ = w.SavePdfAsync()) with { CanRun = HasPage },
        Create("page.devTools", "Developer tools", "\uEC7A", w => w.ActiveTab.View?.ShowDeveloperTools(), "F12", "Ctrl+Shift+I") with { CanRun = HasPage },
        Create("page.source", "Page source", "\uE943", w => _ = w.ShowSourceAsync(), "Ctrl+U") with { CanRun = HasPage },
        Create("page.test", "Test on other devices and slow networks", "\uE8EA", w => w.Tests.Toggle(), "Ctrl+F12"),
        Create("page.sniffer", "Network sniffer", "\uE968", w => w.Sniffer.Toggle(), "Ctrl+Shift+E"),
        Create("page.toolkit", "Web Dev Toolkit", "\uE943", w => new Controls.DevToolkitWindow(w) { Owner = System.Windows.Application.Current?.MainWindow }.Show()),
        Create("app.audioMixer", "Audio Mixer & Booster", "\uE767", w => new Controls.AudioMixerWindow(w.Context.Settings) { Owner = System.Windows.Application.Current?.MainWindow }.Show()),
        Create("page.share", "Share or show as QR code", "\uE72D", w => w.Share.Open()) with { CanRun = w => ShareViewModel.CanShare(w.ActiveTab) },
        Create("page.translate", "Translate or show the original", "\uF2B7", w => _ = w.TranslateAsync(), "Ctrl+Shift+Y") with { CanRun = HasPage },
        Create("page.dark", "Darken this site or show its own colors", "\uE793", w => _ = w.ToggleDarkAsync()) with { CanRun = w => w.LookHost is not null },
        Create("page.look", "Own CSS rules for this site", "\uE771", w => w.EditLook()) with { CanRun = w => w.LookHost is not null },
        Create("page.pictureInPicture", "Show the video in a small window", "\uE8A0", w => _ = w.TogglePictureInPictureAsync(), "Ctrl+Shift+V") with { CanRun = HasPage },
        Create("page.copyLink", "Copy page title and address", "\uE71B", w => w.CopyTitleAndAddress()) with { CanRun = HasPage },

        Create("page.copyCleanLink", "Copy address without tracking", "\uE71B", w => w.CopyCleanAddress()) with { CanRun = HasPage },

        Create("address.focus", "Focus the address bar", "\uE721", w => w.FocusAddressBar(), "Ctrl+L", "Alt+D", "F6"),
        Create("palette.open", "Command palette", "\uE756", w => w.Palette.Open(), "Ctrl+Shift+P"),
        Create("page.bookmark", "Bookmark this page", "\uE734", w => _ = w.Star.OpenAsync(), "Ctrl+D") with { CanRun = w => StarViewModel.CanBookmark(w.ActiveTab) },
        Create("page.readLater", "Add to the reading list", "\uE736", w => _ = w.ReadLaterAsync(), "Ctrl+Shift+L") with { CanRun = HasPage },
        Create("page.reader", "Reader mode", "\uE736", w => _ = w.ReadAsync(), "F9") with { CanRun = HasPage },
        Create("app.history", "History", "\uE81C", w => w.OpenInternal("history"), "Ctrl+H"),
        Create("app.bookmarks", "Bookmarks", "\uE734", w => w.OpenInternal("bookmarks"), "Ctrl+Shift+O"),
        Create("app.bookmarkBar", "Show or hide the bookmarks bar", "\uE8A4", w => w.ToggleBookmarkBar(), "Ctrl+Shift+B"),
        Create("app.downloads", "Downloads", "\uE896", w => w.OpenInternal("downloads"), "Ctrl+J"),
        Create("app.readingList", "Reading list", "\uE736", w => w.OpenInternal("reading")),
        Create("app.clearData", "Clear browsing data", "\uE74D", w => w.OpenInternal("cleardata"), "Ctrl+Shift+Delete"),
        Create("window.sidebar", "Show or hide the side panel", "\uE90C", w => w.Side.Toggle(), "Ctrl+B"),
        Create("app.settings", "Settings", "\uE713", w => w.OpenInternal("settings"), "Ctrl+Comma"),
        Create("app.privacy", "Privacy dashboard", "\uEA18", w => w.OpenInternal("privacy")),
        Create("app.shield", "Filter lists and Shield rules", "\uEA18", w => w.OpenInternal("shield")),
        Create("app.passwords", "Passwords, addresses and cards", "\uE8D7", w => w.OpenInternal("passwords")),
        Create("app.lockVault", "Lock eWeb Vault", "\uE72E", w => { w.Context.Vault.Lock(); w.Context.Identification.Forget(); }) with { CanRun = w => w.Context.Vault is { HasMasterPassword: true, IsLocked: false } },
        Create("app.cookies", "Cookies and site data", "\uE8F1", w => w.OpenInternal("cookies")),
        Create("app.storage", "Website storage", "\uEDA2", w => w.OpenInternal("storage")),
        Create("app.permissions", "Website permissions", "\uE72E", w => w.OpenInternal("permissions")),
        Create("app.tabs", "Tabs, collections and rules", "\uE8A9", w => w.OpenInternal("tabs")),
        Create("app.workspaces", "Manage workspaces", "\uE821", w => w.OpenInternal("workspaces")) with { CanRun = w => !w.IsPrivate },
        Create("app.themes", "Themes", "\uE790", w => w.OpenInternal("themes")),
        Create("app.layout", "Layout of the window", "\uE8A1", w => w.OpenInternal("layout")),
        Create("app.looks", "Look of websites", "\uE771", w => w.OpenInternal("looks")),
        Create("app.shortcuts", "Keyboard shortcuts and mouse gestures", "\uE92E", w => w.OpenInternal("shortcuts")),
        Create("app.addons", "Add-ons", "\uEA86", w => w.OpenInternal("extensions")),
        Create("app.performance", "Performance and task manager", "\uE9D9", w => w.OpenInternal("performance"), "Shift+Esc"),
        Create("app.network", "Network settings and connection test", "\uE968", w => w.OpenInternal("network")),
        Create("app.backup", "Backups", "\uE8F7", w => w.OpenInternal("backup")),
        Create("app.import", "Import from another browser", "\uE8B5", w => w.OpenInternal("import")),
        Create("app.flags", "Experiments", "\uE9CA", w => w.OpenInternal("flags")),
        Create("app.restart", "Restart eWeb", "\uE777", w => _ = w.Shell.RestartAsync()),
        Create("app.about", "About eWeb", "\uE946", w => w.OpenInternal("about")),
    ];

    private static readonly Dictionary<string, BrowserCommand> ById = All.ToDictionary(c => c.Id);

    public static BrowserCommand Get(string id) => ById[id];

    public static bool Contains(string id) => ById.ContainsKey(id);

    private static bool HasWorkspaces(BrowserWindowViewModel window) => !window.IsPrivate && window.Context.Workspaces.All.Count > 1;

    private static bool HasPage(BrowserWindowViewModel window) => window.ActiveTab.Content == TabContent.Page;

    private static BrowserCommand Create(string id, string title, string glyph, Action<BrowserWindowViewModel> run, params string[] shortcuts) =>
        new(id, title, glyph, run) { Shortcuts = [.. shortcuts.Select(Shortcut.Parse)] };
}
