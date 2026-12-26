using System.IO;
using System.Text.Json;
using eWeb.Core;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public class MediaTypeTests
{
    [Theory]
    [InlineData("https://a.com/live/master.m3u8?token=1", "", MediaKind.HlsPlaylist)]
    [InlineData("https://a.com/play", "application/x-mpegURL", MediaKind.HlsPlaylist)]
    [InlineData("https://a.com/manifest.mpd", "application/dash+xml", MediaKind.DashManifest)]
    [InlineData("https://a.com/v.ism/manifest", "text/xml", MediaKind.SmoothManifest)]
    [InlineData("https://a.com/seg-1.ts", "video/mp2t", MediaKind.Segment)]
    [InlineData("https://a.com/seg-1.ts", "application/octet-stream", MediaKind.Segment)]
    [InlineData("https://a.com/seg-1.ts", "", MediaKind.Segment)]
    [InlineData("https://a.com/init.m4s", "video/mp4", MediaKind.Segment)]
    [InlineData("https://a.com/movie.mp4", "video/mp4", MediaKind.Video)]
    [InlineData("https://a.com/videoplayback?itag=1", "video/webm", MediaKind.Video)]
    [InlineData("https://a.com/song", "audio/mpeg", MediaKind.Audio)]
    [InlineData("https://a.com/live.flv", "video/x-flv", MediaKind.LiveStream)]
    [InlineData("https://a.com/en.vtt", "text/vtt", MediaKind.Subtitles)]
    [InlineData("https://a.com/movie.mp4", "text/html", MediaKind.None)]
    [InlineData("https://a.com/main.ts", "text/plain", MediaKind.None)]
    [InlineData("https://a.com/main.ts", "application/javascript", MediaKind.None)]
    [InlineData("https://a.com/data.json", "application/json", MediaKind.None)]
    [InlineData("not an address", "", MediaKind.None)]
    public void Media_is_recognised(string address, string type, MediaKind expected) => Assert.Equal(expected, MediaTypes.Recognize(address, type, ResourceKind.Fetch));

    [Fact]
    public void Scripts_and_pages_are_not_media()
    {
        Assert.Equal(MediaKind.None, MediaTypes.Recognize("https://a.com/main.ts", "", ResourceKind.Script));
        Assert.Equal(MediaKind.None, MediaTypes.Recognize("https://a.com/watch.mp4", "text/html", ResourceKind.Document));
        Assert.Equal(MediaKind.Video, MediaTypes.Recognize("https://a.com/watch.mp4", "video/mp4", ResourceKind.Document));
    }
}

public class HlsPlaylistTests
{
    private static readonly Uri Address = new("https://a.com/live/master.m3u8?t=1");

