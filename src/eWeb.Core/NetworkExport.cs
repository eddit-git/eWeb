using System.Globalization;
using System.Text;
using System.Text.Json;

namespace eWeb.Core;

/// <summary>Turns recorded requests into text for other tools.</summary>
public static class NetworkExport
{
    /// <summary>Headers that curl sets itself, or that only make sense inside a browser.</summary>
    private static readonly HashSet<string> SkippedHeaders = new(StringComparer.OrdinalIgnoreCase) { "Host", "Content-Length", "Connection", "Accept-Encoding", "Upgrade-Insecure-Requests", "Range" };

    /// <summary>A command for PowerShell that repeats the request, without cookies and sign-in headers.</summary>
    public static string ToCurl(NetworkEntry entry)
    {
        var text = new StringBuilder("curl.exe ").Append(Quote(Escape(entry.Address)));
        if (entry.Method != "GET" && entry.Method.All(char.IsAsciiLetter)) text.Append(" -X ").Append(entry.Method);
        foreach (var (name, value) in entry.RequestHeaders)
            if (!SkippedHeaders.Contains(name) && !name.StartsWith("sec-", StringComparison.OrdinalIgnoreCase) && value != NetworkEntry.HiddenValue && IsPlain(name) && IsPlain(value))
                text.Append(" -H ").Append(Quote($"{name}: {value}"));
        return text.ToString();
    }

    /// <summary>A command for PowerShell that records a stream with ffmpeg, which the user has to have installed.</summary>
    public static string ToFfmpeg(NetworkEntry entry)
    {
        var text = new StringBuilder("ffmpeg");
        if (entry.RequestHeaders.TryGetValue("User-Agent", out var agent) && IsPlain(agent)) text.Append(" -user_agent ").Append(Quote(agent));
        if (entry.RequestHeaders.TryGetValue("Referer", out var referrer) && IsPlain(referrer)) text.Append(" -referer ").Append(Quote(referrer));
        return text.Append(" -i ").Append(Quote(Escape(entry.Address))).Append(" -c copy ").Append(Quote(GetFileName(entry.Address, "stream", ".mkv"))).ToString();
    }

    /// <summary>A safe file name taken from an address.</summary>
    /// <param name="extension">Replaces the one in the address. Null keeps it.</param>
    public static string GetFileName(string address, string fallback, string? extension = null)
    {
        var name = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.Segments[^1].Trim('/')) : "";
        var original = System.IO.Path.GetExtension(name);
        name = new string([.. System.IO.Path.GetFileNameWithoutExtension(name).Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' ')]).Trim(' ', '.');
        if (name.Length > 80) name = name[..80];
        original = original.Length is > 1 and <= 6 && original.Skip(1).All(char.IsAsciiLetterOrDigit) ? original : "";
        return (name.Length == 0 ? fallback : name) + (extension ?? original);
    }

    /// <summary>An HTTP Archive 1.2, which the developer tools of every browser can open. Sign-in headers stay hidden.</summary>
    public static byte[] ToHar(IEnumerable<NetworkEntry> entries, string version)
    {
        using var buffer = new System.IO.MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteStartObject("log");
            json.WriteString("version", "1.2");
            json.WriteStartObject("creator");
            json.WriteString("name", "eWeb");
            json.WriteString("version", version);
            json.WriteEndObject();
            json.WriteStartArray("entries");
            foreach (var entry in entries) Write(json, entry);
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static void Write(Utf8JsonWriter json, NetworkEntry entry)
    {
        var milliseconds = entry.Duration?.TotalMilliseconds ?? 0;
        json.WriteStartObject();
        json.WriteString("startedDateTime", entry.Started.ToString("o", CultureInfo.InvariantCulture));
        json.WriteNumber("time", milliseconds);

        json.WriteStartObject("request");
        json.WriteString("method", entry.Method);
        json.WriteString("url", entry.Address);
        json.WriteString("httpVersion", entry.Protocol);
        WriteHeaders(json, entry.RequestHeaders);
        json.WriteStartArray("queryString");
        if (Uri.TryCreate(entry.Address, UriKind.Absolute, out var uri))
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                json.WriteStartObject();
                json.WriteString("name", Uri.UnescapeDataString(pair[0]));
                json.WriteString("value", pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : "");
                json.WriteEndObject();
            }
        json.WriteEndArray();
        json.WriteStartArray("cookies");
        json.WriteEndArray();
        json.WriteNumber("headersSize", -1);
        json.WriteNumber("bodySize", -1);
        json.WriteEndObject();

        json.WriteStartObject("response");
        json.WriteNumber("status", entry.Status);
        json.WriteString("statusText", "");
        json.WriteString("httpVersion", entry.Protocol);
        WriteHeaders(json, entry.ResponseHeaders);
        json.WriteStartArray("cookies");
        json.WriteEndArray();
        json.WriteStartObject("content");
        json.WriteNumber("size", entry.Bytes);
        json.WriteString("mimeType", entry.MimeType);
        json.WriteEndObject();
        json.WriteString("redirectURL", entry.ResponseHeaders.GetValueOrDefault("Location", ""));
        json.WriteNumber("headersSize", -1);
        json.WriteNumber("bodySize", entry.Bytes);
        if (entry.Error.Length > 0) json.WriteString("_error", entry.Error);
        json.WriteEndObject();

        json.WriteStartObject("cache");
        json.WriteEndObject();
        json.WriteStartObject("timings");
        json.WriteNumber("send", 0);
        json.WriteNumber("wait", milliseconds);
        json.WriteNumber("receive", 0);
        json.WriteEndObject();
        if (entry.RemoteAddress.Length > 0) json.WriteString("serverIPAddress", entry.RemoteAddress);
        json.WriteEndObject();
    }

    private static void WriteHeaders(Utf8JsonWriter json, IReadOnlyDictionary<string, string> headers)
    {
        json.WriteStartArray("headers");
        foreach (var (name, value) in headers)
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            json.WriteString("value", value);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    private static string Escape(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsoluteUri : "";

    /// <summary>
    /// Websites choose these texts, and the user pastes them into a command line. Inside single quotes PowerShell takes
    /// everything literally, and the one character that ends them is doubled.
    /// </summary>
    private static string Quote(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>PowerShell also reads typographic quotes as quotes, and loses double quotes on the way to a program.</summary>
    private static bool IsPlain(string text) => text.All(c => c is >= ' ' and < '\x7f' and not '"') && !text.EndsWith('\\');
}
