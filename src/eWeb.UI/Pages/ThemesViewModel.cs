using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>A theme as the list shows it.</summary>
/// <param name="Use">How the theme is in use, or empty.</param>
public sealed record ThemeCard(Theme Theme, bool IsOwn, string Use)
{
    public string Name => Theme.Name;
    public string Window => Theme.Get(ThemeColor.Window);
    public string Page => Theme.Get(ThemeColor.Background);
    public string ActiveTab => Theme.Get(ThemeColor.ActiveTab);
    public string Surface => Theme.Get(ThemeColor.Surface);
    public string Border => Theme.Get(ThemeColor.Border);
    public string Text => Theme.Get(ThemeColor.Text);
    public string Muted => Theme.Get(ThemeColor.MutedText);
    public string Highlight => Theme.Get(ThemeColor.Highlight);
    public Brush Gradient { get; } = CreateGradient(Theme);
    public bool IsUsed => Use.Length > 0;

    private static LinearGradientBrush CreateGradient(Theme theme)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(theme.Get(ThemeColor.GradientStart)), (Color)ColorConverter.ConvertFromString(theme.Get(ThemeColor.GradientEnd)), 0);
        brush.Freeze();
        return brush;
    }
}

/// <summary>One color of the theme being edited.</summary>
public sealed partial class ThemeColorRow(ThemeColorInfo info, ThemesViewModel page) : ObservableObject
{
    public ThemeColor Color => info.Color;
    public string Title => info.Title;

    /// <summary>The color follows another one until it is set.</summary>
    public bool IsInherited => info.Fallback is not null && page.Draft?.Colors.ContainsKey(info.Color) == false;

    public bool CanInherit => info.Fallback is not null && !IsInherited;

    public string Value
    {
        get => page.Draft?.Get(info.Color) ?? "#000000";
        set { if (value != Value) page.Change(t => t.With(info.Color, value)); }
    }

    [RelayCommand] private void Inherit() => page.Change(t => t.With(info.Color, null));

    internal void Refresh() => OnPropertyChanged("");
}

public sealed record ThemeColorGroup(string Title, IReadOnlyList<ThemeColorRow> Rows);

public sealed partial class ThemeNumberRow(ThemeNumberInfo info, ThemesViewModel page) : ObservableObject
{
    public string Title => info.Title;
    public double Minimum => info.Minimum;
    public double Maximum => info.Maximum;
    public double Step => info.Step;

    public double Value
    {
        get => page.Draft?.Get(info.Number) ?? info.Default;
        set { if (Math.Abs(value - Value) > 0.001) page.Change(t => t.With(info.Number, Math.Round(value, 2))); }
    }

    internal void Refresh() => OnPropertyChanged("");
}

/// <summary>eweb://themes: chooses, edits, imports and exports themes. A theme being edited is shown by the whole program.</summary>
public sealed partial class ThemesViewModel : ObservableObject, IDisposable
{
    private const string FileFilter = "eWeb themes|*.eweb-theme.json;*.json";

    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;
    private readonly Appearance _appearance;
    private readonly IDialogs _dialogs;
    private readonly IReadOnlyList<ThemeColorRow> _colors;

    public ThemesViewModel(TabViewModel tab)
    {
        _tab = tab;
        _settings = tab.Context.Settings;
        (_appearance, _dialogs) = tab.Owner is { } window ? (window.Shell.Appearance, window.Shell.Dialogs) : throw new InvalidOperationException("The themes page needs a window.");
        Groups = [.. Theme.ColorParts.GroupBy(p => p.Group).Select(g => new ThemeColorGroup(g.Key, [.. g.Select(p => new ThemeColorRow(p, this))]))];
        _colors = [.. Groups.SelectMany(g => g.Rows)];
        Numbers = [.. Theme.NumberParts.Select(p => new ThemeNumberRow(p, this))];
        _settings.Changed += OnSettingChanged;
        Refresh();
    }

    public IReadOnlyList<ThemeColorGroup> Groups { get; }
    public IReadOnlyList<ThemeNumberRow> Numbers { get; }
    public static IReadOnlyList<string> Fonts { get; } = [Theme.DefaultFont, .. System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Where(n => n != Theme.DefaultFont).Order()];
    public IReadOnlyList<SettingItem> Options { get; private set; } = [];

    [ObservableProperty] public partial IReadOnlyList<ThemeCard> Cards { get; private set; } = [];

    /// <summary>The theme being edited, or null.</summary>
    [ObservableProperty] public partial Theme? Draft { get; private set; }

    public bool IsEditing => Draft is not null;
    public bool UsesTwoThemes => _settings.Get(BrowserSettings.ThemeMode) != ThemeSwitching.Fixed;

    /// <summary>Combinations that are hard to read.</summary>
    public IReadOnlyList<string> Warnings => Draft is { } theme ? GetWarnings(theme) : [];

    public string Name
    {
        get => Draft?.Name ?? "";
        set { if (value.Trim().Length is > 0 and <= 60) Change(t => t with { Name = value.Trim() }); }
    }

    public string Font
    {
        get => Draft?.Font ?? Theme.DefaultFont;
        set { if (value is not null) Change(t => t with { Font = value }); }
    }

    public bool IsDark
    {
        get => Draft?.IsDark ?? true;
        set => Change(t => t with { IsDark = value });
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingChanged;
        if (IsEditing) _appearance.Preview(null);
    }

    internal void Change(Func<Theme, Theme> change)
    {
        if (Draft is null) return;
        Show(change(Draft));
    }

