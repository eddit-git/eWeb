using System.Windows.Input;
using eWeb.Core;
using eWeb.Network;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public class TabTests : ShellTest
{
    [Fact]
    public void The_first_address_creates_one_page_and_later_ones_reuse_it()
    {
        var view = OpenPage("https://example.com/");
        OpenPage("https://example.org/");
        Assert.Single(Engine.Views);
        Assert.Equal(new Uri("https://example.org"), view.Address);
        Assert.Equal(TabContent.Page, Window.ActiveTab.Content);
    }

    [Fact]
    public void Blocked_address_types_never_reach_the_engine()
    {
        Window.ActiveTab.Open(new Uri("file:///C:/Windows/win.ini"));
        Assert.Empty(Engine.Views);
        Assert.Contains("file:", Window.ActiveTab.Notice);
    }

    [Fact]
    public void Opening_an_internal_page_closes_the_web_page()
    {
        var view = OpenPage("https://example.com/");
        Window.ActiveTab.Open(InternalPages.Address("about"));
        Assert.True(view.IsDisposed);
        Assert.Equal(TabContent.Internal, Window.ActiveTab.Content);
    }

    [Fact]
    public void A_crashed_page_is_discarded_and_reload_opens_a_new_one()
    {
        var crashed = OpenPage("https://example.com/");
        crashed.Raise(new PageNotice(PageNoticeKind.PageCrashed, "stopped", crashed.Address));
        Assert.True(crashed.IsDisposed);
        Assert.Equal(TabContent.Problem, Window.ActiveTab.Content);

        Window.ActiveTab.Reload(false);
        Assert.Equal(2, Engine.Views.Count);
        Assert.Equal(new Uri("https://example.com"), Engine.Views[1].Address);
        Assert.Equal(TabContent.Page, Window.ActiveTab.Content);
    }

    [Fact]
    public void Back_returns_to_the_page_behind_a_rejected_navigation()
    {
        var view = OpenPage("https://example.com/");
        view.Raise(new PageNotice(PageNoticeKind.CertificateRejected, "bad", new Uri("https://bad.example/")));
        Assert.Equal("https://bad.example/", Window.Omnibox.Text);
        Assert.True(Window.ActiveTab.CanGoBack);

        Window.ActiveTab.GoBack();
        Assert.Equal(TabContent.Page, Window.ActiveTab.Content);
        Assert.Equal("https://example.com/", Window.Omnibox.Text);
    }

    [Fact]
    public void Back_and_forward_cross_between_websites_and_own_pages()
    {
        var tab = Window.ActiveTab;
        Assert.False(tab.CanGoBack);
        OpenPage("https://example.com/");
        tab.Open(new Uri("eweb://history"));
        tab.GoBack();
        Assert.Equal((TabContent.Page, "https://example.com/"), (tab.Content, tab.Address.AbsoluteUri));
        // What Chromium remembers comes first.
        Engine.Views[^1].CanGoBack = true;
        tab.GoBack();
        Assert.Equal(TabContent.Page, tab.Content);
        Engine.Views[^1].CanGoBack = false;
        tab.GoBack();
        Assert.Equal("eweb://newtab/", tab.Address.AbsoluteUri);
        Assert.False(tab.CanGoBack);
        tab.GoForward();
        tab.GoForward();
        Assert.Equal("eweb://history/", tab.Address.AbsoluteUri);
        Assert.False(tab.CanGoForward);
        tab.GoBack();
        tab.Open(new Uri("https://other.example/"));
        Assert.False(tab.CanGoForward);
    }

    [Fact]
    public void A_denied_permission_leaves_the_page_visible()
    {
        OpenPage("https://example.com/").Raise(new PageNotice(PageNoticeKind.PermissionDenied, "denied"));
        Assert.Equal(TabContent.Page, Window.ActiveTab.Content);
        Assert.Equal("denied", Window.ActiveTab.Notice);
    }

    [Fact]
    public void A_site_is_reported_once_for_its_popups_which_can_still_be_opened()
    {
        var view = OpenPage("https://films.example/");
        var tab = Window.ActiveTab;
        var popup = new PageNotice(PageNoticeKind.PopupBlocked, "kept", new Uri("https://ads.example/"));
        view.Raise(popup);
        Assert.Equal(("kept", popup.Address), (tab.Notice, tab.BlockedPopup));
        tab.Notice = "";
        Assert.Null(tab.BlockedPopup);
        view.Raise(popup);
        Assert.Equal("", tab.Notice);

        view.Change(new Uri("https://other.example/"));
        view.Raise(popup);
        Assert.Equal("kept", tab.Notice);
        view.Change(new Uri("https://third.example/"));
        Assert.Equal("", tab.Notice);

        view.Raise(popup);
        tab.OpenBlockedPopup();
        Assert.Equal((2, popup.Address), (Window.Tabs.Count, Window.ActiveTab.Address));
        Window.Activate(tab);
        view.Change(new Uri("https://fourth.example/"));
        view.Raise(popup);
        tab.AllowPopups();
        Assert.Equal(PermissionDecision.Allow, tab.Context.Permissions.Check(SitePermission.Popups, "https://fourth.example", false));
    }

    [Fact]
    public void Unloading_frees_the_page_and_activating_brings_it_back()
    {
        var view = OpenPage("https://example.com/");
        var tab = Window.ActiveTab;
        Window.NewTab();
        tab.Unload();
        Assert.True(view.IsDisposed);
        Assert.Equal(new Uri("https://example.com"), tab.Address);

        Window.Activate(tab);
        Assert.Equal(TabContent.Page, tab.Content);
        Assert.Equal(2, Engine.Views.Count);
    }

    [Fact]
    public async Task Visits_are_recorded_except_in_private_windows()
    {
        var hidden = NewWindow(isPrivate: true);
        OpenPage("https://secret.example/", hidden).Change(new Uri("https://secret.example/page"));
        OpenPage("https://example.com/").Change(new Uri("https://example.com/page"));
        IReadOnlyList<HistoryVisit> entries = [];
        for (var i = 0; i < 100 && entries.Count == 0; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            entries = await Context.History.GetVisitsAsync(new HistoryQuery());
        }
        Assert.Equal("https://example.com/page", Assert.Single(entries).Address);
    }
}

