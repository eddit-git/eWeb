using System.Data;
using Dapper;
using eWeb.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace eWeb.Storage;

/// <summary>
/// The SQLite database of one profile. Readers run in parallel (WAL mode) and writes are queued one at a time.
/// SQLite calls block, so all work is moved off the calling thread.
/// </summary>
public sealed class ProfileDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    // Starts at one, for the database itself, so it can only reach zero once closing has begun.
    private readonly CountdownEvent _users = new(1);
    private bool _closed;

    static ProfileDatabase()
    {
        SqlMapper.RemoveTypeMap(typeof(DateTimeOffset));
        SqlMapper.AddTypeHandler(new UnixMillisecondsHandler());
    }

    public ProfileDatabase(ProfilePaths paths, ILogger<ProfileDatabase> logger)
    {
        Directory.CreateDirectory(paths.Root);
        Path = paths.Database;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path, ForeignKeys = true, DefaultTimeout = 15 }.ToString();

        try { Prepare(); }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26) // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            ReleaseFile();
            DamagedCopy = $"{Path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmss}";
            logger.LogError(ex, "The profile database is damaged. It was set aside and a new one created");
            File.Move(Path, DamagedCopy);
            File.Delete(Path + "-wal");
            File.Delete(Path + "-shm");
            Prepare();
        }
        catch
        {
            ReleaseFile();
            throw;
        }
        ApplyRestore(paths.Restore, logger);
    }

    /// <summary>Whether a backup was put in place at this start. Null when there was none.</summary>
    public bool? Restored { get; private set; }

    /// <summary>Puts a backup in place that the user chose to restore. This happens before anything has been read.</summary>
    private void ApplyRestore(string folder, ILogger logger)
    {
        if (!Directory.Exists(folder)) return;
        var mark = System.IO.Path.Combine(folder, ProfileParts.Mark);
        if (File.Exists(mark))
        {
            try
            {
                using var connection = Open();
                ProfileParts.Replace(connection, System.IO.Path.Combine(folder, "profile.db"), (BackupParts)int.Parse(File.ReadAllText(mark), System.Globalization.CultureInfo.InvariantCulture));
                logger.LogInformation("A backup was restored");
                Restored = true;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or FormatException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "A backup could not be restored. Nothing was changed");
                Restored = false;
            }
            // The connection had checks of references turned off.
            ReleaseFile();
        }
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("The folder of a restored backup is still in use"); }
    }

    public string Path { get; }

    /// <summary>Where a damaged database was moved at startup, or null if it was healthy.</summary>
    public string? DamagedCopy { get; }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, T> read) => Task.Run(() =>
    {
        Enter();
        try
        {
            using var connection = Open();
            return read(connection);
        }
        finally { _users.Signal(); }
    });

    /// <summary>Runs all of <paramref name="write"/> in one transaction.</summary>
    public async Task<T> WriteAsync<T>(Func<SqliteConnection, T> write)
    {
        Enter();
        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    using var connection = Open();
                    using var transaction = connection.BeginTransaction();
                    var result = write(connection);
                    transaction.Commit();
                    return result;
                }).ConfigureAwait(false);
            }
            finally { _writeLock.Release(); }
        }
        finally { _users.Signal(); }
    }

    public Task WriteAsync(Action<SqliteConnection> write) => WriteAsync(connection =>
    {
        write(connection);
        return true;
    });

    /// <summary>Writes a consistent copy that is safe to take while eWeb is running.</summary>
    public Task CopyToAsync(string destination) => ReadAsync(connection =>
    {
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString());
        target.Open();
        connection.BackupDatabase(target);
        return true;
    });

    /// <summary>Waits for work that has already started. Anything later is refused, so the file is free afterwards.</summary>
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _users.Signal();
        _users.Wait();
        using (var connection = Open()) connection.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
        ReleaseFile();
        _writeLock.Dispose();
    }

    private void Enter() => ObjectDisposedException.ThrowIf(!_users.TryAddCount(), this);

    // Pooled connections keep the file open until the pool is cleared.
    private void ReleaseFile() => SqliteConnection.ClearPool(new SqliteConnection(_connectionString));

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Prepare()
    {
        using var connection = Open();
        if (connection.ExecuteScalar<string>("PRAGMA quick_check(1)") != "ok") throw new SqliteException("Integrity check failed", 11);
        connection.Execute("PRAGMA journal_mode = WAL");
        Migrations.Apply(connection);
    }

    private sealed class UnixMillisecondsHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override DateTimeOffset Parse(object value) => DateTimeOffset.FromUnixTimeMilliseconds((long)value);

        public override void SetValue(IDbDataParameter parameter, DateTimeOffset value)
        {
            parameter.DbType = DbType.Int64;
            parameter.Value = value.ToUnixTimeMilliseconds();
        }
    }
}
