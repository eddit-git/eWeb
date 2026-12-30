using System.IO;
using System.Text.Json;
using System.Windows.Input;
using eWeb.Core;
using eWeb.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace eWeb.Chromium;

/// <summary>One page. What it may do is decided by <see cref="IPermissionService"/>, or by whoever answers its requests.</summary>
internal sealed class WebViewPage : IBrowserView
{
    // How long to wait for WebView2 to explain an aborted navigation before calling it a failure.
    private static readonly TimeSpan AbortGracePeriod = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan UpgradeLoopTime = TimeSpan.FromSeconds(10), UpgradePatience = TimeSpan.FromSeconds(5);

    private readonly WebView2 _control = new();
    private readonly WebViewEngine _engine;
    private readonly IPageShield _shield;
    private readonly ShieldAgent _agent;
    private readonly LookAgent _looks;
    private readonly TestAgent _tests;
    private readonly IPermissionService _permissions;
    private readonly FormAgent _forms;
    private readonly NetworkAgent _network;
    private readonly YouTubeAgent _youtube;
    private readonly AudioAgent _audio;
    private readonly PipAgent _pip = new();
    private readonly ISettingsService _settings;
    private readonly List<PermissionRequest> _requests = [];
    private readonly ILogger _logger;
    private readonly TaskCompletionSource<CoreWebView2?> _created = new();
    private readonly Task _starting;
    private readonly TaskCompletionSource _downloaded = new();
    private Uri? _address;
    private ulong _navigationId;
    private Uri? _attempted;
    private CoreWebView2WebErrorStatus? _certificateError;
    private bool _isDownload;
    private bool _hasShownPage;
    private bool _isMuted;
    private double _zoom = 1;
    private bool _focusWhenReady;
    private bool _crashed;
    private CoreWebView2Find? _find;
    private bool _blockedChanged;
    private bool _disposed;
    private CaptureDevices _mayCapture;
    private string _defaultUserAgent = "";
    private Uri? _upgradedFrom;
    private (string Address, DateTime Time) _lastUpgrade;
    private bool _hasAnswer;
    private bool _triedProxyAccount;
    private SignInRequest? _signIn;
    private PopupGuard? _popups;
    private WeakReference<WebViewPage>? _opener;

    public WebViewPage(WebViewEngine engine, CoreWebView2Environment environment, Uri? initialAddress, bool isPrivate, IPageShield shield, ISettingsService settings, IPermissionService permissions, ISiteLookStore looks, ILogger logger)
    {
        if (initialAddress is not null) EnsureAllowed(initialAddress);
        _engine = engine;
        _address = initialAddress;
        _logger = logger;
        IsPrivate = isPrivate;
        _shield = shield;
        _agent = new ShieldAgent(shield, isPrivate, logger, () => settings.Get(BrowserSettings.YouTubeAdBlock));
        _permissions = permissions;
        _network = new NetworkAgent(Network, isPrivate ? null : engine.Usage, logger);
        _youtube = new YouTubeAgent(settings);
        _audio = new AudioAgent(settings);
        _settings = settings;
        // Passwords typed in private windows are never offered for saving.
        _forms = new FormAgent(() => !isPrivate && settings.Get(BrowserSettings.SavePasswords), logger);
        _tests = new TestAgent(logger);
        _looks = new LookAgent(looks, settings, IsEngineFailure, logger);
        IsLoading = initialAddress is not null;
        _starting = InitializeAsync(environment);
    }

    public object Element => _control;
    public bool IsPrivate { get; }
    public Uri? Address => _address;
    public string Title => Core?.DocumentTitle ?? "";
    public bool IsLoading { get; private set; }
    public bool CanGoBack => Core?.CanGoBack ?? false;
    public bool CanGoForward => Core?.CanGoForward ?? false;
    public bool IsAudible => Core?.IsDocumentPlayingAudio ?? false;
    public bool IsFullScreen => Core is { ContainsFullScreenElement: true } && !IsBlocked(SitePermission.Fullscreen);
    public byte[]? Favicon { get; private set; }
    public string StatusText => Core?.StatusBarText ?? "";
    public ConnectionSecurity Security { get; private set; } = ConnectionSecurity.None;
    public FindStatus? FindStatus { get; private set; }

