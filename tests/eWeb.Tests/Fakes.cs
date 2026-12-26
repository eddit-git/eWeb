using eWeb.Backup;
using System.Windows;
using eWeb.Core;
using eWeb.Network;
using eWeb.Storage;
using eWeb.Privacy;
using eWeb.UI.Shell;
using eWeb.Vault;
using Microsoft.Extensions.Logging.Abstractions;

namespace eWeb.Tests;

/// <summary>A browser window over a fake engine and a real database.</summary>
public abstract class ShellTest : DatabaseTest
{
    private protected readonly FakeEngine Engine = new();
    private protected readonly FakeSuggestions Suggestions = new();
    private protected readonly FakeShell Shell = new();
    private protected readonly FakeShield Shield = new();
    private protected readonly FakeVerifier Verifier = new();
    private protected readonly FakeBreaches Breaches = new();
    private protected readonly FakeAddons Addons = new();
    private protected readonly FakeLinks Links = new();
    private protected FakeDialogs Dialogs => Shell.Answers;
    private protected FakeTranslations Translations { get; } = new();
    private protected FakeWeather Weather { get; } = new();
    private protected FakeConnections Connections { get; } = new();
    private protected BackupService? Backups { get; private set; }
    private ProfileContext? _context;
    private BrowserWindowViewModel? _window;

    private protected ProfileContext Context => _context ??= CreateContext();

    /// <summary>A window with one tab on the new tab page.</summary>
    private protected BrowserWindowViewModel Window => _window ??= NewWindow();

    private protected BrowserWindowViewModel NewWindow(bool isPrivate = false, ProfileContext? context = null)
    {
        var window = new BrowserWindowViewModel(context ?? Context, Shell, isPrivate);
        Shell.Open.Add(window);
        window.NewTab();
        return window;
    }

    private protected ProfileContext CreateContext()
    {
        var settings = NewSettings();
        var vault = new ProfileVault(new VaultStore(Database), settings, Time, NullLogger<ProfileVault>.Instance);
        return new ProfileContext
        {
            Profile = new Profile("p1", "Test", "#1E90FF"),
            Engine = Engine,
            Settings = settings,
            History = new HistoryService(Database, settings, Time),
            Sessions = new SessionManager(Database, Time, NullLogger<SessionManager>.Instance),
            Shield = Shield,
            SearchEngines = new SearchEngineStore(Database, settings),
            Suggestions = Suggestions,
            Diagnostics = new FakeDiagnostics(),
            Vault = vault,
            Identification = new Identification(vault, Verifier, Dialogs, Time),
            Breaches = Breaches,
            Permissions = new PermissionService(Database, settings, Time),
            SiteData = new SiteDataKeeper(Engine, Shield, new CookieRuleStore(Database), settings, Time, NullLogger<SiteDataKeeper>.Instance),
            Addons = Addons,
            Downloads = new DownloadService(Engine, new DownloadStore(Database), settings, Time, NullLogger<DownloadService>.Instance),
            Bookmarks = new BookmarkService(Database, Time),
            ReadingList = new ReadingList(Database, Time),
            Icons = new IconStore(Database, Time),
            Links = Links,
            Workspaces = new WorkspaceStore(Database, NullLogger<WorkspaceStore>.Instance),
            TabRules = new TabRuleStore(Database),
            Notes = new NoteStore(Database, Time),
            Weather = Weather,
            Translations = Translations,
            SiteLooks = new SiteLookStore(Database),
            Connections = Connections,
            Backups = Backups ??= new BackupService(new Profile("p1", "Test", "#1E90FF"), Profile, Database, settings, vault, Time, NullLoggerFactory.Instance),
            Import = new BrowserImport(Profile, new BookmarkService(Database, Time), new HistoryService(Database, settings, Time), new SearchEngineStore(Database, settings), settings, NullLogger<BrowserImport>.Instance) { LocalData = Paths.Root, RoamingData = Paths.Root },
            Folder = Profile,
        };
    }

