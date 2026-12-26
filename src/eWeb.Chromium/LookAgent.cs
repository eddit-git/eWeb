using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>Gives a page the look that the user chose for its site: darkened by Chromium, with own rules, or both.</summary>
internal sealed class LookAgent(ISiteLookStore looks, ISettingsService settings, Func<Exception, bool> isEngineFailure, ILogger logger) : IDisposable
{
    private CoreWebView2? _core;
    private Uri? _page;
    private bool _isDark;
    private bool _hasCss;

    public void Attach(CoreWebView2 core)
    {
        _core = core;
        core.GetDevToolsProtocolEventReceiver("Page.frameNavigated").DevToolsProtocolEventReceived += OnDocumentShown;
        looks.Changed += OnLooksChanged;
        settings.Changed += OnSettingChanged;
    }

    public void OnPageStarting(Uri? address)
    {
        _page = address;
        _hasCss = false;
        _ = DarkenAsync();
    }

    public void Dispose()
    {
        looks.Changed -= OnLooksChanged;
        settings.Changed -= OnSettingChanged;
        _core = null;
    }

    private SiteLook? Look => _page is { Scheme: "http" or "https" } page ? looks.Find(page.IdnHost) : null;

    private void OnLooksChanged(object? sender, EventArgs e)
    {
        _ = DarkenAsync();
        _ = ApplyCssAsync();
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.DarkenWebsites) _ = DarkenAsync();
    }

    private void OnDocumentShown(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (Look is not { Css.Length: > 0 }) return;
        using var shown = JsonDocument.Parse(e.ParameterObjectAsJson);
        if (!shown.RootElement.GetProperty("frame").TryGetProperty("parentId", out _)) _ = ApplyCssAsync();
    }

    private Task DarkenAsync()
    {
        var isDark = _page is { Scheme: "http" or "https" } && (Look?.Darkness ?? SiteDarkness.General) switch { SiteDarkness.Darkened => true, SiteDarkness.Original => false, _ => settings.Get(BrowserSettings.DarkenWebsites) };
        if (isDark == _isDark) return Task.CompletedTask;
        _isDark = isDark;
        // Without a value Chromium goes back to its own choice, which is the original look.
        return TryAsync(core => core.CallDevToolsProtocolMethodAsync("Emulation.setAutoDarkModeOverride", isDark ? """{"enabled":true}""" : "{}"));
    }

    private Task ApplyCssAsync()
    {
        var css = Look?.Css ?? "";
        if (css.Length == 0 && !_hasCss) return Task.CompletedTask;
        _hasCss = css.Length > 0;
        return TryAsync(core => PageWorld.RunAsync(core, $"{PageScripts.ApplyCss}({JsonSerializer.Serialize(css)})"));
    }

    private async Task TryAsync(Func<CoreWebView2, Task> run)
    {
        if (_core is not { } core) return;
        try { await run(core); }
        // The page went away meanwhile.
        catch (Exception ex) when (isEngineFailure(ex)) { logger.LogDebug(ex, "The look of a page could not be changed"); }
    }
}