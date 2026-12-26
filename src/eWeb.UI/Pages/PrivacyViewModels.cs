using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.Security;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>Words for the values Shield works with.</summary>
internal static class ShieldText
{
    public static string Of(ProtectionLevel level) => level.ToString();

    public static string Of(BlockCategory category) => category switch
    {
        BlockCategory.Advertising => "Ad", BlockCategory.Tracking => "Tracker", BlockCategory.Social => "Social",
        BlockCategory.Annoyance => "Annoyance", BlockCategory.Malware => "Malicious", _ => "Own rule",
    };

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B", < 1024 * 1024 => $"{bytes / 1024.0:0} KB", < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.0} MB", _ => $"{bytes / 1073741824.0:0.00} GB",
    };

    public static string Ago(DateTimeOffset moment)
    {
        var age = DateTimeOffset.UtcNow - moment;
        return age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
    }
}

/// <param name="Share">Height or length of the bar, from 0 to 1.</param>
public sealed record ChartBar(string Label, string Axis, string Value, double Share);

public sealed record EventRow(string Time, string Category, string Host, string Site, string Rule);

/// <summary>eweb://privacy: what Shield did, from recorded events only.</summary>
public sealed partial class PrivacyViewModel : ObservableObject
{
    private readonly TabViewModel _tab;
    private readonly IPrivacyShield _shield;

    public PrivacyViewModel(TabViewModel tab)
    {
        _tab = tab;
        _shield = tab.Context.Shield;
        Days = Periods[1];
    }

    public static IReadOnlyList<SettingChoice> Periods { get; } = [new(1, "Today"), new(7, "Last 7 days"), new(30, "Last 30 days")];

    [ObservableProperty] public partial SettingChoice Days { get; set; }
    [ObservableProperty] public partial string Requests { get; private set; } = "0";
    [ObservableProperty] public partial string Ads { get; private set; } = "0";
    [ObservableProperty] public partial string Trackers { get; private set; } = "0";
    [ObservableProperty] public partial string Others { get; private set; } = "0";
    [ObservableProperty] public partial string Saved { get; private set; } = "0 B";
    [ObservableProperty] public partial IReadOnlyList<ChartBar> Timeline { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ChartBar> Sites { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ChartBar> Hosts { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<EventRow> Events { get; private set; } = [];
    [ObservableProperty] public partial bool HasData { get; private set; }

    public bool ShowTimeline => Timeline.Count > 1;
    public string Level => ShieldText.Of(_tab.Context.Settings.Get(BrowserSettings.ShieldLevel));

    public string ListStatus
    {
        get
        {
            var used = _shield.Lists.Where(l => l.IsEnabled).ToList();
            var ready = used.Where(l => l.UpdatedAt is not null).ToList();
            return ready.Count == 0 ? "No filter list has been downloaded yet"
                : $"{ready.Sum(l => l.Rules):N0} rules from {ready.Count} of {used.Count} lists, the oldest updated {ShieldText.Ago(ready.Min(l => l.UpdatedAt!.Value))}";
        }
    }

    [RelayCommand]
    public async Task Refresh()
    {
        var days = (int)Days.Value;
        var statistics = await _shield.GetStatisticsAsync(days);
        var events = await _shield.GetEventsAsync(100);
        if (days != (int)Days.Value) return;

        Requests = statistics.Requests.ToString("N0", CultureInfo.CurrentCulture);
        Ads = statistics.Total(BlockCategory.Advertising).ToString("N0", CultureInfo.CurrentCulture);
        Trackers = statistics.Total(BlockCategory.Tracking).ToString("N0", CultureInfo.CurrentCulture);
        Others = statistics.Total(BlockCategory.Social, BlockCategory.Annoyance, BlockCategory.Malware, BlockCategory.Custom).ToString("N0", CultureInfo.CurrentCulture);
        Saved = ShieldText.Size(statistics.EstimatedBytes);
        HasData = statistics.Requests > 0 || events.Count > 0;

        var today = DateOnly.FromDateTime(DateTime.Today);
        var byDay = statistics.Days.GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.Sum(d => d.Requests));
        Timeline = [.. ToBars(Enumerable.Range(0, days).Select(i => today.AddDays(i - days + 1)).Select(day =>
            (day.ToString("dddd, d MMMM", CultureInfo.InvariantCulture), days <= 7 ? day.ToString("ddd", CultureInfo.InvariantCulture) : (today.DayNumber - day.DayNumber) % 5 == 0 ? day.ToString("d MMM", CultureInfo.InvariantCulture) : "", byDay.GetValueOrDefault(day))))];
        Sites = [.. ToBars(statistics.Sites.Select(s => (s.Name, "", s.Count)))];
        Hosts = [.. ToBars(statistics.Hosts.Select(h => (h.Name, "", h.Count)))];
        Events = [.. events.Select(e => new EventRow(e.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), ShieldText.Of(e.Category), e.Host, e.Site, e.Rule))];
        OnPropertyChanged(nameof(ShowTimeline));
        OnPropertyChanged(nameof(ListStatus));
    }

    [RelayCommand] private void OpenShield() => _tab.Owner?.OpenInternal("shield");
    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.ShieldLevel);

