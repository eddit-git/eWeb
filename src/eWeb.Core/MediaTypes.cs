namespace eWeb.Core;

/// <summary>Recognises audio, video and the lists that streams are made of.</summary>
public static class MediaTypes
{
    private static readonly Dictionary<string, MediaKind> ByType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/vnd.apple.mpegurl"] = MediaKind.HlsPlaylist, ["application/x-mpegurl"] = MediaKind.HlsPlaylist, ["application/mpegurl"] = MediaKind.HlsPlaylist,
        ["audio/mpegurl"] = MediaKind.HlsPlaylist, ["audio/x-mpegurl"] = MediaKind.HlsPlaylist, ["video/x-mpegurl"] = MediaKind.HlsPlaylist, ["video/mpegurl"] = MediaKind.HlsPlaylist,
        ["application/dash+xml"] = MediaKind.DashManifest, ["video/vnd.mpeg.dash.mpd"] = MediaKind.DashManifest,
        ["application/vnd.ms-sstr+xml"] = MediaKind.SmoothManifest,
        ["video/mp2t"] = MediaKind.Segment, ["video/iso.segment"] = MediaKind.Segment, ["audio/iso.segment"] = MediaKind.Segment,
        ["video/x-flv"] = MediaKind.LiveStream, ["video/flv"] = MediaKind.LiveStream,
        ["text/vtt"] = MediaKind.Subtitles, ["application/x-subrip"] = MediaKind.Subtitles, ["application/ttml+xml"] = MediaKind.Subtitles,
    };

    private static readonly Dictionary<string, MediaKind> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".m3u8"] = MediaKind.HlsPlaylist, [".m3u"] = MediaKind.HlsPlaylist, [".mpd"] = MediaKind.DashManifest,
        [".ts"] = MediaKind.Segment, [".m2ts"] = MediaKind.Segment, [".m4s"] = MediaKind.Segment, [".cmfv"] = MediaKind.Segment, [".cmfa"] = MediaKind.Segment,
        [".mp4"] = MediaKind.Video, [".m4v"] = MediaKind.Video, [".webm"] = MediaKind.Video, [".mkv"] = MediaKind.Video, [".mov"] = MediaKind.Video, [".ogv"] = MediaKind.Video, [".avi"] = MediaKind.Video,
        [".mp3"] = MediaKind.Audio, [".m4a"] = MediaKind.Audio, [".aac"] = MediaKind.Audio, [".ogg"] = MediaKind.Audio, [".oga"] = MediaKind.Audio, [".opus"] = MediaKind.Audio, [".flac"] = MediaKind.Audio, [".wav"] = MediaKind.Audio,
        [".flv"] = MediaKind.LiveStream,
        [".vtt"] = MediaKind.Subtitles, [".srt"] = MediaKind.Subtitles, [".ttml"] = MediaKind.Subtitles, [".ass"] = MediaKind.Subtitles,
    };

    /// <param name="mimeType">What the server said, or empty while there is no answer.</param>
    public static MediaKind Recognize(string address, string mimeType, ResourceKind kind)
    {
        // TypeScript files end like transport streams, and a page about a video is not a video.
        if (kind is ResourceKind.Document or ResourceKind.Frame or ResourceKind.Script or ResourceKind.Stylesheet or ResourceKind.WebSocket)
            return kind is ResourceKind.Document or ResourceKind.Frame ? FromType(mimeType) : MediaKind.None;
        var path = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsolutePath : "";
        var byExtension = ByExtension.GetValueOrDefault(System.IO.Path.GetExtension(path));
        var byType = FromType(mimeType);
        // The pieces of a stream are often sent with the type of a whole file.
        if (byExtension == MediaKind.Segment && !mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !mimeType.Contains("script", StringComparison.OrdinalIgnoreCase)) return MediaKind.Segment;
        if (byType != MediaKind.None) return byType;
        if (path.EndsWith(".ism/manifest", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".isml/manifest", StringComparison.OrdinalIgnoreCase)) return MediaKind.SmoothManifest;
        // An error page in place of a file has a type of its own.
        return byExtension != MediaKind.None && byExtension != MediaKind.Segment && !mimeType.Contains("html", StringComparison.OrdinalIgnoreCase) ? byExtension : MediaKind.None;
    }

    private static MediaKind FromType(string mimeType) =>
        ByType.TryGetValue(mimeType, out var kind) ? kind
        : mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? MediaKind.Video
        : mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? MediaKind.Audio : MediaKind.None;
}
