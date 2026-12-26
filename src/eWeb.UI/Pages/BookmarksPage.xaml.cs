using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Controls;

namespace eWeb.UI.Pages;

public sealed partial class BookmarksPage : UserControl
{
    private Point? _pressedAt;
    private bool _selectsOnRelease;
    private BookmarkRow? _marked;

    public BookmarksPage() => InitializeComponent();

    private BookmarksViewModel Model => (BookmarksViewModel)DataContext;
    private IReadOnlyList<BookmarkRow> Selected => [.. Model.Rows.Where(List.SelectedItems.Contains)];

    private static BookmarkRow RowOf(object sender) => (BookmarkRow)((FrameworkElement)sender).DataContext;

    private void OnSort(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var order in Model.Orders) Menus.Add(menu, order.Label, "", () => Model.SortCommand.Execute((BookmarkOrder)order.Value));
        menu.IsOpen = true;
    }

    private void OnEditorShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Dispatcher.BeginInvoke(Form.FocusFirst, DispatcherPriority.Input);
    }

    // ---- Opening and keys ----

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsOnButton(e)) return;
        e.Handled = true;
        Model.Open(RowOf(sender), inNewTab: false);
    }

    private async void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        var rows = Selected;
        if (rows.Count == 0) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Enter when rows.Count == 1: e.Handled = true; Model.Open(rows[0], Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); break;
            case Key.Enter: e.Handled = true; foreach (var row in rows.Where(r => !r.Bookmark.IsFolder)) Model.Open(row, inNewTab: true); break;
            case Key.Delete: e.Handled = true; await Model.DeleteAsync(rows); break;
            case Key.F2: e.Handled = true; Model.Edit(rows[0].Bookmark); break;
            case Key.Up or Key.Down when rows.Count == 1 && Keyboard.Modifiers == ModifierKeys.Alt:
                e.Handled = true;
                await Model.MoveByAsync(rows[0], key == Key.Up ? -1 : 1);
                SelectAgain(rows[0].Bookmark.Id);
                break;
        }
    }

    private void SelectAgain(long id)
    {
        if (Model.Rows.FirstOrDefault(r => r.Bookmark.Id == id) is not { } row) return;
        List.SelectedItem = row;
        List.UpdateLayout();
        (List.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
    }

    // ---- Dragging ----

    private void OnRowDown(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = null;
        if (IsOnButton(e)) return;
        if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; Model.Open(RowOf(sender), inNewTab: true); return; }
        if (e.ChangedButton != MouseButton.Left || e.ClickCount > 1) return;
        _pressedAt = e.GetPosition(this);
        // Pressing one of several selected rows may be the start of dragging all of them.
        _selectsOnRelease = Keyboard.Modifiers == ModifierKeys.None && ((ListBoxItem)sender).IsSelected && List.SelectedItems.Count > 1;
        if (_selectsOnRelease) e.Handled = true;
    }

    private void OnRowMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed || !BookmarkDrag.IsFarEnough(e.GetPosition(this) - start)) return;
        (_pressedAt, _selectsOnRelease) = (null, false);
        var row = RowOf(sender);
        BookmarkDrag.Start(this, [.. (Selected.Contains(row) ? Selected : [row]).Select(r => r.Bookmark)]);
        Mark(null, DropPlace.None);
    }

    private void OnRowUp(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = null;
        if (e.ChangedButton == MouseButton.Right)
        {
            e.Handled = true;
            if (Model.Window is { } window) Menus.ForBookmark(window, RowOf(sender).Bookmark).IsOpen = true;
        }
        else if (_selectsOnRelease) List.SelectedItem = RowOf(sender);
        _selectsOnRelease = false;
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var ids = BookmarkDrag.GetIds(e.Data);
        e.Effects = Model.IsFolder ? BookmarkDrag.GetEffect(e.Data) : DragDropEffects.None;
        if (e.Effects == DragDropEffects.None) return;
        var (row, place) = FindPlace(e);
        // A folder cannot go into itself.
        Mark(row, place == DropPlace.Into && ids.Contains(row!.Bookmark.Id) ? DropPlace.None : place);
    }

    private void OnListDragLeave(object sender, DragEventArgs e) => Mark(null, DropPlace.None);

    private async void OnListDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var (row, place) = FindPlace(e);
        Mark(null, DropPlace.None);
        if (Model.FolderId is not { } folder || Model.Window is not { } window) return;
        var rows = Model.Rows.ToList();
        var index = row is null ? int.MaxValue : rows.FindIndex(r => r.Bookmark.Id == row.Bookmark.Id) + (place == DropPlace.After ? 1 : 0);
        await BookmarkDrag.DropAsync(window, e.Data, place == DropPlace.Into ? row!.Bookmark.Id : folder, place == DropPlace.Into ? int.MaxValue : index);
    }

    private void OnPlaceDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = ((BookmarkPlace)((FrameworkElement)sender).DataContext).FolderId is null ? DragDropEffects.None : BookmarkDrag.GetEffect(e.Data);
    }

    private async void OnPlaceDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (((BookmarkPlace)((FrameworkElement)sender).DataContext).FolderId is { } folder && Model.Window is { } window) await BookmarkDrag.DropAsync(window, e.Data, folder, int.MaxValue);
    }

    private (BookmarkRow? Row, DropPlace Place) FindPlace(DragEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null and not ListBox; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is not ListBoxItem { DataContext: BookmarkRow row } item) continue;
            var y = e.GetPosition(item).Y / item.ActualHeight;
            return (row, row.Bookmark.IsFolder && y is > 0.25 and < 0.75 ? DropPlace.Into : y < 0.5 ? DropPlace.Before : DropPlace.After);
        }
        return (null, DropPlace.None);
    }

    private void Mark(BookmarkRow? row, DropPlace place)
    {
        if (_marked is not null && _marked != row) _marked.Drop = DropPlace.None;
        _marked = row;
        if (row is not null) row.Drop = place;
    }

    private static bool IsOnButton(MouseEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null and not ListBoxItem; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is Button) return true;
        return false;
    }
}
