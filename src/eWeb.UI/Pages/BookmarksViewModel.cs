using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>Something on the left that decides which bookmarks are shown: a folder, a tag or a collection that eWeb makes.</summary>
public sealed record BookmarkPlace(string Key, string Title, string Glyph, int Depth = 0)
{
    public long? FolderId { get; init; }
    public string Count { get; init; } = "";
    public Thickness Indent => new(Depth * 14, 0, 0, 0);
}

public enum DropPlace { None, Before, Into, After }

/// <summary>One bookmark or folder in the list.</summary>
public sealed partial class BookmarkRow(Bookmark bookmark, ProfileContext context, string folder) : ObservableObject
{
    public Bookmark Bookmark { get; } = bookmark;
    public string Title => Bookmark.Title;
    public string Glyph => Bookmark.IsFolder ? "\uE8B7" : "\uE774";
    public ImageSource? Picture { get; } = BookmarkEntry.From(context, bookmark).Picture;
    public string Detail { get; } = string.Join("  ·  ", new[] { bookmark.IsFolder ? Count(context.Bookmarks.GetChildren(bookmark.Id).Count) : bookmark.Address, folder, bookmark.Description }.Where(t => t.Length > 0));
    public string Tags { get; } = string.Join("  ", bookmark.Tags.Select(t => "#" + t));
    public bool IsFavorite => Bookmark.IsFavorite;

    public string Problem => Bookmark.Health switch
    {
        LinkHealth.Missing => "This page no longer exists",
        LinkHealth.Unreachable => "The site did not answer",
        _ => "",
    };

    /// <summary>Where something that is being dragged would go.</summary>
    [ObservableProperty] public partial DropPlace Drop { get; set; }

    internal static string Count(int number) => number == 1 ? "1 item" : $"{number:N0} items";
}

/// <summary>eweb://bookmarks</summary>
public sealed partial class BookmarksViewModel : ObservableObject, IDisposable
{
    private const string Recent = "recent", Favorites = "favorites", Duplicates = "duplicates", Broken = "broken", FolderPrefix = "folder:", TagPrefix = "tag:";
    private const int RecentLimit = 50;
    private const int MaxFileBytes = 100_000_000;
    private const int HealthBatch = 25;

    private readonly TabViewModel _tab;
    private readonly IBookmarkService _bookmarks;
    private CancellationTokenSource? _checking;
    private bool _isRefreshing;

    public BookmarksViewModel(TabViewModel tab)
    {
        _tab = tab;
        _bookmarks = tab.Context.Bookmarks;
        Editor = new BookmarkEditor(tab.Context, Dialogs);
        _bookmarks.Changed += OnChanged;
        tab.Context.Icons.Changed += OnChanged;
        Refresh();
    }

    public BookmarkEditor Editor { get; }
    public IReadOnlyList<SettingChoice> Orders { get; } = [new(BookmarkOrder.Title, "By name"), new(BookmarkOrder.Address, "By address"), new(BookmarkOrder.NewestFirst, "Newest first"), new(BookmarkOrder.OldestFirst, "Oldest first")];

