using eWeb.Core;
using eWeb.Storage;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

public class TabArrangementTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid(), G = Guid.NewGuid();

    private static Guid[] Order(bool nests, params TabPlace[] tabs) => [.. TabArrangement.Arrange(tabs, nests).Select(t => t.Id)];

    [Fact] public void Pinned_tabs_come_first_and_belong_to_nothing()
    {
        var arranged = TabArrangement.Arrange([new(A), new(B, IsPinned: true, G, A)], nests: true);
        Assert.Equal([new(B, true), new(A)], arranged);
    }

    [Fact] public void A_group_stays_together_where_its_first_tab_is() => Assert.Equal([A, B, D, C], Order(false, new(A), new(B, GroupId: G), new(C), new(D, GroupId: G)));
    [Fact] public void Tabs_stand_below_the_one_they_came_from() => Assert.Equal([A, C, D, B], Order(true, new(A), new(B), new(C, ParentId: A), new(D, ParentId: C)));
    [Fact] public void Without_nesting_the_order_stays() => Assert.Equal([A, B, C], Order(false, new(A), new(B), new(C, ParentId: A)));

    [Fact] public void Parents_in_a_circle_or_another_group_are_ignored()
    {
        // Cutting the circle once is enough to make both tabs reachable.
        Assert.Single(TabArrangement.Arrange([new(A, ParentId: B), new(B, ParentId: A)], true), t => t.ParentId is null);
        Assert.Null(TabArrangement.Arrange([new(A), new(B, GroupId: G, ParentId: A)], true).Single(t => t.Id == B).ParentId);
    }

    [Fact] public void A_dropped_tab_does_not_tear_a_branch_apart()
    {
        var tabs = new TabPlace[] { new(A), new(B, ParentId: A), new(C, ParentId: A), new(D) }.ToDictionary(t => t.Id);
        Assert.Equal(A, TabArrangement.ChooseParent(tabs[D], tabs[B], tabs[C], tabs));
        Assert.Null(TabArrangement.ChooseParent(tabs[D], tabs[C], null, tabs));
        Assert.Null(TabArrangement.ChooseParent(tabs[D], null, tabs[A], tabs));
    }

    [Theory]
    [InlineData("example.com", "https://www.example.com/x", true)]
    [InlineData("example.com", "https://notexample.com/", false)]
    [InlineData("example.com/news", "https://example.com/news/1", true)]
    [InlineData("example.com/news", "https://example.com/sport", false)]
    [InlineData("example.com", "eweb://newtab/", false)]
    public void Rules_match_sites_with_their_subdomains(string pattern, string address, bool matches) => Assert.Equal(matches, new TabRule(pattern, "G", "").Matches(new Uri(address)));

    [Theory]
    [InlineData(" https://www.Example.com/News/ ", "example.com/News")]
    [InlineData("*.example.com", "example.com")]
    [InlineData("exa*mple.com", null)]
    [InlineData("", null)]
    [InlineData("ftp://example.com", null)]
    public void Rules_are_cleaned(string text, string? expected) => Assert.Equal(expected, TabRule.Clean(text));
}

public class SplitGeometryTests
{
    [Theory]
    [InlineData(SplitLayout.Columns, 2)]
    [InlineData(SplitLayout.Columns, 4)]
    [InlineData(SplitLayout.Rows, 3)]
    [InlineData(SplitLayout.Grid, 2)]
    [InlineData(SplitLayout.Grid, 3)]
    [InlineData(SplitLayout.Grid, 4)]
    public void Panels_and_dividers_fill_the_area(SplitLayout layout, int count)
    {
        var (panes, dividers) = SplitGeometry.Arrange(layout, count, SplitGeometry.DefaultSizes(layout, count), 1000, 600, 6);
        Assert.Equal(count, panes.Count);
        // In the grid of four the dividers cross.
        var crossing = layout == SplitLayout.Grid && count == 4 ? 36 : 0;
        Assert.Equal(600_000, panes.Concat(dividers.Select(d => d.Area)).Sum(p => p.Width * p.Height) - crossing, 3);
    }