public class WindowTests : ShellTest
{
    private string Addresses => string.Join(" ", Window.Tabs.Select(t => t.Address.Host));

    private TabViewModel Add(string host) => Window.NewTab(new Uri($"https://{host}/"));

    [Fact]
    public void Restored_tabs_load_only_when_shown()
    {
        var window = new BrowserWindowViewModel(Context, Shell, false);
        window.Restore(new SavedWindow([new("https://a.example/", "A"), new("https://b.example/", "B") { IsMuted = true, Zoom = 1.5 }, new("https://c.example/", "C")], 1));
        var view = Assert.Single(Engine.Views);
        Assert.Equal("b.example", view.Address!.Host);
        Assert.True(view.IsMuted);
        Assert.Equal(1.5, view.Zoom);
        Assert.Equal("C", window.Tabs[2].Title);

        window.SelectTab(2);
        Assert.Equal(2, Engine.Views.Count);
    }

    [Fact]
    public void State_survives_a_round_trip()
    {
        Add("a.example");
        Window.TogglePin(Window.ActiveTab);
        var state = Window.ToState();
        var copy = new BrowserWindowViewModel(Context, Shell, false);
        copy.Restore(state);
        Assert.Equal(state.Tabs.Select(t => t with { Id = default }), copy.ToState().Tabs.Select(t => t with { Id = default }));
        Assert.Equal(state.ActiveTab, copy.ToState().ActiveTab);
    }

    [Fact]
    public void Closing_returns_to_the_last_used_tab_and_can_be_undone()
    {
        var a = Add("a.example");
        Add("b.example");
        var c = Add("c.example");
        Window.Activate(a);
        Window.Activate(c);
        Window.CloseTab(c);
        Assert.Same(a, Window.ActiveTab);

        Window.ReopenClosed();
        Assert.Equal("newtab a.example b.example c.example", Addresses);
        Assert.Equal("c.example", Window.ActiveTab.Address.Host);
        Assert.False(Window.CanReopen);
    }

    [Fact]
    public void Closed_private_tabs_are_not_remembered()
    {
        var window = NewWindow(isPrivate: true);
        window.CloseTab(window.NewTab(new Uri("https://secret.example/")));
        Assert.Empty(Context.RecentlyClosed.Items);
    }

