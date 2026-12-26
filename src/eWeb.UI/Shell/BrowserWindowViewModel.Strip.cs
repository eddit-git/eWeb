using System.Collections.ObjectModel;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Groups, nesting and selection: everything about how the tabs stand in the strip.</summary>
public sealed partial class BrowserWindowViewModel
{
    private readonly List<TabGroupViewModel> _groups = [];
    private readonly ObservableCollection<object> _strip = [];

    /// <summary>What the strip shows: a <see cref="TabGroupViewModel"/> before its tabs, and every tab that is not folded away.</summary>
    public ReadOnlyObservableCollection<object> Strip { get; }

    public IReadOnlyList<TabGroupViewModel> Groups => _groups;

    public bool HasSideTabs => Context.Settings.Get(BrowserSettings.TabPosition) is TabPosition.Left or TabPosition.Right;

    /// <summary>Whether tabs are shown below the one they came from.</summary>
    public bool NestsTabs => HasSideTabs && Context.Settings.Get(BrowserSettings.NestTabs);

    // ---- Selection ----

    /// <summary>The tabs that an action on <paramref name="tab"/> applies to: all selected ones if it is one of them.</summary>
    public IReadOnlyList<TabViewModel> GetTargets(TabViewModel tab) =>
        tab.IsSelected && _tabs.Where(t => t.IsSelected).ToList() is { Count: > 1 } selected ? selected : [tab];

    public void ToggleSelection(TabViewModel tab)
    {
        if (!_tabs.Any(t => t.IsSelected)) ActiveTab.IsSelected = true;
        if (tab != ActiveTab) tab.IsSelected = !tab.IsSelected;
        if (_tabs.Count(t => t.IsSelected) == 1) ClearSelection();
    }

