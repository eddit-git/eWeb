using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Pages;

namespace eWeb.UI.Shell;

public enum SnifferView { Streams, Segments, Everything, Pages, Fetch, Scripts, Styles, Images, Fonts, Sockets }

/// <summary>One line of the sniffer: a request, or every request for the same playlist.</summary>
public sealed class NetworkRow(NetworkEntry entry) : ObservableObject
{
    private int _count = 1;

    /// <summary>The latest request of this line.</summary>
    public NetworkEntry Entry { get; private set; } = entry;

    public string Name => Uri.TryCreate(Entry.Address, UriKind.Absolute, out var uri) && uri.AbsolutePath.Length > 1 ? Uri.UnescapeDataString(uri.Segments[^1].TrimEnd('/')) : Host;
    public string Host => Uri.TryCreate(Entry.Address, UriKind.Absolute, out var uri) ? uri.Host : "";
    public string Type => Describe(Entry) + (_count > 1 ? $" ×{_count}" : "");
    public string Status => Entry.Error.Length > 0 ? Entry.Error : Entry.Status > 0 ? Entry.Status.ToString(CultureInfo.InvariantCulture) : Entry.Kind == ResourceKind.WebSocket ? "Open" : "Waiting";
    public bool HasFailed => Entry.Error.Length > 0 || Entry.Status >= 400;
    public string Size => Entry.Kind == ResourceKind.WebSocket ? $"{Entry.Messages:N0} messages" : Entry.IsFromCache ? "from cache" : Entry.Bytes > 0 ? SiteDataRow.FormatSize(Entry.Bytes) : "";
    public string Time => !Entry.IsFinished ? "running" : Entry.Duration is { } duration ? duration.TotalSeconds >= 10 ? $"{duration.TotalSeconds:N0} s" : $"{duration.TotalMilliseconds:N0} ms" : "";
    public string Started => Entry.Started.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Read aloud by screen readers.</summary>
    public override string ToString() => $"{Name}, {Type}, {Status}, {Size}";

    internal void Show(NetworkEntry entry, int count)
    {
        // Finished requests no longer change.
        if (entry == Entry && count == _count && _wasFinished) return;
        (Entry, _count, _wasFinished) = (entry, count, entry.IsFinished);
        OnPropertyChanged(string.Empty);
    }

    private bool _wasFinished;

    private static string Describe(NetworkEntry entry) => entry.Media switch
    {
        MediaKind.HlsPlaylist => "HLS playlist", MediaKind.DashManifest => "DASH manifest", MediaKind.SmoothManifest => "Smooth Streaming",
        MediaKind.Video => "Video", MediaKind.Audio => "Audio", MediaKind.Segment => "Stream segment", MediaKind.LiveStream => "FLV stream", MediaKind.Subtitles => "Subtitles",
        _ => entry.Kind switch
        {
            ResourceKind.Document => "Page", ResourceKind.Frame => "Frame", ResourceKind.Script => "Script", ResourceKind.Stylesheet => "Style", ResourceKind.Image => "Image",
            ResourceKind.Font => "Font", ResourceKind.Media => "Media", ResourceKind.Fetch => "Data", ResourceKind.WebSocket => "WebSocket", ResourceKind.Ping => "Ping", _ => "Other",
        },
    };
}