    [ObservableProperty] public partial IReadOnlyList<BookmarkPlace> Places { get; private set; } = [];
    [ObservableProperty] public partial BookmarkPlace? Place { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<BookmarkRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial string Heading { get; private set; } = "";
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial bool IsEditing { get; private set; }
    [ObservableProperty] public partial bool IsChecking { get; private set; }

    /// <summary>The folder in view, in which things can be added and arranged.</summary>
    public long? FolderId => Query.Trim().Length == 0 ? Place?.FolderId : null;

    public bool IsFolder => FolderId is not null;

    internal BrowserWindowViewModel? Window => _tab.Owner;

    private IDialogs Dialogs => _tab.Owner!.Shell.Dialogs;

    public void Dispose()
    {
        _checking?.Cancel();
        _bookmarks.Changed -= OnChanged;
        _tab.Context.Icons.Changed -= OnChanged;
    }

    // ---- Opening ----

    public void Open(BookmarkRow row, bool inNewTab)
    {
        if (row.Bookmark.IsFolder) ShowFolder(row.Bookmark.Id);
        else if (inNewTab) _tab.Owner?.NewTab(new Uri(row.Bookmark.Address), activate: false);
        else _tab.Open(new Uri(row.Bookmark.Address));
    }

    public void ShowFolder(long id)
    {
        Query = "";
        Place = Places.FirstOrDefault(p => p.FolderId == id) ?? Place;
    }

    /// <summary>Opens the editor for a bookmark, wherever it lies.</summary>
    public void Edit(Bookmark bookmark)
    {
        if (bookmark.IsFixed) { ShowFolder(bookmark.Id); return; }
        if (Rows.All(r => r.Bookmark.Id != bookmark.Id)) ShowFolder(bookmark.ParentId!.Value);
        Editor.Load(bookmark);
        IsEditing = true;
    }

    [RelayCommand] private void EditRow(BookmarkRow row) => Edit(row.Bookmark);
    [RelayCommand] private void CloseEditor() => IsEditing = false;

    [RelayCommand]
    private async Task Save()
    {
        if (await Editor.SaveAsync()) IsEditing = false;
    }

    // ---- Changing ----

    [RelayCommand]
    private async Task AddFolder()
    {
        var parent = FolderId ?? Bookmark.OtherId;
        if (Dialogs.Ask("New folder", "", "", "Create", text => text.Trim().Length == 0 ? "Enter a name." : null) is not { } name) return;
        await _bookmarks.AddAsync(new Bookmark { ParentId = parent, IsFolder = true, Title = name.Trim() });
    }

    [RelayCommand]
    private async Task AddBookmark()
    {
        var parent = FolderId ?? Bookmark.OtherId;
        if (Dialogs.Ask("New bookmark", "Enter the address of a page.", "", "Add", text => AddressParser.Parse(text.Trim()) is null ? "This is not an address." : null) is not { } text) return;
        var address = AddressParser.Parse(text.Trim())!;
        Edit(await _bookmarks.AddAsync(new Bookmark { ParentId = parent, Title = address.Host.Length > 0 ? address.Host : address.AbsoluteUri, Address = address.AbsoluteUri }));
    }

    public async Task DeleteAsync(IReadOnlyList<BookmarkRow> rows)
    {
        if (rows.Count == 0) return;
        var inside = rows.Where(r => r.Bookmark.IsFolder).Sum(r => _bookmarks.GetChildren(r.Bookmark.Id).Count);
        if ((rows.Count > 1 || inside > 0) && !Dialogs.Confirm(rows.Count == 1 ? $"Delete the folder {rows[0].Title}?" : $"Delete {rows.Count} bookmarks?", inside > 0 ? "Everything in the folders is deleted too." : "This cannot be undone.", "Delete", isDangerous: true)) return;
        IsEditing = false;
        await _bookmarks.DeleteAsync([.. rows.Select(r => r.Bookmark.Id)]);
    }

    [RelayCommand] private Task DeleteRow(BookmarkRow row) => DeleteAsync([row]);
    [RelayCommand] private Task ToggleFavorite(BookmarkRow row) => _bookmarks.UpdateAsync(row.Bookmark with { IsFavorite = !row.IsFavorite });
    [RelayCommand] private async Task Sort(BookmarkOrder order) { if (FolderId is { } folder) await _bookmarks.SortAsync(folder, order); }

    /// <summary>Puts bookmarks next to or into another one.</summary>
    public async Task MoveAsync(IReadOnlyList<long> ids, BookmarkRow? target, DropPlace place)
    {
        if (FolderId is not { } folder || place == DropPlace.None) return;
        if (target is null) await MoveToAsync(ids, folder);
        else if (place == DropPlace.Into) await MoveToAsync(ids, target.Bookmark.Id);
        else
        {
            var index = Rows.ToList().FindIndex(r => r.Bookmark.Id == target.Bookmark.Id) + (place == DropPlace.After ? 1 : 0);
            await _bookmarks.MoveAsync(ids, folder, index);
        }
    }

    public async Task MoveToAsync(IReadOnlyList<long> ids, long folder)
    {
        try { await _bookmarks.MoveAsync(ids, folder, int.MaxValue); }
        catch (ArgumentException ex) { Message = ex.Message.Split(" (Parameter")[0]; }
    }

    /// <summary>Moves with the keyboard.</summary>
    public async Task MoveByAsync(BookmarkRow row, int step)
    {
        if (FolderId is not { } folder) return;
        var index = Rows.ToList().FindIndex(r => r.Bookmark.Id == row.Bookmark.Id);
        if (index + step < 0 || index + step >= Rows.Count) return;
        await _bookmarks.MoveAsync([row.Bookmark.Id], folder, step > 0 ? index + step + 1 : index + step);
    }

    // ---- Files ----

    [RelayCommand]
    private async Task Import()
    {
        if (Dialogs.OpenFile("Import bookmarks", "Bookmark files|*.html;*.htm") is not { } path) return;
        IReadOnlyList<BookmarkNode> nodes;
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) { Message = "This file is too large."; return; }
            nodes = BookmarkHtml.Read(await File.ReadAllTextAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "The file could not be read."; return; }
        if (nodes.Count == 0) { Message = "There are no bookmarks in this file."; return; }

        int count;
        if (_bookmarks.All.All(b => b.IsFixed))
        {
            // The first bookmarks may go where the other browser had them.
            count = await _bookmarks.ImportAsync([.. nodes.Where(n => n.IsBar).SelectMany(n => n.Children)], Bookmark.BarId)
                + await _bookmarks.ImportAsync([.. nodes.Where(n => !n.IsBar)], Bookmark.OtherId);
        }
        else count = await _bookmarks.ImportAsync([new BookmarkNode($"Imported {DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}", null, "", null, [], nodes)], Bookmark.OtherId);
        Message = $"{count:N0} bookmarks were imported.";
    }

