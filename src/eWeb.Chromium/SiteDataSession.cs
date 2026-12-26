using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Reaches the cookies and storage of a profile through a page without a window, because WebView2 gives access to a
/// profile only through a page that uses it.
/// </summary>
internal sealed class SiteDataSession : ISiteData
{
    private readonly CoreWebView2Controller _controller;
    private readonly CoreWebView2 _core;
    private readonly Action _closed;
    private readonly List<SiteCookie> _deleted = [];
    private bool _isDisposed;

    public SiteDataSession(CoreWebView2Controller controller, Action closed)
    {
        _controller = controller;
        _core = controller.CoreWebView2;
        _closed = closed;
        // Hidden helper pages must not be treated as foreground renderers by Chromium.
        _controller.IsVisible = false;
        _core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
    }

    internal async Task TrySuspendAsync()
    {
        if (_isDisposed || _core.IsSuspended) return;
        try { await _core.TrySuspendAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    internal CoreWebView2Profile Profile => _core.Profile;

    public async Task<IReadOnlyList<SiteCookie>> GetCookiesAsync()
    {
        var cookies = await ReadCookiesAsync();
        // Chromium deletes a moment after it was told to. Nobody should see a cookie they have just deleted.
        for (var attempt = 0; attempt < 10 && _deleted.Exists(cookies.Contains); attempt++)
        {
            await Task.Delay(30);
            cookies = await ReadCookiesAsync();
        }
        _deleted.Clear();
        return cookies;
    }

    private async Task<IReadOnlyList<SiteCookie>> ReadCookiesAsync() =>
        [.. (await _core.CookieManager.GetCookiesAsync(null)).Select(c => new SiteCookie(c.Name, c.Value, c.Domain, c.Path,
            c.IsSession ? null : new DateTimeOffset(DateTime.SpecifyKind(c.Expires, DateTimeKind.Utc)), c.IsSecure, c.IsHttpOnly, c.SameSite.ToString()))];

    public async Task SetCookieAsync(SiteCookie cookie)
    {
        // The change takes effect some time after AddOrUpdateCookie returns, and a refused cookie only shows by its absence.
        _core.CookieManager.AddOrUpdateCookie(ToEngine(cookie));
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if ((await GetCookiesAsync()).Any(c => c.Name == cookie.Name && c.Host == cookie.Host && c.Path == cookie.Path && c.Value == cookie.Value)) return;
            await Task.Delay(30);
        }
        throw new ArgumentException("Chromium did not accept this cookie.", nameof(cookie));
    }

    public void DeleteCookie(SiteCookie cookie)
    {
        _core.CookieManager.DeleteCookiesWithDomainAndPath(cookie.Name, cookie.Domain, cookie.Path);
        _deleted.Add(cookie);
    }

    public async Task<StorageUsage> GetUsageAsync(string origin)
    {
        using var reply = JsonDocument.Parse(await CallAsync("Storage.getUsageAndQuota", new { origin }));
        var usage = reply.RootElement.GetProperty("usageBreakdown").EnumerateArray().ToDictionary(u => u.GetProperty("storageType").GetString()!, u => (long)u.GetProperty("usage").GetDouble());
        return new(usage.GetValueOrDefault("indexeddb"), usage.GetValueOrDefault("cache_storage"), usage.GetValueOrDefault("service_workers"), usage.GetValueOrDefault("file_systems"));
    }

    public Task ClearStorageAsync(string origin) => CallAsync("Storage.clearDataForOrigin", new { origin, storageTypes = "file_systems,indexeddb,local_storage,service_workers,cache_storage,shared_storage,storage_buckets" });

    public Task ClearAsync(BrowsingData kinds, DateTimeOffset? since)
    {
        CoreWebView2BrowsingDataKinds chosen = 0;
        if (kinds.HasFlag(BrowsingData.Cookies)) chosen |= CoreWebView2BrowsingDataKinds.Cookies;
        if (kinds.HasFlag(BrowsingData.SiteStorage)) chosen |= CoreWebView2BrowsingDataKinds.AllDomStorage;
        if (kinds.HasFlag(BrowsingData.Cache)) chosen |= CoreWebView2BrowsingDataKinds.DiskCache;
        if (chosen == 0) return Task.CompletedTask;
        return since is { } start ? _core.Profile.ClearBrowsingDataAsync(chosen, start.UtcDateTime, DateTime.UtcNow.AddMinutes(1)) : _core.Profile.ClearBrowsingDataAsync(chosen);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _controller.Close();
        _closed();
    }

    private CoreWebView2Cookie ToEngine(SiteCookie cookie)
    {
        var result = _core.CookieManager.CreateCookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path);
        result.IsSecure = cookie.IsSecure;
        result.IsHttpOnly = cookie.IsHttpOnly;
        result.SameSite = Enum.TryParse<CoreWebView2CookieSameSiteKind>(cookie.SameSite, out var sameSite) ? sameSite : CoreWebView2CookieSameSiteKind.Lax;
        if (cookie.Expires is { } expires) result.Expires = expires.UtcDateTime;
        return result;
    }

    private Task<string> CallAsync(string method, object parameters) => _core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));
}
