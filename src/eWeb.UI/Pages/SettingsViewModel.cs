using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public enum SettingEditor { Toggle, Choice, Text, Number, Folder }

/// <summary>One row on the settings page.</summary>
public sealed partial class SettingItem(SettingDefinition definition, ProfileContext context, IDialogs? dialogs = null) : ObservableObject
{
    public SettingDefinition Definition { get; } = definition;
    public bool IsModified => context.Settings.IsModified(Definition);

    private bool IsTheme => Definition == BrowserSettings.Theme || Definition == BrowserSettings.LightTheme;

    public SettingEditor Editor => Definition == BrowserSettings.DefaultSearchEngine || IsTheme || Definition.Choices.Count > 0 ? SettingEditor.Choice
        : Definition.IsFolder ? SettingEditor.Folder
        : Definition.ValueType == typeof(bool) ? SettingEditor.Toggle
        : Definition.ValueType == typeof(string) ? SettingEditor.Text : SettingEditor.Number;

    public IReadOnlyList<SettingChoice> Choices => Definition == BrowserSettings.DefaultSearchEngine
        ? [.. context.SearchEngines.All.Select(e => new SettingChoice(e.Id, e.Name))]
        : IsTheme ? [.. Themes.GetAll(context.Settings).Select(t => new SettingChoice(t.Id, t.Name))] : Definition.Choices;

    [ObservableProperty] public partial string Error { get; private set; } = "";

    /// <summary>True briefly after a search result led here.</summary>
    [ObservableProperty] public partial bool IsHighlighted { get; set; }

    public object Value
    {
        get => context.Settings.GetValue(Definition);
        set
        {
            if (value is null) return;
            // Sliders report doubles even for whole-number settings.
            if (Definition.ValueType == typeof(int) && value is double number) value = (int)Math.Round(number);
            if (value is true && Definition.Warning.Length > 0 && dialogs?.Confirm($"{Definition.Title}?", Definition.Warning, "Turn it on", isDangerous: true) != true) { OnPropertyChanged(); return; }
            try
            {
                context.Settings.SetValue(Definition, value is string text ? text.Trim() : value);
                Error = "";
            }
            catch (ArgumentException) { Error = "This value cannot be used."; }
        }
    }

    [RelayCommand]
    private void Browse()
    {
        if (dialogs?.OpenFolder(Definition.Title) is not { } folder) return;
        Value = folder;
        Refresh();
    }

    [RelayCommand]
    private void Reset()
    {
        context.Settings.Reset(Definition);
        Error = "";
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(IsModified));
    }
}

