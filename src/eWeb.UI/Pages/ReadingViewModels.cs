using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record ReadingRow(ReadingItem Item, ImageSource? Picture)
{
    public string Title => Item.Title;
    public string Excerpt => Item.Excerpt;
    public bool IsRead => Item.ReadAt is not null;
    public bool HasArticle => Item.HasArticle;
    public string ReadLabel => IsRead ? "Mark as unread" : "Mark as read";
    public string Detail => string.Join("  ·  ", new[] { Item.Host, Item.Minutes > 0 ? $"{Item.Minutes} min" : "", "added " + Item.AddedAt.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Item.HasArticle ? "text saved" : "" }.Where(p => p.Length > 0));
}

/// <summary>eweb://reading</summary>
public sealed partial class ReadingListViewModel : ObservableObject, IDisposable
{
    private const string Unread = "Unread", Read = "Read", All = "All";
    private readonly TabViewModel _tab;
    private readonly IReadingList _list;

    public ReadingListViewModel(TabViewModel tab)
    {
        (_tab, _list) = (tab, tab.Context.ReadingList);
        _list.Changed += OnChanged;
        Refresh();
    }

    public IReadOnlyList<string> Filters { get; } = [Unread, Read, All];

    [ObservableProperty] public partial string Filter { get; set; } = Unread;
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ReadingRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";

    public void Dispose() => _list.Changed -= OnChanged;

    internal static bool Matches(ReadingItem item, string query) => item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || item.Address.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Excerpt.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    [RelayCommand]
    private async Task Open(ReadingRow row)
    {
        await _list.SetReadAsync(row.Item.Id, true);
        _tab.Open(new Uri(row.Item.Address));
    }

    [RelayCommand]
    private async Task OpenText(ReadingRow row)
    {
        if (await _list.GetArticleAsync(row.Item.Id) is not { } article) return;
        await _list.SetReadAsync(row.Item.Id, true);
        _tab.Owner?.OpenReader(new Uri(row.Item.Address), article);
    }

    [RelayCommand] private Task ToggleRead(ReadingRow row) => _list.SetReadAsync(row.Item.Id, !row.IsRead);
    [RelayCommand] private Task Delete(ReadingRow row) => _list.DeleteAsync([row.Item.Id]);

    partial void OnFilterChanged(string value) => Refresh();
    partial void OnQueryChanged(string value) => Refresh();
    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var query = Query.Trim();
        Rows = [.. _list.Items.Where(i => (Filter == All || i.ReadAt is null == (Filter == Unread)) && (query.Length == 0 || Matches(i, query))).Select(i => new ReadingRow(i, Pictures.OfSite(_tab.Context, i.Host)))];
        EmptyText = Rows.Count > 0 ? "" : query.Length > 0 ? "Nothing matches." : Filter == Read ? "Nothing has been read yet." : "Nothing here. Choose Add to the reading list in the menu of eWeb to read a page later.";
    }
}

/// <summary>eweb://reader: the text of a page and nothing else.</summary>
public sealed partial class ReaderViewModel : ObservableObject
{
    private readonly TabViewModel _tab;

    public ReaderViewModel(TabViewModel tab)
    {
        _tab = tab;
        Source = ReadSource(tab.Address);
        Article = tab.Article;
        if (Article is null) _ = LoadAsync();
        else tab.SetTitle(Article.Title);
    }

    /// <summary>The page that the text came from.</summary>
    public Uri? Source { get; }

    public string Host => Source?.Host ?? "";
    public string Summary => Article is null ? "" : string.Join("  ·  ", new[] { Article.Byline, Host, $"{Article.Minutes} min" }.Where(p => p.Length > 0));

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Summary))] public partial Article? Article { get; private set; }
    [ObservableProperty] public partial string Problem { get; private set; } = "";

    public int TextSize => _tab.Context.Settings.Get(BrowserSettings.ReaderTextSize);

    public static Uri AddressOf(Uri page) => new($"{InternalPages.Scheme}://reader?page={Uri.EscapeDataString(page.AbsoluteUri)}");

    internal static Uri? ReadSource(Uri address) => address.Query.StartsWith("?page=", StringComparison.Ordinal)
        && Uri.TryCreate(Uri.UnescapeDataString(address.Query["?page=".Length..]), UriKind.Absolute, out var page) && page.Scheme is "http" or "https" ? page : null;

    [RelayCommand]
    private void ChangeSize(string step)
    {
        var settings = _tab.Context.Settings;
        settings.Set(BrowserSettings.ReaderTextSize, (int)Math.Clamp(TextSize + int.Parse(step, CultureInfo.InvariantCulture), BrowserSettings.ReaderTextSize.Minimum, BrowserSettings.ReaderTextSize.Maximum));
        OnPropertyChanged(nameof(TextSize));
    }

    [RelayCommand] private void OpenSource() { if (Source is not null) _tab.Open(Source); }

    private async Task LoadAsync()
    {
        if (Source is not null && _tab.Context.ReadingList.Find(Source) is { HasArticle: true } item) Article = await _tab.Context.ReadingList.GetArticleAsync(item.Id);
        if (Article is null) Problem = "The text of this page is not saved. Open the page and choose reader mode again.";
        else _tab.SetTitle(Article.Title);
    }
}
