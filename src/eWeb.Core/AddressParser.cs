using System.Net;

namespace eWeb.Core;

/// <summary>Turns what a person typed in the address bar into an address.</summary>
public static class AddressParser
{
    /// <returns>The address the text names, or null if it should be searched for instead.</returns>
    public static Uri? Parse(string? input)
    {
        var text = input?.Trim().Trim('"');
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length >= 3 && char.IsLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/') && File.Exists(text))
            return new Uri(Path.GetFullPath(text));
        if (text.Any(char.IsWhiteSpace)) return null;
        if (text.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return new Uri("about:blank");
        if (text.Contains("://", StringComparison.Ordinal))
            return Uri.TryCreate(text, UriKind.Absolute, out var absolute) ? absolute : null;

        return ParseHost(text);
    }

    /// <summary>Resolves text to an address, honouring engine keywords, and falls back to a search.</summary>
    public static Uri? Resolve(string? input, IReadOnlyList<SearchEngine> engines, SearchEngine defaultEngine)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (TryMatchKeyword(text, engines) is (var engine, var query)) return engine.Search(query);
        return Parse(text) ?? defaultEngine.Search(text);
    }

    public static (SearchEngine Engine, string Query)? TryMatchKeyword(string text, IReadOnlyList<SearchEngine> engines)
    {
        var space = text.IndexOf(' ');
        if (space <= 0 || string.IsNullOrWhiteSpace(text[space..])) return null;
        var engine = engines.FirstOrDefault(e => e.Keyword.Equals(text[..space], StringComparison.OrdinalIgnoreCase));
        return engine is null ? null : (engine, text[space..].Trim());
    }

    private static Uri? ParseHost(string text)
    {
        if (text.Contains('@') || !Uri.TryCreate("https://" + text, UriKind.Absolute, out var uri)) return null;

        switch (uri.HostNameType)
        {
            case UriHostNameType.IPv6:
                return WithDefaultScheme(uri, text);
            case UriHostNameType.IPv4:
                // "1.5" also parses as an IP address, so only accept one written out in full.
                return text.Split('/', '?', '#', ':')[0].Count(c => c == '.') == 3 ? WithDefaultScheme(uri, text) : null;
            case UriHostNameType.Dns:
                if (IsLocal(uri)) return WithDefaultScheme(uri, text);
                var lastDot = uri.Host.LastIndexOf('.');
                return lastDot > 0 && uri.Host[(lastDot + 1)..].Any(char.IsLetter) ? uri : null;
            default:
                return null;
        }
    }

    // Local development servers rarely have certificates; everything else defaults to HTTPS.
    private static Uri WithDefaultScheme(Uri https, string text) => IsLocal(https) ? new Uri("http://" + text) : https;

    private static bool IsLocal(Uri uri) =>
        uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
}
