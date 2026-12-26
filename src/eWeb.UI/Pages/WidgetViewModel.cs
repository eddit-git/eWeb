using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record SiteTile(string Title, string Host, Uri Address, ImageSource? Picture = null)
{
    public string Initial => Host.Length > 0 ? Host[..1].ToUpperInvariant() : "?";
}

/// <summary>A website or folder of the speed dial as it is shown.</summary>
public sealed record DialItem(DialTile Tile, ImageSource? Picture)
{
    public string Title => Tile.Title;
    public bool IsFolder => Tile.IsFolder;
    public string Initial => Tile.IsFolder ? "\uE8B7" : Tile.Title.Length > 0 ? Tile.Title[..1].ToUpperInvariant() : "?";
}

public sealed record CalendarDay(int Number, bool IsToday, bool IsOtherMonth);

public sealed record WorkspaceTile(Workspace Workspace, bool IsOpen, int Tabs);

public sealed record ForecastDay(string Name, string Text, string Range);

/// <summary>One option of a widget in the editor.</summary>
public sealed partial class WidgetOptionRow(WidgetOption option, WidgetViewModel widget) : ObservableObject
{
    public string Title => option.Title;
    public IReadOnlyList<string> Choices => option.Choices ?? [];
    public bool IsText => option.Choices is null;
    public bool IsSwitch => option.Choices is { Count: 0 };
    public bool IsChoice => option.Choices is { Count: > 0 };

    public string Value
    {
        get => widget.Widget.Get(option.Key);
        set { if (value is not null && value != Value) widget.Page.Change(widget.Widget.With(option.Key, value.Trim())); }
    }

    public bool IsOn
    {
        get => Value == "yes";
        set => Value = value ? "yes" : "no";
    }
}

