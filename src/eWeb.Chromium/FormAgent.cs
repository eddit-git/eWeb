using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Notices and fills forms of one page. Like the hiding script of Shield, the code in the page sits in an isolated world and
/// waits inside a call from here, so the page has no function that leads to eWeb.
/// Frames of other sites run in processes this does not reach, which also means nothing is ever filled there.
/// </summary>
internal sealed class FormAgent(Func<bool> reportsLogins, ILogger logger)
{
    private const string World = "eWebForms";
    private const int MaxMessage = 100_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    // The origin of every document that can be filled, by its context in the engine.
    private readonly Dictionary<int, string> _documents = [];
    private CoreWebView2 _core = null!;

    /// <summary>The field the user turned to, or null when they left it.</summary>
    public event EventHandler<FormField?>? FieldChanged;

    public event EventHandler<SubmittedLogin>? LoginSubmitted;

    /// <summary>The main document shows a password field.</summary>
    public event EventHandler<FormField>? Ready;

    public void Attach(CoreWebView2 core)
    {
        _core = core;
        core.GetDevToolsProtocolEventReceiver("Page.frameNavigated").DevToolsProtocolEventReceived += OnDocumentShown;
    }

    /// <returns>False when the document is gone, belongs to another site or has no matching field.</returns>
    public async Task<bool> FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values, bool submits)
    {
        if (!_documents.TryGetValue(field.Document, out var origin) || origin != field.Origin) return false;
        var named = values.Where(v => v.Value.Length > 0).ToDictionary(v => v.Key.ToString(), v => v.Value);
        var expression = $"eWebFormsFill({JsonSerializer.Serialize(origin)}, {JsonSerializer.Serialize(named)}, {(submits ? "true" : "false")})";
        try
        {
            using var reply = JsonDocument.Parse(await CallAsync("Runtime.evaluate", new { expression, contextId = field.Document, returnByValue = true }));
            var result = reply.RootElement.GetProperty("result").TryGetProperty("value", out var value) ? value.GetString() : "error";
            if (result != "filled") logger.LogInformation("A form was not filled: {Reason}", result);
            return result == "filled";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return false; }
    }

    private async void OnDocumentShown(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        int? document = null;
        try
        {
            using var shown = JsonDocument.Parse(e.ParameterObjectAsJson);
            var frame = shown.RootElement.GetProperty("frame");
            var isMain = !frame.TryGetProperty("parentId", out _);
            if (isMain)
            {
                _documents.Clear();
                FieldChanged?.Invoke(this, null);
            }
            if (!Uri.TryCreate(frame.GetProperty("url").GetString(), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")) return;

            using var world = JsonDocument.Parse(await CallAsync("Page.createIsolatedWorld", new { frameId = frame.GetProperty("id").GetString(), worldName = World }));
            var contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
            using var started = JsonDocument.Parse(await CallAsync("Runtime.evaluate", new { expression = FormScript.Source + "self.origin", contextId, returnByValue = true }));
            // Frames that a page has cut off from its own site have the origin "null", and get nothing.
            if (started.RootElement.GetProperty("result").GetProperty("value").GetString() is not { } origin || !origin.StartsWith("http", StringComparison.Ordinal)) return;
            document = contextId;
            _documents[contextId] = origin;

            while (true)
            {
                using var reply = JsonDocument.Parse(await CallAsync("Runtime.evaluate", new { expression = "eWebFormsTurn()", contextId, awaitPromise = true, returnByValue = true }));
                if (!reply.RootElement.GetProperty("result").TryGetProperty("value", out var value) || value.GetString() is not { Length: <= MaxMessage } text) return;
                foreach (var message in JsonSerializer.Deserialize<Message[]>(text, Json) ?? []) Handle(message, origin, contextId);
            }
        }
        // The document went away while its script was waiting.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or KeyNotFoundException) { }
        catch (JsonException ex) { logger.LogWarning("The forms of a page could not be read: {Reason}", ex.GetType().Name); }
        finally
        {
            if (document is { } gone && _documents.Remove(gone)) FieldChanged?.Invoke(this, null);
        }
    }

    private void Handle(Message message, string origin, int document)
    {
        switch (message.Type)
        {
            case "focus" when message.Kind != FieldKind.None:
                FieldChanged?.Invoke(this, new FormField(origin, message.Kind, message.Form ?? [], message.X, message.Y, message.Width, message.Height, document));
                break;
            case "form": Ready?.Invoke(this, new FormField(origin, FieldKind.None, [], 0, 0, 0, 0, document)); break;
            case "leave": FieldChanged?.Invoke(this, null); break;
            case "login" when reportsLogins() && message.Password is { Length: > 0 }:
                LoginSubmitted?.Invoke(this, new SubmittedLogin(origin, message.User ?? "", message.Password));
                break;
        }
    }

    private Task<string> CallAsync(string method, object parameters) => _core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters));

    private sealed record Message(string Type, FieldKind Kind, FieldKind[]? Form, double X, double Y, double Width, double Height, string? User, string? Password);
}
