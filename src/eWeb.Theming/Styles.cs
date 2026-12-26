using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using eWeb.Core;

namespace eWeb.Theming;

/// <summary>Loads eWeb's look into an application and replaces it while the application runs.</summary>
public static class Styles
{
    private const string FadeKey = "FadeDuration";

    /// <summary>Text and icon sizes used in XAML at the default settings, as FontN and IconN.</summary>
    private static readonly int[] Sizes = [8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 36, 42, 64];

    private static readonly Duration NormalFade = new(TimeSpan.FromMilliseconds(150));

    public static void Load(Application app)
    {
        app.Resources.MergedDictionaries.Add(Create(Themes.Default, InterfaceDensity.Comfortable, hasMaterial: false));
        app.Resources[FadeKey] = NormalFade;
        app.Resources.MergedDictionaries.Add(LoadControls());
    }

    /// <param name="hasMaterial">Windows draws something behind the window, so its frame may be translucent.</param>
    public static void Apply(Application app, Theme theme, InterfaceDensity density, bool hasMaterial) =>
        app.Resources.MergedDictionaries[0] = Create(theme, density, hasMaterial);

    /// <summary>Changes how long controls take to fade between states. Zero switches states at once.</summary>
    public static void SetFadeSpeed(Application app, double factor)
    {
        var duration = new Duration(NormalFade.TimeSpan * factor);
        if (app.Resources[FadeKey] is not Duration current || current == duration) return;
        app.Resources[FadeKey] = duration;
        // Storyboards inside templates are frozen when they load, so the templates have to be loaded again.
        app.Resources.MergedDictionaries[1] = LoadControls();
    }

    public static double GetScale(InterfaceDensity density) => density switch { InterfaceDensity.Compact => 0.85, InterfaceDensity.Touch => 1.25, _ => 1 };

    /// <summary>Every color and measure that styles refer to with DynamicResource.</summary>
    public static ResourceDictionary Create(Theme theme, InterfaceDensity density, bool hasMaterial)
    {
        var resources = new ResourceDictionary();
        foreach (var part in Theme.ColorParts) resources[$"{part.Color}Brush"] = Solid(theme.Get(part.Color));

        var glass = hasMaterial ? theme.Get(ThemeNumber.GlassOpacity) : 1;
        resources["WindowBrush"] = Solid(theme.Get(ThemeColor.Window), glass);
        // Surfaces in the color of the window show the window itself, so glass is not laid over glass.
        resources["ToolbarBrush"] = theme.Get(ThemeColor.Toolbar) == theme.Get(ThemeColor.Window) ? Brushes.Transparent : Solid(theme.Get(ThemeColor.Toolbar), glass);
        resources["TabBrush"] = theme.Get(ThemeColor.Tab) == theme.Get(ThemeColor.Window) ? Brushes.Transparent : Solid(theme.Get(ThemeColor.Tab), glass);
        resources["SidebarBrush"] = Solid(theme.Get(ThemeColor.Sidebar), glass);
        resources["FloatingBrush"] = Solid(theme.Get(ThemeColor.SecondaryBackground), 0.97);
        resources["AccentGradientBrush"] = Gradient(theme.Get(ThemeColor.GradientStart), theme.Get(ThemeColor.GradientEnd));
        resources["BackgroundGradientBrush"] = Gradient(theme.Get(ThemeColor.BackdropStart), theme.Get(ThemeColor.BackdropEnd));

        var radius = theme.Get(ThemeNumber.CornerRadius);
        resources["SmallRadius"] = new CornerRadius(Math.Round(radius * 0.6));
        resources["MediumRadius"] = new CornerRadius(radius);
        resources["LargeRadius"] = new CornerRadius(Math.Round(radius * 1.4));
        var shadow = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = theme.Get(ThemeNumber.Shadow) };
        shadow.Freeze();
        resources["PanelShadow"] = shadow;

        var fonts = new FontFamily(theme.Font == Theme.DefaultFont ? "Segoe UI Variable Text, Segoe UI" : $"{theme.Font}, Segoe UI");
        resources["UiFont"] = fonts;
        resources["DisplayFont"] = theme.Font == Theme.DefaultFont ? new FontFamily("Segoe UI Variable Display, Segoe UI") : fonts;
        var (text, icon) = (theme.Get(ThemeNumber.FontSize), theme.Get(ThemeNumber.IconSize));
        resources["UiFontSize"] = text;
        foreach (var size in Sizes)
        {
            resources[string.Create(CultureInfo.InvariantCulture, $"Font{size}")] = Math.Round(size * text / 13 * 2) / 2;
            resources[string.Create(CultureInfo.InvariantCulture, $"Icon{size}")] = Math.Round(size * icon / 14 * 2) / 2;
        }

        var scale = GetScale(density);
        var spacing = theme.Get(ThemeNumber.Spacing) * scale;
        var button = Math.Round(theme.Get(ThemeNumber.ToolbarHeight) * scale);
        var tab = Math.Round(theme.Get(ThemeNumber.TabHeight) * scale);
        resources["ToolbarButtonSize"] = button;
        resources["TabHeight"] = tab;
        resources["TitleBarHeight"] = Math.Max(tab + 8, button + 6);
        resources["FieldHeight"] = Math.Round(34 * Math.Max(scale, 0.9));
        resources["ButtonPadding"] = Space(16, 7, spacing);
        resources["RowPadding"] = Space(10, 7, spacing);
        resources["MenuPadding"] = Space(8, 7, spacing);
        resources["CardPadding"] = Space(18, 14, spacing);
        resources["ToolbarMargin"] = new Thickness(10, Math.Round(4 * spacing), 10, Math.Round(8 * spacing));
        return resources;
    }

    private static Thickness Space(double x, double y, double factor) => new(Math.Round(x * factor), Math.Round(y * factor), Math.Round(x * factor), Math.Round(y * factor));

    private static SolidColorBrush Solid(string color, double opacity = 1)
    {
        var value = (Color)ColorConverter.ConvertFromString(color);
        value.A = (byte)Math.Round(255 * opacity);
        var brush = new SolidColorBrush(value);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(string start, string end)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start), (Color)ColorConverter.ConvertFromString(end), new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static ResourceDictionary LoadControls() => new() { Source = new Uri("pack://application:,,,/eWeb.Theming;component/Controls.xaml") };
}