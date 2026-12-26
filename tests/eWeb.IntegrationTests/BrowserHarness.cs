using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Diagnostics;
using eWeb.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Runs the real engine on its own UI thread, with its data in a temporary folder.</summary>
public sealed class BrowserHarness : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly Thread _thread;
    private readonly TaskCompletionSource<Dispatcher> _ready = new();
    private Dispatcher _dispatcher = null!;
    private Window _window = null!;
    private ProfileDatabase _database = null!;

    public BrowserHarness()
    {
        Paths = new ProfilePaths(Path.Combine(Path.GetTempPath(), "eweb-tests-" + Guid.NewGuid().ToString("N")));
        _thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            _ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public ProfilePaths Paths { get; }
    internal WebViewEngine Engine { get; private set; } = null!;
    internal TestShield Shield { get; } = new();
    public ISettingsService Settings { get; private set; } = null!;
    public IPermissionService Permissions { get; private set; } = null!;
    public ISiteLookStore Looks { get; private set; } = null!;
    public ProxySignIn ProxySignIn { get; } = new();

    /// <summary>For the engines that are created from now on.</summary>
    public bool IsSafeMode { get; set; }

    internal WebViewEngine CreateEngine(ProfilePaths paths, IPageShield shield) =>
        new(paths, new DiagnosticsService(), shield, Settings, Permissions, Looks, ProxySignIn, new StartOptions(IsSafeMode), NullLogger<WebViewEngine>.Instance);

    public async ValueTask InitializeAsync()
    {
        _dispatcher = await _ready.Task;
        await RunAsync(async () =>
        {
            _database = new ProfileDatabase(Paths, NullLogger<ProfileDatabase>.Instance);
            Settings = new SettingsService(_database, NullLogger<SettingsService>.Instance);
            Permissions = new PermissionService(_database, Settings, TimeProvider.System);
            Looks = new SiteLookStore(_database);
            Engine = CreateEngine(Paths, Shield);
            await Engine.StartAsync();
            _window = new Window { Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false, Left = 120, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual, Content = new Grid() };
            _window.Show();
        });
    }

    public Task RunAsync(Func<Task> action) => _dispatcher.InvokeAsync(action).Task.Unwrap().WaitAsync(Timeout * 2);

    /// <summary>Opens a page in the harness window. Call from inside <see cref="RunAsync"/>.</summary>
    public TestPage Open(Uri address, bool isPrivate = false) => Place(Engine.CreateView(address, isPrivate));

    public TestPage Place(IBrowserView view)
    {
        var page = new TestPage(view);
        ((Grid)_window.Content).Children.Add((UIElement)view.Element);
        return page;
    }

    /// <summary>Puts something other than a page into the window.</summary>
    public void Show(object element) => ((Grid)_window.Content).Children.Add((UIElement)element);

    public async ValueTask DisposeAsync()
    {
        await RunAsync(async () =>
        {
            await Engine.StopAsync();
            await Settings.FlushAsync();
            _database.Dispose();
            _window.Close();
        });
        _dispatcher.InvokeShutdown();
        _thread.Join();
        for (var attempt = 1; Directory.Exists(Paths.Root); attempt++)
        {
            try { Directory.Delete(Paths.Root, recursive: true); }
            catch (IOException) when (attempt < 20) { await Task.Delay(100); }
        }
    }

    public sealed class TestPage : IDisposable
    {
        private readonly List<PageNotice> _notices = [];

        public TestPage(IBrowserView view)
        {
            View = view;
            view.NoticeRaised += (_, notice) => _notices.Add(notice);
        }

        public IBrowserView View { get; }
        public IReadOnlyList<PageNotice> Notices => _notices;

        public Task<PageNotice> NoticeAsync(PageNoticeKind kind) => UntilAsync(
            () => _notices.Find(n => n.Kind == kind), () => $"notice {kind}; got [{string.Join(", ", _notices)}]");

        public Task TitleAsync(string title) => UntilAsync(
            () => View.Title == title ? View : null, () => $"title '{title}'; got '{View.Title}', notices [{string.Join(", ", _notices)}]");

        public void Dispose()
        {
            if (View.Element is FrameworkElement { Parent: Panel panel } element) panel.Children.Remove(element);
            View.Dispose();
        }

        public Task UntilAsync(Func<IBrowserView, bool> condition, string description) => UntilAsync(() => condition(View) ? View : null, () => description);

        private static async Task<T> UntilAsync<T>(Func<T?> probe, Func<string> describe) where T : class
        {
            for (var deadline = DateTime.UtcNow + Timeout; DateTime.UtcNow < deadline; await Task.Delay(25))
                if (probe() is { } result) return result;
            throw new TimeoutException("Timed out waiting for " + describe());
        }
    }
}
