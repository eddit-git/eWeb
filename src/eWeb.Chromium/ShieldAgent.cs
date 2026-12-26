using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Applies eWeb Shield to one page. Requests are judged before they leave. Elements are hidden by a script in an
/// isolated world: the page shares the document with it but can neither see nor call its functions.
/// </summary>
internal sealed class ShieldAgent(IPageShield shield, bool isPrivate, ILogger logger, Func<bool>? youtubeShieldActive = null)
{
    private const string World = "eWebShield";
    private const int MaxListed = 500;
    private const int MaxQuestion = 1_000_000;
    private const int MaxNames = 3000;

    // The same for every page until eWeb restarts, so a site always sees the same picture.
    private static readonly int CanvasSeed = Random.Shared.Next(1, int.MaxValue);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly List<BlockedRequest> _blocked = [];
    private CoreWebView2? _core;
    private string _strippedTo = "";

    // Chromium may already have prepared the request of a navigation that is being cancelled.
    private readonly HashSet<string> _refused = [];

    /// <summary>The page being shown or opened. Its protection level applies to everything inside it.</summary>
    private Uri? _page;

    /// <summary>The latest requests that were stopped, newest last.</summary>
    public IReadOnlyList<BlockedRequest> Blocked => _blocked;

    public int BlockedCount { get; private set; }

    public event EventHandler? Changed;

    /// <summary>Must complete before the first navigation.</summary>
    public async Task AttachAsync(CoreWebView2 core)
    {
        _core = core;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.WebResourceResponseReceived += OnResponseReceived;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.GetDevToolsProtocolEventReceiver("Page.frameNavigated").DevToolsProtocolEventReceived += OnDocumentShown;
        ApplyOptions();

        await CallAsync("Page.enable", new { });
        var options = shield.EngineOptions;
        if (options.HidesHardware) await CallAsync("Emulation.setHardwareConcurrencyOverride", new { hardwareConcurrency = 4 });
        if (FingerprintScript.Build(options, CanvasSeed) is { } script) await CallAsync("Page.addScriptToEvaluateOnNewDocument", new { source = script });
    }

    /// <summary>Applies the options that can change while a page is open.</summary>
    public void ApplyOptions()
    {
        // The options changed while the page is still being prepared. Attaching applies them.
        if (_core is null) return;
        var options = shield.EngineOptions;
        _core.Settings.IsReputationCheckingRequired = options.UsesSmartScreen;
        _core.Profile.PreferredTrackingPreventionLevel = options.TrackerStorage switch
        {
            TrackerStorageLevel.Off => CoreWebView2TrackingPreventionLevel.None,
            TrackerStorageLevel.Basic => CoreWebView2TrackingPreventionLevel.Basic,
            TrackerStorageLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
            // Balanced in Edge/WebView2 aggressively partitions OAuth/Firebase/TikTok QR login storage; use Basic for Balanced.
            _ => CoreWebView2TrackingPreventionLevel.Basic,
        };
    }

    /// <summary>Returns the rule that forbids opening a page, or null.</summary>
    public BlockedRequest? CheckPage(Uri address)
    {
        var blocked = Keep(shield.Check(address, ResourceKind.Document, address), address);
        if (blocked is not null) Refuse(address);
        return blocked;
    }

    public bool IsPopupBlocked(Uri address) => _page is { } page && Keep(shield.Check(address, ResourceKind.Popup, page), page) is not null;

    /// <summary>Counts a page that no rule forbids, but that the user did not ask for.</summary>
    public void RecordPopup(Uri? address)
    {
        if (_page is { } page) Keep(new(address is { Host.Length: > 0 } ? address : page, ResourceKind.Popup, BlockCategory.Annoyance, "Not opened by you", "Popup blocker"), page);
    }

    /// <summary>Where a navigation should go instead, or null to let it continue.</summary>
    public Uri? GetCleanAddress(CoreWebView2NavigationStartingEventArgs e, Uri address)
    {
        // Form data would be lost, and history must lead back to exactly where it was.
        if (e.NavigationKind != CoreWebView2NavigationKind.NewDocument || e.RequestHeaders.Contains("Content-Type") || !shield.GetProtection(address).RemovesTrackingParameters) return null;
        // A site that puts its parameters back would otherwise send the page in circles.
        if (_strippedTo == address.AbsoluteUri) return null;
        var clean = shield.RemoveTrackingParameters(address);
        if (ReferenceEquals(clean, address) || clean.AbsoluteUri == _strippedTo) return null;
        _strippedTo = clean.AbsoluteUri;
        Refuse(address);
        return clean;
    }

    /// <summary>Makes sure that nothing is sent to an address that the page is being led away from.</summary>
    public void LeadAway(Uri address) => Refuse(address);

