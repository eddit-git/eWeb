using System.IO;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Hosts one profile's pages in the Chromium engine that Windows installs and updates as the WebView2 Runtime.
/// Each profile has its own data folder, and therefore its own Chromium processes, cookies and cache.
/// </summary>
public sealed class WebViewEngine(ProfilePaths paths, IDiagnosticsService diagnostics, IPageShield shield, ISettingsService settings, IPermissionService permissions, ISiteLookStore looks, ProxySignIn proxySignIn, StartOptions start, ILogger<WebViewEngine> logger) : IBrowserEngine
{
    private const nint MessageOnlyWindow = -3;
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(30), ProofTime = TimeSpan.FromMinutes(1);

    private readonly List<WebViewPage> _views = [];
    private readonly List<SiteDataSession> _sessions = [];
    private readonly List<AddonView> _addonViews = [];
    private readonly List<Task> _closing = [];
    private readonly List<DownloadSession> _downloads = [];
    private readonly Dictionary<IDisposable, int> _unfinished = [];
    private CoreWebView2Environment? _environment;
    private System.Windows.Threading.DispatcherTimer? _captureTimer;
    private Task<ISiteData>? _anchor;

    public EngineState State { get; private set; }
    public EngineInfo? Info { get; private set; }

    public IReadOnlyCollection<string> OpenHosts =>
        [.. _views.Where(v => !v.IsPrivate && v.Address is { Scheme: "http" or "https" }).Select(v => v.Address!.IdnHost.ToLowerInvariant()).Distinct()];