    [RelayCommand]
    private async Task Clear()
    {
        if (_tab.Owner?.Shell.Dialogs.Confirm("Delete Shield statistics?", "All counts and events of this profile will be deleted. Protection itself does not change.", "Delete", isDangerous: true) != true) return;
        await _shield.ClearStatisticsAsync();
        await Refresh();
    }

    partial void OnDaysChanged(SettingChoice value) => _ = Refresh();

    private static IEnumerable<ChartBar> ToBars(IEnumerable<(string Label, string Axis, long Count)> values)
    {
        var all = values.ToList();
        var highest = Math.Max(1, all.Select(v => v.Count).DefaultIfEmpty().Max());
        return all.Select(v => new ChartBar(v.Label, v.Axis, v.Count.ToString("N0", CultureInfo.CurrentCulture), (double)v.Count / highest));
    }
}

/// <summary>One filter list on eweb://shield.</summary>
public sealed partial class FilterListRow(FilterListStatus status, IPrivacyShield shield) : ObservableObject
{
    public FilterList List => status.List;
    public bool IsFailed => status.State == FilterListState.Failed;

    public string Summary
    {
        get
        {
            var state = status switch
            {
                { State: FilterListState.Failed, UpdatedAt: null } => status.Error,
                { State: FilterListState.Failed } => $"{status.Error} Using the version from {ShieldText.Ago(status.UpdatedAt!.Value)}",
                { IsEnabled: false } => "Off",
                { UpdatedAt: null } => "Not downloaded yet",
                _ => $"{status.Rules:N0} rules, updated {ShieldText.Ago(status.UpdatedAt!.Value)}",
            };
            var skipped = status is { IsEnabled: true, Unsupported: > 0 } ? $", {status.Unsupported:N0} skipped as not supported" : "";
            return $"{state}{skipped}{(List.License.Length > 0 ? $". License: {List.License}" : "")}";
        }
    }

    public bool IsEnabled
    {
        get => status.IsEnabled;
        set { if (value != status.IsEnabled) _ = shield.SetListEnabledAsync(List.Id, value); }
    }
}

public sealed record FilterListGroup(string Name, IReadOnlyList<FilterListRow> Lists);

