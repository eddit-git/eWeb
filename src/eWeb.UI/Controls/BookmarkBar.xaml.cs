using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Lays children out in a row and leaves out those that do not fit.</summary>
public sealed class FittingPanel : Panel
{
    /// <summary>How many children have a place.</summary>
    public int Fitting { get; private set; }

    public event EventHandler? FittingChanged;

    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, available.Height));
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (x, fitting) = (0.0, 0);
        foreach (UIElement child in InternalChildren)
        {
            var width = child.DesiredSize.Width;
            var fits = x + width <= final.Width + 0.5;
            // Hidden keeps its size known, and cannot be reached with the keyboard.
            child.Visibility = fits ? Visibility.Visible : Visibility.Hidden;
            child.Arrange(new Rect(fits ? x : 0, 0, width, final.Height));
            if (fits) fitting++;
            // Nothing follows after the first one that has no place, or the order would be broken.
            x = fits ? x + width : double.MaxValue;
        }
        if (fitting != Fitting)
        {
            Fitting = fitting;
            Dispatcher.BeginInvoke(() => FittingChanged?.Invoke(this, EventArgs.Empty));
        }
        return final;
    }
}

/// <summary>The row of bookmarks. Bookmarks can be dragged to another place, and links can be dropped on it.</summary>
public sealed partial class BookmarkBar : UserControl
{
    private FittingPanel? _panel;
    private BookmarkBarViewModel? _model;
    private Point? _pressedAt;

    public BookmarkBar()
    {
        InitializeComponent();
        Loaded += (_, _) => FollowPanel();
        IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(FollowPanel, System.Windows.Threading.DispatcherPriority.Loaded);
        DataContextChanged += (_, _) =>
        {
            if (_model is not null) _model.PropertyChanged -= OnModelChanged;
            _model = DataContext as BookmarkBarViewModel;
            if (_model is not null) _model.PropertyChanged += OnModelChanged;
            Update();
        };
    }

    private BrowserWindowViewModel Window => _model!.Window;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookmarkBarViewModel.Items)) Update();
    }

    private void FollowPanel()
    {
        if (_panel is not null || FindPanel(List) is not { } panel) return;
        _panel = panel;
        panel.FittingChanged += (_, _) => Update();
        Update();
    }

    private void Update()
    {
        if (_model is null) return;
        Empty.Visibility = _model.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        More.Visibility = _panel is not null && _model.Items.Count > _panel.Fitting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnItem(object sender, RoutedEventArgs e)
    {
        var entry = EntryOf(sender);
        if (entry.Bookmark.IsFolder) OpenBelow(Menus.ForFolder(Window, Window.Context.Bookmarks.GetChildren(entry.Bookmark.Id)), (UIElement)sender);
        else Open(entry, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnItemDown(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = e.ChangedButton == MouseButton.Left ? e.GetPosition(this) : null;
        if (e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        var entry = EntryOf(sender);
        if (entry.Bookmark.IsFolder) Window.OpenAll(entry.Bookmark);
        else Open(entry, inNewTab: true);
    }

    private void OnItemMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed || !BookmarkDrag.IsFarEnough(e.GetPosition(this) - start)) return;
        _pressedAt = null;
        BookmarkDrag.Start((DependencyObject)sender, [EntryOf(sender).Bookmark]);
    }

    private void OnItemMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var menu = Menus.ForBookmark(Window, EntryOf(sender).Bookmark);
        if (e.CursorLeft < 0) OpenBelow(menu, (UIElement)sender);
        else menu.IsOpen = true;
    }

    private void OnMore(object sender, RoutedEventArgs e) => OpenBelow(Menus.ForFolder(Window, [.. _model!.Items.Skip(_panel!.Fitting).Select(i => i.Bookmark)]), More);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = BookmarkDrag.GetEffect(e.Data);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var (folder, index) = FindPlace(e);
        await BookmarkDrag.DropAsync(Window, e.Data, folder, index);
    }

    private (long Folder, int Index) FindPlace(DragEventArgs e)
    {
        for (var i = 0; i < _model!.Items.Count; i++)
        {
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement { Visibility: Visibility.Visible, ActualWidth: > 0 } button) continue;
            var x = e.GetPosition(button).X / button.ActualWidth;
            if (x > 1) continue;
            // The middle of a folder means into it.
            if (_model.Items[i].Bookmark is { IsFolder: true } folder && x is > 0.25 and < 0.75) return (folder.Id, int.MaxValue);
            return (((BookmarkBarViewModel)DataContext).FolderId, x < 0.5 ? i : i + 1);
        }
        return (((BookmarkBarViewModel)DataContext).FolderId, int.MaxValue);
    }

    private void Open(BookmarkEntry entry, bool inNewTab)
    {
        var address = new Uri(entry.Bookmark.Address);
        if (inNewTab) Window.NewTab(address, activate: false);
        else Window.ActiveTab.Open(address);
    }

    private static BookmarkEntry EntryOf(object sender) => (BookmarkEntry)((FrameworkElement)sender).DataContext;

    private static void OpenBelow(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static FittingPanel? FindPanel(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as FittingPanel ?? FindPanel(child)) is { } found) return found;
        }
        return null;
    }
}

