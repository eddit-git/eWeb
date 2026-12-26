using System.Globalization;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Privacy;

/// <summary>eWeb Shield for one profile: which rules apply where, and what they stopped.</summary>
public sealed class PrivacyShield : IPrivacyShield, IAsyncDisposable
{
    private const string CustomSource = "My rules";
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(1);

    private readonly IShieldStore _store;
    private readonly ISettingsService _settings;
    private readonly FilterLibrary _library;
    private readonly TimeProvider _time;
    private readonly ILogger<PrivacyShield> _logger;
    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();

    // Replaced as a whole, so the UI thread never waits for a rebuild.
    private volatile FilterEngine _engine = FilterEngine.Empty;
    private volatile TrackingParameters _parameters;
    private volatile IReadOnlyList<FilterListStatus> _lists = [];
    private volatile Dictionary<string, ProtectionLevel> _exceptions = [];
    private volatile Dictionary<string, bool> _choices = [];
    private volatile IReadOnlyList<FilterList> _customLists = [];
    private (Uri Page, FilterEngine Engine, PageExemption Value)? _lastExemptions;

    private List<(BlockedEvent Event, ResourceKind Kind)> _pending = [];
    private readonly Dictionary<ResourceKind, (long Count, long Bytes)> _loaded = [];
    private Task _flushing = Task.CompletedTask;
    private Task _updating = Task.CompletedTask;
    private ITimer? _flushTimer;
    private ITimer? _updateTimer;
    private volatile Dictionary<string, ListSummary> _summaries = [];
    private bool _stopped;

    public PrivacyShield(IShieldStore store, ISettingsService settings, FilterLibrary library, TimeProvider time, ILogger<PrivacyShield> logger)
    {
        (_store, _settings, _library, _time, _logger) = (store, settings, library, time, logger);
        _parameters = new(settings.Get(BrowserSettings.ExtraParameters));
        settings.Changed += OnSettingChanged;
    }

    /// <summary>Two-letter language whose regional list is on by default.</summary>
    public string Language { get; init; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    public IReadOnlyList<FilterListStatus> Lists => _lists;
    public IReadOnlyList<SiteException> Exceptions => [.. _exceptions.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => new SiteException(e.Key, e.Value))];
    public string CustomRules { get; private set; } = "";
    public bool IsUpdating { get; private set; }

    public ShieldEngineOptions EngineOptions => new(
        _settings.Get(BrowserSettings.ShieldLevel) switch
        {
            ProtectionLevel.Disabled => TrackerStorageLevel.Off,
            ProtectionLevel.Standard => TrackerStorageLevel.Basic,
            ProtectionLevel.Strict => TrackerStorageLevel.Strict,
            ProtectionLevel.Custom => _settings.Get(BrowserSettings.CustomTrackerStorage),
            _ => TrackerStorageLevel.Balanced,
        },
        _settings.Get(BrowserSettings.SmartScreen), _settings.Get(BrowserSettings.LocalAddresses),
        _settings.Get(BrowserSettings.AlterCanvas), _settings.Get(BrowserSettings.HideGraphicsCard), _settings.Get(BrowserSettings.HideHardware));

    public event EventHandler? Changed;

    // ---- While pages load ----

    public PageProtection GetProtection(Uri? page)
    {
        if (page is not { Scheme: "http" or "https" }) return PageProtection.None;
        var level = FindException(page.IdnHost.ToLowerInvariant()) ?? _settings.Get(BrowserSettings.ShieldLevel);
        return level switch
        {
            ProtectionLevel.Standard => new(level, true, true, true, false, false),
            ProtectionLevel.Balanced => new(level, true, true, true, false, true),
            ProtectionLevel.Strict => new(level, true, true, true, true, true),
            ProtectionLevel.Custom => new(level, _settings.Get(BrowserSettings.CustomBlocking), _settings.Get(BrowserSettings.CustomHiding),
                _settings.Get(BrowserSettings.CustomParameters), _settings.Get(BrowserSettings.CustomReferrer), _settings.Get(BrowserSettings.CustomOptOut)),
            _ => PageProtection.None,
        };
    }

