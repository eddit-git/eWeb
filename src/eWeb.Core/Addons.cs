namespace eWeb.Core;

/// <summary>What an add-on says about itself in its manifest.json. The texts come from the add-on's author.</summary>
/// <param name="Rights">What it may do, in words for the user. Empty when it may do nothing worth mentioning.</param>
/// <param name="IconFile">Path inside the add-on, or empty.</param>
/// <param name="PopupPage">The page behind its toolbar button, or empty.</param>
public sealed record AddonManifest(string Name, string Version, string Description, string Author, IReadOnlyList<string> Rights, string IconFile, string PopupPage, string OptionsPage);

public enum AddonSource
{
    /// <summary>Written for eWeb and delivered with it.</summary>
    BuiltIn,
    Catalog,

    /// <summary>A ZIP or CRX file the user chose.</summary>
    File,

    /// <summary>A folder the user is developing in. eWeb never changes or deletes it.</summary>
    Folder,
}

/// <param name="Key">eWeb's own name for the installed copy.</param>
/// <param name="EngineId">Chromium's name, which is also the host of the add-on's pages.</param>
/// <param name="CatalogId">Its name in the catalogue, or empty.</param>
public sealed record InstalledAddon(string Key, string EngineId, string CatalogId, AddonSource Source, string Folder, AddonManifest Manifest, bool IsEnabled, bool IsPinned)
{
    public Uri? Popup => Page(Manifest.PopupPage);
    public Uri? Options => Page(Manifest.OptionsPage);

    private Uri? Page(string page) => page.Length > 0 && Uri.TryCreate(new Uri($"chrome-extension://{EngineId}/"), page, out var address) && address.Scheme == "chrome-extension" && address.Host == EngineId ? address : null;
}

/// <summary>An add-on that can be installed.</summary>
/// <param name="Location">A folder for what is delivered with eWeb, otherwise an https address.</param>
/// <param name="Sha256">The hash of the download. Empty for what is delivered with eWeb.</param>
public sealed record CatalogAddon(string Id, string Name, string Description, string Author, string Version, string Location, string Sha256, string Homepage, AddonSource Source);

/// <summary>An unpacked and checked add-on that waits for the user's decision. Disposing it deletes what was not installed.</summary>
public sealed class AddonPackage(string folder, AddonManifest manifest, AddonSource source, string catalogId, bool isTemporary) : IDisposable
{
    public string Folder { get; } = folder;
    public AddonManifest Manifest { get; } = manifest;
    public AddonSource Source { get; } = source;
    public string CatalogId { get; } = catalogId;

    public void Dispose()
    {
        if (isTemporary && System.IO.Directory.Exists(Folder)) System.IO.Directory.Delete(Folder, recursive: true);
    }
}

/// <summary>The add-on cannot be used. The message is meant for the user.</summary>
public sealed class AddonException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The add-ons of one profile.</summary>
public interface IAddonService
{
    IReadOnlyList<InstalledAddon> Installed { get; }
    IReadOnlyList<CatalogAddon> Catalog { get; }

    /// <summary>Raised on the UI thread.</summary>
    event EventHandler? Changed;

    /// <summary>Brings add-ons delivered with eWeb up to date. Runs before the engine starts.</summary>
    Task StartAsync();

    /// <summary>Asks the engine what is installed and turned on.</summary>
    Task RefreshAsync();

    /// <summary>Fetches the catalogue from the address in Settings, if there is one.</summary>
    /// <exception cref="AddonException">It could not be read.</exception>
    Task RefreshCatalogAsync(CancellationToken cancellationToken);

    /// <exception cref="AddonException">The add-on is damaged or cannot work here.</exception>
    Task<AddonPackage> PrepareAsync(CatalogAddon addon, CancellationToken cancellationToken);

    /// <param name="path">A ZIP or CRX file, or a folder.</param>
    /// <exception cref="AddonException">The add-on is damaged or cannot work here.</exception>
    Task<AddonPackage> PrepareAsync(string path);

    /// <summary>Downloads and unpacks an extension from the Chrome Web Store by its URL or 32-character ID.</summary>
    /// <exception cref="AddonException">The ID is invalid, or the add-on could not be downloaded or unpacked.</exception>
    Task<AddonPackage> PrepareChromeWebStoreAsync(string urlOrId, CancellationToken cancellationToken) =>
        throw new AddonException("Chrome Web Store installation is not available.");

    /// <summary>Installs a package, or replaces an earlier version of it.</summary>
    /// <exception cref="AddonException">Chromium refused the add-on.</exception>
    Task InstallAsync(AddonPackage package);

    Task SetEnabledAsync(InstalledAddon addon, bool isEnabled);
    Task SetPinnedAsync(InstalledAddon addon, bool isPinned);

    /// <summary>Loads the files of an add-on again, for its developer.</summary>
    /// <exception cref="AddonException">The files no longer form an add-on.</exception>
    Task ReloadAsync(InstalledAddon addon);

    Task RemoveAsync(InstalledAddon addon);
}

public sealed record EngineAddon(string Id, string Name, bool IsEnabled);

/// <summary>The add-ons as the engine sees them.</summary>
public interface IAddonHost : IDisposable
{
    Task<IReadOnlyList<EngineAddon>> GetAsync();

    /// <exception cref="AddonException">The engine refused the add-on.</exception>
    Task<EngineAddon> AddAsync(string folder);

    Task SetEnabledAsync(string id, bool isEnabled);
    Task RemoveAsync(string id);
}

/// <summary>A page of an add-on in a small window of its own.</summary>
public interface IAddonView : IDisposable
{
    object Element { get; }

    /// <summary>The page wants to open a website.</summary>
    event EventHandler<Uri>? LinkOpened;

    event EventHandler? CloseRequested;

    /// <summary>The size of the content in device-independent pixels, measured after loading.</summary>
    event EventHandler<(double Width, double Height)>? Measured;
}
