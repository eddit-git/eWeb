using eWeb.Core;
using eWeb.Storage;
using eWeb.Vault;

namespace eWeb.Backup;

/// <summary>Copies of one profile. Cookies, sign-ins and other data that websites stored stay with Chromium and are not part of them.</summary>
public interface IBackupService
{
    /// <summary>Where automatic backups go.</summary>
    string Folder { get; }

    /// <summary>Why the last automatic backup failed, or empty.</summary>
    string Problem { get; }

    /// <summary>What happened to a backup that was to be restored at this start. Null when there was none.</summary>
    bool? Restored { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Makes backups from now on as the settings say.</summary>
    void Start();

    /// <summary>The backups in <see cref="Folder"/>, newest first.</summary>
    Task<IReadOnlyList<BackupInfo>> ListAsync();

    /// <param name="password">
    /// Encrypts the file. Only then can the vault be restored on another PC, and it has to be unlocked.
    /// Without one the vault stays encrypted with the key of this Windows account.
    /// </param>
    /// <exception cref="BackupException"/>
    Task<BackupInfo> CreateAsync(string path, BackupParts parts, string? password, BackupKind kind = BackupKind.Manual);

    /// <summary>Reads what a file says about itself.</summary>
    /// <exception cref="BackupException"/>
    Task<BackupInfo> InspectAsync(string path);

    /// <summary>Checks a backup completely and opens it. Only one can be open at a time.</summary>
    /// <returns>Null when the password is wrong.</returns>
    /// <exception cref="BackupException"/>
    Task<OpenBackup?> OpenAsync(string path, string? password);

    /// <summary>
    /// Keeps a copy of the current state, adds the vault's entries now, and puts everything else in place at the next start.
    /// </summary>
    /// <returns>Whether eWeb has to restart for the rest.</returns>
    /// <exception cref="BackupException"/>
    Task<bool> RestoreAsync(OpenBackup backup, BackupParts parts);

    Task DeleteAsync(BackupInfo backup);
}

/// <summary>A backup that passed all checks, upgraded to the current version of the database.</summary>
public sealed class OpenBackup : IDisposable
{
    private readonly VaultContent? _content;

    internal OpenBackup(BackupInfo info, ProfileDatabase database, VaultContent? content, ProfileVault? vault, IReadOnlyDictionary<BackupParts, int> counts) =>
        (Info, Database, _content, StoredVault, Counts) = (info, database, content, vault, counts);

    public BackupInfo Info { get; }

    /// <summary>How many entries each part has.</summary>
    public IReadOnlyDictionary<BackupParts, int> Counts { get; }

    /// <summary>The vault as it was stored, if the backup has no password of its own. It may have to be unlocked.</summary>
    public IVault? StoredVault { get; }

    internal ProfileDatabase Database { get; }
    internal VaultContent? Content => _content ?? (StoredVault is { IsLocked: false, Problem: "" } vault ? VaultContent.From(vault) : null);

    public void Dispose()
    {
        (StoredVault as IDisposable)?.Dispose();
        Database.Dispose();
    }
}