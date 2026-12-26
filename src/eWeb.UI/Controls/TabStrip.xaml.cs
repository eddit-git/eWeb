using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Shows a window's tabs. Tabs can be dragged to reorder, into another window, or out into a new one.</summary>
public sealed partial class TabStrip : UserControl
{
    // How far outside the strip the pointer must be before a tab comes loose.
    private const double DetachDistance = 36;

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(TabStrip),
        new PropertyMetadata(Orientation.Horizontal));

    /// <summary>At the side with room for nothing but the pictures.</summary>
    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.Register(nameof(IsNarrow), typeof(bool), typeof(TabStrip), new PropertyMetadata(false));

    private const double NarrowWidth = 110;

    private readonly TabPreview _preview = new();
    private TabStripPanel? _panel;
    private FrameworkElement? _pressed;
    private Point _pressedAt;
    private Point _grip;
    private bool _isDragging;

    public TabStrip()
    {
        InitializeComponent();
        SizeChanged += (_, e) => IsNarrow = Orientation == Orientation.Vertical && e.NewSize.Width < NarrowWidth;
    }

    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        private set => SetValue(IsNarrowProperty, value);
    }

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private BrowserWindowViewModel Window => (BrowserWindowViewModel)DataContext;

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (Window.Context.Settings.Get(BrowserSettings.TabWheel) != TabWheel.Switch) return;
        e.Handled = true;
        Window.CycleTabs(e.Delta < 0 ? 1 : -1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressed is null || _panel is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }

        var position = e.GetPosition(_panel);
        if (!_isDragging)
        {
            var moved = position - _pressedAt;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _isDragging = true;
            _preview.Hide();
            // The container is recreated by a move, so the strip itself holds the pointer.
            CaptureMouse();
        }

        var item = _pressed.DataContext;
        if (IsFarOutside(position))
        {
            Cursor = Cursors.SizeAll;
            _panel.Drag(null);
            return;
        }
        Cursor = null;
        if (item is TabViewModel tab) Window.MoveInStrip(tab, _panel.IndexAt(position));
        else Window.MoveGroup((TabGroupViewModel)item, _panel.IndexAt(position));
        if (Items.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container)
        {
            _pressed = container;
            _panel.Drag(container, Orientation == Orientation.Vertical ? position.Y - _grip.Y : position.X - _grip.X);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_pressed is null) return;
        var item = _pressed.DataContext;
        var wasDragging = _isDragging;
        var position = _panel is null ? default : e.GetPosition(_panel);
        var dropped = _isDragging && IsFarOutside(position);
        EndDrag();
        if (item is TabGroupViewModel group)
        {
            if (!wasDragging) Window.Change(group, g => g.IsCollapsed = !g.IsCollapsed);
        }
        else if (dropped) DropAt((TabViewModel)item, PointToScreen(e.GetPosition(this)));
        else if (!wasDragging && Keyboard.Modifiers == ModifierKeys.None) Window.ClearSelection();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_isDragging) EndDrag();
    }

    private void DropAt(TabViewModel tab, Point screen)
    {
        var source = Window;
        var target = Application.Current.Windows.OfType<BrowserWindow>()
            .FirstOrDefault(w => w.ViewModel != source && w.ViewModel.CanAdopt(tab) && w.TabStrip.Contains(screen));
        if (target is not null)
        {
            var index = target.TabStrip.IndexFromScreen(screen);
            source.Release(tab);
            target.ViewModel.Adopt(tab, index);
            target.Activate();
        }
        // Near an edge of the page the tab opens beside what was there before.
        else if (Application.Current.Windows.OfType<BrowserWindow>().FirstOrDefault(w => w.ViewModel == source)?.FindPaneSide(screen) is { } side && source.Tabs.Count > 1)
        {
            if (source.Tabs.Where(t => t != tab).MaxBy(t => t.LastActive) is { } partner) source.Activate(partner);
            source.AddPane(tab, side is Dock.Left or Dock.Right ? SplitLayout.Columns : SplitLayout.Rows, isFirst: side is Dock.Left or Dock.Top);
        }
        // Dragging the only tab out would just recreate the same window.
        else if (source.Tabs.Count > 1) source.Shell.MoveToNewWindow(tab, screen);
    }

    private bool Contains(Point screen) => IsVisible && new Rect(RenderSize).Contains(PointFromScreen(screen));

    private int IndexFromScreen(Point screen) => _panel is null ? 0 : _panel.IndexAt(_panel.PointFromScreen(screen)) + 1;

    private bool IsFarOutside(Point position)
    {
        var bounds = new Rect(RenderSize);
        bounds.Inflate(DetachDistance, DetachDistance);
        return !bounds.Contains(_panel!.TranslatePoint(position, this));
    }

    private void EndDrag()
    {
        _pressed = null;
        _isDragging = false;
        Cursor = null;
        _panel?.Drag(null);
        ReleaseMouseCapture();
    }

    private void OnPanelLoaded(object sender, RoutedEventArgs e) => _panel = (TabStripPanel)sender;

    private void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        var container = (FrameworkElement)sender;
        // A press on one of the tab's own buttons belongs to that button.
        if (_panel is null || FindButton((DependencyObject)e.OriginalSource, container)) return;
        _pressed = container;
        _pressedAt = e.GetPosition(_panel);
        _grip = e.GetPosition(container);
        _preview.Hide();
        e.Handled = true;
        if (container.DataContext is not TabViewModel tab) return;
        if (Keyboard.Modifiers == ModifierKeys.Control) Window.ToggleSelection(tab);
        else if (Keyboard.Modifiers == ModifierKeys.Shift) Window.SelectTo(tab);
        else
        {
            if (!tab.IsSelected) Window.ClearSelection();
            Window.Activate(tab);
        }
    }

    private void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        var tab = (TabViewModel)((FrameworkElement)sender).DataContext;
        switch (Window.Context.Settings.Get(BrowserSettings.TabMiddleClick))
        {
            case TabMiddleClick.Close: Window.CloseTab(tab); break;
            case TabMiddleClick.Reload: tab.Reload(ignoreCache: false); break;
            case TabMiddleClick.Duplicate: Window.Duplicate(tab); break;
            case TabMiddleClick.Pin: Window.TogglePin(tab); break;
        }
    }

    private void OnTabMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var container = (FrameworkElement)sender;
        _preview.Hide();
        var menu = container.DataContext is TabGroupViewModel group ? Menus.ForGroup(Window, group) : Menus.ForTab(Window, (TabViewModel)container.DataContext);
        menu.PlacementTarget = container;
        // Opened with the keyboard.
        if (e.CursorLeft < 0) menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnTabLoaded(object sender, RoutedEventArgs e)
    {
        var item = (StripItem)sender;
        item.Invoked -= OnTabInvoked;
        item.Invoked += OnTabInvoked;
    }

    private void OnTabInvoked(object? sender, EventArgs e)
    {
        if (((StripItem)sender!).DataContext is TabGroupViewModel group) Window.Change(group, g => g.IsCollapsed = !g.IsCollapsed);
        else if (((StripItem)sender).DataContext is TabViewModel tab) Window.Activate(tab);
    }

    private void OnTabKeyDown(object sender, KeyEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TabGroupViewModel group)
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            Window.Change(group, g => g.IsCollapsed = !g.IsCollapsed);
            e.Handled = true;
            return;
        }
        var tab = (TabViewModel)((FrameworkElement)sender).DataContext;
        switch (e.Key)
        {
            case Key.Enter or Key.Space: Window.Activate(tab); break;
            case Key.Delete: Window.CloseTab(tab); break;
            case Key.Left when tab.HasChildren && !tab.IsFolded: Window.ToggleFold(tab); break;
            case Key.Right when tab.IsFolded: Window.ToggleFold(tab); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Window.CloseTab((TabViewModel)((FrameworkElement)sender).DataContext);

    private void OnFoldClick(object sender, RoutedEventArgs e) => Window.ToggleFold((TabViewModel)((FrameworkElement)sender).DataContext);

    private void OnStackDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (((TabViewModel)((FrameworkElement)sender).DataContext).Group is not { } group) return;
        var menu = Menus.ForStack(Window, group);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    private void OnTabEnter(object sender, MouseEventArgs e)
    {
        if (_pressed is null) _preview.Expect((FrameworkElement)sender, (TabViewModel)((FrameworkElement)sender).DataContext, Orientation, Window);
    }

    private void OnTabLeave(object sender, MouseEventArgs e) => _preview.Hide();

    private void OnSoundClick(object sender, RoutedEventArgs e)
    {
        var tab = (TabViewModel)((FrameworkElement)sender).DataContext;
        tab.IsMuted = !tab.IsMuted;
    }

    private static bool FindButton(DependencyObject? element, DependencyObject end)
    {
        for (; element is not null && element != end; element = System.Windows.Media.VisualTreeHelper.GetParent(element))
            if (element is Button or Border { Name: "Stack" }) return true;
        return false;
    }
}

public sealed class StripStyleSelector : StyleSelector
{
    public Style? Tab { get; set; }
    public Style? Group { get; set; }
    public override Style? SelectStyle(object item, DependencyObject container) => item is TabGroupViewModel ? Group : Tab;
}

public sealed class Not : IValueConverter
{
    public static Not Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is false;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is false;
}

public sealed class IsPositive : IValueConverter
{
    public static IsPositive Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is > 0;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class IsNotNull : IValueConverter
{
    public static IsNotNull Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
