namespace eWeb.Core;

/// <summary>An origin is what browsers mean by "the same site": scheme, host and port, such as https://example.com.</summary>
public static class SiteOrigin
{
    /// <returns>Null for anything that is not a website.</returns>
    public static string? Of(Uri? address) => address is { Scheme: "http" or "https", Host.Length: > 0 }
        ? $"{address.Scheme}://{address.IdnHost.ToLowerInvariant()}{(address.IsDefaultPort ? "" : $":{address.Port}")}" : null;

    /// <summary>Reads what a user typed or imported, where the scheme may be missing.</summary>
    public static string? Parse(string text)
    {
        text = text.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var address) && !address.Host.Contains(' ') ? Of(address) : null;
    }

    /// <summary>The host, with the scheme only where it is a warning.</summary>
    public static string Display(string origin) => origin.StartsWith("https://", StringComparison.Ordinal) ? origin[8..] : origin;
}