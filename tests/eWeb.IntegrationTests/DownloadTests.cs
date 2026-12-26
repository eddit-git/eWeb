using System.IO;
using System.Net;
using System.Text;
using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

public sealed class DownloadTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();
    private readonly SlowFile _slow = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("eweb-downloads-").FullName;

    public void Dispose()
    {
        _site.Dispose();
        _slow.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public Task A_page_can_save_a_file() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");
        page.View.Navigate(_site.Add("/download", "data"));
        await Until(() => offers.Count == 1, "the offer");
        Assert.Equal("file.bin", Path.GetFileName(offers[0].Path));
        Assert.False(page.View.IsLoading);

        var transfer = offers[0].Accept(Path.Combine(_folder, "own name.bin"));
        await Until(() => transfer.State == TransferState.Completed, "the end");
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(_folder, "own name.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(4, transfer.Received);
        // A download is not a failed page.
        await Task.Delay(500);
        Assert.Empty(page.Notices);
    });

    [Fact]
    public Task A_refused_file_is_not_written() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");
        page.View.Navigate(_site.Add("/download", "data"));
        await Until(() => offers.Count == 1, "the offer");
        offers[0].Refuse();
        await Task.Delay(500);
        Assert.False(File.Exists(offers[0].Path));
        Assert.Empty(page.Notices);
    });

    [Fact]
    public Task Pausing_stops_the_bytes_and_resuming_continues_where_it_stopped() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        await page.TitleAsync("Ready");
        page.View.Navigate(_slow.Address);
        await Until(() => offers.Count == 1, "the offer");
        var path = Path.Combine(_folder, "slow.bin");
        var transfer = offers[0].Accept(path);
        Assert.Equal(_slow.Content.Length, transfer.Total);
        await Until(() => transfer.Received > 0, "the first bytes");

        transfer.Pause();
        await Until(() => transfer.State == TransferState.Paused, "the pause");
        await Task.Delay(400);
        var received = transfer.Received;
        await Task.Delay(700);
        Assert.Equal(received, transfer.Received);
        Assert.True(received < _slow.Content.Length);

        _slow.IsFast = true;
        transfer.Resume();
        await Until(() => transfer.State == TransferState.Completed, "the end");
        Assert.Equal(_slow.Content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    });

    [Fact]
    public Task Cancelling_leaves_nothing_behind() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        using var page = harness.Open(_slow.Address);
        await Until(() => offers.Count == 1, "the offer");
        var transfer = offers[0].Accept(Path.Combine(_folder, "slow.bin"));
        await Until(() => transfer.Received > 0, "the first bytes");
        transfer.Cancel();
        await Until(() => transfer.State == TransferState.Cancelled, "the end");
        await Until(() => Directory.GetFiles(_folder).Length == 0, "the folder to be empty");
    });

    [Fact]
    public Task A_download_survives_the_tab_it_started_in() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        var page = harness.Open(_slow.Address);
        await Until(() => offers.Count == 1, "the offer");
        var path = Path.Combine(_folder, "slow.bin");
        var transfer = offers[0].Accept(path);
        await Until(() => transfer.Received > 0, "the first bytes");
        page.Dispose();
        _slow.IsFast = true;
        await Until(() => transfer.State != TransferState.Running, "the end");
        Assert.Equal((TransferState.Completed, ""), (transfer.State, transfer.Problem));
        Assert.Equal(_slow.Content.Length, new FileInfo(path).Length);
    });

    [Theory]
    [InlineData("text/html", "<title>A page</title>")]
    [InlineData("image/png", "not really")]
    [InlineData("text/plain", "words")]
    [InlineData("video/mp4", "film")]
    public Task Any_address_can_be_saved_instead_of_shown(string type, string content) => harness.RunAsync(async () =>
    {
        var offers = Collect();
        _site.ResponseHeaders["/item"] = "Content-Type: " + type;
        await harness.Engine.DownloadAsync(_site.Add("/item", content), _site.BaseAddress, isPrivate: false);
        var transfer = Assert.Single(offers).Accept(Path.Combine(_folder, "item"));
        await Until(() => transfer.State == TransferState.Completed, "the end");
        Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(_folder, "item"), TestContext.Current.CancellationToken));
        Assert.Contains("Referer: " + _site.BaseAddress, _site.RequestHeaders["/item"]);
    });

    [Fact]
    public Task Saving_follows_redirects_and_reports_errors() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        var error = await Assert.ThrowsAsync<DownloadException>(() => harness.Engine.DownloadAsync(new Uri(_site.BaseAddress, "/missing"), null, isPrivate: false));
        Assert.Contains("404", error.Message);
        await Assert.ThrowsAsync<DownloadException>(() => harness.Engine.DownloadAsync(new Uri("file:///C:/Windows/win.ini"), null, isPrivate: false));
        Assert.Empty(offers);
    });

    [Fact]
    public Task A_page_that_was_only_a_file_says_so_and_others_do_not() => harness.RunAsync(async () =>
    {
        var offers = Collect();
        var only = 0;
        using var empty = harness.Open(_site.Add("/download", "data"));
        empty.View.OnlyDownloaded += (_, _) => only++;
        await Until(() => only == 1, "the news");
        using var page = harness.Open(_site.Add("/", "<title>Ready</title>"));
        page.View.OnlyDownloaded += (_, _) => only++;
        await page.TitleAsync("Ready");
        page.View.Navigate(new Uri(_site.BaseAddress, "/download"));
        await Until(() => offers.Count == 2, "the second offer");
        await Task.Delay(300);
        Assert.Equal(1, only);
        foreach (var offer in offers) offer.Refuse();
    });

    [Fact]
    public Task The_text_of_an_article_is_found_among_everything_else() => harness.RunAsync(async () =>
    {
        var words = string.Join(" ", Enumerable.Repeat("These are words of the story.", 12));
        using var page = harness.Open(_site.Add("/story", $"""
            <title>Site | Story</title><meta name=author content="Somebody"><nav><p>{words}</p></nav>
            <main><h1>Story</h1><p>First. {words}</p><div style="display:none"><p>Hidden. {words}</p></div><h2>Part</h2><p>Second. <b>bold</b> {words}</p><ul><li>One thing</li></ul><pre>code</pre></main>
            <footer><p>Imprint. {words}</p></footer><script>document.title = "Ready"</script>
            """));
        await page.TitleAsync("Ready");
        var article = await page.View.GetArticleAsync();
        Assert.NotNull(article);
        Assert.Equal(("Story", "Somebody"), (article.Title, article.Byline));
        Assert.Equal([ArticleBlockKind.Paragraph, ArticleBlockKind.Heading, ArticleBlockKind.Paragraph, ArticleBlockKind.ListItem, ArticleBlockKind.Code], article.Blocks.Select(b => b.Kind));
        Assert.StartsWith("First.", article.Blocks[0].Text);
        Assert.StartsWith("Second. bold", article.Blocks[2].Text);
        page.View.Navigate(_site.Add("/short", "<title>Short</title><p>Hello</p>"));
        await page.TitleAsync("Short");
        Assert.Null(await page.View.GetArticleAsync());
    });

    private List<DownloadOffer> Collect()
    {
        var offers = new List<DownloadOffer>();
        harness.Engine.DownloadOffered += (_, offer) => offers.Add(offer);
        return offers;
    }

    private static async Task Until(Func<bool> condition, string description)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < deadline; await Task.Delay(25))
            if (condition()) return;
        throw new TimeoutException("Timed out waiting for " + description);
    }
}

