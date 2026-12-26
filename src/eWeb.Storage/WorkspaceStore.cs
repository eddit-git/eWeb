using System.Text.Json;
using Dapper;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Storage;

public sealed class WorkspaceStore(ProfileDatabase database, ILogger<WorkspaceStore> logger) : IWorkspaceStore
{
    private readonly Dictionary<long, SessionState> _stored = [];

    public IReadOnlyList<Workspace> All { get; private set; } = [Workspace.Templates[0] with { Id = 1 }];

    public event EventHandler? Changed;

    public async Task StartAsync()
    {
        var rows = await database.ReadAsync(c => c.Query<Row>("SELECT * FROM Workspaces ORDER BY Position, Id").ToList());
        if (rows.Count == 0) return; // Cannot happen, but a browser without a workspace could not open a window.
        All = [.. rows.Select(r => new Workspace(r.Id, r.Name, r.Glyph, r.Color) { BookmarkFolderId = r.BookmarkFolderId, SideSection = r.SideSection, SideWidth = r.SideWidth })];
        foreach (var row in rows.Where(r => r.State is not null))
        {
            try { if (JsonSerializer.Deserialize<SessionState>(row.State!) is { } state) _stored[row.Id] = state; }
            catch (JsonException ex) { logger.LogError(ex, "The tabs of a workspace could not be read"); }
        }
    }

    public Workspace Get(long id) => All.FirstOrDefault(w => w.Id == id) ?? All[0];

    public async Task<Workspace> AddAsync(Workspace workspace)
    {
        var id = await database.WriteAsync(c => c.ExecuteScalar<long>("""
            INSERT INTO Workspaces (Position, Name, Glyph, Color, BookmarkFolderId, SideSection, SideWidth)
            VALUES ((SELECT COALESCE(MAX(Position), 0) + 1 FROM Workspaces), @Name, @Glyph, @Color, @BookmarkFolderId, @SideSection, @SideWidth) RETURNING Id
            """, workspace));
        workspace = workspace with { Id = id };
        Show([.. All, workspace]);
        return workspace;
    }

    public Task UpdateAsync(Workspace workspace)
    {
        // Shown first, because the side panel changes on every click.
        Show([.. All.Select(w => w.Id == workspace.Id ? workspace : w)]);
        return database.WriteAsync(c => { c.Execute("UPDATE Workspaces SET Name = @Name, Glyph = @Glyph, Color = @Color, BookmarkFolderId = @BookmarkFolderId, SideSection = @SideSection, SideWidth = @SideWidth WHERE Id = @Id", workspace); });
    }

    public Task MoveAsync(long id, int index)
    {
        var order = All.ToList();
        if (order.Find(w => w.Id == id) is not { } moved) return Task.CompletedTask;
        order.Remove(moved);
        order.Insert(Math.Clamp(index, 0, order.Count), moved);
        Show(order);
        return database.WriteAsync(c => { c.Execute("UPDATE Workspaces SET Position = @position WHERE Id = @id", order.Select((w, position) => new { id = w.Id, position })); });
    }

    public Task DeleteAsync(long id)
    {
        if (All.Count == 1) throw new InvalidOperationException("The last workspace cannot be deleted.");
        _stored.Remove(id);
        Show([.. All.Where(w => w.Id != id)]);
        return database.WriteAsync(c => { c.Execute("DELETE FROM Workspaces WHERE Id = @id", new { id }); });
    }

    public Task StoreAsync(long id, SessionState state)
    {
        if (All.All(w => w.Id != id)) return Task.CompletedTask;
        _stored[id] = state;
        return WriteStateAsync(id, JsonSerializer.Serialize(state));
    }

    public int CountStored(long id) => _stored.TryGetValue(id, out var state) ? state.Windows.Sum(w => w.Tabs.Count) : 0;

    public SessionState? Take(long id)
    {
        if (_stored.Remove(id, out var state)) _ = WriteStateAsync(id, null);
        return state;
    }

    private void Show(IReadOnlyList<Workspace> workspaces)
    {
        All = workspaces;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Task WriteStateAsync(long id, string? state) => database.WriteAsync(c => { c.Execute("UPDATE Workspaces SET State = @state WHERE Id = @id", new { id, state }); });

    private sealed class Row
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string Glyph { get; init; } = "";
        public string Color { get; init; } = "";
        public long? BookmarkFolderId { get; init; }
        public string SideSection { get; init; } = "";
        public double SideWidth { get; init; }
        public string? State { get; init; }
    }
}