/// <summary>Dragging bookmarks between the bar and the bookmarks page, and links from a page onto them.</summary>
internal static class BookmarkDrag
{
    private const string Format = "eWeb.Bookmarks";

    public static bool IsFarEnough(Vector moved) => Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance;

    public static void Start(DependencyObject source, IReadOnlyList<Bookmark> bookmarks)
    {
        // The ids only mean something in this process. Other programs get the addresses.
        var data = new DataObject();
        data.SetData(Format, $"{Environment.ProcessId}|{string.Join(',', bookmarks.Select(b => b.Id))}");
        if (bookmarks.Where(b => !b.IsFolder).Select(b => b.Address).ToList() is { Count: > 0 } addresses) data.SetText(string.Join(Environment.NewLine, addresses));
        DragDrop.DoDragDrop(source, data, DragDropEffects.Move | DragDropEffects.Copy);
    }

    /// <returns>Empty if something else is being dragged.</returns>
    public static IReadOnlyList<long> GetIds(IDataObject data)
    {
        if (data.GetData(Format) is not string text || !text.StartsWith($"{Environment.ProcessId}|", StringComparison.Ordinal)) return [];
        return [.. text[(text.IndexOf('|') + 1)..].Split(',').Select(id => long.TryParse(id, out var value) ? value : 0).Where(id => id != 0)];
    }

    public static DragDropEffects GetEffect(IDataObject data) => GetIds(data).Count > 0 ? DragDropEffects.Move : GetLink(data) is not null ? DragDropEffects.Copy : DragDropEffects.None;

    public static async Task DropAsync(BrowserWindowViewModel window, IDataObject data, long folder, int index)
    {
        var bookmarks = window.Context.Bookmarks;
        if (GetIds(data) is { Count: > 0 } ids)
        {
            // Another profile has bookmarks of its own.
            if (ids.Any(id => bookmarks.Get(id) is null)) return;
            try { await bookmarks.MoveAsync(ids, folder, index); }
            catch (ArgumentException ex) { window.ActiveTab.Notice = ex.Message.Split(" (Parameter")[0]; }
        }
        else if (GetLink(data) is { } address)
            await bookmarks.AddAsync(new Bookmark { ParentId = folder, Title = address.Host + address.AbsolutePath.TrimEnd('/'), Address = address.AbsoluteUri }, index);
    }

    private static Uri? GetLink(IDataObject data)
    {
        string? text;
        try { text = data.GetData(DataFormats.UnicodeText) as string; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
        return Uri.TryCreate(text?.ReplaceLineEndings("\n").Split('\n')[0].Trim(), UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;
    }
}
