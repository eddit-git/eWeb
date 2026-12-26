using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>How the engine reaches sites: through a proxy, with encryption first, and with the chosen DNS server.</summary>
public sealed class ConnectionTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    private async Task WithEngineAsync(Action<ISettingsService> configure, Func<ProfilePaths, Func<string, BrowserHarness.TestPage>, Task> run)
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, Guid.NewGuid().ToString("N")));
        configure(harness.Settings);
        var engine = harness.CreateEngine(paths, harness.Shield);
        try
        {
            await engine.StartAsync();
            await run(paths, address => harness.Place(engine.CreateView(new Uri(address), isPrivate: false)));
        }
        finally
        {
            await engine.StopAsync();
            foreach (var setting in BrowserSettings.All.Where(s => s.Category == BrowserSettings.Network)) harness.Settings.Reset(setting);
        }
    }

    private static void Use(ISettingsService settings, LocalProxy proxy)
    {
        settings.Set(BrowserSettings.ProxyMode, ProxyMode.Custom);
        settings.Set(BrowserSettings.ProxyAddress, $"http://127.0.0.1:{proxy.Port}");
    }

    [Fact]
    public Task A_site_without_encryption_still_opens() => harness.RunAsync(async () =>
    {
        using var proxy = new LocalProxy();
        await WithEngineAsync(s => Use(s, proxy), async (_, open) =>
        {
            using var page = open("http://plain.example/a");
            await page.TitleAsync("Page plain.example/a");
            Assert.Contains("CONNECT plain.example:443", proxy.Requests);
            Assert.Equal("http", page.View.Address!.Scheme);
            // Once known, the site is opened directly.
            var tries = proxy.Requests.Count(r => r.StartsWith("CONNECT plain.example", StringComparison.Ordinal));
            page.View.Navigate(new Uri("http://plain.example/b"));
            await page.TitleAsync("Page plain.example/b");
            Assert.Equal(tries, proxy.Requests.Count(r => r.StartsWith("CONNECT plain.example", StringComparison.Ordinal)));
        });
    });

    [Fact]
    public Task A_site_without_encryption_waits_for_the_user_if_wanted() => harness.RunAsync(async () =>
    {
        using var proxy = new LocalProxy();
        await WithEngineAsync(s => { Use(s, proxy); s.Set(BrowserSettings.HttpsMode, HttpsMode.Only); }, async (_, open) =>
        {
            using var page = open("http://plain.example/a");
            var notice = await page.NoticeAsync(PageNoticeKind.EncryptionUnavailable);
            Assert.Equal("http://plain.example/a", notice.Address!.AbsoluteUri);
            Assert.DoesNotContain(proxy.Requests, r => r.StartsWith("GET http://plain.example", StringComparison.Ordinal));
            page.View.OpenWithoutEncryption(notice.Address);
            await page.TitleAsync("Page plain.example/a");
        });
    });

    [Fact]
    public Task The_proxy_may_ask_for_a_password() => harness.RunAsync(async () =>
    {
        using var proxy = new LocalProxy { Account = "me:secret" };
        harness.ProxySignIn.Account = null;
        await WithEngineAsync(s => { Use(s, proxy); s.Set(BrowserSettings.HttpsMode, HttpsMode.Off); }, async (_, open) =>
        {
            using var page = open("http://plain.example/a");
            var asked = new List<SignInRequest>();
            page.View.SignInRequested += (_, request) => { asked.Add(request); request.Answer("me", asked.Count == 1 ? "wrong" : "secret"); };
            await page.TitleAsync("Page plain.example/a");
            Assert.Equal(2, asked.Count);
            Assert.All(asked, a => Assert.True(a.IsProxy));

            // Nobody is asked again, also not for another page.
            using var other = open("http://other.example/");
            await other.TitleAsync("Page other.example/");
            Assert.Equal(2, asked.Count);
        });
    });

    [Fact]
    public Task Exceptions_and_scripts_decide_about_the_proxy() => harness.RunAsync(async () =>
    {
        using var proxy = new LocalProxy();
        using var other = new LocalProxy { Name = "other " };
        using var site = new LocalSite();
        site.ResponseHeaders["/proxy.pac"] = "Content-Type: application/x-ns-proxy-autoconfig";
        site.Add("/proxy.pac", $"function FindProxyForURL(url, host) {{ return host == 'first.example' ? 'PROXY 127.0.0.1:{proxy.Port}' : 'PROXY 127.0.0.1:{other.Port}'; }}");
        await WithEngineAsync(s =>
        {
            s.Set(BrowserSettings.ProxyMode, ProxyMode.Script);
            s.Set(BrowserSettings.ProxyScript, new Uri(site.BaseAddress, "/proxy.pac").AbsoluteUri);
            s.Set(BrowserSettings.HttpsMode, HttpsMode.Off);
        }, async (_, open) =>
        {
            using var first = open("http://first.example/");
            await first.TitleAsync("Page first.example/");
            using var second = open("http://second.example/");
            await second.TitleAsync("other second.example/");
        });
        await WithEngineAsync(s => { Use(s, proxy); s.Set(BrowserSettings.ProxyBypass, "*.invalid, 10.0.0.0/8"); s.Set(BrowserSettings.HttpsMode, HttpsMode.Off); }, async (_, open) =>
        {
            using var page = open("http://direct.invalid/");
            await page.NoticeAsync(PageNoticeKind.LoadFailed);
            Assert.DoesNotContain(proxy.Requests, r => r.Contains("direct.invalid", StringComparison.Ordinal));
        });
    });

    [Fact]
    public Task The_engine_uses_the_chosen_dns_server_and_writes_its_log() => harness.RunAsync(async () =>
    {
        const string Server = "https://dns.example/dns-query";
        await WithEngineAsync(s =>
        {
            s.Set(BrowserSettings.SecureDns, SecureDnsMode.Only);
            s.Set(BrowserSettings.SecureDnsServer, Server);
            s.Set(BrowserSettings.LogNextStart, true);
        }, async (paths, open) =>
        {
            Assert.False(harness.Settings.Get(BrowserSettings.LogNextStart));
            using var site = new LocalSite();
            using var page = open(site.Add("/", "<title>Ready</title>").AbsoluteUri);
            await page.TitleAsync("Ready");
            // The server does not exist, so no other name may be found.
            using var lost = open("https://example.com/");
            await lost.NoticeAsync(PageNoticeKind.LoadFailed);
            _log = paths.NetworkLog;
        });
        var log = await File.ReadAllTextAsync(_log, TestContext.Current.CancellationToken);
        Assert.Contains($"\"template\":\"{Server}\"", log);
        Assert.Contains("\"secure_dns_mode\":2", log);
    });

    private string _log = "";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Pages_are_loaded_ahead_only_if_wanted(bool isOn) => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        site.Add("/next", "<title>Next</title>");
        await WithEngineAsync(s => s.Set(BrowserSettings.PredictNavigation, isOn), async (_, open) =>
        {
            using var page = open(site.Add("/", "<title>Ready</title><script type=speculationrules>{\"prerender\":[{\"urls\":[\"/next\"],\"eagerness\":\"immediate\"}]}</script>").AbsoluteUri);
            await page.TitleAsync("Ready");
            for (var i = 0; i < 30 && !site.RequestedPaths.Contains("/next"); i++) await Task.Delay(100);
            Assert.Equal(isOn, site.RequestedPaths.Contains("/next"));
        });
    });

    [Fact]
    public Task A_site_may_ask_for_a_password() => harness.RunAsync(async () =>
    {
        using var proxy = new LocalProxy { SiteAccount = "ann:pass" };
        await WithEngineAsync(s => { Use(s, proxy); s.Set(BrowserSettings.HttpsMode, HttpsMode.Off); }, async (_, open) =>
        {
            using var page = open("http://members.example/");
            page.View.SignInRequested += (_, request) => { Assert.False(request.IsProxy); request.Answer("ann", "pass"); };
            await page.TitleAsync("Page members.example/");
        });
    });
}

