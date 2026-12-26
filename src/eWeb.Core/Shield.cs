namespace eWeb.Core;

public enum ProtectionLevel { Disabled, Standard, Balanced, Strict, Custom }

/// <summary>What a page asked for. Filter rules are limited to some of these.</summary>
[Flags]
public enum ResourceKind
{
    None = 0,
    Document = 1,
    Frame = 2,
    Script = 4,
    Stylesheet = 8,
    Image = 16,
    Font = 32,
    Media = 64,
    Fetch = 128,
    WebSocket = 256,
    Ping = 512,
    Other = 1024,
    Popup = 2048,

    /// <summary>Everything a page loads into itself. Rules that name no kind apply to these.</summary>
    Subresources = Frame | Script | Stylesheet | Image | Font | Media | Fetch | WebSocket | Ping | Other,
    All = Subresources | Document | Popup,
}

public enum BlockCategory { Advertising, Tracking, Social, Annoyance, Malware, Custom }

/// <summary>How strictly the engine itself limits the storage of known trackers.</summary>
public enum TrackerStorageLevel { Off, Basic, Balanced, Strict }

/// <param name="Rule">The filter rule that matched, as written in its list.</param>
public sealed record BlockedRequest(Uri Address, ResourceKind Kind, BlockCategory Category, string Rule, string ListName);

/// <summary>What applies to one site.</summary>
public sealed record PageProtection(ProtectionLevel Level, bool BlocksRequests, bool HidesElements, bool RemovesTrackingParameters, bool RemovesReferrer, bool SendsOptOutSignal)
{
    public static PageProtection None { get; } = new(ProtectionLevel.Disabled, false, false, false, false, false);
}

/// <param name="Css">Style rules, one per line.</param>
/// <param name="Procedures">Rules that need more than CSS, each a list of steps.</param>
public sealed record HidingRules(string Css, IReadOnlyList<IReadOnlyList<HidingStep>> Procedures)
{
    public static HidingRules Empty { get; } = new("", []);
}

/// <param name="Kind">css, has-text, min-text-length, matches-css or upward.</param>
public sealed record HidingStep(string Kind, string Argument);

/// <summary>Protections the engine applies by itself.</summary>
public sealed record ShieldEngineOptions(TrackerStorageLevel TrackerStorage, bool UsesSmartScreen, LocalAddressPolicy LocalAddresses, bool AltersCanvas, bool HidesGraphicsCard, bool HidesHardware);

/// <summary>Which network addresses video call technology (WebRTC) may reveal to a page.</summary>
public enum LocalAddressPolicy { Default, PublicOnly, ProxyOnly }

/// <summary>The part of Shield the engine consults while pages load. Called on the UI thread, so every member answers from memory.</summary>
public interface IPageShield
{
    PageProtection GetProtection(Uri? page);

    /// <summary>Returns the rule that forbids a request, or null to let it through.</summary>
    /// <param name="page">The page shown in the tab. For <see cref="ResourceKind.Document"/> it is the page being opened.</param>
    /// <param name="source">The document that asked, when that is a frame of another site.</param>
    BlockedRequest? Check(Uri address, ResourceKind kind, Uri page, Uri? source = null);

    /// <summary>Removes parameters that only identify the visitor. Returns the same instance if there are none.</summary>
    Uri RemoveTrackingParameters(Uri address);

    /// <param name="names">Class names as ".name" and ids as "#name" that appeared on the page.</param>
    /// <param name="isFirst">True for the first question of a document, which also returns the rules that depend on no name.</param>
    HidingRules GetHidingRules(Uri page, string host, IReadOnlyCollection<string> names, bool isFirst);

    /// <summary>Adds a blocked request to the statistics. Must not be called for private pages.</summary>
    void Record(BlockedRequest request, Uri page);

    /// <summary>Reports the size of something that did load, the basis for estimating what blocking saved.</summary>
    void RecordLoaded(ResourceKind kind, long bytes);

    /// <summary>The part of a host that one owner registered, such as example.co.uk.</summary>
    string GetSite(string host);

