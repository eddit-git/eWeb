using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.Security;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One download in the list, with the actions that make sense for its state.</summary>
public sealed partial class DownloadRow : ObservableObject, IDisposable
{
    private readonly ProfileContext _context;
    private readonly IDialogs _dialogs;

    public DownloadRow(DownloadItem item, ProfileContext context, IDialogs dialogs)
    {
        (Item, _context, _dialogs) = (item, context, dialogs);
        item.PropertyChanged += OnItemChanged;
        Refresh();
    }

    public DownloadItem Item { get; }
    public string Name => Item.FileName;
    public string Source => Item.Page?.Host is { Length: > 0 } page ? page : Item.Address.Host is { Length: > 0 } host ? host : "a page";
    public string Glyph => FileCategory.Of(Item.FileName).Glyph;
    public string Warning => Item.State == DownloadState.Asking ? Item.Warning : "";

    [ObservableProperty] public partial string Detail { get; private set; } = "";
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial string Error { get; private set; } = "";
    [ObservableProperty] public partial string Checksum { get; private set; } = "";

    /// <summary>The file was there when the row was last looked at.</summary>
    [ObservableProperty] public partial bool HasFile { get; private set; }

    public bool ShowsProgress => Item.State is DownloadState.Running or DownloadState.Paused or DownloadState.Queued;
    public bool IsIndeterminate => Item.State == DownloadState.Running && Item.Total is null;
    public bool IsAsking => Item.State == DownloadState.Asking;
    public bool CanPause => Item.State is DownloadState.Running or DownloadState.Queued;
    public bool CanResume => Item.State == DownloadState.Paused || (Item.State == DownloadState.Failed && Item.CanResume);
    public bool CanCancel => Item.State is DownloadState.Running or DownloadState.Paused or DownloadState.Queued;
    public bool CanRetry => Item.CanRetry && !CanResume;
    public bool IsEnded => !Item.IsActive;
    public bool IsFailed => Item.State == DownloadState.Failed;

    public void Refresh()
    {
        var now = DateTimeOffset.UtcNow;
        var size = Item.Total is { } total ? Item.State == DownloadState.Completed ? SiteDataRow.FormatSize(total) : $"{SiteDataRow.FormatSize(Item.Received)} of {SiteDataRow.FormatSize(total)}" : SiteDataRow.FormatSize(Item.Received);
        var parts = Item.State switch
        {
            DownloadState.Asking => ["Waiting for you", Item.Total is { } expected ? SiteDataRow.FormatSize(expected) : "", Source],
            DownloadState.Queued => ["Waiting for another download", size],
            DownloadState.Running => [size, Item.GetSpeed(now) is { } speed ? SiteDataRow.FormatSize((long)speed) + "/s" : "", Item.GetRemaining(now) is { } left ? FormatTime(left) + " left" : ""],
            DownloadState.Paused => ["Paused", size],
            DownloadState.Failed => [Item.Problem.Length > 0 ? Item.Problem : "Failed", Source],
            DownloadState.Cancelled => ["Cancelled", Source],
            _ => new[] { HasFile || !_wasChecked ? "" : "Moved or deleted", size, Source },
        };
        Detail = string.Join("  ·  ", parts.Where(p => p.Length > 0));
        Progress = Item.Total is > 0 and var whole ? 100.0 * Item.Received / whole : 0;
    }

    private bool _wasChecked;

    /// <summary>Asks the disk, which may be slow, away from the window.</summary>
    public async Task CheckFileAsync()
    {
        if (Item.State != DownloadState.Completed) return;
        var path = Item.Path;
        HasFile = await Task.Run(() => File.Exists(path));
        _wasChecked = true;
        Refresh();
    }

    public void Dispose() => Item.PropertyChanged -= OnItemChanged;

    private void OnItemChanged(object? sender, EventArgs e)
    {
        Refresh();
        // Everything that depends on the state.
        OnPropertyChanged(string.Empty);
        if (Item.State == DownloadState.Completed) _ = CheckFileAsync();
    }

