using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public sealed class PerformanceTests : ShellTest
{
    private ISettingsService Settings => Context.Settings;

    private async Task<PerformanceViewModel> OpenAsync()
    {
        Window.OpenInternal("performance");
        var page = Assert.IsType<PerformanceViewModel>(Window.ActiveTab.Element);
        await page.Loaded;
        return page;
    }

    [Fact]
    public async Task Processes_show_their_pages_and_can_be_ended()
    {
        var first = OpenPage("https://a.example");
        var tab = Window.ActiveTab;
        Window.NewTab();
        // Numbers that no process of Windows has.
        Engine.Processes.Add(new ProcessUse(-5, "Renderer", 300 * 1048576L, [first]));
        Engine.Processes.Add(new ProcessUse(-6, "Renderer", 100 * 1048576L, []));
        Engine.Processes.Add(new ProcessUse(-7, "Gpu", 200 * 1048576L, []));
        var page = await OpenAsync();
        Assert.Contains(page.Rows, r => r.Name == "eWeb" && !r.CanEnd);
        Assert.False(page.Rows.Single(r => r.Id == -7).CanEnd);
        var row = page.Rows.Single(r => r.Id == -5);
        Assert.Equal(("300 MB", true, true), (row.Memory.Replace(' ', ' '), row.CanEnd, row.CanUnload));
        Assert.Equal(tab, Assert.Single(row.Tabs));

        Dialogs.Confirmations.Enqueue(false);
        await page.EndCommand.ExecuteAsync(row);
        Assert.Empty(Engine.Ended);
        Dialogs.Confirmations.Enqueue(true);
        await page.EndCommand.ExecuteAsync(row);
        Assert.Equal(-5, Assert.Single(Engine.Ended));

        await page.UnloadCommand.ExecuteAsync(row);
        Assert.Equal(TabContent.Unloaded, tab.Content);
    }

    [Fact]
    public async Task The_monitor_compares_two_measurements()
    {
        var monitor = new ResourceMonitor(Engine);
        var first = await monitor.MeasureAsync();
        Assert.Null(Assert.Single(first.Processes).Processor);
        Assert.Empty(monitor.History);
        // Asked again at once, it does not measure again.
        Assert.Same(first, await monitor.MeasureAsync());
        await Task.Delay(600, TestContext.Current.CancellationToken);
        var second = await monitor.MeasureAsync();
        Assert.InRange(Assert.Single(second.Processes).Processor!.Value, 0, 1);
        Assert.True(Assert.Single(monitor.History).Memory > 0);
    }

    [Fact]
    public void The_busiest_part_of_the_graphics_card_counts()
    {
        var use = GraphicsUse.Combine([("pid_12_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 30), ("pid_12_luid_0x0_0xA_phys_0_eng_1_engtype_VideoDecode", 50), ("pid_7_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 250), ("other", 9)]);
        Assert.Equal([(7, 1), (12, 0.5)], use.OrderBy(u => u.Key).Select(u => (u.Key, u.Value)));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 5)]
    [InlineData(21, 25)]
    [InlineData(100, 100)]
    [InlineData(620, 1000)]
    [InlineData(0.07, 0.1)]
    public void Scales_end_at_round_numbers(double value, double expected) => Assert.Equal(expected, HistoryChart.RoundUp(value), 6);

    [Fact]
    public void Saving_energy_lets_tabs_sleep_earlier()
    {
        Assert.False(ResourceCare.IsSavingEnergy(Settings, isOnBattery: false));
        Assert.True(ResourceCare.IsSavingEnergy(Settings, isOnBattery: true));
        Settings.Set(BrowserSettings.EnergySaver, EnergySaverMode.Never);
        Assert.False(ResourceCare.IsSavingEnergy(Settings, isOnBattery: true));
        Assert.Equal(3, ResourceCare.GetSleepMinutes(Settings, false));
        Settings.Set(BrowserSettings.LowMemoryMode, false);
        Assert.Equal((30, 5), (ResourceCare.GetSleepMinutes(Settings, false), ResourceCare.GetSleepMinutes(Settings, true)));
        Settings.Set(BrowserSettings.SleepMinutes, 0);
        Assert.Equal(0, ResourceCare.GetSleepMinutes(Settings, true));
    }

    [Fact]
    public void The_longest_unused_tab_makes_room()
    {
        OpenPage("https://old.example");
        var old = Window.ActiveTab;
        Window.NewTab();
        OpenPage("https://newer.example");
        var newer = Window.ActiveTab;
        Window.NewTab();
        (old.LastActive, newer.LastActive) = (DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
        Assert.Null(ResourceCare.RelieveMemory([Window], 0.99));
        Settings.Set(BrowserSettings.MemorySaver, MemorySaverMode.Unload);
        Assert.Null(ResourceCare.RelieveMemory([Window], 0.5));
        Assert.Equal(old, ResourceCare.RelieveMemory([Window], 0.9));
        Assert.Equal((TabContent.Unloaded, TabContent.Page), (old.Content, newer.Content));
    }
}