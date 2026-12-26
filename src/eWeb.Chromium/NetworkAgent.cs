using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Writes the requests of one page, its frames and its workers into a <see cref="NetworkLog"/>. It only listens, through the same
/// interface as Chromium's own developer tools, so pages load as if it were not there. Cookies are never requested from the engine.
/// </summary>
internal sealed class NetworkAgent(NetworkLog log, NetworkUsage? usage, ILogger logger)
{
    private const int MaxPlaylist = 300_000, MaxPlaylists = 60;

    /// <summary>Where a request was seen, which is also where its body has to be asked for. Empty is the page itself.</summary>
    private readonly Dictionary<NetworkEntry, string> _sessions = [];
    private readonly Dictionary<NetworkEntry, double> _times = [];

    /// <summary>Playlists of the latest streams. Chromium would drop them as soon as a few pieces of video have followed.</summary>
    private readonly Dictionary<NetworkEntry, byte[]> _playlists = [];
    private readonly Queue<NetworkEntry> _playlistOrder = new();
    private CoreWebView2 _core = null!;
    private CoreWebView2DevToolsProtocolEventReceiver? _progress;
    private bool _isOn;

    /// <summary>Starts or stops listening.</summary>
    public async Task SetEnabledAsync(CoreWebView2 core, bool isEnabled)
    {
        if (isEnabled == _isOn) return;
        _isOn = isEnabled;
        if (_core is null)
        {
            _core = core;
            On("Network.requestWillBeSent", OnRequest);
            On("Network.responseReceived", OnResponse);
            On("Network.loadingFinished", OnFinished);
            On("Network.loadingFailed", OnFailed);
            On("Network.webSocketCreated", OnSocket);
            On("Network.webSocketFrameReceived", (e, _) => CountMessage(e));
            On("Network.webSocketFrameSent", (e, _) => CountMessage(e));
            On("Network.webSocketClosed", (e, _) => Finish(e, ""));
            core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget").DevToolsProtocolEventReceived += OnAttached;
            _progress = core.GetDevToolsProtocolEventReceiver("Network.dataReceived");
            log.WatchedChanged += (_, _) => FollowProgress();
            FollowProgress();
        }
        try
        {
            await SwitchAsync("", isEnabled);
            if (!isEnabled) log.Clear();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { logger.LogWarning("Requests cannot be recorded: {Reason}", ex.Message); }
    }

    /// <summary>The body as Chromium still has it.</summary>
    public async Task<byte[]?> GetBodyAsync(NetworkEntry entry)
    {
        if (_playlists.TryGetValue(entry, out var kept)) return kept;
        if (_core is null || !_sessions.TryGetValue(entry, out var session)) return null;
        try
        {
            using var reply = JsonDocument.Parse(await CallAsync(session, "Network.getResponseBody", new { requestId = entry.RequestId }));
            var body = reply.RootElement.GetProperty("body").GetString() ?? "";
            return reply.RootElement.GetProperty("base64Encoded").GetBoolean() ? Convert.FromBase64String(body) : System.Text.Encoding.UTF8.GetBytes(body);
        }
        // Chromium drops large and old bodies, and everything that belonged to a page that is gone.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or FormatException) { return null; }
    }

    private async Task SwitchAsync(string session, bool isEnabled)
    {
        // Keep per-target response body buffers modest so every tab, iframe and worker does not hold 12 MB in Chromium.
        if (isEnabled) await CallAsync(session, "Network.enable", new { maxTotalBufferSize = 2_000_000, maxResourceBufferSize = 512_000 });
        else await CallAsync(session, "Network.disable", new { });
        // Frames of other sites and workers live in processes of their own. They are not held up while they are being attached.
        await CallAsync(session, "Target.setAutoAttach", new { autoAttach = isEnabled, waitForDebuggerOnStart = false, flatten = true });
    }

    private async void OnAttached(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        try
        {
            using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
            if (_isOn) await SwitchAsync(json.RootElement.GetProperty("sessionId").GetString()!, true);
        }
        // Short-lived frames and workers are gone before they can be asked, and some kinds have no network of their own.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or KeyNotFoundException) { }
    }

    private void On(string name, Action<JsonElement, string> handle) => _core.GetDevToolsProtocolEventReceiver(name).DevToolsProtocolEventReceived += (_, e) =>
    {
        if (!_isOn) return;
        try
        {
            using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
            handle(json.RootElement, e.SessionId ?? "");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or JsonException or FormatException) { logger.LogDebug("{Event} could not be read: {Reason}", name, ex.GetType().Name); }
    };

    private void OnRequest(JsonElement e, string session)
    {
        var id = Text(e, "requestId");
        // A redirect goes on under the same name, so the answer so far is its own entry.
        if (e.TryGetProperty("redirectResponse", out var redirect) && log.Find(id) is { } earlier)
        {
            ReadResponse(earlier, redirect);
            Complete(earlier, e.GetProperty("timestamp").GetDouble(), "");
        }
        var request = e.GetProperty("request");
        var address = Text(request, "url");
        if (!address.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var entry = new NetworkEntry
        {
            Number = log.NextNumber(), RequestId = id, Address = address + Text(request, "urlFragment"), Method = Text(request, "method"),
            Kind = ToKind(Text(e, "type"), isFrame: session.Length > 0),
            Started = DateTimeOffset.FromUnixTimeMilliseconds((long)(e.GetProperty("wallTime").GetDouble() * 1000)),
            Document = Uri.TryCreate(Text(e, "documentURL"), UriKind.Absolute, out var document) ? document.Host : "",
            RequestHeaders = ReadHeaders(request),
        };
        Add(entry, session, e.GetProperty("timestamp").GetDouble());
    }

    private void OnResponse(JsonElement e, string session)
    {
        if (log.Find(Text(e, "requestId")) is not { } entry) return;
        ReadResponse(entry, e.GetProperty("response"));
        log.Update(entry);
    }

    private void OnFinished(JsonElement e, string session)
    {
        if (log.Find(Text(e, "requestId")) is not { } entry) return;
        // The total includes headers. From the cache nothing was transferred.
        entry.Bytes = entry.IsFromCache ? 0 : (long)e.GetProperty("encodedDataLength").GetDouble();
        Complete(entry, e.GetProperty("timestamp").GetDouble(), "");
        if (entry.Media is MediaKind.HlsPlaylist or MediaKind.DashManifest or MediaKind.SmoothManifest) _ = KeepPlaylistAsync(entry);
    }

    private async Task KeepPlaylistAsync(NetworkEntry entry)
    {
        if (await GetBodyAsync(entry) is not { Length: > 0 and <= MaxPlaylist } body) return;
        _playlists[entry] = body;
        _playlistOrder.Enqueue(entry);
        if (_playlistOrder.Count > MaxPlaylists) _playlists.Remove(_playlistOrder.Dequeue());
    }

    private void OnFailed(JsonElement e, string session) =>
        Finish(e, Text(e, "blockedReason") is { Length: > 0 } reason ? $"Blocked ({reason})" : e.TryGetProperty("canceled", out var canceled) && canceled.GetBoolean() ? "Cancelled" : Text(e, "errorText"));

    private void OnSocket(JsonElement e, string session) =>
        Add(new NetworkEntry { Number = log.NextNumber(), RequestId = Text(e, "requestId"), Address = Text(e, "url"), Kind = ResourceKind.WebSocket, Started = DateTimeOffset.UtcNow }, session, 0);

    private void CountMessage(JsonElement e)
    {
        if (log.Find(Text(e, "requestId")) is not { } entry) return;
        entry.Messages++;
        if (e.TryGetProperty("response", out var frame)) entry.Bytes += Text(frame, "payloadData").Length;
        log.Update(entry);
    }

    private void Add(NetworkEntry entry, string session, double time)
    {
        log.Add(entry);
        if (log.Find(entry.RequestId) != entry) return;
        _sessions[entry] = session;
        if (time > 0) _times[entry] = time;
        if (_sessions.Count <= NetworkLog.Capacity + 500) return;
        var kept = log.Entries.ToHashSet();
        foreach (var gone in _sessions.Keys.Where(k => !kept.Contains(k)).ToArray()) { _sessions.Remove(gone); _times.Remove(gone); }
    }

    private void Finish(JsonElement e, string error)
    {
        if (log.Find(Text(e, "requestId")) is { } entry) Complete(entry, e.GetProperty("timestamp").GetDouble(), error);
    }

    private void Complete(NetworkEntry entry, double time, string error)
    {
        entry.Duration = _times.Remove(entry, out var start) ? TimeSpan.FromSeconds(Math.Max(0, time - start)) : DateTimeOffset.UtcNow - entry.Started;
        entry.Error = error;
        entry.IsFinished = true;
        usage?.Add(entry.Address, entry.Bytes);
        log.Update(entry);
    }

    private void FollowProgress()
    {
        _progress!.DevToolsProtocolEventReceived -= OnProgress;
        if (log.IsWatched) _progress.DevToolsProtocolEventReceived += OnProgress;
    }

    private void OnProgress(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
        if (log.Find(Text(json.RootElement, "requestId")) is not { } entry) return;
        var encoded = json.RootElement.GetProperty("encodedDataLength").GetInt64();
        entry.Bytes += encoded > 0 ? encoded : entry.IsFromCache ? 0 : json.RootElement.GetProperty("dataLength").GetInt64();
        log.Update(entry);
    }

    private static void ReadResponse(NetworkEntry entry, JsonElement response)
    {
        entry.Status = (int)response.GetProperty("status").GetDouble();
        entry.MimeType = Text(response, "mimeType");
        entry.Protocol = Text(response, "protocol");
        entry.RemoteAddress = Text(response, "remoteIPAddress").Trim('[', ']');
        entry.IsFromCache = IsSet(response, "fromDiskCache") || IsSet(response, "fromPrefetchCache");
        entry.ResponseHeaders = ReadHeaders(response);
    }

    private static IReadOnlyDictionary<string, string> ReadHeaders(JsonElement owner) =>
        NetworkEntry.Clean(owner.GetProperty("headers").EnumerateObject().Select(h => KeyValuePair.Create(h.Name, h.Value.GetString() ?? "")));

    private static bool IsSet(JsonElement owner, string name) => owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static string Text(JsonElement owner, string name) => owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static ResourceKind ToKind(string type, bool isFrame) => type switch
    {
        "Document" => isFrame ? ResourceKind.Frame : ResourceKind.Document,
        "Stylesheet" => ResourceKind.Stylesheet,
        "Image" => ResourceKind.Image,
        "Media" or "TextTrack" => ResourceKind.Media,
        "Font" => ResourceKind.Font,
        "Script" => ResourceKind.Script,
        "XHR" or "Fetch" or "EventSource" or "Prefetch" or "Manifest" => ResourceKind.Fetch,
        "Ping" or "CSPViolationReport" => ResourceKind.Ping,
        _ => ResourceKind.Other,
    };

    private Task<string> CallAsync(string session, string method, object parameters)
    {
        var json = JsonSerializer.Serialize(parameters);
        return session.Length == 0 ? _core.CallDevToolsProtocolMethodAsync(method, json) : _core.CallDevToolsProtocolMethodForSessionAsync(session, method, json);
    }
}
