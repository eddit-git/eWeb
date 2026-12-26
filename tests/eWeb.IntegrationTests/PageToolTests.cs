using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using eWeb.Core;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

public sealed class PageToolTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    private static Task<string> EvaluateAsync(BrowserHarness.TestPage page, string script) => ((WebView2)page.View.Element).ExecuteScriptAsync(script);

    private static async Task UntilAsync(Func<Task<bool>> condition, string description)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < deadline; await Task.Delay(50)) if (await condition()) return;
        throw new TimeoutException(description);
    }

    /// <summary>The brightness of a corner of the page, from 0 to 255.</summary>
    private static async Task<int> GetBrightnessAsync(BrowserHarness.TestPage page)
    {
        var picture = new FormatConvertedBitmap(BitmapFrame.Create(new MemoryStream((await page.View.TakePictureAsync(wholePage: false)).Png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Gray8, null, 0);
        var pixel = new byte[1];
        picture.CopyPixels(new Int32Rect(3, 3, 1, 1), pixel, 1, 0);
        return pixel[0];
    }

    [Fact]
    public Task Sites_are_darkened_and_styled_as_the_user_wants() => harness.RunAsync(async () =>
    {
        const string Color = "getComputedStyle(document.querySelector('p')).color";
        // A policy as strict as this one forbids every style that comes with the page.
        var address = _site.Add("/", "<meta http-equiv=Content-Security-Policy content=\"default-src 'none'\"><title>Light</title><p>Text");
        using var page = harness.Open(address);
        await page.TitleAsync("Light");
        Assert.InRange(await GetBrightnessAsync(page), 250, 255);

        await harness.Looks.SetAsync(new SiteLook(address.IdnHost, SiteDarkness.Darkened, "p { color: rgb(1, 2, 3) !important }"));
        await UntilAsync(async () => await GetBrightnessAsync(page) < 60, "a dark page");
        await UntilAsync(async () => await EvaluateAsync(page, Color) == "\"rgb(1, 2, 3)\"", "own rules");

        page.View.Navigate(_site.Add("/two", "<title>Second</title><p>Text"));
        await page.TitleAsync("Second");
        await UntilAsync(async () => await GetBrightnessAsync(page) < 60 && await EvaluateAsync(page, Color) == "\"rgb(1, 2, 3)\"", "the look on the next page");

        harness.Settings.Set(BrowserSettings.DarkenWebsites, true);
        await harness.Looks.SetAsync(new SiteLook(address.IdnHost, SiteDarkness.Original, ""));
        await UntilAsync(async () => await GetBrightnessAsync(page) > 250 && await EvaluateAsync(page, Color) != "\"rgb(1, 2, 3)\"", "the original look");
        await harness.Looks.SetAsync(new SiteLook(address.IdnHost, SiteDarkness.General, ""));
        await UntilAsync(async () => await GetBrightnessAsync(page) < 60, "what applies to all sites");
        harness.Settings.Set(BrowserSettings.DarkenWebsites, false);
        await UntilAsync(async () => await GetBrightnessAsync(page) > 250, "the end of it");
    });

    [Fact]
    public Task Texts_can_be_replaced_and_restored() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/", "<title>Texts</title><h1>Hello <b>big</b> world</h1><p>123</p><pre>code</pre><p hidden>secret</p><p translate=no>Name</p><p>End</p>"));
        await page.TitleAsync("Texts");
        Assert.Equal(["Hello", "big", "world", "End"], await page.View.GetTextsAsync());
        await page.View.ReplaceTextsAsync(0, ["Witaj", "wielki"]);
        await page.View.ReplaceTextsAsync(2, ["świecie</h1><img>"]);
        Assert.True(page.View.IsTranslated);
        Assert.Equal("\"Witaj wielki świecie</h1><img>\"", (await EvaluateAsync(page, "document.querySelector('h1').textContent")).Replace("\\u003C", "<"));
        Assert.Equal("\"undefined\"", await EvaluateAsync(page, "typeof eWebTexts"));
        await page.View.RestoreTextsAsync();
        Assert.False(page.View.IsTranslated);
        Assert.Equal("\"Hello big world\"", await EvaluateAsync(page, "document.querySelector('h1').textContent"));
    });

    [Fact]
    public Task A_video_moves_into_a_small_window_and_back() => harness.RunAsync(async () =>
    {
        using var empty = harness.Open(_site.Add("/none", "<title>None</title>"));
        await empty.TitleAsync("None");
        Assert.False(await empty.View.TogglePictureInPictureAsync());

        using var page = harness.Open(_site.Add("/", "<canvas></canvas><video muted width=300 height=200></video><script>const c = document.querySelector('canvas'), v = document.querySelector('video'); setInterval(() => c.getContext('2d').fillRect(0, 0, Math.random() * 99, 9), 50); v.srcObject = c.captureStream(); v.play().then(() => document.title = 'Playing')</script>"));
        await page.TitleAsync("Playing");
        Assert.True(await page.View.TogglePictureInPictureAsync());
        Assert.Equal("true", await EvaluateAsync(page, "document.pictureInPictureElement === v"));
        Assert.True(await page.View.TogglePictureInPictureAsync());
        Assert.Equal("true", await EvaluateAsync(page, "document.pictureInPictureElement === null"));
    });
}