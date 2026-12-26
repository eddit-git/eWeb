using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record VisitRow(HistoryVisit Visit, ImageSource? Picture)
{
    public string Title => Visit.Title.Length > 0 ? Visit.Title : Visit.Address;
    public string Host => Visit.Host;
    public string Address => Visit.Address;
    public string Time => Visit.Time.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
    public string Count => Visit.VisitCount > 1 ? $"{Visit.VisitCount:N0} visits" : "";
}

public sealed record VisitDay(string Title, IReadOnlyList<VisitRow> Rows);

public sealed record SiteRow(VisitedSite Site, ImageSource? Picture)
{
    public string Host => Site.Host;
    public string Detail => $"{Site.VisitCount:N0} {(Site.VisitCount == 1 ? "visit" : "visits")} to {Site.PageCount:N0} {(Site.PageCount == 1 ? "page" : "pages")}, last on {Site.LastVisit.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
}

public sealed record SessionRow(SavedSession Session)
{
    private int TabCount => Session.State.Windows.Sum(w => w.Tabs.Count);
    private string SavedAt => Session.SavedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public bool IsNamed => Session.Kind == SessionKind.Named;
    public string Title => IsNamed ? Session.Name : $"Automatic, {SavedAt}";
    public string Detail => $"{TabCount:N0} {(TabCount == 1 ? "tab" : "tabs")} in {Session.State.Windows.Count:N0} {(Session.State.Windows.Count == 1 ? "window" : "windows")}" + (IsNamed ? $", saved {SavedAt}" : "");
    public string Glyph => IsNamed ? "\uE74E" : "\uE81C";
    public IReadOnlyList<TabState> Tabs => [.. Session.State.Windows.SelectMany(w => w.Tabs)];
}

public sealed record ClosedRow(ClosedItem Item)
{
    public string Title => Item.Window is { } window ? $"Window with {window.Tabs.Count} tabs" : Item.Tab.Title;
    public string Detail => Item.Window is null ? Item.Tab.Address : string.Join(", ", Item.Window.Tabs.Take(4).Select(t => t.Title));
    public string Glyph => Item.Window is null ? "\uE8A5" : "\uE78B";
}

public sealed record HistorySection(string Name, string Glyph);

/// <summary>eweb://history: visited pages and sites, saved sessions, and what was closed in this run.</summary>
public sealed partial class HistoryViewModel : ObservableObject, IDisposable
{
    public const string Pages = "Pages", Sites = "Sites", Sessions = "Sessions", Closed = "Recently closed";
    private const string Any = "Any time", Today = "Today", Yesterday = "Yesterday", Week = "Last 7 days", Month = "Last 30 days", Custom = "Chosen days";
    private const int PageSize = 200;
    private const int MaxSessionBytes = 20_000_000;

    private readonly TabViewModel _tab;
    private readonly IHistoryService _history;
    private readonly List<HistoryVisit> _visits = [];
    private int _request;

    public HistoryViewModel(TabViewModel tab)
    {
        _tab = tab;
        _history = tab.Context.History;
        Section = Sections[0];
        _history.Changed += OnHistoryChanged;
        Refresh();
    }

    public IReadOnlyList<HistorySection> Sections { get; } = [new(Pages, "\uE81C"), new(Sites, "\uE774"), new(Sessions, "\uE78B"), new(Closed, "\uE7A7")];
    public IReadOnlyList<string> Periods { get; } = [Any, Today, Yesterday, Week, Month, Custom];
    public IReadOnlyList<SettingChoice> SiteOrders { get; } = [new(true, "Most visited"), new(false, "Most recent")];