    [Fact]
    public void A_master_playlist_lists_its_versions()
    {
        var playlist = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="English, main",URI="audio/en.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=2800000,RESOLUTION=1280x720,CODECS="avc1.64001f,mp4a.40.2"
            720p/index.m3u8?x=1
            #EXT-X-STREAM-INF:BANDWIDTH=nonsense
            javascript:alert(1)
            #EXT-X-STREAM-INF:BANDWIDTH=5000000
            https://cdn.com/1080.m3u8
            """, Address)!;
        Assert.True(playlist.IsMaster);
        Assert.False(playlist.IsLive);
        Assert.Equal(["https://a.com/live/audio/en.m3u8", "https://a.com/live/720p/index.m3u8?x=1", "https://cdn.com/1080.m3u8"], playlist.Variants.Select(v => v.Address.AbsoluteUri));
        Assert.Equal(("1280x720", 2800000, "avc1.64001f,mp4a.40.2"), (playlist.Variants[1].Resolution, playlist.Variants[1].Bandwidth, playlist.Variants[1].Codecs));
        Assert.Equal("audio english, main", playlist.Variants[0].Name);
    }

    [Fact]
    public void Live_and_complete_playlists_differ_by_their_end()
    {
        const string text = "#EXTM3U\r\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\"\r\n#EXTINF:6.0,\r\n1.ts\r\n#EXTINF:4.5,title\r\n2.ts\r\n";
        var live = HlsPlaylist.Parse(text, Address)!;
        Assert.Equal((true, false, 2, 10.5, "AES-128"), (live.IsLive, live.IsMaster, live.Segments, live.Length.TotalSeconds, live.Encryption));
        Assert.False(HlsPlaylist.Parse(text + "#EXT-X-ENDLIST", Address)!.IsLive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    public void Other_text_is_refused(string text) => Assert.Null(HlsPlaylist.Parse(text, Address));

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:A=\"never closed\n1")]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:\n#EXT-X-KEY:\n#EXTINF:\n#EXTINF:1e999,\n#EXTINF:NaN,")]
    [InlineData("#EXTM3U\n#EXT-X-MEDIA:URI=\"http://[\"")]
    public void Broken_playlists_do_no_harm(string text) => Assert.DoesNotContain(HlsPlaylist.Parse(text, Address)!.Variants, v => v.Address.Scheme != "https");
}

public class NetworkExportTests
{
    private static NetworkEntry Entry(string address, params (string, string)[] headers) => new()
    {
        Number = 1, RequestId = "1", Address = address, RequestHeaders = NetworkEntry.Clean(headers.Select(h => KeyValuePair.Create(h.Item1, h.Item2))), Started = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void Commands_repeat_the_request_without_secrets()
    {
        var entry = Entry("https://a.com/live/index.m3u8?a=1&b=2", ("User-Agent", "Test/1"), ("Referer", "https://b.com/"), ("Cookie", "sid=secret"), ("Authorization", "Bearer secret"), ("sec-ch-ua", "\"x\""));
        Assert.Equal("curl.exe 'https://a.com/live/index.m3u8?a=1&b=2' -H 'User-Agent: Test/1' -H 'Referer: https://b.com/'", NetworkExport.ToCurl(entry));
        Assert.Equal("ffmpeg -user_agent 'Test/1' -referer 'https://b.com/' -i 'https://a.com/live/index.m3u8?a=1&b=2' -c copy 'index.mkv'", NetworkExport.ToFfmpeg(entry));
        Assert.DoesNotContain("secret", System.Text.Encoding.UTF8.GetString(NetworkExport.ToHar([entry], "1")));
    }

    [Theory]
    [InlineData("https://a.com/x'; calc; '.m3u8")]
    [InlineData("https://a.com/x’; calc; ‘.m3u8")]
    [InlineData("https://a.com/%27;calc;%27.m3u8")]
    [InlineData("https://a.com/$(calc).m3u8")]
    public void A_website_cannot_add_commands(string address)
    {
        foreach (var command in new[] { NetworkExport.ToCurl(Entry(address, ("X", "a'; calc '"))), NetworkExport.ToFfmpeg(Entry(address, ("User-Agent", "a'; calc '"))) })
        {
            // Whatever is left after taking out everything quoted is what PowerShell would act on.
            var outside = System.Text.RegularExpressions.Regex.Replace(command, "'(?:[^']|'')*'", "");
            Assert.DoesNotContain("calc", outside);
            Assert.DoesNotContain('\'', outside);
            Assert.DoesNotContain(command, c => c > '~');
        }
    }

    [Theory]
    [InlineData("https://a.com/a/film%20one.mp4?x=1", "film one.mp4")]
    [InlineData("https://a.com/..%5C..%5Cstart.bat%00.mp4", "....start.bat.mp4")]
    [InlineData("https://a.com/", "file")]
    [InlineData("https://a.com/x.%3Cb%3E", "x")]
    public void File_names_are_safe(string address, string expected)
    {
        var name = NetworkExport.GetFileName(address, "file");
        Assert.DoesNotContain(name, c => Path.GetInvalidFileNameChars().Contains(c));
        if (!address.Contains("..")) Assert.Equal(expected, name);
    }

    [Fact]
    public void An_archive_has_the_fields_other_tools_expect()
    {
        var entry = Entry("https://a.com/x?q=a%20b", ("Cookie", "c"));
        (entry.Status, entry.MimeType, entry.Bytes, entry.Duration) = (200, "text/plain", 12, TimeSpan.FromMilliseconds(5));
        using var json = JsonDocument.Parse(NetworkExport.ToHar([entry], "0.5"));
        var first = json.RootElement.GetProperty("log").GetProperty("entries")[0];
        Assert.Equal("a b", first.GetProperty("request").GetProperty("queryString")[0].GetProperty("value").GetString());
        Assert.Equal(200, first.GetProperty("response").GetProperty("status").GetInt32());
        Assert.Equal(5, first.GetProperty("time").GetDouble());
        Assert.All(new[] { "cache", "timings", "startedDateTime" }, p => Assert.True(first.TryGetProperty(p, out _)));
    }
}

public class NetworkLogTests
{
    private static NetworkEntry Entry(NetworkLog log, string address) { var n = log.NextNumber(); return new() { Number = n, RequestId = $"r{n}", Address = address, Kind = ResourceKind.Fetch }; }

    [Fact]
    public void A_long_live_stream_does_not_push_out_its_playlist()
    {
        var log = new NetworkLog();
        log.Add(Entry(log, "https://a.com/live.m3u8"));
        for (var i = 0; i < NetworkLog.Capacity + 10; i++) log.Add(Entry(log, $"https://a.com/{i}.ts"));
        Assert.Equal(NetworkLog.Capacity, log.Entries.Count);
        Assert.Equal("https://a.com/live.m3u8", log.Entries[0].Address);
        Assert.Equal("https://a.com/11.ts", log.Entries[1].Address);
        Assert.Null(log.Find("r2"));
    }

    [Fact]
    public void A_new_page_starts_a_new_list_unless_it_is_kept()
    {
        var log = new NetworkLog { KeepsPages = true };
        log.Add(Entry(log, "https://a.com/1"));
        log.OnPageStarting();
        Assert.Single(log.Entries);
        log.KeepsPages = false;
        log.OnPageStarting();
        Assert.Empty(log.Entries);
        log.IsRecording = false;
        log.Add(Entry(log, "https://a.com/2"));
        Assert.Empty(log.Entries);
    }
}

public class SnifferTests : ShellTest
{
    private SnifferViewModel Open(out FakeView view)
    {
        view = OpenPage("https://a.com/watch");
        Window.Sniffer.Pause = () => new TaskCompletionSource().Task;
        Window.Sniffer.Open();
        return Window.Sniffer;
    }

    private static NetworkEntry Add(FakeView view, string address, ResourceKind kind = ResourceKind.Fetch, string type = "")
    {
        var number = view.Network.NextNumber();
        var entry = new NetworkEntry { Number = number, RequestId = $"r{number}", Address = address, Kind = kind, MimeType = type, Status = 200 };
        view.Network.Add(entry);
        return entry;
    }

    [Fact]
    public void Streams_are_shown_once_with_how_often_they_were_asked_for()
    {
        var sniffer = Open(out var view);
        Assert.NotEqual("", sniffer.EmptyText);
        Add(view, "https://a.com/app.js", ResourceKind.Script);
        Add(view, "https://cdn.com/live.m3u8?n=1");
        Add(view, "https://cdn.com/1.ts");
        sniffer.Refresh();
        var row = Assert.Single(sniffer.Rows);
        sniffer.Selected = row;
        var latest = Add(view, "https://cdn.com/live.m3u8?n=2");
        Add(view, "https://cdn.com/movie.mp4");
        sniffer.Refresh();
        Assert.Equal(["live.m3u8", "movie.mp4"], sniffer.Rows.Select(r => r.Name));
        Assert.Same(row, sniffer.Rows[0]);
        Assert.Same(row, sniffer.Selected);
        Assert.Equal(("HLS playlist ×2", latest), (row.Type, row.Entry));
        Assert.Equal("", sniffer.EmptyText);

        sniffer.View = SnifferView.Segments;
        Assert.Equal("1.ts", Assert.Single(sniffer.Rows).Name);
        sniffer.View = SnifferView.Everything;
        Assert.Equal(5, sniffer.Rows.Count);
        sniffer.Query = "cdn.com";
        Assert.Equal(4, sniffer.Rows.Count);
    }

    [Fact]
    public async Task A_selected_playlist_is_explained()
    {
        var sniffer = Open(out var view);
        var entry = Add(view, "https://cdn.com/v/live.m3u8");
        view.Bodies[entry] = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000,RESOLUTION=640x360\nlow.m3u8";
        sniffer.Refresh();
        sniffer.Selected = sniffer.Rows[0];
        Assert.Equal("https://cdn.com/v/low.m3u8", Assert.Single(sniffer.Variants).Address.AbsoluteUri);
        Assert.Contains("1 versions", sniffer.PlaylistText);
        await sniffer.ShowBodyCommand.ExecuteAsync(null);
        Assert.StartsWith("#EXTM3U", sniffer.Preview);
    }

    [Fact]
    public void The_sniffer_follows_the_active_tab()
    {
        var sniffer = Open(out var first);
        sniffer.IsRecording = false;
        Assert.False(first.Network.IsRecording);
        Window.NewTab();
        // A tab nobody looks at goes on recording.
        Assert.Equal((true, false), (first.Network.IsRecording, first.Network.IsWatched));
        Assert.Contains("Open a website", sniffer.EmptyText);
        var second = OpenPage("https://b.com/");
        Assert.True(second.Network.IsWatched);
        Assert.False(second.Network.IsRecording);
        sniffer.Close();
        Assert.Equal((true, false), (second.Network.IsRecording, second.Network.IsWatched));
    }

    [Fact]
    public async Task Saved_responses_carry_the_mark_of_the_internet()
    {
        var sniffer = Open(out var view);
        var entry = Add(view, "https://cdn.com/a.mp4");
        view.Bodies[entry] = "data";
        sniffer.Refresh();
        sniffer.Selected = sniffer.Rows[0];
        var path = Path.Combine(Paths.Root, "saved.bin");
        Directory.CreateDirectory(Paths.Root);
        Dialogs.Files.Enqueue(path);
        await sniffer.SaveBodyCommand.ExecuteAsync(null);
        Assert.Equal("data", File.ReadAllText(path));
        Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"));
        Dialogs.Files.Enqueue(Path.Combine(Paths.Root, "all.har"));
        await sniffer.ExportCommand.ExecuteAsync(null);
        Assert.Contains("a.mp4", File.ReadAllText(Path.Combine(Paths.Root, "all.har")));
    }
}
