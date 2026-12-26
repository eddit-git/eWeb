using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>Edits a color as #RRGGBB, by typing or with a picker.</summary>
public sealed partial class ColorField : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(ColorField),
        new FrameworkPropertyMetadata("#000000", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorField)d).Show()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(ColorField),
        new PropertyMetadata("", (d, e) =>
        {
            AutomationProperties.SetName(((ColorField)d).Swatch, $"Choose {e.NewValue}");
            AutomationProperties.SetName(((ColorField)d).Code, (string)e.NewValue);
        }));

    private double _hue, _saturation, _brightness;
    private bool _isShowing;

    public ColorField()
    {
        InitializeComponent();
        Show();
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>What the color is for, read aloud by screen readers.</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <param name="hue">0 to 360. The others go from 0 to 1.</param>
    public static string FromHsv(double hue, double saturation, double brightness)
    {
        return string.Create(CultureInfo.InvariantCulture, $"#{Part(5):X2}{Part(3):X2}{Part(1):X2}");

        int Part(int offset)
        {
            var k = (offset + hue / 60) % 6;
            return (int)Math.Round(255 * (brightness - brightness * saturation * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))));
        }
    }

    public static (double Hue, double Saturation, double Brightness) ToHsv(string color)
    {
        var (r, g, b) = (Part(1), Part(3), Part(5));
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        var range = max - min;
        var hue = range == 0 ? 0 : max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return ((hue * 60 + 360) % 360, max == 0 ? 0 : range / max, max);

        double Part(int index) => int.Parse(color.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
    }

    private void Show()
    {
        if (!Theme.IsColor(Value)) return;
        _isShowing = true;
        Sample.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Value));
        if (!Code.IsKeyboardFocused) Code.Text = Value;
        // Gray has no hue and black no saturation, so the picker keeps the ones it had.
        if (FromHsv(_hue, _saturation, _brightness) != Value.ToUpperInvariant()) (_hue, _saturation, _brightness) = ToHsv(Value);
        Hue.Value = _hue;
        HueFill.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(FromHsv(_hue, 1, 1)));
        Canvas.SetLeft(Marker, _saturation * Plane.Width - Marker.Width / 2);
        Canvas.SetTop(Marker, (1 - _brightness) * Plane.Height - Marker.Height / 2);
        _isShowing = false;
    }

    private void Choose(double hue, double saturation, double brightness)
    {
        (_hue, _saturation, _brightness) = (hue, Math.Clamp(saturation, 0, 1), Math.Clamp(brightness, 0, 1));
        var color = FromHsv(_hue, _saturation, _brightness);
        if (color == Value) Show();
        else Value = color;
        Code.Text = color;
    }

    private void ChooseAt(Point point) => Choose(_hue, point.X / Plane.Width, 1 - point.Y / Plane.Height);

    private void OnSwatchClick(object sender, RoutedEventArgs e)
    {
        Picker.IsOpen = true;
        Plane.Focus();
    }

    private void OnCodeChanged(object sender, TextChangedEventArgs e)
    {
        if (Code.IsKeyboardFocused && Theme.IsColor(Code.Text)) Value = Code.Text;
    }

    private void OnCodeLeft(object sender, KeyboardFocusChangedEventArgs e) => Code.Text = Value;

    private void OnHueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isShowing) Choose(e.NewValue % 360, _saturation, _brightness);
    }

    private void OnPlaneDown(object sender, MouseButtonEventArgs e)
    {
        Plane.CaptureMouse();
        ChooseAt(e.GetPosition(Plane));
        e.Handled = true;
    }

    private void OnPlaneMove(object sender, MouseEventArgs e)
    {
        if (Plane.IsMouseCaptured) ChooseAt(e.GetPosition(Plane));
    }

    private void OnPlaneUp(object sender, MouseButtonEventArgs e) => Plane.ReleaseMouseCapture();

    private void OnPlaneKey(object sender, KeyEventArgs e)
    {
        var (x, y) = e.Key switch { Key.Left => (-0.02, 0.0), Key.Right => (0.02, 0.0), Key.Up => (0.0, 0.02), Key.Down => (0.0, -0.02), _ => (0.0, 0.0) };
        if (x == 0 && y == 0) return;
        Choose(_hue, _saturation + x, _brightness + y);
        e.Handled = true;
    }
}