using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Builds every context menu from shared commands.</summary>
internal static class Menus
{
    private const int MaxSelectionShown = 28;

    /// <summary>English names for engine commands, which otherwise arrive in the language of Windows.</summary>
    private static readonly Dictionary<string, string> EngineLabels = new()
    {
        ["back"] = "Back", ["forward"] = "Forward", ["reload"] = "Reload", ["print"] = "Print",
        ["cut"] = "Cut", ["copy"] = "Copy", ["paste"] = "Paste", ["pasteAndMatchStyle"] = "Paste as plain text", ["selectAll"] = "Select all",
        ["undo"] = "Undo", ["redo"] = "Redo", ["copyLinkLocation"] = "Copy link address", ["copyImage"] = "Copy image", ["copyImageLocation"] = "Copy image address",
        ["copyLinkToHighlight"] = "Copy link to highlight", ["inspectElement"] = "Inspect", ["viewSource"] = "View page source", ["emoji"] = "Emoji",
        ["copyVideoFrame"] = "Copy video frame", ["pictureInPicture"] = "Picture in picture", ["loop"] = "Loop", ["showAllControls"] = "Show controls",
        ["spellCheck"] = "Spell check", ["writingDirection"] = "Writing direction", ["copyVideoLocation"] = "Copy video address", ["copyAudioLocation"] = "Copy audio address",
    };

    /// <summary>Icons for engine commands so the page context menu matches eWeb's own items.</summary>
    private static readonly Dictionary<string, string> EngineIcons = new()
    {
        ["back"] = "\uE72B", ["forward"] = "\uE72A", ["reload"] = "\uE72C",
        ["cut"] = "\uE8C6", ["copy"] = "\uE8C8", ["paste"] = "\uE77F", ["pasteAndMatchStyle"] = "\uE77F", ["selectAll"] = "\uE8B3",
        ["undo"] = "\uE7A7", ["redo"] = "\uE7A6", ["copyLinkLocation"] = "\uE71B", ["copyImage"] = "\uEB9F", ["copyImageLocation"] = "\uE71B",
        ["inspectElement"] = "\uE943", ["viewSource"] = "\uE943", ["pictureInPicture"] = "\uE8A7",
    };

    /// <summary>Engine commands that have the same shortcut in eWeb. The engine's own texts are in the language of Windows.</summary>
    private static readonly Dictionary<string, string> EngineShortcuts = new() { ["back"] = "page.back", ["forward"] = "page.forward", ["reload"] = "page.reload" };

    /// <summary>Engine commands that eWeb replaces, or that only make sense in Microsoft Edge.</summary>
    private static readonly HashSet<string> HiddenEngineCommands =
        ["openLinkInNewWindow", "openLinkInNewTab", "webCapture", "share", "saveAs", "saveLinkAs", "saveImageAs", "saveMediaAs", "saveFrameAs", "openInNewWindow", "other", "print", "magnifyImage", "createQrCode"];

