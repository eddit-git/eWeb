using System.IO;
using System.Net;
using System.Net.Http;
using eWeb.Core;
using eWeb.Privacy;
using eWeb.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

/// <summary>Answers downloads from memory and remembers what was asked.</summary>
internal sealed class FakeNetwork : HttpMessageHandler
{
    public Dictionary<string, string> Files { get; } = [];
    public List<HttpRequestMessage> Requests { get; } = [];
    public HttpStatusCode? Failure { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests) Requests.Add(request);
        if (Failure is { } failure) return Task.FromResult(new HttpResponseMessage(failure) { RequestMessage = request });
        if (!Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var text)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        var tag = $"\"{text.GetHashCode(StringComparison.Ordinal)}\"";
        if (request.Headers.IfNoneMatch.Any(t => t.Tag == tag)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified) { RequestMessage = request });
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text), RequestMessage = request };
        response.Headers.ETag = new(tag);
        return Task.FromResult(response);
    }
}

public sealed class ShieldTests : DatabaseTest
{
    private const string EasyList = "https://easylist.to/easylist/easylist.txt";
    private static readonly Uri Page = new("https://www.news.example/story");
    private static readonly Uri Ad = new("https://ads.example/x.js");

    private readonly FakeNetwork _network = new() { Files = { [EasyList] = "! Expires: 2 days\n||ads.example^\n##.ad" } };
    private FilterLibrary? _library;
    private SettingsService? _settings;

    private FilterLibrary Library => _library ??= new(Paths, new HttpClient(_network), Time, NullLogger<FilterLibrary>.Instance);
    private SettingsService Settings => _settings ??= NewSettings();

    private async Task<PrivacyShield> StartAsync(bool update = true)
    {
        Settings.Set(BrowserSettings.UpdateFilters, false);
        var shield = new PrivacyShield(new ShieldStore(Database, Time), Settings, Library, Time, NullLogger<PrivacyShield>.Instance) { Language = "en" };
        await shield.StartAsync();
        if (update) await shield.UpdateListsAsync(onlyOutdated: true);
        return shield;
    }

    [Fact]
    public async Task Downloaded_rules_are_used_and_survive_a_restart()
    {
        await using (var shield = await StartAsync())
        {
            Assert.Equal("EasyList", shield.Check(Ad, ResourceKind.Script, Page)?.ListName);
            var status = shield.Lists.Single(l => l.List.Id == "easylist");
            Assert.Equal((FilterListState.Ready, 2, 0), (status.State, status.Rules, status.Unsupported));
            // The others do not exist on this network, and say so.
            Assert.Equal(FilterListState.Failed, shield.Lists.Single(l => l.List.Id == "easyprivacy").State);
        }
        var before = _network.Requests.Count;
        await using var restarted = await StartAsync(update: false);
        Assert.NotNull(restarted.Check(Ad, ResourceKind.Script, Page));
        Assert.Equal(before, _network.Requests.Count);
    }

    [Fact]
    public async Task Lists_are_fetched_again_only_when_they_expire_and_keep_working_when_the_server_fails()
    {
        await using var shield = await StartAsync();
        int Asked() => _network.Requests.Count(r => r.RequestUri!.AbsoluteUri == EasyList);
        Assert.Equal(1, Asked());
        await shield.UpdateListsAsync(onlyOutdated: true);
        Assert.Equal(1, Asked());

        Time.Now += TimeSpan.FromDays(2);
        await shield.UpdateListsAsync(onlyOutdated: true);
        Assert.Equal(2, Asked());
        Assert.NotEmpty(_network.Requests.Last(r => r.RequestUri!.AbsoluteUri == EasyList).Headers.IfNoneMatch);

        Time.Now += TimeSpan.FromDays(2);
        _network.Failure = HttpStatusCode.ServiceUnavailable;
        await shield.UpdateListsAsync(onlyOutdated: true);
        Assert.Equal("The server answered 503.", shield.Lists.Single(l => l.List.Id == "easylist").Error);
        Assert.NotNull(shield.Check(Ad, ResourceKind.Script, Page));
    }

