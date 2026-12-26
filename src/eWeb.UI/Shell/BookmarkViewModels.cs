using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;

namespace eWeb.UI.Shell;

/// <summary>A folder with how deep it lies.</summary>
public sealed record FolderChoice(long Id, string Title, int Depth)
{
    public string Label => new string(' ', Depth * 3) + Title;

    public static IReadOnlyList<FolderChoice> All(IBookmarkService bookmarks, long? except = null)
    {
        var folders = new List<FolderChoice>();
        foreach (var root in bookmarks.All.Where(b => b.IsFixed)) Add(root, 0);
        return folders;

        void Add(Bookmark folder, int depth)
        {
            // Whatever lies in a folder cannot hold that folder.
            if (folder.Id == except) return;
            folders.Add(new(folder.Id, folder.Title, depth));
            foreach (var child in bookmarks.GetChildren(folder.Id).Where(b => b.IsFolder)) Add(child, depth + 1);
        }
    }
}

/// <summary>The fields of one bookmark or folder while somebody changes them.</summary>
public sealed partial class BookmarkEditor(ProfileContext context, IDialogs dialogs) : ObservableObject
{
    private const int MaxPictureBytes = 5_000_000;
    private Bookmark? _bookmark;
    private byte[]? _icon;

    public bool IsFolder => _bookmark?.IsFolder == true;
    public long Id => _bookmark?.Id ?? 0;

    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string Tags { get; set; } = "";
    [ObservableProperty] public partial bool IsFavorite { get; set; }
    [ObservableProperty] public partial long FolderId { get; set; }
    [ObservableProperty] public partial string Error { get; private set; } = "";
    [ObservableProperty] public partial ImageSource? Picture { get; private set; }
    [ObservableProperty] public partial bool HasOwnPicture { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<FolderChoice> Folders { get; private set; } = [];

    public void Load(Bookmark bookmark)
    {
        _bookmark = bookmark;
        Folders = FolderChoice.All(context.Bookmarks, bookmark.IsFolder ? bookmark.Id : null);
        (Title, Address, Description, IsFavorite, Error) = (bookmark.Title, bookmark.Address, bookmark.Description, bookmark.IsFavorite, "");
        Tags = string.Join(", ", bookmark.Tags);
        FolderId = bookmark.ParentId ?? 0;
        ShowPicture(bookmark.Icon);
        OnPropertyChanged(nameof(IsFolder));
    }

    /// <returns>False if something has to be corrected first.</returns>
    public async Task<bool> SaveAsync()
    {
        if (_bookmark is not { } original || context.Bookmarks.Get(original.Id) is null) return true;
        var address = original.Address;
        if (!IsFolder && Address.Trim() != original.Address)
        {
            if (AddressParser.Parse(Address.Trim()) is not { } parsed) { Error = "This is not an address."; return false; }
            address = parsed.AbsoluteUri;
        }
        if (IsFolder && Title.Trim().Length == 0) { Error = "A folder needs a name."; return false; }
        var changed = original with
        {
            Title = Title.Trim().Length > 0 ? Title.Trim() : address, Address = address, Description = Description.Trim(), IsFavorite = IsFavorite, Icon = _icon,
            Tags = [.. Tags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.TrimStart('#')).Where(t => t.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)],
        };
        try
        {
            await context.Bookmarks.UpdateAsync(changed);
            if (FolderId != original.ParentId) await context.Bookmarks.MoveAsync([original.Id], FolderId, int.MaxValue);
        }
        catch (ArgumentException) { Error = "This folder no longer exists."; return false; }
        if (context.Bookmarks.Get(original.Id) is { } saved) Load(saved);
        return true;
    }

