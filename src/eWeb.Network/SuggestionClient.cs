using System.Text.Json;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Reads the OpenSearch suggestions format: <c>["query", ["suggestion", ...], ...]</c>.</summary>
public sealed class SuggestionClient(HttpClient http) : ISuggestionClient
{
    private const int MaxResults = 6;
    private const int MaxResponseBytes = 64 * 1024;
    private const int MaxLength = 200;

    public async Task<IReadOnlyList<string>> GetAsync(SearchEngine engine, string text, CancellationToken cancellationToken)
    {
        if (engine.Suggest(text) is not { } address) return [];
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return [];
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, cancellationToken);
            return Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        // Suggestions are optional. Being offline must not disturb typing.
        catch (HttpRequestException) { return []; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return []; }
    }

    internal static IReadOnlyList<string> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 || root[1].ValueKind != JsonValueKind.Array) return [];
            return [.. root[1].EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
                .Where(s => s.Length is > 0 and <= MaxLength && !s.Any(char.IsControl)).Take(MaxResults)];
        }
        catch (JsonException) { return []; }
    }
}