/// <summary>eweb://shield: lists, own rules, sites with their own level, and a way to see why something is blocked.</summary>
public sealed partial class ShieldViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly IPrivacyShield _shield;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public ShieldViewModel(TabViewModel tab)
    {
        _tab = tab;
        _shield = tab.Context.Shield;
        _shield.Changed += OnShieldChanged;
        Rules = _shield.CustomRules;
        Refresh();
    }

    public static IReadOnlyList<SettingChoice> Levels { get; } = [.. Enum.GetValues<ProtectionLevel>().Select(l => new SettingChoice(l, ShieldText.Of(l)))];
    public static IReadOnlyList<SettingChoice> Kinds { get; } =
    [
        new(ResourceKind.Script, "Script"), new(ResourceKind.Image, "Image"), new(ResourceKind.Stylesheet, "Style sheet"), new(ResourceKind.Frame, "Frame"), new(ResourceKind.Fetch, "Background request"),
        new(ResourceKind.Media, "Video or audio"), new(ResourceKind.Font, "Font"), new(ResourceKind.Ping, "Ping"), new(ResourceKind.Popup, "Popup"), new(ResourceKind.Document, "The page itself"),
    ];

    [ObservableProperty] public partial IReadOnlyList<FilterListGroup> Groups { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SiteException> Sites { get; private set; } = [];
    [ObservableProperty] public partial bool IsUpdating { get; private set; }
    [ObservableProperty] public partial string ListName { get; set; } = "";
    [ObservableProperty] public partial string ListAddress { get; set; } = "";
    [ObservableProperty] public partial string ListError { get; private set; } = "";
    [ObservableProperty] public partial string Rules { get; set; }
    [ObservableProperty] public partial string RulesResult { get; private set; } = "";
    [ObservableProperty] public partial string Site { get; set; } = "";
    [ObservableProperty] public partial ProtectionLevel SiteLevel { get; set; } = ProtectionLevel.Disabled;
    [ObservableProperty] public partial string SiteError { get; private set; } = "";
    [ObservableProperty] public partial string TestAddress { get; set; } = "";
    [ObservableProperty] public partial string TestPage { get; set; } = "";
    [ObservableProperty] public partial ResourceKind TestKind { get; set; } = ResourceKind.Script;
    [ObservableProperty] public partial string TestResult { get; private set; } = "";

    public void Dispose() => _shield.Changed -= OnShieldChanged;

    [RelayCommand] private void OpenDashboard() => _tab.Owner?.OpenInternal("privacy");
    [RelayCommand] private Task Update() => _shield.UpdateListsAsync(onlyOutdated: false);
    [RelayCommand] private void OpenHomepage(FilterListRow row) => _tab.Owner?.NewTab(new Uri(row.List.Homepage));
    [RelayCommand] private Task RemoveList(FilterListRow row) => _shield.RemoveListAsync(row.List.Id);
    [RelayCommand] private Task RemoveSite(SiteException site) => _shield.SetExceptionAsync(site.Host, null);

    [RelayCommand]
    private async Task AddList()
    {
        ListError = await _shield.AddListAsync(ListName, ListAddress) ?? "";
        if (ListError.Length == 0) ListName = ListAddress = "";
    }

    [RelayCommand]
    private async Task SaveRules()
    {
        var problems = await _shield.SetCustomRulesAsync(Rules);
        RulesResult = problems.Count == 0 ? "Saved. Reload open pages to apply the change."
            : $"Saved, but {problems.Count} {(problems.Count == 1 ? "line has" : "lines have")} no effect because eWeb does not support the syntax: {string.Join("   ", problems.Take(5))}";
    }

    [RelayCommand]
    private async Task AddSite()
    {
        var address = AddressParser.Parse(Site.Trim());
        SiteError = address is { Scheme: "http" or "https" } ? "" : "Enter a site such as example.com.";
        if (SiteError.Length > 0) return;
        await _shield.SetExceptionAsync(ShieldMenuViewModel.SiteOf(address!), SiteLevel);
        Site = "";
    }

    [RelayCommand]
    private void Test()
    {
        if (AddressParser.Parse(TestAddress.Trim()) is not { } address) { TestResult = "Enter the address of the request."; return; }
        var page = TestPage.Trim().Length == 0 ? address : AddressParser.Parse(TestPage.Trim());
        if (page is null) { TestResult = "The address of the page is not valid."; return; }
        var clean = _shield.RemoveTrackingParameters(address);
        TestResult = (_shield.Check(address, TestKind, page) is { } match ? $"Blocked by {match.Rule} in {match.ListName}."
                : _shield.GetProtection(page).BlocksRequests ? "Allowed: no rule blocks it, or an exception permits it." : $"Allowed: blocking is off for {page.Host}.")
            + (ReferenceEquals(clean, address) ? "" : $"\nOpened as a page, it would become {clean.AbsoluteUri}");
    }

    private void OnShieldChanged(object? sender, EventArgs e)
    {
        if (_ui is null) Refresh();
        else _ui.Post(_ => Refresh(), null);
    }

    private void Refresh()
    {
        Groups = [.. _shield.Lists.GroupBy(l => l.List.IsCustom ? "Added by you" : l.List.Region.Length > 0 ? "Languages" : l.List.Category switch
            {
                BlockCategory.Advertising => "Advertisements", BlockCategory.Tracking => "Trackers", BlockCategory.Malware => "Malicious sites",
                BlockCategory.Social => "Social media buttons", _ => "Annoyances",
            }).Select(g => new FilterListGroup(g.Key, [.. g.Select(l => new FilterListRow(l, _shield))]))];
        Sites = _shield.Exceptions;
        IsUpdating = _shield.IsUpdating;
    }
}