    public BlockedRequest? Check(Uri address, ResourceKind kind, Uri page, Uri? source = null)
    {
        if (address.Scheme is not ("http" or "https" or "ws" or "wss") || !GetProtection(page).BlocksRequests) return null;
        var engine = _engine;
        if (GetExemptions(engine, page).HasFlag(PageExemption.Requests)) return null;
        return engine.Check(address, kind, (source is { Scheme: "http" or "https" } ? source : page).IdnHost.ToLowerInvariant());
    }

    public Uri RemoveTrackingParameters(Uri address) => _parameters.Remove(address);

    public string GetSite(string host) => _engine.GetSite(host.ToLowerInvariant());

    public HidingRules GetHidingRules(Uri page, string host, IReadOnlyCollection<string> names, bool isFirst)
    {
        if (!GetProtection(page).HidesElements) return HidingRules.Empty;
        var engine = _engine;
        return engine.GetHidingRules(host.ToLowerInvariant(), names, isFirst, GetExemptions(engine, page));
    }

    public void Record(BlockedRequest request, Uri page)
    {
        if (!_settings.Get(BrowserSettings.ShieldStatistics)) return;
        // Only host names are kept. Full addresses could contain what the user searched for or their account.
        var entry = new BlockedEvent(_time.GetUtcNow(), SiteName(page), request.Address.IdnHost, request.Category, request.Kind, request.Rule);
        lock (_gate) _pending.Add((entry, request.Kind));
    }

    public void RecordLoaded(ResourceKind kind, long bytes)
    {
        if (bytes <= 0) return;
        lock (_gate)
        {
            var (count, total) = _loaded.GetValueOrDefault(kind);
            _loaded[kind] = (count + 1, total + bytes);
        }
    }

    // ---- Management ----

    public async Task StartAsync()
    {
        _choices = new(await _store.GetListChoicesAsync().ConfigureAwait(false));
        _customLists = await _store.GetCustomListsAsync().ConfigureAwait(false);
        CustomRules = await _store.GetCustomRulesAsync();
        _exceptions = (await _store.GetExceptionsAsync()).ToDictionary(e => e.Host, e => e.Level);
        await _store.ExpireAsync(_settings.Get(BrowserSettings.ShieldDays));
        await RebuildAsync();
        _flushTimer = _time.CreateTimer(_ => _ = FlushSafelyAsync(), null, FlushInterval, FlushInterval);
        _updateTimer = _time.CreateTimer(_ => UpdateInBackground(), null, TimeSpan.Zero, UpdateInterval);
    }

    public async Task SetListEnabledAsync(string id, bool isEnabled)
    {
        var list = AllLists.First(l => l.Id == id);
        await _store.SetListChoiceAsync(id, isEnabled);
        _choices = new(_choices) { [id] = isEnabled };
        if (isEnabled && _library.IsOutdated(id)) await FetchAsync([list], onlyOutdated: true);
        await RebuildAsync();
    }

    public async Task<string?> AddListAsync(string name, string address)
    {
        address = address.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return "Enter an address that starts with https://.";
        if (AllLists.Any(l => l.Address.Equals(uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))) return "That list is already here.";
        var list = new FilterList(FilterLibrary.GetCustomId(uri.AbsoluteUri), string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim(), uri.AbsoluteUri, BlockCategory.Custom, Homepage: uri.AbsoluteUri) { IsCustom = true };

        await FetchAsync([list], onlyOutdated: false);
        if (await _library.ReadAsync(list.Id) is null)
        {
            var problem = _library.GetState(list.Id)?.Error ?? "The list could not be downloaded.";
            _library.Remove(list.Id);
            return problem;
        }
        await _store.AddCustomListAsync(list);
        _customLists = [.. _customLists, list];
        await RebuildAsync();
        return null;
    }

    public async Task RemoveListAsync(string id)
    {
        if (_customLists.All(l => l.Id != id)) return;
        _customLists = [.. _customLists.Where(l => l.Id != id)];
        await _store.RemoveCustomListAsync(id);
        _library.Remove(id);
        await RebuildAsync();
    }

