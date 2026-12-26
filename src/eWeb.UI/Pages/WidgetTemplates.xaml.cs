using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using eWeb.Core;
using eWeb.UI.Controls;

namespace eWeb.UI.Pages;

/// <summary>How each kind of widget looks, and what can be done with the tiles of the speed dial.</summary>
public sealed partial class WidgetTemplates : ResourceDictionary
{
    private Point? _pressedAt;

    public WidgetTemplates() => InitializeComponent();

    // ---- The logo ----

    private void OnLogoLoaded(object sender, RoutedEventArgs e)
    {
        var logo = (FrameworkElement)sender;
        if (logo.RenderTransform is not TranslateTransform { IsFrozen: false } place)
        {
            logo.RenderTransform = place = new TranslateTransform();
            logo.IsVisibleChanged += (_, _) => Move();
        }
        Move();

        // Nothing moves where nobody looks.
        void Move() => place.BeginAnimation(TranslateTransform.YProperty, logo is { IsVisible: true, DataContext: WidgetViewModel { IsAnimated: true } } && Motion.CanMove
            ? new DoubleAnimation(-3, 3, TimeSpan.FromSeconds(3)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } } : null);
    }

    // ---- The speed dial ----

    private static DialTile TileOf(object sender) => ((DialItem)((FrameworkElement)sender).DataContext).Tile;

    private static WidgetViewModel WidgetOf(object sender)
    {
        for (var element = (DependencyObject)sender; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is FrameworkElement { DataContext: WidgetViewModel widget }) return widget;
        throw new InvalidOperationException("The tile is not in a widget.");
    }

    private void OnTileMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var (tile, page) = (TileOf(sender), WidgetOf(sender).Page);
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        if (tile.IsFolder) Menus.Add(menu, "Open all", "\uE8A7", () => page.OpenTiles(tile), isEnabled: tile.Children.Count > 0);
        else Menus.Add(menu, "Open in new tab", "\uE8A7", () => page.OpenBeside(tile));
        Menus.Add(menu, "Rename", "\uE70F", () => page.RenameTile(tile), "F2");
        Menus.Add(menu, "Remove", "\uE74D", () => page.RemoveTile(tile), "Delete");
        menu.IsOpen = true;
    }

    private void OnTileKey(object sender, KeyEventArgs e)
    {
        var (tile, widget) = (TileOf(sender), WidgetOf(sender));
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Delete) widget.Page.RemoveTile(tile);
        else if (key == Key.F2) widget.Page.RenameTile(tile);
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
        {
            var items = widget.Items.OfType<DialItem>().Select(i => i.Tile).ToList();
            var index = items.FindIndex(t => t.Id == tile.Id);
            if (key == Key.Left ? index <= 0 : index >= items.Count - 1) return;
            var before = key == Key.Left ? items[index - 1].Id : index + 2 < items.Count ? items[index + 2].Id : null;
            widget.Page.SaveTiles(SpeedDial.Place(widget.Page.Tiles, tile, before, widget.FolderId));
        }
        else return;
        e.Handled = true;
    }

    private void OnTileDown(object sender, MouseButtonEventArgs e) => _pressedAt = e.GetPosition(null);

    private void OnTileMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var way = e.GetPosition(null) - start;
        if (Math.Abs(way.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(way.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedAt = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(DialTile), TileOf(sender)), DragDropEffects.Move);
    }

    private static DialTile? Dragged(DragEventArgs e) => e.Data.GetData(typeof(DialTile)) as DialTile;

    private void OnTileDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = Dragged(e) is { } tile && tile.Id != TileOf(sender).Id ? DragDropEffects.Move : DragDropEffects.None;
        ((UIElement)sender).Opacity = e.Effects == DragDropEffects.None ? 1 : 0.5;
    }

    private void OnTileDragLeave(object sender, DragEventArgs e) => ((UIElement)sender).Opacity = 1;

    private void OnTileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ((UIElement)sender).Opacity = 1;
        if (Dragged(e) is not { } tile) return;
        var (target, widget) = (TileOf(sender), WidgetOf(sender));
        widget.Page.SaveTiles(target.IsFolder && !tile.IsFolder ? SpeedDial.Place(widget.Page.Tiles, tile, null, target.Id) : SpeedDial.Place(widget.Page.Tiles, tile, target.Id, widget.FolderId));
    }

    private void OnDialDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = Dragged(e) is null ? DragDropEffects.None : DragDropEffects.Move;
    }

    private void OnDialDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Dragged(e) is { } tile && WidgetOf(sender) is { } widget) widget.Page.SaveTiles(SpeedDial.Place(widget.Page.Tiles, tile, null, widget.FolderId));
    }
}