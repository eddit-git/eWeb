using System.Collections.ObjectModel;
using System.ComponentModel;

namespace eWeb.Core;

public enum TransferState { Running, Paused, Interrupted, Completed, Cancelled }

/// <summary>A file the engine is saving. All members and the event belong to the UI thread.</summary>
public interface ITransfer
{
    event EventHandler? Changed;

    TransferState State { get; }
    long Received { get; }

    /// <summary>Null when the server did not say.</summary>
    long? Total { get; }

    /// <summary>Whether an interrupted transfer can go on from where it stopped.</summary>
    bool CanResume { get; }

    /// <summary>Why the transfer was interrupted, for the user. Empty otherwise.</summary>
    string Problem { get; }

    void Pause();
    void Resume();
    void Cancel();
}

/// <summary>A download a page or eWeb started, waiting for a decision. Nothing reaches its final place before that.</summary>
public sealed class DownloadOffer(Uri address, Uri? page, string path, string mimeType, long? total, bool isPrivate, Func<string?, ITransfer?> decide)
{
    private bool _isDecided;

    public Uri Address { get; } = address;

    /// <summary>The page it came from, if any.</summary>
    public Uri? Page { get; } = page;

    /// <summary>Where the engine would save it.</summary>
    public string Path { get; } = path;

    public string MimeType { get; } = mimeType;
    public long? Total { get; } = total;
    public bool IsPrivate { get; } = isPrivate;

    /// <param name="path">A complete path. A file already there is replaced.</param>
    public ITransfer Accept(string path)
    {
        Decide();
        return decide(path)!;
    }

    public void Refuse()
    {
        Decide();
        decide(null);
    }

    private void Decide()
    {
        if (_isDecided) throw new InvalidOperationException("This download was already decided on.");
        _isDecided = true;
    }
}

public sealed class DownloadException(string message, Exception? inner = null) : Exception(message, inner);

public enum DownloadState
{
    /// <summary>Waits for the user to keep or discard it.</summary>
    Asking,

    /// <summary>Waits for another download to finish.</summary>
    Queued,
    Running,
    Paused,
    Failed,
    Completed,
    Cancelled,
}

/// <summary>One entry of the download list. Its properties change on the UI thread.</summary>
public sealed class DownloadItem : INotifyPropertyChanged
{
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(4);
    private readonly Queue<(DateTimeOffset Time, long Received)> _samples = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public long Id { get; set; }
    public required Uri Address { get; init; }
    public Uri? Page { get; init; }
    public required string Path { get; set; }
    public string MimeType { get; init; } = "";
    public bool IsPrivate { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; set; }
    public DownloadState State { get; set; }
    public long Received { get; set; }
    public long? Total { get; set; }

    /// <summary>Why it failed, or empty.</summary>
    public string Problem { get; set; } = "";

    /// <summary>Why the file deserves a second look, or empty.</summary>
    public string Warning { get; set; } = "";

    public bool CanResume { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public bool IsActive => State is DownloadState.Asking or DownloadState.Queued or DownloadState.Running or DownloadState.Paused;

    /// <summary>Only what a server offers can be fetched again, not data that a page made itself.</summary>
    public bool CanRetry => State is DownloadState.Failed or DownloadState.Cancelled && Address.Scheme is "http" or "https";

    public void AddSample(DateTimeOffset time) => _samples.Enqueue((time, Received));
    public void ForgetSpeed() => _samples.Clear();

    /// <summary>Bytes per second over the last few seconds, or null while there is nothing to measure.</summary>
    public double? GetSpeed(DateTimeOffset now)
    {
        while (_samples.Count > 1 && now - _samples.Peek().Time > SpeedWindow) _samples.Dequeue();
        if (State != DownloadState.Running || _samples.Count == 0) return null;
        var (time, received) = _samples.Peek();
        var seconds = (now - time).TotalSeconds;
        return seconds < 0.5 ? null : Math.Max(0, Received - received) / seconds;
    }

    public TimeSpan? GetRemaining(DateTimeOffset now) =>
        Total is { } total && GetSpeed(now) is > 0 and var speed ? TimeSpan.FromSeconds(Math.Min((total - Received) / speed, TimeSpan.FromDays(99).TotalSeconds)) : null;

    public void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

/// <summary>The downloads of one profile. All members belong to the UI thread.</summary>
public interface IDownloadService
{
    /// <summary>Newest first. Contains private downloads, which are never stored.</summary>
    ReadOnlyObservableCollection<DownloadItem> Items { get; }

    event EventHandler<DownloadItem>? Started;
    event EventHandler<DownloadItem>? Finished;

    /// <summary>An item changed its state.</summary>
    event EventHandler<DownloadItem>? StateChanged;

    /// <summary>Asks the user for a place. Null declines the download.</summary>
    Func<DownloadItem, string?>? ChoosePath { get; set; }

    Task StartAsync();

    /// <summary>Fetches an address as a file, whatever kind of content it is.</summary>
    /// <exception cref="DownloadException">There is nothing to download there.</exception>
    Task DownloadAsync(Uri address, Uri? page, bool isPrivate);

    void Keep(DownloadItem item);
    void Pause(DownloadItem item);
    void Resume(DownloadItem item);

    /// <summary>Stops a download, or declines it while eWeb is still asking.</summary>
    void Cancel(DownloadItem item);

    /// <exception cref="DownloadException">There is nothing to download any more.</exception>
    Task RetryAsync(DownloadItem item);

    /// <summary>Takes entries off the list. The files stay. Active downloads are skipped.</summary>
    Task RemoveAsync(IReadOnlyCollection<DownloadItem> items);

    /// <summary>Removes entries of the past period from the list.</summary>
    Task RemoveSinceAsync(DateTimeOffset since);

    /// <summary>Stops the downloads of private windows and forgets that they existed.</summary>
    void ForgetPrivate();

    /// <summary>Stops everything and stores how far it got.</summary>
    Task StopAsync();
}

public interface IDownloadStore
{
    Task<IReadOnlyList<DownloadItem>> GetAsync();
    Task SaveAsync(DownloadItem item);
    Task DeleteAsync(IReadOnlyCollection<long> ids);
}

public sealed record FileCategory(string Name, string Glyph, IReadOnlyList<string> Extensions)
{
    public static FileCategory Other { get; } = new("Other", "\uE8A5", []);

    /// <summary>Also the names of the folders that downloads are sorted into.</summary>
    public static IReadOnlyList<FileCategory> All { get; } =
    [
        new("Documents", "\uE8A5", [".pdf", ".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".xls", ".xlsx", ".ods", ".csv", ".ppt", ".pptx", ".odp", ".epub", ".mobi", ".html", ".htm", ".json", ".xml"]),
        new("Pictures", "\uE91B", [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".psd"]),
        new("Music", "\uE8D6", [".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus", ".wma", ".mid"]),
        new("Videos", "\uE714", [".mp4", ".mkv", ".webm", ".mov", ".avi", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".flv", ".m3u8", ".mpd"]),
        new("Archives", "\uE8B7", [".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".zst", ".iso", ".cab", ".tgz"]),
        new("Programs", "\uE756", [".exe", ".msi", ".msix", ".appx", ".msixbundle", ".appxbundle", ".apk", ".jar", ".bat", ".cmd", ".ps1", ".vbs", ".dll", ".crx"]),
        Other,
    ];

    public static FileCategory Of(string fileName) => All.FirstOrDefault(c => c.Extensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)) ?? Other;
}