public sealed record BlockedHost(string Host, string Category, int Count);

/// <summary>The Shield menu in the toolbar, about the page in the active tab.</summary>
public sealed partial class ShieldMenuViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private Uri? _page;

    [ObservableProperty] public partial string Site { get; private set; } = "";
    [ObservableProperty] public partial bool IsWebPage { get; private set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SettingChoice> Levels { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<BlockedHost> Hosts { get; private set; } = [];

    /// <summary>"Default" or a <see cref="ProtectionLevel"/>.</summary>
    public object? Level
    {
        get;
        set
        {
            if (value is null || Equals(field, value)) return;
            SetProperty(ref field, value);
            if (_page is not null) _ = ApplyAsync(value as ProtectionLevel?);
        }
    }

    /// <summary>Whether the site may open tabs that nobody asked for.</summary>
    public bool AllowsPopups
    {
        get => SiteOrigin.Of(_page) is { } origin && window.Context.Permissions.Check(SitePermission.Popups, origin, window.IsPrivate) == PermissionDecision.Allow;
        set
        {
            if (value == AllowsPopups || SiteOrigin.Of(_page) is not { } origin) return;
            _ = window.Context.Permissions.SetAsync(SitePermission.Popups, origin, value ? PermissionDecision.Allow : PermissionDecision.Block, isTemporary: false, window.IsPrivate);
        }
    }

    public static string SiteOf(Uri page) => page.IdnHost.StartsWith("www.", StringComparison.Ordinal) ? page.IdnHost[4..] : page.IdnHost;

    /// <summary>Reads the state of the active tab.</summary>
    public void Refresh()
    {
        _page = null;
        var tab = window.ActiveTab;
        IsWebPage = tab.Address.Scheme is "http" or "https";
        if (!IsWebPage)
        {
            (Site, Summary, Hosts) = (tab.Title, "Shield works on websites. This page is part of eWeb.", []);
            return;
        }
        var shield = window.Context.Shield;
        var host = SiteOf(tab.Address);
        Site = HostInspector.Inspect(new Uri($"https://{host}")).DisplayHost;
        var general = window.Context.Settings.Get(BrowserSettings.ShieldLevel);
        Levels = [new("Default", $"Same as elsewhere ({ShieldText.Of(general)})"), .. ShieldViewModel.Levels];
        Level = shield.Exceptions.FirstOrDefault(e => e.Host == host)?.Level is { } own ? own : "Default";
        _page = tab.Address;
        OnPropertyChanged(nameof(AllowsPopups));

        var count = tab.BlockedCount;
        var blocked = tab.View?.Blocked ?? [];
        var popups = blocked.Count(b => b.Kind == ResourceKind.Popup);
        Hosts = [.. blocked.GroupBy(b => (b.Address.IdnHost, IsPopup: b.Kind == ResourceKind.Popup)).OrderByDescending(g => g.Key.IsPopup).ThenByDescending(g => g.Count())
            .Select(g => new BlockedHost(g.Key.IdnHost, g.Key.IsPopup ? "Popup" : ShieldText.Of(g.First().Category), g.Count()))];
        Summary = !shield.GetProtection(tab.Address).BlocksRequests ? "Blocking is off for this site."
            : shield.Lists.All(l => !l.IsEnabled || l.UpdatedAt is null) ? "No filter list has been downloaded yet, so only your own rules apply."
            : count switch { 0 => "Nothing was blocked on this page.", 1 => "1 request was blocked on this page.", _ => $"{count:N0} requests were blocked on this page." }
            + popups switch { 0 => "", _ => $" Popups: {popups:N0}." };
    }

    [RelayCommand] private void OpenDashboard() => window.OpenInternal("privacy");
    [RelayCommand] private void OpenShield() => window.OpenInternal("shield");

    private async Task ApplyAsync(ProtectionLevel? level)
    {
        var tab = window.ActiveTab;
        await window.Context.Shield.SetExceptionAsync(SiteOf(_page!), level);
        tab.Reload(ignoreCache: false);
        Refresh();
    }
}
