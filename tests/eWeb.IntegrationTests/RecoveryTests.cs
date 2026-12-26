using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using eWeb.Core;
using eWeb.Diagnostics;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Counts processes and memory, so nothing else may run meanwhile.</summary>
[CollectionDefinition(nameof(RecoveryTests), DisableParallelization = true)]
public sealed class AloneCollection;

/// <summary>What happens when parts of Chromium end, and whether closed pages really go away.</summary>
[Collection(nameof(RecoveryTests))]
public sealed class RecoveryTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    private static async Task UntilAsync(Func<bool> condition, string what, Func<string>? state = null)
    {
        for (var i = 0; i < 300; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail($"Timed out waiting for {what}. {state?.Invoke()}");
    }

    private static IReadOnlyList<EngineProcess> ProcessesOf(ProfilePaths paths) => [.. new DiagnosticsService().GetEngineProcesses().Where(p => p.CommandLine.Contains(paths.Root, StringComparison.OrdinalIgnoreCase))];

    private static void End(EngineProcess process)
    {
        try
        {
            using var running = Process.GetProcessById(process.ProcessId);
            running.Kill();
        }
        // Chromium replaced it meanwhile.
        catch (ArgumentException) { }
    }

    [Fact]
    public Task Pages_can_be_loaded_again_after_all_of_chromium_ended() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, "ended"));
        var engine = harness.CreateEngine(paths, harness.Shield);
        await engine.StartAsync();
        using var site = new LocalSite();
        var address = site.Add("/", "<title>Here</title>");
        var page = harness.Place(engine.CreateView(address, isPrivate: false));
        await page.TitleAsync("Here");
        var notices = new List<PageNotice>();
        page.View.NoticeRaised += (_, notice) => notices.Add(notice);

        End(ProcessesOf(paths).First(p => p.Type == "browser"));
        await UntilAsync(() => notices.Count > 0, "the notice");
        Assert.Equal(PageNoticeKind.PageCrashed, notices[0].Kind);
        page.Dispose();

        using (var again = harness.Place(engine.CreateView(address, isPrivate: false))) await again.TitleAsync("Here");
        await engine.StopAsync();
        Assert.Empty(ProcessesOf(paths));
    });

    [Fact]
    public Task A_graphics_process_that_keeps_ending_is_reported_once() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, "graphics"));
        var engine = harness.CreateEngine(paths, harness.Shield);
        var advice = new List<EngineAdvice>();
        engine.Advised += (_, kind) => advice.Add(kind);
        await engine.StartAsync();
        using var site = new LocalSite();
        using (var page = harness.Place(engine.CreateView(site.Add("/", "<title>Here</title>"), isPrivate: false)))
        {
            await page.TitleAsync("Here");
            for (var i = 0; i < 8 && advice.Count == 0; i++)
            {
                await UntilAsync(() => ProcessesOf(paths).Any(p => p.Type == "gpu-process"), "the graphics process");
                await Task.Delay(2200);
                End(ProcessesOf(paths).First(p => p.Type == "gpu-process"));
            }
            await UntilAsync(() => advice.Count > 0, "the advice");
            // The page itself survives.
            page.View.Navigate(site.Add("/next", "<title>Next</title>"));
            await page.TitleAsync("Next");
        }
        Assert.Equal([EngineAdvice.GraphicsFailing], advice);
        await engine.StopAsync();
    });

    [Fact]
    public Task Closed_pages_leave_neither_processes_nor_memory_behind() => harness.RunAsync(async () =>
    {
        var paths = new ProfilePaths(Path.Combine(harness.Paths.Root, "leaks"));
        var engine = harness.CreateEngine(paths, harness.Shield);
        await engine.StartAsync();
        using var site = new LocalSite();
        var address = site.Add("/", "<title>Here</title>");
        using var keeper = harness.Place(engine.CreateView(address, isPrivate: false));
        await keeper.TitleAsync("Here");
        await OpenAndCloseAsync();
        var before = ProcessesOf(paths).Count;

        var pages = new List<WeakReference>();
        for (var i = 0; i < 6; i++) pages.Add(await OpenAndCloseAsync());
        await UntilAsync(() => ProcessesOf(paths).Count <= before, "the processes of closed pages to end");
        await UntilAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            // The last one may still be held by the dispatcher.
            return pages.Count(p => p.IsAlive) <= 1;
        }, "closed pages to be freed", () => $"{pages.Count(p => p.IsAlive)} left");
        keeper.Dispose();
        await engine.StopAsync();

        [MethodImpl(MethodImplOptions.NoInlining)]
        async Task<WeakReference> OpenAndCloseAsync()
        {
            using var page = harness.Place(engine.CreateView(address, isPrivate: false));
            await page.TitleAsync("Here");
            return new WeakReference(page.View);
        }
    });
}