    [Fact] public void A_divider_changes_only_its_neighbours_and_leaves_room()
    {
        var sizes = SplitGeometry.Move(SplitLayout.Columns, 3, [0.4, 0.3, 0.3], 1, 0.99);
        Assert.Equal(0.4, sizes[0]);
        Assert.Equal(SplitGeometry.Smallest, sizes[2], 6);
        Assert.Equal(1, sizes.Sum(), 6);
    }

    [Fact] public void Useless_sizes_are_replaced()
    {
        Assert.Equal([0.5, 0.5], SplitGeometry.Normalize(SplitLayout.Columns, 2, [double.NaN, 1]));
        Assert.Equal([0.5, 0.5], SplitGeometry.Normalize(SplitLayout.Columns, 2, [1]));
        Assert.Equal([0.25, 0.75], SplitGeometry.Normalize(SplitLayout.Columns, 2, [1, 3]));
    }
}

public class WorkspaceStoreTests : DatabaseTest
{
    private WorkspaceStore NewStore() => new(Database, NullLogger<WorkspaceStore>.Instance);

    [Fact] public async Task Workspaces_survive_with_their_order_and_tabs()
    {
        var store = NewStore();
        await store.StartAsync();
        Assert.Equal("Personal", Assert.Single(store.All).Name);
        var work = await store.AddAsync(Workspace.Templates[1]);
        await store.UpdateAsync(work with { SideSection = "Notes", SideWidth = 333 });
        await store.MoveAsync(work.Id, 0);
        await store.StoreAsync(work.Id, new SessionState([new([new("https://a.example/", "A")], 0)]));
        CloseDatabase();

        store = NewStore();
        await store.StartAsync();
        Assert.Equal(["Work", "Personal"], store.All.Select(w => w.Name));
        Assert.Equal(333, store.All[0].SideWidth);
        Assert.Equal(1, store.CountStored(work.Id));
        Assert.Equal("https://a.example/", store.Take(work.Id)!.Windows[0].Tabs[0].Address);
        Assert.Null(store.Take(work.Id));
        CloseDatabase();

        store = NewStore();
        await store.StartAsync();
        Assert.Equal(0, store.CountStored(work.Id));
    }

    [Fact] public async Task The_last_workspace_stays()
    {
        var store = NewStore();
        await store.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(store.All[0].Id));
        Assert.Same(store.All[0], store.Get(999));
    }

    [Fact] public async Task Rules_are_kept_and_replaced()
    {
        var store = new TabRuleStore(Database);
        await store.StartAsync();
        await store.SetAsync(new("b.example", "One", "#1E90FF"));
        await store.SetAsync(new("a.example", "Two", "#1E90FF"));
        await store.SetAsync(new("b.example", "Three", "#1E90FF"));
        store = new TabRuleStore(Database);
        await store.StartAsync();
        Assert.Equal(["Two", "Three"], store.All.Select(r => r.Group));
        await store.DeleteAsync("a.example");
        Assert.Single(store.All);
    }
}

public class TabStripTests : ShellTest
{
    private TabViewModel Add(string host)
    {
        Window.NewTab(new Uri($"https://{host}/"));
        return Window.ActiveTab;
    }

    private void UseSideTabs() => Context.Settings.Set(BrowserSettings.TabPosition, TabPosition.Left);

    [Fact] public void Groups_show_a_header_and_fold()
    {
        var (a, b, c) = (Add("a.example"), Add("b.example"), Add("c.example"));
        var group = Window.Group([a, c], "Work");
        Assert.Equal([a, c, b], Window.Tabs.Skip(1));
        Assert.Equal([Window.Tabs[0], group, a, c, b], Window.Strip);
        Assert.Equal(2, group.Count);

        // The active tab stays visible in a collapsed group.
        Window.Change(group, g => g.IsCollapsed = true);
        Assert.Equal([Window.Tabs[0], group, c, b], Window.Strip);
        Window.Activate(b);
        Assert.Equal([Window.Tabs[0], group, b], Window.Strip);
    }

    [Fact] public void A_stack_shows_one_tab_for_all()
    {
        var (a, b) = (Add("a.example"), Add("b.example"));
        var group = Window.Group([a, b]);
        Window.Change(group, g => g.IsStacked = true);
        Assert.Equal([Window.Tabs[0], b], Window.Strip);
        Assert.Equal(2, b.StackCount);
        Window.Activate(a);
        Assert.Equal([Window.Tabs[0], a], Window.Strip);
    }