    [Fact]
    public void Pinned_tabs_stay_in_front_and_survive_bulk_closing()
    {
        Add("a.example");
        var b = Add("b.example");
        Window.TogglePin(b);
        Assert.Equal("b.example newtab a.example", Addresses);
        Window.Move(Window.Tabs[2], 0);
        Assert.Equal("b.example a.example newtab", Addresses);
        Window.CloseOthers(Window.Tabs[2]);
        Assert.Equal("b.example newtab", Addresses);
        Window.TogglePin(b);
        Assert.False(b.IsPinned);
    }

    [Fact]
    public void Bulk_closing_respects_the_side()
    {
        Add("a.example");
        var b = Add("b.example");
        Add("c.example");
        Window.CloseRightOf(b);
        Assert.Equal("newtab a.example b.example", Addresses);
        Window.CloseLeftOf(b);
        Assert.Equal("b.example", Addresses);
    }

    [Fact]
    public void Duplicates_are_closed_but_the_active_one_stays()
    {
        Add("a.example");
        Add("b.example");
        var active = Add("a.example");
        Window.CloseDuplicates();
        Assert.Equal("newtab b.example a.example", Addresses);
        Assert.Same(active, Window.ActiveTab);
    }

    [Fact]
    public void Closing_the_last_tab_opens_a_new_tab_instead_of_closing_the_window()
    {
        Window.CloseTab(Window.ActiveTab);
        Assert.DoesNotContain(Window, Shell.Closed);
        Assert.Equal("newtab", Addresses);

        Context.Settings.Set(BrowserSettings.CloseWindowWithLastTab, true);
        OpenPage("https://a.example/");
        Window.CloseTab(Window.ActiveTab);
        Assert.DoesNotContain(Window, Shell.Closed);
        Assert.Equal("newtab", Addresses);
    }

    [Fact]
    public void A_moved_tab_keeps_its_page()
    {
        var view = OpenPage("https://a.example/");
        var tab = Window.ActiveTab;
        Window.NewTab();
        var target = NewWindow();
        Window.Release(tab);
        target.Adopt(tab, 0);
        Assert.False(view.IsDisposed);
        Assert.Single(Engine.Views);
        Assert.Same(tab, target.ActiveTab);
        Assert.Same(target, tab.Owner);
        Assert.DoesNotContain(tab, Window.Tabs);
    }

    [Fact]
    public void Tabs_cannot_cross_private_browsing_or_profiles()
    {
        var tab = Window.ActiveTab;
        Assert.False(NewWindow(isPrivate: true).CanAdopt(tab));
        Assert.False(NewWindow(context: CreateContext()).CanAdopt(tab));
        Assert.Throws<InvalidOperationException>(() => NewWindow(isPrivate: true).Adopt(tab, 0));
    }

    [Fact]
    public void Pages_opened_by_a_page_sit_next_to_it_and_may_close_themselves()
    {
        var opener = OpenPage("https://a.example/");
        Window.NewTab(activate: false);
        var popup = new FakeView(new Uri("https://popup.example/"), false);
        opener.OpenPage(popup);
        Assert.Equal("a.example popup.example newtab", Addresses);
        popup.CloseItself();
        Assert.True(popup.IsDisposed);
        Assert.Equal("a.example newtab", Addresses);
    }

    [Fact]
    public void Zoom_moves_through_fixed_steps()
    {
        OpenPage("https://a.example/");
        Window.ChangeZoom(1);
        Window.ChangeZoom(1);
        Assert.Equal(1.25, Window.ActiveTab.Zoom);
        Window.ChangeZoom(-1);
        Assert.Equal(1.1, Window.ActiveTab.Zoom);
    }
}

