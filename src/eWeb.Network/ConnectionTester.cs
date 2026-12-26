using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Measures each part of a connection on its own, so that it becomes clear which one is slow or broken.</summary>
public sealed class ConnectionTester(HttpClient http, IWebProxy proxy, ISettingsService settings) : IConnectionTester
{
    private const int Tries = 4;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public async Task TestAsync(Uri address, Action<ConnectionStep> report, CancellationToken cancellationToken)
    {
        var way = await Task.Run(() => proxy.GetProxy(address), cancellationToken);
        report(new ConnectionStep("Way", true, way is null ? "Directly, without a proxy" : $"Through the proxy {way.Authority}"));

        var target = way ?? address;
        IPAddress[] found = [];
        if (!await StepAsync("Names from Windows", async token =>
        {
            found = await Dns.GetHostAddressesAsync(target.IdnHost.Trim('[', ']'), token);
            return found.Length == 0 ? throw new SocketException((int)SocketError.HostNotFound) : $"{target.IdnHost} is {Describe(found)}";
        }, report, cancellationToken)) return;

        if (settings.Get(BrowserSettings.SecureDns) is SecureDnsMode.Prefer or SecureDnsMode.Only && address.HostNameType == UriHostNameType.Dns)
            await StepAsync("Encrypted names", async token => $"{address.IdnHost} is {Describe(await AskAsync(new Uri(settings.Get(BrowserSettings.SecureDnsServer)), address.IdnHost, token))}", report, cancellationToken);

        if (!await StepAsync("Connection", async token =>
        {
            var times = new List<double>();
            for (var i = 0; i < Tries; i++)
            {
                using var client = new TcpClient(found[0].AddressFamily);
                var watch = Stopwatch.StartNew();
                await client.ConnectAsync(found[0], target.Port, token);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            return $"{Tries} of {Tries} reached port {target.Port}, each way and back in {times.Min():N0} to {times.Max():N0} ms";
        }, report, cancellationToken)) return;

        if (address.Scheme == "https" && way is null && !await StepAsync("Encryption", token => ShakeHandsAsync(address, found[0], token), report, cancellationToken)) return;

        await StepAsync("Answer of the site", async token =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired) throw new HttpRequestException("The proxy wants a name and password. Open any page first, and eWeb will ask for them.");
            return $"Status {(int)response.StatusCode} over HTTP/{response.Version}";
        }, report, cancellationToken);
    }

    /// <summary>Asks a DNS-over-HTTPS server for the addresses of a site.</summary>
    internal async Task<IReadOnlyList<IPAddress>> AskAsync(Uri server, string host, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, server) { Content = new ByteArrayContent(DnsMessage.CreateQuery(host, DnsMessage.AddressV4)), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        request.Headers.Accept.ParseAdd("application/dns-message");
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return DnsMessage.ReadAddresses(answer) is { Count: > 0 } found ? found : throw new FormatException("The server does not know this name, or blocks it.");
    }

    private static async Task<string> ShakeHandsAsync(Uri address, IPAddress server, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(server.AddressFamily);
        await client.ConnectAsync(server, address.Port, cancellationToken);
        await using var stream = new SslStream(client.GetStream());
        // Windows decides whether the certificate is good. There is no way around it here either.
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = address.IdnHost, CertificateRevocationCheckMode = X509RevocationMode.Online }, cancellationToken);
        using var certificate = new X509Certificate2(stream.RemoteCertificate!);
        return $"{(stream.SslProtocol == SslProtocols.Tls13 ? "TLS 1.3" : stream.SslProtocol == SslProtocols.Tls12 ? "TLS 1.2" : stream.SslProtocol.ToString())}, certificate by {certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true)}, valid until {certificate.NotAfter:yyyy-MM-dd}";
    }

    private static async Task<bool> StepAsync(string name, Func<CancellationToken, Task<string>> run, Action<ConnectionStep> report, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        var watch = Stopwatch.StartNew();
        try
        {
            var text = await run(limit.Token);
            report(new ConnectionStep(name, true, text, watch.Elapsed));
            return true;
        }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or AuthenticationException or IOException or FormatException or ArgumentException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            report(new ConnectionStep(name, false, ex is OperationCanceledException ? $"No answer within {Patience.TotalSeconds:N0} seconds" : ex.InnerException is SocketException inner ? inner.Message : ex.Message, watch.Elapsed));
            return false;
        }
    }

    private static string Describe(IReadOnlyList<IPAddress> addresses) => string.Join(", ", addresses.Take(3)) + (addresses.Count > 3 ? $" and {addresses.Count - 3} more" : "");
}