using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One site with everything it keeps on this PC.</summary>
public sealed partial class SiteDataRow(string site, IReadOnlyList<SiteCookie> cookies, IReadOnlyList<string> origins, ISiteDataKeeper keeper) : ObservableObject
{
    private const string General = "Default";

    public string Site { get; } = site;
    public IReadOnlyList<SiteCookie> Cookies { get; } = cookies;
    public IReadOnlyList<string> Origins { get; } = origins;
    public string Initial => Site.Length > 0 ? Site[..1].ToUpperInvariant() : "?";

    /// <summary>Null until Chromium has answered.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary))] public partial StorageUsage? Usage { get; set; }

    public string Summary => (Cookies.Count switch { 0 => "No cookies", 1 => "1 cookie", _ => $"{Cookies.Count:N0} cookies" })
        + (Usage is { Total: > 0 } usage ? $", {FormatSize(usage.Total)} stored" : "");

    public static IReadOnlyList<SettingChoice> Rules { get; } = [new(General, "Default"), .. BrowserSettings.CookieRule.Choices];

    public object Rule
    {
        get => keeper.Rules.FirstOrDefault(r => r.Site == Site) is { } rule ? rule.Rule : General;
        set
        {
            if (value is null || value.Equals(Rule)) return;
            _ = keeper.SetRuleAsync(Site, value as CookieRule?);
            OnPropertyChanged();
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GB", >= 1 << 20 => $"{bytes / (double)(1 << 20):N1} MB", >= 1 << 10 => $"{bytes / 1024d:N0} KB", _ => $"{bytes:N0} bytes",
    };
}

/// <summary>A cookie on the page. Its value stays hidden until the user has proved who they are.</summary>
public sealed partial class CookieRow(SiteCookie cookie) : ObservableObject
{
    public SiteCookie Cookie { get; } = cookie;
    public string Scope => $"{Cookie.Domain}{(Cookie.Path == "/" ? "" : Cookie.Path)}";
    public string Expiry => Cookie.Expires is { } expires ? $"until {expires.ToLocalTime():d}" : "until eWeb closes";
    public string SameSite => $"SameSite {Cookie.SameSite}";

    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial string Value { get; set; } = "";
    [ObservableProperty] public partial string Until { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";
}

public sealed record StoredItemRow(PageStorageItem Item)
{
    public string Kind => Item.Kind switch { PageStorageKind.Local => "Local storage", PageStorageKind.Session => "Session storage", PageStorageKind.Database => "Database", _ => "Cache" };
    public string Size => Item.Kind is PageStorageKind.Local or PageStorageKind.Session ? $"{Item.Value.Length:N0} characters" : "";
}

/// <summary>eweb://cookies and eweb://storage: the same sites, ordered by name or by size.</summary>
public sealed partial class SiteDataViewModel : ObservableObject, IDisposable
{
    private const int MaxSites = 300;

    private readonly TabViewModel _tab;
    private readonly ProfileContext _context;
    private readonly bool _isStorage;
    private readonly CancellationTokenSource _closed = new();
    private IReadOnlyList<SiteDataRow> _all = [];
    private ISiteData? _data;

    public SiteDataViewModel(TabViewModel tab, bool isStorage)
    {
        _tab = tab;
        _context = tab.Context;
        _isStorage = isStorage;
        Loaded = LoadAsync(Uri.UnescapeDataString(tab.Address.AbsolutePath.Trim('/')));
    }

    /// <summary>Finishes when the sites are shown and measured.</summary>
    internal Task Loaded { get; private set; }

    public string Heading => _isStorage ? "Website storage" : "Cookies and site data";
    public bool IsPrivate => _tab.IsPrivate;