    public IReadOnlyList<BlockedRequest> Blocked => _agent.Blocked;
    public int BlockedCount => _agent.BlockedCount;

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            _isMuted = value;
            ApplySound();
            NotifyStateChanged();
        }
    }

    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = Math.Clamp(value, 0.25, 5);
            if (Core is not null) _control.ZoomFactor = _zoom;
            NotifyStateChanged();
        }
    }

    public PageTest Test
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _ = ApplyTestAsync();
        }
    } = PageTest.None;

    public double TestScale
    {
        get;
        set
        {
            if (Math.Abs(field - value) < 0.0005) return;
            field = value;
            if (Test.HasSize) _ = ApplyTestAsync();
        }
    } = 1;

    private async Task ApplyTestAsync()
    {
        if (Core is not { } core) return;
        // Chromium only slows down or blocks requests that it reports.
        var recording = Test != PageTest.None ? _network.SetEnabledAsync(core, true) : Task.CompletedTask;
        await Task.WhenAll(recording, _tests.ApplyAsync(Test, TestScale, _defaultUserAgent));
        if (Test == PageTest.None && !_disposed) await _network.SetEnabledAsync(core, _settings.Get(BrowserSettings.RecordNetwork));
    }

    public async Task<string?> RunScriptAsync(string script)
    {
        if (Core is not { } core) return null;
        try { return await core.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return null; }
    }

    public async Task<string?> GetSourceAsync()
    {
        if (Core is not { } core) return null;
        if (Network.Entries.LastOrDefault(e => e is { Kind: ResourceKind.Document, IsFinished: true } && e.Address.Split('#')[0] == core.Source.Split('#')[0]) is { } document && await _network.GetBodyAsync(document) is { Length: > 0 } body) return System.Text.Encoding.UTF8.GetString(body);
        // Requests may not be recorded.
        try
        {
            using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
            var frame = tree.RootElement.GetProperty("frameTree").GetProperty("frame");
            var request = JsonSerializer.Serialize(new { frameId = frame.GetProperty("id").GetString(), url = frame.GetProperty("url").GetString() });
            await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
            using var reply = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getResourceContent", request));
            return reply.RootElement.GetProperty("base64Encoded").GetBoolean() ? null : reply.RootElement.GetProperty("content").GetString();
        }
        catch (Exception ex) when (IsEngineFailure(ex) || ex is KeyNotFoundException or JsonException) { return null; }
    }

    public string UserAgent
    {
        get;
        set
        {
            field = value;
            ApplyUserAgent();
        }
    } = "";

    public CaptureDevices Capturing { get; private set; }

    /// <summary>The page was allowed to record, so it has to be looked after.</summary>
    internal bool MayCapture => _mayCapture != CaptureDevices.None && !_disposed;

    internal uint? FrameId => Core?.FrameId;

    public bool IsAsleep => Core?.IsSuspended ?? false;

    /// <summary>Lets Chromium move what a hidden page rarely needs out of the memory. Its scripts keep running.</summary>
    private void SetMemoryTarget()
    {
        if (Core is not { IsSuspended: false } core) return;
        var isLow = !_control.IsVisible && !core.IsDocumentPlayingAudio && _settings.Get(BrowserSettings.MemorySaver) != MemorySaverMode.Off;
        core.MemoryUsageTargetLevel = isLow ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    public async Task<bool> SleepAsync()
    {
        if (Core is not { } core || _control.IsVisible) return false;
        try { return await core.TrySuspendAsync(); }
        // Shown again or closed in the meantime.
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { return false; }
        finally { NotifyStateChanged(); }
    }

    public void Wake()
    {
        if (IsAsleep) Core!.Resume();
        NotifyStateChanged();
    }

    public async Task<byte[]?> CaptureAsync()
    {
        if (Core is not { } core || !_control.IsVisible) return null;
        using var picture = new MemoryStream();
        try { await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, picture); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { return null; }
        return picture.Length == 0 ? null : picture.ToArray();
    }

    public async Task<PagePicture> TakePictureAsync(bool wholePage)
    {
        // Chromium cannot draw a surface with a longer side than this.
        const double LongestSide = 16_000;
        var core = Core ?? throw new PageActionException("There is no page to take a picture of.");
        try
        {
            if (!wholePage)
            {
                using var visible = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", """{"format":"png"}"""));
                return new PagePicture(visible.RootElement.GetProperty("data").GetBytesFromBase64(), IsCut: false);
            }
            using var metrics = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
            var size = metrics.RootElement.GetProperty("cssContentSize");
            // The size in the pixels of the screen, which is what the limit is about.
            var scale = metrics.RootElement.GetProperty("contentSize").GetProperty("width").GetDouble() / Math.Max(1, size.GetProperty("width").GetDouble());
            var limit = LongestSide / Math.Max(1, scale);
            var (width, height) = (size.GetProperty("width").GetDouble(), size.GetProperty("height").GetDouble());
            var request = JsonSerializer.Serialize(new { format = "png", captureBeyondViewport = true, clip = new { x = 0, y = 0, width = Math.Min(width, limit), height = Math.Min(height, limit), scale = 1 } });
            using var whole = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", request));
            return new PagePicture(whole.RootElement.GetProperty("data").GetBytesFromBase64(), width > limit || height > limit);
        }
        catch (Exception ex) when (IsEngineFailure(ex)) { throw new PageActionException("The picture could not be taken. The page may be busy or too large.", ex); }
    }

    public async Task SavePdfAsync(string path)
    {
        var core = Core ?? throw new PageActionException("There is no page to save.");
        bool isSaved;
        try { isSaved = await core.PrintToPdfAsync(path); }
        catch (Exception ex) when (IsEngineFailure(ex)) { throw new PageActionException("The PDF file could not be written.", ex); }
        if (!isSaved) throw new PageActionException("The PDF file could not be written. Check that it is not open elsewhere.");
    }

    internal static bool IsEngineFailure(Exception ex) => ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException or ArgumentException or JsonException or KeyNotFoundException or UnauthorizedAccessException;

    internal void ApplyColors()
    {
        if (Core is not { } core) return;
        core.Profile.PreferredColorScheme = _engine.PageColors switch
        {
            PageColorScheme.Light => CoreWebView2PreferredColorScheme.Light,
            PageColorScheme.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
        // Seen until a page draws its own, so a dark window does not flash white.
        _control.DefaultBackgroundColor = _engine.PageColors == PageColorScheme.Dark ? System.Drawing.Color.FromArgb(255, 18, 22, 30) : System.Drawing.Color.White;
    }

    internal void ShowCapture(CaptureDevices active)
    {
        active &= _mayCapture;
        if (active == Capturing) return;
        Capturing = active;
        NotifyStateChanged();
    }

    // A crashed engine object throws on use, so it is treated as gone.
    private CoreWebView2? Core => _disposed || _crashed ? null : _control.CoreWebView2;

    public event EventHandler? StateChanged;
    public event EventHandler<PageNotice>? NoticeRaised;
    public event EventHandler<Uri>? Visited;
    public event EventHandler<NewPageRequest>? NewPageRequested;
    public event EventHandler<PageContextMenu>? ContextMenuRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? OnlyDownloaded;
    public event EventHandler? Focused;
    public event EventHandler<SignInRequest>? SignInRequested;
    public event EventHandler<PermissionRequest>? PermissionRequested;
    public event EventHandler<FormField?>? FieldChanged;
    public event EventHandler<SubmittedLogin>? LoginSubmitted;
    public event EventHandler<FormField>? FormsReady;

    public Task<bool> FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values, bool submits) =>
        // Only the site in the address bar gets anything, so a frame cannot borrow the trust the user has in the page around it.
        Core is null || SiteOrigin.Of(_address) != field.Origin ? Task.FromResult(false) : _forms.FillAsync(field, values, submits);

    public Task<IReadOnlyList<PageStorageItem>> GetStorageAsync() =>
        Core is { } core && SiteOrigin.Of(_address) is { } origin ? PageStorage.ReadAsync(core, origin) : Task.FromResult<IReadOnlyList<PageStorageItem>>([]);

    public Task DeleteStorageAsync(PageStorageItem item) =>
        Core is { } core && SiteOrigin.Of(_address) is { } origin ? PageStorage.DeleteAsync(core, origin, item) : Task.CompletedTask;

    public Task<Article?> GetArticleAsync() => Core is { } core ? ArticleReader.ReadAsync(core) : Task.FromResult<Article?>(null);

    public async Task<bool> TogglePictureInPictureAsync() => await RunAsync(PageScripts.PictureInPicture, isUserAction: true) is { ValueKind: JsonValueKind.True };

    public bool IsTranslated { get; private set; }

    public async Task<IReadOnlyList<string>> GetTextsAsync()
    {
        IsTranslated = false;
        return await RunAsync(PageScripts.CollectTexts) is { ValueKind: JsonValueKind.Array } texts ? [.. texts.EnumerateArray().Select(t => t.GetString() ?? "")] : [];
    }

    public async Task ReplaceTextsAsync(int first, IReadOnlyList<string> texts)
    {
        IsTranslated = true;
        await RunAsync($"{PageScripts.ReplaceTexts}({first}, {JsonSerializer.Serialize(texts)})");
    }

    public async Task RestoreTextsAsync()
    {
        IsTranslated = false;
        await RunAsync(PageScripts.RestoreTexts);
    }

    private async Task<JsonElement?> RunAsync(string expression, bool isUserAction = false)
    {
        if (Core is not { } core) return null;
        try { return await PageWorld.RunAsync(core, expression, isUserAction); }
        catch (Exception ex) when (IsEngineFailure(ex)) { return null; }
    }

    public NetworkLog Network { get; } = new();
    public Task<byte[]?> GetBodyAsync(NetworkEntry entry) => Core is null ? Task.FromResult<byte[]?>(null) : _network.GetBodyAsync(entry);

    public void Navigate(Uri address)
    {
        EnsureAllowed(address);
        _address = address;
        _popups?.Forget();
        Core?.Navigate(address.AbsoluteUri);
    }

    public void GoBack() { _popups?.Forget(); Core?.GoBack(); }
    public void GoForward() { _popups?.Forget(); Core?.GoForward(); }
    public void StopLoading() => Core?.Stop();

    public void Focus()
    {
        _focusWhenReady = Core is null;
        _control.Focus();
    }

    public void Print() => Core?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
    public void ShowDeveloperTools() => Core?.OpenDevToolsWindow();

    public void Reload(bool ignoreCache)
    {
        if (Core is not { } core) return;
        if (ignoreCache) _ = core.CallDevToolsProtocolMethodAsync("Page.reload", """{"ignoreCache":true}""");
        else core.Reload();
    }

    public async Task FindAsync(string text, bool matchCase)
    {
        if (Core is not { } core) return;
        if (text.Length == 0) { StopFinding(); return; }
        var options = core.Environment.CreateFindOptions();
        options.FindTerm = text;
        options.IsCaseSensitive = matchCase;
        options.ShouldHighlightAllMatches = true;
        options.SuppressDefaultFindDialog = true;
        if (_find is null)
        {
            _find = core.Find;
            _find.ActiveMatchIndexChanged += OnMatchesChanged;
            _find.MatchCountChanged += OnMatchesChanged;
        }
        await _find.StartAsync(options);
        UpdateFindStatus();
    }

    public void FindNext(bool backwards)
    {
        if (Core is not { } core || FindStatus is null) return;
        if (backwards) core.Find.FindPrevious();
        else core.Find.FindNext();
    }

    public void StopFinding()
    {
        if (FindStatus is null) return;
        Core?.Find.Stop();
        FindStatus = null;
        NotifyStateChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        DismissRequests();
        _signIn?.Answer(null, null);
        _disposed = true;
        _shield.Changed -= OnShieldChanged;
        _permissions.Changed -= OnPermissionsChanged;
        _looks.Dispose();
        _settings.Changed -= OnSettingChanged;
        // Unlike all other events, these keep the page in memory for good, even after its control is closed.
        if (_find is not null)
        {
            _find.ActiveMatchIndexChanged -= OnMatchesChanged;
            _find.MatchCountChanged -= OnMatchesChanged;
        }
        _created.TrySetResult(null);
        if (_engine.IsDownloading(this))
        {
            // Nothing of the page itself goes on while it waits.
            _control.CoreWebView2?.Navigate("about:blank");
            _engine.OnPageClosed(this, _downloaded.Task);
            return;
        }
        // When eWeb closes the profile, or the window is gone, the memory goes too or nothing would answer.
        if (!_crashed && _engine.State == EngineState.Ready && _control.Handle != 0 && _created.Task is { IsCompletedSuccessfully: true, Result: { } core })
        {
            _engine.OnPageClosed(this, CloseAnsweredAsync(core));
            return;
        }
        // Closing the control while Chromium is starting would leave the new process running with nobody to stop it.
        // A control without a window never started anything.
        _engine.OnPageClosed(this, _starting.IsCompleted || _control.Handle == 0 ? Task.CompletedTask : _starting);
        if (_starting.IsCompleted || _control.Handle == 0) _control.Dispose();
    }

    /// <summary>
    /// Chromium never answers the commands that a page leaves open when it closes, and then keeps all of the page that
    /// waits for an answer in memory for good. They are answered when the page gives way to an empty one.
    /// </summary>
    private async Task CloseAnsweredAsync(CoreWebView2 core)
    {
        try
        {
            if (core.IsSuspended) core.Resume();
            core.IsMuted = true;
            // A page that is stuck does not answer at all.
            var limit = TimeSpan.FromSeconds(5);
            // The tab is gone already, so the page must not ask whether to leave.
            await PageWorld.RunAsync(core, "addEventListener('beforeunload', e => e.stopImmediatePropagation(), true)").WaitAsync(limit);
            var left = new TaskCompletionSource();
            core.NavigationCompleted += (_, _) => left.TrySetResult();
            core.Navigate("about:blank");
            await left.Task.WaitAsync(limit);
        }
        catch (Exception ex) { _logger.LogDebug("A page closed without its last answers: {Reason}", ex.GetType().Name); }
        finally { _control.Dispose(); }
    }

    /// <summary>The last file of this page is complete.</summary>
    internal void OnDownloadsFinished()
    {
        if (!_disposed) return;
        // Called from an event of the download, which belongs to the control.
        _control.Dispatcher.BeginInvoke(() => { _control.Dispose(); _downloaded.TrySetResult(); });
    }

    /// <summary>Ends downloads along with the page because eWeb is closing the profile.</summary>
    internal void Abandon()
    {
        _control.Dispose();
        _downloaded.TrySetResult();
    }

    private static void EnsureAllowed(Uri address)
    {
        if (!NavigationPolicy.IsAllowed(address.AbsoluteUri, isMainFrame: true))
            throw new ArgumentException($"eWeb does not open {address.Scheme}: addresses.", nameof(address));
    }

    private async Task InitializeAsync(CoreWebView2Environment environment)
    {
        try
        {
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = IsPrivate;
            // Completes once the control has been placed in a window.
            await _control.EnsureCoreWebView2Async(environment, options);
            if (Core is not { } core) return;

            if (!IsPrivate) _engine.OnPageCreated();
            Configure(core.Settings);
            _defaultUserAgent = core.Settings.UserAgent;
            ApplyUserAgent();
            ApplyColors();
            Subscribe(core);
            ApplySound();
            _control.ZoomFactor = _zoom;
            await core.CallDevToolsProtocolMethodAsync("Security.enable", "{}");
            await _youtube.InstallAsync(core);
            await _audio.InstallAsync(core);
            await _pip.InstallAsync(core);
            _settings.Changed += OnSettingChanged;
            _tests.Attach(core);
            await ApplyTestAsync();
            if (Core is null) return;
            _forms.Attach(core);
            await _agent.AttachAsync(core);
            if (Core is null) return;
            _looks.Attach(core);
            if (Core is null) return;
            if (_address is not null) core.Navigate(_address.AbsoluteUri);
            _created.TrySetResult(core);
            // The control only passes the keyboard on to a page that exists when it gains focus.
            if (_focusWhenReady && _control.IsKeyboardFocused)
            {
                Keyboard.ClearFocus();
                _control.Focus();
            }
        }
        catch (Exception ex)
        {
            _created.TrySetResult(null);
            if (_disposed) return;
            _logger.LogError(ex, "A page host could not be created");
            SetLoading(false);
            Raise(PageNoticeKind.PageCrashed, "The browser engine could not open a page.", _address);
        }
        finally
        {
            if (_disposed) _control.Dispose();
        }
    }

    private static void Configure(CoreWebView2Settings settings)
    {
        // No page may reach into the application.
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        // eWeb Vault owns this data. The engine must not keep its own copy.
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        // The shell provides its own error panel, shortcuts and status text.
        settings.IsBuiltInErrorPageEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
    }

    private void Subscribe(CoreWebView2 core)
    {
        _popups = new PopupGuard(core, _shield, page => SiteOrigin.Of(page) is { } origin && _permissions.Check(SitePermission.Popups, origin, IsPrivate) == PermissionDecision.Allow);
        _shield.Changed += OnShieldChanged;
        _agent.Changed += OnBlockedChanged;
        _permissions.Changed += OnPermissionsChanged;
        _forms.FieldChanged += (_, field) => { if (!_disposed) FieldChanged?.Invoke(this, field is not null && field.Origin == SiteOrigin.Of(_address) ? field : null); };
        _forms.LoginSubmitted += (_, login) => { if (!_disposed && login.Origin == SiteOrigin.Of(_address)) LoginSubmitted?.Invoke(this, login); };
        _forms.Ready += (_, field) => { if (!_disposed && field.Origin == SiteOrigin.Of(_address)) FormsReady?.Invoke(this, field); };
        core.SourceChanged += (_, e) =>
        {
            _address = ToUri(core.Source) ?? _address;
            ApplySound();
            _engine.OnPageChanged(this);
            NotifyStateChanged();
            if (!e.IsNewDocument) RaiseVisited();
        };
        core.HistoryChanged += (_, _) => NotifyStateChanged();
        core.DocumentTitleChanged += (_, _) => NotifyStateChanged();
        core.IsDocumentPlayingAudioChanged += (_, _) => NotifyStateChanged();
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (core.ContainsFullScreenElement && IsBlocked(SitePermission.Fullscreen)) _ = core.ExecuteScriptAsync("document.exitFullscreen()");
            NotifyStateChanged();
        };
        core.WebResourceRequested += OnWebResourceRequested;
        core.StatusBarTextChanged += (_, _) => { _popups.OnLinkChanged(_address); NotifyStateChanged(); };
        core.FaviconChanged += OnFaviconChanged;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.ContentLoading += (_, _) => _hasAnswer = true;
        core.BasicAuthenticationRequested += OnBasicAuthenticationRequested;
        // The control tells WebView2 first, so that the page is awake by then.
        _control.IsVisibleChanged += (_, _) => _control.Dispatcher.BeginInvoke(() => { if (!_disposed) SetMemoryTarget(); });
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WindowCloseRequested += (_, _) =>
        {
            PageCloseGuard.SuppressHostClose();
            _control.Dispatcher.BeginInvoke(() => { if (!_disposed) CloseRequested?.Invoke(this, EventArgs.Empty); });
        };
        core.ContextMenuRequested += OnContextMenuRequested;
        core.PermissionRequested += OnPermissionRequested;
        core.ScreenCaptureStarting += OnScreenCaptureStarting;
        core.DownloadStarting += OnDownloadStarting;
        core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        core.ServerCertificateErrorDetected += OnServerCertificateError;
        core.ClientCertificateRequested += OnClientCertificateRequested;
        core.ProcessFailed += OnProcessFailed;
        core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged").DevToolsProtocolEventReceived += OnSecurityStateChanged;
        _control.ZoomFactorChanged += (_, _) =>
        {
            _zoom = _control.ZoomFactor;
            NotifyStateChanged();
        };
        _control.GotFocus += (_, _) => Focused?.Invoke(this, EventArgs.Empty);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!NavigationPolicy.IsAllowed(e.Uri, isMainFrame: true))
        {
            e.Cancel = true;
            if (ToUri(e.Uri) is { } external && ExternalPrograms.FindName(external) is { } program)
            {
                LaunchExternalProgram(external, program, SiteOrigin.Of(_address) ?? "");
                return;
            }
            Raise(PageNoticeKind.NavigationBlocked, "eWeb blocked this page from opening an unsupported type of address.", ToUri(e.Uri));
            return;
        }
        if (ToUri(e.Uri) is { } target)
        {
            if (_popups!.IsUnwantedPopup(target))
            {
                e.Cancel = true;
                _agent.LeadAway(target);
                if (_opener?.TryGetTarget(out var opener) == true) opener.ReportPopup(target);
                _control.Dispatcher.BeginInvoke(() => { if (!_disposed) CloseRequested?.Invoke(this, EventArgs.Empty); });
                return;
            }
            if (_popups.IsSwap(e, target, _address))
            {
                e.Cancel = true;
                _agent.LeadAway(target);
                SetLoading(false);
                ReportPopup(target);
                return;
            }
            if (_agent.CheckPage(target) is { } blocked)
            {
                e.Cancel = true;
                SetLoading(false);
                Raise(PageNoticeKind.PageBlocked, $"eWeb Shield blocked this page. It matches the rule {blocked.Rule} in {blocked.ListName}. To open it anyway, choose Disabled in the Shield menu.", target);
                return;
            }
            var clean = _agent.GetCleanAddress(e, target);
            if (GetEncryptedAddress(e, clean ?? target, out var isRefused) is { } encrypted)
            {
                if (clean is null) _agent.LeadAway(target);
                _upgradedFrom = clean ?? target;
                clean = encrypted;
            }
            else if (isRefused)
            {
                e.Cancel = true;
                _agent.LeadAway(target);
                RefusePlain(target);
                return;
            }
            else if (_upgradedFrom is { } original && !(target.Scheme == "https" && target.IdnHost == original.IdnHost)) _upgradedFrom = null;
            if (clean is not null)
            {
                e.Cancel = true;
                // WebView2 does not allow a new navigation from inside this event.
                _control.Dispatcher.BeginInvoke(() => Core?.Navigate(clean.AbsoluteUri));
                return;
            }
        }
        if (!e.IsRedirected) Network.OnPageStarting();
        _navigationId = e.NavigationId;
        _attempted = ToUri(e.Uri);
        _certificateError = null;
        _hasAnswer = false;
        if (_upgradedFrom is not null) _ = LimitWaitAsync(e.NavigationId);
        _signIn?.Answer(null, null);
        _isDownload = false;
        _mayCapture = CaptureDevices.None;
        ShowCapture(CaptureDevices.None);
        // Questions of the page that is going away have no one left to answer to.
        DismissRequests();
        if (Core is { } core) core.Settings.IsScriptEnabled = SiteOrigin.Of(_attempted) is not { } origin || _permissions.Check(SitePermission.JavaScript, origin, IsPrivate) != PermissionDecision.Block;
        _agent.OnPageStarting(_attempted);
        _looks.OnPageStarting(_attempted);
        IsTranslated = false;
        SetLoading(true);
    }

    /// <summary>The address with encryption, if this page should be tried that way first.</summary>
    /// <param name="isRefused">The site has already shown that it has none, and the user has to be asked.</param>
    private Uri? GetEncryptedAddress(CoreWebView2NavigationStartingEventArgs e, Uri address, out bool isRefused)
    {
        isRefused = false;
        var mode = _settings.Get(BrowserSettings.HttpsMode);
        // Form data would be lost.
        if (mode == HttpsMode.Off || e.RequestHeaders.Contains("Content-Type") || _engine.PlainHosts.Contains(address.IdnHost) || SecureUpgrade.Upgrade(address) is not { } encrypted) return null;
        // The encrypted address leads straight back to this one.
        if (_lastUpgrade.Address == address.AbsoluteUri && DateTime.UtcNow - _lastUpgrade.Time < UpgradeLoopTime)
        {
            isRefused = mode == HttpsMode.Only;
            if (!isRefused) _engine.PlainHosts.Add(address.IdnHost);
            return null;
        }
        _lastUpgrade = (address.AbsoluteUri, DateTime.UtcNow);
        return encrypted;
    }

    /// <summary>A server that ignores encrypted connections would hold the page up for half a minute.</summary>
    private async Task LimitWaitAsync(ulong navigationId)
    {
        await Task.Delay(UpgradePatience);
        if (_disposed || _hasAnswer || _navigationId != navigationId || _upgradedFrom is null) return;
        Core?.Stop();
        FallBack();
    }

    private void FallBack()
    {
        if (_upgradedFrom is not { } original) return;
        _upgradedFrom = null;
        // The failed navigation may still report its end, which no longer matters.
        _navigationId = 0;
        if (_settings.Get(BrowserSettings.HttpsMode) == HttpsMode.Only) RefusePlain(original);
        else OpenWithoutEncryption(original);
    }

    private void RefusePlain(Uri address)
    {
        _upgradedFrom = null;
        SetLoading(false);
        _address = ToUri(Core?.Source) ?? _address;
        Raise(PageNoticeKind.EncryptionUnavailable, "This site does not answer over an encrypted connection. Without encryption, others in the network can read and change what you see and enter there.", address);
    }

    public void OpenWithoutEncryption(Uri address)
    {
        _engine.PlainHosts.Add(address.IdnHost);
        Navigate(address);
    }

    private void OnBasicAuthenticationRequested(object? sender, CoreWebView2BasicAuthenticationRequestedEventArgs e)
    {
        if (ToUri(e.Uri) is not { } address) { e.Cancel = true; return; }
        var isProxy = IsProxy(address);
        if (isProxy && !_triedProxyAccount && _engine.ProxySignIn.Account is { } known)
        {
            _triedProxyAccount = true;
            (e.Response.UserName, e.Response.Password) = (known.UserName, known.Password);
            return;
        }
        // A picture from elsewhere must not be able to ask for a password in the name of this page.
        if (SignInRequested is null || _signIn is not null || (!isProxy && address.IdnHost != _attempted?.IdnHost)) { e.Cancel = true; return; }
        var deferral = e.GetDeferral();
        var request = _signIn = new SignInRequest(address, isProxy, (name, password) =>
        {
            _signIn = null;
            try
            {
                if (name is null) e.Cancel = true;
                else
                {
                    (e.Response.UserName, e.Response.Password) = (name, password ?? "");
                    if (isProxy) (_engine.ProxySignIn.Account, _triedProxyAccount) = (new System.Net.NetworkCredential(name, password), true);
                }
                deferral.Complete();
            }
            // The page may be gone by the time somebody answers.
            catch (Exception ex) when (IsEngineFailure(ex)) { }
        });
        _control.Dispatcher.BeginInvoke(() =>
        {
            if (request.IsAnswered) return;
            if (SignInRequested is null) request.Answer(null, null);
            else SignInRequested.Invoke(this, request);
        });
    }

    private bool IsProxy(Uri address) => _settings.Get(BrowserSettings.ProxyMode) switch
    {
        ProxyMode.Custom => Uri.TryCreate(_settings.Get(BrowserSettings.ProxyAddress), UriKind.Absolute, out var proxy) && (proxy.IdnHost, proxy.Port) == (address.IdnHost, address.Port),
        ProxyMode.None => false,
        // Windows or a script chose it, so all that is known is that it is not the site.
        _ => (address.IdnHost, address.Port) != (_attempted?.IdnHost, _attempted?.Port) && address.AbsolutePath is "/" or "",
    };

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (NavigationPolicy.IsAllowed(e.Uri, isMainFrame: false)) return;
        e.Cancel = true;
        if (ToUri(e.Uri) is { } external && ExternalPrograms.FindName(external) is { } program)
            LaunchExternalProgram(external, program, SiteOrigin.Of(_address) ?? "");
    }

    private void OnServerCertificateError(object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        _certificateError = e.ErrorStatus;
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        // A navigation replaced by another one, such as one without tracking parameters, is not the end of loading.
        if (e.NavigationId != _navigationId) return;
        SetLoading(false);
        if (e.IsSuccess || e.HttpStatusCode != 0) _hasShownPage |= ToUri(Core?.Source) is { Scheme: not "about" };
        if (e.IsSuccess) RaiseVisited();
        else if (e.HttpStatusCode == 0) _agent.OnPageKept(ToUri(Core?.Source));
        var status = e.WebErrorStatus;
        if (e.IsSuccess || e.HttpStatusCode != 0) { _upgradedFrom = null; _triedProxyAccount = false; }
        if (e.IsSuccess || e.HttpStatusCode != 0 || status == CoreWebView2WebErrorStatus.OperationCanceled) return;

        if (status == CoreWebView2WebErrorStatus.ConnectionAborted)
        {
            // WebView2 reports rejected certificates and navigations that turn into downloads this way too,
            // and announces the download only afterwards.
            if (_certificateError is { } certificateError) status = certificateError;
            else
            {
                var navigationId = e.NavigationId;
                await Task.Delay(AbortGracePeriod);
                if (_isDownload || _navigationId != navigationId) return;
            }
        }
        // An unknown name or no network would fail in the same way without encryption.
        if (_upgradedFrom is not null && status is not (CoreWebView2WebErrorStatus.HostNameNotResolved or CoreWebView2WebErrorStatus.Disconnected)) { FallBack(); return; }
        _upgradedFrom = null;

        var (kind, message) = status switch
        {
            CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => (PageNoticeKind.CertificateRejected, "This site's security certificate belongs to a different site."),
            CoreWebView2WebErrorStatus.CertificateExpired => (PageNoticeKind.CertificateRejected, "This site's security certificate has expired."),
            CoreWebView2WebErrorStatus.CertificateRevoked => (PageNoticeKind.CertificateRejected, "This site's security certificate has been revoked."),
            CoreWebView2WebErrorStatus.CertificateIsInvalid => (PageNoticeKind.CertificateRejected, "This site's security certificate is not trusted."),
            CoreWebView2WebErrorStatus.HostNameNotResolved => (PageNoticeKind.LoadFailed, "The site's address could not be found."),
            CoreWebView2WebErrorStatus.Timeout => (PageNoticeKind.LoadFailed, "The site took too long to respond."),
            CoreWebView2WebErrorStatus.Disconnected => (PageNoticeKind.LoadFailed, "The internet connection was lost."),
            CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable => (PageNoticeKind.LoadFailed, "The site refused the connection or is not available."),
            _ => (PageNoticeKind.LoadFailed, $"The page could not be loaded ({status})."),
        };
        // A rejected navigation leaves the previous page in place, so the address has to go back to it.
        _address = ToUri(Core?.Source) ?? _address;
        Raise(kind, message, _attempted);
    }

    private async void OnFaviconChanged(object? sender, object e)
    {
        if (Core is not { } core) return;
        try
        {
            if (string.IsNullOrEmpty(core.FaviconUri)) Favicon = null;
            else
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                using var buffer = new MemoryStream();
                if (stream is not null) await stream.CopyToAsync(buffer);
                Favicon = buffer.Length == 0 ? null : buffer.ToArray();
            }
        }
        // The page can navigate or close while its icon is being fetched.
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { Favicon = null; }
        NotifyStateChanged();
    }

    private void OnSecurityStateChanged(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
        var state = json.RootElement.GetProperty("visibleSecurityState");
        var level = state.GetProperty("securityState").GetString() switch
        {
            "secure" => SecurityLevel.Secure,
            "insecure" or "insecure-broken" => SecurityLevel.NotSecure,
            // Chromium calls plain HTTP and mixed content "neutral". eWeb says plainly that they are not secure.
            "neutral" when _address?.Scheme is "http" or "https" => SecurityLevel.NotSecure,
            _ => SecurityLevel.None,
        };
        SiteCertificate? certificate = null;
        if (state.TryGetProperty("certificateSecurityState", out var details))
            certificate = new SiteCertificate(
                details.GetProperty("subjectName").GetString() ?? "", details.GetProperty("issuer").GetString() ?? "",
                FromSeconds(details.GetProperty("validFrom")), FromSeconds(details.GetProperty("validTo")),
                details.GetProperty("protocol").GetString() ?? "", details.GetProperty("cipher").GetString() ?? "");
        Security = new ConnectionSecurity(level, certificate);
        NotifyStateChanged();

        static DateTimeOffset FromSeconds(JsonElement value) => DateTimeOffset.FromUnixTimeMilliseconds((long)(value.GetDouble() * 1000));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool IsBackgroundOpenGesture()
    {
        const int VkMButton = 0x04, VkShift = 0x10, VkControl = 0x11;
        if ((GetAsyncKeyState(VkMButton) & 0x8001) != 0) return true;
        return (GetAsyncKeyState(VkControl) & 0x8000) != 0 && (GetAsyncKeyState(VkShift) & 0x8000) == 0;
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        try
        {
            e.Handled = true;
            var inBackground = e.IsUserInitiated && IsBackgroundOpenGesture();
            var address = ToUri(e.Uri);
            // An empty address is a window the page fills in itself.
            var isAllowed = string.IsNullOrEmpty(e.Uri) || NavigationPolicy.IsAllowed(e.Uri, isMainFrame: true);
            if (!isAllowed)
            {
                if (address is not null && ExternalPrograms.FindName(address) is { } program)
                {
                    LaunchExternalProgram(address, program, SiteOrigin.Of(_address) ?? "");
                    return;
                }
                Raise(PageNoticeKind.NavigationBlocked, "eWeb blocked this page from opening an unsupported type of address.", address);
                return;
            }
            var isWanted = e.IsUserInitiated || (SiteOrigin.Of(_address) is { } origin && _permissions.Check(SitePermission.Popups, origin, IsPrivate) == PermissionDecision.Allow);
            if (!isWanted || NewPageRequested is null) { ReportPopup(address); return; }
            if (address is not null && _agent.IsPopupBlocked(address)) { RaisePopup(address); return; }

            using var deferral = e.GetDeferral();
            var (verdict, link, opener) = (PopupVerdict.Open, (Uri?)null, _address);
            if (opener is not null) (verdict, link) = await _popups!.JudgeAsync(address, opener, e.WindowFeatures.HasSize);
            if (_disposed || NewPageRequested is null) return;
            if (verdict == PopupVerdict.Block) { ReportPopup(address); return; }

            if (inBackground && address is not null)
            {
                var backgroundPage = _engine.CreatePage(address, IsPrivate);
                NewPageRequested.Invoke(this, new NewPageRequest(backgroundPage, address, e.IsUserInitiated, InBackground: true));
                return;
            }

            // Handing over a real page keeps the connection between opener and popup that sign-in windows rely on.
            var page = _engine.CreatePage(null, IsPrivate);
            NewPageRequested.Invoke(this, new NewPageRequest(page, address, e.IsUserInitiated, IsDialog: e.WindowFeatures.HasSize));
            if (await page._created.Task is not { } core || _disposed) return;
            if (verdict == PopupVerdict.Watch)
            {
                page._opener = new(this);
                page._popups!.Watch(opener!, link);
            }
            e.NewWindow = core;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
        {
            _logger.LogWarning(ex, "Popup window could not be completed");
        }
    }

    /// <summary>Counts a page that was kept from opening, and tells the user.</summary>
    private void ReportPopup(Uri? address)
    {
        if (_disposed) return;
        _agent.RecordPopup(address);
        RaisePopup(address);
    }

    private void RaisePopup(Uri? address)
    {
        var site = SiteOrigin.Of(_address) is { } origin ? SiteOrigin.Display(origin) : "this page";
        Raise(PageNoticeKind.PopupBlocked, address is { Host.Length: > 0 } ? $"eWeb kept {site} from opening {address.Host}." : $"eWeb kept {site} from opening a new tab.", address);
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (ContextMenuRequested is null) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        var target = e.ContextMenuTarget;
        var menu = new PageContextMenu(Convert(e.MenuItems),
            target.HasLinkUri ? ToUri(target.LinkUri) : null, target.HasSourceUri ? ToUri(target.SourceUri) : null,
            target.HasSelection ? target.SelectionText : "",
            commandId =>
            {
                if (commandId is { } id) e.SelectedCommandId = id;
                deferral.Complete();
            });
        // Showing a menu pumps messages, which WebView2 does not allow from inside its own event.
        _control.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || ContextMenuRequested is null) menu.Complete(null);
            else ContextMenuRequested.Invoke(this, menu);
        });

        static IReadOnlyList<PageMenuItem> Convert(IList<CoreWebView2ContextMenuItem> items) =>
            [.. items.Select(i => new PageMenuItem(i.CommandId, i.Name, i.Label, i.ShortcutKeyDescription, i.IsEnabled, i.IsChecked,
                i.Kind == CoreWebView2ContextMenuItemKind.Separator,
                i.Kind == CoreWebView2ContextMenuItemKind.Submenu ? Convert(i.Children) : []))];
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // eWeb keeps the decisions itself. Chromium must ask every time.
        e.SavesInProfile = false;
        e.Handled = true;
        if (ToPermission(e.PermissionKind) is not { } kind || SiteOrigin.Of(ToUri(e.Uri)) is not { } origin)
        {
            e.State = CoreWebView2PermissionState.Deny;
            return;
        }
        if (kind == SitePermission.Autoplay)
        {
            // Chromium still plays silent videos, and sound once the user has clicked on the page.
            e.State = _permissions.Check(kind, origin, IsPrivate) == PermissionDecision.Allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Default;
            return;
        }
        var deferral = e.GetDeferral();
        Decide(kind, origin, "", isAllowed =>
        {
            if (isAllowed && kind is SitePermission.Camera or SitePermission.Microphone)
            {
                _mayCapture |= kind == SitePermission.Camera ? CaptureDevices.Camera : CaptureDevices.Microphone;
                _engine.WatchCapture();
            }
            e.State = isAllowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            deferral.Complete();
        });
    }

    private void OnScreenCaptureStarting(object? sender, CoreWebView2ScreenCaptureStartingEventArgs e)
    {
        e.Handled = true;
        var deferral = e.GetDeferral();
        // After permission Chromium shows its own list, in which the user picks what to share.
        Decide(SitePermission.ScreenSharing, SiteOrigin.Of(ToUri(e.OriginalSourceFrameInfo?.Source)) ?? "", "", isAllowed =>
        {
            e.Cancel = !isAllowed;
            deferral.Complete();
        });
    }

    /// <summary>Answers from what is stored, or asks whoever shows this page.</summary>
    private void Decide(SitePermission kind, string origin, string detail, Action<bool> answer)
    {
        var decision = origin.Length == 0 ? PermissionDecision.Block : _permissions.Check(kind, origin, IsPrivate);
        if (decision == PermissionDecision.Ask && PermissionRequested is not null)
        {
            PermissionRequest? request = null;
            request = new PermissionRequest(kind, origin, detail, isAllowed =>
            {
                _requests.Remove(request!);
                // The page may have crashed or closed while the question was open.
                try { answer(isAllowed); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            });
            _requests.Add(request);
            _control.Dispatcher.BeginInvoke(() =>
            {
                if (request.IsAnswered) return;
                if (PermissionRequested is null) request.Answer(false);
                else PermissionRequested.Invoke(this, request);
            });
            return;
        }
        if (decision == PermissionDecision.Allow) _permissions.RecordUse(kind, origin);
        else Raise(PageNoticeKind.PermissionDenied, $"{SiteOrigin.Display(origin)} is not allowed to {PermissionInfo.Of(kind).Request}. You can change this in the site menu next to the address.", ToUri(origin));
        answer(decision == PermissionDecision.Allow);
    }

    private void DismissRequests()
    {
        foreach (var request in _requests.ToArray()) request.Answer(false);
    }

    private bool IsBlocked(SitePermission kind) => SiteOrigin.Of(_address) is { } origin && _permissions.Check(kind, origin, IsPrivate) == PermissionDecision.Block;

    private void ApplyUserAgent()
    {
        if (Core is { } core) core.Settings.UserAgent = UserAgent.Length > 0 ? UserAgent : _defaultUserAgent;
    }

    private void ApplySound()
    {
        if (Core is { } core) core.IsMuted = _isMuted || IsBlocked(SitePermission.Sound);
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.RecordNetwork) _control.Dispatcher.BeginInvoke(() => { if (Core is { } core && Test == PageTest.None) _ = _network.SetEnabledAsync(core, _settings.Get(BrowserSettings.RecordNetwork)); });
        else if (YouTubeAgent.IsYouTubeSetting(setting)) _control.Dispatcher.BeginInvoke(() => { if (Core is { } core && YouTubeAgent.IsYouTube(_address)) _ = _youtube.ApplyAsync(core); });
        else if (AudioAgent.IsAudioSetting(setting)) _control.Dispatcher.BeginInvoke(() => { if (Core is { } core) _ = _audio.ApplyAsync(core); });
    }

    private void OnPermissionsChanged(object? sender, EventArgs e) => _control.Dispatcher.BeginInvoke(ApplySound);

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.ResourceContext == CoreWebView2WebResourceContext.Image && e.Response is null && Core is { } core
            && SiteOrigin.Of(_attempted) is { } origin && _permissions.Check(SitePermission.Images, origin, IsPrivate) == PermissionDecision.Block)
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Images are blocked", "");
    }

    private static SitePermission? ToPermission(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => SitePermission.Camera,
        CoreWebView2PermissionKind.Microphone => SitePermission.Microphone,
        CoreWebView2PermissionKind.Geolocation => SitePermission.Location,
        CoreWebView2PermissionKind.Notifications => SitePermission.Notifications,
        CoreWebView2PermissionKind.OtherSensors => SitePermission.MotionSensors,
        CoreWebView2PermissionKind.ClipboardRead => SitePermission.Clipboard,
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => SitePermission.AutomaticDownloads,
        CoreWebView2PermissionKind.FileReadWrite => SitePermission.FileEditing,
        CoreWebView2PermissionKind.Autoplay => SitePermission.Autoplay,
        CoreWebView2PermissionKind.LocalFonts => SitePermission.LocalFonts,
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => SitePermission.Midi,
        CoreWebView2PermissionKind.WindowManagement => SitePermission.WindowPlacement,
        CoreWebView2PermissionKind.PersistentStorage => SitePermission.PersistentStorage,
        _ => null,
    };

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var isCrx = e.ResultFilePath.EndsWith(".crx", StringComparison.OrdinalIgnoreCase) ||
            e.DownloadOperation.MimeType.Equals("application/x-chrome-extension", StringComparison.OrdinalIgnoreCase) ||
            e.DownloadOperation.Uri.Contains(".crx", StringComparison.OrdinalIgnoreCase) ||
            e.DownloadOperation.Uri.Contains("/crx/blobs/", StringComparison.OrdinalIgnoreCase);
        if (isCrx && _address is { Host: "chromewebstore.google.com" or "chrome.google.com" })
        {
            e.Cancel = true;
            e.Handled = true;
            Raise(PageNoticeKind.StoreInstall, "Installing extension from Chrome Web Store...", _address);
            return;
        }
        _isDownload = true;
        SetLoading(false);
        _engine.Offer(e, e.GetDeferral(), _address, IsPrivate, this);
        if (!_hasShownPage) _control.Dispatcher.BeginInvoke(() => { if (!_disposed) OnlyDownloaded?.Invoke(this, EventArgs.Empty); });
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        // eWeb asks in its own words and opens the program itself, so Chromium always stops here.
        e.Cancel = true;
        var origin = SiteOrigin.Of(ToUri(e.InitiatingOrigin)) ?? SiteOrigin.Of(_address) ?? "";
        if (ToUri(e.Uri) is not { } address || ExternalPrograms.FindName(address) is not { } program)
        {
            Raise(PageNoticeKind.NavigationBlocked, "This link needs a program that is not installed, or that eWeb does not open.", ToUri(e.Uri));
            return;
        }
        LaunchExternalProgram(address, program, origin);
    }

    private void LaunchExternalProgram(Uri address, string program, string origin)
    {
        Decide(SitePermission.ExternalPrograms, origin, $"{program} ({address.Scheme}:)", isAllowed =>
        {
            if (isAllowed && !ExternalPrograms.Open(address)) Raise(PageNoticeKind.NavigationBlocked, "Windows could not open the program for this link.", address);
        });
    }

    // Handled without a selection continues the request without identifying the user.
    private void OnClientCertificateRequested(object? sender, CoreWebView2ClientCertificateRequestedEventArgs e)
    {
        e.Handled = true;
        Raise(PageNoticeKind.ClientCertificateDeclined, $"{e.Host} asked for a personal certificate. eWeb did not send one.", null);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _logger.LogError("Engine process failed: {Kind}, reason {Reason}, exit code {ExitCode}", e.ProcessFailedKind, e.Reason, e.ExitCode);
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited) _engine.ReportGraphicsFailure(DateTimeOffset.UtcNow);
        // Chromium restarts its GPU and utility processes by itself.
        if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
        var message = e.Reason == CoreWebView2ProcessFailedReason.OutOfMemory
            ? "This page ran out of memory." : "This page stopped working.";
        // Listeners close a crashed page, which WebView2 does not allow from inside its own event.
        _control.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _crashed) return;
            _crashed = true;
            SetLoading(false);
            Raise(PageNoticeKind.PageCrashed, message, _address);
        });
    }

    private void OnShieldChanged(object? sender, EventArgs e) => _control.Dispatcher.BeginInvoke(() => { if (Core is not null) _agent.ApplyOptions(); });

    /// <summary>Busy pages have dozens of requests blocked at once, which are announced together.</summary>
    private void OnBlockedChanged(object? sender, EventArgs e)
    {
        if (_blockedChanged) return;
        _blockedChanged = true;
        _control.Dispatcher.BeginInvoke(() => { _blockedChanged = false; NotifyStateChanged(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnMatchesChanged(object? sender, object e) => UpdateFindStatus();

    private void UpdateFindStatus()
    {
        if (Core is not { } core) return;
        FindStatus = new FindStatus(core.Find.ActiveMatchIndex, core.Find.MatchCount);
        NotifyStateChanged();
    }

    private void SetLoading(bool value)
    {
        IsLoading = value;
        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        if (!_disposed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Raise(PageNoticeKind kind, string message, Uri? address)
    {
        if (_disposed) return;
        _logger.LogWarning("Page notice {Kind} for {Address}", kind, LogRedactor.Address(address));
        NoticeRaised?.Invoke(this, new PageNotice(kind, message, address));
    }

    private void RaiseVisited()
    {
        if (!_disposed && _address is { Scheme: "http" or "https" } address) Visited?.Invoke(this, address);
    }

    private static Uri? ToUri(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null;
}
