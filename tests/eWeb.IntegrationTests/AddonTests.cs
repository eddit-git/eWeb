using System.IO;
using System.Net.Http;
using System.Text.Json;
using eWeb.Core;
using eWeb.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>The built-in add-ons in the real engine.</summary>
public sealed class AddonTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    private async Task<AddonService> StartAsync()
    {
        var service = new AddonService(harness.Paths, new BuiltInAddons(Path.Combine(AppContext.BaseDirectory, "addons")), harness.Engine, harness.Settings, new HttpClient(), new StartOptions(false), NullLogger<AddonService>.Instance);
        await service.StartAsync();
        await service.RefreshAsync();
        return service;
    }

    private static async Task<InstalledAddon> InstallAsync(AddonService service, string id)
    {
        using var package = await service.PrepareAsync(service.Catalog.Single(a => a.Id == id), CancellationToken.None);
        await service.InstallAsync(package);
        return service.Installed.Single(a => a.CatalogId == id);
    }

    private static Task<string> EvaluateAsync(object element, string script) => ((WebView2)element).ExecuteScriptAsync(script);

    private static async Task UntilAsync(object element, string script, string expected)
    {
        var answer = "";
        await ((WebView2)element).EnsureCoreWebView2Async();
        for (var attempt = 0; attempt < 200; attempt++, await Task.Delay(50))
            if ((answer = await EvaluateAsync(element, script)) == expected) return;
        throw new TimeoutException($"{script} is {answer} instead of {expected}");
    }

    /// <summary>A key press that pages cannot tell from a real one.</summary>
    private static async Task PressAsync(BrowserHarness.TestPage page, string code, string key, int modifiers)
    {
        var core = ((WebView2)page.View.Element).CoreWebView2;
        foreach (var type in new[] { "rawKeyDown", "keyUp" })
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type, code, key, modifiers }));
    }

    private const int Alt = 1, Shift = 8;
    private const string IsDark = "getComputedStyle(document.documentElement).filter.includes('invert')";

    [Fact]
    public Task Dark_Pages_darkens_bright_pages_only() => harness.RunAsync(async () =>
    {
        using var service = await StartAsync();
        var addon = await InstallAsync(service, "dark-pages");
        Assert.True(addon.IsEnabled);
        using var bright = harness.Open(_site.Add("/bright", "<title>Bright</title><body>text"));
        await UntilAsync(bright.View.Element, IsDark, "true");
        using var dark = harness.Open(_site.Add("/dark", "<title>Dark</title><body style='background:#111'>text"));
        using var secret = harness.Open(new Uri(_site.BaseAddress, "/bright"), isPrivate: true);
        await dark.TitleAsync("Dark");
        await secret.TitleAsync("Bright");
        await Task.Delay(500);
        Assert.Equal("false", await EvaluateAsync(dark.View.Element, IsDark));
        // Chromium keeps add-ons out of private pages.
        Assert.Equal("false", await EvaluateAsync(secret.View.Element, IsDark));

        // The popup changes pages that are open.
        var view = harness.Engine.CreateAddonView(addon.Popup!);
        (double Width, double Height) size = default;
        view.Measured += (_, measured) => size = measured;
        harness.Show(view.Element);
        await UntilAsync(view.Element, "document.title", "\"Dark Pages\"");
        await UntilAsync(view.Element, "document.getElementById('strength').value", "\"92\"");
        await EvaluateAsync(view.Element, "document.getElementById('enabled').click()");
        await UntilAsync(bright.View.Element, IsDark, "false");
        for (var i = 0; i < 100 && size.Width == 0; i++) await Task.Delay(50);
        Assert.Equal(320, size.Width);
        Assert.InRange(size.Height, 100, 400);
        // A popup cannot be led to a website.
        Uri? opened = null;
        view.LinkOpened += (_, address) => opened = address;
        await EvaluateAsync(view.Element, "location.href = 'https://example.com/'");
        for (var i = 0; i < 100 && opened is null; i++) await Task.Delay(50);
        Assert.Equal("example.com", opened?.Host);
        await UntilAsync(view.Element, "document.title", "\"Dark Pages\"");
        view.Dispose();

        await PressAsync(bright, "KeyD", "D", Alt | Shift);
        await UntilAsync(bright.View.Element, IsDark, "true");
        await service.SetEnabledAsync(service.Installed.Single(a => a.Key == addon.Key), false);
        bright.View.Reload(ignoreCache: true);
        await UntilAsync(bright.View.Element, $"document.readyState + {IsDark}", "\"completefalse\"");
        await service.RemoveAsync(addon);
        Assert.DoesNotContain(service.Installed, a => a.CatalogId == "dark-pages");
    });

    [Fact]
    public Task Json_Viewer_shows_a_tree() => harness.RunAsync(async () =>
    {
        using var service = await StartAsync();
        var addon = await InstallAsync(service, "json-viewer");
        _site.ResponseHeaders["/data.json"] = "Content-Type: application/json";
        using var page = harness.Open(_site.Add("/data.json", """{"name":"<b>x</b>","list":[1,2,3],"link":"https://example.com/"}"""));
        await UntilAsync(page.View.Element, "document.querySelectorAll('main .eweb-json-key').length", "6");
        Assert.Equal("\"\\\"<b>x</b>\\\"\"".Replace("<", "\\u003C", StringComparison.Ordinal), await EvaluateAsync(page.View.Element, "document.querySelector('.eweb-json-string').textContent"));
        Assert.Equal("0", await EvaluateAsync(page.View.Element, "document.querySelectorAll('main b').length"));
        await service.RemoveAsync(addon);
    });

    [Fact]
    public Task Video_Speed_and_Free_Copy_answer_to_their_keys() => harness.RunAsync(async () =>
    {
        using var service = await StartAsync();
        var speed = await InstallAsync(service, "video-speed");
        var copy = await InstallAsync(service, "free-copy");
        await InstallAsync(service, "floating-video");
        using var page = harness.Open(_site.Add("/video", "<title>Video</title><style>body{user-select:none}</style><video></video><p>text</p><script>addEventListener('copy', e => e.preventDefault())</script>"));
        await page.TitleAsync("Video");
        await Task.Delay(300);
        await PressAsync(page, "Period", ".", Alt);
        await UntilAsync(page.View.Element, "document.querySelector('video').playbackRate", "1.25");
        await PressAsync(page, "Digit0", "0", Alt);
        await UntilAsync(page.View.Element, "document.querySelector('video').playbackRate", "1");

        const string CanCopy = "(() => { const e = new Event('copy', { cancelable: true, bubbles: true }); document.body.dispatchEvent(e); return getComputedStyle(document.querySelector('p')).userSelect + e.defaultPrevented; })()";
        Assert.Equal("\"nonetrue\"", await EvaluateAsync(page.View.Element, CanCopy));
        await PressAsync(page, "KeyC", "C", Alt | Shift);
        await UntilAsync(page.View.Element, CanCopy, "\"textfalse\"");
        await service.RemoveAsync(speed);
        await service.RemoveAsync(copy);
    });

    [Fact]
    public Task Damaged_addons_are_refused_and_websites_cannot_open_addon_pages() => harness.RunAsync(async () =>
    {
        using var service = await StartAsync();
        var folder = Path.Combine(harness.Paths.Root, "broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """{"manifest_version":3,"name":"Broken","version":"1","background":{"service_worker":"missing.js"},"content_scripts":[{"matches":["nonsense"],"js":["missing.js"]}]}""");
        using (var package = await service.PrepareAsync(folder)) await Assert.ThrowsAsync<AddonException>(() => service.InstallAsync(package));
        Assert.DoesNotContain(service.Installed, a => a.Manifest.Name == "Broken");
        Assert.Throws<ArgumentException>(() => harness.Engine.CreateAddonView(new Uri("https://example.com/")));

        var addon = await InstallAsync(service, "dark-pages");
        using var page = harness.Open(_site.Add("/jump", $"<title>Here</title><script>setTimeout(() => {{ location.href = '{addon.Popup}'; }}, 200)</script>"));
        await page.TitleAsync("Here");
        await Task.Delay(800);
        // Chromium puts its error page there instead.
        Assert.Equal("\"chrome-error:\"", await EvaluateAsync(page.View.Element, "location.protocol"));
        await service.RemoveAsync(addon);
    });
}