    [ObservableProperty] public partial HistorySection? Section { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Period { get; set; } = Any;
    [ObservableProperty] public partial string From { get; set; } = "";
    [ObservableProperty] public partial string To { get; set; } = "";
    [ObservableProperty] public partial string Host { get; private set; } = "";
    [ObservableProperty] public partial bool ByVisits { get; set; } = true;

    [ObservableProperty] public partial IReadOnlyList<VisitDay> Days { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SiteRow> SiteRows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SessionRow> SessionRows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ClosedRow> ClosedRows { get; private set; } = [];
    [ObservableProperty] public partial bool HasMore { get; private set; }
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";

    public bool IsPages => Section?.Name == Pages;
    public bool IsSites => Section?.Name == Sites;
    public bool IsSessions => Section?.Name == Sessions;
    public bool IsClosed => Section?.Name == Closed;
    public bool IsSearchable => IsPages || IsSites;
    public bool IsCustom => IsPages && Period == Custom;
    public bool IsPaused => !_tab.Context.Settings.Get(BrowserSettings.RecordHistory);

    /// <summary>The lists as last asked for, so tests can wait for them.</summary>
    internal Task Loaded { get; private set; } = Task.CompletedTask;

    private IDialogs Dialogs => _tab.Owner!.Shell.Dialogs;

    public void Dispose()
    {
        _request++;
        _history.Changed -= OnHistoryChanged;
    }

    public void Show(string section) => Section = Sections.First(s => s.Name == section);

    // ---- Pages ----

    [RelayCommand] private void Open(VisitRow row) => _tab.Open(new Uri(row.Address));
    public void OpenInNewTab(Uri address) => _tab.Owner?.NewTab(address, activate: false);
    [RelayCommand] private Task Delete(VisitRow row) => _history.DeleteVisitsAsync([row.Visit.Id]);
    [RelayCommand] private void ShowMore() => Loaded = LoadPagesAsync(++_request, isMore: true);
    [RelayCommand] private void ClearHost() => ShowOnly("");

    [RelayCommand]
    private void ShowOnly(string host)
    {
        Host = host;
        if (IsPages) Refresh();
        else Show(Pages);
    }

    [RelayCommand]
    private async Task DeleteSite(string host)
    {
        if (!Dialogs.Confirm($"Forget every visit to {host}?", "Bookmarks and cookies of this site stay.", "Forget", isDangerous: true)) return;
        if (Host == host) Host = "";
        await _history.DeleteHostAsync(host);
    }

    [RelayCommand]
    private async Task DeleteShown()
    {
        if (CreateQuery() is not { } query) return;
        var what = new[] { query.Text.Length > 0 ? $"containing \"{query.Text}\"" : "", Host.Length > 0 ? $"to {Host}" : "", Period == Any ? "" : Period == Custom ? $"from {From} to {To}" : $"({Period.ToLowerInvariant()})" };
        var isAll = what.All(w => w.Length == 0);
        if (!Dialogs.Confirm(isAll ? "Delete the whole history?" : "Delete these visits?", isAll ? "Every visited page of this profile is forgotten." : $"All visits {string.Join(" ", what.Where(w => w.Length > 0))} are forgotten, also those that are not on screen.", "Delete", isDangerous: true)) return;
        Host = "";
        await _history.DeleteMatchingAsync(query);
    }

    [RelayCommand] private void ClearData() => _tab.Owner?.OpenInternal("cleardata");

    [RelayCommand]
    private void OpenSettings()
    {
        _tab.Owner?.OpenInternal("settings");
        (_tab.Owner?.ActiveTab.Element as SettingsViewModel)?.Select(BrowserSettings.History);
    }

    // ---- Sessions ----

    [RelayCommand]
    private async Task SaveSession()
    {
        var state = _tab.Context.Profile.IsTemporary ? null : _tab.Owner!.Shell.CaptureSession(_tab.Context);
        if (state is not { Windows.Count: > 0 }) { Message = "There are no tabs that can be saved."; return; }
        if (Dialogs.Ask("Save the open windows", "Enter a name for this session.", "", "Save", text => text.Trim().Length == 0 ? "Enter a name." : null) is not { } name) return;
        await _tab.Context.Sessions.SaveNamedAsync(name.Trim(), state);
        Refresh();
    }

    [RelayCommand]
    private void RestoreSession(SessionRow row)
    {
        foreach (var window in row.Session.State.Windows)
            _tab.Owner!.Shell.OpenWindow(_tab.Context, isPrivate: false, window with { Tabs = [.. window.Tabs.Select(t => t with { Id = Guid.NewGuid() })] });
    }

    [RelayCommand]
    private async Task DeleteSession(SessionRow row)
    {
        if (row.IsNamed && !Dialogs.Confirm($"Delete the session {row.Title}?", "This cannot be undone.", "Delete", isDangerous: true)) return;
        await _tab.Context.Sessions.DeleteAsync(row.Session.Id);
        Refresh();
    }

    [RelayCommand]
    private async Task ExportSession(SessionRow row)
    {
        var name = string.Concat((row.IsNamed ? row.Session.Name : $"session {row.Session.SavedAt:yyyy-MM-dd}").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (Dialogs.SaveFile("Export the session", name + ".eweb-session.json", "eWeb sessions|*.json") is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, SessionFile.Write(row.IsNamed ? row.Session.Name : "", row.Session.State));
            Message = "The session was exported. Anyone who can open the file can see its addresses.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "The file could not be written."; }
    }

    [RelayCommand]
    private async Task ImportSession()
    {
        if (Dialogs.OpenFile("Import a session", "eWeb sessions|*.json") is not { } path) return;
        try
        {
            if (new FileInfo(path).Length > MaxSessionBytes || SessionFile.Read(await File.ReadAllTextAsync(path)) is not var (name, state)) { Message = "This file is not an eWeb session."; return; }
            await _tab.Context.Sessions.SaveNamedAsync(name.Trim().Length > 0 ? name.Trim() : Path.GetFileNameWithoutExtension(path), state);
            Message = "The session was imported.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "The file could not be read."; return; }
        Refresh();
    }

    // ---- Recently closed ----

    [RelayCommand]
    private void Reopen(ClosedRow row)
    {
        _tab.Owner?.ReopenClosed(row.Item);
        Refresh();
    }

    // ---- Showing ----

    partial void OnSectionChanged(HistorySection? value)
    {
        Message = "";
        foreach (var name in new[] { nameof(IsPages), nameof(IsSites), nameof(IsSessions), nameof(IsClosed), nameof(IsSearchable), nameof(IsCustom) }) OnPropertyChanged(name);
        if (Query.Length > 0) Query = "";
        else Refresh();
    }

    partial void OnQueryChanged(string value) => Refresh();
    partial void OnByVisitsChanged(bool value) => Refresh();
    partial void OnPeriodChanged(string value) { OnPropertyChanged(nameof(IsCustom)); Refresh(); }
    partial void OnFromChanged(string value) => Refresh();
    partial void OnToChanged(string value) => Refresh();

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (IsSearchable) Refresh();
    }

    private void Refresh() => Loaded = Section?.Name switch
    {
        Pages => LoadPagesAsync(++_request, isMore: false),
        Sites => LoadSitesAsync(++_request),
        Sessions => LoadSessionsAsync(++_request),
        _ => ShowClosedAsync(),
    };

    private async Task LoadPagesAsync(int request, bool isMore)
    {
        if (CreateQuery() is not { } query)
        {
            (Days, HasMore, EmptyText) = ([], false, "Enter days such as 2026-01-31.");
            return;
        }
        // A list that grew by a visit or two stays as long as it was.
        var wanted = isMore ? _visits.Count + PageSize : Math.Max(PageSize, _visits.Count);
        var visits = await _history.GetVisitsAsync(query with { Limit = wanted + 1 });
        if (request != _request) return;
        _visits.Clear();
        _visits.AddRange(visits.Take(wanted));
        HasMore = visits.Count > wanted;
        Days = [.. _visits.GroupBy(v => DateOnly.FromDateTime(v.Time.LocalDateTime)).Select(g => new VisitDay(DownloadsViewModel.FormatDay(g.Key), [.. g.Select(v => new VisitRow(v, Pictures.OfSite(_tab.Context, v.Host)))]))];
        EmptyText = _visits.Count > 0 ? "" : query == new HistoryQuery() ? "No visited pages." : "No visit matches.";
    }

    private async Task LoadSitesAsync(int request)
    {
        var sites = await _history.GetSitesAsync(Query.Trim(), ByVisits, PageSize);
        if (request != _request) return;
        SiteRows = [.. sites.Select(s => new SiteRow(s, Pictures.OfSite(_tab.Context, s.Host)))];
        EmptyText = sites.Count > 0 ? "" : Query.Length > 0 ? "No site matches." : "No visited sites.";
    }

    private async Task LoadSessionsAsync(int request)
    {
        var sessions = await _tab.Context.Sessions.GetSavedAsync();
        if (request != _request) return;
        SessionRows = [.. sessions.OrderByDescending(s => s.Kind == SessionKind.Named).ThenByDescending(s => s.SavedAt).Select(s => new SessionRow(s))];
        EmptyText = sessions.Count > 0 ? "" : "No sessions yet. eWeb keeps the windows of earlier runs here by itself.";
    }

    private Task ShowClosedAsync()
    {
        _request++;
        ClosedRows = _tab.IsPrivate ? [] : [.. _tab.Context.RecentlyClosed.Items.Reverse().Select(i => new ClosedRow(i))];
        EmptyText = ClosedRows.Count > 0 ? "" : "Nothing was closed since eWeb started.";
        return Task.CompletedTask;
    }

    /// <returns>Null while the chosen days make no sense.</returns>
    private HistoryQuery? CreateQuery()
    {
        var today = DateTime.Now.Date;
        (DateTime? from, DateTime? to) = Period switch
        {
            Today => (today, null), Yesterday => (today.AddDays(-1), today), Week => (today.AddDays(-6), null), Month => (today.AddDays(-29), null),
            _ => ((DateTime?)null, (DateTime?)null),
        };
        if (Period == Custom)
        {
            if (!TryRead(From, out from) || !TryRead(To, out to) || (from is null && to is null) || from > to) return null;
            // The last day belongs to it.
            to = to?.AddDays(1);
        }
        return new HistoryQuery(Query.Trim(), Host.Length > 0 ? Host : null, ToTime(from), ToTime(to));

        static DateTimeOffset? ToTime(DateTime? day) => day is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local)) : null;

        static bool TryRead(string text, out DateTime? day)
        {
            day = null;
            if (text.Trim().Length == 0) return true;
            if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) return false;
            day = value;
            return true;
        }
    }
}

