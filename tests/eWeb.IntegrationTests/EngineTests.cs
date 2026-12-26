using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

public sealed class EngineTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public Task Pages_load_and_history_works() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/one", "<title>One</title>"));
        await page.TitleAsync("One");
        Assert.False(page.View.CanGoBack);

        page.View.Navigate(_site.Add("/two", "<title>Two</title>"));
        await page.TitleAsync("Two");
        Assert.Equal(new Uri(_site.BaseAddress, "/two"), page.View.Address);
        Assert.True(page.View.CanGoBack);

        page.View.GoBack();
        await page.TitleAsync("One");
        Assert.True(page.View.CanGoForward);
        Assert.Empty(page.Notices);
    });

    [Fact]
    public Task Page_processes_run_inside_the_chromium_sandbox() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");

        var diagnostics = new DiagnosticsService();
        var processes = diagnostics.GetEngineProcesses();
        Assert.Contains(processes, p => p.Type == "browser");
        Assert.Contains(processes, p => p.Type == "renderer");
        Assert.Equal(SandboxStatus.Active, diagnostics.GetRendererSandboxStatus());

        string[] forbidden = ["--no-sandbox", "--disable-web-security", "--ignore-certificate-errors", "--remote-debugging-port", "--disable-site-isolation"];
        Assert.All(processes, p => Assert.DoesNotContain(forbidden, f => p.CommandLine.Contains(f, StringComparison.OrdinalIgnoreCase)));
    });

    [Fact]
    public Task Pages_get_no_bridge_into_the_application() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");
        var settings = ((WebView2)page.View.Element).CoreWebView2.Settings;
        Assert.False(settings.AreHostObjectsAllowed);
        Assert.False(settings.IsWebMessageEnabled);
        Assert.False(settings.IsPasswordAutosaveEnabled);
        Assert.False(settings.IsGeneralAutofillEnabled);
        Assert.True(settings.IsReputationCheckingRequired);
    });

    [Fact]
    public Task Untrusted_certificates_are_rejected_before_any_request_is_sent() => harness.RunAsync(async () =>
    {
        using var secure = new LocalSite(secure: true);
        using var page = harness.Open(secure.Add("/", "<title>Should never load</title>"));
        await page.NoticeAsync(PageNoticeKind.CertificateRejected);
        Assert.Empty(secure.RequestedPaths);
    });

    [Fact]
    public Task A_rejected_link_keeps_the_previous_page_and_names_the_failed_site() => harness.RunAsync(async () =>
    {
        using var secure = new LocalSite(secure: true);
        using var page = harness.Open(_site.Add("/", $"<title>Ready</title><script>onload = () => setTimeout(() => location = '{secure.BaseAddress}', 200)</script>"));
        var notice = await page.NoticeAsync(PageNoticeKind.CertificateRejected);
        Assert.Equal(secure.BaseAddress, notice.Address);
        Assert.Equal(_site.BaseAddress, page.View.Address);
    });

    [Fact]
    public Task Connection_failures_are_reported() => harness.RunAsync(async () =>
    {
        // Reserve a port and release it, so nothing is listening there.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Dispose();

        using var page = harness.Open(new Uri($"http://127.0.0.1:{port}/"));
        await page.NoticeAsync(PageNoticeKind.LoadFailed);
        Assert.False(page.View.IsLoading);
    });

    [Fact]
    public Task A_clicked_popup_becomes_a_page_that_can_talk_to_its_opener() => harness.RunAsync(async () =>
    {
        _site.Add("/popup", "<title>Popup</title><script>opener.document.title = 'told by popup'</script>");
        using var page = harness.Open(_site.Add("/", "<title>Opener</title>"));
        BrowserHarness.TestPage? popup = null;
        page.View.NewPageRequested += (_, request) => popup = harness.Place(request.Page);
        await page.TitleAsync("Opener");

        await ((WebView2)page.View.Element).CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"window.open('/popup')","userGesture":true}""");
        await page.TitleAsync("told by popup");
        await popup!.TitleAsync("Popup");
        popup.Dispose();
    });

    [Fact]
    public Task Find_reports_matches() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>needle hay Needle hay needle"));
        await page.TitleAsync("Ready");
        await page.View.FindAsync("needle", matchCase: false);
        await page.UntilAsync(v => v.FindStatus?.MatchCount == 3, "three matches");
        await page.View.FindAsync("needle", matchCase: true);
        await page.UntilAsync(v => v.FindStatus?.MatchCount == 2, "two case-sensitive matches");
        page.View.StopFinding();
        Assert.Null(page.View.FindStatus);
    });

    [Fact]
    public Task Unencrypted_pages_are_marked_not_secure() => harness.RunAsync(async () =>
    {
        // A named host is needed because Chromium treats localhost as trustworthy.
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");
        await page.UntilAsync(v => v.Security.Level != SecurityLevel.None, "a security verdict");
        Assert.Null(page.View.Security.Certificate);
    });

    [Fact]
    public Task Private_pages_share_no_cookies_with_normal_ones() => harness.RunAsync(async () =>
    {
        var address = _site.Add("/", "<script>document.title = document.cookie || 'no cookies'; document.cookie = 'seen=1; max-age=1000'</script>");
        using var first = harness.Open(address);
        await first.TitleAsync("no cookies");
        using var second = harness.Open(address);
        await second.TitleAsync("seen=1");
        using var hidden = harness.Open(address, isPrivate: true);
        await hidden.TitleAsync("no cookies");
        Assert.True(((WebView2)hidden.View.Element).CoreWebView2.Profile.IsInPrivateModeEnabled);
    });

    [Fact]
    public Task Scripts_cannot_open_popups_on_their_own() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Ready</title><script>window.open('/popup')</script>"));
        await page.NoticeAsync(PageNoticeKind.PopupBlocked);
        Assert.DoesNotContain("/popup", _site.RequestedPaths);
    });

    [Fact]
    public Task Pages_cannot_start_other_programs() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Ready</title><script>location = 'search-ms:query=x'</script>"));
        await page.NoticeAsync(PageNoticeKind.NavigationBlocked);
    });

    [Fact]
    public Task Permission_requests_are_denied() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<script>navigator.geolocation.getCurrentPosition(() => document.title = 'allowed', e => document.title = 'error ' + e.code)</script>"));
        await page.TitleAsync("error 1"); // PERMISSION_DENIED
        await page.NoticeAsync(PageNoticeKind.PermissionDenied);
    });

    [Fact]
    public Task Local_files_cannot_be_opened() => harness.RunAsync(() =>
    {
        Assert.Throws<ArgumentException>(() => harness.Engine.CreateView(new Uri("file:///C:/Windows/win.ini"), isPrivate: false));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, true)]
    [InlineData(300, true)]
    [InlineData(600, true)]
    [InlineData(0, false)]
    [InlineData(100, false)]
    [InlineData(600, false)]
    public Task Stopping_waits_for_a_page_that_was_still_starting(int delay, bool closeWindow) => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(Path.GetTempPath(), "eweb-tests-" + Guid.NewGuid().ToString("N")));
        var engine = harness.CreateEngine(paths, new TestShield());
        await engine.StartAsync();
        using var page = engine.CreateView(_site.Add("/", "<title>Ready</title>"), isPrivate: false);
        var window = new Window { ShowActivated = false, ShowInTaskbar = false, Left = 120, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual, Content = page.Element };
        window.Show();
        await Task.Delay(delay);
        if (closeWindow) window.Close();
        page.Dispose();
        window.Close();
        await engine.StopAsync();
        Assert.DoesNotContain(new DiagnosticsService().GetEngineProcesses(), p => p.CommandLine.Contains(paths.Root, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(paths.Root, recursive: true);
    });

    [Fact]
    public Task Hidden_pages_sleep_and_wake_without_reloading() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>0</title><script>let n = 0; setInterval(() => document.title = ++n, 50)</script>"));
        await page.UntilAsync(v => v.Title.Length > 1, "the counter");
        Assert.False(await page.View.SleepAsync());

        var element = (UIElement)page.View.Element;
        element.Visibility = Visibility.Collapsed;
        await Task.Delay(300);
        Assert.True(await page.View.SleepAsync());
        Assert.True(page.View.IsAsleep);
        var title = page.View.Title;
        await Task.Delay(600);
        Assert.Equal(title, page.View.Title);

        page.View.Wake();
        element.Visibility = Visibility.Visible;
        await page.UntilAsync(v => v.Title != title, "the counter to go on");
        Assert.False(page.View.IsAsleep);
        Assert.Single(_site.RequestedPaths, p => p == "/");
    });

    [Fact]
    public Task Pages_can_be_pictured_renamed_and_measured() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<script>document.title = navigator.userAgent</script>"));
        await page.UntilAsync(v => v.Title.Contains("Chrome/"), "the page");
        var picture = await page.View.CaptureAsync();
        Assert.Equal([0xFF, 0xD8], picture!.Take(2));

        var own = page.View.Title;
        page.View.UserAgent = "Test/1";
        page.View.Reload(ignoreCache: false);
        await page.TitleAsync("Test/1");
        page.View.UserAgent = "";
        page.View.Reload(ignoreCache: false);
        await page.TitleAsync(own);

        var process = (await harness.Engine.GetProcessesAsync()).Single(p => p.Pages.Contains(page.View));
        Assert.InRange(process.Memory, 1_000_000, 4_000_000_000);
    });

    [Fact]
    public Task A_page_crash_is_reported_and_a_new_page_still_works() => harness.RunAsync(async () =>
    {
        using (var page = harness.Open(_site.Add("/", "<title>Ready</title>")))
        {
            await page.TitleAsync("Ready");
            // Never completes, because the page it is addressed to dies.
            _ = ((WebView2)page.View.Element).CoreWebView2.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
            var notice = await page.NoticeAsync(PageNoticeKind.PageCrashed);
            Assert.Equal(_site.BaseAddress, notice.Address);
        }
        using var next = harness.Open(_site.Add("/after", "<title>After</title>"));
        await next.TitleAsync("After");
    });
}