    private protected FakeView OpenPage(string address, BrowserWindowViewModel? window = null)
    {
        (window ?? Window).ActiveTab.Open(new Uri(address));
        return Engine.Views[^1];
    }
}

internal sealed class FakeShell : IWindowManager
{
    public List<BrowserWindowViewModel> Open { get; } = [];
    public List<BrowserWindowViewModel> Closed { get; } = [];
    public List<(bool IsPrivate, SavedWindow? State, Uri? Address)> Opened { get; } = [];

    public IReadOnlyList<BrowserWindowViewModel> Windows => Open;
    public IProfileManager Profiles => throw new NotSupportedException();
    public FakeDialogs Answers { get; } = new();
    public IDialogs Dialogs => Answers;
    public Appearance Appearance { get; } = new();
    public void OpenWindow(ProfileContext context, bool isPrivate, SavedWindow? state = null, Uri? address = null) => Opened.Add((isPrivate, state, address));
    public void MoveToNewWindow(TabViewModel tab, Point? screenPosition = null) => throw new NotSupportedException();
    public bool IsFrontmost(BrowserWindowViewModel window) => Open.LastOrDefault() == window;
    public void Activate(BrowserWindowViewModel window) { }
    public void Close(BrowserWindowViewModel window) => Closed.Add(window);
    public Task OpenProfileAsync(Profile profile) => throw new NotSupportedException();
    public Task OpenTemporaryAsync(string name) => throw new NotSupportedException();
    public Task DeleteProfileAsync(Profile profile) => throw new NotSupportedException();
    public Task ExitAsync() => throw new NotSupportedException();
    public int Restarts { get; private set; }
    public bool RestartsSafely { get; private set; }
    public Task RestartAsync(bool inSafeMode = false) { Restarts++; RestartsSafely = inSafeMode; return Task.CompletedTask; }
    public void RequestSessionSave(ProfileContext context) { }
    public SessionState CaptureSession(ProfileContext context) => new([.. Open.Select(w => w.ToState())]);
}

/// <summary>Answers questions with what a test prepared. An unexpected question fails the test.</summary>
internal sealed class FakeDialogs : IDialogs
{
    public Queue<string?> Secrets { get; } = new();
    public Queue<bool> Confirmations { get; } = new();
    public Queue<string?> Files { get; } = new();
    public List<string> Informed { get; } = [];
    public List<string> Asked { get; } = [];

    public nint Owner => 0;
    public void Inform(string title, string message) => Informed.Add(title);
    public Queue<string?> Texts { get; } = new();

    public string? Ask(string title, string message, string initialText, string acceptLabel, Func<string, string?>? validate = null)
    {
        Asked.Add(title);
        return Texts.Dequeue() is { } text && validate?.Invoke(text) is null ? text : null;
    }

    public string? OpenFile(string title, string filter) => Files.Dequeue();
    public string? OpenFolder(string title) => Files.Dequeue();
    public string? SaveFile(string title, string name, string filter) => Files.Dequeue();

    public bool Confirm(string title, string message, string acceptLabel, bool isDangerous = false)
    {
        Asked.Add(title);
        return Confirmations.Dequeue();
    }

    public string? AskSecret(string title, string message, string acceptLabel, Func<string, Task<string?>> validate)
    {
        Asked.Add(title);
        // Run elsewhere, because this method has to wait like a real dialog does.
        return Secrets.Dequeue() is { } text && Task.Run(() => validate(text)).GetAwaiter().GetResult() is null ? text : null;
    }

    public Queue<(string, string)?> Accounts { get; } = new();

    public (string Name, string Password)? AskAccount(string title, string message, string acceptLabel)
    {
        Asked.Add(title);
        return Accounts.Dequeue();
    }

    public string? ChooseSecret(string title, string message, string acceptLabel)
    {
        Asked.Add(title);
        return Secrets.Dequeue();
    }
}

internal sealed class FakeConnections : IConnectionTester
{
    public List<Uri> Asked { get; } = [];

