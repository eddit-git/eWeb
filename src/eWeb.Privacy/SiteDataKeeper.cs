using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Privacy;

/// <summary>Follows which sites are open, so that data can be deleted once the last page of a site is gone. Lives on the UI thread.</summary>
public sealed class SiteDataKeeper : ISiteDataKeeper, IDisposable
{
    /// <summary>Signing in often passes through a page of another site for a moment.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

    private readonly IBrowserEngine _engine;
    private readonly IPageShield _shield;
    private readonly ICookieRuleStore _store;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<SiteDataKeeper> _logger;
    private readonly Dictionary<string, CookieRule> _rules = [];
    private readonly Dictionary<string, DateTimeOffset> _left = [];
    private readonly HashSet<string> _visited = [];
    private HashSet<string> _open = [];
    private bool _isWaiting;

    public SiteDataKeeper(IBrowserEngine engine, IPageShield shield, ICookieRuleStore store, ISettingsService settings, TimeProvider time, ILogger<SiteDataKeeper> logger)
    {
        (_engine, _shield, _store, _settings, _time, _logger) = (engine, shield, store, settings, time, logger);
        engine.PagesChanged += OnPagesChanged;
    }

    public IReadOnlyList<SiteCookieRule> Rules => [.. _rules.Select(r => new SiteCookieRule(r.Key, r.Value)).OrderBy(r => r.Site, StringComparer.Ordinal)];

    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        foreach (var rule in await _store.GetAsync()) _rules[rule.Site] = rule.Rule;
    }

    public async Task SetRuleAsync(string site, CookieRule? rule)
    {
        if (rule is { } value) _rules[site] = value;
        else _rules.Remove(site);
        await _store.SetAsync(site, rule);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string GetSite(string host) => _shield.GetSite(host);

    public async Task CleanAsync()
    {
        var clearsCache = _settings.Get(BrowserSettings.ClearCacheOnExit);
        var usesRules = _rules.Values.Any(r => r != CookieRule.Keep) || _settings.Get(BrowserSettings.CookieRule) != CookieRule.Keep;
        if (_engine.State != EngineState.Ready || !(clearsCache || usesRules)) return;
        using var data = await _engine.OpenDataAsync();
        if (clearsCache) await data.ClearAsync(BrowsingData.Cache, null);
        if (usesRules) await DeleteAsync(data, site => RuleOf(site) != CookieRule.Keep);
    }

    public void Dispose() => _engine.PagesChanged -= OnPagesChanged;

    internal CookieRule RuleOf(string site) => _rules.TryGetValue(site, out var rule) ? rule : _settings.Get(BrowserSettings.CookieRule);

    private void OnPagesChanged(object? sender, EventArgs e)
    {
        _visited.UnionWith(_engine.OpenHosts);
        HashSet<string> open = [.. _engine.OpenHosts.Select(GetSite)];
        foreach (var site in _open.Where(s => !open.Contains(s) && RuleOf(s) == CookieRule.UntilClosed)) _left[site] = _time.GetUtcNow();
        foreach (var site in open) _left.Remove(site);
        _open = open;
        if (_left.Count > 0 && !_isWaiting) _ = CleanClosedSitesAsync();
    }

    private async Task CleanClosedSitesAsync()
    {
        _isWaiting = true;
        try
        {
            while (_left.Count > 0)
            {
                var wait = _left.Values.Min() + Grace - _time.GetUtcNow();
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _time);
                if (_engine.State != EngineState.Ready) return;
                var now = _time.GetUtcNow();
                var due = _left.Where(l => now - l.Value >= Grace).Select(l => l.Key).ToHashSet();
                if (due.Count == 0) continue;
                foreach (var site in due) _left.Remove(site);
                using var data = await _engine.OpenDataAsync();
                await DeleteAsync(data, due.Contains);
            }
        }
        // Nobody waits for this task, and the next site that closes starts it again.
        catch (Exception ex) { _logger.LogError(ex, "Site data could not be deleted"); }
        finally { _isWaiting = false; }
    }

    private async Task DeleteAsync(ISiteData data, Func<string, bool> isChosen)
    {
        var cookies = await data.GetCookiesAsync();
        foreach (var cookie in cookies.Where(c => isChosen(GetSite(c.Host)))) data.DeleteCookie(cookie);
        // Chromium cannot list who stored what, so this covers hosts that were open and hosts with cookies.
        foreach (var host in cookies.Select(c => c.Host).Concat(_visited).Distinct().Where(h => isChosen(GetSite(h))).ToList())
        {
            await data.ClearStorageAsync($"https://{host}");
            await data.ClearStorageAsync($"http://{host}");
        }
    }
}
