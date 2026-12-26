using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>Makes one page believe what a developer wants to test, with the same commands as Chromium's own developer tools.</summary>
internal sealed class TestAgent(ILogger logger)
{
    private readonly HashSet<string> _sessions = [];
    private CoreWebView2? _core;
    private PageTest _applied = PageTest.None;
    private double _appliedScale = 1;

    public void Attach(CoreWebView2 core)
    {
        _core = core;
        // Frames of other sites and workers live in processes of their own.
        core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
            var session = json.RootElement.GetProperty("sessionId").GetString()!;
            _sessions.Add(session);
            if (_applied != PageTest.None) _ = ApplyAsync(session, PageTest.None, _applied);
        };
        core.GetDevToolsProtocolEventReceiver("Target.detachedFromTarget").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
            _sessions.Remove(json.RootElement.GetProperty("sessionId").GetString()!);
        };
    }

    /// <param name="scale">How large the page is drawn, from 0 to 1.</param>
    /// <param name="userAgent">What the engine calls itself on this PC.</param>
    /// <remarks>Everything is sent at once, so that it is in force for a page that is opened right after this.</remarks>
    public Task ApplyAsync(PageTest test, double scale, string userAgent)
    {
        if (_core is null) return Task.CompletedTask;
        var calls = new List<Task>();
        var (before, scaleBefore) = (_applied, _appliedScale);
        (_applied, _appliedScale) = (test, scale);
        if ((test.Width, test.Height, test.PixelRatio, test.IsMobile, scale) != (before.Width, before.Height, before.PixelRatio, before.IsMobile, scaleBefore))
        {
            if (test.HasSize) calls.Add(CallAsync("", "Emulation.setDeviceMetricsOverride", new { width = test.Width, height = test.Height, deviceScaleFactor = test.PixelRatio, mobile = test.IsMobile, scale }));
            else calls.Add(CallAsync("", "Emulation.clearDeviceMetricsOverride", new { }));
        }
        if (test.IsMobile != before.IsMobile)
        {
            calls.Add(CallAsync("", "Emulation.setEmitTouchEventsForMouse", new { enabled = test.IsMobile, configuration = test.IsMobile ? "mobile" : "desktop" }));
            _mobileAgent = test.IsMobile ? ToMobile(userAgent) : "";
        }
        foreach (var session in _sessions.Prepend("")) calls.Add(ApplyAsync(session, before, test));
        return Task.WhenAll(calls);
    }

    private string _mobileAgent = "";

    private Task ApplyAsync(string session, PageTest before, PageTest test)
    {
        var calls = new List<Task>();
        if (test.IsMobile != before.IsMobile)
        {
            calls.Add(CallAsync(session, "Emulation.setTouchEmulationEnabled", new { enabled = test.IsMobile, maxTouchPoints = test.IsMobile ? 5 : 1 }));
            calls.Add(CallAsync(session, "Emulation.setUserAgentOverride", test.IsMobile
                ? new { userAgent = _mobileAgent, platform = "Linux armv81", userAgentMetadata = new { platform = "Android", platformVersion = "14.0.0", architecture = "", model = "", mobile = true } }
                : new { userAgent = "" }));
        }
        if (test.Speed != before.Speed)
            calls.Add(CallAsync(session, "Network.emulateNetworkConditions", new { offline = test.Speed.IsOffline, latency = test.Speed.Latency.TotalMilliseconds, downloadThroughput = ToBytes(test.Speed.Down), uploadThroughput = ToBytes(test.Speed.Up) }));
        if (test.Slowdown != before.Slowdown) calls.Add(CallAsync(session, "Emulation.setCPUThrottlingRate", new { rate = test.Slowdown }));
        if (test.SkipsCache != before.SkipsCache) calls.Add(CallAsync(session, "Network.setCacheDisabled", new { cacheDisabled = test.SkipsCache }));
        if (test.Blocked != before.Blocked) calls.Add(CallAsync(session, "Network.setBlockedURLs", new { urls = test.BlockedPatterns }));
        return Task.WhenAll(calls);
    }

    /// <summary>The engine's own name, as it would be on an Android phone of today.</summary>
    internal static string ToMobile(string userAgent)
    {
        var (start, end) = (userAgent.IndexOf('('), userAgent.IndexOf(')'));
        if (start < 0 || end < start) return userAgent;
        return (userAgent[..start] + "(Linux; Android 10; K)" + userAgent[(end + 1)..]).Replace(" Safari/", " Mobile Safari/", StringComparison.Ordinal);
    }

    /// <summary>From kilobits to bytes for each second. Chromium reads -1 as no limit.</summary>
    private static double ToBytes(int kilobits) => kilobits > 0 ? kilobits * 125.0 : -1;

    private async Task CallAsync(string session, string method, object parameters)
    {
        if (_core is not { } core) return;
        var json = JsonSerializer.Serialize(parameters);
        try { await (session.Length == 0 ? core.CallDevToolsProtocolMethodAsync(method, json) : core.CallDevToolsProtocolMethodForSessionAsync(session, method, json)); }
        // Workers have no screen and no processor of their own, and any page can be gone by now.
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            if (session.Length == 0) logger.LogWarning("{Method} did not work: {Reason}", method, ex.Message);
        }
    }
}