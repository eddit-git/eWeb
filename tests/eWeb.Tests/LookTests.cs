using System.IO;
using System.Windows;
using eWeb.Core;
using eWeb.Storage;
using eWeb.UI.Controls;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public sealed class ThemeTests
{
    public static TheoryData<string> BuiltIn => [.. Themes.BuiltIn.Select(t => t.Id)];

    [Theory, MemberData(nameof(BuiltIn))]
    public void Built_in_themes_are_easy_to_read(string id) => Assert.Empty(ThemesViewModel.GetWarnings(Themes.BuiltIn.First(t => t.Id == id)));

    [Fact]
    public void Contrast_follows_the_definition_of_the_wcag()
    {
        Assert.Equal(21, Theme.Contrast("#000000", "#FFFFFF"), 1);
        Assert.Equal(1, Theme.Contrast("#336699", "#336699"), 3);
        Assert.Equal(4.54, Theme.Contrast("#767676", "#FFFFFF"), 2);
    }

    [Fact]
    public void A_theme_survives_its_file()
    {
        var theme = Themes.BuiltIn[0] with { Id = "mine", Name = "Mine" };
        theme = theme.With(ThemeColor.Text, "#FAFAFA");
        var copy = ThemeFile.Read(ThemeFile.Write(theme));
        Assert.Equal((theme.Id, theme.Name, theme.IsDark, theme.Font), (copy.Id, copy.Name, copy.IsDark, copy.Font));
        Assert.Equal("#FAFAFA", copy.Get(ThemeColor.Text));
        Assert.Equal(theme.Colors.Count, copy.Colors.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"format\":\"something\"}")]
    [InlineData("{\"format\":\"eweb-theme\",\"version\":99}")]
    [InlineData("{\"format\":\"eweb-theme\",\"version\":1}")]
    public void Other_files_are_refused(string text) => Assert.Throws<FormatException>(() => ThemeFile.Read(text));
}

public sealed class ThemePageTests : ShellTest
{
    private ISettingsService Settings => Context.Settings;

    private ThemesViewModel OpenPage()
    {
        Window.OpenInternal("themes");
        return Assert.IsType<ThemesViewModel>(Window.ActiveTab.Element);
    }

    [Fact]
    public void Editing_a_built_in_theme_makes_a_copy()
    {
        var page = OpenPage();
        var original = page.Cards.First(c => c.Theme.Id == "nord");
        page.EditCommand.Execute(original);
        page.Groups.SelectMany(g => g.Rows).First(r => r.Color == ThemeColor.Text).Value = "#FFFFFF";
        page.Name = "Northern";
        page.SaveCommand.Execute(null);
        Assert.False(page.IsEditing);
        var own = Assert.Single(page.Cards, c => c.IsOwn);
        Assert.Equal(("Northern", "#FFFFFF"), (own.Name, own.Theme.Get(ThemeColor.Text)));
        Assert.Equal(own.Theme.Id, Settings.Get(BrowserSettings.Theme));
        Assert.NotEqual("#FFFFFF", page.Cards.First(c => c.Theme.Id == "nord").Theme.Get(ThemeColor.Text));
    }

    [Fact]
    public void Cancelling_keeps_nothing()
    {
        var page = OpenPage();
        page.EditCommand.Execute(page.Cards[0]);
        page.Name = "Never";
        page.CancelCommand.Execute(null);
        Assert.DoesNotContain(page.Cards, c => c.IsOwn);
    }

