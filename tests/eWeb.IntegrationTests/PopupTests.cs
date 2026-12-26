using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Real clicks on pages that behave like those with intrusive advertising. The names below localhost count as different sites.</summary>
public sealed class PopupTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private const string Link = "<a id='x' style='position:absolute;left:0;top:0;width:200px;height:60px' ";

    private readonly LocalSite _site = new();
    private readonly List<BrowserHarness.TestPage> _opened = [];
    private int _closed;

    private string Ad => _site.At("ads.localhost", "/ad").AbsoluteUri;
    private string Wanted => _site.At("news.localhost", "/wanted").AbsoluteUri;

    public void Dispose()
    {
        harness.Shield.Reset();
        _site.Dispose();
    }

    private async Task<BrowserHarness.TestPage> OpenAsync(string body)
    {
        harness.Shield.Use("");
        _site.Add("/ad", "<title>Ad</title>");
        _site.Add("/wanted", "<title>Wanted</title>");
        _site.Add("/next", "<title>Next</title>");
        _site.Add("/start", "<title>Start</title><p style='margin-top:300px'>Films</p>" + body);
        var page = harness.Open(_site.At("films.localhost", "/start"));
        page.View.NewPageRequested += (_, request) =>
        {
            var opened = harness.Place(request.Page);
            _opened.Add(opened);
            opened.View.CloseRequested += (_, _) => _closed++;
        };
        await page.TitleAsync("Start");
        await page.UntilAsync(v => !v.IsLoading, "the end of loading");
        // Chromium ignores clicks on a page that it has not drawn yet.
        await Core(page).CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))","awaitPromise":true}""");
        return page;
    }

    private static CoreWebView2 Core(BrowserHarness.TestPage page) => ((WebView2)page.View.Element).CoreWebView2;

    private static async Task ClickAsync(BrowserHarness.TestPage page, string button = "left")
    {
        foreach (var type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            var call = Core(page).CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x = 60, y = 30, button = type == "mouseMoved" ? "none" : button, clickCount = type == "mouseMoved" ? 0 : 1 }));
            // A press that opens a window is only answered once the window is there.
            await Task.WhenAny(call, Task.Delay(3000));
            await Task.Delay(300);
        }
    }

    private void CloseOpened()
    {
        foreach (var page in _opened) page.Dispose();
        _opened.Clear();
    }

    [Theory]
    [InlineData("")]
    [InlineData("<button style='position:absolute;left:0;top:0;width:200px;height:60px'>Play</button>")]
    [InlineData(Link + "href='/next'>Next</a>")]
    public Task A_click_anywhere_opens_no_advertising(string body) => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($"{body}<script>addEventListener('mousedown', () => window.open('{Ad}'), true)</script>");
        await ClickAsync(page);
        var notice = await page.NoticeAsync(PageNoticeKind.PopupBlocked);
        Assert.Equal("ads.localhost", notice.Address!.Host);
        Assert.Empty(_opened);
        Assert.DoesNotContain("/ad", _site.RequestedPaths);
    });

    [Fact]
    public Task Borrowing_the_function_of_a_frame_does_not_help() => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($$"""
            <div id="place"></div>
            <script>addEventListener('click', () => {
              window.seen = (window.seen ?? 0) + 1;
              const frame = document.createElement('iframe');
              frame.style = 'display: none';
              frame.src = 'javascript:window.parent._ = window.open;';
              document.getElementById('place').append(frame);
              setTimeout(() => window._('{{Ad}}', '_blank', 'height=500,width=500'), 50);
            })</script>
            """);
        for (var clicks = 1; clicks <= 20; clicks++)
        {
            await ClickAsync(page);
            for (var wait = 0; wait < 40 && page.View.BlockedCount < clicks && _opened.Count == 0; wait++) await Task.Delay(50);
            Assert.True(_opened.Count == 0 && page.View.BlockedCount == clicks, $"Click {clicks}: {page.View.BlockedCount} blocked, {_opened.Count} opened, page {page.View.Address}, status '{page.View.StatusText}', function {await Core(page).ExecuteScriptAsync("typeof window._")}, seen {await Core(page).ExecuteScriptAsync("window.seen")}");
        }
    });

    [Fact]
    public Task Blocked_popups_are_counted() => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($"<script>addEventListener('click', () => window.open('{Ad}'))</script>");
        await ClickAsync(page);
        await ClickAsync(page);
        Assert.Equal(2, page.View.BlockedCount);
        Assert.All(page.View.Blocked, b => Assert.Equal(ResourceKind.Popup, b.Kind));
    });

    [Theory]
    [InlineData("left", "target='_blank'")]
    [InlineData("left", "target='_blank' rel='opener'")]
    [InlineData("middle", "")]
    public Task Links_still_open(string button, string attributes) => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($"{Link} href='{Wanted}' {attributes}>News</a>");
        await ClickAsync(page, button);
        await Assert.Single(_opened).TitleAsync("Wanted");
        Assert.Empty(page.Notices);
        CloseOpened();
    });

    [Fact]
    public Task A_link_that_the_site_rewrites_on_the_way_still_opens() => harness.RunAsync(async () =>
    {
        _site.Add("/out", $"<script>location = '{Wanted}'</script>");
        using var page = await OpenAsync($"{Link} href='{Wanted}' target='_blank' onmousedown=\"this.href = '/out'\">News</a>");
        await ClickAsync(page);
        await Assert.Single(_opened).TitleAsync("Wanted");
        Assert.Empty(page.Notices);
        CloseOpened();
    });

    [Fact]
    public Task An_invisible_link_over_the_page_opens_nothing() => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($"<p>Film</p><a href='{Ad}' target='_blank' style='position:fixed;inset:0'></a>");
        await ClickAsync(page);
        await page.NoticeAsync(PageNoticeKind.PopupBlocked);
        Assert.Empty(_opened);
        Assert.DoesNotContain("/ad", _site.RequestedPaths);
    });

    [Theory]
    [InlineData("const w = window.open(''); w.location = '{0}'")]
    [InlineData("const w = window.open('about:blank'); setTimeout(() => w.location = '{0}', 200)")]
    [InlineData("window.open('/go')")]
    public Task A_popup_that_turns_into_advertising_is_closed(string script) => harness.RunAsync(async () =>
    {
        _site.Add("/go", $"<script>location = '{Ad}'</script>");
        using var page = await OpenAsync($"<script>addEventListener('click', () => {{ {script.Replace("{0}", Ad)} }})</script>");
        await ClickAsync(page);
        await page.NoticeAsync(PageNoticeKind.PopupBlocked);
        await Task.Delay(300);
        Assert.Equal(1, _closed);
        Assert.DoesNotContain("/ad", _site.RequestedPaths);
        CloseOpened();
    });

    [Fact]
    public Task The_old_tab_cannot_leave_for_advertising() => harness.RunAsync(async () =>
    {
        using var page = await OpenAsync($"<script>addEventListener('click', () => {{ window.open('/next'); location = '{Ad}' }})</script>");
        await ClickAsync(page);
        await page.NoticeAsync(PageNoticeKind.PopupBlocked);
        await Assert.Single(_opened).TitleAsync("Next");
        Assert.Equal("Start", page.View.Title);
        Assert.DoesNotContain("/ad", _site.RequestedPaths);
        CloseOpened();
    });

    [Fact]
    public Task A_site_can_be_allowed_to_open_everything() => harness.RunAsync(async () =>
    {
        var origin = SiteOrigin.Of(_site.At("films.localhost", "/"))!;
        await harness.Permissions.SetAsync(SitePermission.Popups, origin, PermissionDecision.Allow, true, false);
        using var page = await OpenAsync($"<script>addEventListener('click', () => window.open('{Ad}'))</script>");
        await ClickAsync(page);
        await Assert.Single(_opened).TitleAsync("Ad");
        Assert.Empty(page.Notices);
        CloseOpened();
        await harness.Permissions.ResetSiteAsync(origin);
    });
}