namespace eWeb.Core;

/// <param name="Keyword">Typed before a space to search with this engine once, such as <c>g weather</c>.</param>
/// <param name="SearchUrl">An address containing <c>{query}</c>.</param>
/// <param name="SuggestUrl">An OpenSearch suggestions address containing <c>{query}</c>, or null if the engine offers none.</param>
public sealed record SearchEngine(string Id, string Name, string Keyword, string SearchUrl, string? SuggestUrl = null)
{
    private const string Placeholder = "{query}";

    public static IReadOnlyList<SearchEngine> BuiltIn { get; } =
    [
        new("duckduckgo", "DuckDuckGo", "d", "https://duckduckgo.com/?q={query}", "https://duckduckgo.com/ac/?type=list&q={query}"),
        new("google", "Google", "g", "https://www.google.com/search?q={query}", "https://suggestqueries.google.com/complete/search?client=firefox&q={query}"),
        new("bing", "Bing", "b", "https://www.bing.com/search?q={query}", "https://api.bing.com/osjson.aspx?query={query}"),
        new("brave", "Brave Search", "br", "https://search.brave.com/search?q={query}", "https://search.brave.com/api/suggest?q={query}"),
        new("startpage", "Startpage", "sp", "https://www.startpage.com/do/search?query={query}"),
        new("ecosia", "Ecosia", "e", "https://www.ecosia.org/search?q={query}", "https://ac.ecosia.org/autocomplete?type=list&q={query}"),
    ];

    public Uri Search(string query) => new(SearchUrl.Replace(Placeholder, Uri.EscapeDataString(query)));

    public Uri? Suggest(string query) => SuggestUrl is null ? null : new Uri(SuggestUrl.Replace(Placeholder, Uri.EscapeDataString(query)));

    /// <returns>What is wrong with a custom engine, or null if it can be used.</returns>
    public static string? Validate(string name, string keyword, string searchUrl)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Enter a name.";
        if (string.IsNullOrWhiteSpace(keyword) || keyword.Any(char.IsWhiteSpace) || keyword.StartsWith('@')) return "Enter a keyword without spaces or @.";
        if (!searchUrl.Contains(Placeholder)) return "The address must contain {query} where the search text goes.";
        return Uri.TryCreate(searchUrl.Replace(Placeholder, "x"), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? null : "The address must start with https://.";
    }
}