    [Fact]
    public async Task A_theme_is_exported_imported_and_deleted()
    {
        var page = OpenPage();
        page.EditCommand.Execute(page.Cards[0]);
        page.Name = "Mine";
        page.SaveCommand.Execute(null);
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            Dialogs.Files.Enqueue(file);
            await page.ExportCommand.ExecuteAsync(page.Cards.First(c => c.IsOwn));
            Dialogs.Files.Enqueue(file);
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Equal(2, page.Cards.Count(c => c.IsOwn));

            await File.WriteAllTextAsync(file, "{}", TestContext.Current.CancellationToken);
            Dialogs.Files.Enqueue(file);
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Single(Dialogs.Informed);
        }
        finally { File.Delete(file); }
        Dialogs.Confirmations.Enqueue(true);
        page.DeleteCommand.Execute(page.Cards.First(c => c.Name == "Mine"));
        Assert.DoesNotContain(page.Cards, c => c.Name == "Mine");
    }

    [Fact]
    public void The_second_theme_is_used_by_day()
    {
        Settings.Set(BrowserSettings.Theme, "dracula");
        Settings.Set(BrowserSettings.ThemeMode, ThemeSwitching.Schedule);
        Assert.Equal("minimal-light", Themes.GetCurrent(Settings, TimeSpan.FromHours(12), isWindowsLight: false).Id);
        Assert.Equal("dracula", Themes.GetCurrent(Settings, TimeSpan.FromHours(3), isWindowsLight: true).Id);
        Settings.Set(BrowserSettings.ThemeMode, ThemeSwitching.Windows);
        Assert.Equal("minimal-light", Themes.GetCurrent(Settings, TimeSpan.FromHours(3), isWindowsLight: true).Id);
        Assert.True(Themes.IsDay(1, 20, 2));
        Assert.False(Themes.IsDay(12, 20, 2));
    }
}

public sealed class LayoutTests : ShellTest
{
    private ISettingsService Settings => Context.Settings;
    private LayoutViewModel OpenPage()
    {
        Window.OpenInternal("layout");
        return Assert.IsType<LayoutViewModel>(Window.ActiveTab.Element);
    }

    [Fact]
    public void Every_built_in_layout_can_be_used_and_is_recognized()
    {
        foreach (var layout in Layouts.BuiltIn)
        {
            Layouts.Apply(Settings, layout);
            Assert.True(Layouts.IsApplied(Settings, layout), layout.Name);
            // Nothing in it is unknown to this version.
            var text = Settings.Get(BrowserSettings.Toolbar);
            Assert.Equal(text, ToolbarItems.Write(ToolbarItems.Parse(text)));
        }
        Layouts.Apply(Settings, Layouts.BuiltIn[0]);
        Assert.All(Layouts.Parts, p => Assert.Equal(p.DefaultValue, Settings.GetValue(p)));
    }

    [Theory]
    [InlineData("page.back,address")]
    [InlineData("page.back,menu")]
    [InlineData("address,menu,menu")]
    [InlineData("")]
    public void A_toolbar_always_has_the_address_and_the_menu(string value) => Assert.False(Layouts.IsToolbar(value));

    [Fact]
    public void A_file_changes_only_the_layout()
    {
        var layout = LayoutFile.Read("""{"format":"eweb-layout","version":1,"layout":{"name":"X","values":{"appearance.tabPosition":"Left","layout.toolbar":"address","general.homePage":"https://evil.example"}}}""");
        Assert.DoesNotContain(layout.Values.Keys, k => !Layouts.Parts.Contains(k));
        Assert.DoesNotContain(BrowserSettings.Toolbar, layout.Values.Keys);
        Assert.Throws<FormatException>(() => LayoutFile.Read("{}"));
        Assert.Throws<FormatException>(() => LayoutFile.Read("not json"));
    }

    [Fact]
    public void A_layout_survives_its_file()
    {
        foreach (var layout in Layouts.BuiltIn)
        {
            var copy = LayoutFile.Read(LayoutFile.Write(layout));
            Assert.Equal(layout.Values.OrderBy(v => v.Key.Key), copy.Values.OrderBy(v => v.Key.Key));
        }
    }

