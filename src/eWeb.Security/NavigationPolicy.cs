namespace eWeb.Security;

/// <summary>Decides which addresses a page may open. Anything not listed is blocked.</summary>
public static class NavigationPolicy
{
    private static readonly HashSet<string> AllowedFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".xhtml", ".svg", ".pdf", ".txt", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".mp4", ".webm", ".mp3", ".wav", ".json", ".xml",
    };

    public static bool IsAllowed(string? address, bool isMainFrame)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) return true;
        if (uri.Scheme == "about") return uri.AbsoluteUri is "about:blank" or "about:srcdoc";
        if (isMainFrame && uri.IsFile && AllowedFileExtensions.Contains(Path.GetExtension(uri.LocalPath))) return true;
        // Sites legitimately embed these, but as a top-level page they are a common phishing disguise.
        return !isMainFrame && uri.Scheme is ("data" or "blob");
    }
}