    public static ContextMenu ForTab(BrowserWindowViewModel window, TabViewModel tab)
    {
        var index = window.Tabs.IndexOf(tab);
        var targets = window.GetTargets(tab);
        var several = targets.Count > 1 ? $" {targets.Count} tabs" : "";
        var menu = new ContextMenu();
        Add(menu, "New tab to the right", "\uE710", () => window.NewTab(index: index + 1));
        Add(menu, "Reload" + several, "\uE72C", () => ForEach(t => t.Reload(ignoreCache: false)));
        Add(menu, "Duplicate" + several, "\uE8C8", () => ForEach(window.Duplicate));
        Add(menu, (tab.IsPinned ? "Unpin" : "Pin") + several, "\uE718", () => { var pin = !tab.IsPinned; ForEach(t => { if (t.IsPinned != pin) window.TogglePin(t); }); });
        Add(menu, (tab.IsMuted ? "Unmute" : "Mute") + several, "\uE74F", () => { var mute = !tab.IsMuted; ForEach(t => t.IsMuted = mute); });
        menu.Items.Add(new Separator());

        AddGroupItems(menu, window, tab, targets);
        AddSplitItems(menu, window, tab, targets);
        if (!window.IsPrivate)
        {
            var workspaces = new MenuItem { Header = "Move to workspace", Icon = CreateIcon("\uE821") };
            foreach (var workspace in window.Context.Workspaces.All.Where(w => w.Id != window.Workspace.Id)) Add(workspaces, workspace.Name, workspace.Glyph, () => window.SendTo(targets, workspace.Id));
            if (workspaces.Items.Count > 0) workspaces.Items.Add(new Separator());
            Add(workspaces, "New workspace", "\uE710", () => _ = Pages.WorkspacesViewModel.CreateAsync(window, targets));
            menu.Items.Add(workspaces);
        }
        Add(menu, $"Move{several} to a new window", "\uE8A7", () => MoveToNewWindow(window, targets), isEnabled: window.Tabs.Count > targets.Count);
        if (window.NestsTabs)
        {
            Add(menu, "Nest under the tab above", "", () => window.Nest(tab), isEnabled: window.CanNest(tab));
            Add(menu, "Move out one level", "", () => window.Unnest(tab), isEnabled: tab.Depth > 0);
        }
        menu.Items.Add(new Separator());

        Add(menu, "Put to sleep", "\uE708", () => ForEach(t => _ = t.SleepAsync()), isEnabled: targets.Any(t => t is { IsShown: false, IsAsleep: false, Content: TabContent.Page }));
        Add(menu, "Unload from memory", "", () => ForEach(t => { if (!t.IsShown) t.Unload(); }), isEnabled: targets.Any(t => !t.IsShown && t.Content == TabContent.Page));
        menu.Items.Add(CreateIdentityMenu(window, tab));
        if (tab.HasOwnPermissions) Add(menu, "Take back what was allowed in this tab", "", tab.ForgetOwnPermissions);
        if (!window.IsPrivate) Add(menu, "Save as a collection", "\uE74E", () => _ = window.SaveCollectionAsync(targets));
        menu.Items.Add(new Separator());
        Add(menu, "Close" + several, "\uE711", () => ForEach(window.CloseTab), window.Context.Keys.GetText("tab.close"));
        if (tab.HasChildren) Add(menu, "Close with the tabs below", "", () => { foreach (var t in window.GetBranch(tab)) window.CloseTab(t); });
        Add(menu, "Close other tabs", "", () => window.CloseOthers(tab), isEnabled: window.Tabs.Count > 1);
        Add(menu, "Close tabs to the left", "", () => window.CloseLeftOf(tab), isEnabled: index > 0);
        Add(menu, "Close tabs to the right", "", () => window.CloseRightOf(tab), isEnabled: index < window.Tabs.Count - 1);
        Add(menu, "Close duplicate tabs", "", window.CloseDuplicates, isEnabled: window.Tabs.GroupBy(t => t.Address).Any(g => g.Count() > 1));
        Add(menu, window, "tab.reopen");
        return menu;

        void ForEach(Action<TabViewModel> run) { foreach (var target in targets) run(target); }
    }

    private static void MoveToNewWindow(BrowserWindowViewModel window, IReadOnlyList<TabViewModel> tabs)
    {
        window.Shell.MoveToNewWindow(tabs[0]);
        var target = tabs[0].Owner!;
        foreach (var tab in tabs.Skip(1))
        {
            window.Release(tab);
            target.Adopt(tab, target.Tabs.Count);
        }
    }

    private static void AddGroupItems(ContextMenu menu, BrowserWindowViewModel window, TabViewModel tab, IReadOnlyList<TabViewModel> targets)
    {
        if (window.Groups.All(g => g == tab.Group)) Add(menu, "New group", "\uE8B7", () => Create());
        else
        {
            var groups = new MenuItem { Header = "Add to group", Icon = CreateIcon("\uE8B7") };
            Add(groups, "New group", "\uE710", () => Create());
            groups.Items.Add(new Separator());
            foreach (var group in window.Groups.Where(g => g != tab.Group))
                Add(groups, group.Name.Length > 0 ? group.Name : $"Without a name, {group.Count} tabs", "", () => window.AddToGroup(targets, group)).Icon = CreateDot(group.Color);
            menu.Items.Add(groups);
        }
        if (targets.Any(t => t.Group is not null)) Add(menu, "Remove from group", "", () => window.Ungroup(targets));

        void Create() => window.RenameGroup(window.Group(targets));
    }

