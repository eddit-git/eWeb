using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>Reads what a page stored, through Chromium rather than through functions the page could have replaced.</summary>
internal static class PageStorage
{
    // Keeps one very large value from filling the memory of eWeb.
    private const int MaxValue = 100_000;

    public static async Task<IReadOnlyList<PageStorageItem>> ReadAsync(CoreWebView2 core, string origin)
    {
        List<PageStorageItem> result = [];
        foreach (var kind in new[] { PageStorageKind.Local, PageStorageKind.Session })
        {
            using var reply = JsonDocument.Parse(await CallAsync(core, "DOMStorage.getDOMStorageItems", new { storageId = StorageId(origin, kind) }));
            result.AddRange(reply.RootElement.GetProperty("entries").EnumerateArray().Select(e => new PageStorageItem(kind, e[0].GetString() ?? "", Shorten(e[1].GetString() ?? ""))));
        }
        using (var reply = JsonDocument.Parse(await CallAsync(core, "IndexedDB.requestDatabaseNames", new { securityOrigin = origin })))
            result.AddRange(reply.RootElement.GetProperty("databaseNames").EnumerateArray().Select(n => new PageStorageItem(PageStorageKind.Database, n.GetString() ?? "", "")));
        result.AddRange((await GetCachesAsync(core, origin)).Select(c => new PageStorageItem(PageStorageKind.Cache, c.Name, "")));
        return result;
    }

    public static async Task DeleteAsync(CoreWebView2 core, string origin, PageStorageItem item)
    {
        switch (item.Kind)
        {
            case PageStorageKind.Database: await CallAsync(core, "IndexedDB.deleteDatabase", new { securityOrigin = origin, databaseName = item.Name }); break;
            case PageStorageKind.Cache:
                foreach (var cache in (await GetCachesAsync(core, origin)).Where(c => c.Name == item.Name)) await CallAsync(core, "CacheStorage.deleteCache", new { cacheId = cache.Id });
                break;
            default: await CallAsync(core, "DOMStorage.removeDOMStorageItem", new { storageId = StorageId(origin, item.Kind), key = item.Name }); break;
        }
    }

    private static async Task<List<(string Id, string Name)>> GetCachesAsync(CoreWebView2 core, string origin)
    {
        using var reply = JsonDocument.Parse(await CallAsync(core, "CacheStorage.requestCacheNames", new { securityOrigin = origin }));
        return [.. reply.RootElement.GetProperty("caches").EnumerateArray().Select(c => (c.GetProperty("cacheId").GetString() ?? "", c.GetProperty("cacheName").GetString() ?? ""))];
    }

    private static object StorageId(string origin, PageStorageKind kind) => new { securityOrigin = origin, isLocalStorage = kind == PageStorageKind.Local };
    private static string Shorten(string value) => value.Length > MaxValue ? value[..MaxValue] : value;
    private static Task<string> CallAsync(CoreWebView2 core, string method, object parameters) => core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));
}