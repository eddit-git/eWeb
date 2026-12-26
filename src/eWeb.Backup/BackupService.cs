using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eWeb.Core;
using eWeb.Storage;
using eWeb.Vault;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace eWeb.Backup;

public sealed class BackupService : IBackupService, IDisposable
{
    private const int SafetyKept = 3;
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2), CheckInterval = TimeSpan.FromMinutes(30);

    private readonly Profile _profile;
    private readonly ProfilePaths _paths;
    private readonly ProfileDatabase _database;
    private readonly ISettingsService _settings;
    private readonly IVault _vault;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly ITimer _timer;

    public BackupService(Profile profile, ProfilePaths paths, ProfileDatabase database, ISettingsService settings, IVault vault, TimeProvider time, ILoggerFactory loggers)
    {
        (_profile, _paths, _database, _settings, _vault, _time, _loggers) = (profile, paths, database, settings, vault, time, loggers);
        _logger = loggers.CreateLogger<BackupService>();
        _timer = time.CreateTimer(_ => _ = CheckScheduleAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        settings.Changed += OnSettingChanged;
    }

    public string Folder => _settings.Get(BrowserSettings.BackupFolder) is { Length: > 0 } folder ? folder : _paths.Backups;
    public string Problem { get; private set; } = "";
    public bool? Restored => _database.Restored;
    public event EventHandler? Changed;

    public void Start()
    {
        // A temporary profile is gone when it closes, and so would be its backups.
        if (!_profile.IsTemporary) _timer.Change(FirstCheck, CheckInterval);
    }

    public Task<IReadOnlyList<BackupInfo>> ListAsync() => Task.Run<IReadOnlyList<BackupInfo>>(() =>
    {
        var result = new List<BackupInfo>();
        if (!Directory.Exists(Folder)) return result;
        foreach (var file in Directory.EnumerateFiles(Folder, "*" + BackupFile.Extension))
        {
            try { result.Add(Inspect(file)); }
            // Somebody else's file, or one that is still being written.
            catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException) { _logger.LogWarning("A file in the folder of backups could not be read: {Reason}", ex.Message); }
        }
        return [.. result.OrderByDescending(b => b.MadeAt)];
    });

    public Task<BackupInfo> InspectAsync(string path) => GuardAsync(() => Task.Run(() => Inspect(path)));

    public Task<BackupInfo> CreateAsync(string path, BackupParts parts, string? password, BackupKind kind = BackupKind.Manual) => GuardAsync(() => CreateNowAsync(path, parts, password, kind));

    public Task<OpenBackup?> OpenAsync(string path, string? password) => GuardAsync(() => Task.Run(() => OpenNow(path, password)));

    public Task<bool> RestoreAsync(OpenBackup backup, BackupParts parts) => GuardAsync(async () =>
    {
        parts &= backup.Info.Parts;
        var content = parts.HasFlag(BackupParts.Vault) ? backup.Content ?? throw new BackupException("The vault of this backup is locked.") : null;
        if (content is not null && (_vault.IsLocked || _vault.Problem.Length > 0)) throw new BackupException("Unlock the vault first.");

        await CreateNowAsync(Path.Combine(Folder, NameFor("before restoring")), parts, null, BackupKind.Safety);
        await PruneAsync(BackupKind.Safety, SafetyKept);
        if (content is not null && content.MissingFrom(_vault) is { Count: > 0 } items) await _vault.SaveAsync(items);

        parts &= ~BackupParts.Vault;
        // Nothing may have the file open when it is put in place.
        backup.Dispose();
        if (parts == BackupParts.None)
        {
            Directory.Delete(_paths.Restore, recursive: true);
            return false;
        }
        AtomicFile.WriteAllText(Path.Combine(_paths.Restore, ProfileParts.Mark), ((int)parts).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return true;
    });

    public async Task DeleteAsync(BackupInfo backup)
    {
        await GuardAsync(() => Task.Run(() => { File.Delete(backup.Path); return true; }));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingChanged;
        _timer.Dispose();
        // One that is running still needs the database, which is closed after this.
        _turn.Wait();
        _turn.Dispose();
    }

    /// <summary>Makes an automatic backup if the last one is too old.</summary>
    internal async Task CheckScheduleAsync()
    {
        var period = _settings.Get(BrowserSettings.BackupSchedule) switch { BackupSchedule.Daily => TimeSpan.FromDays(1), BackupSchedule.Weekly => TimeSpan.FromDays(7), _ => (TimeSpan?)null };
        if (period is null || _profile.IsTemporary) return;
        try
        {
            var last = (await ListAsync()).FirstOrDefault(b => b.Kind == BackupKind.Automatic && b.ProfileId == _profile.Id);
            if (last is not null && _time.GetUtcNow() - last.MadeAt < period) return;
            var parts = _settings.Get(BrowserSettings.BackupHistory) ? BackupParts.All : BackupParts.All & ~BackupParts.History;
            await CreateAsync(Path.Combine(Folder, NameFor("automatic")), parts, null, BackupKind.Automatic);
            await PruneAsync(BackupKind.Automatic, _settings.Get(BrowserSettings.BackupsKept));
            Problem = "";
        }
        catch (ObjectDisposedException) { return; }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The automatic backup failed");
            Problem = ex.Message;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<BackupInfo> CreateNowAsync(string path, BackupParts parts, string? password, BackupKind kind)
    {
        if (parts == BackupParts.None) throw new BackupException("Choose at least one part.");
        VaultContent? content = null;
        if (password is not null && parts.HasFlag(BackupParts.Vault))
        {
            if (_vault.IsLocked || _vault.Problem.Length > 0) throw new BackupException("Unlock the vault first, or leave it out of the backup.");
            content = VaultContent.From(_vault);
        }
        await _settings.FlushAsync();
        var copy = Path.Combine(_paths.Root, $"backup-{Guid.NewGuid():N}.tmp");
        try
        {
            await _database.CopyToAsync(copy);
            var header = new BackupFile.Header(_time.GetUtcNow(), _profile.Id, _profile.Name, typeof(BackupService).Assembly.GetName().Version!.ToString(3), parts, kind, "", null, 0, 0);
            await Task.Run(() =>
            {
                using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
                {
                    connection.Open();
                    connection.Execute("PRAGMA journal_mode = DELETE");
                    ProfileParts.Reduce(connection, parts);
                    // The key belongs to this Windows account. The readable entries go into the encrypted file instead.
                    if (content is not null) connection.Execute("DELETE FROM VaultKey; DELETE FROM PasswordEntries; DELETE FROM AutofillProfiles");
                    // Deleted rows would otherwise still be in the file.
                    connection.Execute("VACUUM");
                }
                BackupFile.Write(path, header, copy, content, password);
            });
        }
        finally { File.Delete(copy); }
        _logger.LogInformation("A backup was made: {Kind}, {Parts}", kind, parts);
        Changed?.Invoke(this, EventArgs.Empty);
        return Inspect(path);
    }

    private OpenBackup? OpenNow(string path, string? password)
    {
        var header = BackupFile.Read(path, out var content);
        if (BackupFile.Decrypt(header, content, password) is not { } zip) return null;

        if (Directory.Exists(_paths.Restore)) Directory.Delete(_paths.Restore, recursive: true);
        Directory.CreateDirectory(_paths.Restore);
        var paths = new ProfilePaths(_paths.Restore);
        var vault = BackupFile.Extract(zip, paths.Database);
        RequireOnlyTables(paths.Database);
        ProfileDatabase database;
        // Upgrades a backup of an older version, exactly as it upgrades a profile.
        try { database = new ProfileDatabase(paths, _loggers.CreateLogger<ProfileDatabase>()); }
        catch (InvalidOperationException ex) { throw new BackupException(ex.Message.Replace("profile was last used", "backup was made", StringComparison.Ordinal), ex); }
        try
        {
            if (database.DamagedCopy is not null || !database.ReadAsync(c => ProfileParts.IsComplete(c, header.Parts)).GetAwaiter().GetResult()) throw new BackupException("The database in this backup is damaged.");
            var counts = database.ReadAsync(c => Enum.GetValues<BackupParts>().Where(p => p is not (BackupParts.None or BackupParts.All) && header.Parts.HasFlag(p)).ToDictionary(p => p, p => ProfileParts.Count(c, p))).GetAwaiter().GetResult();
            ProfileVault? stored = null;
            if (vault is not null) counts[BackupParts.Vault] = vault.Credentials.Count + vault.Identities.Count + vault.Cards.Count;
            else if (counts.GetValueOrDefault(BackupParts.Vault) > 0)
            {
                stored = new ProfileVault(new VaultStore(database), _settings, _time, _loggers.CreateLogger<ProfileVault>());
                stored.StartAsync().GetAwaiter().GetResult();
            }
            return new OpenBackup(ToInfo(path, header), database, vault ?? (stored is null ? new VaultContent([], [], []) : null), stored, counts);
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>A file from elsewhere could bring triggers or views that run SQL of their own. eWeb has none.</summary>
    private static void RequireOnlyTables(string database)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();
        connection.Execute("PRAGMA trusted_schema = OFF");
        if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE type NOT IN ('table', 'index') OR sql LIKE 'CREATE VIRTUAL%'") > 0) throw new BackupException("This backup holds things that eWeb did not put there, so it was not opened.");
    }

    private async Task PruneAsync(BackupKind kind, int kept)
    {
        foreach (var old in (await ListAsync()).Where(b => b.Kind == kind && b.ProfileId == _profile.Id).Skip(kept)) File.Delete(old.Path);
    }

    private string NameFor(string what) =>
        $"{string.Concat(_profile.Name.Split(Path.GetInvalidFileNameChars()))} {_time.GetLocalNow():yyyy-MM-dd HH.mm.ss} {what}{BackupFile.Extension}";

    private static BackupInfo Inspect(string path) => ToInfo(path, BackupFile.ReadHeader(path));

    private static BackupInfo ToInfo(string path, BackupFile.Header header) =>
        new(path, new FileInfo(path).Length, header.MadeAt, header.ProfileId, header.ProfileName, header.Version, header.Parts, header.Kind, header.Salt is not null);

    private async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        // Never on the thread of the interface, which waits in Dispose for this to end.
        await _turn.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(action).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException) { throw new BackupException("The file could not be read or written. " + ex.Message, ex); }
        catch (Exception ex) when (ex is SqliteException or JsonException or InvalidDataException or CryptographicException) { throw new BackupException("The database in this backup is damaged.", ex); }
        finally { _turn.Release(); }
    }

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.BackupFolder) Changed?.Invoke(this, EventArgs.Empty);
        else if (setting == BrowserSettings.BackupSchedule) _ = CheckScheduleAsync();
    }
}