    ShieldEngineOptions EngineOptions { get; }

    /// <summary>Rules, levels or exceptions changed. Raised on any thread.</summary>
    event EventHandler? Changed;
}

public sealed record FilterList(string Id, string Name, string Address, BlockCategory Category, string License = "", string Homepage = "")
{
    /// <summary>The language a regional list is for, or empty.</summary>
    public string Region { get; init; } = "";

    public bool IsCustom { get; init; }
}

public enum FilterListState { NotDownloaded, Ready, Failed }

/// <param name="Unsupported">Rules using syntax eWeb does not implement. They are skipped.</param>
public sealed record FilterListStatus(FilterList List, bool IsEnabled, FilterListState State, DateTimeOffset? UpdatedAt, int Rules, int Unsupported, string Error);

public sealed record SiteException(string Host, ProtectionLevel Level);

public sealed record BlockedEvent(DateTimeOffset Time, string Site, string Host, BlockCategory Category, ResourceKind Kind, string Rule);

public sealed record DailyCount(DateOnly Day, BlockCategory Category, long Requests, long EstimatedBytes);

public sealed record NamedCount(string Name, long Count);

public sealed record ShieldStatistics(IReadOnlyList<DailyCount> Days, IReadOnlyList<NamedCount> Sites, IReadOnlyList<NamedCount> Hosts)
{
    public long Requests => Days.Sum(d => d.Requests);
    public long EstimatedBytes => Days.Sum(d => d.EstimatedBytes);
    public long Total(params BlockCategory[] categories) => Days.Where(d => categories.Contains(d.Category)).Sum(d => d.Requests);
}

/// <summary>eWeb Shield as the interface manages it.</summary>
public interface IPrivacyShield : IPageShield
{
    IReadOnlyList<FilterListStatus> Lists { get; }
    IReadOnlyList<SiteException> Exceptions { get; }
    string CustomRules { get; }
    bool IsUpdating { get; }

    /// <summary>Loads what is stored, then fetches missing and outdated lists in the background.</summary>
    Task StartAsync();

    Task SetListEnabledAsync(string id, bool isEnabled);

    /// <returns>A message for the user, or null on success.</returns>
    Task<string?> AddListAsync(string name, string address);

    Task RemoveListAsync(string id);

    /// <returns>The lines that could not be understood.</returns>
    Task<IReadOnlyList<string>> SetCustomRulesAsync(string rules);

    /// <param name="level">Null returns the site to the general level.</param>
    Task SetExceptionAsync(string host, ProtectionLevel? level);

    Task UpdateListsAsync(bool onlyOutdated);
    Task<ShieldStatistics> GetStatisticsAsync(int days);
    Task<IReadOnlyList<BlockedEvent>> GetEventsAsync(int limit);
    Task ClearStatisticsAsync();

    /// <summary>Writes buffered statistics and stops background work.</summary>
    Task StopAsync();
}

/// <summary>Where Shield keeps the choices and statistics of one profile.</summary>
public interface IShieldStore
{
    Task<IReadOnlyDictionary<string, bool>> GetListChoicesAsync();
    Task SetListChoiceAsync(string id, bool isEnabled);
    Task<IReadOnlyList<FilterList>> GetCustomListsAsync();
    Task AddCustomListAsync(FilterList list);
    Task RemoveCustomListAsync(string id);
    Task<string> GetCustomRulesAsync();
    Task SetCustomRulesAsync(string rules);
    Task<IReadOnlyList<SiteException>> GetExceptionsAsync();
    Task SetExceptionAsync(string host, ProtectionLevel? level);
    Task AddEventsAsync(IReadOnlyList<(BlockedEvent Event, long EstimatedBytes)> events);
    Task<ShieldStatistics> GetStatisticsAsync(DateOnly from);
    Task<IReadOnlyList<BlockedEvent>> GetEventsAsync(int limit);
    Task ExpireAsync(int days);
    Task ClearStatisticsAsync();
}
