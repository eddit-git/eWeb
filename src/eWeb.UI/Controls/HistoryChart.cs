using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace eWeb.UI.Controls;

public sealed record ChartPoint(DateTime Time, double Value);

/// <summary>One line over time, up to now. The pointer shows the value of any moment.</summary>
public sealed class HistoryChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = Register(nameof(Points), typeof(IReadOnlyList<ChartPoint>), null);
    public static readonly DependencyProperty RangeProperty = Register(nameof(Range), typeof(TimeSpan), TimeSpan.FromMinutes(5));
    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), typeof(string), "");
    public static readonly DependencyProperty SmallestTopProperty = Register(nameof(SmallestTop), typeof(double), 1d);
    public static readonly DependencyProperty StrokeProperty = Register(nameof(Stroke), typeof(Brush), null);
    public static readonly DependencyProperty GridProperty = Register(nameof(Grid), typeof(Brush), null);
    public static readonly DependencyProperty InkProperty = Register(nameof(Ink), typeof(Brush), null);
    public static readonly DependencyProperty SurfaceProperty = Register(nameof(Surface), typeof(Brush), null);

    private const double Top = 18, Bottom = 18, FontSize = 11;

    /// <summary>Longer than between two measurements in the background. The PC was asleep, so there is no line.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(75);

    private double? _pointer;

    public HistoryChart()
    {
        MouseMove += (_, e) => Point(e.GetPosition(this).X);
        MouseLeave += (_, _) => Point(null);
    }

    public IReadOnlyList<ChartPoint>? Points { get => (IReadOnlyList<ChartPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public TimeSpan Range { get => (TimeSpan)GetValue(RangeProperty); set => SetValue(RangeProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    /// <summary>The scale never ends below this, so that tiny changes do not look like mountains.</summary>
    public double SmallestTop { get => (double)GetValue(SmallestTopProperty); set => SetValue(SmallestTopProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush? Grid { get => (Brush?)GetValue(GridProperty); set => SetValue(GridProperty, value); }
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush? Surface { get => (Brush?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

    /// <summary>The next number above a value that is easy to read: 1, 2, 2.5 or 5 with zeros.</summary>
    internal static double RoundUp(double value)
    {
        if (value <= 0) return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1, 2, 2.5, 5 }) if (value <= step * power * 1.000001) return step * power;
        return 10 * power;
    }

    protected override Size MeasureOverride(Size available) => new(double.IsFinite(available.Width) ? available.Width : 300, double.IsFinite(available.Height) ? available.Height : 130);

    protected override void OnRender(DrawingContext drawing)
    {
        // Without this the pointer would only be noticed on the line itself.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var height = ActualHeight - Top - Bottom;
        if (height <= 0 || ActualWidth <= 0) return;
        var end = DateTime.UtcNow;
        var points = (Points ?? []).Where(p => end - p.Time <= Range).ToList();
        var top = RoundUp(Math.Max(SmallestTop, points.Select(p => p.Value).DefaultIfEmpty(0).Max()));

        var gridPen = new Pen(Grid, 1);
        foreach (var line in new[] { 0, 0.5, 1 }) drawing.DrawLine(gridPen, Snap(0, Top + height * line), Snap(ActualWidth, Top + height * line));
        Write(drawing, $"{top:0.##} {Unit}", 0, 0);
        Write(drawing, Range.TotalHours >= 1 ? $"{Range.TotalHours:0} h ago" : $"{Range.TotalMinutes:0} min ago", 0, ActualHeight - Bottom + 3);
        Write(drawing, "Now", ActualWidth, ActualHeight - Bottom + 3, 1);

        Point Place(ChartPoint point) => new((1 - (end - point.Time) / Range) * ActualWidth, Top + height * (1 - point.Value / top));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (var i = 0; i < points.Count; i++)
            {
                if (i == 0 || points[i].Time - points[i - 1].Time > Gap) context.BeginFigure(Place(points[i]), false, false);
                else context.LineTo(Place(points[i]), true, true);
            }
        }
        geometry.Freeze();
        drawing.DrawGeometry(null, new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry);

        if (points.Count == 0) return;
        // Without the pointer, the end of the line is what matters.
        var marked = _pointer is { } x ? points.MinBy(p => Math.Abs(Place(p).X - x))! : points[^1];
        var center = Place(marked);
        if (_pointer is not null) drawing.DrawLine(gridPen, Snap(center.X, Top), Snap(center.X, Top + height));
        drawing.DrawEllipse(Stroke, new Pen(Surface, 2), center, 5, 5);
        if (_pointer is not null) Write(drawing, $"{marked.Time.ToLocalTime():HH:mm:ss}   {marked.Value:N1} {Unit}", ActualWidth, 0, 1);
    }

    private static Point Snap(double x, double y) => new(Math.Round(x) + 0.5, Math.Round(y) + 0.5);

    /// <param name="anchor">0 when the text starts at x, 1 when it ends there.</param>
    private void Write(DrawingContext drawing, string text, double x, double y, double anchor = 0)
    {
        var written = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), FontSize, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawing.DrawText(written, new Point(x - anchor * written.Width, y));
    }

    private void Point(double? x)
    {
        _pointer = x;
        InvalidateVisual();
    }

    private static DependencyProperty Register(string name, Type type, object? value) =>
        DependencyProperty.Register(name, type, typeof(HistoryChart), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
}