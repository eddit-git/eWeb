namespace eWeb.Core;

/// <param name="Domain">Begins with a dot when the cookie is also sent to subdomains.</param>
/// <param name="Expires">Null when the cookie ends with the browser session.</param>
public sealed record SiteCookie(string Name, string Value, string Domain, string Path, DateTimeOffset? Expires, bool IsSecure, bool IsHttpOnly, string SameSite)
{
    public string Host => Domain.TrimStart('.');

    // Cookie values sign people in, so they must never reach a log.
    public override string ToString() => "SiteCookie";
}

public sealed record StorageUsage(long Databases, long Caches, long ServiceWorkers, long Files)
{
    public long Total => Databases + Caches + ServiceWorkers + Files;
}

[Flags]
public enum BrowsingData
{
    None = 0, Cookies = 1, SiteStorage = 2, Cache = 4,
}

/// <summary>Cookies and storage of a profile, read from and changed in Chromium itself. Dispose when done.</summary>
public interface ISiteData : IDisposable
{
    Task<IReadOnlyList<SiteCookie>> GetCookiesAsync();

    /// <exception cref="ArgumentException">Chromium does not accept the cookie.</exception>
    Task SetCookieAsync(SiteCookie cookie);

    void DeleteCookie(SiteCookie cookie);
    Task<StorageUsage> GetUsageAsync(string origin);

    /// <summary>Deletes everything the site stored except cookies.</summary>
    Task ClearStorageAsync(string origin);

    /// <param name="since">Null for all time.</param>
    Task ClearAsync(BrowsingData kinds, DateTimeOffset? since);
}

public enum PageStorageKind { Local, Session, Database, Cache }

/// <param name="Value">Empty for databases and caches, which are listed by name only.</param>
public sealed record PageStorageItem(PageStorageKind Kind, string Name, string Value);

/// <summary>How long a site may keep cookies and other data.</summary>
public enum CookieRule
{
    Keep = 0,
    UntilExit = 1,

    /// <summary>Until its last tab closes.</summary>
    UntilClosed = 2,
}

public sealed record SiteCookieRule(string Site, CookieRule Rule);

public interface ICookieRuleStore
{
    Task<IReadOnlyList<SiteCookieRule>> GetAsync();
    Task SetAsync(string site, CookieRule? rule);
}

/// <summary>Deletes cookies and storage when the rule of their site says so.</summary>
public interface ISiteDataKeeper
{
    IReadOnlyList<SiteCookieRule> Rules { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler? Changed;

    Task StartAsync();

    /// <param name="site">A registrable domain such as example.com. Covers everything below it.</param>
    Task SetRuleAsync(string site, CookieRule? rule);

    string GetSite(string host);

    /// <summary>Deletes what must not outlive this run. Call it while no pages are open.</summary>
    Task CleanAsync();
}
