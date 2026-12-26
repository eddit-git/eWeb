using System.Security.Cryptography;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Vault;

/// <summary>
/// Every item is encrypted with a random key of this profile. Windows data protection ties that key to the user's
/// Windows account. With a master password the key is first encrypted with one derived from the password, so both are needed.
/// </summary>
public sealed class ProfileVault : IVault, IDisposable
{
    private const string KeyContext = "eWeb Vault key";
    private static readonly byte[] Entropy = "eWeb Vault"u8.ToArray();

    private readonly IVaultStore _store;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ProfileVault> _logger;
    private readonly ITimer _idle;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Lock _gate = new();

    private StoredVaultKey? _stored;
    private byte[]? _key;
    private Dictionary<Guid, object> _items = [];
    private HashSet<string> _excluded = [];

    public ProfileVault(IVaultStore store, ISettingsService settings, TimeProvider time, ILogger<ProfileVault> logger)
    {
        (_store, _settings, _time, _logger) = (store, settings, time, logger);
        _idle = time.CreateTimer(_ => Lock(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        settings.Changed += OnSettingChanged;
    }

    public bool HasMasterPassword => _stored?.Salt is not null;
    public bool IsLocked => HasMasterPassword && _key is null;
    public string Problem { get; private set; } = "";

    public IReadOnlyList<Credential> Credentials => Of<Credential>(c => c.OrderBy(i => HostOf(i.Origin), StringComparer.Ordinal).ThenBy(i => i.UserName, StringComparer.CurrentCultureIgnoreCase));
    public IReadOnlyList<Identity> Identities => Of<Identity>(i => i.OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase));
    public IReadOnlyList<PaymentCard> Cards => Of<PaymentCard>(c => c.OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase));
    public IReadOnlyCollection<string> ExcludedOrigins { get { lock (_gate) return [.. _excluded.Order(StringComparer.Ordinal)]; } }

    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        _stored = await _store.GetKeyAsync();
        _excluded = [.. await _store.GetExcludedAsync()];
        // The key is made with the first saved item, so profiles that never use the vault have none.
        if (_stored is null || HasMasterPassword) return;
        try { await LoadAsync(Unprotect(_stored.Key)); }
        catch (CryptographicException ex) { ReportUnreadable(ex); }
    }

    public async Task<bool> UnlockAsync(string masterPassword)
    {
        if (!IsLocked) return true;
        if (await OpenKeyAsync(masterPassword) is not { } key) return false;
        await LoadAsync(key);
        Touch();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Lock()
    {
        if (!HasMasterPassword) return;
        lock (_gate)
        {
            if (_key is null) return;
            CryptographicOperations.ZeroMemory(_key);
            _key = null;
            _items = [];
        }
        _idle.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Touch()
    {
        var minutes = _settings.Get(BrowserSettings.VaultLockMinutes);
        _idle.Change(HasMasterPassword && _key is not null && minutes > 0 ? TimeSpan.FromMinutes(minutes) : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public async Task<bool> VerifyMasterPasswordAsync(string masterPassword)
    {
        if (!HasMasterPassword || await OpenKeyAsync(masterPassword) is not { } key) return false;
        CryptographicOperations.ZeroMemory(key);
        Touch();
        return true;
    }

    public async Task SetMasterPasswordAsync(string? masterPassword)
    {
        await _busy.WaitAsync();
        try
        {
            var key = await EnsureKeyAsync();
            if (masterPassword is null) _stored = new(Protect(key), null, 0, 0);
            else
            {
                var salt = RandomNumberGenerator.GetBytes(VaultCrypto.SaltSize);
                var outer = await Task.Run(() => VaultCrypto.DeriveKey(masterPassword, salt));
                _stored = new(Protect(VaultCrypto.Encrypt(outer, key, KeyContext)), salt, VaultCrypto.MemoryKilobytes, VaultCrypto.Passes);
                CryptographicOperations.ZeroMemory(outer);
            }
            await _store.SetKeyAsync(_stored);
        }
        finally { _busy.Release(); }
        Touch();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveAsync(params IReadOnlyList<object> items)
    {
        if (items.Count == 0) return;
        await _busy.WaitAsync();
        try
        {
            var key = await EnsureKeyAsync();
            var encrypted = items.Select(item =>
            {
                var (id, kind) = Describe(item);
                var data = JsonSerializer.SerializeToUtf8Bytes(item, item.GetType());
                try { return new EncryptedItem(id, kind, VaultCrypto.Encrypt(key, data, ContextOf(id, kind))); }
                finally { CryptographicOperations.ZeroMemory(data); }
            }).ToList();
            await _store.SaveItemsAsync(encrypted);
            lock (_gate)
                foreach (var item in items) _items[Describe(item).Id] = item;
        }
        finally { _busy.Release(); }
        Touch();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAsync(Guid id)
    {
        await _store.DeleteItemAsync(id);
        lock (_gate) _items.Remove(id);
        Touch();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetExcludedAsync(string origin, bool isExcluded)
    {
        await _store.SetExcludedAsync(origin, isExcluded);
        lock (_gate) _ = isExcluded ? _excluded.Add(origin) : _excluded.Remove(origin);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task EraseAsync()
    {
        await _busy.WaitAsync();
        try
        {
            await _store.EraseAsync();
            lock (_gate)
            {
                if (_key is not null) CryptographicOperations.ZeroMemory(_key);
                (_key, _stored, _items) = (null, null, []);
            }
            Problem = "";
        }
        finally { _busy.Release(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingChanged;
        _idle.Dispose();
        if (_key is not null) CryptographicOperations.ZeroMemory(_key);
    }

    private async Task<byte[]> EnsureKeyAsync()
    {
        if (IsLocked) throw new InvalidOperationException("The vault is locked.");
        // A new key would make everything already stored unreadable for good.
        if (Problem.Length > 0) throw new InvalidOperationException(Problem);
        if (_key is not null) return _key;
        var key = RandomNumberGenerator.GetBytes(VaultCrypto.KeySize);
        _stored = new(Protect(key), null, 0, 0);
        await _store.SetKeyAsync(_stored);
        return _key = key;
    }

    /// <returns>The vault's key, or null when the password is wrong.</returns>
    private async Task<byte[]?> OpenKeyAsync(string masterPassword)
    {
        var stored = _stored!;
        byte[] wrapped;
        try { wrapped = Unprotect(stored.Key); }
        catch (CryptographicException ex) { ReportUnreadable(ex); return null; }
        var outer = await Task.Run(() => VaultCrypto.DeriveKey(masterPassword, stored.Salt!, stored.MemoryKilobytes, stored.Passes));
        try { return VaultCrypto.Decrypt(outer, wrapped, KeyContext); }
        catch (CryptographicException) { return null; }
        finally { CryptographicOperations.ZeroMemory(outer); }
    }

    private async Task LoadAsync(byte[] key)
    {
        Dictionary<Guid, object> items = [];
        foreach (var item in await _store.GetItemsAsync())
        {
            try
            {
                var data = VaultCrypto.Decrypt(key, item.Data, ContextOf(item.Id, item.Kind));
                items[item.Id] = JsonSerializer.Deserialize(data, TypeOf(item.Kind)) ?? throw new JsonException();
                CryptographicOperations.ZeroMemory(data);
            }
            // One damaged item must not hide the others.
            catch (Exception ex) when (ex is CryptographicException or JsonException) { _logger.LogError("A vault item could not be read: {Reason}", ex.GetType().Name); }
        }
        lock (_gate) (_key, _items) = (key, items);
    }

    private void ReportUnreadable(CryptographicException ex)
    {
        _logger.LogError("The vault key could not be opened: {Code}", ex.HResult);
        Problem = "Windows could not open the key of this vault. It was made by another Windows account or on another PC, or the Windows password was reset by an administrator.";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<T> Of<T>(Func<IEnumerable<T>, IEnumerable<T>> sort)
    {
        lock (_gate) return [.. sort(_items.Values.OfType<T>())];
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.VaultLockMinutes) Touch();
    }

    private static byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);

    private static string ContextOf(Guid id, VaultItemKind kind) => $"{kind}/{id:N}";
    private static string HostOf(string origin) => Uri.TryCreate(origin, UriKind.Absolute, out var uri) ? uri.Host : origin;

    private static (Guid Id, VaultItemKind Kind) Describe(object item) => item switch
    {
        Credential c => (c.Id, VaultItemKind.Credential),
        Identity i => (i.Id, VaultItemKind.Identity),
        PaymentCard p => (p.Id, VaultItemKind.PaymentCard),
        _ => throw new ArgumentException($"{item.GetType().Name} is not a vault item.", nameof(item)),
    };

    private static Type TypeOf(VaultItemKind kind) => kind switch
    {
        VaultItemKind.Credential => typeof(Credential), VaultItemKind.Identity => typeof(Identity), _ => typeof(PaymentCard),
    };
}