    [Fact] public void A_group_ends_with_its_last_tab()
    {
        var a = Add("a.example");
        Window.Group([a]);
        Window.CloseTab(a);
        Assert.Empty(Window.Groups);
        Assert.Single(Window.Strip);
    }

    [Fact] public void Dragging_joins_and_leaves_groups()
    {
        var (a, b, c) = (Add("a.example"), Add("b.example"), Add("c.example"));
        var group = Window.Group([a, b]);
        Window.MoveInStrip(c, Window.Strip.IndexOf(b));
        Assert.Same(group, c.Group);
        Assert.Equal([a, c, b], Window.Tabs.Skip(1));

        Window.MoveInStrip(c, 0);
        Assert.Null(c.Group);
        Assert.Same(c, Window.Tabs[0]);

        Window.MoveGroup(group, 0);
        Assert.Equal([a, b], Window.Tabs.Take(2));
    }

    [Fact] public void Grouping_by_site_leaves_single_tabs_alone()
    {
        var (a, b, c) = (Add("a.example.com"), Add("other.org"), Add("b.example.com"));
        Window.GroupBySite();
        Assert.Equal("example.com", a.Group!.Name);
        Assert.Same(a.Group, c.Group);
        Assert.Null(b.Group);
        Window.Ungroup([a]);
        Assert.Null(a.Group);
        Assert.NotNull(c.Group);
    }

    [Fact] public void Links_open_below_their_page_at_the_side()
    {
        UseSideTabs();
        var (a, b) = (Add("a.example"), Add("b.example"));
        var child = Window.OpenLink(a, new Uri("https://a.example/1"), activate: false);
        var grandchild = Window.OpenLink(child, new Uri("https://a.example/2"), activate: false);
        Assert.Equal([a, child, grandchild, b], Window.Tabs.Skip(1));
        Assert.Equal([0, 1, 2, 0], Window.Tabs.Skip(1).Select(t => t.Depth));
        Window.ToggleFold(a);
        Assert.Equal([Window.Tabs[0], a, b], Window.Strip);

        Window.CloseTab(a);
        Assert.Equal(0, child.Depth);
        Assert.Equal(1, grandchild.Depth);
        Window.Unnest(grandchild);
        Assert.Equal(0, grandchild.Depth);
        Window.Nest(grandchild);
        Assert.Equal(1, grandchild.Depth);
    }

    [Fact] public void A_branch_moves_as_a_whole()
    {
        UseSideTabs();
        var (a, b) = (Add("a.example"), Add("b.example"));
        var child = Window.OpenLink(a, new Uri("https://a.example/1"), activate: false);
        Window.MoveInStrip(a, Window.Strip.IndexOf(b));
        Assert.Equal([b, a, child], Window.Tabs.Skip(1));
        Window.MoveInStrip(a, Window.Strip.IndexOf(child));
        Assert.Equal([b, a, child], Window.Tabs.Skip(1));
    }

    [Fact] public void Several_tabs_can_be_selected()
    {
        var (a, b, c) = (Add("a.example"), Add("b.example"), Add("c.example"));
        Window.ToggleSelection(a);
        Assert.Equal([a, c], Window.GetTargets(a));
        Assert.Equal([b], Window.GetTargets(b));
        Window.SelectTo(b);
        Assert.Equal([b, c], Window.GetTargets(c));
    }

    [Fact] public async Task Rules_sort_once_per_site()
    {
        await Context.TabRules.SetAsync(new TabRule("a.example", "News", "#F87171"));
        var a = Add("a.example");
        Assert.Equal("News", a.Group!.Name);
        Window.Ungroup([a]);
        Engine.Views[^1].Change(new Uri("https://a.example/next"));
        Assert.Null(a.Group);
        Engine.Views[^1].Change(new Uri("https://b.example/"));
        Engine.Views[^1].Change(new Uri("https://a.example/"));
        Assert.Equal("News", a.Group!.Name);
        Assert.Same(a.Group, Add("sub.a.example").Group);
    }

