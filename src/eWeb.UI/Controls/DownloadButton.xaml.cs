using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using eWeb.UI.Pages;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Shows how far downloads are, and the latest ones in a list.</summary>
public sealed partial class DownloadButton : UserControl, IToolbarPart
{
    // Long enough to read a file name, short enough not to be in the way.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private DownloadMenuViewModel? _menu;
    private Point _dragStart;
    private DownloadRow? _dragRow;

    public DownloadButton()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { if (!_menu!.Latest.Any(r => r.IsAsking)) ClosePopup(); };
        DataContextChanged += (_, _) =>
        {
            if (_menu is not null) _menu.Announced -= OnAnnounced;
            _menu = (DataContext as BrowserWindowViewModel)?.Downloads;
            if (_menu is not null) _menu.Announced += OnAnnounced;
        };
    }

    public void ClosePopup() => Menu.IsOpen = false;

    public void OpenTo(System.Windows.Controls.Primitives.PlacementMode side) => Menu.Placement = side;

    // After the button had its chance to appear.
    private void OnAnnounced(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsVisible || Window.GetWindow(this) is not { IsActive: true }) return;
        if (!Menu.IsOpen) { Show(); _timer.Start(); }
        else if (_timer.IsEnabled) { _timer.Stop(); _timer.Start(); }
    }, DispatcherPriority.Loaded);

    private void Show()
    {
        _menu!.CheckFiles();
        Menu.IsOpen = true;
        Motion.SlideIn(Panel, 0, -8, 150);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Show();
        Panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    // Whoever points at it is not done with it.
    private void OnEnter(object sender, MouseEventArgs e) => _timer.Stop();
    private void OnClosed(object? sender, EventArgs e) => _timer.Stop();

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ClosePopup();
        Opener.Focus();
    }

    private void OnLeave(object sender, RoutedEventArgs e) => ClosePopup();

    private void OnItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragRow = FindRow(e.OriginalSource as DependencyObject);
        _dragStart = e.GetPosition(this);
    }

    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragRow is not { HasFile: true } row) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragRow = null;
        var path = row.Item.Path;
        if (!File.Exists(path)) return;
        var data = new DataObject(DataFormats.FileDrop, new[] { path });
        DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
    }

    private static DownloadRow? FindRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: DownloadRow row }) return row;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }
}
