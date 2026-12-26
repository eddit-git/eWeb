using System.Text;
using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>What the sniffer sees of real pages.</summary>
public sealed class NetworkTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    private static NetworkEntry? Find(IBrowserView view, string path) => view.Network.Entries.LastOrDefault(e => new Uri(e.Address).PathAndQuery == path);

    [Fact]
    public Task A_live_stream_in_a_frame_of_another_site_is_recorded() => harness.RunAsync(async () =>
    {
        _site.ResponseHeaders["/live.m3u8"] = "Content-Type: application/vnd.apple.mpegurl\r\nSet-Cookie: sid=secret";
        _site.Add("/live.m3u8", "#EXTM3U\n#EXTINF:2,\n/1.ts");
        _site.ResponseHeaders["/1.ts"] = "Content-Type: video/mp2t";
        _site.Add("/1.ts", new string('x', 4000));
        _site.Add("/player", "<script>document.cookie = 'sid=secret'; setInterval(() => fetch('/live.m3u8').then(r => r.text()).then(() => fetch('/1.ts')), 300)</script>");
        // Chromium runs this frame in a process of its own.
        using var page = harness.Open(_site.Add("/", $"<title>Ready</title><iframe src=\"{new Uri(_site.BaseAddress, "/player").AbsoluteUri.Replace("localhost", "127.0.0.1")}\"></iframe>"));
        await page.UntilAsync(v => v.Network.Entries.Count(e => e is { Media: MediaKind.HlsPlaylist, IsFinished: true }) > 1 && Find(v, "/1.ts") is not null, "the playlist of the frame");
        var playlist = page.View.Network.Entries.First(e => e is { Media: MediaKind.HlsPlaylist, IsFinished: true });
        Assert.Equal((200, "127.0.0.1", ""), (playlist.Status, new Uri(playlist.Address).Host, playlist.Error));
        Assert.True(playlist.Bytes > 0);
        Assert.NotNull(playlist.Duration);
        Assert.Equal("#EXTM3U\n#EXTINF:2,\n/1.ts", Encoding.UTF8.GetString((await page.View.GetBodyAsync(playlist))!));
        Assert.Contains(page.View.Network.Entries, e => e is { Media: MediaKind.Segment, Bytes: >= 4000 });
        Assert.DoesNotContain(page.View.Network.Entries, e => e.RequestHeaders.Concat(e.ResponseHeaders).Any(h => h.Value.Contains("secret", StringComparison.Ordinal)));
    });

    [Fact]
    public Task Pages_redirects_errors_and_workers_are_recorded() => harness.RunAsync(async () =>
    {
        _site.Add("/worker.js", "setTimeout(() => fetch('/from-worker'), 300)");
        _site.ResponseHeaders["/worker.js"] = "Content-Type: text/javascript";
        _site.Add("/from-worker", "ok");
        using var page = harness.Open(_site.Add("/start", "<title>Start</title><img src=/missing.png><script>new Worker('/worker.js')</script>"));
        await page.UntilAsync(v => Find(v, "/missing.png") is { IsFinished: true } && Find(v, "/from-worker") is { IsFinished: true }, "every request");
        Assert.Equal((ResourceKind.Document, 200), (Find(page.View, "/start")!.Kind, Find(page.View, "/start")!.Status));
        Assert.Equal((ResourceKind.Image, 404), (Find(page.View, "/missing.png")!.Kind, Find(page.View, "/missing.png")!.Status));

        page.View.Navigate(_site.Add("/next", "<title>Next</title>"));
        await page.TitleAsync("Next");
        await page.UntilAsync(v => Find(v, "/next") is { IsFinished: true }, "the next page");
        Assert.Null(Find(page.View, "/start"));
    });

    [Fact]
    public Task Nothing_is_recorded_when_the_setting_is_off() => harness.RunAsync(async () =>
    {
        harness.Settings.Set(BrowserSettings.RecordNetwork, false);
        try
        {
            using var page = harness.Open(_site.Add("/off", "<title>Off</title>"));
            await page.TitleAsync("Off");
            Assert.Empty(page.View.Network.Entries);
            harness.Settings.Set(BrowserSettings.RecordNetwork, true);
            await Task.Delay(200);
            page.View.Reload(false);
            await page.UntilAsync(v => Find(v, "/off") is { IsFinished: true }, "recording after the setting was turned on");
        }
        finally { harness.Settings.Set(BrowserSettings.RecordNetwork, true); }
    });
}