    [Fact]
    public async Task A_web_page_instead_of_a_list_does_not_replace_it()
    {
        await using var shield = await StartAsync();
        _network.Files[EasyList] = "<!DOCTYPE html><p>Sign in to the hotel network</p>";
        await shield.UpdateListsAsync(onlyOutdated: false);
        Assert.NotNull(shield.Check(Ad, ResourceKind.Script, Page));
        Assert.Equal(FilterListState.Failed, shield.Lists.Single(l => l.List.Id == "easylist").State);
    }

    [Fact]
    public async Task Levels_and_site_exceptions_decide_what_applies()
    {
        await using var shield = await StartAsync();
        Uri shop = new("https://shop.example/");
        Assert.Equal(ProtectionLevel.Balanced, shield.GetProtection(Page).Level);

        await shield.SetExceptionAsync("news.example", ProtectionLevel.Disabled);
        Assert.Null(shield.Check(Ad, ResourceKind.Script, Page));
        Assert.Equal(HidingRules.Empty, shield.GetHidingRules(Page, Page.Host, [".ad"], true));
        Assert.NotNull(shield.Check(Ad, ResourceKind.Script, shop));
        // A name that merely ends the same way is another site.
        Assert.NotNull(shield.Check(Ad, ResourceKind.Script, new Uri("https://fakenews.example/")));

        await shield.SetExceptionAsync("www.news.example", ProtectionLevel.Strict);
        Assert.True(shield.GetProtection(Page).RemovesReferrer);
        await shield.SetExceptionAsync("www.news.example", null);
        await shield.SetExceptionAsync("news.example", null);
        Assert.Equal(ProtectionLevel.Balanced, shield.GetProtection(Page).Level);

        Settings.Set(BrowserSettings.ShieldLevel, ProtectionLevel.Custom);
        Settings.Set(BrowserSettings.CustomBlocking, false);
        Assert.Null(shield.Check(Ad, ResourceKind.Script, shop));
        Assert.Contains(".ad", shield.GetHidingRules(shop, shop.Host, [".ad"], false).Css);
        Settings.Set(BrowserSettings.ShieldLevel, ProtectionLevel.Disabled);
        Assert.Equal(PageProtection.None, shield.GetProtection(shop));
        Assert.Equal(TrackerStorageLevel.Off, shield.EngineOptions.TrackerStorage);
    }

    [Fact]
    public async Task Own_rules_apply_at_once_and_mistakes_are_returned()
    {
        await using var shield = await StartAsync();
        var problems = await shield.SetCustomRulesAsync("! mine\r\n||mine.example^\r\n@@||ads.example^$domain=news.example\r\n##+js(x)\r\n");
        Assert.Equal(["##+js(x)"], problems);
        Assert.Equal(BlockCategory.Custom, shield.Check(new("https://mine.example/a"), ResourceKind.Image, Page)?.Category);
        Assert.Null(shield.Check(Ad, ResourceKind.Script, Page));
        Assert.Equal("! mine\n||mine.example^\n@@||ads.example^$domain=news.example\n##+js(x)", await new ShieldStore(Database, Time).GetCustomRulesAsync());
    }