    private static void AddSplitItems(ContextMenu menu, BrowserWindowViewModel window, TabViewModel tab, IReadOnlyList<TabViewModel> targets)
    {
        if (targets.Count is > 1 and <= SplitGeometry.MaxPanes)
        {
            var layouts = new MenuItem { Header = "Show together", Icon = CreateIcon("\uE89F") };
            AddLayouts(layouts, targets.Count, layout => window.ShowTogether(targets, layout));
            menu.Items.Add(layouts);
        }
        else if (targets.Count == 1 && !tab.IsShown) Add(menu, "Show beside the current tab", "\uE89F", () => window.AddPane(tab), isEnabled: window.Split is not { IsFull: true });
        if (tab.IsInSplit) Add(menu, "Take out of the split view", "", () => window.LeaveSplit(tab));
    }

    private static void AddLayouts(ItemsControl menu, int count, Action<SplitLayout> choose, SplitLayout? current = null)
    {
        Add(menu, "Side by side", "", () => choose(SplitLayout.Columns)).IsChecked = current == SplitLayout.Columns;
        Add(menu, "One below the other", "", () => choose(SplitLayout.Rows)).IsChecked = current == SplitLayout.Rows;
        if (count > 2) Add(menu, count == 3 ? "One beside two" : "Two rows of two", "", () => choose(SplitLayout.Grid)).IsChecked = current == SplitLayout.Grid;
    }

    private static MenuItem CreateSplitMenu(BrowserWindowViewModel window)
    {
        var menu = new MenuItem { Header = "Split view", Icon = CreateIcon("\uE89F") };
        Add(menu, window, "split.add");
        if (window.Split is not { } split) return menu;
        menu.Items.Add(new Separator());
        AddLayouts(menu, split.Tabs.Count, window.ArrangeSplit, split.Layout);
        menu.Items.Add(new Separator());
        foreach (var id in new[] { "split.swap", "split.leave", "split.end" }) Add(menu, window, id);
        return menu;
    }

    private static MenuItem CreateIdentityMenu(BrowserWindowViewModel window, TabViewModel tab)
    {
        var menu = new MenuItem { Header = "Identify as", Icon = CreateIcon("\uE774") };
        Add(menu, "eWeb's own engine", "", () => tab.Identify("")).IsChecked = tab.UserAgent.Length == 0;
        menu.Items.Add(new Separator());
        foreach (var agent in UserAgents.All) Add(menu, agent.Name, "", () => tab.Identify(agent.Text)).IsChecked = tab.UserAgent == agent.Text;
        menu.Items.Add(new Separator());
        Add(menu, "Something else", "", () =>
        {
            if (window.Shell.Dialogs.Ask("Identify this tab as", "This text is sent to every site in this tab as its user agent. Sites can still recognise the engine in other ways.", tab.UserAgent, "Use it",
                text => UserAgents.IsValid(text.Trim()) ? null : "Use 1 to 512 plain characters.") is { } text) tab.Identify(text.Trim());
        }).IsChecked = tab.UserAgent.Length > 0 && UserAgents.All.All(a => a.Text != tab.UserAgent);
        return menu;
    }

    public static ContextMenu ForGroup(BrowserWindowViewModel window, TabGroupViewModel group)
    {
        var menu = new ContextMenu();
        Add(menu, "Rename", "\uE70F", () => window.RenameGroup(group));
        var colors = new MenuItem { Header = "Color", Icon = CreateIcon("\uE790") };
        foreach (var color in TabColors.All)
        {
            var item = Add(colors, color.Name, "", () => window.Change(group, g => g.Color = color.Value));
            item.Icon = CreateDot(color.Value);
            item.IsChecked = group.Color == color.Value;
        }
        menu.Items.Add(colors);
        Add(menu, group.IsCollapsed ? "Expand" : "Collapse", "", () => window.Change(group, g => g.IsCollapsed = !g.IsCollapsed));
        Add(menu, "Stack into one tab", "\uE8A9", () => window.Change(group, g => g.IsStacked = true), isEnabled: group.Count > 1);
        menu.Items.Add(new Separator());
        Add(menu, "New tab in this group", "\uE710", () =>
        {
            var tab = window.NewTab();
            window.AddToGroup([tab], group);
        });
        Add(menu, "Move to a new window", "\uE8A7", () =>
        {
            var members = window.GetMembers(group);
            MoveToNewWindow(window, members);
            members[0].Owner!.Group(members, group.Name, group.Color);
        }, isEnabled: window.Tabs.Count > group.Count);
        if (!window.IsPrivate) Add(menu, "Save as a collection", "\uE74E", () => _ = window.SaveCollectionAsync(window.GetMembers(group)));
        menu.Items.Add(new Separator());
        Add(menu, "Ungroup", "", () => window.Ungroup(window.GetMembers(group)));
        Add(menu, "Close the group", "\uE711", () => window.CloseGroup(group));
        return menu;
    }