    public Task TestAsync(Uri address, Action<ConnectionStep> report, CancellationToken cancellationToken)
    {
        Asked.Add(address);
        report(new ConnectionStep("Way", true, "Directly"));
        return Task.CompletedTask;
    }
}

/// <summary>Translates into capital letters.</summary>
internal sealed class FakeTranslations : ITranslationClient
{
    public List<(Uri Server, string Language, int Count)> Asked { get; } = [];

    public Task<IReadOnlyList<string>> TranslateAsync(Uri server, string language, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        Asked.Add((server, language, texts.Count));
        return Task.FromResult<IReadOnlyList<string>>([.. texts.Select(t => t.ToUpperInvariant())]);
    }
}

internal sealed class FakeWeather : IWeatherClient
{
    public List<string> Asked { get; } = [];

    public Task<WeatherPlace?> FindAsync(string name, CancellationToken cancellationToken)
    {
        Asked.Add(name);
        return Task.FromResult(name == "Nowhere" ? null : new WeatherPlace(name, 52, 21));
    }

    public Task<Weather> GetAsync(WeatherPlace place, bool isFahrenheit, CancellationToken cancellationToken) => Task.FromResult(new Weather(7.4, 5, 80, 12, 61, true, [new(new(2026, 12, 12), 61, 9, 2), new(new(2026, 12, 13), 3, 8, 1)]));
}

internal sealed class FakeLinks : ILinkChecker
{
    public Dictionary<string, LinkHealth> Answers { get; } = [];

    public Task CheckAsync(IReadOnlyCollection<Uri> addresses, Action<Uri, LinkHealth> report, CancellationToken cancellationToken)
    {
        foreach (var address in addresses) report(address, Answers.GetValueOrDefault(address.Host, LinkHealth.Good));
        return Task.CompletedTask;
    }
}

internal sealed class FakeVerifier : IUserVerifier
{
    public UserVerification Answer { get; set; } = UserVerification.Confirmed;
    public int Count { get; private set; }

    public Task<UserVerification> VerifyAsync(nint window, string reason)
    {
        Count++;
        return Task.FromResult(Answer);
    }
}

internal sealed class FakeBreaches : IBreachClient
{
    public Dictionary<string, int> Known { get; } = [];
    public int Asked { get; private set; }

    public Task<int> CountAsync(string password, CancellationToken cancellationToken)
    {
        Asked++;
        return Task.FromResult(Known.GetValueOrDefault(password));
    }
}

/// <summary>Cookies and storage kept in lists.</summary>
internal sealed class FakeSiteData : ISiteData
{
    public List<SiteCookie> Cookies { get; } = [];
    public List<string> Cleared { get; } = [];
    public BrowsingData ClearedKinds { get; private set; }

    public Task<IReadOnlyList<SiteCookie>> GetCookiesAsync() => Task.FromResult<IReadOnlyList<SiteCookie>>([.. Cookies]);
    public void DeleteCookie(SiteCookie cookie) => Cookies.Remove(cookie);
    public Task<StorageUsage> GetUsageAsync(string origin) => Task.FromResult(new StorageUsage(1000, 0, 0, 0));
    public void Dispose() { }

    public Task SetCookieAsync(SiteCookie cookie)
    {
        Cookies.RemoveAll(c => (c.Name, c.Domain, c.Path) == (cookie.Name, cookie.Domain, cookie.Path));
        Cookies.Add(cookie);
        return Task.CompletedTask;
    }

    public Task ClearStorageAsync(string origin)
    {
        Cleared.Add(origin);
        return Task.CompletedTask;
    }

    public Task ClearAsync(BrowsingData kinds, DateTimeOffset? since)
    {
        ClearedKinds |= kinds;
        return Task.CompletedTask;
    }
}

internal sealed class FakeSuggestions : ISuggestionClient
{
    public List<string> Asked { get; } = [];
    public IReadOnlyList<string> Answer { get; set; } = [];

