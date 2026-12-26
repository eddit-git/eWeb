using System.IO;
using eWeb.Backup;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Extensions;
using eWeb.Network;
using eWeb.Privacy;
using eWeb.Storage;
using eWeb.UI.Shell;
using eWeb.Vault;
using Microsoft.Win32;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace eWeb.App;

/// <summary>Builds one isolated set of services per profile. Closing a profile disposes the whole set.</summary>
internal sealed class ProfileContextFactory(IServiceProvider app, AppPaths paths, IProfileManager profiles) : IProfileContextFactory
{
    private readonly Dictionary<ProfileContext, ServiceProvider> _open = [];

    public async Task<ProfileContext> OpenAsync(Profile profile)
    {
        var folder = paths.ForProfile(profile.Id);
        AdoptEarlierEngineFolder(folder);
        var services = new ServiceCollection();
        services.AddSingleton(app.GetRequiredService<ILoggerFactory>());
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(profile);
        services.AddSingleton(folder);
        services.AddSingleton<ProfileDatabase>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<HistoryService>();
        services.AddSingleton<IHistoryService>(s => s.GetRequiredService<HistoryService>());
        services.AddSingleton<ISessionManager, SessionManager>();
        services.AddSingleton<ISearchEngineStore, SearchEngineStore>();
        services.AddSingleton<IShieldStore, ShieldStore>();
        services.AddSingleton(app.GetRequiredService<FilterLibrary>());
        services.AddSingleton<PrivacyShield>();
        services.AddSingleton<IPrivacyShield>(s => s.GetRequiredService<PrivacyShield>());
        services.AddSingleton<IPageShield>(s => s.GetRequiredService<PrivacyShield>());
        services.AddSingleton<IPermissionService, PermissionService>();
        services.AddSingleton<ICookieRuleStore, CookieRuleStore>();
        services.AddSingleton<IBrowserEngine, WebViewEngine>();
        services.AddSingleton<ISiteDataKeeper, SiteDataKeeper>();
        services.AddSingleton(new BuiltInAddons(Path.Combine(AppContext.BaseDirectory, "addons")));
        services.AddSingleton(app.GetRequiredService<StartOptions>());
        services.AddSingleton<ProxySignIn>();
        services.AddSingleton<System.Net.IWebProxy, ProfileProxy>();
        services.AddSingleton(s => app.GetRequiredService<Func<System.Net.IWebProxy, System.Net.Http.HttpClient>>()(s.GetRequiredService<System.Net.IWebProxy>()));
        services.AddSingleton<IConnectionTester, ConnectionTester>();
        services.AddSingleton<IAddonService, AddonService>();
        services.AddSingleton<IDownloadStore, DownloadStore>();
        services.AddSingleton<IDownloadService, DownloadService>();
        services.AddSingleton<IBookmarkService, BookmarkService>();
        services.AddSingleton<IReadingList, ReadingList>();
        services.AddSingleton<IIconStore, IconStore>();
        services.AddSingleton<ILinkChecker, LinkChecker>();
        services.AddSingleton<IWorkspaceStore, WorkspaceStore>();
        services.AddSingleton<ITabRuleStore, TabRuleStore>();
        services.AddSingleton<INoteStore, NoteStore>();
        services.AddSingleton<ISiteLookStore, SiteLookStore>();
        services.AddSingleton<IVaultStore, VaultStore>();
        services.AddSingleton<IVault, ProfileVault>();
        services.AddSingleton(app.GetRequiredService<IUserVerifier>());
        services.AddSingleton(app.GetRequiredService<IDialogs>());
        services.AddSingleton<Identification>();
        services.AddSingleton<IBreachClient, BreachClient>();
        services.AddSingleton<ISuggestionClient, SuggestionClient>();
        services.AddSingleton<IWeatherClient, WeatherClient>();
        services.AddSingleton<ITranslationClient, TranslationClient>();
        services.AddSingleton(app.GetRequiredService<IDiagnosticsService>());
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IBrowserImport, BrowserImport>();
        services.AddSingleton(s => new ProfileContext
        {
            Profile = profile,
            Engine = s.GetRequiredService<IBrowserEngine>(),
            Settings = s.GetRequiredService<ISettingsService>(),
            History = s.GetRequiredService<IHistoryService>(),
            Sessions = s.GetRequiredService<ISessionManager>(),
            Shield = s.GetRequiredService<IPrivacyShield>(),
            SearchEngines = s.GetRequiredService<ISearchEngineStore>(),
            Suggestions = s.GetRequiredService<ISuggestionClient>(),
            Diagnostics = s.GetRequiredService<IDiagnosticsService>(),
            Updates = app.GetRequiredService<IUpdateService>(),
            Vault = s.GetRequiredService<IVault>(),
            Identification = s.GetRequiredService<Identification>(),
            Breaches = s.GetRequiredService<IBreachClient>(),
            Permissions = s.GetRequiredService<IPermissionService>(),
            SiteData = s.GetRequiredService<ISiteDataKeeper>(),
            Addons = s.GetRequiredService<IAddonService>(),
            Downloads = s.GetRequiredService<IDownloadService>(),
            Bookmarks = s.GetRequiredService<IBookmarkService>(),
            ReadingList = s.GetRequiredService<IReadingList>(),
            Icons = s.GetRequiredService<IIconStore>(),
            Links = s.GetRequiredService<ILinkChecker>(),
            Workspaces = s.GetRequiredService<IWorkspaceStore>(),
            TabRules = s.GetRequiredService<ITabRuleStore>(),
            Notes = s.GetRequiredService<INoteStore>(),
            Translations = s.GetRequiredService<ITranslationClient>(),
            Weather = s.GetRequiredService<IWeatherClient>(),
            SiteLooks = s.GetRequiredService<ISiteLookStore>(),
            Connections = s.GetRequiredService<IConnectionTester>(),
            Folder = folder,
            Backups = s.GetRequiredService<IBackupService>(),
            Import = s.GetRequiredService<IBrowserImport>(),
            IsSafeMode = s.GetRequiredService<StartOptions>().IsSafeMode,
        });

        var provider = services.BuildServiceProvider();
        try
        {
            // Opening checks and upgrades the file, which can take a moment.
            await Task.Run(provider.GetRequiredService<ProfileDatabase>);
            app.GetRequiredService<Program.SharedProxy>().Current ??= provider.GetRequiredService<System.Net.IWebProxy>();
            // Filter rules are ready before the first page, so nothing slips through while eWeb starts.
            var shield = provider.GetRequiredService<IPrivacyShield>().StartAsync();
            try
            {
                await provider.GetRequiredService<IPermissionService>().StartAsync();
                await provider.GetRequiredService<IVault>().StartAsync();
                await provider.GetRequiredService<ISiteDataKeeper>().StartAsync();
                await provider.GetRequiredService<IAddonService>().StartAsync();
                await provider.GetRequiredService<IBrowserEngine>().StartAsync();
                // A browser without its add-ons is better than none.
                try { await provider.GetRequiredService<IAddonService>().RefreshAsync(); }
                catch (AddonException ex) { app.GetRequiredService<ILogger<ProfileContextFactory>>().LogWarning("Add-ons could not be loaded: {Reason}", ex.Message); }
            }
            finally { await shield; }
            var sessions = provider.GetRequiredService<ISessionManager>();
            await sessions.BeginAsync();
            // After a crash nobody deleted what should not have outlived the last run.
            if (sessions.PreviousRunCrashed) await provider.GetRequiredService<ISiteDataKeeper>().CleanAsync();
            await provider.GetRequiredService<HistoryService>().ExpireAsync();
            await provider.GetRequiredService<IDownloadService>().StartAsync();
            await provider.GetRequiredService<IBookmarkService>().StartAsync();
            await provider.GetRequiredService<IReadingList>().StartAsync();
            await provider.GetRequiredService<IIconStore>().StartAsync();
            await provider.GetRequiredService<IWorkspaceStore>().StartAsync();
            await provider.GetRequiredService<ITabRuleStore>().StartAsync();
            await provider.GetRequiredService<INoteStore>().StartAsync();
            await provider.GetRequiredService<ISiteLookStore>().StartAsync();
            provider.GetRequiredService<IBackupService>().Start();
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
        var context = provider.GetRequiredService<ProfileContext>();
        _open[context] = provider;
        if (_open.Count == 1) SystemEvents.SessionSwitch += OnSessionSwitch;
        return context;
    }

    public async Task CloseAsync(ProfileContext context)
    {
        if (!_open.Remove(context, out var provider)) return;
        if (_open.Count == 0) SystemEvents.SessionSwitch -= OnSessionSwitch;
        try
        {
            await context.Downloads.StopAsync();
            if (!context.Profile.IsTemporary) await CleanAsync(context);
            await context.Engine.StopAsync();
            await context.Shield.StopAsync();
            await context.Settings.FlushAsync();
            await context.Sessions.EndAsync();
        }
        finally { await provider.DisposeAsync(); }
        if (context.Profile.IsTemporary) profiles.Delete(context.Profile);
    }

    private async Task CleanAsync(ProfileContext context)
    {
        // Whatever goes wrong here, the engine and the database still have to be closed.
        try { await context.SiteData.CleanAsync(); }
        catch (Exception ex) { app.GetRequiredService<ILogger<ProfileContextFactory>>().LogError(ex, "Site data could not be deleted"); }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)) return;
        foreach (var context in _open.Keys)
        {
            context.Vault.Lock();
            context.Identification.Forget();
        }
    }

    /// <summary>Version 0.1 kept a single engine folder next to the profiles. It belongs to the first profile.</summary>
    private void AdoptEarlierEngineFolder(ProfilePaths folder)
    {
        var earlier = Path.Combine(paths.Root, "Engine");
        if (!Directory.Exists(earlier) || Directory.Exists(folder.Engine) || profiles.Profiles[0].Id != Path.GetFileName(folder.Root)) return;
        Directory.CreateDirectory(folder.Root);
        Directory.Move(earlier, folder.Engine);
    }
}
