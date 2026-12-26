using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace eWeb.IntegrationTests;

/// <summary>A loopback-only test website. With <paramref name="secure"/> it uses an untrusted self-signed certificate.</summary>
internal sealed class LocalSite : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2? _certificate;

    public LocalSite(bool secure = false)
    {
        if (secure) _certificate = CreateCertificate();
        _listener.Start();
        BaseAddress = new Uri($"{(secure ? "https" : "http")}://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
        _ = AcceptAsync();
    }

    public Uri BaseAddress { get; }
    public ConcurrentQueue<string> RequestedPaths { get; } = [];

    /// <summary>The header lines of the latest request for each path.</summary>
    public ConcurrentDictionary<string, string> RequestHeaders { get; } = new();

    /// <summary>The same site under another name. Browsers resolve everything below localhost to this PC.</summary>
    public Uri At(string host, string path) => new UriBuilder(new Uri(BaseAddress, path)) { Host = host }.Uri;

    /// <summary>Pages by path. A page's value is its body; the headers are fixed except for <c>/download</c>.</summary>
    public ConcurrentDictionary<string, string> Pages { get; } = new();

    /// <summary>Additional header lines by path, such as <c>Set-Cookie: a=1</c>.</summary>
    public ConcurrentDictionary<string, string> ResponseHeaders { get; } = new();

    public Uri Add(string path, string html)
    {
        Pages[path] = html;
        return new Uri(BaseAddress, path);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _certificate?.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { return; }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    var tls = new SslStream(stream);
                    await tls.AuthenticateAsServerAsync(_certificate);
                    stream = tls;
                }
                using var reader = new StreamReader(stream, Encoding.ASCII);
                var request = await reader.ReadLineAsync();
                if (request is null) return;
                var lines = new StringBuilder();
                while (await reader.ReadLineAsync() is { Length: > 0 } line) lines.AppendLine(line);

                var path = request.Split(' ')[1];
                RequestHeaders[path] = lines.ToString();
                RequestedPaths.Enqueue(path);
                var found = Pages.TryGetValue(path, out var html);
                var body = Encoding.UTF8.GetBytes(html ?? "");
                ResponseHeaders.TryGetValue(path, out var extra);
                var headers = $"HTTP/1.1 {(found ? "200 OK" : "404 Not Found")}\r\n" + (extra?.StartsWith("Content-Type:", StringComparison.Ordinal) == true ? "" : "Content-Type: text/html; charset=utf-8\r\n")
                    + (path == "/download" ? "Content-Disposition: attachment; filename=\"file.bin\"\r\n" : "")
                    + (extra is not null ? extra + "\r\n" : "")
                    + $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
                await stream.WriteAsync(body);
                await stream.FlushAsync();
            }
            // Browsers abandon speculative connections and refuse untrusted certificates mid-handshake.
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException or SocketException) { }
        }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        // Windows TLS needs a key loaded from a PKCS#12 container rather than an ephemeral one.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
