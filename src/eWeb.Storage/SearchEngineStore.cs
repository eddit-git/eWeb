using Dapper;
using eWeb.Core;

namespace eWeb.Storage;

public sealed class SearchEngineStore(ProfileDatabase database, ISettingsService settings) : ISearchEngineStore
{
    private IReadOnlyList<SearchEngine>? _all;

    public event EventHandler? Changed;

    public IReadOnlyList<SearchEngine> All => _all ??= Load();

    public SearchEngine Default
    {
        get
        {
            var id = settings.Get(BrowserSettings.DefaultSearchEngine);
            return All.FirstOrDefault(e => e.Id == id) ?? All[0];
        }
    }

    public async Task<string?> AddAsync(string name, string keyword, string searchUrl)
    {
        if (SearchEngine.Validate(name, keyword, searchUrl) is { } problem) return problem;
        if (All.Any(e => e.Keyword.Equals(keyword, StringComparison.OrdinalIgnoreCase))) return "That keyword is already used.";
        await database.WriteAsync(c =>
        {
            c.Execute("INSERT INTO SearchEngines (Id, Name, Keyword, SearchUrl) VALUES (@Id, @name, @keyword, @searchUrl)",
                new { Id = Guid.NewGuid().ToString("N"), name, keyword, searchUrl });
        });
        Reload();
        return null;
    }

    public async Task RemoveAsync(SearchEngine engine)
    {
        await database.WriteAsync(c => { c.Execute("DELETE FROM SearchEngines WHERE Id = @Id", new { engine.Id }); });
        if (settings.Get(BrowserSettings.DefaultSearchEngine) == engine.Id) settings.Reset(BrowserSettings.DefaultSearchEngine);
        Reload();
    }

    private void Reload()
    {
        _all = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<SearchEngine> Load() =>
        [.. SearchEngine.BuiltIn, .. database.ReadAsync(c => c.Query<(string Id, string Name, string Keyword, string SearchUrl, string? SuggestUrl)>(
            "SELECT Id, Name, Keyword, SearchUrl, SuggestUrl FROM SearchEngines ORDER BY Name").Select(r => new SearchEngine(r.Id, r.Name, r.Keyword, r.SearchUrl, r.SuggestUrl)).ToList()).GetAwaiter().GetResult()];
}
