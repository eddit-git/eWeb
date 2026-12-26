using System.Windows;
using System.Windows.Controls;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>Gives a page the whole space, or that of a simulated device in the middle, drawn smaller if it does not fit.</summary>
public sealed class DeviceFrame : Decorator
{
    public static readonly DependencyProperty TestProperty = DependencyProperty.Register(nameof(Test), typeof(PageTest), typeof(DeviceFrame), new FrameworkPropertyMetadata(PageTest.None, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty ScaleProperty = DependencyProperty.Register(nameof(Scale), typeof(double), typeof(DeviceFrame), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public PageTest Test { get => (PageTest)GetValue(TestProperty); set => SetValue(TestProperty, value); }
    public double Scale { get => (double)GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        Child?.Measure(GetSize(available));
        return new(double.IsFinite(available.Width) ? available.Width : 0, double.IsFinite(available.Height) ? available.Height : 0);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var size = GetSize(final);
        Child?.Arrange(new Rect(new Point(Math.Floor((final.Width - size.Width) / 2), Math.Floor((final.Height - size.Height) / 2)), size));
        var scale = Test.GetScale(final.Width, final.Height);
        if (scale != Scale) Dispatcher.BeginInvoke(() => SetCurrentValue(ScaleProperty, scale));
        return final;
    }

    private Size GetSize(Size space) => Test.GetScale(space.Width, space.Height) is var scale && Test.HasSize ? new(Math.Round(Test.Width * scale), Math.Round(Test.Height * scale)) : space;
}