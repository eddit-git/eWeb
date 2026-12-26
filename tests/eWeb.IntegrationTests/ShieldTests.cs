using System.IO;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Diagnostics;
using eWeb.Privacy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>The real rule engine with rules and levels chosen by a test.</summary>
internal sealed class TestShield : IPageShield
{
    private readonly TrackingParameters _parameters = new("");
    private FilterEngine _engine = FilterEngine.Empty;

    public PageProtection Protection { get; set; } = PageProtection.None;
    public ShieldEngineOptions EngineOptions { get; set; } = new(TrackerStorageLevel.Off, true, LocalAddressPolicy.Default, false, false, false);
    public List<BlockedRequest> Recorded { get; } = [];
    public Dictionary<ResourceKind, long> Loaded { get; } = [];

    public event EventHandler? Changed { add { } remove { } }

    public void Use(string rules, PageProtection? protection = null)
    {
        _engine = new([new("Test list", BlockCategory.Advertising, rules)], PublicSuffixes.BuiltIn);
        Protection = protection ?? new(ProtectionLevel.Balanced, true, true, true, false, true);
        Recorded.Clear();
    }

    public void Reset()
    {
        _engine = FilterEngine.Empty;
        Protection = PageProtection.None;
    }

    public PageProtection GetProtection(Uri? page) => Protection;
    public BlockedRequest? Check(Uri address, ResourceKind kind, Uri page, Uri? source = null) => Protection.BlocksRequests ? _engine.Check(address, kind, (source ?? page).IdnHost) : null;
    public string GetSite(string host) => PublicSuffixes.BuiltIn.GetSite(host);
    public Uri RemoveTrackingParameters(Uri address) => _parameters.Remove(address);
    public HidingRules GetHidingRules(Uri page, string host, IReadOnlyCollection<string> names, bool isFirst) =>
        Protection.HidesElements ? _engine.GetHidingRules(host, names, isFirst, _engine.GetExemptions(page)) : HidingRules.Empty;
    public void Record(BlockedRequest request, Uri page) => Recorded.Add(request);
    public void RecordLoaded(ResourceKind kind, long bytes) => Loaded[kind] = bytes;
}

