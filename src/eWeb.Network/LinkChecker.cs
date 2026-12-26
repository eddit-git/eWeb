using System.Net;
using System.Net.Sockets;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Asks sites whether a page still exists. Sends no cookies and nothing about the user.</summary>
public sealed class LinkChecker : ILinkChecker, IDisposable
{
    private const int Parallel = 6;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly HttpClient _client;

    public LinkChecker(IWebProxy proxy) : this(new SocketsHttpHandler { Proxy = proxy, UseCookies = false, MaxAutomaticRedirections = 10, ConnectTimeout = Timeout }) { }

    internal LinkChecker(HttpMessageHandler handler)
    {
        _client = new HttpClient(handler) { Timeout = Timeout };
        // Many sites turn away programs that do not name themselves.
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; link check)");
    }

    public async Task CheckAsync(IReadOnlyCollection<Uri> addresses, Action<Uri, LinkHealth> report, CancellationToken cancellationToken)
    {
        using var slots = new SemaphoreSlim(Parallel);
        await Task.WhenAll(addresses.Select(async address =>
        {
            await slots.WaitAsync(cancellationToken);
            LinkHealth health;
            try { health = await CheckAsync(address, cancellationToken); }
            finally { slots.Release(); }
            report(address, health);
        }));
    }

    public void Dispose() => _client.Dispose();

    private async Task<LinkHealth> CheckAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            var status = await AskAsync(HttpMethod.Head, address, cancellationToken);
            // Some servers do not know this method or answer it wrongly, so bad news is confirmed with an ordinary request.
            if ((int)status >= 400) status = await AskAsync(HttpMethod.Get, address, cancellationToken);
            // Anything else, such as a page that needs a sign-in, shows that something is there.
            return status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? LinkHealth.Missing : LinkHealth.Good;
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)) { return LinkHealth.Unreachable; }
    }

    private async Task<HttpStatusCode> AskAsync(HttpMethod method, Uri address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return response.StatusCode;
    }
}
