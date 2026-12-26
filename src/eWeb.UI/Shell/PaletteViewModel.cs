using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;

namespace eWeb.UI.Shell;

public sealed record PaletteItem(string Glyph, string Title, string Detail, Action<BrowserWindowViewModel> Run)
{
    public override string ToString() => Title;
}

/// <summary>Finds and runs any command, open tab or setting by name.</summary>
public sealed partial class PaletteViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private const int MaxItems = 40;

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PaletteItem> Items { get; private set; } = [];

    public void Open(string query = "")
    {
        Query = query;
        Refresh();
        IsOpen = true;
    }

    public void Run(PaletteItem? item)
    {
        IsOpen = false;
        item?.Run(window);
    }

    partial void OnQueryChanged(string value) => Refresh();

    private void Refresh()
    {
        var text = Query.TrimStart();
        var tabsOnly = text.StartsWith("@tabs", StringComparison.OrdinalIgnoreCase);
        if (tabsOnly) text = text[5..];
        text = text.Trim();

        var tabs = window.Shell.Windows.Where(w => w.Context == window.Context && w.IsPrivate == window.IsPrivate)
            .SelectMany(w => w.AllTabs.Select(tab => (w, tab)))
            .Where(p => Matches(p.tab.Title + " " + p.tab.Address.AbsoluteUri, text))
            .Select(p => new PaletteItem("\uE8A9", p.tab.Title, p.tab.Address.Host, _ =>
            {
                p.w.Activate(p.tab);
                p.w.Shell.Activate(p.w);
            }));
        if (tabsOnly) { Items = [.. tabs.Take(MaxItems)]; return; }

        var workspaces = text.Length == 0 || window.IsPrivate ? [] : window.Context.Workspaces.All.Where(w => w.Id != window.Workspace.Id && Matches($"workspace {w.Name}", text))
            .Select(w => new PaletteItem(w.Glyph, w.Name, "Workspace", target => target.OpenWorkspace(w.Id)));
        var commands = BrowserCommands.All.Where(c => c.IsListed && c.CanRun(window) && Matches(c.Title, text))
            .Select(c => new PaletteItem(c.Glyph, c.Title, window.Context.Keys.GetText(c.Id), c.Run));
        // An empty query lists commands only. Tabs and settings would bury them.
        Items = text.Length == 0 ? [.. commands] :
        [
            .. commands.Concat(workspaces).Concat(tabs).Concat(SettingsSearch.Find(text).Select(s => new PaletteItem("\uE713", s.Title, $"Settings, {s.Category}", w => w.OpenSettings(s)))).Take(MaxItems),
        ];
    }

    /// <summary>Every typed word must appear, in any order.</summary>
    internal static bool Matches(string candidate, string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => candidate.Contains(word, StringComparison.CurrentCultureIgnoreCase));
}

public static class SettingsSearch
{
    /// <summary>Settings whose title, category, description or aliases contain every typed word. Title matches come first.</summary>
    public static IEnumerable<SettingDefinition> Find(string text) => BrowserSettings.All
        .Where(s => !s.IsStructured && PaletteViewModel.Matches($"{s.Title} {s.Category} {s.Description} {s.Keywords} {string.Join(' ', s.Choices.Select(c => c.Label))}", text))
        .OrderByDescending(s => s.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase));
}
