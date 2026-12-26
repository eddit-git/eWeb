using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class TabRuleStore(ProfileDatabase database) : ITabRuleStore
{
    public IReadOnlyList<TabRule> All { get; private set; } = [];

    public event EventHandler? Changed;

    public async Task StartAsync() => All = await database.ReadAsync(Load);

    public Task SetAsync(TabRule rule) => ChangeAsync("INSERT OR REPLACE INTO TabRules (Pattern, GroupName, Color) VALUES (@Pattern, @Group, @Color)", rule);

    public Task DeleteAsync(string pattern) => ChangeAsync("DELETE FROM TabRules WHERE Pattern = @pattern", new { pattern });

    private async Task ChangeAsync(string sql, object values)
    {
        All = await database.WriteAsync(c =>
        {
            c.Execute(sql, values);
            return Load(c);
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static IReadOnlyList<TabRule> Load(Microsoft.Data.Sqlite.SqliteConnection connection) =>
        [.. connection.Query<(string Pattern, string Group, string Color)>("SELECT Pattern, GroupName, Color FROM TabRules ORDER BY Pattern").Select(r => new TabRule(r.Pattern, r.Group, r.Color))];
}