public sealed class ShieldTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose()
    {
        harness.Shield.Reset();
        _site.Dispose();
    }

    private static async Task<string> EvaluateAsync(BrowserHarness.TestPage page, string script) =>
        await ((WebView2)page.View.Element).CoreWebView2.ExecuteScriptAsync(script);

    private static async Task EventuallyAsync(BrowserHarness.TestPage page, string script, string expected)
    {
        var actual = "";
        for (var deadline = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < deadline; await Task.Delay(50))
            if ((actual = await EvaluateAsync(page, script)) == expected) return;
        Assert.Fail($"{script} stayed {actual} instead of {expected}");
    }

    [Fact]
    public Task Blocked_requests_never_reach_the_server() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("/ads/*\n@@/ads/needed.js\n||frames.localhost^$subdocument\n/social-page.$document");
        _site.Add("/ads/a.js", "window.ad = 1");
        _site.Add("/ads/needed.js", "window.needed = 1");
        _site.Add("/ok.js", "window.ok = 1");
        _site.Add("/frame", "<p>frame</p>");
        using var page = harness.Open(_site.Add("/", $"""
            <script src="/ads/a.js" onerror="window.failed = 1"></script><script src="/ads/needed.js"></script><script src="/ok.js"></script>
            <img src="/ads/b.png"><iframe src="{_site.At("frames.localhost", "/frame")}"></iframe>
            <script>fetch('/ads/c.json').then(r => window.fetched = r.status, () => window.fetched = 'failed')</script>
            <title>Ready</title>
            """));
        await page.TitleAsync("Ready");
        await EventuallyAsync(page, "[window.ad, window.failed, window.needed, window.ok, window.fetched].join()", "\",1,1,1,403\"");
        await page.UntilAsync(v => v.BlockedCount == 4, "four blocked requests");
        Assert.DoesNotContain(_site.RequestedPaths, p => p.StartsWith("/ads/", StringComparison.Ordinal) && p != "/ads/needed.js");
        Assert.DoesNotContain("/frame", _site.RequestedPaths);
        Assert.Equal([ResourceKind.Script, ResourceKind.Image, ResourceKind.Fetch, ResourceKind.Frame], page.View.Blocked.Select(b => b.Kind).OrderBy(k => k switch { ResourceKind.Script => 0, ResourceKind.Image => 1, ResourceKind.Fetch => 2, _ => 3 }));
        Assert.Equal(4, harness.Shield.Recorded.Count);

        // The count belongs to one page.
        page.View.Navigate(_site.Add("/next", "<title>Next</title>"));
        await page.TitleAsync("Next");
        Assert.Equal(0, page.View.BlockedCount);
    });

    [Fact]
    public Task Requests_from_frames_of_other_sites_and_from_workers_are_blocked_too() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("/spy.");
        _site.Add("/inner", "<img src=\"/spy.png\"><script src=\"/spy.js\"></script>");
        _site.Add("/worker.js", "fetch('/spy.json').finally(() => postMessage('done'))");
        using var page = harness.Open(_site.Add("/", $"""
            <iframe src="{_site.At("other.localhost", "/inner")}" onload="window.framed = 1"></iframe>
            <script>const w = new Worker('/worker.js'); w.onmessage = () => document.title = 'Done'</script>
            """));
        await page.TitleAsync("Done");
        await EventuallyAsync(page, "window.framed", "1");
        Assert.Contains("/inner", _site.RequestedPaths);
        Assert.Contains("/worker.js", _site.RequestedPaths);
        Assert.DoesNotContain(_site.RequestedPaths, p => p.StartsWith("/spy", StringComparison.Ordinal));
    });

    [Fact]
    public Task A_rule_can_forbid_a_page_or_a_popup() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("/evil$document\n/offer$popup");
        using var page = harness.Open(_site.Add("/", "<title>Start</title><a id=\"a\" href=\"/evil\">x</a>"));
        await page.TitleAsync("Start");
        _site.Add("/evil", "<title>Evil</title>");
        await EvaluateAsync(page, "document.getElementById('a').click()");
        var notice = await page.NoticeAsync(PageNoticeKind.PageBlocked);
        Assert.True(notice.ReplacesPage);
        Assert.Contains("/evil$document", notice.Message);
        Assert.DoesNotContain("/evil", _site.RequestedPaths);
        Assert.False(page.View.IsLoading);

        page.View.NewPageRequested += (_, request) => Assert.Fail($"A popup opened {request.Address}");
        page.View.Navigate(_site.Add("/again", "<title>Again</title>"));
        await page.TitleAsync("Again");
        await ((WebView2)page.View.Element).CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"window.open('/offer')","userGesture":true}""");
        await page.UntilAsync(v => v.BlockedCount == 1, "the blocked popup");
        Assert.Equal(ResourceKind.Popup, page.View.Blocked[0].Kind);
        await Task.Delay(300);
        Assert.DoesNotContain("/offer", _site.RequestedPaths);
    });

    [Fact]
    public Task Beacons_are_blocked() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("/ads/*");
        using var page = harness.Open(_site.Add("/", "<script>navigator.sendBeacon('/ads/ping', 'x'); navigator.sendBeacon('/fine', 'x'); document.title = 'Sent'</script>"));
        await page.TitleAsync("Sent");
        await page.UntilAsync(_ => _site.RequestedPaths.Contains("/fine"), "the allowed beacon");
        Assert.DoesNotContain("/ads/ping", _site.RequestedPaths);
    });

    [Fact]
    public Task Elements_are_hidden_also_when_they_appear_later() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("##.ad-box\n##a[href*=\"promo\"]\nlocalhost##div.post:has-text(Sponsored):upward(1)\nlocalhost##.keep:has(.x)");
        using var page = harness.Open(_site.Add("/", """
            <div class="ad-box" id="one">1</div><a id="two" href="/promo">2</a><p id="three">3</p><div class="keep" id="four">4</div>
            <section id="five"><div class="post">Sponsored</div></section><section id="six"><div class="post">Story</div></section>
            <title>Ready</title>
            """));
        await page.TitleAsync("Ready");
        const string Shown = "['one','two','three','four','five','six','late'].filter(i => document.getElementById(i)?.offsetParent).join()";
        await EventuallyAsync(page, Shown, "\"three,four,six\"");

        await EvaluateAsync(page, "document.body.insertAdjacentHTML('beforeend', '<div><div id=late>5</div></div>')");
        await EventuallyAsync(page, Shown, "\"three,four,six,late\"");
        await EvaluateAsync(page, "document.getElementById('late').className = 'ad-box'");
        await EventuallyAsync(page, Shown, "\"three,four,six\"");
        // A page that replaces its style sheets does not get its ads back.
        await EvaluateAsync(page, "document.adoptedStyleSheets = []; document.body.insertAdjacentHTML('beforeend', '<i class=anything></i>')");
        await EventuallyAsync(page, Shown, "\"three,four,six\"");
    });

    [Fact]
    public Task Pages_cannot_see_or_call_shield() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("##.ad-box");
        using var page = harness.Open(_site.Add("/", "<div class=ad-box>x</div><title>Ready</title>"));
        await page.TitleAsync("Ready");
        await EventuallyAsync(page, "document.querySelector('.ad-box').offsetParent === null", "true");
        Assert.Equal("[]", await EvaluateAsync(page, "Object.getOwnPropertyNames(window).filter(n => /eweb|shield/i.test(n))"));
    });

    [Fact]
    public Task Tracking_parameters_are_removed_before_the_server_sees_them() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("");
        _site.Add("/article?id=7", "<title>Clean</title>");
        _site.Add("/", "<title>Start</title><a id=\"a\" href=\"/article?utm_source=mail&id=7&fbclid=1\">x</a><form id=\"f\" method=\"post\" action=\"/post?utm_source=kept\"><input name=a value=b></form>");
        _site.Add("/post?utm_source=kept", "<title>Posted</title>");
        using var page = harness.Open(_site.BaseAddress);
        await page.TitleAsync("Start");
        await EvaluateAsync(page, "document.getElementById('a').click()");
        await page.TitleAsync("Clean");
        Assert.Equal(new Uri(_site.BaseAddress, "/article?id=7"), page.View.Address);
        Assert.DoesNotContain(_site.RequestedPaths, p => p.Contains("utm_source") || p.Contains("fbclid"));
        page.View.GoBack();
        // Chromium already knows the title while the page is still on its way.
        await page.UntilAsync(v => v is { Title: "Start", IsLoading: false }, "the earlier page");

        // A form would lose what was typed into it.
        await EvaluateAsync(page, "document.getElementById('f').submit()");
        await page.TitleAsync("Posted");
        Assert.Empty(page.Notices);
    });

    [Fact]
    public Task Headers_follow_the_protection_level() => harness.RunAsync(async () =>
    {
        _site.Add("/own.js", "");
        _site.Add("/foreign.js", "");
        var address = _site.Add("/", $"<meta name=referrer content=unsafe-url><script src=\"/own.js\"></script><script src=\"{_site.At("other.localhost", "/foreign.js")}\"></script><title>Ready</title>");

        harness.Shield.Use("", new(ProtectionLevel.Strict, true, true, true, RemovesReferrer: true, SendsOptOutSignal: true));
        using (var page = harness.Open(address)) await page.TitleAsync("Ready");
        Assert.Contains("sec-gpc: 1", _site.RequestHeaders["/"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("referer:", _site.RequestHeaders["/own.js"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("referer:", _site.RequestHeaders["/foreign.js"], StringComparison.OrdinalIgnoreCase);

        harness.Shield.Protection = PageProtection.None;
        using (var page = harness.Open(address)) await page.TitleAsync("Ready");
        Assert.DoesNotContain("sec-gpc", _site.RequestHeaders["/"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("referer:", _site.RequestHeaders["/foreign.js"], StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public Task Private_pages_are_protected_but_not_recorded() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("/ads/*");
        using var page = harness.Open(_site.Add("/", "<script src=\"/ads/a.js\"></script><title>Ready</title>"), isPrivate: true);
        await page.TitleAsync("Ready");
        await page.UntilAsync(v => v.BlockedCount == 1, "the blocked script");
        Assert.Empty(harness.Shield.Recorded);
    });

    [Fact]
    public Task Sizes_of_loaded_resources_are_measured() => harness.RunAsync(async () =>
    {
        harness.Shield.Use("");
        var html = "<title>Sized</title>" + new string(' ', 5000);
        using var page = harness.Open(_site.Add("/", html));
        await page.TitleAsync("Sized");
        await page.UntilAsync(_ => harness.Shield.Loaded.GetValueOrDefault(ResourceKind.Frame) == html.Length, "the measured size");
    });

    [Fact]
    public Task Fingerprint_options_change_what_pages_measure_consistently() => harness.RunAsync(async () =>
    {
        const string Draw = """
            (() => { const c = document.createElement('canvas'); c.width = c.height = 60; const x = c.getContext('2d');
              x.fillStyle = '#345'; x.fillRect(0, 0, 60, 60); return c; })()
            """;
        var address = _site.Add("/", "<title>Ready</title>");
        string plain;
        using (var page = harness.Open(address))
        {
            await page.TitleAsync("Ready");
            plain = await EvaluateAsync(page, Draw + ".toDataURL()");
        }

        harness.Shield.EngineOptions = harness.Shield.EngineOptions with { AltersCanvas = true, HidesGraphicsCard = true, HidesHardware = true };
        try
        {
            using var page = harness.Open(address);
            await page.TitleAsync("Ready");
            Assert.Equal("4", await EvaluateAsync(page, "navigator.hardwareConcurrency"));
            var altered = await EvaluateAsync(page, Draw + ".toDataURL()");
            Assert.NotEqual(plain, altered);
            Assert.Equal(altered, await EvaluateAsync(page, Draw + ".toDataURL()"));
            Assert.Equal("true", await EvaluateAsync(page, $"(() => {{ const d = {Draw}.getContext('2d').getImageData(0, 0, 60, 60).data; return d.every((v, i) => Math.abs(v - [51, 68, 85, 255][i % 4]) <= 1); }})()"));
            Assert.Contains(await EvaluateAsync(page, """
                (() => { const g = document.createElement('canvas').getContext('webgl'); const e = g?.getExtension('WEBGL_debug_renderer_info');
                  return e ? g.getParameter(e.UNMASKED_RENDERER_WEBGL) : 'none'; })()
                """), new[] { "\"ANGLE (Direct3D11)\"", "\"none\"" });
        }
        finally { harness.Shield.EngineOptions = new TestShield().EngineOptions; }
    });

    [Fact]
    public Task Local_addresses_can_be_kept_from_pages() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(Path.GetTempPath(), "eweb-tests-" + Guid.NewGuid().ToString("N")));
        var shield = new TestShield { EngineOptions = new TestShield().EngineOptions with { LocalAddresses = LocalAddressPolicy.ProxyOnly } };
        var engine = harness.CreateEngine(paths, shield);
        await engine.StartAsync();
        const string Gather = """
            <script>
            const c = new RTCPeerConnection(); let n = 0; c.createDataChannel('x');
            c.onicecandidate = e => { if (e.candidate && e.candidate.candidate) n++; else document.title = 'Candidates ' + (n > 0); };
            c.createOffer().then(o => c.setLocalDescription(o));
            </script>
            """;
        try
        {
            using (var normal = harness.Open(_site.Add("/", Gather))) await normal.TitleAsync("Candidates true");
            using var limited = harness.Place(engine.CreateView(_site.BaseAddress, false));
            await limited.TitleAsync("Candidates false");
        }
        finally
        {
            await engine.StopAsync();
            Directory.Delete(paths.Root, recursive: true);
        }
    });
}