/// <summary>Serves one file slowly and supports ranges, as download servers do.</summary>
internal sealed class SlowFile : IDisposable
{
    private readonly HttpListener _listener = new();

    public SlowFile()
    {
        Content = new byte[4_000_000];
        new Random(1).NextBytes(Content);
        for (var port = Random.Shared.Next(20000, 60000); ; port++)
        {
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add($"http://localhost:{port}/");
            try { _listener.Start(); Address = new Uri($"http://localhost:{port}/slow.bin"); break; }
            catch (HttpListenerException) when (port < 65000) { _listener = new(); }
        }
        _ = ServeAsync();
    }

    public byte[] Content { get; }
    public Uri Address { get; }
    public bool IsFast { get; set; }
    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }
            _ = AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            var start = context.Request.Headers["Range"] is { } range ? int.Parse(range["bytes=".Length..].Split('-')[0]) : 0;
            var response = context.Response;
            response.ContentType = "application/octet-stream";
            response.Headers["Accept-Ranges"] = "bytes";
            response.Headers["ETag"] = "\"1\"";
            response.ContentLength64 = Content.Length - start;
            if (context.Request.Headers["Range"] is not null)
            {
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {start}-{Content.Length - 1}/{Content.Length}";
            }
            for (var at = start; at < Content.Length; at += 40_000)
            {
                await response.OutputStream.WriteAsync(Content.AsMemory(at, Math.Min(40_000, Content.Length - at)));
                if (!IsFast) await Task.Delay(60);
            }
            response.Close();
        }
        // The browser hangs up when a download is paused for long or cancelled.
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException) { }
    }
}