using System.Text;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>One running download of the engine.</summary>
internal sealed class Transfer : ITransfer
{
    private readonly CoreWebView2DownloadOperation _operation;
    private bool _isPaused;
    private bool _isCancelled;

    public Transfer(CoreWebView2DownloadOperation operation)
    {
        _operation = operation;
        operation.BytesReceivedChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        operation.StateChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;

    public TransferState State => _operation.State switch
    {
        CoreWebView2DownloadState.Completed => TransferState.Completed,
        CoreWebView2DownloadState.InProgress when !_isPaused => TransferState.Running,
        _ when _isCancelled || (_operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled && !_isPaused) => TransferState.Cancelled,
        _ when _isPaused => TransferState.Paused,
        _ => TransferState.Interrupted,
    };

    public long Received => _operation.BytesReceived;
    public long? Total => GetTotal(_operation);
    public bool CanResume => _operation.CanResume;

    public string Problem => State != TransferState.Interrupted ? "" : _operation.InterruptReason switch
    {
        CoreWebView2DownloadInterruptReason.FileNoSpace => "The disk is full.",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "eWeb may not write to this folder.",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "The path is too long for Windows.",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "The file is too large for this disk.",
        CoreWebView2DownloadInterruptReason.FileMalicious => "Microsoft Defender SmartScreen found the file to be harmful.",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "A policy of this PC does not allow the file.",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "The security check of the file failed.",
        CoreWebView2DownloadInterruptReason.FileFailed or CoreWebView2DownloadInterruptReason.FileTransientError => "The file could not be written.",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "The server stopped answering.",
        CoreWebView2DownloadInterruptReason.NetworkDisconnected or CoreWebView2DownloadInterruptReason.NetworkFailed => "The connection was lost.",
        CoreWebView2DownloadInterruptReason.NetworkServerDown => "The server went offline.",
        CoreWebView2DownloadInterruptReason.ServerBadContent => "The file is no longer on the server.",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden => "The server did not allow the download. You may have to sign in again.",
        CoreWebView2DownloadInterruptReason.ServerCertificateProblem => "The server's security certificate was not accepted.",
        CoreWebView2DownloadInterruptReason.UserShutdown => "eWeb was closed.",
        var reason => $"The download stopped ({reason}).",
    };

    public void Pause()
    {
        if (State != TransferState.Running) return;
        _isPaused = true;
        _operation.Pause();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        if (State is not (TransferState.Paused or TransferState.Interrupted)) return;
        _isPaused = false;
        _operation.Resume();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel()
    {
        if (State is TransferState.Completed or TransferState.Cancelled) return;
        _isCancelled = true;
        _operation.Cancel();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Reported as negative, or as the largest number, when the server did not say.
    internal static long? GetTotal(CoreWebView2DownloadOperation operation) => operation.TotalBytesToReceive is { } total and > 0 and < long.MaxValue ? (long)total : null;
}

/// <summary>
/// Downloads an address without a page. WebView2 can only download what a page opens, and shows what it can display.
/// So an invisible page opens the address, and the answer is marked as a file before Chromium decides what to do with it.
/// </summary>
internal sealed class DownloadSession : IDisposable
{
    private readonly CoreWebView2Controller _controller;
    private readonly Action _closed;
    private readonly TaskCompletionSource<CoreWebView2DownloadStartingEventArgs> _started = new();
    private bool _isDisposed;

    public DownloadSession(CoreWebView2Controller controller, Action closed)
    {
        _controller = controller;
        _closed = closed;
    }

    /// <returns>The arguments, and the deferral that holds the download until somebody decides.</returns>
    public async Task<(CoreWebView2DownloadStartingEventArgs Args, CoreWebView2Deferral Deferral)> StartAsync(Uri address, Uri? referrer)
    {
        var core = _controller.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsScriptEnabled = false;
        core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => (e.State, e.Handled) = (CoreWebView2PermissionState.Deny, true);

        CoreWebView2Deferral? deferral = null;
        core.DownloadStarting += (_, e) =>
        {
            if (deferral is not null) { e.Cancel = true; return; }
            deferral = e.GetDeferral();
            e.Handled = true;
            _started.TrySetResult(e);
        };
        var status = 0;
        core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused").DevToolsProtocolEventReceived += (_, e) => _ = AnswerAsync(core, e.ParameterObjectAsJson, code => status = code);
        await core.CallDevToolsProtocolMethodAsync("Fetch.enable", """{"patterns":[{"urlPattern":"*","requestStage":"Response"}]}""");

        core.NavigationCompleted += async (_, e) =>
        {
            // An aborted navigation is what a download looks like. WebView2 announces the download only afterwards.
            if (e.WebErrorStatus is CoreWebView2WebErrorStatus.ConnectionAborted && status is 0 or (>= 200 and < 300)) await Task.Delay(2000);
            _started.TrySetException(new DownloadException(status >= 400 ? $"The server answered with error {status}." : "The server could not be reached."));
        };
        var request = referrer is { Scheme: "http" or "https" } ? JsonSerializer.Serialize(new { url = address.AbsoluteUri, referrer = referrer.AbsoluteUri }) : JsonSerializer.Serialize(new { url = address.AbsoluteUri });
        _ = core.CallDevToolsProtocolMethodAsync("Page.navigate", request).ContinueWith(_ => { }, TaskScheduler.Default);
        return (await _started.Task.WaitAsync(TimeSpan.FromMinutes(1)), deferral!);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _started.TrySetCanceled();
        _controller.Close();
        _closed();
    }

    private static async Task AnswerAsync(CoreWebView2 core, string json, Action<int> report)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var requestId = root.GetProperty("requestId").GetString();
            var code = root.TryGetProperty("responseStatusCode", out var value) ? value.GetInt32() : 0;
            report(code);
            if (code is < 200 or >= 300)
            {
                // Redirects go on. An error page must not be saved in place of the file.
                var method = code >= 400 ? "Fetch.failRequest" : "Fetch.continueRequest";
                await core.CallDevToolsProtocolMethodAsync(method, code >= 400 ? JsonSerializer.Serialize(new { requestId, errorReason = "Failed" }) : JsonSerializer.Serialize(new { requestId }));
                return;
            }
            var headers = root.GetProperty("responseHeaders").EnumerateArray().Select(h => new { name = h.GetProperty("name").GetString()!, value = h.GetProperty("value").GetString()! }).ToList();
            var disposition = headers.Find(h => h.name.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase));
            if (disposition is null || !disposition.value.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
            {
                // The name the server suggests survives; only "show this in the page" is replaced.
                var name = disposition?.value.IndexOf(';') is > 0 and var at ? disposition.value[at..] : "";
                // Chromium would call the start page of a site "download", in the language of Windows.
                if (name.Length == 0 && Uri.TryCreate(root.GetProperty("request").GetProperty("url").GetString(), UriKind.Absolute, out var page) && page.AbsolutePath.EndsWith('/')
                    && headers.Any(h => h.name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.value.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))) name = $"; filename=\"{page.IdnHost}.html\"";
                if (disposition is not null) headers.Remove(disposition);
                headers.Add(new { name = "Content-Disposition", value = "attachment" + name });
            }
            await core.CallDevToolsProtocolMethodAsync("Fetch.continueResponse", JsonSerializer.Serialize(new { requestId, responseCode = code, responseHeaders = headers }));
        }
        // The page closed while its answer was on the way.
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
    }
}