    public void OnPageStarting(Uri? address)
    {
        _page = address;
        if (address is not null) _refused.Remove(WithoutFragment(address));
        _blocked.Clear();
        BlockedCount = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A failed navigation left the previous page in place.</summary>
    public void OnPageKept(Uri? address) => _page = address;

    private bool IsHandledByYouTubeShield(Uri page) =>
        youtubeShieldActive?.Invoke() == true && YouTubeAgent.IsYouTube(page);

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Cancel || _page is not { } page || IsHandledByYouTubeShield(page) || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var address)) return;
        var source = GetSource(e.RequestHeaders.Contains("Referer") ? e.RequestHeaders.GetHeader("Referer") : null);
        if (Keep(shield.Check(address, ResourceKind.Frame, page, source), page) is null) _refused.Remove(WithoutFragment(address));
        else
        {
            e.Cancel = true;
            Refuse(address);
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_page is not { } page || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var address)) return;
        // Let YouTubeAgent handle YouTube without EasyList 403s tripping BotGuard / 3037019 throttling.
        if (e.ResourceContext != CoreWebView2WebResourceContext.Document && IsHandledByYouTubeShield(page)) return;
        var headers = e.Request.Headers;
        // Pages and frames were judged when they began to navigate.
        var isRefused = e.ResourceContext == CoreWebView2WebResourceContext.Document
            ? _refused.Count > 0 && _refused.Contains(WithoutFragment(address))
            : Keep(shield.Check(address, ToKind(e.ResourceContext), page, GetSource(headers.Contains("Referer") ? headers.GetHeader("Referer") : null)), page) is not null;
        if (isRefused)
        {
            e.Response = _core!.Environment.CreateWebResourceResponse(null, 403, "Blocked by eWeb Shield", "");
            return;
        }
        if (address.Scheme is not ("http" or "https")) return;
        var protection = shield.GetProtection(page);
        if (protection.SendsOptOutSignal) headers.SetHeader("Sec-GPC", "1");
        if (protection.RemovesReferrer && headers.Contains("Referer") && Uri.TryCreate(headers.GetHeader("Referer"), UriKind.Absolute, out var referrer)
            && shield.GetSite(referrer.IdnHost) != shield.GetSite(address.IdnHost)
            && !PopupRules.IsPartner(address) && !PopupRules.IsAuthFlow(address))
            // Keep origin-only Referer (strict-origin-when-cross-origin) so CSRF/OAuth/QR login checks do not break.
            headers.SetHeader("Referer", $"{referrer.Scheme}://{referrer.Authority}/");
    }

    private void OnResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        var headers = e.Response.Headers;
        if (e.Response.StatusCode != 200 || !headers.Contains("Content-Length") || !headers.Contains("Content-Type")) return;
        if (!long.TryParse(headers.GetHeader("Content-Length"), out var bytes)) return;
        var type = headers.GetHeader("Content-Type");
        shield.RecordLoaded(
            type.Contains("javascript", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Script
            : type.StartsWith("text/css", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Stylesheet
            : type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Image
            : type.StartsWith("font/", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Font
            : type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Media
            : type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) ? ResourceKind.Frame : ResourceKind.Fetch, bytes);
    }

    /// <summary>
    /// Answers the questions of one document until it is gone. The script waits inside a call from here, so the page
    /// needs no function that leads out of it, and Chromium's Runtime domain, which pages can detect, stays off.
    /// </summary>
    private async void OnDocumentShown(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        try
        {
            using var shown = JsonDocument.Parse(e.ParameterObjectAsJson);
            var frame = shown.RootElement.GetProperty("frame");
            if (_page is not { } page || IsHandledByYouTubeShield(page) || !Uri.TryCreate(frame.GetProperty("url").GetString(), UriKind.Absolute, out var address)
                || address.Scheme is not ("http" or "https") || !shield.GetProtection(page).HidesElements) return;
            var host = address.IdnHost;

            using var world = JsonDocument.Parse(await CallAsync("Page.createIsolatedWorld", new { frameId = frame.GetProperty("id").GetString(), worldName = World }));
            var contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
            var expression = HidingScript.Source + $"eWebShieldTurn({ToAnswer(shield.GetHidingRules(page, host, [], isFirst: true))})";
            while (true)
            {
                using var reply = JsonDocument.Parse(await CallAsync("Runtime.evaluate", new { expression, contextId, awaitPromise = true, returnByValue = true }));
                if (!reply.RootElement.GetProperty("result").TryGetProperty("value", out var value) || value.GetString() is not { Length: <= MaxQuestion } text) return;
                // The names come from the page, so nothing about them is taken for granted.
                if (JsonSerializer.Deserialize<string[]>(text) is not { Length: <= MaxNames } names) return;
                expression = $"eWebShieldTurn({ToAnswer(shield.GetHidingRules(page, host, names, isFirst: false))})";
            }
        }
        // The document went away while its script was waiting.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
        catch (JsonException ex) { logger.LogWarning(ex, "Shield could not hide elements on a page"); }
    }

    private static string ToAnswer(HidingRules rules) =>
        JsonSerializer.Serialize(new { css = rules.Css, procedures = rules.Procedures.Select(steps => steps.Select(s => new[] { s.Kind, s.Argument })) }, Json);

    private BlockedRequest? Keep(BlockedRequest? request, Uri page)
    {
        if (request is null) return null;
        BlockedCount++;
        if (_blocked.Count == MaxListed) _blocked.RemoveAt(0);
        _blocked.Add(request);
        if (!isPrivate) shield.Record(request, page);
        Changed?.Invoke(this, EventArgs.Empty);
        return request;
    }

    private Task<string> CallAsync(string method, object parameters) => _core!.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters, Json));

    private void Refuse(Uri address) => _refused.Add(WithoutFragment(address));

    private static string WithoutFragment(Uri address) => address.GetLeftPart(UriPartial.Query);

    private static Uri? GetSource(string? referrer) => Uri.TryCreate(referrer, UriKind.Absolute, out var source) ? source : null;

    private static ResourceKind ToKind(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Stylesheet => ResourceKind.Stylesheet,
        CoreWebView2WebResourceContext.Image => ResourceKind.Image,
        CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.TextTrack => ResourceKind.Media,
        CoreWebView2WebResourceContext.Font => ResourceKind.Font,
        CoreWebView2WebResourceContext.Script => ResourceKind.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.EventSource => ResourceKind.Fetch,
        CoreWebView2WebResourceContext.Websocket => ResourceKind.WebSocket,
        CoreWebView2WebResourceContext.Ping or CoreWebView2WebResourceContext.CspViolationReport => ResourceKind.Ping,
        _ => ResourceKind.Other,
    };
}