    [Fact]
    public void Buttons_can_be_placed_moved_and_removed()
    {
        var page = OpenPage();
        var home = ToolbarItems.Find("page.home")!;
        page.Place(home, 1);
        Assert.Equal(home, page.Toolbar[1]);
        page.MoveBy(home, 1);
        Assert.Equal(home, page.Toolbar[2]);
        page.Place(home, page.Toolbar.Count);
        Assert.Equal(home, page.Toolbar[^1]);
        page.Place(home, 0);
        Assert.Equal(home, page.Toolbar[0]);
        Assert.DoesNotContain(home, page.Unused);
        page.Remove(home);
        Assert.DoesNotContain(home, page.Toolbar);
        page.Remove(ToolbarItems.Find(ToolbarItems.Menu)!);
        Assert.Contains(page.Toolbar, i => i.Id == ToolbarItems.Menu);
    }

    [Fact]
    public void Dropping_a_bar_changes_its_setting()
    {
        var page = OpenPage();
        page.MoveCommand.Execute((WindowPart.Tabs, WindowEdge.Right));
        page.MoveCommand.Execute((WindowPart.Toolbar, WindowEdge.Bottom));
        page.MoveCommand.Execute((WindowPart.SidePanel, WindowEdge.Right));
        Assert.Equal(TabPosition.Right, Settings.Get(BrowserSettings.TabPosition));
        Assert.Equal(EdgePosition.Bottom, Settings.Get(BrowserSettings.ToolbarPosition));
        Assert.Equal(PanelSide.Right, Settings.Get(BrowserSettings.SidePanelPosition));
        Assert.Equal(TabPosition.Right, LayoutMap.Get(page.Current, BrowserSettings.TabPosition));
    }

    [Fact]
    public void The_drawing_fills_the_window_without_overlaps()
    {
        var size = new Size(1000, 600);
        foreach (var layout in Layouts.BuiltIn)
        {
            var parts = LayoutMap.Arrange(layout, size);
            for (var i = 0; i < parts.Count; i++)
                for (var j = i + 1; j < parts.Count; j++)
                {
                    var both = Rect.Intersect(parts[i].Area, parts[j].Area);
                    Assert.True(both.IsEmpty || both.Width * both.Height < 0.01, $"{layout.Name}: {parts[i].Part} and {parts[j].Part}");
                }
        }
        Assert.Equal(WindowEdge.Left, LayoutMap.FindEdge(WindowPart.Tabs, new Point(20, 300), size));
        Assert.Equal(WindowEdge.Bottom, LayoutMap.FindEdge(WindowPart.Toolbar, new Point(20, 400), size));
        Assert.Null(LayoutMap.FindEdge(WindowPart.Page, new Point(20, 400), size));
    }

    [Fact]
    public async Task Own_layouts_are_saved_exported_imported_and_deleted()
    {
        var page = OpenPage();
        Settings.Set(BrowserSettings.TabPosition, TabPosition.Left);
        Dialogs.Texts.Enqueue("Side");
        page.SaveCommand.Execute(null);
        var own = Assert.Single(page.Cards, c => c.IsOwn);
        Assert.True(own.IsUsed);

        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            Dialogs.Files.Enqueue(file);
            await page.ExportCommand.ExecuteAsync(own);
            Dialogs.Files.Enqueue(file);
            await page.ImportCommand.ExecuteAsync(null);
            Assert.Equal(["Side", "Side 2"], page.Cards.Where(c => c.IsOwn).Select(c => c.Name));
        }
        finally { File.Delete(file); }

        page.ResetCommand.Execute(null);
        Assert.Equal(TabPosition.Top, Settings.Get(BrowserSettings.TabPosition));
        Dialogs.Confirmations.Enqueue(true);
        page.DeleteCommand.Execute(page.Cards.First(c => c.Name == "Side"));
        Assert.Equal("Side 2", Assert.Single(page.Cards, c => c.IsOwn).Name);
    }

    [Fact]
    public void Pictures_never_replace_a_file()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var first = BrowserWindowViewModel.GetFreePath(folder, "a/b: c?", ".png");
            Assert.Equal("ab c.png", Path.GetFileName(first));
            File.WriteAllText(first, "");
            Assert.Equal("ab c (2).png", Path.GetFileName(BrowserWindowViewModel.GetFreePath(folder, "a/b: c?", ".png")));
            Assert.Equal("Page.pdf", Path.GetFileName(BrowserWindowViewModel.GetFreePath(folder, "???", ".pdf")));
        }
        finally { Directory.Delete(folder, true); }
    }
}

