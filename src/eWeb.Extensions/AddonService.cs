using System.Security.Cryptography;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Extensions;

/// <summary>The folder with the add-ons that are delivered with eWeb.</summary>
public sealed record BuiltInAddons(string Folder);

/// <summary>
/// Keeps the files of a profile's add-ons and tells Chromium about them. Chromium runs them in its own extension system,
/// with the same isolation and rights as in other browsers.
/// </summary>
public sealed class AddonService(ProfilePaths paths, BuiltInAddons builtIn, IBrowserEngine engine, ISettingsService settings, HttpClient http, StartOptions start, ILogger<AddonService> logger) : IAddonService, IDisposable
{
    private const int MaxCatalogBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private readonly SemaphoreSlim _turn = new(1);
    private List<Entry> _entries = [];
    private IReadOnlyList<CatalogAddon> _builtIn = [];
    private IReadOnlyList<CatalogAddon> _remote = [];
    private IAddonHost? _host;

    public IReadOnlyList<InstalledAddon> Installed { get; private set; } = [];
    public IReadOnlyList<CatalogAddon> Catalog => [.. _builtIn, .. _remote.Where(r => !_builtIn.Any(b => b.Id == r.Id))];
    public event EventHandler? Changed;

    private string Root => Path.Combine(paths.Root, "Addons");
    private string IndexFile => Path.Combine(Root, "addons.json");

    public async Task StartAsync()
    {
        await Task.Run(() =>
        {
            _builtIn = ReadBuiltIn();
            try
            {
                if (File.Exists(IndexFile)) _entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(IndexFile), Json) ?? [];
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { logger.LogError(ex, "The list of add-ons could not be read"); }
            UpdateBuiltIn();
            DeleteLeftovers();
        });
        Show([]);
    }

    public Task RefreshAsync() => TakeTurnAsync(RefreshNowAsync);

