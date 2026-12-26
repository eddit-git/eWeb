using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One open tab, wherever it is.</summary>
public sealed partial class OpenTabRow(TabViewModel tab) : ObservableObject
{
    public TabViewModel Tab { get; } = tab;

    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial string State { get; private set; } = "";
    [ObservableProperty] public partial string Memory { get; private set; } = "";
    [ObservableProperty] public partial string? MemoryNote { get; private set; }
    [ObservableProperty] public partial bool CanSleep { get; private set; }
    [ObservableProperty] public partial bool CanUnload { get; private set; }
    [ObservableProperty] public partial ImageSource? Picture { get; private set; }

    internal void Show(string place, IReadOnlyList<ProcessUse> processes)
    {
        (Title, Picture) = (Tab.Title, Tab.Favicon);
        Detail = $"{place}  ·  {Tab.Address}";
        State = Tab switch
        {
            { Capturing: not CaptureDevices.None } => $"Using your {TabDetails.DescribeDevices(Tab.Capturing)}",
            { IsAudible: true } => Tab.IsMuted ? "Muted" : "Playing sound",
            { IsShown: true } => "On screen",
            { IsAsleep: true } => "Asleep",
            { Content: TabContent.Unloaded } => "Not loaded",
            _ => "",
        };
        var use = TabUse.Of(Tab, processes);
        Memory = use is null ? "" : $"{use.Memory / 1048576.0:N0} MB";
        MemoryNote = use?.Text;
        CanUnload = Tab is { Content: TabContent.Page, IsShown: false };
        CanSleep = CanUnload && !Tab.IsAsleep;
    }
}

public sealed record CollectionRow(SavedSession Session)
{
    public string Title => Session.Name;
    public IReadOnlyList<TabState> Tabs => [.. Session.State.Windows.SelectMany(w => w.Tabs)];
    public string Detail => $"{Tabs.Count:N0} {(Tabs.Count == 1 ? "tab" : "tabs")}, saved {Session.SavedAt.LocalDateTime:yyyy-MM-dd}";
}

