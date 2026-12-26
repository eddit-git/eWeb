using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Tabs that belong together, with a name and a color in the strip.</summary>
public sealed partial class TabGroupViewModel(TabGroup state) : ObservableObject
{
    public Guid Id { get; } = state.Id;

    [ObservableProperty] public partial string Name { get; set; } = state.Name;
    [ObservableProperty] public partial string Color { get; set; } = state.Color;
    [ObservableProperty] public partial bool IsCollapsed { get; set; } = state.IsCollapsed;
    [ObservableProperty] public partial bool IsStacked { get; set; } = state.IsStacked;

    [NotifyPropertyChangedFor(nameof(Description))]
    [ObservableProperty] public partial int Count { get; set; }

    /// <summary>For screen readers and tooltips.</summary>
    public string Description => $"Group {(Name.Length > 0 ? Name : "without a name")}, {Count} {(Count == 1 ? "tab" : "tabs")}";

    public TabGroup ToState() => new(Id, Name, Color) { IsCollapsed = IsCollapsed, IsStacked = IsStacked };

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Description));
}

/// <summary>Two to four tabs shown at the same time.</summary>
public sealed partial class SplitViewModel : ObservableObject
{
    private readonly List<TabViewModel> _tabs;

    public SplitViewModel(IEnumerable<TabViewModel> tabs, SplitLayout layout, IReadOnlyList<double>? sizes = null)
    {
        _tabs = [.. tabs.Distinct().Take(SplitGeometry.MaxPanes)];
        Sizes = SplitGeometry.Normalize(layout, _tabs.Count, sizes);
        Layout = layout;
    }

    public IReadOnlyList<TabViewModel> Tabs => _tabs;

    [ObservableProperty] public partial SplitLayout Layout { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<double> Sizes { get; private set; }

    public bool IsFull => _tabs.Count >= SplitGeometry.MaxPanes;

    public void Use(SplitLayout layout)
    {
        Sizes = SplitGeometry.DefaultSizes(layout, _tabs.Count);
        Layout = layout;
    }

    public void MoveDivider(int divider, double position) => Sizes = SplitGeometry.Move(Layout, _tabs.Count, Sizes, divider, position);

    public void Add(TabViewModel tab, int index)
    {
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        OnTabsChanged();
    }

    public void Remove(TabViewModel tab)
    {
        if (_tabs.Remove(tab) && _tabs.Count > 0) OnTabsChanged();
    }

    public void Swap(TabViewModel first, TabViewModel second)
    {
        var (a, b) = (_tabs.IndexOf(first), _tabs.IndexOf(second));
        if (a < 0 || b < 0) return;
        (_tabs[a], _tabs[b]) = (second, first);
        OnPropertyChanged(nameof(Tabs));
    }

    public SplitState ToState() => new(Layout, [.. _tabs.Select(t => t.Id)], Sizes);

    private void OnTabsChanged()
    {
        Sizes = SplitGeometry.DefaultSizes(Layout, _tabs.Count);
        OnPropertyChanged(nameof(Tabs));
    }
}

/// <summary>Everything a window knows about the tabs of one workspace while it shows another.</summary>
internal sealed class TabSet(long workspaceId)
{
    public long WorkspaceId { get; } = workspaceId;
    public List<TabViewModel> Tabs { get; } = [];
    public List<TabGroupViewModel> Groups { get; } = [];
    public List<SplitViewModel> Splits { get; } = [];
    public TabViewModel? Active { get; set; }

    public static TabSet Load(ProfileContext context, bool isPrivate, SavedWindow saved)
    {
        var set = new TabSet(saved.WorkspaceId);
        var state = saved.WithNewIds();
        set.Groups.AddRange(state.Groups.Select(g => new TabGroupViewModel(g)));
        foreach (var tab in state.Tabs.Where(t => Uri.TryCreate(t.Address, UriKind.Absolute, out _)))
            set.Tabs.Add(new TabViewModel(context, isPrivate, tab) { Group = set.Groups.Find(g => g.Id == tab.GroupId) });
        foreach (var split in state.Splits)
        {
            var tabs = split.Tabs.Select(id => set.Tabs.Find(t => t.Id == id)).OfType<TabViewModel>().Distinct().ToList();
            if (tabs.Count is >= 2 and <= SplitGeometry.MaxPanes && !set.Splits.Any(s => s.Tabs.Intersect(tabs).Any())) set.Splits.Add(new(tabs, split.Layout, split.Sizes));
        }
        set.Active = set.Tabs.Count == 0 ? null : set.Tabs[Math.Clamp(state.ActiveTab, 0, set.Tabs.Count - 1)];
        return set;
    }

    public SavedWindow ToState() => new([.. Tabs.Select(t => t.ToState())], Active is null ? 0 : Math.Max(0, Tabs.IndexOf(Active)))
    {
        WorkspaceId = WorkspaceId, Groups = [.. Groups.Where(g => Tabs.Any(t => t.Group == g)).Select(g => g.ToState())], Splits = [.. Splits.Select(s => s.ToState())],
    };
}
