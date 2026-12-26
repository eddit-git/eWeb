using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>eweb://newtab: a page of widgets that the user arranges. Private windows only offer the search.</summary>
public sealed partial class NewTabViewModel : ObservableObject, IDisposable
{
    private const string PictureFilter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff";
    private const int LargestPicture = 2560;

    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;
    private bool _isSaving;
    private int _pictureRequest;

    public NewTabViewModel(TabViewModel tab)
    {
        _tab = tab;
        _settings = tab.Context.Settings;
        Options = [.. new SettingDefinition[] { BrowserSettings.MinimalNewTab, BrowserSettings.NewTabBackground, BrowserSettings.ParticleSpacing, BrowserSettings.NewTabBlur, BrowserSettings.WidgetOpacity }.Select(s => new SettingItem(s, tab.Context))];
        _settings.Changed += OnSettingChanged;
        tab.Context.Workspaces.Changed += OnWorkspacesChanged;
        ShowWidgets();
        Loaded = LoadPictureAsync();
    }

    public bool IsPrivate => _tab.IsPrivate;
    public string SearchHint => $"Search with {_tab.Context.SearchEngines.Default.Name} or enter an address";
    public ObservableCollection<WidgetViewModel> Widgets { get; } = [];
    public IReadOnlyList<SettingItem> Options { get; }
    public static IReadOnlyList<WidgetInfo> Kinds => Dashboard.Kinds;
    internal IDialogs Dialogs => _tab.Owner?.Shell.Dialogs ?? throw new InvalidOperationException("The page is not in a window.");
    internal IReadOnlyList<DialTile> Tiles => SpeedDial.Read(_settings.Get(BrowserSettings.DialTiles)) ?? [];
    internal Task Loaded { get; private set; }

    public bool HasParticles => _settings.Get(BrowserSettings.NewTabBackground) == NewTabBackground.Particles;
    public double ParticleSpacing => _settings.Get(BrowserSettings.ParticleSpacing);
    public double WidgetOpacity => _settings.Get(BrowserSettings.WidgetOpacity) / 100.0;
    public double PictureBlur => _settings.Get(BrowserSettings.NewTabBlur);
    public bool HasGradient => _settings.Get(BrowserSettings.NewTabBackground) == NewTabBackground.Gradient;
    public bool HasPicture => _settings.Get(BrowserSettings.NewTabBackground) == NewTabBackground.Picture;
    public string GradientStart { get => _settings.Get(BrowserSettings.GradientStart); set => _settings.Set(BrowserSettings.GradientStart, value); }
    public string GradientEnd { get => _settings.Get(BrowserSettings.GradientEnd); set => _settings.Set(BrowserSettings.GradientEnd, value); }

