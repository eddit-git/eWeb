using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

/// <summary>Holds only encrypted vault data. Sites excluded from saving are the one thing kept readable.</summary>
public sealed class VaultStore(ProfileDatabase database) : IVaultStore
{
    public Task<StoredVaultKey?> GetKeyAsync() => database.ReadAsync(c =>
        c.Query<(byte[] Key, byte[]? Salt, int Memory, int Passes)>("SELECT KeyData, Salt, MemoryKilobytes, Passes FROM VaultKey")
            .Select(r => new StoredVaultKey(r.Key, r.Salt, r.Memory, r.Passes)).SingleOrDefault());

    public Task SetKeyAsync(StoredVaultKey key) => database.WriteAsync(c =>
    {
        c.Execute("INSERT OR REPLACE INTO VaultKey (Id, KeyData, Salt, MemoryKilobytes, Passes) VALUES (1, @Key, @Salt, @MemoryKilobytes, @Passes)", key);
    });

    public Task<IReadOnlyList<EncryptedItem>> GetItemsAsync() => database.ReadAsync<IReadOnlyList<EncryptedItem>>(c =>
        [.. c.Query<(string Id, byte[] Data)>("SELECT Id, Data FROM PasswordEntries").Select(r => new EncryptedItem(Guid.Parse(r.Id), VaultItemKind.Credential, r.Data)),
         .. c.Query<(string Id, int Kind, byte[] Data)>("SELECT Id, Kind, Data FROM AutofillProfiles").Select(r => new EncryptedItem(Guid.Parse(r.Id), (VaultItemKind)r.Kind, r.Data))]);

    public Task SaveItemsAsync(IReadOnlyList<EncryptedItem> items) => database.WriteAsync(c =>
    {
        c.Execute("INSERT OR REPLACE INTO PasswordEntries (Id, Data) VALUES (@Id, @Data)",
            items.Where(i => i.Kind == VaultItemKind.Credential).Select(i => new { Id = i.Id.ToString("N"), i.Data }));
        c.Execute("INSERT OR REPLACE INTO AutofillProfiles (Id, Kind, Data) VALUES (@Id, @Kind, @Data)",
            items.Where(i => i.Kind != VaultItemKind.Credential).Select(i => new { Id = i.Id.ToString("N"), Kind = (int)i.Kind, i.Data }));
    });

    public Task DeleteItemAsync(Guid id) => database.WriteAsync(c =>
    {
        c.Execute("DELETE FROM PasswordEntries WHERE Id = @id; DELETE FROM AutofillProfiles WHERE Id = @id", new { id = id.ToString("N") });
    });

    public Task<IReadOnlyList<string>> GetExcludedAsync() => database.ReadAsync<IReadOnlyList<string>>(c => [.. c.Query<string>("SELECT Origin FROM VaultExclusions")]);

    public Task SetExcludedAsync(string origin, bool isExcluded) => database.WriteAsync(c =>
    {
        c.Execute(isExcluded ? "INSERT OR IGNORE INTO VaultExclusions (Origin) VALUES (@origin)" : "DELETE FROM VaultExclusions WHERE Origin = @origin", new { origin });
    });

    public Task EraseAsync() => database.WriteAsync(c => { c.Execute("DELETE FROM PasswordEntries; DELETE FROM AutofillProfiles; DELETE FROM VaultKey;"); });
}
