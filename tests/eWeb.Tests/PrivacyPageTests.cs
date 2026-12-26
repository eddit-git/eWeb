using eWeb.Core;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public class PrivacyPageTests : ShellTest
{
    private static readonly BlockedRequest Ad = new(new Uri("https://ads.example/a.js"), ResourceKind.Script, BlockCategory.Advertising, "||ads.example^", "Test");

    private T Open<T>(string page) where T : class
    {
        Window.OpenInternal(page);
        return Assert.IsType<T>(Window.ActiveTab.Element);
    }

    [Fact]
    public async Task The_dashboard_shows_every_day_and_only_recorded_numbers()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        Shield.Statistics = new([new(today, BlockCategory.Advertising, 30, 2048), new(today, BlockCategory.Tracking, 10, 0), new(today.AddDays(-2), BlockCategory.Malware, 10, 0)], [new("shop.example", 50)], [new("ads.example", 30), new("spy.example", 15)]);
        var page = Open<PrivacyViewModel>("privacy");
        await page.Refresh();

        Assert.Equal(("50", "30", "10", "10", "2 KB"), (page.Requests, page.Ads, page.Trackers, page.Others, page.Saved));
        Assert.Equal([0, 0, 0, 0, 0.25, 0, 1], page.Timeline.Select(b => b.Share));
        Assert.Equal([1, 0.5], page.Hosts.Select(b => b.Share));
        Assert.True(page.HasData);

        page.Days = PrivacyViewModel.Periods[0];
        Assert.False(page.ShowTimeline);
    }

    [Fact]
    public async Task An_empty_dashboard_says_so()
    {
        var page = Open<PrivacyViewModel>("privacy");
        await page.Refresh();
        Assert.False(page.HasData);
        Assert.Equal("0", page.Requests);
        Assert.All(page.Timeline, b => Assert.Equal(0, b.Share));
        Assert.Contains("No filter list", page.ListStatus);
    }

    [Fact]
    public void The_menu_describes_the_active_site_and_changes_its_level()
    {
        var view = OpenPage("https://www.shop.example/");
        view.Blocked.AddRange([Ad, Ad]);
        view.Change(new Uri("https://www.shop.example/"));
        Assert.Equal(2, Window.ActiveTab.BlockedCount);
        Window.Shield.Refresh();
        Assert.Equal("shop.example", Window.Shield.Site);
        Assert.Equal(new BlockedHost("ads.example", "Ad", 2), Assert.Single(Window.Shield.Hosts));
        Assert.Empty(Shield.Sites);

        Window.Shield.Level = ProtectionLevel.Strict;
        Assert.Equal(ProtectionLevel.Strict, Shield.Sites["shop.example"]);
        Assert.Equal(ProtectionLevel.Strict, Window.Shield.Level);
        Window.Shield.Level = "Default";
        Assert.Empty(Shield.Sites);
    }

    [Fact]
    public void The_menu_never_changes_a_site_by_just_opening()
    {
        Shield.Sites["a.example"] = ProtectionLevel.Disabled;
        OpenPage("https://a.example/");
        Window.Shield.Refresh();
        OpenPage("https://b.example/");
        Window.Shield.Refresh();
        Assert.Equal("Default", Window.Shield.Level);
        Window.OpenInternal("about");
        Window.Shield.Refresh();
        Assert.False(Window.Shield.IsWebPage);
        Assert.Equal("a.example", Assert.Single(Shield.Sites).Key);
    }

    [Fact]
    public async Task Sites_are_added_by_name_or_address()
    {
        var page = Open<ShieldViewModel>("shield");
        page.Site = "https://www.news.example/story?id=1";
        await page.AddSiteCommand.ExecuteAsync(null);
        Assert.Equal("news.example", Assert.Single(page.Sites).Host);
        page.Site = "not a site";
        await page.AddSiteCommand.ExecuteAsync(null);
        Assert.NotEmpty(page.SiteError);
        Assert.Single(page.Sites);
        await page.RemoveSiteCommand.ExecuteAsync(page.Sites[0]);
        Assert.Empty(page.Sites);
    }
}