    public PageColorScheme PageColors
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            foreach (var view in _views) view.ApplyColors();
        }
    }

    public NetworkUsage Usage { get; } = new();
    public IReadOnlyList<EngineFlag> ActiveFlags { get; private set; } = [];
    public bool HasResetFlags { get; private set; }

    internal ProxySignIn ProxySignIn => proxySignIn;

    /// <summary>Sites that turned out to have no encryption, until eWeb closes.</summary>
    internal HashSet<string> PlainHosts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? PagesChanged;
    public event EventHandler<DownloadOffer>? DownloadOffered;
    public event EventHandler<EngineAdvice>? Advised;
    public bool IsUpdateReady { get; private set; }

    private readonly List<DateTimeOffset> _graphicsFailures = [];

    /// <summary>Every page reports the same failure, so what comes within two seconds counts once.</summary>
    internal void ReportGraphicsFailure(DateTimeOffset now)
    {
        if (_graphicsFailures.Count > 0 && now - _graphicsFailures[^1] < TimeSpan.FromSeconds(2)) return;
        _graphicsFailures.RemoveAll(f => now - f > TimeSpan.FromMinutes(5));
        _graphicsFailures.Add(now);
        if (_graphicsFailures.Count == 3) Advised?.Invoke(this, EngineAdvice.GraphicsFailing);
    }

    public async Task StartAsync()
    {
        if (State is not (EngineState.NotStarted or EngineState.Failed))
            throw new InvalidOperationException($"The engine cannot start from state {State}.");

        State = EngineState.Starting;
        try
        {
            Directory.CreateDirectory(paths.Engine);
            await Task.Run(() => EnginePreferences.Apply(paths.Engine, settings, logger));
            ChooseFlags();
            var options = new CoreWebView2EnvironmentOptions
            {
                // Keeps crash dumps on this PC instead of sending them to Microsoft.
                IsCustomCrashReportingEnabled = true,
                AreBrowserExtensionsEnabled = !start.IsSafeMode,
                AdditionalBrowserArguments = string.Join(' ', GetArguments()),
            };
            _environment = await CoreWebView2Environment.CreateAsync(null, paths.Engine, options);
            _environment.NewBrowserVersionAvailable += (_, _) =>
            {
                if (IsUpdateReady) return;
                IsUpdateReady = true;
                Advised?.Invoke(this, EngineAdvice.UpdateReady);
            };
            // Such a log grows quickly and names every site, so it is for one run only.
            if (settings.Get(BrowserSettings.LogNextStart)) settings.Reset(BrowserSettings.LogNextStart);
        }
        catch (Exception ex)
        {
            State = EngineState.Failed;
            logger.LogError(ex, "Chromium failed to start");
            throw new EngineStartException(ex is WebView2RuntimeNotFoundException
                ? "The Microsoft Edge WebView2 Runtime is not installed. eWeb needs it to show web pages."
                : "The browser engine could not be started. " + ex.Message, ex) { IsMissing = ex is WebView2RuntimeNotFoundException };
        }

        Info = new EngineInfo("WebView2", _environment.BrowserVersionString);
        State = EngineState.Ready;
        if (ActiveFlags.Count > 0) _ = ProveFlagsAsync();
        logger.LogInformation("{Engine} ready with Chromium {ChromiumVersion}", Info.Name, Info.ChromiumVersion);
    }

    /// <summary>Turns the experiments off in safe mode, or if eWeb ended soon after it was started with them.</summary>
    private void ChooseFlags()
    {
        var flags = EngineFlag.Read(settings.Get(BrowserSettings.EngineFlags));
        if (flags.Count > 0 && (start.IsSafeMode || File.Exists(paths.ExperimentMark)))
        {
            logger.LogWarning("Experiments were turned off: {Flags}", EngineFlag.Write(flags));
            settings.Reset(BrowserSettings.EngineFlags);
            (flags, HasResetFlags) = ([], true);
        }
        ActiveFlags = flags;
        RemoveMark();
        if (flags.Count > 0) File.WriteAllText(paths.ExperimentMark, EngineFlag.Write(flags));
    }

    private async Task ProveFlagsAsync()
    {
        await Task.Delay(ProofTime);
        if (State == EngineState.Ready) RemoveMark();
    }

    private void RemoveMark()
    {
        try { File.Delete(paths.ExperimentMark); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("The mark for experiments could not be deleted: {Reason}", ex.GetType().Name); }
    }

    public IBrowserView CreateView(Uri initialAddress, bool isPrivate) => CreatePage(initialAddress, isPrivate);

    public async Task<ISiteData> OpenDataAsync() => await OpenSessionAsync();

    public async Task<IAddonHost> OpenAddonsAsync()
    {
        var session = await OpenSessionAsync();
        return new AddonHost(session.Profile, session);
    }

    public async Task<IReadOnlyList<ProcessUse>> GetProcessesAsync()
    {
        if (State != EngineState.Ready) return [];
        var processes = await _environment!.GetProcessExtendedInfosAsync();
        var pages = _views.Where(v => v.FrameId is not null).ToDictionary(v => v.FrameId!.Value);
        var found = processes.Select(p => (p.ProcessInfo.ProcessId, Kind: p.ProcessInfo.Kind.ToString(), Pages: (IReadOnlyList<IBrowserView>)
            [.. p.AssociatedFrameInfos.Select(FindPage).OfType<WebViewPage>().Distinct()])).ToList();
        return await Task.Run<IReadOnlyList<ProcessUse>>(() => [.. found.Select(p => new ProcessUse(p.ProcessId, p.Kind, GetMemory(p.ProcessId), p.Pages))]);

        WebViewPage? FindPage(CoreWebView2FrameInfo frame)
        {
            while (frame.ParentFrameInfo is { } parent) frame = parent;
            return pages.GetValueOrDefault(frame.FrameId);
        }
    }

    public async Task<bool> EndPageProcessAsync(int id)
    {
        // Windows gives numbers of ended processes to other programs, so this asks right before.
        if (State != EngineState.Ready || !(await _environment!.GetProcessExtendedInfosAsync()).Any(p => p.ProcessInfo.ProcessId == id && p.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer)) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            process.Kill();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static long GetMemory(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.PrivateMemorySize64;
        }
        // It can end at any moment.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }

    /// <summary>Looks at the camera and microphone for as long as a page is allowed to use them.</summary>
    internal void WatchCapture()
    {
        if (_captureTimer is not null) return;
        _captureTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        _captureTimer.Tick += (_, _) =>
        {
            var pages = _views.Where(v => v.MayCapture).ToList();
            if (pages.Count == 0)
            {
                _captureTimer?.Stop();
                _captureTimer = null;
                return;
            }
            var active = CaptureWatch.GetActive();
            foreach (var page in pages) page.ShowCapture(active);
        };
        _captureTimer.Start();
    }

    public IAddonView CreateAddonView(Uri address)
    {
        if (State != EngineState.Ready) throw new InvalidOperationException($"The engine is not ready (state: {State}).");
        var view = new AddonView(_environment!, address, logger, (gone, closed) =>
        {
            _addonViews.Remove(gone);
            if (!closed.IsCompleted) _closing.Add(closed);
        });
        _addonViews.Add(view);
        return view;
    }

    public async Task DownloadAsync(Uri address, Uri? page, bool isPrivate)
    {
        if (State != EngineState.Ready) throw new DownloadException("The browser engine is not running.");
        if (address.Scheme is not ("http" or "https")) throw new DownloadException("Only http and https addresses can be downloaded.");
        var options = _environment!.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = isPrivate;
        DownloadSession? session = null;
        try
        {
            session = new DownloadSession(await _environment.CreateCoreWebView2ControllerAsync(MessageOnlyWindow, options), () => _downloads.Remove(session!));
            _downloads.Add(session);
            var (args, deferral) = await session.StartAsync(address, page is not null && shield.GetProtection(page).RemovesReferrer ? null : page);
            Offer(args, deferral, page, isPrivate, session);
        }
        catch (Exception ex)
        {
            session?.Dispose();
            if (ex is DownloadException) throw;
            throw new DownloadException(ex is TimeoutException ? "The server did not answer." : "The download could not be started.", ex);
        }
    }

    /// <param name="host">What the engine needs to keep open while the file is coming in.</param>
    internal void Offer(CoreWebView2DownloadStartingEventArgs args, CoreWebView2Deferral deferral, Uri? page, bool isPrivate, IDisposable host)
    {
        // eWeb has its own list of downloads.
        args.Handled = true;
        var operation = args.DownloadOperation;
        if (DownloadOffered is null || !Uri.TryCreate(operation.Uri, UriKind.Absolute, out var address))
        {
            args.Cancel = true;
            deferral.Complete();
            (host as DownloadSession)?.Dispose();
            return;
        }
        var offer = new DownloadOffer(address, page is { Scheme: "http" or "https" } ? page : null, args.ResultFilePath, operation.MimeType, Transfer.GetTotal(operation), isPrivate, path =>
        {
            args.Cancel = path is null;
            if (path is not null) args.ResultFilePath = path;
            if (path is null)
            {
                deferral.Complete();
                Release(host);
                return null;
            }
            var transfer = new Transfer(operation);
            var isHeld = true;
            void ReleaseIfDone()
            {
                if (!isHeld || transfer.State is not (TransferState.Completed or TransferState.Cancelled)) return;
                isHeld = false;
                Release(host);
            }
            transfer.Changed += (_, _) => ReleaseIfDone();
            deferral.Complete();
            ReleaseIfDone();
            return transfer;
        });
        _unfinished[host] = _unfinished.GetValueOrDefault(host) + 1;
        DownloadOffered.Invoke(this, offer);
    }

    /// <summary>Chromium stops a download when the page it began in closes, so that page has to stay until the file is there.</summary>
    internal bool IsDownloading(IDisposable host) => State == EngineState.Ready && _unfinished.ContainsKey(host);

    private void Release(IDisposable host)
    {
        if (--_unfinished[host] > 0) return;
        _unfinished.Remove(host);
        if (host is WebViewPage page) page.OnDownloadsFinished();
        else host.Dispose();
    }

    private async Task<SiteDataSession> OpenSessionAsync()
    {
        if (State != EngineState.Ready) throw new InvalidOperationException($"The engine is not ready (state: {State}).");
        // A parent of this kind never appears on screen.
        var controller = await _environment!.CreateCoreWebView2ControllerAsync(MessageOnlyWindow);
        SiteDataSession? session = null;
        session = new SiteDataSession(controller, () => _sessions.Remove(session!));
        _sessions.Add(session);
        return session;
    }

    public async Task StopAsync()
    {
        if (State != EngineState.Ready) return;
        State = EngineState.Stopped;
        _captureTimer?.Stop();

        // One may still be on its way.
        if (_anchor is { IsCompleted: false }) await Task.WhenAny(_anchor, Task.Delay(ExitTimeout));
        foreach (var session in _sessions.ToArray()) session.Dispose();
        foreach (var download in _downloads.ToArray()) download.Dispose();
        foreach (var view in _views.ToArray()) view.Dispose();
        foreach (var page in _unfinished.Keys.OfType<WebViewPage>().ToArray()) page.Abandon();
        _unfinished.Clear();
        foreach (var view in _addonViews.ToArray()) view.Dispose();
        using var timeout = new CancellationTokenSource(ExitTimeout);
        try
        {
            await Task.WhenAll(_closing).WaitAsync(timeout.Token);
            // Chromium closes by itself after its last page. Looking for its processes also finds one
            // that was started for a page whose window closed before the page existed.
            while (await Task.Run(IsRunning)) await Task.Delay(50, timeout.Token);
        }
        catch (OperationCanceledException) { logger.LogWarning("Chromium was still closing after {Timeout}", ExitTimeout); }
        RemoveMark();
        logger.LogInformation("Chromium stopped");
    }

    /// <param name="initialAddress">Null for a page that another page opened, which Chromium navigates itself.</param>
    internal WebViewPage CreatePage(Uri? initialAddress, bool isPrivate)
    {
        if (State != EngineState.Ready) throw new InvalidOperationException($"The engine is not ready (state: {State}).");
        var view = new WebViewPage(this, _environment!, initialAddress, isPrivate, shield, settings, permissions, looks, logger);
        _views.Add(view);
        return view;
    }

    /// <param name="closed">Completes when the page has let go of Chromium.</param>
    internal void OnPageClosed(WebViewPage page, Task closed)
    {
        _views.Remove(page);
        _closing.RemoveAll(t => t.IsCompleted);
        if (!closed.IsCompleted) _closing.Add(closed);
        OnPageChanged(page);
    }

    /// <summary>
    /// Chromium exits with its last page and forgets session cookies, which would sign the user out whenever only pages
    /// of eWeb itself are open. An invisible page keeps it running until eWeb closes the profile.
    /// </summary>
    internal async void OnPageCreated()
    {
        if (_anchor is not null || State != EngineState.Ready) return;
        _anchor = OpenDataAsync();
        try
        {
            if (await _anchor is SiteDataSession session) await session.TrySuspendAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning("Chromium could not be kept running: {Reason}", ex.Message);
            _anchor = null;
        }
    }

    internal void OnPageChanged(WebViewPage page)
    {
        if (!page.IsPrivate) PagesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Only documented or long-standing switches, and none that weakens the protection of pages.</summary>
    internal IEnumerable<string> GetArguments()
    {
        if (start.IsSafeMode || !settings.Get(BrowserSettings.HardwareAcceleration)) yield return "--disable-gpu";
        if (!settings.Get(BrowserSettings.VideoAcceleration)) yield return "--disable-accelerated-video-decode";
        if (settings.Get(BrowserSettings.GraphicsBackend) is not GraphicsBackend.Automatic and var backend)
            yield return "--use-angle=" + backend switch { GraphicsBackend.Direct3D11 => "d3d11", GraphicsBackend.OpenGL => "gl", _ => "vulkan" };
        if (!settings.Get(BrowserSettings.SmoothScrolling)) yield return "--disable-smooth-scrolling";
        if (!settings.Get(BrowserSettings.LimitBackgroundPages))
        {
            yield return "--disable-background-timer-throttling";
            yield return "--disable-renderer-backgrounding";
        }
        if (settings.Get(BrowserSettings.PageProcesses) is > 0 and var processes) yield return $"--renderer-process-limit={processes}";
        if (settings.Get(BrowserSettings.CacheMegabytes) is > 0 and var megabytes) yield return $"--disk-cache-size={megabytes * 1024L * 1024}";
        var lowMemory = settings.Get(BrowserSettings.LowMemoryMode);
        foreach (var flag in EngineFlag.ToSwitches(ActiveFlags, settings.Get(BrowserSettings.ScriptCompiler) ? [] : ["--jitless"])) yield return flag;
        // eWeb provides its own Keep/Discard warning UI; Edge SmartScreen would otherwise hold .exe downloads at 100% waiting for a hidden dialog.
        yield return "--safebrowsing-disable-download-protection";
        yield return lowMemory
            ? "--disable-features=msSmartScreenProtection,BackForwardCache,Prerender2,OptimizationHints,MediaRouter,Translate,AutofillServerCommunication"
            : "--disable-features=msSmartScreenProtection";
        if (!settings.Get(BrowserSettings.UseQuic)) yield return "--disable-quic";
        // Chromium itself only listens on 127.0.0.1. There is no setting to open it to the network.
        if (settings.Get(BrowserSettings.RemoteDebugging)) yield return $"--remote-debugging-port={settings.Get(BrowserSettings.DebuggingPort)}";
        if (!settings.Get(BrowserSettings.UseHttp2)) yield return "--disable-http2";
        if (!settings.Get(BrowserSettings.EngineBackgroundTraffic)) yield return "--disable-background-networking";
        if (settings.Get(BrowserSettings.LogNextStart))
        {
            yield return $"--log-net-log=\"{paths.NetworkLog}\"";
            yield return "--net-log-max-size-mb=100";
        }
        if (settings.Get(BrowserSettings.ProxyMode) == ProxyMode.None) yield return "--no-proxy-server";
        // Rebuilt from its parts, so the setting cannot smuggle in another switch.
        if (settings.Get(BrowserSettings.ProxyMode) == ProxyMode.Custom && Uri.TryCreate(settings.Get(BrowserSettings.ProxyAddress), UriKind.Absolute, out var proxy))
            yield return $"--proxy-server={proxy.Scheme}://{(proxy.HostNameType == UriHostNameType.IPv6 ? $"[{proxy.IdnHost.Trim('[', ']')}]" : proxy.IdnHost)}:{proxy.Port}";
        if (settings.Get(BrowserSettings.ProxyMode) == ProxyMode.Script && Uri.TryCreate(settings.Get(BrowserSettings.ProxyScript), UriKind.Absolute, out var script))
            yield return $"--proxy-pac-url=\"{script.AbsoluteUri}\"";
        if (settings.Get(BrowserSettings.ProxyMode) == ProxyMode.Custom && ProxyBypass.Split(settings.Get(BrowserSettings.ProxyBypass)) is { Count: > 0 } direct)
            yield return $"--proxy-bypass-list=\"{string.Join(';', direct)}\"";
        if (shield.EngineOptions.LocalAddresses == LocalAddressPolicy.PublicOnly) yield return "--webrtc-ip-handling-policy=default_public_interface_only";
        if (shield.EngineOptions.LocalAddresses == LocalAddressPolicy.ProxyOnly) yield return "--webrtc-ip-handling-policy=disable_non_proxied_udp";
        // WebView2 has no setting for this. Chromium offers the switch to let sites test that they work without third-party cookies.
        if (settings.Get(BrowserSettings.BlockThirdPartyCookies)) yield return "--test-third-party-cookie-phaseout";
    }

    private bool IsRunning() => diagnostics.GetEngineProcesses().Any(p => p.CommandLine.Contains(paths.Engine, StringComparison.OrdinalIgnoreCase));
}
