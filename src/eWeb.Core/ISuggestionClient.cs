namespace eWeb.Core;

public interface ISuggestionClient
{
    /// <summary>Asks a search engine for suggestions. Callers must have the user's permission: the text leaves this PC.</summary>
    /// <returns>Suggested searches, or an empty list if the engine offers none or could not be reached.</returns>
    Task<IReadOnlyList<string>> GetAsync(SearchEngine engine, string text, CancellationToken cancellationToken);
}
