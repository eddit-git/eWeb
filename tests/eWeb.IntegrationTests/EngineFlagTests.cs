using System.IO;
using System.Net.Http;
using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Starts Chromium with the experiments whose effect a page can see, and looks at the effect.</summary>
public sealed class EngineFlagTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    private const string Report = """
        <title>-</title><canvas id=c></canvas><script>
        const read = run => { try { return String(run()) } catch (e) { return 'refused' } };
        c.getContext('2d').fillRect(0, 0, 5, 5);
        document.title = JSON.stringify({
            'no-webgl': read(() => !document.createElement('canvas').getContext('webgl')),
            'no-canvas': read(() => c.toDataURL().length > 0),
            'no-speech': read(() => typeof webkitSpeechRecognition),
            'js-gc': read(() => typeof gc),
            'autoplay': read(() => new AudioContext().state),
            'web-platform': read(() => Object.getOwnPropertyNames(window).length),
        });</script>
        """;

    private async Task<System.Text.Json.JsonElement> ReadAsync(string flags)
    {
        using var site = new LocalSite();
        harness.Settings.Set(BrowserSettings.EngineFlags, flags);
        var engine = harness.CreateEngine(new ProfilePaths(Path.Combine(harness.Paths.Root, Guid.NewGuid().ToString("N"))), harness.Shield);
        try
        {
            await engine.StartAsync();
            Assert.Equal(flags, EngineFlag.Write(engine.ActiveFlags));
            using var page = harness.Place(engine.CreateView(site.Add("/", Report), isPrivate: false));
            await page.UntilAsync(v => v.Title.StartsWith('{'), "the report");
            return System.Text.Json.JsonDocument.Parse(page.View.Title).RootElement;
        }
        finally
        {
            await engine.StopAsync();
            harness.Settings.Reset(BrowserSettings.EngineFlags);
        }
    }

    [Fact]
    public Task Experiments_change_what_pages_can_do() => harness.RunAsync(async () =>
    {
        var normal = await ReadAsync("");
        var changed = await ReadAsync("js-gc,no-speech,no-webgl,no-canvas");
        foreach (var name in new[] { "no-webgl", "no-canvas", "no-speech", "js-gc" }) Assert.NotEqual($"{name} {normal.GetProperty(name)}", $"{name} {changed.GetProperty(name)}");
        Assert.True(int.Parse((await ReadAsync("web-platform")).GetProperty("web-platform").GetString()!) > int.Parse(normal.GetProperty("web-platform").GetString()!));
    });

    [Fact]
    public Task Experiments_that_end_eweb_are_turned_off() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, "flags"));
        Directory.CreateDirectory(paths.Root);
        // As left behind by a run that ended within the first minute.
        await File.WriteAllTextAsync(paths.ExperimentMark, "js-gc");
        harness.Settings.Set(BrowserSettings.EngineFlags, "js-gc");
        var engine = harness.CreateEngine(paths, harness.Shield);
        await engine.StartAsync();
        Assert.Equal((true, 0, ""), (engine.HasResetFlags, engine.ActiveFlags.Count, harness.Settings.Get(BrowserSettings.EngineFlags)));
        await engine.StopAsync();
        Assert.False(File.Exists(paths.ExperimentMark));
    });

    [Fact]
    public Task Safe_mode_runs_without_experiments() => harness.RunAsync(async () =>
    {
        harness.Settings.Set(BrowserSettings.EngineFlags, "js-gc");
        harness.IsSafeMode = true;
        var engine = harness.CreateEngine(new ProfilePaths(Path.Combine(harness.Paths.Root, "safe")), harness.Shield);
        harness.IsSafeMode = false;
        await engine.StartAsync();
        using var site = new LocalSite();
        using (var page = harness.Place(engine.CreateView(site.Add("/", "<title>Ready</title>"), isPrivate: false))) await page.TitleAsync("Ready");
        Assert.Empty(engine.ActiveFlags);
        await engine.StopAsync();
        Assert.Equal("", harness.Settings.Get(BrowserSettings.EngineFlags));
    });
}