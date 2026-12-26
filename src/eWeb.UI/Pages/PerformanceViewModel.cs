using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One process of eWeb, with the tabs it runs.</summary>
public sealed partial class ProcessRow(int id) : ObservableObject
{
    public int Id { get; } = id;

    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial string State { get; private set; } = "";
    [ObservableProperty] public partial string Processor { get; private set; } = "";
    [ObservableProperty] public partial string Graphics { get; private set; } = "";
    [ObservableProperty] public partial string Memory { get; private set; } = "";
    [ObservableProperty] public partial bool CanEnd { get; private set; }
    [ObservableProperty] public partial bool CanSleep { get; private set; }
    [ObservableProperty] public partial bool CanUnload { get; private set; }

    internal ProcessReading Reading { get; private set; } = null!;
    internal IReadOnlyList<TabViewModel> Tabs { get; private set; } = [];

    internal void Show(ProcessReading reading, IReadOnlyList<TabViewModel> tabs, int hidden)
    {
        (Reading, Tabs) = (reading, tabs);
        var process = reading.Process;
        Name = process.Kind switch
        {
            ResourceMonitor.OwnKind => "eWeb",
            "Browser" => "Browser engine",
            "Gpu" => "Graphics",
            "Renderer" when tabs.Count > 0 => tabs[0].Title + (tabs.Count + hidden > 1 ? $" and {tabs.Count + hidden - 1} more" : ""),
            "Renderer" when hidden > 0 => hidden == 1 ? "A page without a tab here" : $"{hidden} pages without a tab here",
            "Renderer" => "Spare process for the next page",
            "Utility" => "Helper of the engine",
            "SandboxHelper" => "Guard of the sandbox",
            var other => other,
        };
        Detail = $"Process {process.Id}" + process.Kind switch
        {
            ResourceMonitor.OwnKind => ", windows and pages such as this one",
            "Browser" => ", coordinates all pages",
            "Gpu" => ", draws the pages",
            "Utility" => ", for example for the network, sound or video",
            "Renderer" when tabs.Count > 1 => $", shared by {string.Join(", ", tabs.Select(t => t.Title))}",
            "Renderer" when hidden > 0 && tabs.Count == 0 => ", of an add-on, a side panel or a private window",
            _ => "",
        };
        Processor = reading.Processor is { } share ? $"{share:P1}" : "";
        Graphics = reading.Graphics is { } use ? $"{use:P0}" : "";
        Memory = $"{process.Memory / 1048576.0:N0} MB";
        State = tabs.Count == 0 ? "" : tabs.Any(t => t.IsShown) ? "On screen" : tabs.All(t => t.IsAsleep) ? "Asleep" : reading.Processor > 0.005 ? "Busy in the background" : "";
        CanEnd = process.Kind == "Renderer";
        CanUnload = tabs.Any(t => t is { Content: TabContent.Page, IsShown: false });
        CanSleep = tabs.Any(t => t is { Content: TabContent.Page, IsShown: false, IsAsleep: false });
    }
}

public sealed record RangeChoice(string Label, TimeSpan Time);

