using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record LayoutCard(Layout Layout, bool IsOwn, bool IsUsed)
{
    public string Name => Layout.Name;
    public string Description => IsOwn ? "Saved by you" : Layout.Description;
}

/// <summary>A list of the side panel and whether it is shown.</summary>
public sealed partial class SideSectionRow(SideSection section, bool isShown, LayoutViewModel page) : ObservableObject
{
    public SideSection Section => section;
    public string Title => section.Title;
    public string Glyph => section.Glyph;
    public bool IsShown { get => isShown; set => page.Show(this, value); }
}

/// <summary>eweb://layout: where tabs, bars, buttons and panels are. Every change applies at once.</summary>
public sealed partial class LayoutViewModel : ObservableObject, IDisposable
{
    private const string FileFilter = "eWeb layouts|*.eweb-layout.json;*.json";

    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;
    private readonly IDialogs _dialogs;
    private bool _isApplying;

    public LayoutViewModel(TabViewModel tab)
    {
        _tab = tab;
        _settings = tab.Context.Settings;
        _dialogs = tab.Owner?.Shell.Dialogs ?? throw new InvalidOperationException("The layout page needs a window.");
        Options = [.. new SettingDefinition[] { BrowserSettings.TabPosition, BrowserSettings.NestTabs, BrowserSettings.ToolbarPosition, BrowserSettings.BookmarkBar, BrowserSettings.BookmarkBarPosition, BrowserSettings.SidePanelPosition, BrowserSettings.ShowDeveloperBar, BrowserSettings.ShowStatusBar, BrowserSettings.Density }
            .Select(s => new SettingItem(s, tab.Context, _dialogs))];
        _settings.Changed += OnSettingChanged;
        Refresh();
    }

    /// <summary>The same choices as the drawing offers, for the keyboard.</summary>
    public IReadOnlyList<SettingItem> Options { get; }

    public ObservableCollection<ToolbarItem> Toolbar { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<LayoutCard> Cards { get; private set; } = [];
    [ObservableProperty] public partial Layout Current { get; private set; } = Layouts.BuiltIn[0];

    /// <summary>What could be added to the toolbar.</summary>
    [ObservableProperty] public partial IReadOnlyList<ToolbarItem> Unused { get; private set; } = [];

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SideSectionRow> Sections { get; private set; } = [];

    public void Dispose() => _settings.Changed -= OnSettingChanged;

    partial void OnQueryChanged(string value) => ListUnused();

    [RelayCommand]
    private void Use(LayoutCard card) => Apply(() => Layouts.Apply(_settings, card.Layout));

    [RelayCommand] private void Reset() => Apply(() => Layouts.Apply(_settings, Layouts.BuiltIn[0]));

    [RelayCommand]
    private void Save()
    {
        var name = _dialogs.Ask("Save this layout", "A layout with the same name is replaced.", "My layout", "Save", text => text.Trim().Length is 0 or > 60 ? "Use 1 to 60 characters." : Layouts.BuiltIn.Any(l => l.Name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)) ? "eWeb has a layout with this name." : null);
        if (name is not null) Layouts.Keep(_settings, Layouts.Capture(_settings, name.Trim()));
    }

    [RelayCommand]
    private void Delete(LayoutCard card)
    {
        if (_dialogs.Confirm($"Delete {card.Name}?", "The window stays as it is.", "Delete", isDangerous: true)) Layouts.Delete(_settings, card.Name);
    }

