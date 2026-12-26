using System.Windows;
using System.Windows.Controls;
using eWeb.Core;
using eWeb.UI.Pages;

namespace eWeb.UI.Controls;

/// <summary>Arranges the widgets of the new tab page on a grid with rows of one height.</summary>
public sealed class DashboardPanel : Panel
{
    public const double RowHeight = 62;
    private const double Gap = 12;

    /// <summary>Draws the cells while the page is edited.</summary>
    public static readonly DependencyProperty ShowsGridProperty = DependencyProperty.Register(nameof(ShowsGrid), typeof(bool), typeof(DashboardPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool ShowsGrid { get => (bool)GetValue(ShowsGridProperty); set => SetValue(ShowsGridProperty, value); }

    /// <summary>The distance between the left edges of two columns.</summary>
    public double ColumnStep => (ActualWidth + Gap) / Dashboard.Columns;

    internal static Rect GetArea(Widget widget, double width)
    {
        var step = (width + Gap) / Dashboard.Columns;
        return new Rect(widget.X * step, widget.Y * RowHeight, Math.Max(0, widget.Width * step - Gap), Math.Max(0, widget.Height * RowHeight - Gap));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 1000 : availableSize.Width;
        var rows = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (GetWidget(child) is not { } widget) { child.Measure(default); continue; }
            child.Measure(GetArea(widget, width).Size);
            rows = Math.Max(rows, widget.Y + widget.Height);
        }
        // Free rows below, so that a widget can be dragged there.
        return new Size(width, Math.Max(0, (rows + (ShowsGrid ? 2 : 0)) * RowHeight - Gap));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in InternalChildren) child.Arrange(GetWidget(child) is { } widget ? GetArea(widget, finalSize.Width) : default);
        return finalSize;
    }

    protected override void OnRender(System.Windows.Media.DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (!ShowsGrid) return;
        var pen = new System.Windows.Media.Pen((System.Windows.Media.Brush)FindResource("BorderBrush"), 1);
        var step = ColumnStep;
        for (var y = 0; y * RowHeight + RowHeight - Gap <= ActualHeight + 1; y++)
            for (var x = 0; x < Dashboard.Columns; x++) drawing.DrawRoundedRectangle(null, pen, new Rect(x * step, y * RowHeight, Math.Max(1, step - Gap), RowHeight - Gap), 6, 6);
    }

    private static Widget? GetWidget(UIElement child) => ((child as FrameworkElement)?.DataContext as WidgetViewModel)?.Widget;
}