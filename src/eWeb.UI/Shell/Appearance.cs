using System.Windows;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.Theming;
using eWeb.UI.Controls;
using Microsoft.Win32;

namespace eWeb.UI.Shell;

/// <summary>
/// Gives the whole program the look of one profile. Windows of several profiles share it, because menus and dialogs
/// belong to the program, so the profile whose window was used last decides.
/// </summary>
public sealed class Appearance
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int FirstBuildWithMaterials = 22621;

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private ProfileContext? _context;
    private Theme? _draft;
    private (Theme, InterfaceDensity, WindowMaterial) _applied;

    public Appearance() => _clock.Tick += (_, _) => Refresh();

    public Theme Current { get; private set; } = Themes.Default;

    /// <summary>What Windows really draws behind the windows, which is nothing on older versions.</summary>
    public WindowMaterial Material { get; private set; }

    /// <summary>The look of every window was replaced.</summary>
    public event EventHandler? Changed;

    public static bool SupportsMaterials => Environment.OSVersion.Version.Build >= FirstBuildWithMaterials && ReadPreference("EnableTransparency") != 0;

    public static bool IsWindowsLight => ReadPreference("AppsUseLightTheme") != 0;

    public void Follow(ProfileContext context)
    {
        if (context == _context) return;
        // Windows tells about changes until the program ends, which is also how long this object lives.
        if (_context is null)
        {
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            // Unplugged or plugged in.
            SystemEvents.PowerModeChanged += (_, _) => _dispatcher.BeginInvoke(Refresh);
        }
        else _context.Settings.Changed -= OnSettingChanged;
        _context = context;
        _draft = null;
        context.Settings.Changed += OnSettingChanged;
        Refresh();
    }

    /// <summary>Shows a theme that is still being edited, or ends that with null.</summary>
    public void Preview(Theme? draft)
    {
        _draft = draft;
        Refresh();
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => _dispatcher.BeginInvoke(Refresh);

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting.Category == BrowserSettings.Appearance || setting == BrowserSettings.Motion || setting == BrowserSettings.EnergySaver || setting == BrowserSettings.PageColors) Refresh();
    }

    private void Refresh()
    {
        if (_context is not { } context) return;
        var settings = context.Settings;
        _clock.IsEnabled = settings.Get(BrowserSettings.ThemeMode) == ThemeSwitching.Schedule;
        var theme = _draft ?? Themes.GetCurrent(settings, DateTime.Now.TimeOfDay, IsWindowsLight);
        context.Engine.PageColors = settings.Get(BrowserSettings.PageColors) is var colors && colors == PageColorScheme.Theme ? theme.IsDark ? PageColorScheme.Dark : PageColorScheme.Light : colors;
        Motion.Configure(settings.Get(BrowserSettings.Motion), ResourceCare.IsSavingEnergy(settings), 1 / theme.Get(ThemeNumber.AnimationSpeed));

        var look = (theme, settings.Get(BrowserSettings.Density), SupportsMaterials ? settings.Get(BrowserSettings.Material) : WindowMaterial.None);
        if (look == _applied) return;
        _applied = look;
        (Current, Material) = (theme, look.Item3);
        if (Application.Current is { } app) Styles.Apply(app, theme, look.Item2, Material != WindowMaterial.None);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int? ReadPreference(string name)
    {
        try { return Registry.GetValue($@"HKEY_CURRENT_USER\{Personalize}", name, null) as int?; }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.IO.IOException) { return null; }
    }
}