/// <summary>eweb://tabs: what is open and what it costs, saved collections, and rules that sort tabs into groups.</summary>
public sealed partial class TabsViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private IReadOnlyList<ProcessUse> _processes = [];

    public TabsViewModel(TabViewModel tab)
    {
        _tab = tab;
        tab.Context.TabRules.Changed += OnRulesChanged;
        // Only while somebody looks.
        _timer.Tick += (_, _) => { if (_tab.IsShown) Loaded = RefreshAsync(); };
        _timer.Start();
        Rules = tab.Context.TabRules.All;
        Loaded = RefreshAsync();
        _ = LoadCollectionsAsync();
    }

    internal Task Loaded { get; private set; }

    public bool CanKeep => !_tab.IsPrivate;
    public IReadOnlyList<TabColor> Colors => TabColors.All;

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<OpenTabRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial bool HasDuplicates { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<CollectionRow> Collections { get; private set; } = [];
    [ObservableProperty] public partial string CollectionsText { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<TabRule> Rules { get; private set; } = [];
    [ObservableProperty] public partial string Site { get; set; } = "";
    [ObservableProperty] public partial string Group { get; set; } = "";
    [ObservableProperty] public partial string Color { get; set; } = TabColors.All[0].Value;
    [ObservableProperty] public partial string Error { get; private set; } = "";

    private IEnumerable<BrowserWindowViewModel> Windows => _tab.Owner?.Shell.Windows.Where(w => w.Context == _tab.Context && w.IsPrivate == _tab.IsPrivate) ?? [];

    public void Dispose()
    {
        _timer.Stop();
        _tab.Context.TabRules.Changed -= OnRulesChanged;
    }

    [RelayCommand]
    private void Show(OpenTabRow row)
    {
        if (row.Tab.Owner is not { } window) return;
        window.Activate(row.Tab);
        window.Shell.Activate(window);
    }

    [RelayCommand]
    private async Task Sleep(OpenTabRow row)
    {
        await row.Tab.SleepAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private Task Unload(OpenTabRow row)
    {
        if (!row.Tab.IsShown) row.Tab.Unload();
        return RefreshAsync();
    }

    [RelayCommand]
    private Task Close(OpenTabRow row)
    {
        // Closing this very page ends the list with it.
        var isSelf = row.Tab == _tab;
        row.Tab.Owner?.CloseTab(row.Tab);
        return isSelf ? Task.CompletedTask : RefreshAsync();
    }

    [RelayCommand]
    private Task CloseDuplicates()
    {
        foreach (var window in Windows.ToList()) window.CloseDuplicates();
        return RefreshAsync();
    }

    [RelayCommand]
    private Task UnloadAll()
    {
        foreach (var window in Windows) window.UnloadBackgroundTabs();
        return RefreshAsync();
    }

    [RelayCommand]
    private async Task SaveAll()
    {
        if (_tab.Owner is not { } window) return;
        await window.SaveCollectionAsync([.. window.Tabs.Where(t => t != _tab)]);
        await LoadCollectionsAsync();
    }

    [RelayCommand] private void OpenCollection(CollectionRow row) => _tab.Owner?.OpenCollection(row.Session);

    [RelayCommand]
    private void OpenCollectionInWindow(CollectionRow row)
    {
        if (_tab.Owner is not { } window) return;
        foreach (var saved in row.Session.State.Windows) window.Shell.OpenWindow(_tab.Context, _tab.IsPrivate, saved with { WorkspaceId = window.Workspace.Id });
    }

    [RelayCommand]
    private async Task DeleteCollection(CollectionRow row)
    {
        if (_tab.Owner?.Shell.Dialogs.Confirm($"Delete {row.Title}?", $"Its {row.Detail.Split(',')[0]} will be forgotten. Open tabs stay open.", "Delete", isDangerous: true) != true) return;
        await _tab.Context.Sessions.DeleteAsync(row.Session.Id);
        await LoadCollectionsAsync();
    }

    [RelayCommand]
    private async Task AddRule()
    {
        Error = "";
        if (TabRule.Clean(Site) is not { } pattern) Error = "Enter a site such as example.com or example.com/news.";
        else if (Group.Trim().Length is 0 or > 40) Error = "Enter a name for the group, with at most 40 characters.";
        if (Error.Length > 0) return;
        await _tab.Context.TabRules.SetAsync(new TabRule(TabRule.Clean(Site)!, Group.Trim(), Color));
        Site = "";
        foreach (var window in Windows) window.ApplyRules();
    }

    [RelayCommand] private Task DeleteRule(TabRule rule) => _tab.Context.TabRules.DeleteAsync(rule.Pattern);

    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.SleepMinutes);

    partial void OnQueryChanged(string value) => ShowRows();

    private void OnRulesChanged(object? sender, EventArgs e) => Rules = _tab.Context.TabRules.All;

    private async Task LoadCollectionsAsync()
    {
        Collections = [.. (await _tab.Context.Sessions.GetCollectionsAsync()).Select(s => new CollectionRow(s))];
        CollectionsText = Collections.Count > 0 ? "" : "Nothing saved yet. Choose Save as a collection in the menu of a tab, a group or several selected tabs.";
    }

    private async Task RefreshAsync()
    {
        ShowRows();
        _processes = await _tab.Context.Engine.GetProcessesAsync();
        ShowRows();
    }

    private void ShowRows()
    {
        var windows = Windows.ToList();
        if (windows.Count == 0) return;
        var known = Rows.ToDictionary(r => r.Tab);
        var rows = new List<OpenTabRow>();
        foreach (var (window, index) in windows.Select((w, i) => (w, i)))
            foreach (var (place, tab) in window.ListTabs())
            {
                if (Query.Trim() is { Length: > 0 } text && !tab.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) && !tab.Address.ToString().Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                var row = known.GetValueOrDefault(tab) ?? new OpenTabRow(tab);
                row.Show(windows.Count > 1 ? $"Window {index + 1}, {place}" : place, _processes);
                rows.Add(row);
            }
        if (!rows.SequenceEqual(Rows)) Rows = rows;
        var all = windows.SelectMany(w => w.AllTabs).ToList();
        HasDuplicates = windows.Any(w => w.Tabs.GroupBy(t => t.Address).Any(g => g.Count() > 1));
        Summary = $"{all.Count} open, {all.Count(t => t.IsAsleep)} asleep, {all.Count(t => t.Content == TabContent.Unloaded)} not loaded."
            + (_processes.Count > 0 ? $" The browser engine uses {_processes.Sum(p => p.Memory) / 1048576.0:N0} MB in {_processes.Count} processes." : "");
    }
}