    [RelayCommand]
    private async Task Export(LayoutCard? card)
    {
        var layout = card?.Layout ?? Layouts.Capture(_settings, "My layout");
        var name = string.Concat(layout.Name.Split(Path.GetInvalidFileNameChars()));
        if (_dialogs.SaveFile("Export layout", $"{name}.eweb-layout.json", FileFilter) is not { } path) return;
        try { await File.WriteAllTextAsync(path, LayoutFile.Write(layout)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Inform("The layout could not be exported", ex.Message); }
    }

    [RelayCommand]
    private async Task Import()
    {
        if (_dialogs.OpenFile("Import layout", FileFilter) is not { } path) return;
        try
        {
            if (new FileInfo(path).Length > 1_000_000) throw new FormatException("This file is too large for a layout.");
            var layout = LayoutFile.Read(await File.ReadAllTextAsync(path));
            var taken = Cards.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (taken.Contains(layout.Name)) layout = layout with { Name = Enumerable.Range(2, 1000).Select(n => $"{layout.Name} {n}").First(n => !taken.Contains(n)) };
            Layouts.Keep(_settings, layout);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { _dialogs.Inform("The layout could not be imported", ex.Message); }
    }

    /// <summary>A part of the window was dropped at an edge of the drawing.</summary>
    [RelayCommand]
    private void Move((WindowPart Part, WindowEdge Edge) move)
    {
        var isEnd = move.Edge is WindowEdge.Bottom or WindowEdge.Right;
        switch (move.Part)
        {
            case WindowPart.Tabs: _settings.Set(BrowserSettings.TabPosition, move.Edge switch { WindowEdge.Left => TabPosition.Left, WindowEdge.Right => TabPosition.Right, WindowEdge.Bottom => TabPosition.Bottom, _ => TabPosition.Top }); break;
            case WindowPart.Toolbar: _settings.Set(BrowserSettings.ToolbarPosition, isEnd ? EdgePosition.Bottom : EdgePosition.Top); break;
            case WindowPart.Bookmarks: _settings.Set(BrowserSettings.BookmarkBarPosition, isEnd ? EdgePosition.Bottom : EdgePosition.Top); break;
            case WindowPart.SidePanel: _settings.Set(BrowserSettings.SidePanelPosition, isEnd ? PanelSide.Right : PanelSide.Left); break;
        }
    }

    // ---- The toolbar ----

    /// <summary>Puts an item before the one at <paramref name="index"/>, whether it was in the toolbar or not.</summary>
    public void Place(ToolbarItem item, int index)
    {
        var items = Toolbar.ToList();
        var old = items.IndexOf(item);
        if (old >= 0) items.RemoveAt(old);
        if (old >= 0 && old < index) index--;
        items.Insert(Math.Clamp(index, 0, items.Count), item);
        Save(items);
    }

    public void MoveBy(ToolbarItem item, int step)
    {
        var index = Toolbar.IndexOf(item) + step;
        if (index < 0 || index >= Toolbar.Count) return;
        Place(item, step > 0 ? index + 1 : index);
    }

    [RelayCommand] private void Add(ToolbarItem item) => Place(item, Toolbar.ToList().FindIndex(i => i.Id == ToolbarItems.Menu));

    [RelayCommand]
    public void Remove(ToolbarItem item)
    {
        if (!item.IsFixed) Save([.. Toolbar.Where(i => i != item)]);
    }

    private void Save(IReadOnlyList<ToolbarItem> items)
    {
        var value = ToolbarItems.Write(items);
        if (Layouts.IsToolbar(value)) _settings.Set(BrowserSettings.Toolbar, value);
        else _dialogs.Inform("The toolbar is full", "Remove a button first.");
    }

    // ---- The side panel ----

    internal void Show(SideSectionRow row, bool isShown)
    {
        var names = Sections.Where(s => s == row ? isShown : s.IsShown).Select(s => s.Section.Name).ToList();
        // An empty panel could not be used for anything.
        if (names.Count > 0) _settings.Set(BrowserSettings.SideSections, string.Join(',', names));
        else Refresh();
    }

    private void Apply(Action change)
    {
        _isApplying = true;
        try { change(); }
        finally { _isApplying = false; }
        Refresh();
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (!_isApplying && (Layouts.Parts.Contains(setting) || setting == BrowserSettings.OwnLayouts)) Refresh();
    }

    private void Refresh()
    {
        Current = Layouts.Capture(_settings, "");
        Cards = [.. Layouts.BuiltIn.Select(l => new LayoutCard(l, false, Layouts.IsApplied(_settings, l))), .. Layouts.GetOwn(_settings).Select(l => new LayoutCard(l, true, Layouts.IsApplied(_settings, l)))];
        var wanted = ToolbarItems.Parse(_settings.Get(BrowserSettings.Toolbar));
        if (!wanted.SequenceEqual(Toolbar))
        {
            Toolbar.Clear();
            foreach (var item in wanted) Toolbar.Add(item);
        }
        ListUnused();
        foreach (var option in Options) option.Refresh();
        var shown = _settings.Get(BrowserSettings.SideSections).Split(',');
        Sections = [.. SidePanelViewModel.AllSections.Select(s => new SideSectionRow(s, shown.Contains(s.Name), this))];
    }

    private void ListUnused()
    {
        var query = Query.Trim();
        Unused = [.. ToolbarItems.All.Where(i => !Toolbar.Contains(i) && i.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase))];
    }
}