/// <summary>Plays the whole web: every http address gets a page with its name, and there is no encryption.</summary>
internal sealed class LocalProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public LocalProxy()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }
    /// <summary>The beginning of every title. Without it a title would look like the address that Chromium shows while there is no page.</summary>
    public string Name { get; init; } = "Page ";
    public string? Account { get; init; }
    public string? SiteAccount { get; init; }
    public ConcurrentQueue<string> Requests { get; } = [];

    public void Dispose() => _listener.Dispose();

    private async Task AcceptAsync()
    {
        while (true)
        {
            try { _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { return; }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                if (await reader.ReadLineAsync() is not { } request) return;
                var headers = new List<string>();
                while (await reader.ReadLineAsync() is { Length: > 0 } line) headers.Add(line);
                Requests.Enqueue(request[..request.LastIndexOf(' ')]);
                var address = request.Split(' ')[1];
                string answer;
                if (Account is not null && !Has("Proxy-Authorization", Account)) answer = Write("407 Proxy Authentication Required", "Proxy-Authenticate: Basic realm=\"test\"\r\n", "");
                else if (request.StartsWith("CONNECT", StringComparison.Ordinal)) answer = Write("502 Bad Gateway", "", "");
                else if (SiteAccount is not null && !Has("Authorization", SiteAccount)) answer = Write("401 Unauthorized", "WWW-Authenticate: Basic realm=\"test\"\r\n", "");
                else answer = Write("200 OK", "", $"<title>{Name}{address["http://".Length..]}</title>");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));

                bool Has(string header, string account) => headers.Any(h => h.Equals($"{header}: Basic {Convert.ToBase64String(Encoding.ASCII.GetBytes(account))}", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or SocketException) { }
        }

        static string Write(string status, string headers, string body) => $"HTTP/1.1 {status}\r\n{headers}Content-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
    }
}