    [RelayCommand]
    private void ChoosePicture()
    {
        if (dialogs.OpenFile("Choose a picture", "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.ico") is not { } path) return;
        byte[]? icon = null;
        try { icon = new FileInfo(path).Length <= MaxPictureBytes ? Pictures.ToIcon(File.ReadAllBytes(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Error = icon is null ? "This picture cannot be used." : "";
        if (icon is not null) ShowPicture(icon);
    }

    [RelayCommand] private void RemovePicture() => ShowPicture(null);

    private void ShowPicture(byte[]? icon)
    {
        _icon = icon;
        HasOwnPicture = icon is not null;
        Picture = Pictures.Decode(icon) ?? (Uri.TryCreate(Address, UriKind.Absolute, out var address) ? Pictures.OfSite(context, address.Host) : null);
    }
}

/// <summary>The star in the address bar and what it opens.</summary>
public sealed partial class StarViewModel : ObservableObject, IDisposable
{
    private readonly BrowserWindowViewModel _window;
    private long? _folder;

    public StarViewModel(BrowserWindowViewModel window)
    {
        _window = window;
        Editor = new BookmarkEditor(window.Context, window.Shell.Dialogs);
        window.Context.Bookmarks.Changed += OnChanged;
    }

    public BookmarkEditor Editor { get; }

    [ObservableProperty] public partial bool IsBookmarked { get; private set; }
    [ObservableProperty] public partial bool IsShown { get; private set; }
    [ObservableProperty] public partial string Heading { get; private set; } = "";

    public event EventHandler? Opened;
    public event EventHandler? Closed;

    public void Follow()
    {
        IsShown = CanBookmark(_window.ActiveTab);
        IsBookmarked = IsShown && _window.Context.Bookmarks.Find(_window.ActiveTab.Address) is not null;
    }

    /// <summary>Bookmarks the page at once, then offers to change the details.</summary>
    public async Task OpenAsync()
    {
        var tab = _window.ActiveTab;
        if (!CanBookmark(tab)) return;
        var bookmarks = _window.Context.Bookmarks;
        var bookmark = bookmarks.Find(tab.Address);
        Heading = bookmark is null ? "Bookmark added" : "Edit bookmark";
        if (bookmark is null)
        {
            var folder = _folder is { } last && bookmarks.Get(last) is { IsFolder: true } ? last : _window.BookmarkBar.FolderId;
            bookmark = await bookmarks.AddAsync(new Bookmark { ParentId = folder, Title = tab.Title, Address = tab.Address.AbsoluteUri });
            await tab.KeepIconAsync();
        }
        Editor.Load(bookmark);
        Opened?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _window.Context.Bookmarks.Changed -= OnChanged;

    [RelayCommand]
    private async Task Done()
    {
        if (!await Editor.SaveAsync()) return;
        // The next page probably belongs to the same place.
        _folder = Editor.FolderId == _window.BookmarkBar.FolderId ? null : Editor.FolderId;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task Remove()
    {
        await _window.Context.Bookmarks.DeleteAsync([Editor.Id]);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    internal static bool CanBookmark(TabViewModel? tab) => tab is not null && tab.Address != TabViewModel.NewTabAddress && tab.Address.Scheme is "http" or "https" or InternalPages.Scheme;

    private void OnChanged(object? sender, EventArgs e) => Follow();
}

/// <summary>A bookmark as a button or a line.</summary>
public sealed record BookmarkEntry(Bookmark Bookmark, ImageSource? Picture)
{
    public string Title => Bookmark.Title;
    public string Glyph => Bookmark.IsFolder ? "\uE8B7" : "\uE774";
    public string Hint => Bookmark.IsFolder ? Bookmark.Title : $"{Bookmark.Title}\n{Bookmark.Address}";

    public static BookmarkEntry From(ProfileContext context, Bookmark bookmark) =>
        new(bookmark, Pictures.Decode(bookmark.Icon) ?? (Uri.TryCreate(bookmark.Address, UriKind.Absolute, out var address) ? Pictures.OfSite(context, address.Host) : null));
}

/// <summary>The row of bookmarks below the address bar.</summary>
public sealed partial class BookmarkBarViewModel : ObservableObject, IDisposable
{
    private readonly BrowserWindowViewModel _window;

    public BookmarkBarViewModel(BrowserWindowViewModel window)
    {
        _window = window;
        window.Context.Bookmarks.Changed += OnChanged;
        window.Context.Icons.Changed += OnChanged;
        window.Context.Settings.Changed += OnSettingChanged;
        Refresh();
    }

    public BrowserWindowViewModel Window => _window;

    [ObservableProperty] public partial IReadOnlyList<BookmarkEntry> Items { get; private set; } = [];
    [ObservableProperty] public partial bool IsShown { get; private set; }

    public void Follow() => IsShown = _window.Context.Settings.Get(BrowserSettings.BookmarkBar) switch
    {
        BookmarkBarMode.Always => true,
        BookmarkBarMode.NewTabOnly => _window.ActiveTab?.Address == TabViewModel.NewTabAddress,
        _ => false,
    };

    public void Dispose()
    {
        _window.Context.Bookmarks.Changed -= OnChanged;
        _window.Context.Icons.Changed -= OnChanged;
        _window.Context.Settings.Changed -= OnSettingChanged;
    }

    /// <summary>A workspace can bring its own folder.</summary>
    public long FolderId => !_window.IsPrivate && _window.Workspace.BookmarkFolderId is { } own && _window.Context.Bookmarks.Get(own) is { IsFolder: true } ? own : Bookmark.BarId;

    public void FollowWorkspace() => Refresh();

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.BookmarkBar) Follow();
    }

    private void Refresh() => Items = [.. _window.Context.Bookmarks.GetChildren(FolderId).Select(b => BookmarkEntry.From(_window.Context, b))];
}
