using System.Windows;
using System.Windows.Media;

namespace eWeb.UI.Controls;

/// <summary>The eWeb mark: a luminous cyan-indigo-violet crystal hexagon with a bold white e.</summary>
public sealed class Logo : FrameworkElement
{
    private static readonly Geometry OuterHex = Freeze(Geometry.Parse("M 12,1.2 L 21.4,6.6 L 21.4,17.4 L 12,22.8 L 2.6,17.4 L 2.6,6.6 Z"));
    private static readonly Geometry InnerFacet = Freeze(Geometry.Parse("M 12,3.6 L 19.2,7.8 L 19.2,16.2 L 12,20.4 L 4.8,16.2 L 4.8,7.8 Z"));
    private static readonly Geometry Glyph = Freeze(Geometry.Parse("M 7.6,12 L 16.4,12 A 4.4,4.4 0 1 0 15.1,15.6"));

    private static readonly LinearGradientBrush PrismFill = FreezeBrush(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        [
            new GradientStop(Color.FromRgb(0x38, 0xF2, 0xFF), 0.0),
            new GradientStop(Color.FromRgb(0x63, 0x7A, 0xFF), 0.52),
            new GradientStop(Color.FromRgb(0xC0, 0x6C, 0xFF), 1.0),
        ],
    });

    private static readonly Pen FacetPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF))), 0.7) { LineJoin = PenLineJoin.Round });
    private static readonly Pen GlyphPen = FreezePen(new Pen(Brushes.White, 2.65) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round });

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
        drawing.DrawGeometry(PrismFill, FacetPen, OuterHex);
        drawing.DrawGeometry(null, FacetPen, InnerFacet);
        drawing.DrawGeometry(null, GlyphPen, Glyph);
        drawing.Pop();
    }

    private static Geometry Freeze(Geometry g) { g.Freeze(); return g; }
    private static T FreezeBrush<T>(T b) where T : Brush { b.Freeze(); return b; }
    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }
}
