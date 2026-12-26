using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows;
using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

public sealed class PageTestTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    private const string Report = "<meta name=viewport content='width=device-width'><title>-</title><script>document.title=[innerWidth,innerHeight,devicePixelRatio,navigator.maxTouchPoints,navigator.userAgent.includes('Mobile'),navigator.userAgentData?.mobile].join()</script>";

    [Fact]
    public Task A_page_believes_to_be_on_a_phone_until_the_test_ends() => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        using var page = harness.Open(site.Add("/", Report));
        await page.UntilAsync(v => v.Title.Contains(','), "the page to report");
        var own = page.View.Title;
        page.View.Test = PageTest.None.On(new TestDevice("Phone", 390, 844, 3, true));
        page.View.TestScale = 0.5;
        page.View.Navigate(site.Add("/phone", Report));
        await page.TitleAsync("390,844,3,5,true,true");
        Assert.Contains("Android", site.RequestHeaders["/phone"], StringComparison.Ordinal);
        Assert.Contains("sec-ch-ua-mobile: ?1", site.RequestHeaders["/phone"], StringComparison.OrdinalIgnoreCase);
        page.View.Test = PageTest.None;
        page.View.Navigate(site.Add("/again", Report));
        await page.TitleAsync(own);
    });

    [Fact]
    public Task Addresses_can_be_blocked_and_the_cache_skipped() => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        site.ResponseHeaders["/a.js"] = site.ResponseHeaders["/b.js"] = "Content-Type: text/javascript\r\nCache-Control: max-age=600";
        site.Add("/a.js", "window.a = 1");
        site.Add("/b.js", "window.b = 1");
        const string Body = "<title>-</title><script src=/a.js></script><script src=/b.js></script><script>document.title = [!!window.a, !!window.b, location.pathname].join()</script>";
        using var page = harness.Open(site.Add("/1", Body));
        await page.TitleAsync("true,true,/1");
        page.View.Test = new PageTest { Blocked = "a.js", SkipsCache = true };
        page.View.Navigate(site.Add("/2", Body));
        await page.TitleAsync("false,true,/2");
        Assert.Equal(2, site.RequestedPaths.Count(p => p == "/b.js"));
        Assert.Single(site.RequestedPaths, p => p == "/a.js");
        page.View.Test = PageTest.None;
        page.View.Navigate(site.Add("/3", Body));
        await page.TitleAsync("true,true,/3");
        Assert.Equal(2, site.RequestedPaths.Count(p => p == "/b.js"));
    });

    [Fact]
    public Task Networks_and_processors_can_be_slow() => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        // Counts how often a loop runs in a fixed time, and how long a small request takes.
        site.Add("/small", "ok");
        const string Body = "<title>-</title><script>(async()=>{let n=0,t=performance.now();while(performance.now()-t<300)n++;const s=performance.now();try{await fetch('/small?'+s)}catch{document.title='offline';return}document.title=n+';'+Math.round(performance.now()-s)+';'+location.pathname})()</script>";
        using var page = harness.Open(site.Add("/fast", Body));
        await page.UntilAsync(v => v.Title.EndsWith("/fast", StringComparison.Ordinal), "the fast page");
        var fast = Read(page.View.Title);
        page.View.Test = new PageTest { Speed = NetworkSpeed.All.First(s => s.Name == "3G"), Slowdown = 6 };
        page.View.Navigate(site.Add("/slow", Body));
        await page.UntilAsync(v => v.Title.EndsWith("/slow", StringComparison.Ordinal), "the slow page");
        var slow = Read(page.View.Title);
        Assert.InRange(slow.Delay, 350, 5000);
        Assert.True(slow.Count < fast.Count / 2, $"{slow.Count} loops instead of {fast.Count}");

        page.View.Test = page.View.Test with { Speed = NetworkSpeed.All.First(s => s.IsOffline) };
        page.View.Navigate(site.Add("/off", Body));
        await page.NoticeAsync(PageNoticeKind.LoadFailed);

        static (double Count, double Delay) Read(string title) => title.Split(';') is var parts ? (double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture)) : default;
    });

    [Fact]
    public Task The_source_is_what_the_server_sent() => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        const string Body = "<title>Ready</title><p id=a>before</p><script>a.textContent='after'</script>";
        using var page = harness.Open(site.Add("/", Body));
        await page.TitleAsync("Ready");
        Assert.Equal(Body, await page.View.GetSourceAsync());
        Assert.Single(site.RequestedPaths, p => p == "/");
    });

    [Fact]
    public Task Remote_debugging_only_listens_on_this_pc() => harness.RunAsync(async () =>
    {
        const int Port = 9333;
        Assert.DoesNotContain(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), l => l.Port == Port);
        harness.Settings.Set(BrowserSettings.RemoteDebugging, true);
        harness.Settings.Set(BrowserSettings.DebuggingPort, Port);
        var engine = harness.CreateEngine(new ProfilePaths(System.IO.Path.Combine(harness.Paths.Root, "debugging")), harness.Shield);
        try
        {
            await engine.StartAsync();
            using var site = new LocalSite();
            using var page = harness.Place(engine.CreateView(site.Add("/", "<title>Ready</title>"), isPrivate: false));
            await page.TitleAsync("Ready");
            using var http = new HttpClient();
            Assert.Contains("webSocketDebuggerUrl", await http.GetStringAsync($"http://127.0.0.1:{Port}/json/version"), StringComparison.Ordinal);
            Assert.All(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == Port), l => Assert.True(System.Net.IPAddress.IsLoopback(l.Address)));
        }
        finally
        {
            await engine.StopAsync();
            harness.Settings.Reset(BrowserSettings.RemoteDebugging);
            harness.Settings.Reset(BrowserSettings.DebuggingPort);
        }
    });
}