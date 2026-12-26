using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed partial class LayoutPage : UserControl
{
    private Point? _pressedAt;

    public LayoutPage() => InitializeComponent();

    private LayoutViewModel Model => (LayoutViewModel)DataContext;

    private void OnItemDown(object sender, MouseButtonEventArgs e) => _pressedAt = e.GetPosition(this);

    private void OnItemMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var way = e.GetPosition(this) - start;
        if (Math.Abs(way.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(way.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedAt = null;
        var source = (FrameworkElement)sender;
        DragDrop.DoDragDrop(source, new DataObject(typeof(ToolbarItem), source.DataContext), DragDropEffects.Move);
        Mark.Visibility = Visibility.Collapsed;
    }

    private static ToolbarItem? ItemOf(DragEventArgs e) => e.Data.GetData(typeof(ToolbarItem)) as ToolbarItem;

    private void OnBarDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = ItemOf(e) is null ? DragDropEffects.None : DragDropEffects.Move;
        if (e.Effects == DragDropEffects.None) return;
        var (_, place) = FindPlace(e);
        Canvas.SetLeft(Mark, place.X - 1.5);
        Canvas.SetTop(Mark, place.Y);
        Mark.Height = place.Height;
        Mark.Visibility = Visibility.Visible;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => Mark.Visibility = Visibility.Collapsed;

    private void OnBarDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        Mark.Visibility = Visibility.Collapsed;
        if (ItemOf(e) is { } item) Model.Place(item, FindPlace(e).Index);
    }

    private void OnStoreDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = ItemOf(e) is { IsFixed: false } item && Model.Toolbar.Contains(item) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnStoreDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (ItemOf(e) is { } item) Model.Remove(item);
    }

    /// <summary>Before which item the pointer is, and the line that shows it.</summary>
    private (int Index, Rect Line) FindPlace(DragEventArgs e)
    {
        var point = e.GetPosition(Used);
        var line = new Rect(0, 0, 0, 30);
        for (var i = 0; i < Used.Items.Count; i++)
        {
            if (Used.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement element) continue;
            var area = new Rect(element.TranslatePoint(default, Used), element.RenderSize);
            if (point.Y < area.Bottom && point.X < area.X + area.Width / 2) return (i, new Rect(area.X, area.Y, 0, area.Height));
            line = new Rect(area.Right, area.Y, 0, area.Height);
        }
        return (Used.Items.Count, line);
    }

    private void OnUsedKey(object sender, KeyEventArgs e)
    {
        if (Used.SelectedItem is not ToolbarItem item) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var index = Used.SelectedIndex;
        if (key == Key.Delete) Model.Remove(item);
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right) Model.MoveBy(item, key == Key.Left ? -1 : 1);
        else return;
        e.Handled = true;
        Used.SelectedItem = Model.Toolbar.Contains(item) ? item : Used.Items[Math.Min(index, Used.Items.Count - 1)];
        Dispatcher.BeginInvoke(() => (Used.ItemContainerGenerator.ContainerFromItem(Used.SelectedItem) as ListBoxItem)?.Focus(), DispatcherPriority.Input);
    }
}