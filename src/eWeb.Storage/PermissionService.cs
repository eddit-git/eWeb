using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class PermissionService(ProfileDatabase database, ISettingsService settings, TimeProvider time) : IPermissionService
{
    /// <summary>How precise the time of last use is. Busy sites would otherwise cause constant writing.</summary>
    private static readonly TimeSpan UsePrecision = TimeSpan.FromHours(12);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Origin, SitePermission Kind), PermissionEntry> _entries = [];
    private readonly Dictionary<(string Origin, SitePermission Kind), PermissionDecision> _private = [];
    private readonly Dictionary<SitePermission, PermissionDecision> _defaults = [];

    public IReadOnlyList<PermissionEntry> Entries
    {
        get { lock (_gate) return [.. _entries.Values.OrderBy(e => new Uri(e.Origin).Host, StringComparer.Ordinal).ThenBy(e => e.Kind)]; }
    }

    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        var days = settings.Get(BrowserSettings.PermissionDays);
        var rows = await database.WriteAsync(c =>
        {
            // Permissions nobody needs any more are a risk without a benefit. Blocked sites stay blocked.
            if (days > 0) c.Execute("DELETE FROM WebsitePermissions WHERE Origin <> '' AND Decision = @allow AND LastUsed < @limit", new { allow = (int)PermissionDecision.Allow, limit = time.GetUtcNow().AddDays(-days) });
            return c.Query<(string Origin, int Kind, int Decision, long ChangedAt, long LastUsed)>("SELECT Origin, Kind, Decision, ChangedAt, LastUsed FROM WebsitePermissions").ToList();
        });
        lock (_gate)
            foreach (var row in rows)
            {
                var (kind, decision) = ((SitePermission)row.Kind, (PermissionDecision)row.Decision);
                if (!Enum.IsDefined(kind) || !Enum.IsDefined(decision)) continue;
                if (row.Origin.Length == 0) _defaults[kind] = decision;
                else _entries[(row.Origin, kind)] = new(row.Origin, kind, decision, DateTimeOffset.FromUnixTimeMilliseconds(row.ChangedAt), DateTimeOffset.FromUnixTimeMilliseconds(row.LastUsed), false);
            }
    }

    public PermissionDecision Check(SitePermission kind, string origin, bool isPrivate) => GetOwn(kind, origin, isPrivate) ?? GetDefault(kind);

    public PermissionDecision? GetOwn(SitePermission kind, string origin, bool isPrivate)
    {
        lock (_gate)
        {
            if (isPrivate && _private.TryGetValue((origin, kind), out var hidden)) return hidden;
            return _entries.TryGetValue((origin, kind), out var entry) ? entry.Decision : null;
        }
    }

    public PermissionDecision GetDefault(SitePermission kind)
    {
        lock (_gate) return _defaults.TryGetValue(kind, out var decision) ? decision : PermissionInfo.Of(kind).Default;
    }

    public async Task SetDefaultAsync(SitePermission kind, PermissionDecision decision)
    {
        lock (_gate) _defaults[kind] = decision;
        await StoreAsync("", kind, decision);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetAsync(SitePermission kind, string origin, PermissionDecision? decision, bool isTemporary, bool isPrivate)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (isPrivate)
            {
                if (decision is { } hidden) _private[(origin, kind)] = hidden;
                else _private.Remove((origin, kind));
            }
            else if (decision is { } value) _entries[(origin, kind)] = new(origin, kind, value, now, now, isTemporary);
            else _entries.Remove((origin, kind));
        }
        if (!isPrivate)
        {
            if (decision is { } value && !isTemporary) await StoreAsync(origin, kind, value);
            else await database.WriteAsync(c => { c.Execute("DELETE FROM WebsitePermissions WHERE Origin = @origin AND Kind = @kind", new { origin, kind = (int)kind }); });
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RecordUse(SitePermission kind, string origin)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (!_entries.TryGetValue((origin, kind), out var entry) || now - entry.LastUsed < UsePrecision) return;
            _entries[(origin, kind)] = entry with { LastUsed = now };
            if (entry.IsTemporary) return;
        }
        _ = database.WriteAsync(c => { c.Execute("UPDATE WebsitePermissions SET LastUsed = @now WHERE Origin = @origin AND Kind = @kind", new { now, origin, kind = (int)kind }); });
    }

    public async Task ResetSiteAsync(string origin)
    {
        lock (_gate)
            foreach (var key in _entries.Keys.Where(k => k.Origin == origin).ToList()) _entries.Remove(key);
        await database.WriteAsync(c => { c.Execute("DELETE FROM WebsitePermissions WHERE Origin = @origin", new { origin }); });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ForgetPrivate()
    {
        lock (_gate) _private.Clear();
    }

    private Task StoreAsync(string origin, SitePermission kind, PermissionDecision decision) => database.WriteAsync(c =>
    {
        c.Execute("INSERT OR REPLACE INTO WebsitePermissions (Origin, Kind, Decision, ChangedAt, LastUsed) VALUES (@origin, @kind, @decision, @now, @now)",
            new { origin, kind = (int)kind, decision = (int)decision, now = time.GetUtcNow() });
    });
}

public sealed class CookieRuleStore(ProfileDatabase database) : ICookieRuleStore
{
    public Task<IReadOnlyList<SiteCookieRule>> GetAsync() => database.ReadAsync<IReadOnlyList<SiteCookieRule>>(c =>
        [.. c.Query<(string Site, int Rule)>("SELECT Site, Rule FROM CookieRules").Where(r => Enum.IsDefined((CookieRule)r.Rule)).Select(r => new SiteCookieRule(r.Site, (CookieRule)r.Rule))]);

    public Task SetAsync(string site, CookieRule? rule) => database.WriteAsync(c =>
    {
        if (rule is { } value) c.Execute("INSERT OR REPLACE INTO CookieRules (Site, Rule) VALUES (@site, @value)", new { site, value = (int)value });
        else c.Execute("DELETE FROM CookieRules WHERE Site = @site", new { site });
    });
}