    [Fact] public void Groups_splits_and_nesting_survive_a_restart()
    {
        UseSideTabs();
        var (a, b) = (Add("a.example"), Add("b.example"));
        var child = Window.OpenLink(a, new Uri("https://a.example/1"), activate: false);
        Window.Group([a, child], "Work", "#F472B6");
        Window.ShowTogether([b, child], SplitLayout.Rows);
        var copy = new BrowserWindowViewModel(Context, Shell, false);
        copy.Restore(Window.ToState());
        Assert.Equal(Window.Tabs.Select(t => (t.Title, t.Depth, t.Group?.Name)), copy.Tabs.Select(t => (t.Title, t.Depth, t.Group?.Name)));
        Assert.Equal(SplitLayout.Rows, copy.Split!.Layout);
        Assert.Empty(copy.Tabs.Select(t => t.Id).Intersect(Window.Tabs.Select(t => t.Id)));
    }

    [Fact] public void Permissions_for_one_tab_are_not_stored()
    {
        var view = OpenPage("https://a.example/");
        var answers = new List<bool>();
        PermissionRequest Ask() => new(SitePermission.Camera, "https://a.example", "", answers.Add);
        view.Ask(Ask());
        Window.ActiveTab.AllowHere("https://a.example", SitePermission.Camera);
        view.Ask(Ask());
        Assert.Equal([true], answers);
        Window.ActiveTab.ForgetOwnPermissions();
        view.Ask(Ask());
        Assert.Single(answers);
    }

    [Fact] public void A_tab_can_give_itself_another_name()
    {
        var view = OpenPage("https://a.example/");
        Window.ActiveTab.Identify("Test/1");
        Assert.Equal("Test/1", view.UserAgent);
        Window.Duplicate(Window.ActiveTab);
        Assert.Equal("Test/1", Engine.Views[^1].UserAgent);
    }

    [Fact] public async Task Collections_are_saved_apart_from_sessions()
    {
        var (a, b) = (Add("a.example"), Add("b.example"));
        Window.Group([a, b], "Trip");
        Dialogs.Texts.Enqueue("Trip");
        await Window.SaveCollectionAsync([a, b]);
        Assert.Empty(await Context.Sessions.GetSavedAsync());
        var collection = Assert.Single(await Context.Sessions.GetCollectionsAsync());
        Window.OpenCollection(collection);
        Assert.Equal(5, Window.Tabs.Count);
        Assert.Equal(2, Window.Groups.Count);
    }
}

public class SplitViewTests : ShellTest
{
    private TabViewModel Add(string host)
    {
        Window.NewTab(new Uri($"https://{host}/"));
        return Window.ActiveTab;
    }

    [Fact] public void Tabs_are_shown_together_until_one_is_left()
    {
        var (a, b, c) = (Add("a.example"), Add("b.example"), Add("c.example"));
        Window.ShowTogether([a, b], SplitLayout.Columns);
        Assert.Equal([true, true, false], new[] { a, b, c }.Select(t => t.IsShown));
        Window.Activate(c);
        Assert.Null(Window.Split);
        Assert.Equal([false, false, true], new[] { a, b, c }.Select(t => t.IsShown));
        Window.Activate(b);
        Assert.Equal([a, b], Window.Split!.Tabs);
        Window.CloseTab(a);
        Assert.Null(Window.Split);
        Assert.False(b.IsInSplit);
    }

    [Fact] public void Panels_are_added_up_to_four()
    {
        var a = Add("a.example");
        for (var i = 0; i < 5; i++) Window.AddPane();
        Assert.Equal(4, Window.Split!.Tabs.Count);
        Window.ArrangeSplit(SplitLayout.Grid);
        Assert.Equal(2, Window.Split.Sizes.Count);
        Window.LeaveSplit(a);
        Assert.Equal(3, Window.Split.Tabs.Count);
        Window.EndSplit();
        Assert.Null(Window.Split);
        Assert.Single(Window.Tabs, t => t.IsShown);
    }

    [Fact] public void Clicking_into_a_panel_activates_it()
    {
        var a = Add("a.example");
        var view = Engine.Views[^1];
        var b = Add("b.example");
        Window.ShowTogether([a, b], SplitLayout.Columns);
        Assert.Same(b, Window.ActiveTab);
        view.TakeFocus();
        Assert.Same(a, Window.ActiveTab);
    }
}

