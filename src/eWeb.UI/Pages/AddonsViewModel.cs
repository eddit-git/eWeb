using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>An installed add-on on the page and in the toolbar menu.</summary>
public sealed class AddonRow(InstalledAddon addon, AddonsViewModelBase owner)
{
    public InstalledAddon Addon { get; } = addon;
    public string Name => Addon.Manifest.Name;
    public string Description => Addon.Manifest.Description;
    public string? Icon => Addon.Manifest.IconFile.Length > 0 ? Path.Combine(Addon.Folder, Addon.Manifest.IconFile) : null;
    public bool HasPopup => Addon is { IsEnabled: true, Popup: not null };
    public bool HasOptions => Addon is { IsEnabled: true, Options: not null };
    public bool IsDeveloped => Addon.Source == AddonSource.Folder;

    public string Origin => string.Join("  ·  ", new[]
    {
        Addon.Manifest.Version.Length > 0 ? $"Version {Addon.Manifest.Version}" : "",
        Addon.Source switch { AddonSource.BuiltIn => "Comes with eWeb", AddonSource.Catalog => "From your catalogue", AddonSource.File => "From a file", _ => "From a folder" },
        Addon.Manifest.Author.Length > 0 ? $"by {Addon.Manifest.Author}" : "",
    }.Where(t => t.Length > 0));

    public string Rights => AddonsViewModelBase.Describe(Addon.Manifest);
    public string Details => $"ID {Addon.EngineId}\n{Addon.Folder}";

    public bool IsEnabled
    {
        get => Addon.IsEnabled;
        set { if (value != Addon.IsEnabled) _ = owner.ChangeAsync(service => service.SetEnabledAsync(Addon, value)); }
    }

    public bool IsPinned
    {
        get => Addon.IsPinned;
        set { if (value != Addon.IsPinned) _ = owner.ChangeAsync(service => service.SetPinnedAsync(Addon, value)); }
    }
}

/// <summary>An add-on that can be installed.</summary>
/// <param name="Action">What its button does, or empty when the current version is installed.</param>
public sealed record CatalogRow(CatalogAddon Addon, string Action)
{
    public string? Icon => Addon.Source == AddonSource.BuiltIn && File.Exists(Path.Combine(Addon.Location, "icon.png")) ? Path.Combine(Addon.Location, "icon.png") : null;
    public string Origin => Addon.Source == AddonSource.BuiltIn ? "Comes with eWeb" : $"From your catalogue{(Addon.Author.Length > 0 ? $", by {Addon.Author}" : "")}";
    public bool IsInstalled => Action.Length == 0;
}

/// <summary>What the add-ons page and the toolbar menu have in common.</summary>
public abstract partial class AddonsViewModelBase : ObservableObject
{
    private protected abstract IAddonService Service { get; }

    [ObservableProperty] public partial string Error { get; protected set; } = "";

    internal async Task ChangeAsync(Func<IAddonService, Task> change)
    {
        Error = "";
        try { await change(Service); }
        catch (AddonException ex)
        {
            Error = ex.Message;
            // Switches go back to what is true.
            Refresh();
        }
    }

    internal static string Describe(AddonManifest manifest) => manifest.Rights.Count == 0 ? "It asks for no special rights." : "It can:\n" + string.Join("\n", manifest.Rights.Select(r => "•  " + r));

    protected abstract void Refresh();
}