    [RelayCommand] private void Keep() => _context.Downloads.Keep(Item);
    [RelayCommand] private void Pause() => _context.Downloads.Pause(Item);
    [RelayCommand] private void Resume() => _context.Downloads.Resume(Item);
    [RelayCommand] private void Cancel() => _context.Downloads.Cancel(Item);
    [RelayCommand] private Task Remove() => _context.Downloads.RemoveAsync([Item]);
    [RelayCommand] private void CopyAddress() => Clipboard.SetText(Item.Address.AbsoluteUri);
    [RelayCommand] private void CopyPath() => Clipboard.SetText(Item.Path);

    [RelayCommand]
    private async Task Retry()
    {
        Error = "";
        try { await _context.Downloads.RetryAsync(Item); }
        catch (DownloadException ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private void Open()
    {
        if (Item.State != DownloadState.Completed) return;
        if (DownloadSafety.CanRunCode(Item.FileName) && !_dialogs.Confirm($"Open {Item.FileName}?", "This file can run code and change this PC. Open it only if you trust where it came from.", "Open")) return;
        Error = ShellFiles.Open(Item.Path) ?? "";
    }

    [RelayCommand] private void OpenFolder() => Error = ShellFiles.Reveal(Item.Path) ?? "";

    [RelayCommand]
    private async Task DeleteFile()
    {
        if (!_dialogs.Confirm("Delete this file?", $"{Item.FileName} goes to the recycle bin and leaves this list.", "Delete", isDangerous: true)) return;
        var path = Item.Path;
        Error = await Task.Run(() => ShellFiles.Recycle(path)) ?? "";
        if (Error.Length == 0) await _context.Downloads.RemoveAsync([Item]);
    }

    [RelayCommand]
    private async Task ComputeChecksum()
    {
        Error = "";
        Checksum = "Reading the file…";
        try
        {
            await using var file = new FileStream(Item.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            Checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { (Checksum, Error) = ("", "The file could not be read."); }
    }

    [RelayCommand] private void CopyChecksum() => Clipboard.SetText(Checksum);

    [RelayCommand]
    private void CompareChecksum()
    {
        var expected = _dialogs.Ask("Compare the checksum", "Paste the SHA-256 checksum that the site gives for this file.", "", "Compare",
            text => Normalize(text) == Checksum ? null : Normalize(text).Length != 64 ? "A SHA-256 checksum has 64 digits and letters from a to f." : "The checksum is different. The file was changed or damaged on the way.");
        if (expected is not null) _dialogs.Inform("The checksum matches", "The file is exactly the one that the checksum was made for.");

        static string Normalize(string text) => string.Concat(text.Where(char.IsAsciiHexDigit)).ToLowerInvariant();
    }

    internal static string FormatTime(TimeSpan time) => time.TotalSeconds < 60 ? $"{Math.Max(1, (int)time.TotalSeconds)} s"
        : time.TotalMinutes < 60 ? $"{(int)time.TotalMinutes} min {time.Seconds} s" : time.TotalHours < 24 ? $"{(int)time.TotalHours} h {time.Minutes} min" : $"{(int)time.TotalDays} days";
}

/// <summary>The downloads that a window may show: those of private windows only in private windows.</summary>
public sealed partial class DownloadList : ObservableObject, IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);
    private readonly ProfileContext _context;
    private readonly IDialogs _dialogs;
    private readonly bool _isPrivate;
    private readonly ObservableCollection<DownloadRow> _rows = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = RefreshInterval };

    public DownloadList(ProfileContext context, IDialogs dialogs, bool isPrivate)
    {
        (_context, _dialogs, _isPrivate) = (context, dialogs, isPrivate);
        Rows = new ReadOnlyObservableCollection<DownloadRow>(_rows);
        ((INotifyCollectionChanged)context.Downloads.Items).CollectionChanged += OnItemsChanged;
        context.Downloads.StateChanged += OnStateChanged;
        _timer.Tick += (_, _) => Refresh();
        Synchronize();
    }

    public ReadOnlyObservableCollection<DownloadRow> Rows { get; }

    /// <summary>Downloads that are running or waiting.</summary>
    [ObservableProperty] public partial int ActiveCount { get; private set; }

    /// <summary>All running downloads together, from 0 to 1.</summary>
    [ObservableProperty] public partial double Progress { get; private set; }

    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;

    /// <summary>A row appeared, left or changed its state.</summary>
    public event EventHandler? Changed;

    public void Dispose()
    {
        _timer.Stop();
        ((INotifyCollectionChanged)_context.Downloads.Items).CollectionChanged -= OnItemsChanged;
        _context.Downloads.StateChanged -= OnStateChanged;
        foreach (var row in _rows) row.Dispose();
        _rows.Clear();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Synchronize();

    private void OnStateChanged(object? sender, DownloadItem item)
    {
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Synchronize()
    {
        var items = _context.Downloads.Items.Where(i => i.IsPrivate == _isPrivate).ToList();
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            if (items.Contains(_rows[i].Item)) continue;
            _rows[i].Dispose();
            _rows.RemoveAt(i);
        }
        for (var i = 0; i < items.Count; i++)
            if (i >= _rows.Count || _rows[i].Item != items[i]) _rows.Insert(i, new DownloadRow(items[i], _context, _dialogs));
        IsEmpty = _rows.Count == 0;
        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        var active = _rows.Where(r => r.ShowsProgress).ToList();
        foreach (var row in active) row.Refresh();
        ActiveCount = _rows.Count(r => r.Item.IsActive);
        var known = active.Where(r => r.Item.Total > 0).ToList();
        Progress = known.Sum(r => r.Item.Total) is > 0 and var total ? (double)known.Sum(r => r.Item.Received) / total : 0;
        _timer.IsEnabled = _rows.Any(r => r.Item.State == DownloadState.Running);
    }
}

/// <summary>The button in the toolbar and its short list.</summary>
public sealed partial class DownloadMenuViewModel : ObservableObject, IDisposable
{
    private const int MaxRows = 5;
    private readonly BrowserWindowViewModel _window;

    public DownloadMenuViewModel(BrowserWindowViewModel window)
    {
        _window = window;
        List = new DownloadList(window.Context, window.Shell.Dialogs, window.IsPrivate);
        List.Changed += (_, _) => Refresh();
        window.Context.Downloads.Started += OnStarted;
        window.Context.Downloads.Finished += OnFinished;
        Refresh();
    }

    public DownloadList List { get; }

    /// <summary>The latest ones of this run, and everything that is not finished.</summary>
    [ObservableProperty] public partial IReadOnlyList<DownloadRow> Latest { get; private set; } = [];

    /// <summary>The button appears with the first download of a run.</summary>
    [ObservableProperty] public partial bool IsShown { get; private set; }

    /// <summary>Show the list by itself.</summary>
    public event EventHandler? Announced;

    /// <summary>Draw attention to the window from outside.</summary>
    public event EventHandler? AttentionRequested;

    public void Dispose()
    {
        _window.Context.Downloads.Started -= OnStarted;
        _window.Context.Downloads.Finished -= OnFinished;
        List.Dispose();
    }

    public void CheckFiles()
    {
        foreach (var row in Latest) _ = row.CheckFileAsync();
    }

    [RelayCommand] private void OpenPage() => _window.OpenInternal("downloads");

    private readonly DateTimeOffset _since = DateTimeOffset.UtcNow.AddMinutes(-1);

    private void Refresh()
    {
        Latest = [.. List.Rows.Where(r => r.Item.IsActive || r.Item.StartedAt >= _since).Take(MaxRows)];
        IsShown = Latest.Count > 0;
    }

    private bool Concerns(DownloadItem item) => item.IsPrivate == _window.IsPrivate && _window.Shell.IsFrontmost(_window);

    private void OnStarted(object? sender, DownloadItem item)
    {
        // A question has to be seen whatever the setting says.
        if (Concerns(item) && (item.Warning.Length > 0 || _window.Context.Settings.Get(BrowserSettings.DownloadQuestion) == DownloadQuestion.Confirm || _window.Context.Settings.Get(BrowserSettings.DownloadNotice) != DownloadNotice.None))
            Announced?.Invoke(this, EventArgs.Empty);
    }

    private void OnFinished(object? sender, DownloadItem item)
    {
        if (!Concerns(item)) return;
        var notice = _window.Context.Settings.Get(BrowserSettings.DownloadNotice);
        if (notice != DownloadNotice.None) Announced?.Invoke(this, EventArgs.Empty);
        if (notice == DownloadNotice.ListAndTaskbar) AttentionRequested?.Invoke(this, EventArgs.Empty);
    }
}

public sealed record DownloadDay(string Title, IReadOnlyList<DownloadRow> Rows);

public sealed partial class DownloadsViewModel : ObservableObject, IDisposable
{
    private const string AllKinds = "All files";
    private readonly TabViewModel _tab;

    public DownloadsViewModel(TabViewModel tab)
    {
        _tab = tab;
        List = new DownloadList(tab.Context, tab.Owner!.Shell.Dialogs, tab.IsPrivate);
        List.Changed += (_, _) => Refresh();
        foreach (var row in List.Rows) _ = row.CheckFileAsync();
        Refresh();
    }

    public DownloadList List { get; }
    public IReadOnlyList<string> Kinds { get; } = [AllKinds, .. FileCategory.All.Select(c => c.Name)];

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Kind { get; set; } = AllKinds;
    [ObservableProperty] public partial IReadOnlyList<DownloadDay> Days { get; private set; } = [];
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";

    public void Dispose() => List.Dispose();

    partial void OnQueryChanged(string value) => Refresh();
    partial void OnKindChanged(string value) => Refresh();

    private void Refresh()
    {
        var query = Query.Trim();
        var rows = List.Rows.Where(r => (Kind == AllKinds || FileCategory.Of(r.Item.FileName).Name == Kind)
            && (query.Length == 0 || r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || r.Source.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        Days = [.. rows.GroupBy(r => DateOnly.FromDateTime(r.Item.StartedAt.LocalDateTime)).Select(g => new DownloadDay(FormatDay(g.Key), [.. g]))];
        EmptyText = rows.Count > 0 ? "" : List.IsEmpty ? "Nothing has been downloaded yet." : "No download matches.";
    }

    [RelayCommand]
    private async Task Download()
    {
        Error = "";
        if (AddressParser.Parse(Address.Trim()) is not { Scheme: "http" or "https" } address) { Error = "Enter the address of a file, such as https://example.com/file.zip."; return; }
        try
        {
            await _tab.Context.Downloads.DownloadAsync(address, null, _tab.IsPrivate);
            Address = "";
        }
        catch (DownloadException ex) { Error = ex.Message; }
    }

    [RelayCommand] private Task Clear() => _tab.Context.Downloads.RemoveAsync([.. List.Rows.Select(r => r.Item)]);

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = _tab.Context.Settings.Get(BrowserSettings.DownloadFolder) is { Length: > 0 } own ? own : ShellFiles.DownloadFolder;
        Error = ShellFiles.Open(folder) ?? "";
    }

    [RelayCommand]
    private void OpenSettings()
    {
        _tab.Owner?.OpenInternal("settings");
        (_tab.Owner?.ActiveTab.Element as SettingsViewModel)?.Select(BrowserSettings.Downloads);
    }

    internal static string FormatDay(DateOnly day)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        return day == today ? "Today" : day == today.AddDays(-1) ? "Yesterday" : day.ToString(day.Year == today.Year ? "dddd, MMMM d" : "MMMM d, yyyy", CultureInfo.InvariantCulture);
    }
}