    public async Task RefreshCatalogAsync(CancellationToken cancellationToken)
    {
        var address = settings.Get(BrowserSettings.AddonCatalog);
        if (address.Length == 0) _remote = [];
        else
        {
            try
            {
                var bytes = await DownloadAsync(new Uri(address), MaxCatalogBytes, cancellationToken);
                var list = JsonSerializer.Deserialize<RemoteCatalog>(bytes, Json);
                _remote = [.. (list?.Addons ?? []).Where(IsUsable).DistinctBy(a => a.Id).Take(2000)
                    .Select(a => new CatalogAddon(a.Id!, a.Name!, a.Description ?? "", a.Author ?? "", a.Version!, new Uri(new Uri(address), a.Download!).AbsoluteUri, a.Sha256!, IsSecure(a.Homepage) ? a.Homepage! : "", AddonSource.Catalog))
                    .Where(a => IsSecure(a.Location))];
            }
            catch (Exception ex) when (ex is JsonException or HttpRequestException or UriFormatException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { throw new AddonException("The catalogue could not be read. " + ex.Message, ex); }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<AddonPackage> PrepareAsync(CatalogAddon addon, CancellationToken cancellationToken)
    {
        if (addon.Source == AddonSource.BuiltIn) return new(addon.Location, await Task.Run(() => AddonFiles.ReadManifest(addon.Location), cancellationToken), AddonSource.BuiltIn, addon.Id, isTemporary: false);
        byte[] file;
        try { file = await DownloadAsync(new Uri(addon.Location), AddonFiles.MaxBytes, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { throw new AddonException("The add-on could not be downloaded. " + ex.Message, ex); }
        // The catalogue vouches for exactly these bytes, wherever they are stored.
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(addon.Sha256, StringComparison.OrdinalIgnoreCase)) throw new AddonException("The downloaded file is not the one the catalogue describes, so eWeb did not use it.");
        return await Task.Run(() => Unpack(file, AddonSource.Catalog, addon.Id), cancellationToken);
    }

    public Task<AddonPackage> PrepareAsync(string path) => Task.Run(() =>
    {
        if (Directory.Exists(path)) return new AddonPackage(Path.GetFullPath(path), AddonFiles.ReadManifest(path), AddonSource.Folder, "", isTemporary: false);
        try
        {
            if (new FileInfo(path).Length > AddonFiles.MaxBytes) throw new AddonException("This file is too large for an add-on.");
            return Unpack(File.ReadAllBytes(path), AddonSource.File, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new AddonException("The file could not be read. " + ex.Message, ex); }
    });

    public async Task<AddonPackage> PrepareChromeWebStoreAsync(string urlOrId, CancellationToken cancellationToken)
    {
        var id = ExtractChromeWebStoreId(urlOrId) ?? throw new AddonException("Paste a Chrome Web Store link or a 32-letter extension ID.");
        var version = engine.Info?.ChromiumVersion is { Length: > 0 } v ? v : "132.0.0.0";
        var downloadUrl = new Uri($"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={Uri.EscapeDataString(version)}&acceptformat=crx2,crx3&x=id%3D{id}%26uc");
        byte[] file;
        try { file = await DownloadAsync(downloadUrl, AddonFiles.MaxBytes, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new AddonException("Could not download this extension from the Chrome Web Store. " + ex.Message, ex);
        }
        if (file.Length == 0) throw new AddonException("Chrome Web Store returned an empty file. Check that the extension ID is valid and supports Manifest V3.");
        return await Task.Run(() => Unpack(file, AddonSource.File, id), cancellationToken);
    }

    internal static string? ExtractChromeWebStoreId(string input)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;
        if (IsExtensionId(text)) return text.ToLowerInvariant();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            foreach (var segment in uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
                if (IsExtensionId(segment)) return segment.ToLowerInvariant();
        }
        return null;

        static bool IsExtensionId(string s) => s.Length == 32 && s.All(c => c is (>= 'a' and <= 'p') or (>= 'A' and <= 'P'));
    }

    public Task InstallAsync(AddonPackage package) => TakeTurnAsync(async () =>
    {
        var earlier = _entries.Find(e => package.Source == AddonSource.Folder ? e.Source == AddonSource.Folder && e.Folder.Equals(package.Folder, StringComparison.OrdinalIgnoreCase) : package.CatalogId.Length > 0 && e.CatalogId == package.CatalogId);
        var entry = earlier ?? new Entry(Guid.NewGuid().ToString("N"), "", package.CatalogId, package.Source, "", false);
        var host = await GetHostAsync();
        if (package.Source != AddonSource.Folder)
        {
            // Chromium derives the add-on's name, and with it the add-on's own data, from this path. An update has to use it again.
            entry = entry with { Folder = Path.Combine(Root, entry.Key), Source = package.Source };
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Root);
                if (earlier is null && package.Source is AddonSource.File or AddonSource.Catalog && !Directory.Exists(entry.Folder))
                {
                    try { Directory.Move(package.Folder, entry.Folder); return; }
                    catch (IOException) { }
                }
                AddonFiles.Copy(package.Folder, entry.Folder);
            });
        }
        else entry = entry with { Folder = package.Folder };
        try
        {
            var added = await host.AddAsync(entry.Folder);
            entry = entry with { EngineId = added.Id };
        }
        catch when (earlier is null && package.Source != AddonSource.Folder)
        {
            Directory.Delete(entry.Folder, recursive: true);
            throw;
        }
        // An add-on with a key in its manifest keeps its name wherever it is, so this can be another copy of one that is installed.
        _entries.RemoveAll(e => e.Key == entry.Key || e.EngineId == entry.EngineId);
        _entries.Add(entry);
        Save();
        logger.LogInformation("An add-on was installed from {Source}", package.Source);
        await RefreshNowAsync();
    });

    public Task SetEnabledAsync(InstalledAddon addon, bool isEnabled) => TakeTurnAsync(async () =>
    {
        await (await GetHostAsync()).SetEnabledAsync(addon.EngineId, isEnabled);
        await RefreshNowAsync();
    });

    public Task SetPinnedAsync(InstalledAddon addon, bool isPinned) => TakeTurnAsync(async () =>
    {
        var index = _entries.FindIndex(e => e.Key == addon.Key);
        if (index < 0) return;
        _entries[index] = _entries[index] with { IsPinned = isPinned };
        Save();
        await RefreshNowAsync();
    });

    public Task ReloadAsync(InstalledAddon addon) => TakeTurnAsync(async () =>
    {
        AddonFiles.ReadManifest(addon.Folder);
        await (await GetHostAsync()).AddAsync(addon.Folder);
        await RefreshNowAsync();
    });

    public Task RemoveAsync(InstalledAddon addon) => TakeTurnAsync(async () =>
    {
        await (await GetHostAsync()).RemoveAsync(addon.EngineId);
        _entries.RemoveAll(e => e.Key == addon.Key);
        Save();
        if (addon.Source != AddonSource.Folder)
        {
            // Chromium may still be reading. What stays behind is deleted at the next start.
            try { await Task.Run(() => Directory.Delete(addon.Folder, recursive: true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("The files of a removed add-on are still in use"); }
        }
        await RefreshNowAsync();
    });

    public void Dispose()
    {
        _host?.Dispose();
        _turn.Dispose();
    }

    private async Task RefreshNowAsync()
    {
        if (_entries.Count == 0) { Show([]); return; }
        var host = await GetHostAsync();
        var known = (await host.GetAsync()).ToDictionary(a => a.Id);
        // Chromium can lose its list, for example when its settings were damaged. The files are still here.
        foreach (var (entry, index) in _entries.Select((e, i) => (e, i)).ToList())
        {
            if (known.ContainsKey(entry.EngineId) || !Directory.Exists(entry.Folder)) continue;
            try
            {
                var added = await host.AddAsync(entry.Folder);
                known[added.Id] = added;
                _entries[index] = entry with { EngineId = added.Id };
                Save();
            }
            catch (AddonException ex) { logger.LogWarning("An add-on could not be loaded again: {Reason}", ex.Message); }
        }
        Show(known);
    }

    private void Show(Dictionary<string, EngineAddon> known)
    {
        var result = new List<InstalledAddon>();
        foreach (var entry in _entries)
        {
            try { result.Add(new(entry.Key, entry.EngineId, entry.CatalogId, entry.Source, entry.Folder, AddonFiles.ReadManifest(entry.Folder), known.TryGetValue(entry.EngineId, out var addon) && addon.IsEnabled, entry.IsPinned)); }
            catch (AddonException ex)
            {
                // Still listed, so that it can be removed.
                result.Add(new(entry.Key, entry.EngineId, entry.CatalogId, entry.Source, entry.Folder, new(Path.GetFileName(entry.Folder), "", ex.Message, "", [], "", "", ""), false, false));
            }
        }
        Installed = [.. result.OrderBy(a => a.Manifest.Name, StringComparer.OrdinalIgnoreCase)];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<IAddonHost> GetHostAsync()
    {
        if (start.IsSafeMode) throw new AddonException("Add-ons are off in safe mode. Restart eWeb to use them.");
        try { return _host ??= await engine.OpenAddonsAsync(); }
        catch (InvalidOperationException ex) { throw new AddonException("The browser engine is not running.", ex); }
    }

    private async Task TakeTurnAsync(Func<Task> action)
    {
        await _turn.WaitAsync();
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new AddonException("The files of the add-on could not be written. " + ex.Message, ex); }
        catch (InvalidOperationException ex)
        {
            // The engine was restarted, so its part has to be opened again next time.
            _host = null;
            throw new AddonException("The browser engine did not answer. Try again.", ex);
        }
        finally { _turn.Release(); }
    }

    private AddonPackage Unpack(byte[] file, AddonSource source, string catalogId)
    {
        var folder = Path.Combine(Root, "new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            AddonFiles.Unpack(file, folder);
            return new(folder, AddonFiles.ReadManifest(folder), source, catalogId, isTemporary: true);
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    private IReadOnlyList<CatalogAddon> ReadBuiltIn()
    {
        if (!Directory.Exists(builtIn.Folder)) return [];
        var result = new List<CatalogAddon>();
        foreach (var folder in Directory.EnumerateDirectories(builtIn.Folder))
        {
            try
            {
                var manifest = AddonFiles.ReadManifest(folder);
                result.Add(new(Path.GetFileName(folder), manifest.Name, manifest.Description, manifest.Author, manifest.Version, folder, "", "", AddonSource.BuiltIn));
            }
            catch (AddonException ex) { logger.LogError(ex, "A built-in add-on is damaged"); }
        }
        return [.. result.OrderBy(a => a.Name, StringComparer.Ordinal)];
    }

    private void UpdateBuiltIn()
    {
        foreach (var entry in _entries.Where(e => e.Source == AddonSource.BuiltIn))
        {
            if (_builtIn.FirstOrDefault(b => b.Id == entry.CatalogId) is not { } current) continue;
            try
            {
                if (!Directory.Exists(entry.Folder) || AddonFiles.IsNewer(current.Version, AddonFiles.ReadManifest(entry.Folder).Version)) AddonFiles.Copy(current.Location, entry.Folder);
            }
            catch (Exception ex) when (ex is AddonException or IOException or UnauthorizedAccessException) { logger.LogWarning("A built-in add-on could not be updated: {Reason}", ex.Message); }
        }
    }

    private void DeleteLeftovers()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root).Where(f => !_entries.Exists(e => e.Folder.Equals(f, StringComparison.OrdinalIgnoreCase))))
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Leftover add-on files are still in use"); }
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Root);
        AtomicFile.WriteAllText(IndexFile, JsonSerializer.Serialize(_entries, Json));
    }

    private async Task<byte[]> DownloadAsync(Uri address, int limit, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(limit, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private static bool IsUsable(RemoteAddon addon) =>
        addon.Id is { Length: > 0 and <= 80 } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && addon.Name is { Length: > 0 and <= 80 } && addon.Version is { Length: > 0 }
        && addon.Download is { Length: > 0 } && addon.Sha256 is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit) && Uri.TryCreate(addon.Download, UriKind.RelativeOrAbsolute, out _);

    private static bool IsSecure(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private sealed record Entry(string Key, string EngineId, string CatalogId, AddonSource Source, string Folder, bool IsPinned);
    private sealed record RemoteCatalog(IReadOnlyList<RemoteAddon>? Addons);
    private sealed record RemoteAddon(string? Id, string? Name, string? Description, string? Author, string? Version, string? Download, string? Sha256, string? Homepage);
}