public class WorkspaceWindowTests : ShellTest
{
    private async Task<long> AddWorkspaceAsync(string name = "Work")
    {
        if (Context.Workspaces.All.Count == 1) await Context.Workspaces.StartAsync();
        return (await Context.Workspaces.AddAsync(new Workspace(0, name, "x", "#7064FF"))).Id;
    }

    [Fact] public async Task Each_workspace_has_its_own_tabs_which_stay_loaded()
    {
        var work = await AddWorkspaceAsync();
        var view = OpenPage("https://a.example/");
        var a = Window.ActiveTab;
        Window.OpenWorkspace(work);
        Assert.Equal("Work", Window.Workspace.Name);
        Assert.Equal(TabViewModel.NewTabAddress, Assert.Single(Window.Tabs).Address);
        Assert.False(a.IsShown);
        Assert.False(view.IsDisposed);
        Assert.Contains(a, Window.AllTabs);

        // Choosing a tab of another workspace goes there.
        Window.Activate(a);
        Assert.Equal("Personal", Window.Workspace.Name);
        Assert.Same(a, Window.ActiveTab);
    }

    [Fact] public async Task Tabs_can_be_sent_and_come_back_after_a_restart()
    {
        var work = await AddWorkspaceAsync();
        OpenPage("https://a.example/");
        var a = Window.ActiveTab;
        Window.SendTo([a], work);
        Assert.Equal(1, Window.CountTabs(work));
        Assert.DoesNotContain(a, Window.Tabs);

        var copy = new BrowserWindowViewModel(Context, Shell, false);
        Shell.Open.Clear();
        copy.Restore(Window.ToState());
        Assert.Equal(1, copy.CountTabs(work));
        copy.OpenWorkspace(work);
        Assert.Equal("a.example", copy.ActiveTab.Address.Host);
    }

    [Fact] public async Task A_workspace_is_never_in_two_windows()
    {
        var work = await AddWorkspaceAsync();
        OpenPage("https://a.example/");
        var a = Window.ActiveTab;
        Window.SendTo([a], work);
        var other = NewWindow();
        other.OpenWorkspace(work);
        Assert.Same(other, a.Owner);
        Assert.False(Window.Holds(work));
        Assert.Contains(a, other.Tabs);
        Window.OpenWorkspace(work);
        Assert.Equal("Personal", Window.Workspace.Name);
    }

    [Fact] public async Task Stored_tabs_return_once()
    {
        var work = await AddWorkspaceAsync();
        await Context.Workspaces.StoreAsync(work, new SessionState([new([new("https://a.example/", "A")], 0)]));
        Window.OpenWorkspace(work);
        Assert.Equal("a.example", Window.ActiveTab.Address.Host);
        Assert.Equal(0, Context.Workspaces.CountStored(work));
    }

    [Fact] public async Task Deleting_a_workspace_closes_its_tabs_only()
    {
        var work = await AddWorkspaceAsync();
        var a = Window.ActiveTab;
        Window.OpenWorkspace(work);
        var view = OpenPage("https://b.example/");
        Window.DropWorkspace(work);
        Assert.True(view.IsDisposed);
        Assert.Same(a, Window.ActiveTab);
        Assert.NotEmpty(Context.RecentlyClosed.Items);
    }

    [Fact] public async Task Closing_the_last_tab_keeps_a_window_with_other_workspaces()
    {
        var work = await AddWorkspaceAsync();
        OpenPage("https://a.example/");
        Window.OpenWorkspace(work);
        Window.CloseTab(Window.ActiveTab);
        Assert.Empty(Shell.Closed);
        Assert.Single(Window.Tabs);
    }

