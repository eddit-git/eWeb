namespace eWeb.Core;

public interface ISearchEngineStore
{
    /// <summary>Built-in engines followed by the user's own.</summary>
    IReadOnlyList<SearchEngine> All { get; }

    SearchEngine Default { get; }

    event EventHandler? Changed;

    /// <returns>What is wrong with the engine, or null once it is saved.</returns>
    Task<string?> AddAsync(string name, string keyword, string searchUrl);

    Task RemoveAsync(SearchEngine engine);
}
