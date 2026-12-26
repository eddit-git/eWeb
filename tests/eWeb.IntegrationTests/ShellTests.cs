using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using eWeb.App;
using eWeb.Core;
using eWeb.UI;
using eWeb.UI.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>The complete application, wired as in production, with real windows.</summary>
public sealed class AppHarness : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource<Dispatcher> _ready = new();
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), "eweb-tests-" + Guid.NewGuid().ToString("N")));
    private readonly Thread _thread;
    private Dispatcher _dispatcher = null!;
    private IHost _host = null!;

    public AppHarness()
    {
        _thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            eWeb.Theming.Styles.Load(app);
            // Every window in the same place, where the person running the tests can watch.
            EventManager.RegisterClassHandler(typeof(BrowserWindow), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => (((Window)s).Left, ((Window)s).Top) = (120, 60)));
            app.Startup += (_, _) => _ready.SetResult(Dispatcher.CurrentDispatcher);
            app.Run();
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public WindowManager Windows => _host.Services.GetRequiredService<WindowManager>();
    public AppPaths Paths => _paths;

    /// <summary>What eWeb finds when it downloads something itself. Nothing else is reachable, so tests never use the internet.</summary>
    public ConcurrentDictionary<string, string> Files { get; } = new();

    public async ValueTask InitializeAsync()
    {
        _dispatcher = await _ready.Task;
        Start();
    }

    public void Start() => _host = Program.BuildHost(_paths, Serilog.Core.Logger.None, new FakeNetwork(Files));

    public Task RunAsync(Func<Task> action) => _dispatcher.InvokeAsync(action).Task.Unwrap().WaitAsync(Timeout * 2);

    public async Task StopAsync()
    {
        if (Windows.Windows.Count == 0) return;
        var closed = new TaskCompletionSource();
        Windows.AllClosed += (_, _) => closed.TrySetResult();
        await Windows.ExitAsync();
        await closed.Task.WaitAsync(Timeout);
    }

    public static async Task UntilAsync(Func<bool> condition, string description)
    {
        for (var deadline = DateTime.UtcNow + Timeout; DateTime.UtcNow < deadline; await Task.Delay(25))
            if (condition()) return;
        throw new TimeoutException("Timed out waiting for " + description);
    }

    public async ValueTask DisposeAsync()
    {
        await RunAsync(StopAsync);
        _dispatcher.InvokeShutdown();
        _thread.Join();
        Directory.Delete(_paths.Root, recursive: true);
    }
}

internal sealed class FakeNetwork(ConcurrentDictionary<string, string> files) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(
        files.TryGetValue(request.RequestUri!.AbsoluteUri, out var text)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text), RequestMessage = request }
            : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
}

public sealed class ShellTests(AppHarness app) : IClassFixture<AppHarness>, IDisposable
{
    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public Task Tabs_move_between_real_windows_without_reloading() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var tab = window.NewTab(_site.Add("/", "<title>Ready</title>"));
        await AppHarness.UntilAsync(() => tab.Title == "Ready", "the page");
        var core = ((WebView2)tab.View!.Element).CoreWebView2;
        await core.ExecuteScriptAsync("window.kept = 'still here'");