/// <summary>The network sniffer of one window. Follows the active tab.</summary>
public sealed partial class SnifferViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private const int MaxPreview = 200_000;

    private NetworkLog? _log;
    private bool _isWaiting;

    public static IReadOnlyList<SettingChoice> Views { get; } =
    [
        new(SnifferView.Streams, "Streams"), new(SnifferView.Segments, "Segments"), new(SnifferView.Everything, "Everything"), new(SnifferView.Pages, "Pages"), new(SnifferView.Fetch, "Data"),
        new(SnifferView.Scripts, "Scripts"), new(SnifferView.Styles, "Styles"), new(SnifferView.Images, "Images"), new(SnifferView.Fonts, "Fonts"), new(SnifferView.Sockets, "WebSockets"),
    ];

    /// <summary>Busy pages change many times a second, which nobody could read.</summary>
    internal Func<Task> Pause { get; set; } = () => Task.Delay(200);

    [ObservableProperty] public partial bool IsOpen { get; private set; }
    [ObservableProperty] public partial SnifferView View { get; set; } = SnifferView.Streams;
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial bool IsRecording { get; set; } = true;
    [ObservableProperty] public partial bool KeepsPages { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] public partial NetworkRow? Selected { get; set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";

    /// <summary>Why the list is empty, or nothing.</summary>
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";

    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial string Preview { get; private set; } = "";
    [ObservableProperty] public partial string PlaylistText { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<HlsVariant> Variants { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<KeyValuePair<string, string>> Headers { get; private set; } = [];

    public ObservableCollection<NetworkRow> Rows { get; } = [];
    public bool HasSelection => Selected is not null;

    public void Open()
    {
        IsOpen = true;
        Follow();
        Refresh();
    }

    [RelayCommand]
    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        // A forgotten pause would leave the next look at this tab empty.
        IsRecording = true;
        Connect(null);
        window.FocusPage();
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    /// <summary>The window shows another tab, or the tab another page.</summary>
    internal void Follow()
    {
        if (!IsOpen || window.ActiveTab?.View?.Network == _log) return;
        Connect(window.ActiveTab?.View?.Network);
        Refresh();
    }

    internal void Refresh()
    {
        if (!IsOpen) return;
        var query = Query.Trim();
        var found = (_log?.Entries ?? []).Where(e => Matches(e) && (query.Length == 0 || e.Address.Contains(query, StringComparison.OrdinalIgnoreCase) || e.MimeType.Contains(query, StringComparison.OrdinalIgnoreCase)));
        // Players ask for the playlist of a live stream every few seconds, and for a file piece by piece.
        var lines = View == SnifferView.Streams ? found.GroupBy(GetStreamKey).Select(g => (Entry: g.Last(), Count: g.Count())) : found.Select(e => (Entry: e, Count: 1));
        var index = 0;
        foreach (var (entry, count) in lines)
        {
            // Lines keep their place, so most of the time only new ones are added at the end.
            while (index < Rows.Count && !IsSameLine(Rows[index].Entry, entry)) Rows.RemoveAt(index);
            if (index == Rows.Count) Rows.Add(new NetworkRow(entry));
            Rows[index++].Show(entry, count);
        }
        while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);

        var entries = _log?.Entries ?? [];
        var segments = entries.Count(e => e.Media == MediaKind.Segment);
        Summary = $"{entries.Count:N0} requests, {SiteDataRow.FormatSize(entries.Sum(e => e.Bytes))}" + (segments > 0 ? $", {segments:N0} stream segments" : "");
        EmptyText = Rows.Count > 0 ? ""
            : !window.Context.Settings.Get(BrowserSettings.RecordNetwork) ? "Recording is turned off in Settings, under Developer Tools."
            : _log is null ? "Open a website in this tab to see what it loads."
            : entries.Count == 0 ? "Nothing yet. Reload the page to see everything it loads."
            : View == SnifferView.Streams && query.Length == 0 ? "No audio or video yet. Start playback, and it appears here." : "No request matches.";
    }

    [RelayCommand]
    private void Clear() => _log?.Clear();

    [RelayCommand] private void CopyAddress() => Copy(Selected?.Entry.Address, "The address is copied.");
    [RelayCommand] private void CopyVariant(HlsVariant variant) => Copy(variant.Address.AbsoluteUri, "The address is copied.");
    [RelayCommand] private void CopyCurl() => Copy(Selected is { } row ? NetworkExport.ToCurl(row.Entry) : null, "A curl command for PowerShell is copied. Cookies and sign-in headers are left out.");
    [RelayCommand] private void CopyFfmpeg() => Copy(Selected is { } row ? NetworkExport.ToFfmpeg(row.Entry) : null, "An ffmpeg command for PowerShell is copied. It needs ffmpeg on this PC and does not work for protected (DRM) streams.");

    [RelayCommand]
    private void OpenInTab()
    {
        if (Selected is { } row && Uri.TryCreate(row.Entry.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https") window.NewTab(address);
    }

    [RelayCommand]
    private async Task ShowBody()
    {
        if (Selected is not { } row || window.ActiveTab.View is not { } view) return;
        var body = await view.GetBodyAsync(row.Entry);
        if (row != Selected) return;
        Preview = body is null ? "Chromium no longer has this response. Responses that are large, still running or from an earlier page are not kept."
            : body.Length == 0 ? "The response is empty." : IsText(body) ? Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, MaxPreview)) + (body.Length > MaxPreview ? "\n(shortened)" : "")
            : $"Binary data, {SiteDataRow.FormatSize(body.Length)}. Save it to look at it in another program.";
    }

    [RelayCommand]
    private async Task SaveBody()
    {
        if (Selected is not { } row || window.ActiveTab.View is not { } view) return;
        if (await view.GetBodyAsync(row.Entry) is not { } body)
        {
            Message = "Chromium no longer has this response.";
            return;
        }
        if (window.Shell.Dialogs.SaveFile("Save response", NetworkExport.GetFileName(row.Entry.Address, "response"), "All files|*.*") is not { } path) return;
        try
        {
            await File.WriteAllBytesAsync(path, body);
            // Windows warns before running files from the internet only if they carry this mark.
            await File.WriteAllTextAsync(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Message = "The response is saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { Message = "The response could not be saved. " + ex.Message; }
    }

    [RelayCommand]
    private async Task Export()
    {
        if (_log is not { Entries.Count: > 0 } log) { Message = "There is nothing to export."; return; }
        if (window.Shell.Dialogs.SaveFile("Export requests", $"{window.ActiveTab.Address.Host}.har", "HTTP archives|*.har") is not { } path) return;
        try
        {
            await File.WriteAllBytesAsync(path, NetworkExport.ToHar(log.Entries, typeof(SnifferViewModel).Assembly.GetName().Version?.ToString(3) ?? ""));
            Message = "The requests are exported. Cookies and sign-in headers are left out, but addresses can contain private data too.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { Message = "The requests could not be exported. " + ex.Message; }
    }

    partial void OnViewChanged(SnifferView value) => Restart();
    partial void OnQueryChanged(string value) => Restart();
    partial void OnIsRecordingChanged(bool value) { if (_log is not null) _log.IsRecording = value; }
    partial void OnKeepsPagesChanged(bool value) { if (_log is not null) _log.KeepsPages = value; }

    partial void OnSelectedChanged(NetworkRow? value)
    {
        (Preview, PlaylistText, Variants, Headers, Message) = ("", "", [], [], "");
        if (value is null) return;
        var entry = value.Entry;
        Headers =
        [
            new("Method", entry.Method), new("Type", entry.MimeType), new("Protocol", entry.Protocol), new("Server", entry.RemoteAddress), new("Requested by", entry.Document),
            .. entry.RequestHeaders.Select(h => KeyValuePair.Create("> " + h.Key, h.Value)), .. entry.ResponseHeaders.Select(h => KeyValuePair.Create("< " + h.Key, h.Value)),
        ];
        Headers = [.. Headers.Where(h => h.Value.Length > 0)];
        if (entry.Media == MediaKind.HlsPlaylist) _ = ReadPlaylistAsync(value);
    }

    private async Task ReadPlaylistAsync(NetworkRow row)
    {
        if (window.ActiveTab.View is not { } view || await view.GetBodyAsync(row.Entry) is not { } body || row != Selected) return;
        if (!Uri.TryCreate(row.Entry.Address, UriKind.Absolute, out var address) || HlsPlaylist.Parse(Encoding.UTF8.GetString(body), address) is not { } playlist) return;
        Variants = playlist.Variants;
        PlaylistText = (playlist.IsMaster ? $"Master playlist with {playlist.Variants.Count} versions." : $"{(playlist.IsLive ? "Live" : "Complete")} playlist with {playlist.Segments:N0} segments, {playlist.Length:h\\:mm\\:ss} in total.")
            + playlist.Encryption switch { "" => "", "AES-128" => " Encrypted with AES-128.", _ => $" Protected with {playlist.Encryption}, so other programs usually cannot play it." };
    }

    private void Connect(NetworkLog? log)
    {
        if (_log is not null)
        {
            _log.Changed -= OnLogChanged;
            _log.IsWatched = false;
            _log.IsRecording = true;
        }
        _log = log;
        Selected = null;
        Rows.Clear();
        if (log is null) return;
        log.Changed += OnLogChanged;
        (log.IsWatched, log.IsRecording, log.KeepsPages) = (true, IsRecording, KeepsPages);
    }

    private async void OnLogChanged(object? sender, EventArgs e)
    {
        if (_isWaiting) return;
        _isWaiting = true;
        await Pause();
        _isWaiting = false;
        Refresh();
    }

    private void Restart()
    {
        Selected = null;
        Rows.Clear();
        Refresh();
    }

    private void Copy(string? text, string message)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
            Message = message;
        }
        catch (ExternalException) { Message = "Another program is using the clipboard. Try again."; }
    }

    private bool Matches(NetworkEntry entry) => View switch
    {
        SnifferView.Streams => entry.Media is not (MediaKind.None or MediaKind.Segment),
        SnifferView.Segments => entry.Media == MediaKind.Segment,
        SnifferView.Pages => entry.Kind is ResourceKind.Document or ResourceKind.Frame,
        SnifferView.Fetch => entry.Kind is ResourceKind.Fetch or ResourceKind.Ping or ResourceKind.Other,
        SnifferView.Scripts => entry.Kind == ResourceKind.Script,
        SnifferView.Styles => entry.Kind == ResourceKind.Stylesheet,
        SnifferView.Images => entry.Kind == ResourceKind.Image,
        SnifferView.Fonts => entry.Kind == ResourceKind.Font,
        SnifferView.Sockets => entry.Kind == ResourceKind.WebSocket,
        _ => true,
    };

    private bool IsSameLine(NetworkEntry shown, NetworkEntry entry) => shown == entry || (View == SnifferView.Streams && GetStreamKey(shown) == GetStreamKey(entry));

    /// <summary>Playlists of live streams get a new query each time, but stay the same playlist.</summary>
    private static string GetStreamKey(NetworkEntry entry) =>
        entry.Media is MediaKind.HlsPlaylist or MediaKind.DashManifest or MediaKind.SmoothManifest ? entry.Address.Split('?', '#')[0] : entry.Address;

    private static bool IsText(byte[] body) => !body.AsSpan(0, Math.Min(body.Length, 4000)).Contains((byte)0);
}
