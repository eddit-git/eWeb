using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using eWeb.Core;
using eWeb.Theming;

namespace eWeb.UI.Controls;

/// <summary>Every animation started from code goes through here, so one setting controls them all.</summary>
public static class Motion
{
    private static readonly IEasingFunction Ease = CreateEase();

    private static bool _isSaving;

    public static MotionLevel Level { get; private set; }

    /// <summary>Multiplies every duration. Below 1 is faster.</summary>
    public static double Speed { get; private set; } = 1;

    /// <param name="isSaving">Nothing moves while eWeb saves energy, but things may still fade.</param>
    public static void Configure(MotionLevel level, bool isSaving = false, double speed = 1)
    {
        (Level, _isSaving, Speed) = (level, isSaving, speed);
        if (Application.Current is { } app) Styles.SetFadeSpeed(app, CanFade ? speed : 0);
    }

    private static MotionLevel Effective => Level != MotionLevel.System ? Level
        : SystemParameters.ClientAreaAnimation ? MotionLevel.Full : MotionLevel.Off;

    /// <summary>Whether things may slide, grow or spin.</summary>
    public static bool CanMove => Effective == MotionLevel.Full && !_isSaving;

    public static bool CanFade => Effective != MotionLevel.Off;

    public static void FadeIn(UIElement element, int milliseconds = 160)
    {
        if (CanFade) element.BeginAnimation(UIElement.OpacityProperty, Create(0, 1, milliseconds));
    }

    /// <summary>Plays an element's arrival from a small offset to its place.</summary>
    public static void SlideIn(UIElement element, double fromX, double fromY, int milliseconds = 200)
    {
        FadeIn(element, milliseconds);
        if (!CanMove) return;
        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        if (fromX != 0) transform.BeginAnimation(TranslateTransform.XProperty, Create(fromX, 0, milliseconds));
        if (fromY != 0) transform.BeginAnimation(TranslateTransform.YProperty, Create(fromY, 0, milliseconds));
    }

    /// <summary>Glides an element that has already been laid out at its new place from where it used to be.</summary>
    public static void GlideFrom(UIElement element, Vector offset, int milliseconds = 180)
    {
        if (element.RenderTransform is not TranslateTransform { IsFrozen: false } transform) element.RenderTransform = transform = new TranslateTransform();
        // An interrupted glide continues from where it is now.
        var start = offset + new Vector(transform.X, transform.Y);
        if (!CanMove || start.Length < 0.5)
        {
            Stop(transform);
            return;
        }
        transform.BeginAnimation(TranslateTransform.XProperty, Create(start.X, 0, milliseconds));
        transform.BeginAnimation(TranslateTransform.YProperty, Create(start.Y, 0, milliseconds));
    }

    /// <summary>Places an element by hand, for example under the pointer while it is dragged.</summary>
    public static void Hold(UIElement element, double x, double y)
    {
        if (element.RenderTransform is not TranslateTransform { IsFrozen: false } transform) element.RenderTransform = transform = new TranslateTransform();
        Stop(transform);
        transform.X = x;
        transform.Y = y;
    }

    public static DoubleAnimation Create(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds * Speed)) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };

    private static void Stop(TranslateTransform transform)
    {
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.X = transform.Y = 0;
    }

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
