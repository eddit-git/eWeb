using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>
/// Sends the requests eWeb makes itself the same way as the pages of the profile. Like in the engine, the choice is made once when
/// the profile opens.
/// </summary>
public sealed class ProfileProxy(ISettingsService settings, ProxySignIn signIn) : IWebProxy
{
    /// <summary>Nothing listens here. HttpClient would go directly to the server if a proxy reported an error, so a request that must not do that is sent into the void.</summary>
    private static readonly Uri Nowhere = new("http://127.0.0.1:1");
    private static readonly TimeSpan ScriptMemory = TimeSpan.FromMinutes(5);

    private readonly ProxyMode _mode = settings.Get(BrowserSettings.ProxyMode);
    private readonly string _address = settings.Get(BrowserSettings.ProxyAddress), _bypass = settings.Get(BrowserSettings.ProxyBypass), _script = settings.Get(BrowserSettings.ProxyScript);
    private readonly ConcurrentDictionary<string, (Uri? Proxy, DateTime Time)> _answers = new();

    public ICredentials? Credentials { get => signIn; set => throw new NotSupportedException(); }

    public bool IsBypassed(Uri host) => GetProxy(host) is null;

    public Uri? GetProxy(Uri destination)
    {
        if (destination.IsLoopback) return null;
        return _mode switch
        {
            ProxyMode.None => null,
            ProxyMode.Custom when Uri.TryCreate(_address, UriKind.Absolute, out var proxy) => ProxyBypass.Matches(_bypass, destination) ? null : proxy,
            ProxyMode.Script when _script.Length > 0 => AskScript(destination),
            _ => HttpClient.DefaultProxy.IsBypassed(destination) ? null : HttpClient.DefaultProxy.GetProxy(destination),
        };
    }

    private Uri? AskScript(Uri destination)
    {
        var site = destination.GetLeftPart(UriPartial.Authority);
        if (_answers.TryGetValue(site, out var known) && DateTime.UtcNow - known.Time < ScriptMemory) return known.Proxy;
        // Chromium would go directly if the script cannot be read. eWeb's own requests can wait instead.
        var proxy = ProxyScript.TryFind(_script, site + "/", out var answer) ? ParseAnswer(answer) : Nowhere;
        _answers[site] = (proxy, DateTime.UtcNow);
        return proxy;
    }

    /// <summary>Takes the first entry of an answer such as "proxy:8080;other:80" or "http=proxy:8080".</summary>
    internal static Uri? ParseAnswer(string? answer)
    {
        var first = answer?.Split([';', ' '], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrEmpty(first)) return null;
        first = first[(first.IndexOf('=') + 1)..];
        return Uri.TryCreate(first.Contains("://", StringComparison.Ordinal) ? first : "http://" + first, UriKind.Absolute, out var proxy) ? proxy : Nowhere;
    }
}

/// <summary>Lets Windows run a proxy configuration script, which it does in a process with few rights.</summary>
internal static partial class ProxyScript
{
    private const uint NoProxy = 1, ConfigUrl = 2, NamedProxy = 3;

    /// <param name="proxy">Null when the script says that no proxy is needed.</param>
    /// <returns>False when the script could not be loaded or run.</returns>
    public static bool TryFind(string script, string address, out string? proxy)
    {
        proxy = null;
        var session = WinHttpOpen("eWeb", NoProxy, 0, 0, 0);
        if (session == 0) return false;
        var text = Marshal.StringToHGlobalUni(script);
        try
        {
            var options = new AutoProxyOptions { Flags = ConfigUrl, ConfigUrl = text };
            if (!WinHttpGetProxyForUrl(session, address, ref options, out var info)) return false;
            if (info.AccessType == NamedProxy) proxy = Marshal.PtrToStringUni(info.Proxy);
            Marshal.FreeHGlobal(info.Proxy);
            Marshal.FreeHGlobal(info.Bypass);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
            WinHttpCloseHandle(session);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AutoProxyOptions
    {
        public uint Flags, DetectFlags;
        public nint ConfigUrl, Reserved;
        public uint ReservedNumber;
        public int AutoLogon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo
    {
        public uint AccessType;
        public nint Proxy, Bypass;
    }

    [LibraryImport("winhttp.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint WinHttpOpen(string agent, uint accessType, nint proxy, nint bypass, uint flags);

    [LibraryImport("winhttp.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WinHttpGetProxyForUrl(nint session, string url, ref AutoProxyOptions options, out ProxyInfo info);

    [LibraryImport("winhttp.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WinHttpCloseHandle(nint handle);
}