    [Fact] public async Task The_side_panel_and_the_bookmarks_follow()
    {
        var work = await AddWorkspaceAsync();
        var folder = await Context.Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.OtherId, IsFolder = true, Title = "Work" });
        await Context.Workspaces.UpdateAsync(Context.Workspaces.Get(work) with { BookmarkFolderId = folder.Id });
        Window.Side.Toggle(Window.Side.Sections[0].Name);
        Window.OpenWorkspace(work);
        Assert.False(Window.Side.IsOpen);
        Assert.Equal(folder.Id, Window.BookmarkBar.FolderId);
        Window.CycleWorkspaces(1);
        Assert.True(Window.Side.IsOpen);
        Assert.Equal(Bookmark.BarId, Window.BookmarkBar.FolderId);
    }

    [Fact] public async Task The_page_adds_changes_and_deletes()
    {
        await Context.Workspaces.StartAsync();
        using var page = new WorkspacesViewModel(Window.ActiveTab);
        await page.AddSuggestionCommand.ExecuteAsync(page.Suggestions.First(s => s.Name == "Work"));
        Assert.DoesNotContain(page.Suggestions, s => s.Name == "Work");
        var row = page.Rows[1];
        row.Name = "Office";
        row.Name = " ";
        Assert.Equal("Office", Context.Workspaces.All[1].Name);
        Assert.Same(row, page.Rows[1]);
        await page.MoveUpCommand.ExecuteAsync(row);
        Assert.Same(row, page.Rows[0]);
        Dialogs.Confirmations.Enqueue(true);
        await page.DeleteCommand.ExecuteAsync(row);
        Assert.Equal("Personal", Assert.Single(page.Rows).Name);
        await page.DeleteCommand.ExecuteAsync(page.Rows[0]);
        Assert.Single(Dialogs.Informed);
    }
}

public class SleepTests : ShellTest
{
    private TabViewModel AddHidden(string host)
    {
        Window.NewTab(new Uri($"https://{host}/"));
        var tab = Window.ActiveTab;
        Window.Activate(Window.Tabs[0]);
        return tab;
    }

    private void Wait(double minutes) => Window.RestTabs(DateTimeOffset.UtcNow.AddMinutes(minutes));

    [Fact] public void Unused_tabs_sleep_and_wake_when_shown()
    {
        var a = AddHidden("a.example");
        Wait(2);
        Assert.False(a.IsAsleep);
        Wait(4);
        Assert.True(a.IsAsleep);
        Window.Activate(a);
        Assert.False(a.IsAsleep);
        Assert.False(Engine.Views[^1].IsAsleep);
    }

    [Fact] public void Tabs_that_are_busy_stay_awake()
    {
        Context.Settings.Set(BrowserSettings.AwakeSites, "chat.example");
        var (sound, camera, site, pinned) = (AddHidden("a.example"), AddHidden("b.example"), AddHidden("www.chat.example"), AddHidden("c.example"));
        Window.TogglePin(pinned);
        Engine.Views[0].IsAudible = true;
        Engine.Views[0].Change(sound.Address);
        Engine.Views[1].Capturing = CaptureDevices.Camera;
        Engine.Views[1].Change(camera.Address);
        Wait(60);
        Assert.All([sound, camera, site, pinned], t => Assert.False(t.IsAsleep));
    }

    [Fact] public void Tabs_unload_after_hours_if_wanted()
    {
        Context.Settings.Set(BrowserSettings.UnloadHours, 1);
        var a = AddHidden("a.example");
        Wait(130);
        Assert.Equal(TabContent.Unloaded, a.Content);
    }

    [Fact] public async Task The_page_lists_tabs_with_their_memory()
    {
        var a = AddHidden("a.example");
        Engine.Processes.Add(new ProcessUse(42, "Renderer", 50 * 1048576, [Engine.Views[0]]));
        using var page = new TabsViewModel(Window.ActiveTab);
        await page.Loaded;
        var row = page.Rows.Single(r => r.Tab == a);
        Assert.Equal("50 MB", row.Memory);
        await page.SleepCommand.ExecuteAsync(row);
        Assert.Equal("Asleep", row.State);
        await page.UnloadCommand.ExecuteAsync(row);
        Assert.Equal("Not loaded", row.State);

        page.Site = "nonsense*";
        page.Group = "G";
        await page.AddRuleCommand.ExecuteAsync(null);
        Assert.NotEmpty(page.Error);
        page.Site = "a.example";
        await page.AddRuleCommand.ExecuteAsync(null);
        Assert.Single(page.Rules);
        Assert.Equal("G", a.Group!.Name);
    }
}
