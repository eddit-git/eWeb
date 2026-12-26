using System.Text.Json;

namespace eWeb.Core;

/// <summary>Lists of texts under names, as settings store them.</summary>
public static class KeyLists
{
    /// <returns>Null if this is not such a text.</returns>
    public static IReadOnlyDictionary<string, string[]>? Read(string text)
    {
        if (text.Length == 0) return new Dictionary<string, string[]>();
        try { return JsonSerializer.Deserialize<Dictionary<string, string[]>>(text) is { } lists && lists.Values.All(l => l is not null && l.All(v => v is not null)) ? lists : null; }
        catch (JsonException) { return null; }
    }
}