    public Task<IReadOnlyList<string>> GetAsync(SearchEngine engine, string text, CancellationToken cancellationToken)
    {
        Asked.Add(text);
        return Task.FromResult(Answer);
    }
}

internal sealed class FakeDiagnostics : IDiagnosticsService
{
    public IReadOnlyList<EngineProcess> GetEngineProcesses() => [];
    public SandboxStatus GetRendererSandboxStatus() => SandboxStatus.Unknown;
    public Task SaveReportAsync(string path, string summary) => Task.CompletedTask;
}

internal sealed class FakeShield : IPrivacyShield
{
    public Dictionary<string, ProtectionLevel> Sites { get; } = [];
    public IReadOnlyList<FilterListStatus> Lists { get; set; } = [];
    public IReadOnlyList<SiteException> Exceptions => [.. Sites.Select(s => new SiteException(s.Key, s.Value))];
    public string CustomRules { get; private set; } = "";
    public bool IsUpdating => false;
    public ShieldStatistics Statistics { get; set; } = new([], [], []);
    public ShieldEngineOptions EngineOptions { get; } = new(TrackerStorageLevel.Off, false, LocalAddressPolicy.Default, false, false, false);
    public event EventHandler? Changed;

    public PageProtection GetProtection(Uri? page) =>
        PageProtection.None with { Level = page is not null && Sites.TryGetValue(page.Host, out var level) ? level : ProtectionLevel.Balanced, BlocksRequests = true };

    public BlockedRequest? Check(Uri address, ResourceKind kind, Uri page, Uri? source = null) => null;
    public string GetSite(string host) => PublicSuffixes.BuiltIn.GetSite(host);
    public Uri RemoveTrackingParameters(Uri address) => new(address.GetLeftPart(UriPartial.Path));
    public HidingRules GetHidingRules(Uri page, string host, IReadOnlyCollection<string> names, bool isFirst) => HidingRules.Empty;
    public void Record(BlockedRequest request, Uri page) { }
    public void RecordLoaded(ResourceKind kind, long bytes) { }
    public Task StartAsync() => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
    public Task SetListEnabledAsync(string id, bool isEnabled) => Task.CompletedTask;
    public Task<string?> AddListAsync(string name, string address) => Task.FromResult<string?>(null);
    public Task RemoveListAsync(string id) => Task.CompletedTask;
    public Task UpdateListsAsync(bool onlyOutdated) => Task.CompletedTask;
    public Task<ShieldStatistics> GetStatisticsAsync(int days) => Task.FromResult(Statistics);
    public Task<IReadOnlyList<BlockedEvent>> GetEventsAsync(int limit) => Task.FromResult<IReadOnlyList<BlockedEvent>>([]);
    public Task ClearStatisticsAsync() => Task.CompletedTask;

