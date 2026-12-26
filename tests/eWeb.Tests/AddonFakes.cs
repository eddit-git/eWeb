using eWeb.Core;

namespace eWeb.Tests;

/// <summary>Add-ons kept in a list.</summary>
internal sealed class FakeAddons : IAddonService
{
    public List<InstalledAddon> Items { get; } = [];
    public List<CatalogAddon> Offers { get; } = [];
    public AddonPackage? Package { get; set; }
    public string? Problem { get; set; }

    public IReadOnlyList<InstalledAddon> Installed => Items;
    public IReadOnlyList<CatalogAddon> Catalog => Offers;
    public event EventHandler? Changed;
    public Task StartAsync() => Task.CompletedTask;
    public Task RefreshAsync() => Task.CompletedTask;
    public Task RefreshCatalogAsync(CancellationToken cancellationToken) => Problem is { } problem ? throw new AddonException(problem) : Task.CompletedTask;
    public Task<AddonPackage> PrepareAsync(CatalogAddon addon, CancellationToken cancellationToken) => Prepare();
    public Task<AddonPackage> PrepareAsync(string path) => Prepare();
    public Task ReloadAsync(InstalledAddon addon) => Task.CompletedTask;
    public Task SetEnabledAsync(InstalledAddon addon, bool isEnabled) => Replace(addon, addon with { IsEnabled = isEnabled });
    public Task SetPinnedAsync(InstalledAddon addon, bool isPinned) => Replace(addon, addon with { IsPinned = isPinned });

    public Task InstallAsync(AddonPackage package)
    {
        Items.RemoveAll(i => package.CatalogId.Length > 0 && i.CatalogId == package.CatalogId);
        return Replace(null, new("k", "abcdefghijklmnop", package.CatalogId, package.Source, package.Folder, package.Manifest, true, false));
    }

    public Task RemoveAsync(InstalledAddon addon) => Replace(addon, null);

    private Task<AddonPackage> Prepare() => Problem is { } problem ? throw new AddonException(problem) : Task.FromResult(Package!);

    private Task Replace(InstalledAddon? old, InstalledAddon? current)
    {
        if (Problem is { } problem) throw new AddonException(problem);
        if (old is not null) Items.Remove(old);
        if (current is not null) Items.Add(current);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

/// <summary>Chromium's list of add-ons without Chromium.</summary>
internal sealed class FakeAddonHost : IAddonHost
{
    public Dictionary<string, EngineAddon> Known { get; } = [];
    public bool Refuses { get; set; }

    public Task<IReadOnlyList<EngineAddon>> GetAsync() => Task.FromResult<IReadOnlyList<EngineAddon>>([.. Known.Values]);

    public Task<EngineAddon> AddAsync(string folder)
    {
        if (Refuses) throw new AddonException("refused");
        // Like Chromium, which derives the name from the path.
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder))).ToLowerInvariant()[..32];
        return Task.FromResult(Known[id] = new(id, System.IO.Path.GetFileName(folder), true));
    }

    public Task SetEnabledAsync(string id, bool isEnabled)
    {
        Known[id] = Known[id] with { IsEnabled = isEnabled };
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string id)
    {
        Known.Remove(id);
        return Task.CompletedTask;
    }

    public void Dispose() { }
}