    public static ContextMenu ForTheme(Pages.ThemesViewModel page, Pages.ThemeCard card)
    {
        var menu = new ContextMenu();
        Add(menu, page.UsesTwoThemes ? "Use as the first theme" : "Use", "\uE73E", () => page.UseCommand.Execute(card));
        if (page.UsesTwoThemes) Add(menu, "Use as the second theme", "\uE706", () => page.UseAsSecondCommand.Execute(card));
        Add(menu, card.IsOwn ? "Customize" : "Customize a copy", "\uE70F", () => page.EditCommand.Execute(card));
        Add(menu, "Export", "\uE74E", () => page.ExportCommand.Execute(card));
        if (card.IsOwn) Add(menu, "Delete", "\uE74D", () => page.DeleteCommand.Execute(card));
        return menu;
    }

    /// <summary>The tabs behind the one that stands for them.</summary>
    public static ContextMenu ForStack(BrowserWindowViewModel window, TabGroupViewModel group)
    {
        var menu = new ContextMenu();
        foreach (var tab in window.GetMembers(group))
        {
            var item = Add(menu, tab.Title, "", () => window.Activate(tab));
            item.Icon = new SiteIcon { Source = tab.Favicon, Glyph = tab.Glyph };
            item.IsChecked = tab.IsActive;
        }
        menu.Items.Add(new Separator());
        Add(menu, "Show as a group", "", () => window.Change(group, g => g.IsStacked = false));
        Add(menu, "Rename", "\uE70F", () => window.RenameGroup(group));
        Add(menu, "Close all of them", "\uE711", () => window.CloseGroup(group));
        return menu;
    }

