using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace eWeb.UI.Shell;

/// <summary>
/// Registers eWeb in the current user's Windows registry so it can be chosen as the default browser
/// in Windows Settings, even when running a portable or local build without the installer.
/// </summary>
public static partial class DefaultBrowser
{
    private const string ClientKey = @"Software\Clients\StartMenuInternet\eWeb";
    private const string UrlClassKey = @"Software\Classes\eWebURL";
    private const string HtmlClassKey = @"Software\Classes\eWebHTML";
    private const string RegisteredAppsKey = @"Software\RegisteredApplications";
    private const string UrlProgId = "eWebURL";
    private const string HtmlProgId = "eWebHTML";

    private static readonly string[] FileExtensions = [".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".webp", ".pdf"];

    /// <summary>True when eWeb is registered in Windows as a candidate default browser.</summary>
    public static bool IsRegistered() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\" + RegisteredAppsKey, "eWeb", null) is not null;

    /// <summary>True when Windows routes http or https links to eWeb.</summary>
    public static bool IsDefault() =>
        IsProtocolDefault("https") && IsProtocolDefault("http");

    /// <summary>
    /// Registers the running eWeb executable (or the given path) for http/https links and web file types
    /// under HKEY_CURRENT_USER (no administrator privileges required) and notifies Windows Explorer.
    /// </summary>
    public static bool Register(string? executablePath = null)
    {
        var program = executablePath ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(program) || !File.Exists(program)) return false;

        var openCommand = $"\"{program}\" --open \"%1\"";
        var icon = $"{program},0";

        Set(UrlClassKey, ("", "eWeb address"), ("URL Protocol", ""));
        Set(UrlClassKey + @"\DefaultIcon", ("", icon));
        Set(UrlClassKey + @"\shell\open\command", ("", openCommand));

        Set(HtmlClassKey, ("", "eWeb HTML Document"));
        Set(HtmlClassKey + @"\DefaultIcon", ("", icon));
        Set(HtmlClassKey + @"\shell\open\command", ("", openCommand));

        Set(ClientKey, ("", "eWeb"));
        Set(ClientKey + @"\DefaultIcon", ("", icon));
        Set(ClientKey + @"\shell\open\command", ("", $"\"{program}\""));
        Set(ClientKey + @"\Capabilities",
            ("ApplicationName", "eWeb"),
            ("ApplicationDescription", "A Chromium browser. Your Web. Your Rules."),
            ("ApplicationIcon", icon));
        Set(ClientKey + @"\Capabilities\URLAssociations", ("http", UrlProgId), ("https", UrlProgId));
        Set(ClientKey + @"\Capabilities\FileAssociations", [.. FileExtensions.Select(ext => (ext, (object)HtmlProgId))]);
        Set(ClientKey + @"\Capabilities\StartMenu", ("StartMenuInternet", "eWeb"));
        Set(RegisteredAppsKey, ("eWeb", ClientKey + @"\Capabilities"));

        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        return true;
    }

    /// <summary>Registers eWeb if needed and opens its page in Windows Default Apps settings.</summary>
    public static void OpenWindowsSettings()
    {
        Register();
        using var settings = Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=eWeb") { UseShellExecute = true });
    }

    private static bool IsProtocolDefault(string scheme) =>
        Registry.GetValue($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{scheme}\UserChoice", "ProgId", null) is string progId
        && progId.Equals(UrlProgId, StringComparison.OrdinalIgnoreCase);

    private static void Set(string path, params (string Name, object Value)[] values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        foreach (var (name, value) in values) key.SetValue(name, value);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);
}
