using System.Globalization;

namespace eWeb.Security;

/// <summary>
/// Looks for signs that a file is not what it seems. This judges names and origins only.
/// Looking inside files is left to Windows Security and SmartScreen.
/// </summary>
public static class DownloadSafety
{
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".msix", ".appx", ".msixbundle", ".appxbundle", ".appinstaller", ".com", ".scr", ".pif", ".cpl", ".dll", ".sys", ".ocx",
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".jar", ".jnlp", ".reg", ".inf", ".lnk", ".url", ".scf",
        ".msc", ".gadget", ".chm", ".application", ".library-ms", ".settingcontent-ms", ".docm", ".xlsm", ".pptm", ".xll", ".iso", ".img", ".vhd", ".vhdx", ".one",
    };

    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".mp3", ".mp4", ".avi", ".mkv", ".mov", ".zip", ".rar", ".csv", ".html",
    };

    /// <summary>Whether opening the file can run code.</summary>
    public static bool CanRunCode(string fileName) => Programs.Contains(Path.GetExtension(fileName));

    /// <returns>What to warn about, or null.</returns>
    public static string? Inspect(string fileName, string mimeType, Uri address)
    {
        if (!CanRunCode(fileName)) return null;
        var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(fileName).TrimEnd());
        if (Documents.Contains(inner)) return $"This file calls itself {inner} but is really {Path.GetExtension(fileName)}, which can run code. Discard it unless you are certain.";
        if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            return $"The site calls this file {mimeType}, but it is {Path.GetExtension(fileName)}, which can run code. Discard it unless you are certain.";
        if (address.Scheme == "http" && !address.IsLoopback) return "This kind of file can run code, and it came over a connection that others can change. Keep it only if you can check it another way.";
        return "This kind of file can run code. Keep it only if you trust where it came from.";
    }

    /// <summary>Removes what cannot be part of a file name, including hidden characters that make a name read differently.</summary>
    public static string CleanFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = string.Concat(name.Where(c => !invalid.Contains(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control))).Trim().TrimEnd('.', ' ');
        return clean.Length == 0 ? "download" : clean;
    }
}