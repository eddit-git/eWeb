namespace eWeb.Core;

/// <param name="Origin">The exact site the password belongs to, such as https://example.com. Never filled anywhere else.</param>
/// <param name="SignsIn">The user asked eWeb to submit the form as well, for this account.</param>
public sealed record Credential(Guid Id, string Origin, string UserName, string Password, string Note, DateTimeOffset ChangedAt, DateTimeOffset? LastUsed = null, bool SignsIn = false)
{
    // Records print every value by default, and this one must never reach a log.
    public override string ToString() => $"Credential {Id}";
}

/// <summary>A name and address for filling forms.</summary>
public sealed record Identity(Guid Id, string Label)
{
    public string FirstName { get; init; } = "";
    public string LastName { get; init; } = "";
    public string Company { get; init; } = "";
    public string Email { get; init; } = "";
    public string Phone { get; init; } = "";
    public string Street { get; init; } = "";
    public string Street2 { get; init; } = "";
    public string City { get; init; } = "";
    public string Region { get; init; } = "";
    public string PostalCode { get; init; } = "";

    /// <summary>Two letters, such as PL.</summary>
    public string Country { get; init; } = "";

    public override string ToString() => $"Identity {Id}";
}

/// <summary>A payment card. Security codes are never asked for or stored.</summary>
public sealed record PaymentCard(Guid Id, string Label, string Holder, string Number, int Month, int Year)
{
    public string LastDigits => Number.Length >= 4 ? Number[^4..] : Number;
    public override string ToString() => $"PaymentCard {Id}";
}

/// <summary>
/// eWeb Vault: passwords, identities and cards of one profile, encrypted on disk.
/// The lists are empty while the vault is locked.
/// </summary>
public interface IVault
{
    /// <summary>True when a master password is set and has not been entered.</summary>
    bool IsLocked { get; }
    bool HasMasterPassword { get; }

    /// <summary>Why the stored data cannot be read on this PC, or empty.</summary>
    string Problem { get; }

    IReadOnlyList<Credential> Credentials { get; }
    IReadOnlyList<Identity> Identities { get; }
    IReadOnlyList<PaymentCard> Cards { get; }

    /// <summary>Sites for which eWeb never offers to save a password.</summary>
    IReadOnlyCollection<string> ExcludedOrigins { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler? Changed;

    Task StartAsync();
    Task<bool> UnlockAsync(string masterPassword);
    void Lock();

    /// <summary>Counts as use, which postpones automatic locking.</summary>
    void Touch();

    Task<bool> VerifyMasterPasswordAsync(string masterPassword);

    /// <summary>Protects the vault with a master password, or only with the Windows account when null. The vault must be unlocked.</summary>
    Task SetMasterPasswordAsync(string? masterPassword);

    /// <summary>Adds an item, or replaces the one with the same id.</summary>
    Task SaveAsync(params IReadOnlyList<object> items);
    Task DeleteAsync(Guid id);
    Task SetExcludedAsync(string origin, bool isExcluded);

    /// <summary>Deletes everything, including the master password. The only way on when it has been forgotten.</summary>
    Task EraseAsync();
}

public enum VaultItemKind { Credential, Identity, PaymentCard }

public sealed record EncryptedItem(Guid Id, VaultItemKind Kind, byte[] Data);

/// <param name="Salt">Of the master password, or null when the key is protected by the Windows account alone.</param>
public sealed record StoredVaultKey(byte[] Key, byte[]? Salt, int MemoryKilobytes, int Passes);

/// <summary>Keeps what <see cref="IVault"/> has already encrypted.</summary>
public interface IVaultStore
{
    Task<StoredVaultKey?> GetKeyAsync();
    Task SetKeyAsync(StoredVaultKey key);
    Task<IReadOnlyList<EncryptedItem>> GetItemsAsync();
    Task SaveItemsAsync(IReadOnlyList<EncryptedItem> items);
    Task DeleteItemAsync(Guid id);
    Task<IReadOnlyList<string>> GetExcludedAsync();
    Task SetExcludedAsync(string origin, bool isExcluded);
    Task EraseAsync();
}

public enum UserVerification
{
    Confirmed,
    Refused,

    /// <summary>Neither Windows Hello nor a PIN is set up.</summary>
    Unavailable,
}

/// <summary>Asks Windows whether the person at the PC is the owner of the account.</summary>
public interface IUserVerifier
{
    Task<UserVerification> VerifyAsync(nint window, string reason);
}

public interface IBreachClient
{
    /// <summary>
    /// How often a password appears in known leaks. Only the first five characters of its SHA-1 hash leave the PC,
    /// which match hundreds of different passwords.
    /// </summary>
    Task<int> CountAsync(string password, CancellationToken cancellationToken);
}