    [RelayCommand]
    private async Task Export()
    {
        if (Dialogs.SaveFile("Export bookmarks", $"bookmarks-{DateTime.Now:yyyy-MM-dd}.html", "Bookmark files|*.html") is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, BookmarkHtml.Write(_bookmarks.GetChildren(Bookmark.BarId), _bookmarks.GetChildren(Bookmark.OtherId), _bookmarks.GetChildren));
            Message = "The bookmarks were exported. Anyone who can open the file can read them.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "The file could not be written."; }
    }

    // ---- Broken links ----

    [RelayCommand]
    private async Task CheckLinks()
    {
        if (IsChecking) { _checking?.Cancel(); return; }
        var byAddress = _bookmarks.All.Where(b => !b.IsFolder && Uri.TryCreate(b.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https").ToLookup(b => new Uri(b.Address), b => b.Id);
        if (byAddress.Count == 0) { Message = "There is nothing to check."; return; }
        if (!Dialogs.Confirm($"Check {byAddress.Count:N0} bookmarks?", "eWeb asks every bookmarked site whether the page still exists. The sites see your network address, but no cookies.", "Check")) return;

        using var cancellation = _checking = new CancellationTokenSource();
        IsChecking = true;
        var found = new Dictionary<long, LinkHealth>();
        var (done, bad) = (0, 0);
        try
        {
            // Reports come back to this thread one at a time.
            await _tab.Context.Links.CheckAsync([.. byAddress.Select(g => g.Key)], (address, health) =>
            {
                foreach (var id in byAddress[address]) found[id] = health;
                done++;
                if (health != LinkHealth.Good) bad++;
                Message = $"Checked {done:N0} of {byAddress.Count:N0}";
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _checking = null;
            IsChecking = false;
        }
        foreach (var part in found.Chunk(HealthBatch * 20)) await _bookmarks.SetHealthAsync(part.ToDictionary());
        Message = $"Checked {done:N0} bookmarks. " + (bad == 0 ? "All of them answer." : $"{bad:N0} did not lead to a page.");
        if (bad > 0) Place = Places.FirstOrDefault(p => p.Key == Broken) ?? Place;
    }

    // ---- Showing ----

    partial void OnQueryChanged(string value) => ShowRows();

    partial void OnPlaceChanged(BookmarkPlace? value)
    {
        if (_isRefreshing || value is null) return;
        IsEditing = false;
        if (Query.Length > 0) Query = "";
        else ShowRows();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var duplicates = _bookmarks.GetDuplicates().Sum(g => g.Count);
        var broken = _bookmarks.All.Count(b => b.Health is LinkHealth.Missing or LinkHealth.Unreachable);
        var favorites = _bookmarks.All.Count(b => b.IsFavorite);
        var places = new List<BookmarkPlace>();
        places.AddRange(FolderChoice.All(_bookmarks).Select(f => new BookmarkPlace(FolderPrefix + f.Id, f.Title, "\uE8B7", f.Depth) { FolderId = f.Id }));
        places.Add(new(Recent, "Recently added", "\uE823"));
        if (favorites > 0) places.Add(new(Favorites, "Favorites", "\uE735") { Count = favorites.ToString("N0", CultureInfo.CurrentCulture) });
        if (duplicates > 0) places.Add(new(Duplicates, "Duplicates", "\uE8C8") { Count = duplicates.ToString("N0", CultureInfo.CurrentCulture) });
        if (broken > 0) places.Add(new(Broken, "Broken links", "\uE7BA") { Count = broken.ToString("N0", CultureInfo.CurrentCulture) });
        places.AddRange(_bookmarks.Tags.Select(t => new BookmarkPlace(TagPrefix + t, "#" + t, "\uE8EC")));

        var key = Place?.Key;
        _isRefreshing = true;
        Places = places;
        Place = places.FirstOrDefault(p => p.Key == key) ?? places[0];
        _isRefreshing = false;
        ShowRows();
    }

    private void ShowRows()
    {
        var query = Query.Trim();
        var place = Place ?? Places[0];
        var found = query.Length > 0 ? _bookmarks.Search(query)
            : place.FolderId is { } folder ? _bookmarks.GetChildren(folder)
            : place.Key switch
            {
                Recent => [.. _bookmarks.All.Where(b => !b.IsFolder).OrderByDescending(b => b.AddedAt).Take(RecentLimit)],
                Favorites => [.. _bookmarks.All.Where(b => b.IsFavorite)],
                Duplicates => [.. _bookmarks.GetDuplicates().SelectMany(g => g)],
                Broken => [.. _bookmarks.All.Where(b => b.Health is LinkHealth.Missing or LinkHealth.Unreachable)],
                _ => (IReadOnlyList<Bookmark>)[.. _bookmarks.All.Where(b => b.Tags.Contains(place.Key[TagPrefix.Length..], StringComparer.CurrentCultureIgnoreCase))],
            };
        var isFolder = query.Length == 0 && place.FolderId is not null;
        Rows = [.. found.Select(b => new BookmarkRow(b, _tab.Context, isFolder || b.ParentId is not { } parent ? "" : $"in {_bookmarks.Get(parent)?.Title}"))];
        Heading = query.Length > 0 ? "Search results" : place.Title;
        EmptyText = Rows.Count > 0 ? "" : query.Length > 0 ? "No bookmark matches." : isFolder ? "This folder is empty. Use the star beside the address to bookmark a page, or drag bookmarks here." : "Nothing here.";
        OnPropertyChanged(nameof(FolderId));
        OnPropertyChanged(nameof(IsFolder));
    }
}
