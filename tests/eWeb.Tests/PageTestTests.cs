using eWeb.Chromium;
using eWeb.Core;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public sealed class PageTestTests : ShellTest
{
    [Fact]
    public void The_bar_changes_the_active_tab_only_and_closing_ends_every_test()
    {
        var first = OpenPage("https://a.example");
        var tab = Window.ActiveTab;
        var bar = Window.Tests;
        bar.ToggleCommand.Execute(null);
        bar.Device = TestBarViewModel.Devices.First(d => d.Device?.Name == "Phone");
        Assert.Equal((390, 844, true), (first.Test.Width, first.Test.Height, first.Test.IsMobile));
        Assert.Equal(("390", "844", true, true), (bar.Width, bar.Height, bar.IsMobile, bar.HasSize));
        bar.RotateCommand.Execute(null);
        Assert.Equal((844, 390), (first.Test.Width, first.Test.Height));
        (bar.Width, bar.Height) = ("500", "20");
        bar.UseSizeCommand.Execute(null);
        Assert.Equal("844", bar.Width);
        (bar.Width, bar.Height) = ("500", "600");
        bar.UseSizeCommand.Execute(null);
        Assert.Equal(("Own size", 500), (bar.Device.Label, first.Test.Width));
        bar.Speed = NetworkSpeed.All[2];
        bar.Slowdown = TestBarViewModel.Slowdowns[2];
        bar.SkipsCache = true;
        bar.Blocked = "*.js\nads.example";
        bar.UseBlockedCommand.Execute(null);
        Assert.Equal((4, true, "Slow 4G"), (first.Test.Slowdown, first.Test.SkipsCache, first.Test.Speed.Name));
        Assert.Equal(["*.js", "*ads.example*"], first.Test.BlockedPatterns);
        Assert.Equal("2 blocked", bar.BlockedText);

        Window.NewTab();
        Assert.Equal((false, "", "Full speed"), (bar.HasSize, bar.Blocked, bar.Speed.Name));
        Window.Activate(tab);
        Assert.Equal("500", bar.Width);
        bar.ToggleCommand.Execute(null);
        Assert.Equal(PageTest.None, first.Test);
    }

    [Theory]
    [InlineData(400, 800, 800, 800, 1)]
    [InlineData(400, 800, 800, 400, 0.5)]
    [InlineData(0, 0, 800, 400, 1)]
    public void Large_devices_shrink(int width, int height, double space, double tall, double expected) => Assert.Equal(expected, new PageTest { Width = width, Height = height }.GetScale(space, tall));

    [Fact]
    public void The_name_of_a_phone_comes_from_the_engine() => Assert.Equal("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/1.0.0.0 Mobile Safari/537.36",
        TestAgent.ToMobile("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/1.0.0.0 Safari/537.36"));

    [Fact]
    public async Task The_source_opens_in_its_own_tab()
    {
        var view = OpenPage("https://a.example");
        view.Source = "<html>\n<p>One</p>\n" + new string('x', 900) + "\n<p>Two</p>";
        await Window.ShowSourceAsync();
        var page = Assert.IsType<SourceViewModel>(Window.ActiveTab.Element);
        Assert.Equal(["1", "2", "3", "", "", "4"], page.Lines.Select(l => l.Number));
        page.Query = "<p>";
        Assert.Equal(("<p>One</p>", "1 of 2"), (page.Selected!.Text, page.Found));
        page.NextCommand.Execute(null);
        Assert.Equal("2 of 2", page.Found);
        page.NextCommand.Execute(null);
        Assert.Equal("1 of 2", page.Found);
    }

    [Fact]
    public void Dangerous_switches_need_a_yes()
    {
        var item = new SettingItem(BrowserSettings.RemoteDebugging, Context, Dialogs);
        Dialogs.Confirmations.Enqueue(false);
        item.Value = true;
        Assert.Equal(false, item.Value);
        Dialogs.Confirmations.Enqueue(true);
        item.Value = true;
        Assert.Equal(true, item.Value);
        item.Value = false;
        Assert.Equal(false, item.Value);
    }
}