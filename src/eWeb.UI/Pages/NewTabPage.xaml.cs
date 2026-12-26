using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Controls;

namespace eWeb.UI.Pages;

public sealed partial class NewTabPage : UserControl
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private DashboardPanel? _panel;
    private Point _pressedAt;
    private bool _isResizing;
    private TranslateTransform? _shift;

    public NewTabPage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Model?.Tick();
        // A hidden tab has no reason to keep time.
        IsVisibleChanged += (_, _) =>
        {
            _timer.IsEnabled = IsVisible;
            if (IsVisible) Model?.Tick();
        };
        Unloaded += (_, _) => _timer.Stop();
        Loaded += (_, _) => Motion.SlideIn(Center, 0, 14, 260);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is NewTabViewModel old) { old.ArrangementChanged -= OnArranged; old.PropertyChanged -= OnPageChanged; }
            if (e.NewValue is NewTabViewModel page) { page.ArrangementChanged += OnArranged; page.PropertyChanged += OnPageChanged; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Model is not { IsEditing: true } page) return;
            e.Handled = true;
            if (Mouse.Captured is Border { DataContext: WidgetViewModel } layer) layer.ReleaseMouseCapture();
            else page.DoneCommand.Execute(null);
        };
    }

    private NewTabViewModel? Model => DataContext as NewTabViewModel;

    private void OnPanelLoaded(object sender, RoutedEventArgs e) => _panel = (DashboardPanel)sender;

    private void OnArranged(object? sender, EventArgs e) => _panel?.InvalidateMeasure();

    private void OnPageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A new widget may have found its place far below.
        if (e.PropertyName == nameof(NewTabViewModel.Selected) && Model?.Selected is { } widget)
            Dispatcher.BeginInvoke(() => (Board.ItemContainerGenerator.ContainerFromItem(widget) as FrameworkElement)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    // ---- Moving and resizing ----

    private static WidgetViewModel WidgetOf(object sender) => (WidgetViewModel)((FrameworkElement)sender).DataContext;

    private void OnLayerFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Model is { } page) page.Selected = WidgetOf(sender);
    }

    private void OnLayerDown(object sender, MouseButtonEventArgs e)
    {
        var layer = (Border)sender;
        layer.Focus();
        _pressedAt = e.GetPosition(_panel);
        var place = e.GetPosition(layer);
        _isResizing = place.X > layer.ActualWidth - 24 && place.Y > layer.ActualHeight - 24;
        _shift = new TranslateTransform();
        e.Handled = layer.CaptureMouse();
    }

    private void OnLayerMove(object sender, MouseEventArgs e)
    {
        var layer = (Border)sender;
        if (!layer.IsMouseCaptured || _shift is null) return;
        var way = e.GetPosition(_panel) - _pressedAt;
        var frame = (Grid)layer.Parent;
        Panel.SetZIndex((UIElement)VisualTreeHelper.GetParent(frame), 1);
        if (_isResizing)
        {
            var area = DashboardPanel.GetArea(WidgetOf(sender).Widget, _panel!.ActualWidth);
            // Larger than its cell for a moment, which the margin allows.
            frame.Margin = new Thickness(0, 0, -Math.Max(40 - area.Width, way.X), -Math.Max(40 - area.Height, way.Y));
        }
        else
        {
            (_shift.X, _shift.Y) = (way.X, way.Y);
            frame.RenderTransform = _shift;
            frame.Opacity = 0.8;
        }
    }

    private void OnLayerUp(object sender, MouseButtonEventArgs e)
    {
        var layer = (Border)sender;
        if (!layer.IsMouseCaptured || _panel is null) return;
        var way = e.GetPosition(_panel) - _pressedAt;
        var (columns, rows) = ((int)Math.Round(way.X / _panel.ColumnStep), (int)Math.Round(way.Y / DashboardPanel.RowHeight));
        var isResizing = _isResizing;
        layer.ReleaseMouseCapture();
        if (columns != 0 || rows != 0) Change(WidgetOf(sender), columns, rows, isResizing);
    }

    private void OnLayerLost(object sender, MouseEventArgs e)
    {
        var frame = (Grid)((Border)sender).Parent;
        (frame.Margin, frame.RenderTransform, frame.Opacity, _shift) = (default, null, 1, null);
        if (VisualTreeHelper.GetParent(frame) is UIElement container) Panel.SetZIndex(container, 0);
    }

    private void OnLayerKey(object sender, KeyEventArgs e)
    {
        var widget = WidgetOf(sender);
        var isResizing = Keyboard.Modifiers == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.Left: Change(widget, -1, 0, isResizing); break;
            case Key.Right: Change(widget, 1, 0, isResizing); break;
            case Key.Up: Change(widget, 0, -1, isResizing); break;
            case Key.Down: Change(widget, 0, 1, isResizing); break;
            case Key.Delete: Model?.Remove(widget); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Change(WidgetViewModel model, int columns, int rows, bool isResizing)
    {
        var widget = model.Widget;
        Model?.Change(isResizing ? widget with { Width = Math.Min(widget.Width + columns, Dashboard.Columns - widget.X), Height = widget.Height + rows } : widget with { X = widget.X + columns, Y = widget.Y + rows });
    }

    private void OnQuickTool(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && Window.GetWindow(this)?.DataContext is Shell.BrowserWindowViewModel window
            && Shell.BrowserCommands.All.FirstOrDefault(c => c.Id == id) is { } command)
            command.Run(window);
    }
}

/// <summary>The button for arranging the page is there unless the page cannot be or already is arranged.</summary>
public sealed class ShowEditButton : IMultiValueConverter
{
    public static ShowEditButton Instance { get; } = new();
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) => values is [true, false] ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}