    public async Task<IReadOnlyList<string>> SetCustomRulesAsync(string rules)
    {
        var lines = rules.ReplaceLineEndings("\n").TrimEnd();
        await _store.SetCustomRulesAsync(lines);
        CustomRules = lines;
        await RebuildAsync();
        return [.. lines.Split('\n').Where(line => RuleParser.Parse(line, 0, BlockCategory.Custom, out _, out _) == RuleParser.Outcome.Unsupported)];
    }

    public async Task SetExceptionAsync(string host, ProtectionLevel? level)
    {
        host = host.Trim().ToLowerInvariant();
        await _store.SetExceptionAsync(host, level);
        var changed = new Dictionary<string, ProtectionLevel>(_exceptions);
        if (level is { } value) changed[host] = value;
        else changed.Remove(host);
        _exceptions = changed;
        RaiseChanged();
    }

    public async Task UpdateListsAsync(bool onlyOutdated)
    {
        var lists = AllLists.Where(IsEnabled).Append(FilterCatalog.PublicSuffixes).Where(l => !onlyOutdated || _library.IsOutdated(l.Id)).ToList();
        if (lists.Count == 0) return;
        if (await FetchAsync(lists, onlyOutdated)) await RebuildAsync();
        else RefreshStatuses();
    }

    public async Task<ShieldStatistics> GetStatisticsAsync(int days)
    {
        await FlushAsync();
        return await _store.GetStatisticsAsync(DateOnly.FromDateTime(_time.GetLocalNow().Date).AddDays(1 - days));
    }

    public async Task<IReadOnlyList<BlockedEvent>> GetEventsAsync(int limit)
    {
        await FlushAsync();
        return await _store.GetEventsAsync(limit);
    }

