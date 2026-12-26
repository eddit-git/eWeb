using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace eWeb.UI.Controls;

/// <summary>Grey rows where a list is about to appear. They breathe slowly unless animations are off.</summary>
public sealed class Skeleton : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Skeleton), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double RowHeight = 48;

    // Different lengths look like text rather than like a table.
    private static readonly double[] Lengths = [0.62, 0.45, 0.7, 0.38, 0.55];

    public Skeleton()
    {
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => BeginAnimation(OpacityProperty, IsVisible && Motion.CanFade
            ? new DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public int Rows { get; set; } = 6;

    protected override Size MeasureOverride(Size available) => new(double.IsFinite(available.Width) ? available.Width : 300, Rows * RowHeight);

    protected override void OnRender(DrawingContext drawing)
    {
        for (var i = 0; i < Rows; i++)
        {
            var (top, width) = (i * RowHeight + 8, Math.Max(0, ActualWidth - 60));
            drawing.DrawRoundedRectangle(Fill, null, new Rect(6, top, 32, 32), 8, 8);
            drawing.DrawRoundedRectangle(Fill, null, new Rect(50, top + 4, width * Lengths[i % Lengths.Length], 10), 5, 5);
            drawing.DrawRoundedRectangle(Fill, null, new Rect(50, top + 21, width * Lengths[(i + 2) % Lengths.Length] * 0.6, 7), 3.5, 3.5);
        }
    }
}