    /// <summary>Selects everything in the strip between the active tab and this one.</summary>
    public void SelectTo(TabViewModel tab)
    {
        ClearSelection();
        var (from, to) = (_strip.IndexOf(ActiveTab), _strip.IndexOf(tab));
        if (from < 0 || to < 0 || from == to) return;
        foreach (var between in _strip.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1).OfType<TabViewModel>()) between.IsSelected = true;
    }

    public void ClearSelection()
    {
        foreach (var tab in _tabs) tab.IsSelected = false;
    }

    // ---- Moving ----

    /// <summary>Moves a tab to a place in the strip, joining or leaving groups and branches on the way.</summary>
    public void MoveInStrip(TabViewModel tab, int index)
    {
        var current = _strip.IndexOf(tab);
        index = Math.Clamp(index, 0, _strip.Count - 1);
        if (current < 0 || current == index) return;
        var target = _strip[index];
        if (tab.IsPinned)
        {
            Move(tab, target is TabViewModel { IsPinned: true } other ? _tabs.IndexOf(other) : _tabs.Count);
            return;
        }
        // A branch moves as a whole, so it cannot move into itself.
        if (NestsTabs && target is TabViewModel below && IsBelow(below, tab)) return;

        var rest = _strip.Where(i => i != tab && !(NestsTabs && i is TabViewModel t && IsBelow(t, tab))).ToList();
        var place = rest.IndexOf(target) + (index > current ? 1 : 0);
        var previous = place > 0 ? rest[place - 1] : null;
        var next = place < rest.Count ? rest[place] : null;
        var group = previous switch
        {
            TabGroupViewModel { IsCollapsed: false } header => header,
            TabViewModel { Group: { IsStacked: false, IsCollapsed: false } around } when around == tab.Group || (next as TabViewModel)?.Group == around => around,
            _ => null,
        };

        foreach (var moved in _tabs.Where(t => t == tab || (NestsTabs && IsBelow(t, tab))).ToList()) moved.Group = group;
        if (NestsTabs)
            tab.ParentId = TabArrangement.ChooseParent(PlaceOf(tab), previous is TabViewModel p && p.Group == group ? PlaceOf(p) : null,
                next is TabViewModel n && n.Group == group ? PlaceOf(n) : null, _tabs.ToDictionary(t => t.Id, PlaceOf));

        var others = _tabs.Where(t => t != tab).ToList();
        var position = previous switch
        {
            TabGroupViewModel { IsCollapsed: false } header => others.FindIndex(t => t.Group == header),
            TabGroupViewModel header => others.FindLastIndex(t => t.Group == header) + 1,
            TabViewModel { Group: { IsStacked: true } stack } => others.FindLastIndex(t => t.Group == stack) + 1,
            TabViewModel before => others.IndexOf(before) + 1,
            _ => 0,
        };
        // The only tab of a group has just left it.
        if (position < 0) position = _tabs.IndexOf(tab);
        _tabs.Move(_tabs.IndexOf(tab), position);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Moves a whole group to where something else stands in the strip.</summary>
    public void MoveGroup(TabGroupViewModel group, int index)
    {
        var current = _strip.IndexOf(group);
        index = Math.Clamp(index, 0, _strip.Count - 1);
        if (current < 0 || _strip[index] == group || (_strip[index] as TabViewModel)?.Group == group) return;
        var members = _tabs.Where(t => t.Group == group).ToList();
        var others = _tabs.Where(t => t.Group != group).ToList();
        // Other groups and branches are stepped over as a whole.
        var segment = _strip[index] switch
        {
            TabGroupViewModel header => others.Where(t => t.Group == header).ToList(),
            TabViewModel { Group: { } around } => [.. others.Where(t => t.Group == around)],
            TabViewModel tab when NestsTabs => [.. others.Where(t => GetRoot(t) == GetRoot(tab))],
            TabViewModel tab => [tab],
            _ => [],
        };
        if (segment.Count == 0) return;
        others.InsertRange(index > current ? others.IndexOf(segment[^1]) + 1 : others.IndexOf(segment[0]), members);
        for (var i = 0; i < others.Count; i++) _tabs.Move(_tabs.IndexOf(others[i]), i);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    // ---- Groups ----

    public TabGroupViewModel Group(IReadOnlyList<TabViewModel> tabs, string name = "", string? color = null)
    {
        var group = new TabGroupViewModel(new TabGroup(Guid.NewGuid(), name, color ?? TabColors.Unused(_groups.Select(g => g.Color))));
        _groups.Add(group);
        // Pinned tabs have their own place. Grouping one takes it out of there.
        foreach (var tab in tabs) (tab.IsPinned, tab.Group) = (false, group);
        Arrange();
        Shell.RequestSessionSave(Context);
        return group;
    }

    public void AddToGroup(IReadOnlyList<TabViewModel> tabs, TabGroupViewModel group)
    {
        foreach (var tab in tabs.Where(t => t.Group != group))
        {
            tab.IsPinned = false;
            var current = _tabs.IndexOf(tab);
            var last = _tabs.LastOrDefault(t => t.Group == group) is { } end ? _tabs.IndexOf(end) : current;
            tab.Group = group;
            _tabs.Move(current, last < current ? last + 1 : last);
        }
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    public void Ungroup(IReadOnlyList<TabViewModel> tabs)
    {
        foreach (var tab in tabs.Where(t => t.Group is not null))
        {
            var last = _tabs.Where(t => t.Group == tab.Group).Select(_tabs.IndexOf).Max();
            // Behind the group, so what stays in it does not get torn apart. A group that ends leaves everything where it is.
            if (!_tabs.Where(t => t.Group == tab.Group).All(tabs.Contains)) _tabs.Move(_tabs.IndexOf(tab), last);
        }
        foreach (var tab in tabs) tab.Group = null;
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    public IReadOnlyList<TabViewModel> GetMembers(TabGroupViewModel group) => [.. _tabs.Where(t => t.Group == group)];

    public void CloseGroup(TabGroupViewModel group) => CloseAll(GetMembers(group));

    /// <summary>Changes how a group looks and shows the result.</summary>
    public void Change(TabGroupViewModel group, Action<TabGroupViewModel> change)
    {
        change(group);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    public void RenameGroup(TabGroupViewModel group)
    {
        if (Shell.Dialogs.Ask("Name of the group", "It can also stay empty.", group.Name, "Rename", text => text.Trim().Length > 40 ? "Use at most 40 characters." : null) is { } name)
            Change(group, g => g.Name = name.Trim());
    }

    /// <summary>Makes a group of every site that has several tabs outside groups.</summary>
    public void GroupBySite()
    {
        var sites = _tabs.Where(t => !t.IsPinned && t.Group is null && t.Address.Scheme is "http" or "https").GroupBy(t => Context.Shield.GetSite(t.Address.IdnHost)).Where(g => g.Count() > 1).ToList();
        foreach (var site in sites)
        {
            if (_groups.Find(g => g.Name == site.Key) is { } known) AddToGroup([.. site], known);
            else Group([.. site], site.Key);
        }
        if (sites.Count == 0) ActiveTab.Notice = "No two ungrouped tabs show the same site.";
    }

    /// <summary>Sorts the tabs that are already open, after a rule was added.</summary>
    public void ApplyRules()
    {
        foreach (var tab in _tabs.ToList()) ApplyRule(tab);
    }

    /// <summary>Puts a tab into the group that a rule names, unless it is already sorted.</summary>
    private void ApplyRule(TabViewModel tab)
    {
        if (tab.IsPinned) return;
        var rule = Context.TabRules.All.OrderByDescending(r => r.Pattern.Length).FirstOrDefault(r => r.Matches(tab.Address));
        // Applied once per site, so a tab that the user took out of its group stays out.
        if (rule?.Pattern == tab.AppliedRule) return;
        tab.AppliedRule = rule?.Pattern;
        if (rule is null || !_tabs.Contains(tab) || tab.Group is not null) return;
        if (_groups.Find(g => g.Name.Equals(rule.Group, StringComparison.CurrentCultureIgnoreCase)) is { } group) AddToGroup([tab], group);
        else Group([tab], rule.Group, rule.Color);
    }

    // ---- Nesting ----

    public bool CanNest(TabViewModel tab) => NestsTabs && GetSiblingAbove(tab) is not null;

    /// <summary>Puts a tab below the one above it.</summary>
    public void Nest(TabViewModel tab)
    {
        if (GetSiblingAbove(tab) is not { } parent) return;
        (tab.ParentId, parent.IsFolded) = (parent.Id, false);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    /// <summary>Puts a tab beside the one it is below.</summary>
    public void Unnest(TabViewModel tab)
    {
        if (GetParent(tab) is not { } parent) return;
        tab.ParentId = parent.ParentId;
        // Directly after the branch it leaves.
        var last = _tabs.Where(t => t == parent || IsBelow(t, parent)).Select(_tabs.IndexOf).Max();
        _tabs.Move(_tabs.IndexOf(tab), last);
        Arrange();
        Shell.RequestSessionSave(Context);
    }

    public void ToggleFold(TabViewModel tab)
    {
        tab.IsFolded = !tab.IsFolded;
        ShowStrip();
        Shell.RequestSessionSave(Context);
    }

    public IReadOnlyList<TabViewModel> GetBranch(TabViewModel tab) => [.. _tabs.Where(t => t == tab || IsBelow(t, tab))];

    private TabViewModel? GetParent(TabViewModel tab) => tab.ParentId is { } id ? _tabs.FirstOrDefault(t => t.Id == id) : null;

    private TabViewModel? GetSiblingAbove(TabViewModel tab) =>
        tab.IsPinned ? null : _tabs.Take(_tabs.IndexOf(tab)).LastOrDefault(t => !t.IsPinned && t.ParentId == tab.ParentId && t.Group == tab.Group);

    private TabViewModel GetRoot(TabViewModel tab)
    {
        while (GetParent(tab) is { } parent) tab = parent;
        return tab;
    }

    private bool IsBelow(TabViewModel tab, TabViewModel ancestor)
    {
        for (var parent = GetParent(tab); parent is not null; parent = GetParent(parent))
            if (parent == ancestor) return true;
        return false;
    }

    // ---- Order ----

    private static TabPlace PlaceOf(TabViewModel tab) => new(tab.Id, tab.IsPinned, tab.Group?.Id, tab.ParentId);

    /// <summary>Brings the tabs into a valid order after any change, then shows them.</summary>
    private void Arrange()
    {
        var arranged = TabArrangement.Arrange([.. _tabs.Select(PlaceOf)], NestsTabs);
        var tabs = _tabs.ToDictionary(t => t.Id);
        var places = arranged.ToDictionary(p => p.Id);
        var parents = arranged.Select(p => p.ParentId).OfType<Guid>().ToHashSet();
        for (var i = 0; i < arranged.Count; i++)
        {
            var tab = tabs[arranged[i].Id];
            tab.ParentId = arranged[i].ParentId;
            if (arranged[i].GroupId is null) tab.Group = null;
            tab.Depth = NestsTabs ? TabArrangement.GetDepth(arranged[i], places) : 0;
            tab.HasChildren = NestsTabs && parents.Contains(tab.Id);
            var current = _tabs.IndexOf(tab);
            if (current != i) _tabs.Move(current, i);
        }
        _groups.RemoveAll(g => _tabs.All(t => t.Group != g));
        ShowStrip();
    }

    private void ShowStrip()
    {
        var items = new List<object>();
        TabGroupViewModel? last = null;
        foreach (var tab in _tabs)
        {
            var group = tab.Group;
            if (group is not null && group != last)
            {
                group.Count = _tabs.Count(t => t.Group == group);
                if (!group.IsStacked) items.Add(group);
            }
            last = group;
            tab.StackCount = 0;
            if (group is { IsStacked: true })
            {
                var members = GetMembers(group);
                if (tab != (ActiveTab is { } active && members.Contains(active) ? active : members.MaxBy(t => t.LastActive))) continue;
                tab.StackCount = members.Count;
            }
            // Whatever is folded, the tab in front stays visible.
            else if (tab != ActiveTab && (group is { IsCollapsed: true } || (NestsTabs && HasFoldedAncestor(tab)))) continue;
            items.Add(tab);
        }

        foreach (var gone in _strip.Except(items).ToList()) _strip.Remove(gone);
        for (var i = 0; i < items.Count; i++)
        {
            if (i < _strip.Count && _strip[i] == items[i]) continue;
            var current = _strip.IndexOf(items[i]);
            if (current < 0) _strip.Insert(i, items[i]);
            else _strip.Move(current, i);
        }
    }

    private bool HasFoldedAncestor(TabViewModel tab)
    {
        for (var parent = GetParent(tab); parent is not null; parent = GetParent(parent))
            if (parent.IsFolded) return true;
        return false;
    }
}