    internal static IReadOnlyList<string> GetWarnings(Theme theme)
    {
        (ThemeColor Text, ThemeColor Surface, double Needed, string What)[] pairs =
        [
            (ThemeColor.Text, ThemeColor.Background, 4.5, "Text on pages"), (ThemeColor.Text, ThemeColor.Surface, 4.5, "Text on cards"), (ThemeColor.Text, ThemeColor.ElevatedSurface, 4.5, "Text on buttons"),
            (ThemeColor.Text, ThemeColor.HoverSurface, 4.5, "Text under the pointer"), (ThemeColor.SecondaryText, ThemeColor.Surface, 4.5, "Secondary text on cards"), (ThemeColor.MutedText, ThemeColor.Surface, 3, "Hints in fields"),
            (ThemeColor.ActiveTabText, ThemeColor.ActiveTab, 4.5, "The title of the active tab"), (ThemeColor.SecondaryText, ThemeColor.Window, 4.5, "Titles of other tabs"), (ThemeColor.OnAccent, ThemeColor.GradientStart, 3, "Text on accents"),
            (ThemeColor.OnAccent, ThemeColor.GradientEnd, 3, "Text on accents"), (ThemeColor.Highlight, ThemeColor.Surface, 3, "Links on cards"), (ThemeColor.Error, ThemeColor.Surface, 3, "Errors on cards"),
        ];
        return [.. pairs.Select(p => (p.What, p.Needed, Contrast: Theme.Contrast(theme.Get(p.Text), theme.Get(p.Surface)))).Where(p => p.Contrast < p.Needed)
            .GroupBy(p => p.What).Select(g => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{g.Key}: contrast {g.Min(p => p.Contrast):0.0}, at least {g.First().Needed:0.0} is easy to read"))];
    }

    [RelayCommand]
    private void Use(ThemeCard card) => _settings.Set(BrowserSettings.Theme, card.Theme.Id);

    [RelayCommand]
    private void UseAsSecond(ThemeCard card) => _settings.Set(BrowserSettings.LightTheme, card.Theme.Id);

    /// <summary>Edits an own theme, or a copy of a built-in one.</summary>
    [RelayCommand]
    private void Edit(ThemeCard card) =>
        Show(card.IsOwn ? card.Theme : card.Theme with { Id = Guid.NewGuid().ToString("N"), Name = GetFreeName(card.Name) });

    [RelayCommand]
    private void Save()
    {
        if (Draft is not { } theme) return;
        Themes.Keep(_settings, theme);
        Show(null);
        // Someone who just made a theme wants to see it.
        if (_appearance.Current.Id != theme.Id) _settings.Set(BrowserSettings.Theme, theme.Id);
    }

    [RelayCommand] private void Cancel() => Show(null);

    [RelayCommand]
    private void Delete(ThemeCard card)
    {
        if (_dialogs.Confirm($"Delete {card.Name}?", "Export it first if you may want it back.", "Delete", isDangerous: true)) Themes.Delete(_settings, card.Theme.Id);
    }

    [RelayCommand]
    private async Task Export(ThemeCard card)
    {
        var name = string.Concat(card.Name.Split(Path.GetInvalidFileNameChars()));
        if (_dialogs.SaveFile("Export theme", $"{name}.eweb-theme.json", FileFilter) is not { } path) return;
        try { await File.WriteAllTextAsync(path, ThemeFile.Write(card.Theme)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Inform("The theme could not be exported", ex.Message); }
    }

    [RelayCommand]
    private async Task Import()
    {
        if (_dialogs.OpenFile("Import theme", FileFilter) is not { } path) return;
        try
        {
            if (new FileInfo(path).Length > 1_000_000) throw new FormatException("This file is too large for a theme.");
            var theme = ThemeFile.Read(await File.ReadAllTextAsync(path));
            if (Themes.GetOwn(_settings).Any(t => t.Id == theme.Id)) theme = theme with { Id = Guid.NewGuid().ToString("N"), Name = GetFreeName(theme.Name) };
            Themes.Keep(_settings, theme);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { _dialogs.Inform("The theme could not be imported", ex.Message); }
    }

    private string GetFreeName(string name)
    {
        var taken = Themes.GetAll(_settings).Select(t => t.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return Enumerable.Range(1, 1000).Select(n => n == 1 ? $"{name} copy" : $"{name} copy {n}").First(n => !taken.Contains(n));
    }

    private void Show(Theme? draft)
    {
        Draft = draft;
        _appearance.Preview(draft);
        foreach (var row in _colors) row.Refresh();
        foreach (var row in Numbers) row.Refresh();
        foreach (var name in new[] { nameof(IsEditing), nameof(Warnings), nameof(Name), nameof(Font), nameof(IsDark) }) OnPropertyChanged(name);
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting.Category == BrowserSettings.Appearance) Refresh();
    }

    private void Refresh()
    {
        var (main, second) = (_settings.Get(BrowserSettings.Theme), _settings.Get(BrowserSettings.LightTheme));
        var own = Themes.GetOwn(_settings).Select(t => t.Id).ToHashSet();
        Cards = [.. Themes.GetAll(_settings).Select(t => new ThemeCard(t, own.Contains(t.Id),
            !UsesTwoThemes ? t.Id == main ? "In use" : "" : t.Id == main && t.Id == second ? "Both themes" : t.Id == main ? "First theme" : t.Id == second ? "Second theme" : ""))];
        Options = [.. new SettingDefinition[] { BrowserSettings.ThemeMode, BrowserSettings.DayStart, BrowserSettings.NightStart, BrowserSettings.PageColors, BrowserSettings.Density, BrowserSettings.Material }
            .Where(s => s != BrowserSettings.DayStart && s != BrowserSettings.NightStart || _settings.Get(BrowserSettings.ThemeMode) == ThemeSwitching.Schedule).Select(s => new SettingItem(s, _tab.Context, _dialogs))];
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(UsesTwoThemes));
    }
}