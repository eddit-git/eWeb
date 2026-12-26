using System.Collections.ObjectModel;
using eWeb.Core;
using eWeb.Security;
using Microsoft.Extensions.Logging;

namespace eWeb.Network;

/// <summary>Decides where the engine saves files, how many it loads at once, and remembers them.</summary>
public sealed class DownloadService : IDownloadService
{
    private readonly IBrowserEngine _engine;
    private readonly IDownloadStore _store;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<DownloadService> _logger;
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly Dictionary<DownloadItem, DownloadOffer> _offers = [];
    private readonly Dictionary<DownloadItem, ITransfer> _transfers = [];
    private readonly List<Task> _saves = [];
    private bool _isStopping;

    public DownloadService(IBrowserEngine engine, IDownloadStore store, ISettingsService settings, TimeProvider time, ILogger<DownloadService> logger)
    {
        (_engine, _store, _settings, _time, _logger) = (engine, store, settings, time, logger);
        Items = new ReadOnlyObservableCollection<DownloadItem>(_items);
        engine.DownloadOffered += (_, offer) => OnOffered(offer);
        settings.Changed += setting => { if (setting == BrowserSettings.ParallelDownloads) StartQueued(); };
    }

    public ReadOnlyObservableCollection<DownloadItem> Items { get; }
    public Func<DownloadItem, string?>? ChoosePath { get; set; }

    public event EventHandler<DownloadItem>? Started;
    public event EventHandler<DownloadItem>? Finished;
    public event EventHandler<DownloadItem>? StateChanged;

    public async Task StartAsync()
    {
        var stored = await _store.GetAsync();
        var days = _settings.Get(BrowserSettings.DownloadDays);
        var expired = days == 0 ? [] : stored.Where(i => i.StartedAt < _time.GetUtcNow().AddDays(-days)).ToList();
        if (expired.Count > 0) await _store.DeleteAsync([.. expired.Select(i => i.Id)]);
        foreach (var item in stored.Except(expired))
        {
            // eWeb ended without getting the chance to say so.
            if (item.IsActive) (item.State, item.Problem, item.EndedAt) = (DownloadState.Failed, "eWeb was closed.", item.StartedAt);
            _items.Add(item);
        }
    }

    public Task DownloadAsync(Uri address, Uri? page, bool isPrivate) => _engine.DownloadAsync(address, page, isPrivate);

    public void Keep(DownloadItem item)
    {
        if (item.State != DownloadState.Asking || !_offers.TryGetValue(item, out var offer)) return;
        Accept(item, offer);
    }

    public void Pause(DownloadItem item)
    {
        if (item.State is DownloadState.Queued) { SetState(item, DownloadState.Paused); return; }
        if (item.State == DownloadState.Running && _transfers.TryGetValue(item, out var transfer)) transfer.Pause();
    }

    public void Resume(DownloadItem item)
    {
        if (item.State is not (DownloadState.Paused or DownloadState.Failed) || !_transfers.ContainsKey(item)) return;
        (item.Problem, item.EndedAt) = ("", null);
        SetState(item, DownloadState.Queued);
        StartQueued();
    }

    public void Cancel(DownloadItem item)
    {
        if (_offers.Remove(item, out var offer))
        {
            offer.Refuse();
            item.EndedAt = _time.GetUtcNow();
            SetState(item, DownloadState.Cancelled);
            return;
        }
        if (_transfers.TryGetValue(item, out var transfer)) transfer.Cancel();
    }

    public async Task RetryAsync(DownloadItem item)
    {
        if (!item.CanRetry) return;
        await _engine.DownloadAsync(item.Address, item.Page, item.IsPrivate);
        await RemoveAsync([item]);
    }

    public async Task RemoveAsync(IReadOnlyCollection<DownloadItem> items)
    {
        var removed = items.Where(i => !i.IsActive).ToList();
        foreach (var item in removed)
        {
            // A failed transfer still holds its page and a partial file, in case somebody resumes it.
            if (_transfers.Remove(item, out var transfer)) transfer.Cancel();
            _items.Remove(item);
        }
        await Task.WhenAll(_saves);
        if (removed.Where(i => i.Id != 0).Select(i => i.Id).ToList() is { Count: > 0 } ids) await _store.DeleteAsync(ids);
    }

    public Task RemoveSinceAsync(DateTimeOffset since) => RemoveAsync([.. _items.Where(i => i.StartedAt >= since && !i.IsPrivate)]);

    public void ForgetPrivate()
    {
        foreach (var item in _items.Where(i => i.IsPrivate).ToList())
        {
            Cancel(item);
            _transfers.Remove(item);
            _items.Remove(item);
        }
    }

    public async Task StopAsync()
    {
        _isStopping = true;
        foreach (var item in _items.Where(i => i.IsActive).ToList())
        {
            if (_offers.Remove(item, out var offer)) offer.Refuse();
            if (_transfers.Remove(item, out var transfer)) transfer.Cancel();
            (item.Problem, item.EndedAt) = ("eWeb was closed.", _time.GetUtcNow());
            SetState(item, DownloadState.Failed);
        }
        foreach (var transfer in _transfers.Values) transfer.Cancel();
        _transfers.Clear();
        await Task.WhenAll(_saves);
    }

