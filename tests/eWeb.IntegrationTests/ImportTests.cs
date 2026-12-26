using System.IO;
using eWeb.Backup;
using eWeb.Core;
using eWeb.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Imports from files that a real Chromium wrote, so a change of its formats is noticed.</summary>
public sealed class ImportTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    [Fact]
    public Task Files_of_a_real_chromium_can_be_read() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, "chromium"));
        var engine = harness.CreateEngine(paths, harness.Shield);
        await engine.StartAsync();
        using var site = new LocalSite();
        site.Add("/inside", "<title>Inside</title>");
        var address = site.Add("/seen", "<title>Seen</title><iframe src=/inside></iframe>");
        using (var page = harness.Place(engine.CreateView(address, isPrivate: false)))
        {
            await page.TitleAsync("Seen");
            // Chromium writes its history every few seconds.
            await Task.Delay(TimeSpan.FromSeconds(12));
        }
        await engine.StopAsync();

        using var database = new ProfileDatabase(new ProfilePaths(Path.Combine(harness.Paths.Root, "target")), NullLogger<ProfileDatabase>.Instance);
        var settings = new SettingsService(database, NullLogger<SettingsService>.Instance);
        var history = new HistoryService(database, settings, TimeProvider.System);
        var bookmarks = new BookmarkService(database, TimeProvider.System);
        await bookmarks.StartAsync();
        var import = new BrowserImport(new ProfilePaths(Path.Combine(harness.Paths.Root, "target")), bookmarks, history, new SearchEngineStore(database, settings), settings, NullLogger<BrowserImport>.Instance);
        var result = await import.ImportAsync(new("Chromium", "Test", Path.Combine(paths.Engine, "EBWebView", "Default"), IsFirefox: false), ImportParts.History | ImportParts.SearchEngines | ImportParts.Settings);

        Assert.Empty(result.Problems);
        var visit = Assert.Single(await history.GetVisitsAsync(new()));
        Assert.Equal((address.AbsoluteUri, "Seen"), (visit.Address, visit.Title));
        Assert.InRange(DateTimeOffset.UtcNow - visit.Time, TimeSpan.Zero, TimeSpan.FromMinutes(2));
    });
}