/// <summary>eweb://performance: what eWeb costs, every process of it, and the settings that change it.</summary>
public sealed partial class PerformanceViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly ResourceMonitor _monitor;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly SystemLoad _load = new();
    private ResourceReading? _reading;

    public PerformanceViewModel(TabViewModel tab)
    {
        (_tab, _monitor) = (tab, tab.Context.Resources);
        _load.Measure();
        tab.Context.Settings.Changed += OnSettingChanged;
        Items = [.. BrowserSettings.All.Where(s => s.Category == BrowserSettings.Performance && !s.IsStructured).Select(s => new SettingItem(s, tab.Context, tab.Owner!.Shell.Dialogs))];
        // Only while somebody looks.
        _timer.Tick += (_, _) => { if (_tab.IsShown) Loaded = RefreshAsync(); };
        _timer.Start();
        Loaded = RefreshAsync();
    }

    internal Task Loaded { get; private set; }

    public IReadOnlyList<RangeChoice> Ranges { get; } = [new("Last 5 minutes", TimeSpan.FromMinutes(5)), new("Last hour", TimeSpan.FromHours(1))];
    public IReadOnlyList<SettingItem> Items { get; }

    [ObservableProperty] public partial RangeChoice Range { get; set; } = new("Last 5 minutes", TimeSpan.FromMinutes(5));
    [ObservableProperty] public partial bool SortsByProcessor { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ProcessRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ChartPoint> ProcessorPoints { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ChartPoint> MemoryPoints { get; private set; } = [];
    [ObservableProperty] public partial string Processor { get; private set; } = "…";
    [ObservableProperty] public partial string Memory { get; private set; } = "…";
    [ObservableProperty] public partial string Graphics { get; private set; } = "…";
    [ObservableProperty] public partial string Network { get; private set; } = "…";
    [ObservableProperty] public partial string ProcessorNote { get; private set; } = "";
    [ObservableProperty] public partial string MemoryNote { get; private set; } = "";
    [ObservableProperty] public partial string NetworkNote { get; private set; } = "";
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }

    private IEnumerable<BrowserWindowViewModel> Windows => _tab.Owner?.Shell.Windows.Where(w => w.Context == _tab.Context && w.IsPrivate == _tab.IsPrivate) ?? [];

    public void Dispose()
    {
        _timer.Stop();
        _tab.Context.Settings.Changed -= OnSettingChanged;
    }

    [RelayCommand]
    private void Show(ProcessRow row)
    {
        if (row.Tabs.FirstOrDefault() is not { Owner: { } window } tab) return;
        window.Activate(tab);
        window.Shell.Activate(window);
    }

    [RelayCommand]
    private async Task Sleep(ProcessRow row)
    {
        foreach (var tab in row.Tabs) await tab.SleepAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private Task Unload(ProcessRow row)
    {
        foreach (var tab in row.Tabs.Where(t => !t.IsShown)) tab.Unload();
        return RefreshAsync();
    }

    [RelayCommand]
    private async Task End(ProcessRow row)
    {
        if (!row.CanEnd || _tab.Owner is not { } window) return;
        var pages = row.Reading.Process.Pages.Count;
        var affected = pages == 0 ? "No page uses it at the moment." : "These pages stop, and what you typed there is lost:\n\n"
            + string.Join("\n", row.Tabs.Select(t => t.Title)) + (pages > row.Tabs.Count ? $"\n{pages - row.Tabs.Count} without a tab here, such as a private page or an add-on" : "");
        if (!window.Shell.Dialogs.Confirm("End this process?", affected, "End process", isDangerous: true)) return;
        await _tab.Context.Engine.EndPageProcessAsync(row.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    private Task UnloadAll()
    {
        foreach (var window in Windows) window.UnloadBackgroundTabs();
        return RefreshAsync();
    }

    [RelayCommand] private void OpenTabs() => _tab.Owner?.OpenInternal("tabs");

    [RelayCommand] private void OpenNetwork() => _tab.Owner?.OpenInternal("network");

    [RelayCommand] private Task Restart() => _tab.Owner?.Shell.RestartAsync() ?? Task.CompletedTask;

    partial void OnSortsByProcessorChanged(bool value) => ShowRows();

    private void OnSettingChanged(SettingDefinition setting)
    {
        foreach (var item in Items) item.Refresh();
        NeedsRestart = _tab.Context.NeedsRestart;
    }

    private async Task RefreshAsync()
    {
        _reading = await _monitor.MeasureAsync();
        var history = _monitor.History;
        ProcessorPoints = [.. history.Select(s => new ChartPoint(s.Time, s.Processor * 100))];
        MemoryPoints = [.. history.Select(s => new ChartPoint(s.Time, s.Memory / 1048576.0))];
        if (history.Count > 0) Processor = $"{_reading.Processor:P1}";
        Memory = SiteDataRow.FormatSize(_reading.Memory);
        Graphics = _reading.Graphics is { } graphics ? $"{graphics:P0}" : history.Count > 0 ? "Not known" : "…";
        if (_load.Measure() is { } load)
        {
            ProcessorNote = $"The whole PC: {load.Processor:P0}";
            MemoryNote = $"The whole PC: {SiteDataRow.FormatSize(load.UsedMemory)} of {SiteDataRow.FormatSize(load.TotalMemory)}";
        }
        if (history.Count > 1)
        {
            var (last, before) = (history[^1], history[^2]);
            Network = $"{SiteDataRow.FormatSize((long)((last.Received - before.Received) / (last.Time - before.Time).TotalSeconds))}/s";
        }
        NetworkNote = $"{SiteDataRow.FormatSize(_tab.Context.Engine.Usage.Bytes)} since the start";
        using (var own = Process.GetCurrentProcess()) Summary = $"Running for {FormatTime(DateTime.Now - own.StartTime)}, {_reading.Processes.Count} processes." + (ResourceCare.IsSavingEnergy(_tab.Context.Settings) ? " Saving energy." : "");
        NeedsRestart = _tab.Context.NeedsRestart;
        ShowRows();
    }

    internal static string FormatTime(TimeSpan time) => time.TotalDays >= 1 ? $"{(int)time.TotalDays} d {time.Hours} h" : time.TotalHours >= 1 ? $"{time.Hours} h {time.Minutes} min" : time.TotalMinutes >= 1 ? $"{time.Minutes} min" : "less than a minute";

    private void ShowRows()
    {
        if (_reading is null) return;
        var known = Rows.ToDictionary(r => r.Id);
        var tabs = Windows.SelectMany(w => w.AllTabs).Where(t => t.View is not null).ToDictionary(t => t.View!);
        var rows = new List<ProcessRow>();
        foreach (var reading in _reading.Processes.OrderByDescending(p => SortsByProcessor ? p.Processor ?? 0 : p.Process.Memory))
        {
            var row = known.GetValueOrDefault(reading.Process.Id) ?? new ProcessRow(reading.Process.Id);
            var own = reading.Process.Pages.Select(p => tabs.GetValueOrDefault(p)).OfType<TabViewModel>().ToList();
            row.Show(reading, own, reading.Process.Pages.Count - own.Count);
            rows.Add(row);
        }
        if (!rows.SequenceEqual(Rows)) Rows = rows;
    }
}