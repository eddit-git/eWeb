using eWeb.Core;
using eWeb.UI.Pages;
using Xunit;

namespace eWeb.Tests;

public sealed class ExperimentTests : ShellTest
{
    [Fact]
    public void Experiments_become_switches()
    {
        var flags = EngineFlag.Read("js-gc,no-webgl,js-drafts,unknown");
        Assert.Equal(["--disable-webgl", "--js-flags=--jitless,--harmony,--expose-gc"], EngineFlag.ToSwitches(flags, ["--jitless"]));
        Assert.Empty(EngineFlag.ToSwitches([], []));
        Assert.False(Context.Settings.IsModified(BrowserSettings.EngineFlags));
        Assert.Throws<ArgumentException>(() => Context.Settings.Set(BrowserSettings.EngineFlags, "--no-sandbox"));
        Assert.Equal(EngineFlag.All.Count, EngineFlag.All.Select(f => f.Id).Distinct().Count());
    }

    [Fact]
    public void Risky_experiments_need_a_yes_and_everything_can_be_reset()
    {
        Engine.ActiveFlags = [EngineFlag.All.First(f => f.Id == "fps")];
        Context.Settings.Set(BrowserSettings.EngineFlags, "fps");
        Window.OpenInternal("flags");
        var page = Assert.IsType<ExperimentsViewModel>(Window.ActiveTab.Element);
        Assert.False(page.NeedsRestart);
        FlagRow Row(string id) => page.Groups.SelectMany(g => g.Rows).First(r => r.Flag.Id == id);
        Row("srgb").IsOn = true;
        Assert.Equal("srgb,fps", Context.Settings.Get(BrowserSettings.EngineFlags));
        Assert.True(page.NeedsRestart);
        Dialogs.Confirmations.Enqueue(false);
        Row("web-platform").IsOn = true;
        Assert.False(Row("web-platform").IsOn);
        Dialogs.Confirmations.Enqueue(true);
        Row("web-platform").IsOn = true;
        Assert.Contains("web-platform", Context.Settings.Get(BrowserSettings.EngineFlags));
        page.Query = "webgl";
        Assert.Equal(2, page.Groups.Sum(g => g.Rows.Count));
        page.Query = "";
        page.ResetAllCommand.Execute(null);
        Assert.Equal("Running now, off after a restart", Row("fps").State);
        Dialogs.Confirmations.Enqueue(true);
        page.RestartSafelyCommand.Execute(null);
        Assert.True(Shell.RestartsSafely);
    }
}