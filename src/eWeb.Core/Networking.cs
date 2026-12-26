using System.Net;
using System.Text.RegularExpressions;

namespace eWeb.Core;

/// <summary>The name and password for the proxy of one profile. Kept in memory until eWeb closes, and never stored.</summary>
public sealed class ProxySignIn : ICredentials
{
    public NetworkCredential? Account { get; set; }

    public NetworkCredential? GetCredential(Uri uri, string authType) => Account;
}

/// <summary>Addresses that do not go through the proxy, in the notation of Chromium.</summary>
public static partial class ProxyBypass
{
    public static IReadOnlyList<string> Split(string text) => text.Split([',', ';', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool IsValid(string text) => text.Length <= 4000 && Split(text).All(p => p == "<local>" || Pattern().IsMatch(p));

    public static bool Matches(string text, Uri address)
    {
        // Chromium never sends these through a proxy either.
        if (address.IsLoopback || address.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return Split(text).Any(p => Matches(p, address.IdnHost.Trim('[', ']'), address.Port));
    }

    private static bool Matches(string pattern, string host, int port)
    {
        var isAddress = IPAddress.TryParse(host, out var ip);
        if (pattern == "<local>") return !isAddress && !host.Contains('.');
        if (pattern.Contains('/')) return isAddress && IPNetwork.TryParse(pattern, out var network) && network.Contains(ip!);
        if (pattern.LastIndexOf(':') is > 0 and var colon && pattern.IndexOf(':') == colon && int.TryParse(pattern.AsSpan(colon + 1), out var wanted))
        {
            if (wanted != port) return false;
            pattern = pattern[..colon];
        }
        if (pattern.StartsWith('.')) pattern = "*" + pattern;
        return Regex.IsMatch(host, "^" + Regex.Escape(pattern.Trim('[', ']')).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    [GeneratedRegex(@"^[A-Za-z0-9.*:\-\[\]/_]{1,253}$")]
    private static partial Regex Pattern();
}

public sealed record DnsProvider(string Name, string Address, string Note);

/// <summary>Finding the addresses of sites over an encrypted connection.</summary>
public static class SecureDns
{
    public static IReadOnlyList<DnsProvider> Providers { get; } =
    [
        new("Cloudflare", "https://cloudflare-dns.com/dns-query", "Finds every site"),
        new("Quad9", "https://dns.quad9.net/dns-query", "Does not answer for known malicious sites"),
        new("Google", "https://dns.google/dns-query", "Finds every site"),
        new("AdGuard", "https://dns.adguard-dns.com/dns-query", "Does not answer for ads and trackers"),
        new("Mullvad", "https://dns.mullvad.net/dns-query", "Finds every site"),
    ];

    public static bool IsServer(string address) =>
        address.Length <= 500 && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri is { Scheme: "https", UserInfo: "", Fragment: "", Query: "" } && uri.Host.Length > 0 && !address.Any(char.IsWhiteSpace);
}

/// <summary>Decides when an address without encryption should be tried with it first.</summary>
public static class SecureUpgrade
{
    /// <returns>The same address with https, or null when that makes no sense, as for devices in the local network.</returns>
    public static Uri? Upgrade(Uri address)
    {
        if (address.Scheme != "http" || !address.IsDefaultPort || address.IsLoopback || address.HostNameType != UriHostNameType.Dns) return null;
        var host = address.IdnHost;
        if (!host.Contains('.') || LocalNames.Any(n => host.EndsWith(n, StringComparison.OrdinalIgnoreCase))) return null;
        return new UriBuilder(address) { Scheme = "https", Port = -1 }.Uri;
    }

    private static readonly string[] LocalNames = [".localhost", ".local", ".lan", ".internal", ".test", ".home.arpa"];
}

/// <summary>How much was received from each server since eWeb started. Pages in private windows are not counted.</summary>
public sealed class NetworkUsage
{
    private readonly Dictionary<string, (long Bytes, int Requests)> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public long Bytes { get; private set; }
    public int Requests { get; private set; }

    public IReadOnlyList<(string Host, long Bytes, int Requests)> GetLargest(int count) =>
        [.. _hosts.Select(h => (h.Key, h.Value.Bytes, h.Value.Requests)).OrderByDescending(h => h.Bytes).Take(count)];

    public void Add(string address, long bytes)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return;
        var (known, requests) = _hosts.GetValueOrDefault(uri.Host);
        _hosts[uri.Host] = (known + bytes, requests + 1);
        Bytes += bytes;
        Requests++;
    }
}

public sealed record NetworkPreset(string Name, string Description, IReadOnlyList<(SettingDefinition Setting, object Value)> Values)
{
    /// <summary>Everything a preset decides about. What it does not mention goes back to the default.</summary>
    public static IReadOnlyList<SettingDefinition> Scope { get; } =
    [
        BrowserSettings.ProxyMode, BrowserSettings.SecureDns, BrowserSettings.SecureDnsServer, BrowserSettings.HttpsMode, BrowserSettings.UseQuic, BrowserSettings.UseHttp2, BrowserSettings.PredictNavigation,
        BrowserSettings.EngineBackgroundTraffic, BrowserSettings.LocalAddresses,
    ];

    public static IReadOnlyList<NetworkPreset> All { get; } =
    [
        new("Default", "How eWeb is set up at first.", []),
        new("Privacy", "Encrypted names and connections only, and nothing is loaded ahead.",
        [
            (BrowserSettings.SecureDns, SecureDnsMode.Only), (BrowserSettings.SecureDnsServer, SecureDns.Providers[1].Address), (BrowserSettings.HttpsMode, HttpsMode.Only),
            (BrowserSettings.PredictNavigation, false), (BrowserSettings.EngineBackgroundTraffic, false), (BrowserSettings.LocalAddresses, LocalAddressPolicy.PublicOnly),
        ]),
        new("Development", "Names from Windows, and addresses exactly as you type them.", [(BrowserSettings.SecureDns, SecureDnsMode.Off), (BrowserSettings.HttpsMode, HttpsMode.Off), (BrowserSettings.PredictNavigation, false)]),
        new("Own proxy", "Everything goes through the proxy address below, also video calls.", [(BrowserSettings.ProxyMode, ProxyMode.Custom), (BrowserSettings.LocalAddresses, LocalAddressPolicy.ProxyOnly), (BrowserSettings.UseQuic, false)]),
    ];

    public object GetValue(SettingDefinition setting) => Values.FirstOrDefault(v => v.Setting == setting).Value ?? setting.DefaultValue;

    public bool IsApplied(ISettingsService settings) => Scope.All(s => settings.GetValue(s).Equals(GetValue(s)));

    public void Apply(ISettingsService settings)
    {
        foreach (var setting in Scope) settings.SetValue(setting, GetValue(setting));
    }
}

public sealed record ConnectionStep(string Name, bool IsGood, string Text, TimeSpan? Duration = null);

public interface IConnectionTester
{
    /// <summary>Goes through everything that happens before a page appears, and reports each step as it ends.</summary>
    Task TestAsync(Uri address, Action<ConnectionStep> report, CancellationToken cancellationToken);
}