    public static ContextMenu Workspaces(BrowserWindowViewModel window)
    {
        var menu = new ContextMenu();
        var all = window.Context.Workspaces.All;
        for (var i = 0; i < all.Count; i++)
        {
            var workspace = all[i];
            var item = Add(menu, workspace.Name, workspace.Glyph, () => window.OpenWorkspace(workspace.Id), i < 9 ? window.Context.Keys.GetText($"workspace.select{i + 1}") : "");
            ((TextBlock)item.Icon).Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(workspace.Color));
            item.FontWeight = workspace.Id == window.Workspace.Id ? FontWeights.SemiBold : FontWeights.Normal;
        }
        menu.Items.Add(new Separator());
        Add(menu, window, "workspace.new");
        Add(menu, window, "app.workspaces");
        return menu;
    }

    /// <param name="itemId">The part of the toolbar that was clicked, or null for the space between them.</param>
    public static ContextMenu ForToolbar(BrowserWindowViewModel window, string? itemId)
    {
        var menu = new ContextMenu();
        var settings = window.Context.Settings;
        var items = ToolbarItems.Parse(settings.Get(BrowserSettings.Toolbar)).ToList();
        if (itemId is not null && items.FindIndex(i => i.Id == itemId) is >= 0 and var index)
        {
            Add(menu, "Move left", "\uE72B", () => Move(-1), isEnabled: index > 0);
            Add(menu, "Move right", "\uE72A", () => Move(1), isEnabled: index < items.Count - 1);
            if (!items[index].IsFixed) Add(menu, $"Remove {items[index].Title}", "\uE74D", () => Save(items.Where((_, i) => i != index)));
            menu.Items.Add(new Separator());

            void Move(int by) { (items[index], items[index + by]) = (items[index + by], items[index]); Save(items); }
            void Save(IEnumerable<ToolbarItem> changed) => settings.Set(BrowserSettings.Toolbar, ToolbarItems.Write(changed));
        }
        Add(menu, window, "app.bookmarkBar");
        Add(menu, window, "window.focusMode");
        Add(menu, window, "app.layout");
        Add(menu, window, "app.themes");
        return menu;
    }

    public static ContextMenu Main(BrowserWindowViewModel window)
    {
        var menu = new ContextMenu();
        AddAll(menu, window, "tab.new", "window.new", "window.private");
        var closed = new MenuItem { Header = "Recently closed", Icon = CreateIcon("\uE7A7"), IsEnabled = window.CanReopen };
        if (window.CanReopen)
            foreach (var item in window.Context.RecentlyClosed.Items.Reverse().Take(12))
                Add(closed, item.Window is { } w ? $"Window with {w.Tabs.Count} tabs" : item.Tab.Title, item.Window is null ? "\uE8A5" : "\uE78B", () => window.ReopenClosed(item));
        menu.Items.Add(closed);
        menu.Items.Add(new Separator());

        AddAll(menu, window, "page.find");
        var zoom = new MenuItem { Header = $"Zoom ({window.ActiveTab.Zoom:P0})", Icon = CreateIcon("\uE71E"), IsEnabled = window.ActiveTab.Content == TabContent.Page };
        AddAll(zoom, window, "page.zoomIn", "page.zoomOut", "page.zoomReset");
        menu.Items.Add(zoom);
        menu.Items.Add(CreateSplitMenu(window));
        AddGroup("This page", "\uE7C3", "page.bookmark", "page.readLater", "page.share", "page.copyLink", "page.copyCleanLink", "", "page.reader", "page.translate", "page.dark", "page.look", "page.pictureInPicture", "", "page.print", "page.savePdf", "page.screenshot", "page.screenshotFull");
        AddGroup("Tools", "\uE90F", "palette.open", "tab.search", "window.sidebar", "", "page.sniffer", "page.toolkit", "app.audioMixer", "page.devTools", "page.test", "page.source", "app.performance", "app.network", "", "window.focusMode", "window.fullscreen");
        AddGroup("Customize", "\uE771", "app.themes", "app.layout", "app.shortcuts", "app.looks", "", "app.workspaces", "app.tabs", "app.addons");
        menu.Items.Add(new Separator());

        AddAll(menu, window, "app.history", "app.bookmarks", "app.downloads", "app.readingList", "app.clearData", "", "app.backup", "app.import", "", "app.passwords", "app.privacy", "app.settings", "app.about", "app.exit");
        return menu;

        void AddGroup(string title, string glyph, params string[] commands)
        {
            var group = new MenuItem { Header = title, Icon = CreateIcon(glyph) };
            AddAll(group, window, commands);
            menu.Items.Add(group);
        }
    }

    /// <summary>An empty id stands for a line between groups.</summary>
    private static void AddAll(ItemsControl menu, BrowserWindowViewModel window, params string[] commands)
    {
        foreach (var id in commands)
        {
            if (id.Length == 0) menu.Items.Add(new Separator());
            else Add(menu, window, id);
        }
    }

    public static ContextMenu Profiles(BrowserWindowViewModel window)
    {
        var menu = new ContextMenu();
        foreach (var profile in window.Shell.Profiles.Profiles)
        {
            var item = Add(menu, profile.Name, "", () => _ = window.Shell.OpenProfileAsync(profile));
            item.Icon = CreateDot(profile.Color);
            item.IsChecked = profile.Id == window.Context.Profile.Id;
        }
        menu.Items.Add(new Separator());
        Add(menu, window, "window.private");
        Add(menu, window, "window.guest");
        Add(menu, window, "window.disposable");
        menu.Items.Add(new Separator());
        Add(menu, "Manage profiles", "\uE713", () =>
        {
            window.OpenInternal("settings");
            (window.ActiveTab.Element as Pages.SettingsViewModel)?.Select("Profiles");
        });
        return menu;
    }

    public static ContextMenu ForPage(BrowserWindowViewModel window, PageContextMenu page)
    {
        var menu = new ContextMenu();
        if (page.Link is { Scheme: "http" or "https" } link)
        {
            Add(menu, "Open link in new tab", "\uE8A7", () => window.OpenLink(window.ActiveTab, link, activate: false));
            Add(menu, "Open link beside this page", "\uE89F", () => window.AddPane(window.OpenLink(window.ActiveTab, link, activate: false)), isEnabled: window.Split is not { IsFull: true });
            Add(menu, "Open link in new window", "\uE78B", () => window.Shell.OpenWindow(window.Context, window.IsPrivate, address: link));
            if (!window.IsPrivate) Add(menu, "Open link in private window", "\uE727", () => window.Shell.OpenWindow(window.Context, isPrivate: true, address: link));
            Add(menu, "Copy link address", "\uE71B", () => Clipboard.SetText(link.AbsoluteUri));
            Add(menu, "Read link later", "\uE736", () => _ = window.Context.ReadingList.AddAsync(link, page.Selection.Trim() is { Length: > 0 and < 200 } text ? text.ReplaceLineEndings(" ") : link.Host + link.AbsolutePath.TrimEnd('/'), null));
            Add(menu, "Save link", "\uE896", () => _ = window.DownloadAsync(link));
            menu.Items.Add(new Separator());
        }
        if (page.Selection.Trim() is { Length: > 0 } selection)
        {
            var engine = window.Context.SearchEngines.Default;
            var shown = selection.Length > MaxSelectionShown ? selection[..MaxSelectionShown] + "…" : selection;
            Add(menu, $"Search {engine.Name} for \"{shown.ReplaceLineEndings(" ")}\"", "\uE721", () => window.NewTab(engine.Search(selection.Length > 1000 ? selection[..1000] : selection)));
            Add(menu, "Translate", "\uF2B7", () => _ = window.TranslateTextAsync(selection));
            Add(menu, "Copy with title and address", "\uE8C8", () => window.CopyWithSource(selection));
            if (!window.IsPrivate) Add(menu, "Save to notes", "\uE70B", () => _ = window.KeepTextAsync(selection));
            menu.Items.Add(new Separator());
        }
        if (page.Media is { Scheme: "http" or "https" } media)
        {
            var isImage = page.Items.Any(i => i.Name is "saveImageAs" or "copyImage" or "copyImageLocation");
            Add(menu, isImage ? "Open image in new tab" : "Open media in new tab", "\uE8A7", () => window.OpenLink(window.ActiveTab, media, activate: false));
            Add(menu, isImage ? "Copy image address" : "Copy media address", "\uE71B", () => Clipboard.SetText(media.AbsoluteUri));
            Add(menu, isImage ? "Save image as…" : "Save video or audio…", "\uE896", () => _ = window.DownloadAsync(media));
            menu.Items.Add(new Separator());
        }
        foreach (var item in page.Items)
        {
            if (page.Link is not null && item.Name == "copyLinkLocation") continue;
            if (page.Media is not null && item.Name is "copyImageLocation" or "copyVideoLocation" or "copyAudioLocation") continue;
            AddEngineItem(menu, window, item, page);
        }
        if (window.ActiveTab.Address is { Scheme: "http" or "https" } currentAddress && page.Link is null && page.Media is null)
        {
            menu.Items.Add(new Separator());
            Add(menu, "Copy page address", "\uE71B", () => Clipboard.SetText(currentAddress.AbsoluteUri));
            Add(menu, window, "page.bookmark");
            Add(menu, window, "page.screenshot");
        }
        RemoveStraySeparators(menu);
        // Runs after a click, so dismissing the menu and choosing an eWeb item both release the page.
        menu.Closed += (_, _) => menu.Dispatcher.BeginInvoke(() => page.Complete(null), System.Windows.Threading.DispatcherPriority.Background);
        return menu;
    }

    /// <summary>What a folder of bookmarks holds. Folders inside open to the side.</summary>
    public static ContextMenu ForFolder(BrowserWindowViewModel window, IReadOnlyList<Bookmark> bookmarks)
    {
        var menu = new ContextMenu();
        AddBookmarks(menu, window, bookmarks);
        return menu;
    }

    private static void AddBookmarks(ItemsControl menu, BrowserWindowViewModel window, IReadOnlyList<Bookmark> bookmarks)
    {
        if (bookmarks.Count == 0) Add(menu, "Empty", "", () => { }, isEnabled: false);
        foreach (var bookmark in bookmarks)
        {
            var entry = BookmarkEntry.From(window.Context, bookmark);
            var item = Add(menu, bookmark.Title, "", () => { if (!bookmark.IsFolder) window.ActiveTab.Open(new Uri(bookmark.Address)); });
            item.Icon = new SiteIcon { Source = entry.Picture, Glyph = entry.Glyph };
            if (!bookmark.IsFolder) continue;
            // Filled when it opens, because most folders are never looked into.
            item.Items.Add(new MenuItem());
            item.SubmenuOpened += (_, e) =>
            {
                if (e.OriginalSource != item) return;
                item.Items.Clear();
                AddBookmarks(item, window, window.Context.Bookmarks.GetChildren(bookmark.Id));
            };
        }
    }

    public static ContextMenu ForBookmark(BrowserWindowViewModel window, Bookmark bookmark)
    {
        ContextMenu menu;
        if (bookmark.IsFolder)
        {
            menu = new ContextMenu();
            Add(menu, "Open all", "\uE8A7", () => window.OpenAll(bookmark), isEnabled: window.Context.Bookmarks.GetChildren(bookmark.Id).Any(b => !b.IsFolder));
        }
        else menu = ForAddress(window, new Uri(bookmark.Address));
        menu.Items.Add(new Separator());
        Add(menu, bookmark.IsFixed ? "Show" : "Edit", "\uE70F", () => window.EditBookmark(bookmark));
        // Deleting a whole folder needs the question that the bookmarks page asks.
        if (!bookmark.IsFolder) Add(menu, "Delete", "\uE74D", () => _ = window.Context.Bookmarks.DeleteAsync([bookmark.Id]));
        return menu;
    }

    public static ContextMenu ForAddress(BrowserWindowViewModel window, Uri address)
    {
        var menu = new ContextMenu();
        Add(menu, "Open in new tab", "\uE8A7", () => window.NewTab(address, activate: false));
        Add(menu, "Open in new window", "\uE78B", () => window.Shell.OpenWindow(window.Context, window.IsPrivate, address: address));
        if (!window.IsPrivate) Add(menu, "Open in private window", "\uE727", () => window.Shell.OpenWindow(window.Context, isPrivate: true, address: address));
        Add(menu, "Copy address", "\uE71B", () => Clipboard.SetText(address.AbsoluteUri));
        return menu;
    }

    internal static void Add(ItemsControl menu, BrowserWindowViewModel window, string commandId)
    {
        var command = BrowserCommands.Get(commandId);
        Add(menu, command.Title, command.Glyph, () => command.Run(window), window.Context.Keys.GetText(commandId), command.CanRun(window));
    }

    internal static MenuItem Add(ItemsControl menu, string header, string glyph, Action run, string shortcut = "", bool isEnabled = true)
    {
        // A text block keeps underscores in page titles from turning into access keys.
        var item = new MenuItem { Header = new TextBlock { Text = header, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis }, InputGestureText = shortcut, IsEnabled = isEnabled };
        System.Windows.Automation.AutomationProperties.SetName(item, header);
        if (glyph.Length > 0) item.Icon = CreateIcon(glyph);
        item.Click += (_, _) => run();
        menu.Items.Add(item);
        return item;
    }

    private static void AddEngineItem(ItemsControl menu, BrowserWindowViewModel window, PageMenuItem item, PageContextMenu page)
    {
        if (item.IsSeparator) { menu.Items.Add(new Separator()); return; }
        if (HiddenEngineCommands.Contains(item.Name) || item.Label.Length == 0 && !EngineLabels.ContainsKey(item.Name)) return;
        // Submenus such as "More tools" lead to features of Microsoft Edge.
        if (item.Children.Count > 0 && item.Name != "extension" && !EngineLabels.ContainsKey(item.Name)) return;
        var shortcut = EngineShortcuts.TryGetValue(item.Name, out var id) ? window.Context.Keys.GetText(id) : "";
        var icon = EngineIcons.GetValueOrDefault(item.Name, "");
        var entry = Add(menu, EngineLabels.GetValueOrDefault(item.Name, item.Label.Replace("&", "")), icon, () => page.Complete(item.CommandId), shortcut, item.IsEnabled);
        entry.IsChecked = item.IsChecked;
        foreach (var child in item.Children) AddEngineItem(entry, window, child, page);
    }

    private static void RemoveStraySeparators(ItemsControl menu)
    {
        for (var i = menu.Items.Count - 1; i >= 0; i--)
            if (menu.Items[i] is Separator && (i == 0 || i == menu.Items.Count - 1 || menu.Items[i - 1] is Separator)) menu.Items.RemoveAt(i);
    }

    private static Ellipse CreateDot(string color) => new() { Width = 12, Height = 12, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) };

    private static TextBlock CreateIcon(string glyph)
    {
        var icon = new TextBlock { Text = glyph };
        icon.SetResourceReference(FrameworkElement.StyleProperty, "Icon");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        return icon;
    }
}