    [Fact]
    public async Task Lists_can_be_added_switched_off_and_removed()
    {
        _network.Files["https://lists.example/my.txt"] = "||extra.example^";
        Uri extra = new("https://extra.example/a");
        await using var shield = await StartAsync();
        Assert.NotNull(await shield.AddListAsync("", "http://lists.example/my.txt"));
        Assert.NotNull(await shield.AddListAsync("", "https://lists.example/missing.txt"));
        Assert.Null(await shield.AddListAsync("Mine", "https://lists.example/my.txt"));
        Assert.NotNull(await shield.AddListAsync("Again", "https://lists.example/my.txt"));
        Assert.Equal("Mine", shield.Check(extra, ResourceKind.Image, Page)?.ListName);

        var id = shield.Lists.Single(l => l.List.IsCustom).List.Id;
        await shield.SetListEnabledAsync(id, false);
        Assert.Null(shield.Check(extra, ResourceKind.Image, Page));
        await shield.SetListEnabledAsync(id, true);
        Assert.NotNull(shield.Check(extra, ResourceKind.Image, Page));
        await shield.RemoveListAsync(id);
        Assert.Null(shield.Check(extra, ResourceKind.Image, Page));
        Assert.DoesNotContain(shield.Lists, l => l.List.IsCustom);
        Assert.False(File.Exists(Path.Combine(Paths.Filters, id + ".txt")));
    }

    [Fact]
    public async Task Statistics_count_real_events_by_day_and_site()
    {
        await using var shield = await StartAsync();
        var blocked = shield.Check(Ad, ResourceKind.Script, Page)!;
        shield.Record(blocked, Page);
        await shield.GetStatisticsAsync(1);
        // Nothing has been measured yet, so nothing is claimed to be saved.
        Assert.Equal(0, (await shield.GetStatisticsAsync(1)).EstimatedBytes);

        shield.RecordLoaded(ResourceKind.Script, 1000);
        shield.RecordLoaded(ResourceKind.Script, 3000);
        Time.Now += TimeSpan.FromDays(1);
        shield.Record(blocked, Page);
        shield.Record(blocked, new Uri("https://shop.example/"));

        var week = await shield.GetStatisticsAsync(7);
        Assert.Equal((3, 4000), (week.Requests, week.EstimatedBytes));
        Assert.Equal(2, week.Days.Count);
        Assert.Equal([new("news.example", 2), new("shop.example", 1)], week.Sites);
        Assert.Equal([new("ads.example", 3)], week.Hosts);
        Assert.Equal(2, (await shield.GetStatisticsAsync(1)).Requests);
        var latest = (await shield.GetEventsAsync(1)).Single();
        Assert.Equal(("shop.example", "ads.example", "||ads.example^"), (latest.Site, latest.Host, latest.Rule));

        Settings.Set(BrowserSettings.ShieldStatistics, false);
        shield.Record(blocked, Page);
        Assert.Equal(3, (await shield.GetStatisticsAsync(7)).Requests);
        await shield.ClearStatisticsAsync();
        Assert.Equal(0, (await shield.GetStatisticsAsync(7)).Requests);
    }

    [Fact]
    public async Task Old_statistics_expire()
    {
        var store = new ShieldStore(Database, Time);
        await store.AddEventsAsync([(new(Time.Now.AddDays(-40), "old.example", "a", BlockCategory.Tracking, ResourceKind.Image, "r"), 1), (new(Time.Now, "new.example", "a", BlockCategory.Tracking, ResourceKind.Image, "r"), 1)]);
        await store.ExpireAsync(30);
        Assert.Equal(["new.example"], (await store.GetStatisticsAsync(new DateOnly(2000, 1, 1))).Sites.Select(s => s.Name));
        Assert.Single(await store.GetEventsAsync(10));
    }

    [Theory]
    [InlineData("! Expires: 12 hours", 12)]
    [InlineData("! Title: x\n! Expires: 5 days (update frequency)", 120)]
    [InlineData("! Expires: 1 hour", 6)]
    [InlineData("no note", 96)]
    public void Lifetime_comes_from_the_list_within_limits(string text, int hours) => Assert.Equal(TimeSpan.FromHours(hours), FilterLibrary.GetLifetime(text));

    [Fact]
    public void Every_offered_list_is_downloaded_over_an_encrypted_connection() => Assert.All(FilterCatalog.All, l => Assert.StartsWith("https://", l.Address));
}
