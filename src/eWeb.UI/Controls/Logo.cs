using System.Windows;
using System.Windows.Media;

namespace eWeb.UI.Controls;

/// <summary>The eWeb mark: a geometric hexagon framing a sharp stylized e with an accent node.</summary>
public sealed class Logo : FrameworkElement
{
    private static readonly Geometry Hexagon = Freeze(Geometry.Parse("M 12,1.8 L 20.8,6.9 L 20.8,17.1 L 12,22.2 L 3.2,17.1 L 3.2,6.9 Z"));
    private static readonly Geometry Glyph = Freeze(Geometry.Parse("M 7.8,12 L 16.2,12 A 4.4,4.4 0 1 0 14.8,15.8"));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Logo),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var scale = Math.Min(ActualWidth, ActualHeight) / 24;
        if (scale <= 0) return;
        drawing.PushTransform(new ScaleTransform(scale, scale));
        var hexPen = new Pen(Fill, 1.9) { LineJoin = PenLineJoin.Round };
        var glyphPen = new Pen(Fill, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawing.DrawGeometry(null, hexPen, Hexagon);
        drawing.DrawGeometry(null, glyphPen, Glyph);
        drawing.DrawEllipse(Fill, null, new Point(16.4, 12), 1.35, 1.35);
        drawing.Pop();
    }

    private static Geometry Freeze(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }
}
