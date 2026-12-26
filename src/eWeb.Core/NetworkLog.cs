namespace eWeb.Core;

/// <summary>What a request has to do with audio and video.</summary>
public enum MediaKind { None, HlsPlaylist, DashManifest, SmoothManifest, Video, Audio, Segment, LiveStream, Subtitles }

/// <summary>One request of a page. Changes while it runs. Belongs to the UI thread.</summary>
public sealed class NetworkEntry
{
    /// <summary>Headers that sign the user in. Only their presence is recorded.</summary>
    private static readonly HashSet<string> SecretHeaders = new(StringComparer.OrdinalIgnoreCase) { "Cookie", "Set-Cookie", "Authorization", "Proxy-Authorization" };

    public const string HiddenValue = "(hidden by eWeb)";

    public required long Number { get; init; }

    /// <summary>What the engine calls the request.</summary>
    public required string RequestId { get; init; }

    public required string Address { get; init; }
    public string Method { get; init; } = "GET";
    public ResourceKind Kind { get; init; }
    public DateTimeOffset Started { get; init; }

    /// <summary>The site whose page or frame sent the request.</summary>
    public string Document { get; init; } = "";

    public IReadOnlyDictionary<string, string> RequestHeaders { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> ResponseHeaders { get; set; } = new Dictionary<string, string>();

    /// <summary>Zero until there is an answer.</summary>
    public int Status { get; set; }

    public string MimeType { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string RemoteAddress { get; set; } = "";
    public bool IsFromCache { get; set; }

    /// <summary>Bytes received over the network so far.</summary>
    public long Bytes { get; set; }

    /// <summary>Messages of a WebSocket in both directions.</summary>
    public int Messages { get; set; }

    public TimeSpan? Duration { get; set; }
    public bool IsFinished { get; set; }

    /// <summary>Why the request failed, or empty.</summary>
    public string Error { get; set; } = "";

    public MediaKind Media => MediaTypes.Recognize(Address, MimeType, Kind);

    public static IReadOnlyDictionary<string, string> Clean(IEnumerable<KeyValuePair<string, string>> headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers) result[name] = SecretHeaders.Contains(name) ? HiddenValue : value;
        return result;
    }
}

/// <summary>The latest requests of one page, in memory only. All members and events belong to the UI thread.</summary>
public sealed class NetworkLog
{
    public const int Capacity = 3000;

    private readonly List<NetworkEntry> _entries = [];
    private readonly Dictionary<string, NetworkEntry> _running = [];
    private long _count;

    public IReadOnlyList<NetworkEntry> Entries => _entries;

    /// <summary>Whether requests are recorded at all.</summary>
    public bool IsRecording { get; set; } = true;

    /// <summary>Whether opening another page keeps the requests of the one before.</summary>
    public bool KeepsPages { get; set; }

    /// <summary>Whether someone is looking, which is when the progress of running requests is worth its cost.</summary>
    public bool IsWatched { get; set { if (field == value) return; field = value; WatchedChanged?.Invoke(this, EventArgs.Empty); } }

    public event EventHandler? Changed;
    public event EventHandler? WatchedChanged;

    public long NextNumber() => ++_count;

    public void Add(NetworkEntry entry)
    {
        if (!IsRecording) return;
        if (_entries.Count >= Capacity)
        {
            // A long live stream must not push out the playlist it came from.
            var oldest = _entries.FindIndex(e => e.Media is MediaKind.None or MediaKind.Segment);
            var index = Math.Max(0, oldest);
            _running.Remove(_entries[index].RequestId);
            _entries.RemoveAt(index);
        }
        _entries.Add(entry);
        _running[entry.RequestId] = entry;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The unfinished request with this name, if it is recorded.</summary>
    public NetworkEntry? Find(string requestId) => _running.GetValueOrDefault(requestId);

    public void Update(NetworkEntry entry)
    {
        if (entry.IsFinished && _running.GetValueOrDefault(entry.RequestId) == entry) _running.Remove(entry.RequestId);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _entries.Clear();
        _running.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The tab is opening another page.</summary>
    public void OnPageStarting()
    {
        if (!KeepsPages) Clear();
    }
}
