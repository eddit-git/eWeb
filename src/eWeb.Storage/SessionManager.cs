using System.Text.Json;
using Dapper;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Storage;

public sealed class SessionManager(ProfileDatabase database, TimeProvider time, ILogger<SessionManager> logger) : ISessionManager
{
    private const int SnapshotsKept = 20;
    private static readonly TimeSpan SnapshotInterval = TimeSpan.FromHours(1);
    private const string RunningKey = "internal.running";

    public SessionState? Previous { get; private set; }
    public bool PreviousRunCrashed { get; private set; }

    public Task BeginAsync() => database.WriteAsync(c =>
    {
        PreviousRunCrashed = c.ExecuteScalar<int>("SELECT COUNT(*) FROM ApplicationSettings WHERE Key = @RunningKey", new { RunningKey }) > 0;
        c.Execute("INSERT OR IGNORE INTO ApplicationSettings VALUES (@RunningKey, 'true')", new { RunningKey });

        var json = c.ExecuteScalar<string?>("SELECT State FROM Sessions WHERE Kind = 0");
        Previous = json is null ? null : Parse(json);
        if (Previous is null) return;
        // Kept as a snapshot, so the previous session survives even if this run replaces it with something else.
        KeepSnapshot(c);
    });

    public Task SaveCurrentAsync(SessionState state) => database.WriteAsync(c =>
    {
        // In a long run, what was open an hour ago can still be brought back.
        var latest = c.ExecuteScalar<long?>("SELECT MAX(SavedAt) FROM Sessions WHERE Kind = 1");
        if (latest is null || time.GetUtcNow().ToUnixTimeMilliseconds() - latest >= SnapshotInterval.TotalMilliseconds) KeepSnapshot(c);
        c.Execute("DELETE FROM Sessions WHERE Kind = 0");
        Insert(c, SessionKind.Current, "", state);
    });

    public Task EndAsync() => database.WriteAsync(c => { c.Execute("DELETE FROM ApplicationSettings WHERE Key = @RunningKey", new { RunningKey }); });

    public Task<SavedSession> SaveNamedAsync(string name, SessionState state) => database.WriteAsync(c => Insert(c, SessionKind.Named, name, state));

    public Task<SavedSession> SaveCollectionAsync(string name, SessionState state) => database.WriteAsync(c => Insert(c, SessionKind.Collection, name, state));

    public Task<IReadOnlyList<SavedSession>> GetCollectionsAsync() => GetAsync("Kind = 3 ORDER BY Name COLLATE NOCASE, SavedAt");
    public Task<IReadOnlyList<SavedSession>> GetSavedAsync() => GetAsync("Kind IN (1, 2) ORDER BY SavedAt DESC");

    private Task<IReadOnlyList<SavedSession>> GetAsync(string which) => database.ReadAsync<IReadOnlyList<SavedSession>>(c =>
        [.. c.Query<Row>("SELECT * FROM Sessions WHERE " + which)
            .Select(r => (Row: r, State: Parse(r.State))).Where(r => r.State is not null)
            .Select(r => new SavedSession(r.Row.Id, (SessionKind)r.Row.Kind, r.Row.Name, r.Row.SavedAt, r.State!))]);

    public Task DeleteAsync(long id) => database.WriteAsync(c => { c.Execute("DELETE FROM Sessions WHERE Id = @id", new { id }); });

    private static void KeepSnapshot(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        connection.Execute("INSERT INTO Sessions (Kind, Name, SavedAt, State) SELECT 1, '', SavedAt, State FROM Sessions WHERE Kind = 0 AND SavedAt NOT IN (SELECT SavedAt FROM Sessions WHERE Kind = 1)");
        connection.Execute("DELETE FROM Sessions WHERE Kind = 1 AND Id NOT IN (SELECT Id FROM Sessions WHERE Kind = 1 ORDER BY SavedAt DESC LIMIT @SnapshotsKept)", new { SnapshotsKept });
    }

    private SavedSession Insert(Microsoft.Data.Sqlite.SqliteConnection connection, SessionKind kind, string name, SessionState state)
    {
        var now = time.GetUtcNow();
        var id = connection.ExecuteScalar<long>("INSERT INTO Sessions (Kind, Name, SavedAt, State) VALUES (@kind, @name, @now, @json) RETURNING Id",
            new { kind = (int)kind, name, now, json = JsonSerializer.Serialize(state) });
        return new SavedSession(id, kind, name, now, state);
    }

    private SessionState? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<SessionState>(json); }
        catch (JsonException ex)
        {
            logger.LogError(ex, "A saved session could not be read");
            return null;
        }
    }

    private sealed class Row
    {
        public long Id { get; init; }
        public int Kind { get; init; }
        public string Name { get; init; } = "";
        public DateTimeOffset SavedAt { get; init; }
        public string State { get; init; } = "";
    }
}