    public Task<IReadOnlyList<string>> SetCustomRulesAsync(string rules)
    {
        CustomRules = rules;
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public Task SetExceptionAsync(string host, ProtectionLevel? level)
    {
        if (level is { } value) Sites[host] = value;
        else Sites.Remove(host);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

internal sealed class FakeEngine : IBrowserEngine
{
    public List<FakeView> Views { get; } = [];
    public EngineState State { get; set; } = EngineState.Ready;
    public EngineInfo? Info { get; } = new("Fake", "1.0");
    public PageColorScheme PageColors { get; set; }
    public Task StartAsync() => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;

    public NetworkUsage Usage { get; } = new();
    public FakeSiteData Data { get; } = new();
    public Task<ISiteData> OpenDataAsync() => Task.FromResult<ISiteData>(Data);
    public FakeAddonHost AddonHost { get; } = new();
    public Task<IAddonHost> OpenAddonsAsync() => Task.FromResult<IAddonHost>(AddonHost);
    public IAddonView CreateAddonView(Uri address) => throw new NotSupportedException();
    public List<ProcessUse> Processes { get; } = [];
    public IReadOnlyList<EngineFlag> ActiveFlags { get; set; } = [];
    public bool HasResetFlags { get; set; }
    public List<int> Ended { get; } = [];
    public Task<bool> EndPageProcessAsync(int id) { Ended.Add(id); return Task.FromResult(Processes.RemoveAll(p => p.Id == id) > 0); }
    public Task<IReadOnlyList<ProcessUse>> GetProcessesAsync() => Task.FromResult<IReadOnlyList<ProcessUse>>([.. Processes]);
    public event EventHandler<DownloadOffer>? DownloadOffered;
    public event EventHandler<EngineAdvice>? Advised;
    public bool IsUpdateReady { get; set; }
    public void Advise(EngineAdvice advice) => Advised?.Invoke(this, advice);
    public List<(Uri Address, Uri? Page, bool IsPrivate)> Downloads { get; } = [];
    public string? DownloadError { get; set; }
    public void Offer(DownloadOffer offer) => DownloadOffered?.Invoke(this, offer);

    public Task DownloadAsync(Uri address, Uri? page, bool isPrivate)
    {
        Downloads.Add((address, page, isPrivate));
        return DownloadError is { } error ? Task.FromException(new DownloadException(error)) : Task.CompletedTask;
    }
    public IReadOnlyCollection<string> OpenHosts => [.. Views.Where(v => !v.IsDisposed && !v.IsPrivate).Select(v => v.Address!.Host).Distinct()];
    public event EventHandler? PagesChanged;
    public void ChangePages() => PagesChanged?.Invoke(this, EventArgs.Empty);

    public IBrowserView CreateView(Uri initialAddress, bool isPrivate)
    {
        Views.Add(new FakeView(initialAddress, isPrivate));
        return Views[^1];
    }
}

internal sealed class FakeView(Uri? address, bool isPrivate) : IBrowserView
{
    public bool IsDisposed { get; private set; }
    public object Element { get; } = new();
    public bool IsPrivate { get; } = isPrivate;
    public Uri? Address { get; private set; } = address;
    public string Title { get; set; } = "";
    public bool IsLoading { get; set; }
    public bool CanGoBack { get; set; }
    public bool CanGoForward => false;
    public bool IsAudible { get; set; }
    public bool IsMuted { get; set; }
    public bool IsFullScreen => false;
    public double Zoom { get; set; } = 1;
    public string UserAgent { get; set; } = "";
    public CaptureDevices Capturing { get; set; }
    public bool IsAsleep { get; private set; }
    public byte[]? Picture { get; set; }
    public Task<byte[]?> CaptureAsync() => Task.FromResult(Picture);
    public Task<PagePicture> TakePictureAsync(bool wholePage) => Picture is { } png ? Task.FromResult(new PagePicture(png, wholePage)) : throw new PageActionException("No picture.");
    public List<string> SavedPdfs { get; } = [];
    public Task SavePdfAsync(string path) { SavedPdfs.Add(path); return Task.CompletedTask; }

    public Task<bool> SleepAsync()
    {
        IsAsleep = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }

    public void Wake() => IsAsleep = false;
    public byte[]? Favicon { get; set; }
    public string StatusText => "";
    public ConnectionSecurity Security => ConnectionSecurity.None;
    public FindStatus? FindStatus => null;
    public List<BlockedRequest> Blocked { get; } = [];
    IReadOnlyList<BlockedRequest> IBrowserView.Blocked => Blocked;
    public int BlockedCount => Blocked.Count;

    public event EventHandler? StateChanged;
    public event EventHandler<PageNotice>? NoticeRaised;
    public event EventHandler<Uri>? Visited;
    public event EventHandler<NewPageRequest>? NewPageRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? OnlyDownloaded;
    public void BecomeDownload() => OnlyDownloaded?.Invoke(this, EventArgs.Empty);
    public event EventHandler<PageContextMenu>? ContextMenuRequested { add { } remove { } }
    public event EventHandler? Focused;
    public void TakeFocus() => Focused?.Invoke(this, EventArgs.Empty);

    public event EventHandler<PermissionRequest>? PermissionRequested;
    public event EventHandler<FormField?>? FieldChanged;
    public event EventHandler<SubmittedLogin>? LoginSubmitted;
    public event EventHandler<FormField>? FormsReady;

    public List<(FormField Field, IReadOnlyDictionary<FieldKind, string> Values, bool Submits)> Filled { get; } = [];
    public List<PageStorageItem> Stored { get; } = [];

    public Task<bool> FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values, bool submits)
    {
        Filled.Add((field, values, submits));
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<PageStorageItem>> GetStorageAsync() => Task.FromResult<IReadOnlyList<PageStorageItem>>([.. Stored]);

    public Task DeleteStorageAsync(PageStorageItem item)
    {
        Stored.Remove(item);
        return Task.CompletedTask;
    }

    public PageTest Test { get; set; } = PageTest.None;
    public double TestScale { get; set; } = 1;
    public string? Source { get; set; } = "<title>a</title>";
    public Task<string?> GetSourceAsync() => Task.FromResult(Source);
    public event EventHandler<SignInRequest>? SignInRequested;
    public void AskToSignIn(SignInRequest request) => SignInRequested?.Invoke(this, request);
    public List<Uri> OpenedPlain { get; } = [];
    public void OpenWithoutEncryption(Uri address) { OpenedPlain.Add(address); Address = address; }

    public void Ask(PermissionRequest request) => PermissionRequested?.Invoke(this, request);
    public void TurnTo(FormField? field) => FieldChanged?.Invoke(this, field);
    public void Submit(SubmittedLogin login) => LoginSubmitted?.Invoke(this, login);
    public void ShowForm(FormField field) => FormsReady?.Invoke(this, field);

    public Article? Article { get; set; }
    public Task<Article?> GetArticleAsync() => Task.FromResult(Article);
    public bool HasVideo { get; set; }
    public Task<bool> TogglePictureInPictureAsync() => Task.FromResult(HasVideo);
    public List<string> Texts { get; } = [];
    private List<string>? _original;
    public bool IsTranslated => _original is not null;
    public Task<IReadOnlyList<string>> GetTextsAsync() => Task.FromResult<IReadOnlyList<string>>([.. Texts]);

    public Task ReplaceTextsAsync(int first, IReadOnlyList<string> texts)
    {
        _original ??= [.. Texts];
        for (var i = 0; i < texts.Count; i++) Texts[first + i] = texts[i];
        return Task.CompletedTask;
    }

    public Task RestoreTextsAsync()
    {
        Texts.Clear();
        Texts.AddRange(_original!);
        _original = null;
        return Task.CompletedTask;
    }

    public NetworkLog Network { get; } = new();
    public Dictionary<NetworkEntry, string> Bodies { get; } = [];
    public Task<byte[]?> GetBodyAsync(NetworkEntry entry) => Task.FromResult(Bodies.TryGetValue(entry, out var body) ? System.Text.Encoding.UTF8.GetBytes(body) : null);

    public void Navigate(Uri address) => Address = address;
    public void GoBack() { }
    public void GoForward() { }
    public void Reload(bool ignoreCache) { }
    public void StopLoading() { }
    public void Focus() { }
    public Task FindAsync(string text, bool matchCase) => Task.CompletedTask;
    public void FindNext(bool backwards) { }
    public void StopFinding() { }
    public void Print() { }
    public void ShowDeveloperTools() { }
    public void Dispose() => IsDisposed = true;

    public void Raise(PageNotice notice) => NoticeRaised?.Invoke(this, notice);
    public void OpenPage(FakeView page) => NewPageRequested?.Invoke(this, new NewPageRequest(page, page.Address, true));
    public void CloseItself() => CloseRequested?.Invoke(this, EventArgs.Empty);

    public void Change(Uri address)
    {
        Address = address;
        StateChanged?.Invoke(this, EventArgs.Empty);
        Visited?.Invoke(this, address);
    }
}