/// <summary>eweb://cleardata: deletes what was chosen, for a chosen time.</summary>
public sealed partial class ClearDataViewModel(TabViewModel tab) : ObservableObject
{
    public IReadOnlyList<SettingChoice> Periods { get; } = [new(1, "The last hour"), new(24, "The last 24 hours"), new(24 * 7, "The last 7 days"), new(24 * 28, "The last 4 weeks"), new(0, "All time")];

    [ObservableProperty] public partial int Hours { get; set; } = 24;
    [ObservableProperty] public partial bool History { get; set; } = true;
    [ObservableProperty] public partial bool Downloads { get; set; } = true;
    [ObservableProperty] public partial bool Cookies { get; set; }
    [ObservableProperty] public partial bool Cache { get; set; } = true;
    [ObservableProperty] public partial string Message { get; private set; } = "";

    [RelayCommand]
    private async Task Clear()
    {
        var context = tab.Context;
        Message = "Deleting…";
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? since = Hours == 0 ? null : now.AddHours(-Hours);
        if (History)
        {
            await context.History.DeleteRangeAsync(since ?? DateTimeOffset.UnixEpoch, now.AddDays(1));
            context.RecentlyClosed.Clear();
        }
        if (Downloads) await context.Downloads.RemoveSinceAsync(since ?? DateTimeOffset.UnixEpoch);
        var kinds = (Cookies ? BrowsingData.Cookies | BrowsingData.SiteStorage : 0) | (Cache ? BrowsingData.Cache : 0);
        try
        {
            if (kinds != 0)
            {
                using var data = await context.Engine.OpenDataAsync();
                await data.ClearAsync(kinds, since);
            }
            Message = History || Downloads || kinds != 0 ? "Done." : "Nothing was chosen.";
        }
        catch (InvalidOperationException) { Message = "The browser engine is not running, so site data was not deleted."; }
    }
}
