using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class NoteStore(ProfileDatabase database, TimeProvider time) : INoteStore
{
    private List<Note> _notes = [];

    public IReadOnlyList<Note> All => _notes;

    public event EventHandler? Changed;

    public async Task StartAsync() => _notes = await database.ReadAsync(c =>
        c.Query<(long Id, string Text, long ChangedAt)>("SELECT Id, Text, ChangedAt FROM Notes ORDER BY ChangedAt DESC, Id DESC").Select(n => new Note(n.Id, n.Text, DateTimeOffset.FromUnixTimeMilliseconds(n.ChangedAt))).ToList());

    public async Task<Note> AddAsync(string text)
    {
        var now = time.GetUtcNow();
        var id = await database.WriteAsync(c => c.ExecuteScalar<long>("INSERT INTO Notes (Text, ChangedAt) VALUES (@text, @now) RETURNING Id", new { text, now = now.ToUnixTimeMilliseconds() }));
        var note = new Note(id, text, now);
        Keep([note, .. _notes]);
        return note;
    }

    public async Task UpdateAsync(long id, string text)
    {
        var now = time.GetUtcNow();
        if (await database.WriteAsync(c => c.Execute("UPDATE Notes SET Text = @text, ChangedAt = @now WHERE Id = @id", new { id, text, now = now.ToUnixTimeMilliseconds() })) > 0)
            Keep([new Note(id, text, now), .. _notes.Where(n => n.Id != id)]);
    }

    public async Task DeleteAsync(long id)
    {
        await database.WriteAsync(c => c.Execute("DELETE FROM Notes WHERE Id = @id", new { id }));
        Keep([.. _notes.Where(n => n.Id != id)]);
    }

    private void Keep(List<Note> notes)
    {
        _notes = notes;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class SiteLookStore(ProfileDatabase database) : ISiteLookStore
{
    private Dictionary<string, SiteLook> _looks = [];

    public IReadOnlyList<SiteLook> All => [.. _looks.Values.OrderBy(l => l.Host, StringComparer.Ordinal)];

    public event EventHandler? Changed;

    public async Task StartAsync() => _looks = await database.ReadAsync(c =>
        c.Query<(string Host, int Darkness, string Css)>("SELECT Host, IsDark, Css FROM SiteLooks").ToDictionary(l => l.Host, l => new SiteLook(l.Host, (SiteDarkness)l.Darkness, l.Css)));

    public SiteLook? Find(string host) => _looks.GetValueOrDefault(host);

    public async Task SetAsync(SiteLook look)
    {
        if (look.Css.Length > SiteLook.MaxCss) throw new ArgumentException("The rules are too long.", nameof(look));
        await database.WriteAsync(c => look.IsEmpty
            ? c.Execute("DELETE FROM SiteLooks WHERE Host = @Host", look)
            : c.Execute("INSERT OR REPLACE INTO SiteLooks (Host, IsDark, Css) VALUES (@Host, @Darkness, @Css)", look));
        _looks = new(_looks);
        if (look.IsEmpty) _looks.Remove(look.Host);
        else _looks[look.Host] = look;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}