/// <summary>eweb://extensions: what is installed, and what can be.</summary>
public sealed partial class AddonsViewModel : AddonsViewModelBase, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly CancellationTokenSource _closed = new();

    public AddonsViewModel(TabViewModel tab)
    {
        _tab = tab;
        Service.Changed += OnChanged;
        tab.Context.Settings.Changed += OnSettingChanged;
        Refresh();
        _ = LoadAsync();
    }

    private protected override IAddonService Service => _tab.Context.Addons;

    [ObservableProperty] public partial IReadOnlyList<AddonRow> Installed { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<CatalogRow> Catalog { get; private set; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string StoreUrl { get; set; } = "";
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial string CatalogText { get; private set; } = "";
    [ObservableProperty] public partial string CatalogError { get; private set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; private set; }

    public bool IsDeveloperMode => _tab.Context.Settings.Get(BrowserSettings.AddonDeveloperMode);

    public void Dispose()
    {
        _closed.Cancel();
        Service.Changed -= OnChanged;
        _tab.Context.Settings.Changed -= OnSettingChanged;
    }

    [RelayCommand]
    private Task Install(CatalogRow row) => AddAsync(() => Service.PrepareAsync(row.Addon, _closed.Token));

    [RelayCommand]
    private async Task InstallFromStore()
    {
        var input = StoreUrl.Trim();
        if (input.Length == 0) return;
        await AddAsync(() => Service.PrepareChromeWebStoreAsync(input, _closed.Token));
        if (Error.Length == 0) StoreUrl = "";
    }

    [RelayCommand]
    private Task InstallFile() =>
        _tab.Owner!.Shell.Dialogs.OpenFile("Choose an add-on", "Add-ons|*.zip;*.crx") is { } path ? AddAsync(() => Service.PrepareAsync(path)) : Task.CompletedTask;

    [RelayCommand]
    private Task InstallFolder() =>
        _tab.Owner!.Shell.Dialogs.OpenFolder("Choose the folder with manifest.json") is { } path ? AddAsync(() => Service.PrepareAsync(path)) : Task.CompletedTask;

    [RelayCommand]
    private Task Reload(AddonRow row) => ChangeAsync(service => service.ReloadAsync(row.Addon));

    [RelayCommand]
    private Task Remove(AddonRow row) =>
        _tab.Owner!.Shell.Dialogs.Confirm($"Remove {row.Name}?", row.IsDeveloped ? "Its settings are deleted. Your folder stays as it is." : "The add-on and its settings are deleted.", "Remove", isDangerous: true)
            ? ChangeAsync(service => service.RemoveAsync(row.Addon)) : Task.CompletedTask;

    [RelayCommand] private void OpenOptions(AddonRow row) => _tab.Owner?.ShowAddonPage(row.Addon, isOptions: true);
    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.AddonCatalog);

    partial void OnQueryChanged(string value) => Refresh();

    private async Task LoadAsync()
    {
        await ChangeAsync(service => service.RefreshAsync());
        await LoadCatalogAsync();
    }

    private async Task LoadCatalogAsync()
    {
        CatalogError = "";
        try { await Service.RefreshCatalogAsync(_closed.Token); }
        catch (AddonException ex) { CatalogError = ex.Message; }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return; }
    }

    private async Task AddAsync(Func<Task<AddonPackage>> prepare)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await ChangeAsync(async service =>
            {
                using var package = await prepare();
                if (_closed.IsCancellationRequested) return;
                var manifest = package.Manifest;
                var isUpdate = package.CatalogId.Length > 0 && service.Installed.Any(a => a.CatalogId == package.CatalogId);
                // The user decides before Chromium sees any of it.
                if (!_tab.Owner!.Shell.Dialogs.Confirm($"{(isUpdate ? "Update" : "Add")} {manifest.Name}?", $"{Describe(manifest)}\n\nVersion {manifest.Version}. It does not run in private windows.", isUpdate ? "Update" : "Add")) return;
                await service.InstallAsync(package);
            });
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return; }
        finally { IsBusy = false; }
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.AddonDeveloperMode) OnPropertyChanged(nameof(IsDeveloperMode));
        if (setting == BrowserSettings.AddonCatalog) _ = LoadCatalogAsync();
    }

    protected override void Refresh()
    {
        var query = Query.Trim();
        bool Fits(string name, string description) => query.Length == 0 || name.Contains(query, StringComparison.OrdinalIgnoreCase) || description.Contains(query, StringComparison.OrdinalIgnoreCase);
        Installed = [.. Service.Installed.Where(a => Fits(a.Manifest.Name, a.Manifest.Description)).Select(a => new AddonRow(a, this))];
        Catalog = [.. Service.Catalog.Where(a => Fits(a.Name, a.Description)).Select(a => new CatalogRow(a, Service.Installed.FirstOrDefault(i => i.CatalogId == a.Id) is not { } installed ? "Add" : installed.Manifest.Version == a.Version ? "" : "Update"))];
        EmptyText = Installed.Count > 0 ? "" : query.Length > 0 ? "Nothing found." : "No add-ons yet. Add one from the catalogue below.";
        CatalogText = Catalog.Count > 0 ? "" : "Nothing found.";
    }
}

/// <summary>The add-ons button in the toolbar, with its menu and the pinned add-ons.</summary>
public sealed partial class AddonMenuViewModel : AddonsViewModelBase, IDisposable
{
    private readonly BrowserWindowViewModel _window;

    public AddonMenuViewModel(BrowserWindowViewModel window)
    {
        _window = window;
        Service.Changed += OnChanged;
        Refresh();
    }

    private protected override IAddonService Service => _window.Context.Addons;

    [ObservableProperty] public partial IReadOnlyList<AddonRow> Items { get; private set; } = [];

    /// <summary>Add-ons with a button of their own.</summary>
    [ObservableProperty] public partial IReadOnlyList<AddonRow> Pinned { get; private set; } = [];

    public string Summary => _window.IsPrivate ? "Add-ons do not run in private windows." : Items.Count == 0 ? "No add-ons yet." : "";
    public bool ShowItems => !_window.IsPrivate;

    public void Dispose() => Service.Changed -= OnChanged;

    /// <summary>Opens what is behind the add-on's button, or its place in the list if it has none.</summary>
    public void Open(AddonRow row)
    {
        if (row.HasPopup) _window.ShowAddonPage(row.Addon, isOptions: false);
        else OpenPage();
    }

    [RelayCommand] private void OpenPage() => _window.OpenInternal("extensions");

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    protected override void Refresh()
    {
        Items = _window.IsPrivate ? [] : [.. Service.Installed.Select(a => new AddonRow(a, this))];
        Pinned = [.. Items.Where(i => i.IsPinned && i.Addon.IsEnabled)];
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>Reads a picture from a file without keeping the file open.</summary>
public sealed class FileImage : IValueConverter
{
    public static FileImage Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            image.EndInit();
            image.Freeze();
            return (ImageSource)image;
        }
        // Damaged pictures come in many kinds, and none of them matters here.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException or OverflowException) { return null; }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
