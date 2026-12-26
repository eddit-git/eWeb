using eWeb.Core;
using Xunit;

namespace eWeb.IntegrationTests;

public sealed class ProcessTests(BrowserHarness harness) : IClassFixture<BrowserHarness>
{
    [Fact]
    public Task A_page_process_can_be_ended_and_the_page_comes_back() => harness.RunAsync(async () =>
    {
        using var site = new LocalSite();
        var address = site.Add("/", "<title>Ready</title>");
        using var page = harness.Open(address);
        await page.TitleAsync("Ready");
        var processes = await harness.Engine.GetProcessesAsync();
        var own = Assert.Single(processes, p => p.Pages.Contains(page.View));
        // Only processes of pages may end, not the engine itself or another program.
        Assert.False(await harness.Engine.EndPageProcessAsync(processes.First(p => p.Kind == "Browser").Id));
        Assert.False(await harness.Engine.EndPageProcessAsync(Environment.ProcessId));
        Assert.True(await harness.Engine.EndPageProcessAsync(own.Id));
        await page.NoticeAsync(PageNoticeKind.PageCrashed);
        // A tab replaces the view of a page that stopped.
        using var again = harness.Open(address);
        await again.TitleAsync("Ready");
    });
}