using System.Runtime.InteropServices;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>Reaches the extension system of a profile through a page without a window.</summary>
internal sealed class AddonHost(CoreWebView2Profile profile, IDisposable session) : IAddonHost
{
    /// <summary>Parts of Chromium itself that it lists as extensions.</summary>
    private static readonly HashSet<string> OwnParts = ["dgiklkfkllikcanfonkcabmbdfmgleag", "mhjfbmdgcfjbbpaeojofohoefgiehjai"];

    public async Task<IReadOnlyList<EngineAddon>> GetAsync() => [.. (await ReadAsync()).Select(Convert)];

    public async Task<EngineAddon> AddAsync(string folder)
    {
        try { return Convert(await profile.AddBrowserExtensionAsync(folder)); }
        catch (Exception ex) when (ex is COMException or ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            throw new AddonException("Chromium did not accept this add-on. Its manifest may ask for something that is not allowed, or a file may be missing.", ex);
        }
    }

    public async Task SetEnabledAsync(string id, bool isEnabled)
    {
        if (await FindAsync(id) is { } addon) await addon.EnableAsync(isEnabled);
    }

    public async Task RemoveAsync(string id)
    {
        if (await FindAsync(id) is { } addon) await addon.RemoveAsync();
    }

    public void Dispose() => session.Dispose();

    private async Task<CoreWebView2BrowserExtension?> FindAsync(string id) => (await ReadAsync()).FirstOrDefault(a => a.Id == id);

    private async Task<IEnumerable<CoreWebView2BrowserExtension>> ReadAsync() => (await profile.GetBrowserExtensionsAsync()).Where(a => !OwnParts.Contains(a.Id));

    private static EngineAddon Convert(CoreWebView2BrowserExtension addon) => new(addon.Id, addon.Name, addon.IsEnabled);
}