    public Brush? Gradient
    {
        get
        {
            if (!HasGradient) return null;
            var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(GradientStart), (Color)ColorConverter.ConvertFromString(GradientEnd), 45);
            brush.Freeze();
            return brush;
        }
    }

    [ObservableProperty] public partial ImageSource? Picture { get; private set; }
    [ObservableProperty] public partial string PictureText { get; private set; } = "";
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial bool IsEditing { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] public partial WidgetViewModel? Selected { get; set; }
    public bool HasSelection => Selected is { Options.Count: > 0 };
    public bool CanEdit => !IsPrivate;

    public static string GetGreeting(int hour) => hour switch
    {
        < 5 => "Good night", < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening",
    };

    internal static string? CheckName(string text) => text.Trim().Length is 0 or > 60 ? "Use 1 to 60 characters." : null;

    public void Dispose()
    {
        _settings.Changed -= OnSettingChanged;
        _tab.Context.Workspaces.Changed -= OnWorkspacesChanged;
        foreach (var widget in Widgets) widget.Dispose();
        Widgets.Clear();
    }

    [RelayCommand]
    private void Search()
    {
        var engines = _tab.Context.SearchEngines;
        if (AddressParser.Resolve(Query, engines.All, engines.Default) is { } address) _tab.Open(address);
    }

    internal void Tick()
    {
        foreach (var widget in Widgets) if (widget.Ticks) widget.Tick();
    }

    // ---- Editing ----

    partial void OnIsEditingChanged(bool value)
    {
        foreach (var widget in Widgets) widget.ShowBlank();
    }

    [RelayCommand]
    private void Edit()
    {
        // The minimal page has nothing to arrange.
        if (_settings.Get(BrowserSettings.MinimalNewTab)) _settings.Set(BrowserSettings.MinimalNewTab, false);
        IsEditing = true;
    }

    [RelayCommand]
    private void Done()
    {
        IsEditing = false;
        Selected = null;
    }

    [RelayCommand]
    private void Add(WidgetInfo info)
    {
        var known = Current.Select(w => w.Id).ToHashSet();
        if (info.Kind == WidgetKind.Weather)
        {
            if (!Dialogs.Confirm("Add the weather?", "eWeb then asks open-meteo.com for the weather whenever a new tab shows it. That service learns the place you choose and the internet address of this PC. No account and no cookies are used.", "Choose a place")) return;
            if (Dialogs.Ask("Weather", "The name of a town. It is sent to open-meteo.com.", "", "Add", CheckName) is not { } place) return;
            var widgets = Dashboard.Add(Current, WidgetKind.Weather);
            var added = widgets.First(w => Current.All(c => c.Id != w.Id));
            Save([.. widgets.Select(w => w == added ? w.With("place", place.Trim()) : w)]);
        }
        else Save(Dashboard.Add(Current, info.Kind));
        Selected = Widgets.FirstOrDefault(w => !known.Contains(w.Widget.Id));
    }

    [RelayCommand]
    public void Remove(WidgetViewModel widget)
    {
        if (Selected == widget) Selected = null;
        Save([.. Current.Where(w => w.Id != widget.Widget.Id)]);
    }

    [RelayCommand]
    private void Reset()
    {
        if (Dialogs.Confirm("Go back to the first arrangement?", "Widgets you added are removed. The speed dial and your notes are kept.", "Go back")) _settings.Reset(BrowserSettings.Widgets);
    }

    /// <summary>Moves or resizes a widget, or changes its options.</summary>
    public void Change(Widget widget) => Save(Dashboard.Place(Current, widget));

    [RelayCommand]
    private void ChoosePicture()
    {
        if (Dialogs.OpenFile("Choose a picture", PictureFilter) is not { } path) return;
        _settings.Set(BrowserSettings.NewTabPicture, path);
        _settings.Set(BrowserSettings.NewTabBackground, NewTabBackground.Picture);
    }

    internal void SaveTiles(IReadOnlyList<DialTile> tiles)
    {
        var text = SpeedDial.Write(tiles);
        if (SpeedDial.Read(text) is null) Dialogs.Inform("The speed dial is full", "Remove something first.");
        else _settings.Set(BrowserSettings.DialTiles, text);
    }

    internal void RenameTile(DialTile tile)
    {
        if (Dialogs.Ask("Name of the tile", "", tile.Title, "Rename", CheckName) is { } name) SaveTiles(SpeedDial.Replace(Tiles, tile with { Title = name.Trim() }));
    }

    internal void RemoveTile(DialTile tile)
    {
        if (tile.Children.Count == 0 || Dialogs.Confirm($"Remove {tile.Title}?", "The websites in it are removed as well.", "Remove", isDangerous: true)) SaveTiles(SpeedDial.Remove(Tiles, tile.Id));
    }

    /// <summary>Opens everything in a folder.</summary>
    internal void OpenTiles(DialTile folder)
    {
        foreach (var child in folder.Children) _tab.Owner?.NewTab(new Uri(child.Address), activate: false);
    }

    internal void OpenBeside(DialTile tile) => _tab.Owner?.NewTab(new Uri(tile.Address), activate: false);

    private IReadOnlyList<Widget> Current => Dashboard.Read(_settings.Get(BrowserSettings.Widgets)) ?? Dashboard.Default;

    private void Save(IReadOnlyList<Widget> widgets)
    {
        _isSaving = true;
        try { _settings.Set(BrowserSettings.Widgets, Dashboard.Write(widgets)); }
        finally { _isSaving = false; }
        ShowWidgets();
    }

    // ---- Showing ----

    private void ShowWidgets()
    {
        var wanted = IsPrivate || _settings.Get(BrowserSettings.MinimalNewTab) ? Dashboard.Minimal : Current;
        foreach (var old in Widgets.Where(w => wanted.All(n => n.Id != w.Widget.Id || n.Kind != w.Widget.Kind)).ToList())
        {
            Widgets.Remove(old);
            old.Dispose();
        }
        foreach (var widget in wanted)
        {
            if (Widgets.FirstOrDefault(w => w.Widget.Id == widget.Id) is { } shown) shown.Use(Equal(shown.Widget.Options, widget.Options) ? widget with { Options = shown.Widget.Options } : widget);
            else Widgets.Add(new WidgetViewModel(widget, this, _tab));
        }
        // The order of the keyboard follows the order on the page.
        for (var i = 0; i < wanted.Count; i++)
        {
            var from = Widgets.IndexOf(Widgets.First(w => w.Widget.Id == wanted[i].Id));
            if (from != i) Widgets.Move(from, i);
        }
        ArrangementChanged?.Invoke(this, EventArgs.Empty);

        static bool Equal(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var value) && value == p.Value);
    }

    public event EventHandler? ArrangementChanged;

    private void OnWorkspacesChanged(object? sender, EventArgs e)
    {
        foreach (var widget in Widgets.Where(w => w.Widget.Kind == WidgetKind.Workspaces)) widget.Reload();
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.Widgets || setting == BrowserSettings.MinimalNewTab) { if (!_isSaving) ShowWidgets(); }
        else if (setting == BrowserSettings.DialTiles) { foreach (var widget in Widgets.Where(w => w.Widget.Kind == WidgetKind.SpeedDial)) widget.Reload(); }
        else if (setting == BrowserSettings.NewTabPicture || setting == BrowserSettings.NewTabBackground) Loaded = LoadPictureAsync();
        if (setting.Category != BrowserSettings.Appearance) return;
        foreach (var name in new[] { nameof(HasParticles), nameof(ParticleSpacing), nameof(WidgetOpacity), nameof(PictureBlur), nameof(HasGradient), nameof(HasPicture), nameof(Gradient), nameof(GradientStart), nameof(GradientEnd) }) OnPropertyChanged(name);
        foreach (var option in Options) if (option.Definition == setting) option.Refresh();
    }

    private async Task LoadPictureAsync()
    {
        var request = ++_pictureRequest;
        var path = _settings.Get(BrowserSettings.NewTabPicture);
        PictureText = "";
        if (!HasPicture || path.Length == 0) { Picture = null; return; }
        BitmapSource? picture = null;
        try { picture = await Task.Run(() => ReadPicture(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { }
        if (request != _pictureRequest) return;
        Picture = picture;
        if (picture is null) PictureText = "Your picture could not be opened. Choose another one.";
    }

    private static BitmapImage ReadPicture(string path)
    {
        using var file = File.OpenRead(path);
        var size = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var isWide = size.PixelWidth >= size.PixelHeight;
        var longest = Math.Max(size.PixelWidth, size.PixelHeight);
        file.Position = 0;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = file;
        // A photo at full size would take hundreds of megabytes.
        if (longest > LargestPicture) { if (isWide) picture.DecodePixelWidth = LargestPicture; else picture.DecodePixelHeight = LargestPicture; }
        picture.EndInit();
        picture.Freeze();
        return picture;
    }
}