using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace eWeb.Security;

/// <summary>Opens links such as mailto: in the program Windows has registered for them. Only after the user agreed.</summary>
public static class ExternalPrograms
{
    // Handlers that were used to attack Windows from web pages, and kinds of address that lead to files or back into a browser.
    private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "data", "blob", "javascript", "vbscript", "about", "http", "https", "ftp", "view-source", "res", "shell", "hcp", "mk", "ms-help", "its", "ms-its", "nntp", "afp", "disk", "disks", "ie.http",
        "ms-msdt", "search", "search-ms", "ms-officecmd", "ms-cxh", "ms-cxh-full", "vnd.ms.radio", "ldap", "eweb",
    };

    /// <summary>The name of the program kind in Windows, or null when there is none or eWeb does not allow it.</summary>
    public static string? FindName(Uri address)
    {
        if (Refused.Contains(address.Scheme)) return null;
        using var key = Registry.ClassesRoot.OpenSubKey(address.Scheme);
        // Without this mark Windows would treat the text as the name of a file.
        if (key?.GetValue("URL Protocol") is null) return null;
        var name = (key.GetValue(null) as string ?? "").Trim();
        if (name.StartsWith("URL:", StringComparison.OrdinalIgnoreCase)) name = name[4..].Trim();
        return name.Length > 0 ? name : address.Scheme;
    }

    /// <returns>False when Windows could not open it.</returns>
    public static bool Open(Uri address)
    {
        if (FindName(address) is null) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception) { return false; }
    }
}