public sealed class SidePanelListTests : ShellTest
{
    [Fact]
    public async Task Notes_are_written_down_and_empty_ones_disappear()
    {
        using var notes = new NotesViewModel(Context.Notes, Dialogs) { Pause = () => Task.CompletedTask };
        await notes.AddAsync();
        notes.Text = "Milk\nEggs";
        await notes.CloseAsync();
        Assert.Equal("Milk", Assert.Single(notes.Items).Title);
        await notes.AddAsync();
        await notes.CloseAsync();
        Assert.Single(notes.Items);

        var store = new NoteStore(Database, Time);
        await store.StartAsync();
        Assert.Equal("Milk\nEggs", Assert.Single(store.All).Text);

        Dialogs.Confirmations.Enqueue(false);
        await notes.DeleteAsync(notes.Items[0]);
        Assert.Single(notes.Items);
    }

    [Fact]
    public async Task Looks_of_sites_are_kept_until_there_is_nothing_in_them()
    {
        await Context.SiteLooks.SetAsync(new SiteLook("a.example", SiteDarkness.Darkened, "body{}"));
        var store = new SiteLookStore(Database);
        await store.StartAsync();
        Assert.Equal(new SiteLook("a.example", SiteDarkness.Darkened, "body{}"), store.Find("a.example"));
        await store.SetAsync(new SiteLook("a.example", SiteDarkness.General, ""));
        Assert.Null(store.Find("a.example"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(new SiteLook("a.example", SiteDarkness.General, new string('x', SiteLook.MaxCss + 1))));
    }

    [Fact]
    public async Task The_panel_shows_only_chosen_lists_and_follows_the_tabs()
    {
        Context.Settings.Set(BrowserSettings.SideSections, "tabs,notes");
        Assert.Equal(["tabs", "notes"], Window.Side.Sections.Select(s => s.Name));
        Window.Side.Toggle("tabs");
        await Window.Side.Loaded;
        Assert.Single(Window.Side.Entries);
        Window.NewTab(new Uri("https://b.example"));
        await Window.Side.Loaded;
        Assert.Equal(2, Window.Side.Entries.Count);
        Window.Side.Open(Window.Side.Entries[0], inNewTab: false);
        Assert.Equal(Window.Tabs[0], Window.ActiveTab);

        Window.Side.Section = Window.Side.Sections[1];
        Assert.NotNull(Window.Side.Notes);
        Assert.False(Window.Side.ShowsList);
    }

    [Fact]
    public async Task Websites_open_inside_the_panel()
    {
        Window.ActiveTab.Open(new Uri("https://chat.example/"));
        Window.Side.Toggle("panels");
        Window.Side.AddPanelCommand.Execute(null);
        Window.Side.AddPanelCommand.Execute(null);
        await Window.Side.Loaded;
        var entry = Assert.Single(Window.Side.Entries);
        var views = Engine.Views.Count;
        Window.Side.Open(entry, inNewTab: false);
        Assert.Equal(views + 1, Engine.Views.Count);
        Assert.NotNull(Window.Side.Panel);
        Window.Side.ClosePanelCommand.Execute(null);
        Assert.True(Window.Side.ShowsList);
        Window.Side.RemovePanel(entry.Address!);
        Assert.Empty(WebPanels.Get(Context.Settings));
    }

    [Theory]
    [InlineData("[{\"Name\":\"x\",\"Address\":\"file:///c:/\"}]")]
    [InlineData("[{\"Name\":\"\",\"Address\":\"https://a.example\"}]")]
    [InlineData("oops")]
    public void Only_websites_can_be_panels(string text) => Assert.Null(WebPanels.Read(text));
}