    private void OnOffered(DownloadOffer offer)
    {
        var name = DownloadSafety.CleanFileName(Path.GetFileName(offer.Path));
        var item = new DownloadItem
        {
            Address = offer.Address, Page = offer.Page, Path = ChooseFreePath(name, Path.GetDirectoryName(offer.Path)!), MimeType = offer.MimeType, Total = offer.Total,
            IsPrivate = offer.IsPrivate, StartedAt = _time.GetUtcNow(), State = DownloadState.Asking,
            Warning = DownloadSafety.Inspect(name, offer.MimeType, offer.Address) ?? "",
        };
        _offers[item] = offer;
        _items.Insert(0, item);
        Started?.Invoke(this, item);
        if (item.Warning.Length == 0 && _settings.Get(BrowserSettings.DownloadQuestion) != DownloadQuestion.Confirm) Accept(item, offer);
    }

    private void Accept(DownloadItem item, DownloadOffer offer)
    {
        if (_settings.Get(BrowserSettings.DownloadQuestion) == DownloadQuestion.Place && ChoosePath is not null)
        {
            if (ChoosePath(item) is not { } chosen) { Cancel(item); return; }
            // The window for choosing asks before replacing a file.
            item.Path = chosen;
        }
        else item.Path = ChooseFreePath(item.FileName, Path.GetDirectoryName(item.Path)!, item);

        _offers.Remove(item);
        ITransfer transfer;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
            transfer = offer.Accept(item.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The folder for a download could not be created: {Reason}", ex.GetType().Name);
            offer.Refuse();
            (item.Problem, item.EndedAt) = ("The folder for downloads cannot be used.", _time.GetUtcNow());
            SetState(item, DownloadState.Failed);
            return;
        }
        _transfers[item] = transfer;
        transfer.Changed += (_, _) => OnTransferChanged(item, transfer);
        SetState(item, DownloadState.Queued);
        StartQueued();
        // Chromium has begun already. One that has to wait its turn is held back.
        if (item.State == DownloadState.Queued) transfer.Pause();
        else OnTransferChanged(item, transfer);
    }

    private void StartQueued()
    {
        var limit = _settings.Get(BrowserSettings.ParallelDownloads);
        // The oldest is at the end of the list.
        foreach (var item in _items.Reverse().Where(i => i.State == DownloadState.Queued).ToList())
        {
            if (limit > 0 && _items.Count(i => i.State == DownloadState.Running) >= limit) return;
            if (!_transfers.TryGetValue(item, out var transfer)) continue;
            item.ForgetSpeed();
            SetState(item, DownloadState.Running);
            transfer.Resume();
        }
    }

    private void OnTransferChanged(DownloadItem item, ITransfer transfer)
    {
        if (_isStopping || !_transfers.ContainsKey(item)) return;
        item.Received = transfer.Received;
        item.Total = transfer.Total ?? item.Total;
        item.CanResume = transfer.CanResume;
        var state = transfer.State switch
        {
            TransferState.Running => DownloadState.Running,
            // Held back by the queue rather than by the user.
            TransferState.Paused => item.State == DownloadState.Queued ? DownloadState.Queued : DownloadState.Paused,
            TransferState.Completed => DownloadState.Completed,
            TransferState.Cancelled => DownloadState.Cancelled,
            _ => DownloadState.Failed,
        };
        // It may still send what was on its way when it was told to wait.
        if (item.State == DownloadState.Queued && state == DownloadState.Running) return;
        if (state == DownloadState.Running) item.AddSample(_time.GetUtcNow());
        if (state == item.State) return;

        item.Problem = transfer.Problem;
        item.ForgetSpeed();
        if (state is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed) item.EndedAt = _time.GetUtcNow();
        if (state is DownloadState.Completed or DownloadState.Cancelled) _transfers.Remove(item);
        if (state == DownloadState.Completed) item.Total = item.Received;
        SetState(item, state);
        if (state is DownloadState.Completed or DownloadState.Failed) Finished?.Invoke(this, item);
        StartQueued();
    }

    private void SetState(DownloadItem item, DownloadState state)
    {
        item.State = state;
        item.NotifyChanged();
        StateChanged?.Invoke(this, item);
        if (item.IsPrivate || state == DownloadState.Asking) return;
        _saves.RemoveAll(t => t.IsCompleted);
        _saves.Add(SaveAsync(item, _saves.LastOrDefault() ?? Task.CompletedTask));
    }

    // One after the other, because the first one decides the id.
    private async Task SaveAsync(DownloadItem item, Task previous)
    {
        await previous;
        try { await _store.SaveAsync(item); }
        catch (Exception ex) { _logger.LogError(ex, "A download could not be recorded"); }
    }

    private string ChooseFreePath(string name, string engineFolder, DownloadItem? self = null)
    {
        var folder = _settings.Get(BrowserSettings.DownloadFolder) is { Length: > 0 } own ? own : engineFolder;
        var category = FileCategory.Of(name);
        if (_settings.Get(BrowserSettings.SortDownloads) && category != FileCategory.Other && !Path.GetFileName(folder).Equals(category.Name, StringComparison.OrdinalIgnoreCase)) folder = Path.Combine(folder, category.Name);
        var taken = _items.Where(i => i != self && i.IsActive).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (var number = 0; ; number++)
        {
            var path = Path.Combine(folder, number == 0 ? name : $"{stem} ({number}){extension}");
            if (!File.Exists(path) && !Directory.Exists(path) && !taken.Contains(path)) return path;
        }
    }
}