public sealed record SettingsCategory(string Name, string Glyph);

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>Every category in display order. One without settings or a panel is left out.</summary>
    private static readonly SettingsCategory[] Order =
    [
        new(BrowserSettings.General, "\uE713"), new(BrowserSettings.Appearance, "\uE790"), new(BrowserSettings.Tabs, "\uE8A9"),
        new(Profiles, "\uE77B"), new(BrowserSettings.Startup, "\uE7E8"), new(BrowserSettings.Search, "\uE721"),
        new(BrowserSettings.Bookmarks, "\uE734"), new(BrowserSettings.Downloads, "\uE896"), new(BrowserSettings.Backup, "\uE8F7"),
        new(BrowserSettings.AddressBar, "\uE774"), new(BrowserSettings.History, "\uE81C"), new(BrowserSettings.Privacy, "\uEA18"),
        new(BrowserSettings.AdBlocking, "\uE8F8"), new(BrowserSettings.TrackerProtection, "\uE7B3"), new(BrowserSettings.Fingerprinting, "\uE928"), new(BrowserSettings.Security, "\uE72E"),
        new(BrowserSettings.Cookies, "\uE8F1"), new(BrowserSettings.SiteStorage, "\uEDA2"), new(BrowserSettings.Passwords, "\uE8D7"), new(BrowserSettings.Autofill, "\uE8AC"), new(BrowserSettings.Permissions, "\uE8FB"),
        new(BrowserSettings.Performance, "\uE9D9"), new(BrowserSettings.Network, "\uE968"), new(BrowserSettings.Addons, "\uEA86"), new(BrowserSettings.Developer, "\uE943"),
        new(BrowserSettings.Input, "\uE92E"), new(BrowserSettings.Languages, "\uE774"), new(BrowserSettings.Accessibility, "\uE776"),
    ];

    private const string Profiles = "Profiles";

    /// <summary>Categories that need more than a list of values.</summary>
    private static readonly Dictionary<string, Func<TabViewModel, object>> Panels = new()
    {
        [Profiles] = tab => new ProfilesPanel(tab),
        [BrowserSettings.Search] = tab => new SearchEnginesPanel(tab.Context),
    };

    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;

    public SettingsViewModel(TabViewModel tab)
    {
        _tab = tab;
        _settings = tab.Context.Settings;
        Categories = [.. Order.Where(c => Panels.ContainsKey(c.Name) || BrowserSettings.All.Any(s => s.Category == c.Name))];
        SelectedCategory = Categories[0];
        _settings.Changed += OnSettingChanged;
    }

    public IReadOnlyList<SettingsCategory> Categories { get; }
    public IReadOnlyList<SettingChoice> Levels { get; } =
        [new(SettingLevel.Basic, "Basic"), new(SettingLevel.Advanced, "Advanced"), new(SettingLevel.Expert, "Expert")];

    [ObservableProperty] public partial SettingsCategory? SelectedCategory { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Heading { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<SettingItem> Items { get; private set; } = [];
    [ObservableProperty] public partial object? Panel { get; private set; }

    /// <summary>How many settings the chosen level hides here.</summary>
    [ObservableProperty] public partial string HiddenNote { get; private set; } = "";

    /// <summary>Opens the page that manages what plain settings cannot.</summary>
    public string? RelatedPage => SelectedCategory?.Name switch
    {
        BrowserSettings.Privacy => "privacy",
        BrowserSettings.AdBlocking or BrowserSettings.TrackerProtection => "shield",
        BrowserSettings.Cookies => "cookies",
        BrowserSettings.SiteStorage => "storage",
        BrowserSettings.Passwords or BrowserSettings.Autofill => "passwords",
        BrowserSettings.Permissions => "permissions",
        BrowserSettings.History => "history",
        BrowserSettings.Bookmarks => "bookmarks",
        BrowserSettings.Input => "shortcuts",
        BrowserSettings.Downloads => "downloads",
        BrowserSettings.Tabs => "tabs",
        BrowserSettings.Appearance => "themes",
        BrowserSettings.Backup => "backup",
        BrowserSettings.Network => "network",
        BrowserSettings.Developer => "flags",
        BrowserSettings.Performance => "performance",
        _ => null,
    };

    public string? RelatedPageTitle => RelatedPage switch
    {
        "privacy" => "Open the privacy dashboard", "shield" => "Manage filter lists, rules and sites",
        "cookies" => "Show cookies by site", "storage" => "Show storage by site", "passwords" => "Open eWeb Vault", "permissions" => "Manage permissions by site",
        "history" => "Open history", "bookmarks" => "Open bookmarks", "downloads" => "Open downloads", "tabs" => "Open tabs, collections and rules", "themes" => "Open the theme studio", "network" => "Open presets and the connection test", "performance" => "Open the task manager", "flags" => "Open experiments", "backup" => "Open backups", _ => null,
    };

    [RelayCommand] private void OpenRelatedPage() => _tab.Owner?.OpenInternal(RelatedPage!);

    public SettingLevel Level
    {
        get => _settings.Get(BrowserSettings.SettingsLevel);
        set => _settings.Set(BrowserSettings.SettingsLevel, value);
    }

    /// <summary>Shows one setting, raising the level if it would be hidden.</summary>
    public void Reveal(SettingDefinition setting)
    {
        Query = "";
        if (setting.Level > Level) Level = setting.Level;
        Select(setting.Category);
        foreach (var item in Items) item.IsHighlighted = item.Definition == setting;
    }

    public void Select(string category) => SelectedCategory = Categories.FirstOrDefault(c => c.Name == category) ?? SelectedCategory;

    public void Dispose()
    {
        _settings.Changed -= OnSettingChanged;
        (Panel as IDisposable)?.Dispose();
    }

    partial void OnSelectedCategoryChanged(SettingsCategory? value)
    {
        if (value is null) return;
        Query = "";
        Refresh();
    }

    partial void OnQueryChanged(string value)
    {
        if (value.Trim().Length > 0) SelectedCategory = null;
        else SelectedCategory ??= Categories[0];
        Refresh();
    }

    private void Refresh()
    {
        var query = Query.Trim();
        // Search covers every level, so nothing seems to be missing.
        var found = query.Length > 0 ? SettingsSearch.Find(query).ToList() : [.. BrowserSettings.All.Where(s => s.Category == SelectedCategory?.Name && !s.IsStructured)];
        var shown = query.Length > 0 ? found : found.Where(s => s.Level <= Level).ToList();
        Heading = query.Length > 0 ? (shown.Count == 0 ? "No settings found" : "Search results") : SelectedCategory?.Name ?? "";
        Items = [.. shown.Select(s => new SettingItem(s, _tab.Context, _tab.Owner?.Shell.Dialogs))];
        OnPropertyChanged(nameof(RelatedPageTitle));
        HiddenNote = found.Count == shown.Count ? "" : $"{found.Count - shown.Count} more at the {found.Max(s => s.Level)} level.";
        (Panel as IDisposable)?.Dispose();
        Panel = query.Length == 0 && SelectedCategory is { } category && Panels.TryGetValue(category.Name, out var create) ? create(_tab) : null;
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.SettingsLevel)
        {
            OnPropertyChanged(nameof(Level));
            Refresh();
        }
        Items.FirstOrDefault(i => i.Definition == setting)?.Refresh();
    }
}