    public async Task ClearStatisticsAsync()
    {
        lock (_gate) _pending = [];
        await _flushing;
        await _store.ClearStatisticsAsync();
    }

    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        _settings.Changed -= OnSettingChanged;
        await _stopping.CancelAsync();
        if (_updateTimer is not null) await _updateTimer.DisposeAsync();
        if (_flushTimer is not null) await _flushTimer.DisposeAsync();
        await _updating;
        await FlushSafelyAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stopping.Dispose();
        _changing.Dispose();
    }

    // ---- Lists ----

    private IEnumerable<FilterList> AllLists => FilterCatalog.All.Concat(_customLists);

    private bool IsEnabled(FilterList list) => _choices.TryGetValue(list.Id, out var isEnabled) ? isEnabled : list.IsCustom || FilterCatalog.IsOnByDefault(list, Language);

    private void UpdateInBackground()
    {
        if (!_settings.Get(BrowserSettings.UpdateFilters) || !_updating.IsCompleted || _stopping.IsCancellationRequested) return;
        _updating = RunAsync();

        async Task RunAsync()
        {
            try { await UpdateListsAsync(onlyOutdated: true).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogError(ex, "Filter lists could not be updated"); }
        }
    }

    /// <returns>True if at least one list changed.</returns>
    private async Task<bool> FetchAsync(IReadOnlyList<FilterList> lists, bool onlyOutdated)
    {
        IsUpdating = true;
        RaiseChanged();
        try
        {
            var changed = false;
            foreach (var list in lists) changed |= await _library.UpdateAsync(list, onlyOutdated, _stopping.Token).ConfigureAwait(false);
            return changed;
        }
        finally
        {
            IsUpdating = false;
            RaiseChanged();
        }
    }

    private async Task RebuildAsync()
    {
        await _changing.WaitAsync(_stopping.Token).ConfigureAwait(false);
        try
        {
            var enabled = AllLists.Where(IsEnabled).ToList();
            var customRules = CustomRules;
            await Task.Run(async () =>
            {
                var started = _time.GetTimestamp();
                List<ListSource> sources = [];
                List<FilterList> used = [];
                foreach (var list in enabled)
                {
                    if (await _library.ReadAsync(list.Id) is not { } text) continue;
                    sources.Add(new(list.Name, list.Category, text));
                    used.Add(list);
                }
                sources.Add(new(CustomSource, BlockCategory.Custom, customRules));
                var engine = new FilterEngine(sources, await LoadSuffixesAsync());
                _summaries = used.Select((list, i) => (list.Id, Summary: engine.Summaries[i])).ToDictionary(s => s.Id, s => s.Summary);
                _engine = engine;
                _logger.LogInformation("Shield is using {Rules} rules from {Lists} lists, prepared in {Elapsed} ms",
                    engine.Summaries.Sum(s => s.Rules), used.Count, (int)_time.GetElapsedTime(started).TotalMilliseconds);
            }, _stopping.Token).ConfigureAwait(false);
        }
        finally { _changing.Release(); }
        RefreshStatuses();
    }

    private void RefreshStatuses()
    {
        var summaries = _summaries;
        _lists = [.. AllLists.Select(list =>
        {
            var state = _library.GetState(list.Id);
            var summary = summaries.GetValueOrDefault(list.Id);
            return new FilterListStatus(list, IsEnabled(list),
                state?.Error is { Length: > 0 } ? FilterListState.Failed : state?.UpdatedAt is null ? FilterListState.NotDownloaded : FilterListState.Ready,
                state?.UpdatedAt, summary?.Rules ?? 0, summary?.Unsupported ?? 0, state?.Error ?? "");
        })];
        RaiseChanged();
    }

    private async Task<PublicSuffixes> LoadSuffixesAsync()
    {
        if (await _library.ReadAsync(FilterCatalog.PublicSuffixes.Id) is not { } text) return PublicSuffixes.BuiltIn;
        try { return PublicSuffixes.Parse(text); }
        catch (FormatException ex)
        {
            _logger.LogWarning(ex, "The public suffix list is damaged");
            return PublicSuffixes.BuiltIn;
        }
    }

    // ---- Sites ----

    internal static string SiteName(Uri page) => page.IdnHost.ToLowerInvariant() is var host && host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : page.IdnHost.ToLowerInvariant();

    /// <summary>An exception covers the host it names and everything below it. The closest one wins.</summary>
    private ProtectionLevel? FindException(string host)
    {
        var exceptions = _exceptions;
        if (exceptions.Count == 0) return null;
        for (var rest = host; ; )
        {
            if (exceptions.TryGetValue(rest, out var level)) return level;
            var dot = rest.IndexOf('.');
            if (dot < 0) return null;
            rest = rest[(dot + 1)..];
        }
    }

    private PageExemption GetExemptions(FilterEngine engine, Uri page)
    {
        // Every request of a page asks the same question.
        if (_lastExemptions is { } last && last.Engine == engine && last.Page == page) return last.Value;
        var value = engine.GetExemptions(page);
        _lastExemptions = (page, engine, value);
        return value;
    }

    // ---- Statistics ----

    private async Task FlushSafelyAsync()
    {
        try { await FlushAsync().ConfigureAwait(false); }
        catch (Exception ex) { _logger.LogError(ex, "Shield statistics could not be saved"); }
    }

    private Task FlushAsync()
    {
        lock (_gate)
        {
            if (_pending.Count == 0) return _flushing;
            var events = _pending.ConvertAll(p => (p.Event, EstimateBytes(p.Kind)));
            _pending = [];
            return _flushing = WriteAfterAsync(_flushing, events);
        }

        async Task WriteAfterAsync(Task earlier, List<(BlockedEvent, long)> events)
        {
            try { await earlier.ConfigureAwait(false); }
            // Reported where it was started.
            catch (Exception) { }
            await _store.AddEventsAsync(events).ConfigureAwait(false);
        }
    }

    /// <summary>The average size of what did load of the same kind. Zero until something has been measured.</summary>
    private long EstimateBytes(ResourceKind kind) => _loaded.GetValueOrDefault(kind) is { Count: > 0 } measured ? measured.Bytes / measured.Count : 0;

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.ExtraParameters) _parameters = new(_settings.Get(BrowserSettings.ExtraParameters));
        else if (setting == BrowserSettings.UpdateFilters) UpdateInBackground();
        if (setting.Key.StartsWith("shield.", StringComparison.Ordinal) || setting.Key.StartsWith("fingerprint.", StringComparison.Ordinal) || setting == BrowserSettings.SmartScreen) RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