    [ObservableProperty] public partial IReadOnlyList<SiteDataRow> Sites { get; private set; } = [];
    [ObservableProperty] public partial SiteDataRow? Selected { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial string StorageNote { get; private set; } = "";
    public ObservableCollection<CookieRow> Cookies { get; } = [];
    public ObservableCollection<StoredItemRow> Stored { get; } = [];

    private IDialogs Dialogs => _tab.Owner!.Shell.Dialogs;

    public void Dispose()
    {
        _closed.Cancel();
        _closed.Dispose();
        _data?.Dispose();
    }

    [RelayCommand] private Task Reload() => Loaded = LoadAsync(Selected?.Site ?? "");
    [RelayCommand] private void Close() => Selected = null;
    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.CookieRule);

    [RelayCommand]
    private async Task DeleteSite(SiteDataRow row)
    {
        if (_data is null || !Dialogs.Confirm($"Delete the data of {row.Site}?", "You will be signed out there, and anything the site stored only on this PC is lost.", "Delete", isDangerous: true)) return;
        foreach (var cookie in row.Cookies) _data.DeleteCookie(cookie);
        foreach (var origin in row.Origins) await _data.ClearStorageAsync(origin);
        Message = $"The data of {row.Site} is deleted.";
        Selected = null;
        await Reload();
    }

    [RelayCommand]
    private async Task DeleteSessions()
    {
        if (_data is null || !Dialogs.Confirm("Delete all session cookies?", "These are the cookies that end when eWeb closes. Sites that use them will sign you out.", "Delete", isDangerous: true)) return;
        foreach (var cookie in (await _data.GetCookiesAsync()).Where(c => c.Expires is null)) _data.DeleteCookie(cookie);
        await Reload();
    }

    [RelayCommand]
    private async Task DeleteAll()
    {
        if (_data is null || !Dialogs.Confirm("Delete the data of every site?", "All cookies, website storage and cached files of this profile will be deleted. You will be signed out everywhere.", "Delete everything", isDangerous: true)) return;
        await _data.ClearAsync(BrowsingData.Cookies | BrowsingData.SiteStorage | BrowsingData.Cache, null);
        Message = "The data of every site is deleted.";
        Selected = null;
        await Reload();
    }

    [RelayCommand]
    private async Task ClearCache()
    {
        if (_data is null) return;
        await _data.ClearAsync(BrowsingData.Cache, null);
        Message = "The cache is empty.";
    }

    [RelayCommand]
    private async Task EditCookie(CookieRow row)
    {
        if (!await _context.Identification.ConfirmAsync("show the value of a cookie")) return;
        (row.Value, row.Until, row.Error) = (row.Cookie.Value, row.Cookie.Expires?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "", "");
        row.IsEditing = true;
    }

    [RelayCommand] private void CancelCookie(CookieRow row) => (row.IsEditing, row.Value) = (false, "");

    [RelayCommand]
    private async Task SaveCookie(CookieRow row)
    {
        if (_data is null) return;
        DateTimeOffset? expires = null;
        if (row.Until.Trim().Length > 0)
        {
            if (!DateTimeOffset.TryParseExact(row.Until.Trim(), ["yyyy-MM-dd HH:mm", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) || date <= DateTimeOffset.UtcNow)
            {
                row.Error = "Enter a later date such as 2030-12-31, or nothing to end the cookie with eWeb.";
                return;
            }
            // An unchanged minute must not cut off the seconds.
            expires = row.Cookie.Expires is { } old && old.ToUnixTimeSeconds() / 60 == date.ToUnixTimeSeconds() / 60 ? old : date;
        }
        try { await _data.SetCookieAsync(row.Cookie with { Value = row.Value, Expires = expires }); }
        catch (ArgumentException) { row.Error = "Chromium does not accept this value."; return; }
        await Reload();
    }

    [RelayCommand]
    private async Task DeleteCookie(CookieRow row)
    {
        if (_data is null) return;
        _data.DeleteCookie(row.Cookie);
        await Reload();
    }

    [RelayCommand]
    private async Task DeleteStored(StoredItemRow row)
    {
        if (FindPage()?.View is not { } view) return;
        await view.DeleteStorageAsync(row.Item);
        await ShowStoredAsync();
    }

    partial void OnQueryChanged(string value) => Filter();

    partial void OnSelectedChanged(SiteDataRow? value)
    {
        Cookies.Clear();
        Stored.Clear();
        StorageNote = "";
        if (value is null) return;
        foreach (var cookie in value.Cookies.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)) Cookies.Add(new(cookie));
        _ = ShowStoredAsync();
    }