public class OmniboxTests : ShellTest
{
    [Fact]
    public void Page_changes_do_not_overwrite_an_address_being_typed()
    {
        var view = OpenPage("https://example.com/");
        Window.Omnibox.BeginEditing();
        Window.Omnibox.Text = "half typed";
        view.Change(new Uri("https://example.com/next"));
        Assert.Equal("half typed", Window.Omnibox.Text);

        Window.Omnibox.ShowAddress();
        Assert.Equal("https://example.com/next", Window.Omnibox.Text);
    }

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("cats and dogs", "https://duckduckgo.com/?q=cats%20and%20dogs")]
    [InlineData("g cats", "https://www.google.com/search?q=cats")]
    public void Submitting_opens_an_address_or_a_search(string text, string expected)
    {
        Window.Omnibox.Text = text;
        Window.Omnibox.Submit(null, inNewTab: false);
        Assert.Equal(expected, Window.ActiveTab.Address.AbsoluteUri);
    }

    [Fact]
    public async Task Text_is_only_sent_out_with_permission_and_never_from_private_windows()
    {
        Suggestions.Answer = ["cats and dogs"];
        await Window.Omnibox.SuggestAsync("cats");
        Assert.Empty(Suggestions.Asked);

        Context.Settings.Set(BrowserSettings.RemoteSuggestions, true);
        await NewWindow(isPrivate: true).Omnibox.SuggestAsync("cats");
        await Window.Omnibox.SuggestAsync("intranet.example/secret");
        await Window.Omnibox.SuggestAsync("@history cats");
        Assert.Empty(Suggestions.Asked);

        await Window.Omnibox.SuggestAsync("cats");
        Assert.Equal(["cats"], Suggestions.Asked);
        Assert.Contains(Window.Omnibox.Suggestions, s => s.Title == "cats and dogs");
    }

    [Fact]
    public async Task Suggestions_cover_calculations_history_and_open_tabs()
    {
        await Window.Omnibox.SuggestAsync("2*(3+4)");
        Assert.Equal("= 14", Window.Omnibox.Suggestions[0].Title);

        await Context.History.RecordVisitAsync(new Uri("https://www.github.com/"), "GitHub");
        var view = OpenPage("https://gitlab.com/");
        view.Title = "GitLab";
        view.Change(view.Address!);
        Window.NewTab();
        await Window.Omnibox.SuggestAsync("git");
        Assert.Contains(Window.Omnibox.Suggestions, s => s.Title == "GitLab" && s.Detail.StartsWith("Switch"));
        Assert.Contains(Window.Omnibox.Suggestions, s => s.Title == "GitHub");
        Assert.Equal("github.com", Window.Omnibox.Complete("git"));
        Assert.Null(Window.Omnibox.Complete("git hub"));
    }

    [Fact]
    public async Task At_commands_are_listed_and_searchable()
    {
        await Window.Omnibox.SuggestAsync("@se");
        Assert.Equal("@settings", Assert.Single(Window.Omnibox.Suggestions).Title);
        await Window.Omnibox.SuggestAsync("@settings position of the side panel");
        Window.Omnibox.Submit(Window.Omnibox.Suggestions[0], false);
        var settings = Assert.IsType<UI.Pages.SettingsViewModel>(Window.ActiveTab.Element);
        Assert.Equal(BrowserSettings.SidePanelPosition, Assert.Single(settings.Items, i => i.IsHighlighted).Definition);
    }

    [Theory]
    [InlineData("https://www.example.com/", false, "", "example.com", "")]
    [InlineData("https://www.example.com/", true, "https://", "www.example.com", "/")]
    [InlineData("http://example.com:8080/a?b=1#c", false, "", "example.com", ":8080/a?b=1#c")]
    [InlineData("https://www.com/", false, "", "www.com", "")]
    [InlineData("eweb://settings", false, "eweb://", "settings", "")]
    public void The_site_stands_out_in_the_address(string address, bool full, string prefix, string host, string suffix) =>
        Assert.Equal(new AddressDisplay(prefix, host, suffix, false), AddressDisplay.From(new Uri(address), full));

    [Fact]
    public void Direction_tricks_and_look_alikes_are_made_visible()
    {
        Assert.DoesNotContain('\u202E', AddressDisplay.From(new Uri("https://example.com/%E2%80%AEgpj.exe"), false).Suffix);
        var fake = AddressDisplay.From(new Uri("https://раураl.com/"), false);
        Assert.True(fake.IsSuspicious);
        Assert.StartsWith("xn--", fake.Host);
    }

    [Theory]
    [InlineData("""["q",["a","b"]]""", "a|b")]
    [InlineData("""["q",["a",5,"x\u0000"],[]]""", "a")]
    [InlineData("""{"q":1}""", "")]
    [InlineData("not json", "")]
    public void Suggestion_answers_are_untrusted(string json, string expected) => Assert.Equal(expected, string.Join('|', SuggestionClient.Parse(json)));
}

