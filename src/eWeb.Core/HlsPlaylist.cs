using System.Globalization;

namespace eWeb.Core;

/// <param name="Bandwidth">Bits per second, or zero when the playlist does not say.</param>
public sealed record HlsVariant(Uri Address, string Resolution, long Bandwidth, string Codecs, string Name);

/// <summary>What an HLS playlist says about its stream. The text comes from a website and may say anything.</summary>
public sealed record HlsPlaylist(IReadOnlyList<HlsVariant> Variants, int Segments, TimeSpan Length, bool IsLive, string Encryption)
{
    private const int MaxVariants = 200;

    public bool IsMaster => Variants.Count > 0;

    /// <returns>Null when the text is not an HLS playlist.</returns>
    public static HlsPlaylist? Parse(string text, Uri address)
    {
        if (!text.TrimStart('﻿', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal)) return null;
        var variants = new List<HlsVariant>();
        var (segments, seconds, hasEnd, encryption) = (0, 0d, false, "");
        Dictionary<string, string>? next = null;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim().ToString();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) next = ReadAttributes(line[18..]);
            else if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var media = ReadAttributes(line[13..]);
                if (media.TryGetValue("URI", out var uri)) AddVariant(uri, media, $"{media.GetValueOrDefault("TYPE", "")} {media.GetValueOrDefault("NAME", "")}".Trim().ToLowerInvariant());
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal) || line.StartsWith("#EXT-X-SESSION-KEY:", StringComparison.Ordinal))
            {
                var method = ReadAttributes(line[(line.IndexOf(':') + 1)..]).GetValueOrDefault("METHOD", "");
                if (method != "NONE") encryption = method;
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = line[8..].Split(',')[0];
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var length) && length is > 0 and < 86400) seconds += length;
                segments++;
            }
            else if (line == "#EXT-X-ENDLIST") hasEnd = true;
            else if (line[0] != '#' && next is not null)
            {
                AddVariant(line, next, "");
                next = null;
            }
        }
        return new(variants, segments, TimeSpan.FromSeconds(Math.Min(seconds, 1e7)), variants.Count == 0 && !hasEnd, encryption);

        void AddVariant(string target, Dictionary<string, string> attributes, string name)
        {
            if (variants.Count >= MaxVariants || !Uri.TryCreate(address, target, out var uri) || uri.Scheme is not ("http" or "https")) return;
            _ = long.TryParse(attributes.GetValueOrDefault("BANDWIDTH"), NumberStyles.None, CultureInfo.InvariantCulture, out var bandwidth);
            variants.Add(new(uri, attributes.GetValueOrDefault("RESOLUTION", ""), bandwidth, attributes.GetValueOrDefault("CODECS", ""), name));
        }
    }

    /// <summary>Reads NAME=value,NAME="value, with commas".</summary>
    private static Dictionary<string, string> ReadAttributes(string text)
    {
        var result = new Dictionary<string, string>();
        for (var i = 0; i < text.Length;)
        {
            var equals = text.IndexOf('=', i);
            if (equals < 0) break;
            var name = text[i..equals].Trim(' ', ',');
            int end;
            string value;
            if (equals + 1 < text.Length && text[equals + 1] == '"')
            {
                end = text.IndexOf('"', equals + 2);
                if (end < 0) break;
                value = text[(equals + 2)..end++];
            }
            else
            {
                end = text.IndexOf(',', equals);
                if (end < 0) end = text.Length;
                value = text[(equals + 1)..end];
            }
            result[name] = value;
            i = end + 1;
        }
        return result;
    }
}