    private async Task LoadAsync(string site)
    {
        IsLoading = true;
        try
        {
            _data ??= await _context.Engine.OpenDataAsync();
            var cookies = await _data.GetCookiesAsync();
            // Chromium does not list which sites stored something, so known sites are asked one by one.
            var visited = await _context.History.GetMostVisitedAsync(MaxSites);
            if (_closed.IsCancellationRequested) return;
            var origins = visited.Select(v => SiteOrigin.Parse(v.Address)).OfType<string>()
                .Concat(cookies.SelectMany(c => c.IsSecure ? new[] { $"https://{c.Host}" } : [$"https://{c.Host}", $"http://{c.Host}"])).Distinct()
                .ToLookup(o => _context.SiteData.GetSite(new Uri(o).IdnHost));
            var bySite = cookies.ToLookup(c => _context.SiteData.GetSite(c.Host));
            _all = [.. bySite.Select(g => g.Key).Concat(origins.Select(g => g.Key)).Distinct().Order(StringComparer.Ordinal)
                .Select(s => new SiteDataRow(s, [.. bySite[s]], [.. origins[s]], _context.SiteData))];
            Filter();
            Selected = _all.FirstOrDefault(s => s.Site == site);
            await MeasureAsync(_data, _all);
        }
        catch (Exception) when (_closed.IsCancellationRequested) { } // The page was closed while Chromium was answering.
        catch (InvalidOperationException) { Message = "The browser engine is not running, so site data cannot be read."; }
        finally { IsLoading = false; }
    }

    private async Task MeasureAsync(ISiteData data, IReadOnlyList<SiteDataRow> rows)
    {
        foreach (var row in rows)
        {
            var usage = new StorageUsage(0, 0, 0, 0);
            foreach (var origin in row.Origins)
            {
                if (_closed.IsCancellationRequested || !ReferenceEquals(rows, _all)) return;
                var part = await data.GetUsageAsync(origin);
                usage = new(usage.Databases + part.Databases, usage.Caches + part.Caches, usage.ServiceWorkers + part.ServiceWorkers, usage.Files + part.Files);
            }
            row.Usage = usage;
        }
        // Visited sites that keep nothing would only be noise.
        _all = [.. rows.Where(r => r.Cookies.Count > 0 || r.Usage!.Total > 0 || r == Selected)];
        Filter();
    }

    private void Filter()
    {
        var query = Query.Trim();
        var found = _all.Where(s => query.Length == 0 || s.Site.Contains(query, StringComparison.OrdinalIgnoreCase) || s.Cookies.Any(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)));
        Sites = [.. _isStorage ? found.OrderByDescending(s => s.Usage?.Total ?? 0) : found];
        Summary = $"{_all.Count:N0} {(_all.Count == 1 ? "site" : "sites")}, {_all.Sum(s => s.Cookies.Count):N0} cookies, {SiteDataRow.FormatSize(_all.Sum(s => s.Usage?.Total ?? 0))} in website storage";
    }

    /// <summary>Chromium shows local storage, databases and caches only through a page of the same origin.</summary>
    private TabViewModel? FindPage() => Selected is not { } site ? null : _tab.Owner?.Tabs.FirstOrDefault(t => !t.IsPrivate && t.Content == TabContent.Page && t.View is not null && _context.SiteData.GetSite(t.Address.IdnHost) == site.Site);