public class SettingsPageTests : ShellTest
{
    private UI.Pages.SettingsViewModel Open()
    {
        Window.OpenInternal("settings");
        return (UI.Pages.SettingsViewModel)Window.ActiveTab.Element!;
    }

    [Fact]
    public void Every_setting_belongs_to_a_category_on_the_page()
    {
        var shown = Open().Categories.Select(c => c.Name).ToHashSet();
        Assert.All(BrowserSettings.All, s => Assert.Contains(s.Category, shown));
        Assert.All(BrowserSettings.All, s => Assert.False(string.IsNullOrWhiteSpace(s.Title) || string.IsNullOrWhiteSpace(s.Description)));
    }

    [Fact]
    public void Values_are_validated_stored_and_reset()
    {
        var page = Open();
        page.Reveal(BrowserSettings.HomePage);
        var item = page.Items.Single(i => i.Definition == BrowserSettings.HomePage);
        item.Value = "javascript:alert(1)";
        Assert.NotEmpty(item.Error);
        Assert.False(item.IsModified);

        item.Value = " example.com ";
        Assert.Empty(item.Error);
        Assert.Equal("example.com", Context.Settings.Get(BrowserSettings.HomePage));
        Assert.True(item.IsModified);
        item.ResetCommand.Execute(null);
        Assert.False(item.IsModified);
    }

    [Fact]
    public void Search_uses_aliases_and_finds_hidden_levels()
    {
        var page = Open();
        page.Select(BrowserSettings.Appearance);
        Assert.DoesNotContain(page.Items, i => i.Definition == BrowserSettings.ShowStatusBar);
        Assert.NotEmpty(page.HiddenNote);
        page.Query = "chromium sandbox";
        Assert.Equal(BrowserSettings.ShowStatusBar, page.Items[0].Definition);
        page.Query = "";
        page.Level = SettingLevel.Advanced;
        page.Select(BrowserSettings.Appearance);
        Assert.Contains(page.Items, i => i.Definition == BrowserSettings.ShowStatusBar);
    }
}

public class CommandTests : ShellTest
{
    [Fact]
    public void No_two_commands_share_a_shortcut() =>
        Assert.DoesNotContain(BrowserCommands.All.SelectMany(c => c.Shortcuts).GroupBy(s => s), g => g.Count() > 1);

    [Theory]
    [InlineData("Ctrl+Shift+P", Key.P, ModifierKeys.Control | ModifierKeys.Shift)]
    [InlineData("F5", Key.F5, ModifierKeys.None)]
    [InlineData("Ctrl+9", Key.D9, ModifierKeys.Control)]
    [InlineData("Alt+Left", Key.Left, ModifierKeys.Alt)]
    [InlineData("Ctrl+,", Key.OemComma, ModifierKeys.Control)]
    public void Shortcuts_read_back_as_written(string text, Key key, ModifierKeys modifiers)
    {
        Assert.Equal(new Shortcut(key, modifiers), Shortcut.Parse(text));
        Assert.Equal(text, Shortcut.Parse(text).ToString());
    }

    [Theory]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+X")]
    [InlineData("Ctrl+12")]
    public void Nonsense_shortcuts_are_refused(string text) => Assert.Null(Shortcut.TryParse(text));

    [Fact]
    public void The_palette_finds_commands_by_any_word_order()
    {
        Window.Palette.Open("private new");
        Assert.Contains(Window.Palette.Items, i => i.Title == "New private window");
        Window.Palette.Run(Window.Palette.Items[0]);
        Assert.True(Shell.Opened.Single().IsPrivate);
        Assert.False(Window.Palette.IsOpen);
    }

    [Fact]
    public void Page_commands_are_unavailable_without_a_page()
    {
        Assert.False(Window.RunCommand.CanExecute("page.find"));
        OpenPage("https://example.com/");
        Assert.True(Window.RunCommand.CanExecute("page.find"));
    }
}
