using System.Text.RegularExpressions;

namespace eWeb.Security;

/// <summary>Reduces addresses to what is safe to write to a log file.</summary>
public static partial class LogRedactor
{
    /// <summary>
    /// Keeps only the scheme. Even a host name is browsing history, and private browsing must leave no trace in logs.
    /// </summary>
    public static string Address(Uri? address) => address is null ? "(none)" : address.Scheme + ":";

    /// <summary>Takes addresses, hosts, mail addresses, the name of the account and of the PC out of a text that may be given to others.</summary>
    public static string Text(string text) => Redact(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    internal static string Redact(string text, string home, string user, string machine)
    {
        // In JSON, the backslashes of a path are doubled.
        text = text.Replace(home.Replace("\\", "\\\\", StringComparison.Ordinal), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase).Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        text = WebAddress().Replace(text, "$1(removed)");
        text = MailAddress().Replace(text, "(mail address)");
        text = HostAndPort().Replace(text, "(host)");
        // The name of the PC often contains that of the account.
        foreach (var (name, replacement) in new[] { (machine, "(computer)"), (user, "(user)") })
            if (name.Length > 1) text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(name)}(?![\w])", replacement, RegexOptions.IgnoreCase);
        return text;
    }

    [GeneratedRegex(@"\b((?:https?|wss?|ftp|file)://)[^\s""'<>\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex MailAddress();

    [GeneratedRegex(@"\b(?:[\w-]+\.)+[a-z][\w-]*:\d{1,5}\b", RegexOptions.IgnoreCase)]
    private static partial Regex HostAndPort();
}