/// <summary>What one widget of the new tab page shows. The template is chosen by its kind.</summary>
public sealed partial class WidgetViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan WeatherAge = TimeSpan.FromMinutes(20);
    private static readonly Dictionary<string, (DateTimeOffset Time, Weather Weather, WeatherPlace Place)> WeatherCache = [];

    private readonly TabViewModel _tab;
    private readonly SystemLoad _load = new();
    private readonly CancellationTokenSource _closing = new();
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private string? _folderId;

    public WidgetViewModel(Widget widget, NewTabViewModel page, TabViewModel tab)
    {
        (Widget, Page, _tab) = (widget, page, tab);
        Options = [.. widget.Info.Options.Select(o => new WidgetOptionRow(o, this))];
        Loaded = LoadAsync();
    }

    public NewTabViewModel Page { get; }
    public Widget Widget { get; private set; }
    public IReadOnlyList<WidgetOptionRow> Options { get; }
    public string Name => Widget.Info.Title;
    public bool HasFrame => Widget.Kind is not (WidgetKind.Logo or WidgetKind.Greeting or WidgetKind.Search);

    /// <summary>A list with nothing in it takes no space for saying so, except while the page is arranged.</summary>
    public bool IsBlank => Widget.Kind is WidgetKind.Frequent or WidgetKind.RecentlyClosed && Items.Count == 0 && !Page.IsEditing;

    partial void OnItemsChanged(IReadOnlyList<object> value) => ShowBlank();

    internal void ShowBlank() => OnPropertyChanged(nameof(IsBlank));

    /// <summary>Filling the widget, so tests can wait for it.</summary>
    internal Task Loaded { get; private set; }

    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string Text { get; private set; } = "";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<object> Items { get; private set; } = [];
    [ObservableProperty] public partial NotesViewModel? Notes { get; private set; }
    [ObservableProperty] public partial DownloadList? Downloads { get; private set; }
    [ObservableProperty] public partial double First { get; private set; }
    [ObservableProperty] public partial double Second { get; private set; }

    /// <summary>The folder of the speed dial that is open, or null.</summary>
    public string? FolderId => _folderId;
    public bool IsInFolder => _folderId is not null;
    public bool IsAnimated => Widget.Kind == WidgetKind.Logo && Widget.Is("animated");

    /// <summary>Whether the widget has something new to show every second or so.</summary>
    internal bool Ticks => Widget.Kind is WidgetKind.Clock or WidgetKind.Greeting or WidgetKind.System or WidgetKind.Weather;

    public void Dispose()
    {
        _closing.Cancel();
        Notes?.Dispose();
        Downloads?.Dispose();
    }

    internal void Use(Widget widget)
    {
        var isSame = widget.Options == Widget.Options;
        Widget = widget;
        OnPropertyChanged(nameof(Widget));
        if (isSame) return;
        OnPropertyChanged(nameof(IsAnimated));
        Loaded = LoadAsync();
    }

    internal void Reload() => Loaded = LoadAsync();

    internal void Tick()
    {
        switch (Widget.Kind)
        {
            case WidgetKind.Clock: ShowTime(DateTimeOffset.Now); break;
            case WidgetKind.Greeting: ShowGreeting(DateTimeOffset.Now.DateTime); break;
            case WidgetKind.System when _load.Measure() is { } reading:
                (First, Second) = (reading.Processor, reading.Memory);
                Text = $"Processor {reading.Processor:P0}";
                Detail = $"Memory {SiteDataRow.FormatSize(reading.UsedMemory)} of {SiteDataRow.FormatSize(reading.TotalMemory)}";
                break;
            case WidgetKind.Weather when Loaded.IsCompleted && Widget.Get("place").Length > 0 && (!WeatherCache.TryGetValue(WeatherKey, out var known) || DateTimeOffset.UtcNow - known.Time > WeatherAge) && DateTimeOffset.UtcNow - _askedAt > WeatherAge:
                Loaded = LoadAsync();
                break;
        }
    }

    private async Task LoadAsync()
    {
        var context = _tab.Context;
        switch (Widget.Kind)
        {
            case WidgetKind.Clock or WidgetKind.Greeting or WidgetKind.System:
                if (Widget.Kind == WidgetKind.System) Text = "Measuring";
                Tick();
                break;
            case WidgetKind.Frequent:
                Items = [.. (await context.History.GetMostVisitedAsync(int.Parse(Widget.Get("count"), CultureInfo.InvariantCulture))).Select(e => new SiteTile(e.Title.Length > 0 ? e.Title : e.Host, e.Host, new Uri(e.Address), Controls.Pictures.OfSite(context, e.Host)))];
                Text = Items.Count == 0 ? "Websites you visit often appear here." : "";
                break;
            case WidgetKind.SpeedDial: ShowTiles(); break;
            case WidgetKind.RecentlyClosed:
                Items = [.. context.RecentlyClosed.Items.Where(i => i.Window is null).Reverse().Take(int.Parse(Widget.Get("count"), CultureInfo.InvariantCulture))];
                Text = Items.Count == 0 ? "No tab was closed since eWeb started." : "";
                break;
            case WidgetKind.Downloads:
                Downloads ??= new DownloadList(context, Page.Dialogs, isPrivate: false);
                Text = Downloads.IsEmpty ? "Nothing has been downloaded yet." : "";
                break;
            case WidgetKind.Shield:
                var days = int.Parse(Widget.Get("days"), CultureInfo.InvariantCulture);
                var statistics = await context.Shield.GetStatisticsAsync(days);
                Title = $"{statistics.Requests:N0}";
                Text = days == 1 ? "requests blocked today" : $"requests blocked in {days} days";
                Detail = $"About {SiteDataRow.FormatSize(statistics.EstimatedBytes)} not loaded (estimate)";
                break;
            case WidgetKind.Workspaces:
                Items = [.. context.Workspaces.All.Select(w => new WorkspaceTile(w, w.Id == _tab.Owner?.Workspace.Id, _tab.Owner?.CountTabs(w.Id) ?? 0))];
                break;
            case WidgetKind.Notes: Notes ??= new NotesViewModel(context.Notes, Page.Dialogs); break;
            case WidgetKind.Calendar: ShowMonth(); break;
            case WidgetKind.Weather: await LoadWeatherAsync(); break;
        }
    }

    // ---- Time ----

    private void ShowTime(DateTimeOffset now)
    {
        var zone = Widget.Get("zone");
        if (zone.Length > 0)
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found)) { (Title, Text) = ("", "This time zone is not known. Try one such as Europe/Warsaw."); return; }
            now = TimeZoneInfo.ConvertTime(now, found);
        }
        Title = now.ToString(Widget.Is("seconds") ? "T" : "t", CultureInfo.CurrentCulture);
        Text = (Widget.Is("date") ? FormatDay(now.DateTime) : "") + (zone.Length > 0 ? (Widget.Is("date") ? ", " : "") + zone.Split('/')[^1].Replace('_', ' ') : "");
    }

    private void ShowGreeting(DateTime now)
    {
        var name = Widget.Get("name");
        var text = Widget.Get("text") is { Length: > 0 } own ? own : NewTabViewModel.GetGreeting(now.Hour) + (name.Length > 0 ? $", {name}." : ".");
        Text = Widget.Is("time") ? $"{text} It is {now:t} on {FormatDay(now)}." : text;
    }

    private static string FormatDay(DateTime day) => day.ToString("dddd, d MMMM", CultureInfo.GetCultureInfo("en-GB"));

    private void ShowMonth()
    {
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var english = CultureInfo.GetCultureInfo("en-GB");
        Title = _month.ToString("MMMM yyyy", english);
        Text = string.Join(' ', Enumerable.Range(0, 7).Select(i => english.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)first + i) % 7))));
        var start = _month.AddDays(-(((int)_month.DayOfWeek - (int)first + 7) % 7));
        var today = DateTimeOffset.Now.Date;
        Items = [.. Enumerable.Range(0, 42).Select(i => start.AddDays(i)).Select(d => new CalendarDay(d.Day, d == today, d.Month != _month.Month))];
    }

    public IReadOnlyList<string> WeekDays => Text.Split(' ');

    partial void OnTextChanged(string value) { if (Widget.Kind == WidgetKind.Calendar) OnPropertyChanged(nameof(WeekDays)); }

    [RelayCommand]
    private void ChangeMonth(string step)
    {
        _month = _month.AddMonths(int.Parse(step, CultureInfo.InvariantCulture));
        ShowMonth();
    }

    // ---- Speed dial ----

    private void ShowTiles()
    {
        var tiles = Page.Tiles;
        var folder = _folderId is null ? null : tiles.FirstOrDefault(t => t.Id == _folderId && t.IsFolder);
        if (folder is null) _folderId = null;
        Items = [.. (folder?.Children ?? tiles).Select(t => new DialItem(t, t.IsFolder ? null : Controls.Pictures.OfSite(_tab.Context, new Uri(t.Address).Host)))];
        Title = folder?.Title ?? "";
        Text = Items.Count > 0 ? "" : folder is null ? "Add websites you want at hand." : "This folder is empty.";
        OnPropertyChanged(nameof(IsInFolder));
    }

    [RelayCommand]
    private void OpenTile(DialItem item)
    {
        if (!item.IsFolder) { _tab.Open(new Uri(item.Tile.Address)); return; }
        _folderId = item.Tile.Id;
        ShowTiles();
    }

    [RelayCommand]
    private void LeaveFolder()
    {
        _folderId = null;
        ShowTiles();
    }

    [RelayCommand]
    private void AddTile()
    {
        if (Page.Dialogs.Ask("Add a website", "The address of the page.", "", "Add", t => AddressParser.Parse(t) is { Scheme: "http" or "https" or "eweb" } ? null : "This is not the address of a page.") is not { } text) return;
        var address = AddressParser.Parse(text)!;
        if (Page.Dialogs.Ask("Name of the tile", address.Host, address.Host.StartsWith("www.", StringComparison.Ordinal) ? address.Host[4..] : address.Host, "Add", NewTabViewModel.CheckName) is not { } name) return;
        Page.SaveTiles(SpeedDial.Place(Page.Tiles, new DialTile(Guid.NewGuid().ToString("N"), name.Trim(), address.AbsoluteUri), null, _folderId));
    }

    [RelayCommand]
    private void AddFolder()
    {
        if (Page.Dialogs.Ask("New folder", "Drag websites onto it to put them inside.", "Folder", "Create", NewTabViewModel.CheckName) is { } name)
            Page.SaveTiles(SpeedDial.Place(Page.Tiles, new DialTile(Guid.NewGuid().ToString("N"), name.Trim()), null, null));
    }

    // ---- Other actions ----

    [RelayCommand] private void OpenSite(SiteTile site) => _tab.Open(site.Address);
    [RelayCommand] private void Reopen(ClosedItem item) => _tab.Owner?.ReopenClosed(item);
    [RelayCommand] private void OpenWorkspace(WorkspaceTile tile) => _tab.Owner?.OpenWorkspace(tile.Workspace.Id);
    [RelayCommand] private void OpenPage(string name) => _tab.Open(InternalPages.Address(name));
    [RelayCommand] private void OpenWeatherSource() => _tab.Owner?.NewTab(new Uri("https://open-meteo.com/"));

    // ---- Weather ----

    private DateTimeOffset _askedAt;
    private string WeatherKey => $"{Widget.Get("place")}|{Widget.Get("unit")}";

    private async Task LoadWeatherAsync()
    {
        (Items, Detail) = ([], "");
        if (Widget.Get("place").Length == 0) { (Title, Text) = ("", "Choose a place: edit the page, then this widget."); return; }
        var isFahrenheit = Widget.Get("unit") == "Fahrenheit";
        var key = WeatherKey;
        try
        {
            if (!WeatherCache.TryGetValue(key, out var known) || DateTimeOffset.UtcNow - known.Time > WeatherAge)
            {
                _askedAt = DateTimeOffset.UtcNow;
                Text = "Asking for the weather";
                var place = known.Place ?? await _tab.Context.Weather.FindAsync(Widget.Get("place"), _closing.Token);
                if (place is null) { (Title, Text) = ("", "No place with this name was found."); return; }
                known = (DateTimeOffset.UtcNow, await _tab.Context.Weather.GetAsync(place, isFahrenheit, _closing.Token), place);
                WeatherCache[key] = known;
            }
            if (key != WeatherKey) return;
            var weather = known.Weather;
            Title = $"{weather.Temperature:0}°";
            Text = $"{WeatherCodes.Describe(weather.Code)} in {known.Place.Name}";
            Detail = $"Feels like {weather.FeelsLike:0}°, humidity {weather.Humidity}%, wind {weather.Wind:0} {(isFahrenheit ? "mph" : "km/h")}";
            Items = [.. weather.Days.Skip(1).Select(d => new ForecastDay(d.Day.ToString("ddd", CultureInfo.GetCultureInfo("en-GB")), WeatherCodes.Describe(d.Code), $"{d.Highest:0}° / {d.Lowest:0}°"))];
        }
        catch (HttpRequestException) { (Title, Text) = ("", "The weather service could not be reached. eWeb asks again later."); }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
    }
}