        app.Windows.MoveToNewWindow(tab);
        Assert.Equal(2, app.Windows.Windows.Count);
        await Task.Delay(500);
        Assert.Equal("\"still here\"", await ((WebView2)tab.View!.Element).CoreWebView2.ExecuteScriptAsync("window.kept"));
        Assert.NotSame(window, tab.Owner);
        Assert.Single(_site.RequestedPaths, p => p == "/");
    });

    [Fact]
    public Task Profiles_do_not_share_cookies_history_or_settings() => Run(async () =>
    {
        var address = _site.Add("/", "<script>document.title = document.cookie || 'no cookies'; document.cookie = 'seen=1; max-age=1000'</script>");
        var first = app.Windows.Windows[0];
        var tab = first.NewTab(address);
        await AppHarness.UntilAsync(() => tab.Title == "no cookies", "the first visit");
        first.Context.Settings.Set(BrowserSettings.ShowStatusBar, true);

        var profile = app.Windows.Profiles.Create("Second", "#34D399");
        await app.Windows.OpenProfileAsync(profile);
        var second = app.Windows.Windows.Single(w => w.Context.Profile.Id == profile.Id);
        var other = second.NewTab(address);
        await AppHarness.UntilAsync(() => other.Title == "no cookies", "the visit from the other profile");
        Assert.False(second.ShowStatusBar);
        Assert.NotEmpty(await first.Context.History.GetVisitsAsync(new HistoryQuery()));

        await app.Windows.DeleteProfileAsync(profile);
        Assert.False(Directory.Exists(app.Paths.ForProfile(profile.Id).Root));
        Assert.Single(app.Windows.Windows);
    });

    [Fact]
    public Task The_animation_setting_reaches_the_control_styles() => Run(() =>
    {
        var settings = app.Windows.Windows[0].Context.Settings;
        settings.Set(BrowserSettings.Motion, MotionLevel.Full);
        var before = Application.Current.Resources[typeof(System.Windows.Controls.Button)];
        settings.Set(BrowserSettings.Motion, MotionLevel.Off);
        Assert.Equal(new Duration(TimeSpan.Zero), Application.Current.Resources["FadeDuration"]);
        Assert.NotSame(before, Application.Current.Resources[typeof(System.Windows.Controls.Button)]);
        Assert.False(UI.Controls.Motion.CanFade);
        settings.Reset(BrowserSettings.Motion);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_guest_leaves_nothing_behind() => Run(async () =>
    {
        await app.Windows.OpenTemporaryAsync("Guest");
        var guest = app.Windows.Windows.Single(w => w.Context.Profile.IsTemporary);
        var tab = guest.NewTab(_site.Add("/", "<title>Ready</title>"));
        await AppHarness.UntilAsync(() => tab.Title == "Ready", "the page");
        var folder = app.Paths.ForProfile(guest.Context.Profile.Id).Root;
        Assert.True(Directory.Exists(folder));

        app.Windows.Close(guest);
        await AppHarness.UntilAsync(() => !Directory.Exists(folder), "the guest folder to be deleted");
        Assert.DoesNotContain("Guest", File.Exists(app.Paths.ProfileList) ? await File.ReadAllTextAsync(app.Paths.ProfileList) : "");
    });

    [Fact]
    public Task Windows_come_back_after_a_restart_but_private_ones_do_not() => Run(async () =>
    {
        app.Windows.Windows[0].NewTab(_site.Add("/kept", "<title>Kept</title>"));
        app.Windows.OpenWindow(app.Windows.Windows[0].Context, isPrivate: true, address: _site.Add("/hidden", "<title>Hidden</title>"));
        await AppHarness.UntilAsync(() => app.Windows.Windows[1].ActiveTab.Title == "Hidden", "the private page");

        await app.StopAsync();
        app.Start();
        await app.Windows.StartAsync(null);
        var window = Assert.Single(app.Windows.Windows);
        Assert.Contains(window.Tabs, t => t.Address.AbsolutePath == "/kept");
        Assert.DoesNotContain(window.Tabs, t => t.Address.AbsolutePath == "/hidden");
        Assert.DoesNotContain(await window.Context.History.GetVisitsAsync(new HistoryQuery()), h => h.Address.Contains("/hidden"));
        // The database itself must not contain the private address either.
        await app.StopAsync();
        Assert.Equal(-1, (await File.ReadAllBytesAsync(app.Paths.ForProfile("default").Database)).AsSpan().IndexOf("/hidden"u8));
    });

    [Fact]
    public Task A_split_view_shows_real_pages_beside_each_other() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var first = window.NewTab(_site.Add("/1", "<title>1</title>"));
        var second = window.NewTab(_site.Add("/2", "<title>2</title>"));
        window.ShowTogether([first, second], SplitLayout.Columns);
        await AppHarness.UntilAsync(() => first.Title == "1" && second.Title == "2", "both pages");
        var (left, right) = ((FrameworkElement)first.View!.Element, (FrameworkElement)second.View!.Element);
        await AppHarness.UntilAsync(() => left.IsVisible && right.IsVisible && left.ActualWidth > 100 && Math.Abs(left.ActualWidth - right.ActualWidth) < 2, "two equal panels");
        Assert.True(right.TranslatePoint(default, left).X >= left.ActualWidth);

        window.ArrangeSplit(SplitLayout.Rows);
        await AppHarness.UntilAsync(() => right.TranslatePoint(default, left).Y >= left.ActualHeight, "one below the other");
        window.EndSplit();
        await AppHarness.UntilAsync(() => !left.IsVisible && right.IsVisible, "a single page");
    });

    [Fact]
    public Task Every_layout_arranges_the_real_window() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var view = Application.Current.Windows.OfType<BrowserWindow>().Single(w => w.ViewModel == window);
        var tab = window.NewTab(_site.Add("/", "<title>Ready</title>"));
        await AppHarness.UntilAsync(() => tab.Title == "Ready", "the page");
        var toolbar = (DependencyObject)view.FindName("Toolbar");
        foreach (var layout in Layouts.BuiltIn)
        {
            Layouts.Apply(window.Context.Settings, layout);
            await AppHarness.UntilAsync(() => ((FrameworkElement)view.FindName("AddressBar")).ActualWidth > 100, $"the address bar of {layout.Name}");
            var wanted = window.Context.Settings.Get(BrowserSettings.Toolbar).Split(',');
            Assert.Equal(wanted.Order(), FindTags(toolbar).Order());
        }
        Layouts.Apply(window.Context.Settings, Layouts.BuiltIn[0]);
        window.Context.Settings.Set(BrowserSettings.ToolbarPosition, EdgePosition.Bottom);
        var pages = (FrameworkElement)view.FindName("Pages");
        await AppHarness.UntilAsync(() => ((FrameworkElement)toolbar).TranslatePoint(default, pages).Y >= pages.ActualHeight, "the toolbar below the page");

        window.IsFocusMode = true;
        await AppHarness.UntilAsync(() => !((FrameworkElement)toolbar).IsVisible, "nothing but the page");
        window.IsFocusMode = false;
        await AppHarness.UntilAsync(() => ((FrameworkElement)toolbar).IsVisible, "the toolbar again");

        static IEnumerable<string> FindTags(DependencyObject parent) => LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>().SelectMany(e => e.Tag is string tag ? [tag] : FindTags(e));
    });

    [Fact]
    public Task A_page_becomes_a_picture_or_a_pdf() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var tab = window.NewTab(_site.Add("/long", "<title>Long</title><body style='margin:0;background:green'><div style=height:3000px>"));
        await AppHarness.UntilAsync(() => tab is { Title: "Long", IsLoading: false }, "the page");
        var seen = Read((await tab.View!.TakePictureAsync(wholePage: false)).Png);
        var whole = await tab.View.TakePictureAsync(wholePage: true);
        Assert.False(whole.IsCut);
        Assert.True(Read(whole.Png).PixelHeight >= 3000);
        Assert.True(seen.PixelHeight < 3000);
        var path = Path.Combine(app.Paths.Root, "page.pdf");
        await tab.View.SavePdfAsync(path);
        Assert.Equal("%PDF"u8.ToArray(), (await File.ReadAllBytesAsync(path))[..4]);

        static System.Windows.Media.Imaging.BitmapFrame Read(byte[] png) => System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(png), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    });

    [Fact]
    public Task A_tab_shows_its_picture_and_can_be_dropped_at_an_edge() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var view = Application.Current.Windows.OfType<BrowserWindow>().Single(w => w.ViewModel == window);
        var tab = window.NewTab(_site.Add("/", "<title>Ready</title><body style=background:red>"));
        await AppHarness.UntilAsync(() => tab is { Title: "Ready", Picture: not null }, "the picture that is taken after loading");
        Assert.InRange(((System.Windows.Media.Imaging.BitmapSource)tab.Picture!).PixelWidth, 100, 560);

        var preview = new UI.Controls.TabPreview();
        preview.Expect((FrameworkElement)view.FindName("TabStrip"), tab, System.Windows.Controls.Orientation.Horizontal, window);
        await AppHarness.UntilAsync(() => preview.IsOpen && preview.Facts.Any(f => f.StartsWith("About ", StringComparison.Ordinal)), "the memory in the card");
        preview.Hide();
        Assert.False(preview.IsOpen);

        var pages = (FrameworkElement)view.FindName("Pages");
        System.Windows.Controls.Dock? At(double x, double y) => view.FindPaneSide(pages.PointToScreen(new Point(pages.ActualWidth * x, pages.ActualHeight * y)));
        Assert.Equal(System.Windows.Controls.Dock.Left, At(0.05, 0.5));
        Assert.Equal(System.Windows.Controls.Dock.Bottom, At(0.5, 0.95));
        Assert.Null(At(0.5, 0.5));
        Assert.Null(At(1.2, 0.5));
    });

    [Theory]
    [InlineData(TabPosition.Left)]
    [InlineData(TabPosition.Right)]
    [InlineData(TabPosition.Bottom)]
    public Task Tabs_can_stand_elsewhere(TabPosition position) => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var view = Application.Current.Windows.OfType<BrowserWindow>().Single(w => w.ViewModel == window);
        window.Context.Settings.Set(BrowserSettings.TabPosition, position);
        await Task.Delay(300);
        var strip = (FrameworkElement)view.FindName("TabStrip");
        var pages = (FrameworkElement)view.FindName("Pages");
        var place = strip.TranslatePoint(new Point(strip.ActualWidth / 2, strip.ActualHeight / 2), pages);
        Assert.True(strip.ActualWidth > 50 && strip.ActualHeight > 20);
        Assert.True(position switch { TabPosition.Left => place.X < 0, TabPosition.Right => place.X > pages.ActualWidth, _ => place.Y > pages.ActualHeight }, place.ToString());
        Assert.True(((FrameworkElement)view.FindName("AddressBar")).ActualWidth > 100);
        window.Context.Settings.Reset(BrowserSettings.TabPosition);
        await Task.Delay(100);
        Assert.True(strip.TranslatePoint(default, pages).Y < 0);
    });

    [Fact]
    public Task Workspaces_come_back_after_a_restart() => Run(async () =>
    {
        var window = app.Windows.Windows[0];
        var work = await window.Context.Workspaces.AddAsync(Workspace.Templates[1]);
        window.OpenWorkspace(work.Id);
        window.NewTab(_site.Add("/work", "<title>Work</title>"));
        window.OpenWorkspace(window.Context.Workspaces.All[0].Id);

        await app.StopAsync();
        app.Start();
        await app.Windows.StartAsync(null);
        window = Assert.Single(app.Windows.Windows);
        Assert.Equal("Personal", window.Workspace.Name);
        Assert.DoesNotContain(window.Tabs, t => t.Address.AbsolutePath == "/work");
        window.OpenWorkspace(work.Id);
        Assert.Contains(window.Tabs, t => t.Address.AbsolutePath == "/work");
    });

    [Fact]
    public Task Shield_works_from_the_downloaded_list_to_the_statistics() => Run(async () =>
    {
        app.Files["https://lists.example/ads.txt"] = "! Title: Test list\n/ads/*\n";
        var window = app.Windows.Windows[0];
        var shield = window.Context.Shield;
        Assert.Null(await shield.AddListAsync("", "https://lists.example/ads.txt"));
        await AppHarness.UntilAsync(() => shield.Lists.Any(l => l is { List.IsCustom: true, State: FilterListState.Ready }) && !shield.IsUpdating, "the list");

        _site.Add("/ads/a.png", "image");
        var address = _site.Add("/shop", "<img src=\"/ads/a.png\" onload=\"document.title = 'Shown'\" onerror=\"document.title = 'Finished'\">");
        var tab = window.NewTab(address);
        await AppHarness.UntilAsync(() => tab is { Title: "Finished", BlockedCount: 1 }, "the blocked image");
        Assert.DoesNotContain("/ads/a.png", _site.RequestedPaths);

        // A private window is protected by the same rules and leaves no trace.
        app.Windows.OpenWindow(window.Context, isPrivate: true, address: address);
        var hidden = app.Windows.Windows[1];
        await AppHarness.UntilAsync(() => hidden.ActiveTab.BlockedCount == 1, "the blocked image in private");
        app.Windows.Close(hidden);

        window.Shield.Refresh();
        Assert.Equal("localhost", window.Shield.Site);
        Assert.Equal("Default", window.Shield.Level);
        window.Shield.Level = ProtectionLevel.Disabled;
        await AppHarness.UntilAsync(() => _site.RequestedPaths.Contains("/ads/a.png") && tab.BlockedCount == 0, "the page without protection");

        await app.StopAsync();
        app.Start();
        await app.Windows.StartAsync(null);
        shield = app.Windows.Windows[0].Context.Shield;
        Assert.Equal(new SiteException("localhost", ProtectionLevel.Disabled), Assert.Single(shield.Exceptions));
        Assert.Contains(shield.Lists, l => l is { List.IsCustom: true, State: FilterListState.Ready, Rules: 1 });
        Assert.Equal(1, (await shield.GetStatisticsAsync(1)).Requests);
        Assert.Equal("localhost", Assert.Single(await shield.GetEventsAsync(10)).Site);
        await shield.SetExceptionAsync("localhost", null);
    });

    private Task Run(Func<Task> test) => app.RunAsync(async () =>
    {
        if (app.Windows.Windows.Count == 0) { app.Start(); await app.Windows.StartAsync(null); }
        foreach (var extra in app.Windows.Windows.Skip(1)) app.Windows.Close(extra);
        await AppHarness.UntilAsync(() => app.Windows.Windows.Count == 1, "other windows to close");
        await test();
    });
}