    private async Task ShowStoredAsync()
    {
        if (FindPage() is not { } page)
        {
            StorageNote = "Open the site in a tab of this window to see its local storage, databases and caches.";
            return;
        }
        var site = Selected;
        var items = await page.View!.GetStorageAsync();
        if (site != Selected) return;
        Stored.Clear();
        foreach (var item in items) Stored.Add(new(item));
        StorageNote = items.Count == 0 ? $"{page.Address.Host} keeps no local storage, databases or caches." : $"From the open tab of {page.Address.Host}:";
    }
}

/// <summary>The general decision for one permission.</summary>
public sealed class PermissionDefault(IPermissionService permissions, PermissionInfo info) : ObservableObject
{
    public PermissionInfo Info { get; } = info;
    public IReadOnlyList<SettingChoice> Choices { get; } =
    [
        .. info.CanAsk ? [new SettingChoice(PermissionDecision.Ask, "Ask")] : Array.Empty<SettingChoice>(),
        .. info.CanAsk ? Array.Empty<SettingChoice>() : [new SettingChoice(PermissionDecision.Allow, "Allow")],
        new(PermissionDecision.Block, "Block"),
    ];

    public PermissionDecision Value
    {
        get => permissions.GetDefault(Info.Kind);
        set { if (value != Value) _ = permissions.SetDefaultAsync(Info.Kind, value); }
    }
}

public sealed record PermissionSite(string Origin, string Title, IReadOnlyList<PermissionRow> Rows);

/// <summary>eweb://permissions: what every site may do, and the exceptions.</summary>
public sealed partial class PermissionsViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly IPermissionService _permissions;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public PermissionsViewModel(TabViewModel tab)
    {
        _tab = tab;
        _permissions = tab.Context.Permissions;
        _permissions.Changed += OnChanged;
        Defaults = [.. PermissionInfo.All.Select(p => new PermissionDefault(_permissions, p))];
        Refresh();
    }

    public IReadOnlyList<PermissionDefault> Defaults { get; }
    public IReadOnlyList<PermissionInfo> Kinds { get; } = PermissionInfo.All;
    public IReadOnlyList<SettingChoice> Decisions { get; } = [new(PermissionDecision.Allow, "Allow"), new(PermissionDecision.Block, "Block")];

    [ObservableProperty] public partial IReadOnlyList<PermissionSite> Sites { get; private set; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial string Site { get; set; } = "";
    [ObservableProperty] public partial PermissionInfo Kind { get; set; } = PermissionInfo.Of(SitePermission.JavaScript);
    [ObservableProperty] public partial PermissionDecision Decision { get; set; } = PermissionDecision.Block;
    [ObservableProperty] public partial string Error { get; private set; } = "";

    public void Dispose() => _permissions.Changed -= OnChanged;

    [RelayCommand] private Task Reset(PermissionSite site) => _permissions.ResetSiteAsync(site.Origin);
    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.PermissionDays);

    [RelayCommand]
    private async Task Add()
    {
        var origin = SiteOrigin.Parse(Site.Trim());
        Error = origin is null ? "Enter a site such as example.com."
            : Decision == PermissionDecision.Allow && !Kind.CanAlwaysAllow ? "eWeb asks about other programs every time, because one answer would cover any program on this PC." : "";
        if (Error.Length > 0) return;
        await _permissions.SetAsync(Kind.Kind, origin!, Decision, isTemporary: false, isPrivate: false);
        Site = "";
    }

    partial void OnQueryChanged(string value) => Refresh();

    private void OnChanged(object? sender, EventArgs e)
    {
        if (_ui is null) Refresh();
        else _ui.Post(_ => Refresh(), null);
    }

    private void Refresh()
    {
        var query = Query.Trim();
        Sites = [.. _permissions.Entries.GroupBy(e => e.Origin).Where(g => query.Length == 0 || g.Key.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(g => SiteOrigin.Display(g.Key), StringComparer.OrdinalIgnoreCase)
            .Select(g => new PermissionSite(g.Key, SiteOrigin.Display(g.Key), [.. g.OrderBy(e => e.Kind).Select(e => new PermissionRow(_permissions, PermissionInfo.Of(e.Kind), g.Key, isPrivate: false))]))];
        EmptyText = Sites.Count > 0 ? "" : query.Length > 0 ? "Nothing found." : "No site has a decision of its own yet.";
    }
}
