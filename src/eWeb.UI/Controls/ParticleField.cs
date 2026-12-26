using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace eWeb.UI.Controls;

/// <summary>
/// A field of small dashes that light up in a soft ring around the pointer. The graphics card draws it, without a web page or any script.
/// It rests while its tab is hidden or its window is in the background, and stands still when animations are off.
/// </summary>
public sealed class ParticleField : FrameworkElement
{
    private const double RippleSpeed = 620, RippleSeconds = 1.8, RestAfterSeconds = 90;

    public static readonly DependencyProperty FirstBrushProperty = Register(nameof(FirstBrush), typeof(Brush), null);
    public static readonly DependencyProperty SecondBrushProperty = Register(nameof(SecondBrush), typeof(Brush), null);
    public static readonly DependencyProperty ThirdBrushProperty = Register(nameof(ThirdBrush), typeof(Brush), null);
    public static readonly DependencyProperty SpacingProperty = Register(nameof(Spacing), typeof(double), 32d);

    private readonly (Point Center, double Start)[] _ripples = [(default, double.MinValue), (default, double.MinValue)];
    private ParticleEffect? _effect;
    private Point _center, _pointer;
    private TimeSpan _moved;
    private bool _hasCenter;
    private double _time;
    private TimeSpan _last = TimeSpan.MinValue;
    private Window? _window;
    private bool _isRunning;

    public ParticleField()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            // The field lies behind the page, so it listens to the whole window.
            if (_window is not null)
            {
                _window.PreviewMouseDown += OnMouseDown;
                _window.Activated += OnActivation;
                _window.Deactivated += OnActivation;
            }
            // Windows Remote Desktop and a few old graphics cards cannot do this. They show the plain background.
            if (RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly && RenderCapability.IsPixelShaderVersionSupported(3, 0)) Effect = _effect = new ParticleEffect();
            InvalidateVisual();
            Update();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
            {
                _window.PreviewMouseDown -= OnMouseDown;
                _window.Activated -= OnActivation;
                _window.Deactivated -= OnActivation;
            }
            _window = null;
            Update();
        };
        IsVisibleChanged += (_, _) => Update();
    }

    public Brush? FirstBrush { get => (Brush?)GetValue(FirstBrushProperty); set => SetValue(FirstBrushProperty, value); }
    public Brush? SecondBrush { get => (Brush?)GetValue(SecondBrushProperty); set => SetValue(SecondBrushProperty, value); }
    public Brush? ThirdBrush { get => (Brush?)GetValue(ThirdBrushProperty); set => SetValue(ThirdBrushProperty, value); }

    /// <summary>The distance between dashes. Smaller means more of them.</summary>
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>How far the ring moves towards the pointer in one frame, the same at any frame rate.</summary>
    internal static Point Follow(Point center, Point target, double seconds) => center + (target - center) * (1 - Math.Exp(-seconds * 3.4));

    protected override void OnRender(DrawingContext context)
    {
        if (_effect is null) return;
        // The shader replaces this surface with the dashes.
        context.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (!_hasCenter && ActualWidth > 0) (_center, _hasCenter) = (new(ActualWidth / 2, ActualHeight / 2), true);
        _effect.Area = new(ActualWidth, ActualHeight);
        _effect.Look = new(Math.Clamp(Math.Min(ActualWidth, ActualHeight) * 0.4, 130, 420), Math.Max(12, Spacing), VisualTreeHelper.GetDpi(this).DpiScaleX, 0);
        (_effect.ColorA, _effect.ColorB, _effect.ColorC) = (ColorOf(FirstBrush), ColorOf(SecondBrush), ColorOf(ThirdBrush));
        Apply();
    }

    private static DependencyProperty Register(string name, Type type, object? value) =>
        DependencyProperty.Register(name, type, typeof(ParticleField), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color ?? Colors.SteelBlue;

    private void Apply()
    {
        _effect!.Center = _center;
        _effect.Wave = new(Math.Sin(_time * 0.8), Math.Cos(_time * 0.8), Math.Sin(_time * 1.1), Math.Cos(_time * 1.1));
        (_effect.RippleA, _effect.RippleB) = (RippleOf(0), RippleOf(1));
    }

    private Point4D RippleOf(int index)
    {
        var (center, start) = _ripples[index];
        var age = _time - start;
        return age is >= 0 and < RippleSeconds ? new(center.X, center.Y, age * RippleSpeed, 1 - age / RippleSeconds) : default;
    }

    private void OnActivation(object? sender, EventArgs e) => Update();

    private void Update()
    {
        var wanted = IsVisible && _window is { IsActive: true } && _effect is not null && Motion.CanMove;
        if (wanted == _isRunning) return;
        _isRunning = wanted;
        if (wanted) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
        _last = TimeSpan.MinValue;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_window is null || !Motion.CanMove) { Update(); return; }
        var now = ((RenderingEventArgs)e).RenderingTime;
        var pointer = Mouse.GetPosition(this);
        if (pointer != _pointer || _moved > now) (_pointer, _moved) = (pointer, now);
        var rested = (now - _moved).TotalSeconds;
        // Nobody seems to be looking, so the field stands still until the pointer moves again.
        if (rested > RestAfterSeconds) { _last = TimeSpan.MinValue; return; }
        // Full smoothness matters while the ring follows the pointer. Otherwise half of it saves half the power.
        if (_last != TimeSpan.MinValue && (now - _last).TotalMilliseconds < (rested > 2 ? 30 : 12)) return;
        var elapsed = _last == TimeSpan.MinValue ? 0 : Math.Min(0.1, (now - _last).TotalSeconds);
        _last = now;
        _time += elapsed;

        var target = _window.IsMouseOver && new Rect(RenderSize).Contains(pointer) ? pointer
            // Nobody is pointing at the page, so the ring wanders around its middle.
            : new Point(ActualWidth * (0.5 + 0.22 * Math.Sin(_time * 0.33)), ActualHeight * (0.5 + 0.18 * Math.Sin(_time * 0.47)));
        _center = Follow(_center, target, elapsed);
        Apply();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(this);
        if (!_isRunning || !new Rect(RenderSize).Contains(at)) return;
        _ripples[0] = _ripples[1];
        _ripples[1] = (at, _time);
    }

    private sealed class ParticleEffect : ShaderEffect
    {
        private static readonly PixelShader Shader = new() { UriSource = new Uri("pack://application:,,,/eWeb.UI;component/Controls/Particles.ps"), ShaderRenderMode = ShaderRenderMode.HardwareOnly };

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(nameof(Input), typeof(ParticleEffect), 0);
        public static readonly DependencyProperty AreaProperty = Constant<Point>(nameof(Area), 0);
        public static readonly DependencyProperty CenterProperty = Constant<Point>(nameof(Center), 1);
        public static readonly DependencyProperty LookProperty = Constant<Point4D>(nameof(Look), 2);
        public static readonly DependencyProperty WaveProperty = Constant<Point4D>(nameof(Wave), 3);
        public static readonly DependencyProperty RippleAProperty = Constant<Point4D>(nameof(RippleA), 4);
        public static readonly DependencyProperty RippleBProperty = Constant<Point4D>(nameof(RippleB), 5);
        public static readonly DependencyProperty ColorAProperty = Constant<Color>(nameof(ColorA), 6);
        public static readonly DependencyProperty ColorBProperty = Constant<Color>(nameof(ColorB), 7);
        public static readonly DependencyProperty ColorCProperty = Constant<Color>(nameof(ColorC), 8);

        public ParticleEffect()
        {
            PixelShader = Shader;
            foreach (var property in new[] { InputProperty, AreaProperty, CenterProperty, LookProperty, WaveProperty, RippleAProperty, RippleBProperty, ColorAProperty, ColorBProperty, ColorCProperty })
                UpdateShaderValue(property);
        }

        public Brush Input { get => Get<Brush>(InputProperty); set => SetValue(InputProperty, value); }
        public Point Area { get => Get<Point>(AreaProperty); set => SetValue(AreaProperty, value); }
        public Point Center { get => Get<Point>(CenterProperty); set => SetValue(CenterProperty, value); }
        public Point4D Look { get => Get<Point4D>(LookProperty); set => SetValue(LookProperty, value); }
        public Point4D Wave { get => Get<Point4D>(WaveProperty); set => SetValue(WaveProperty, value); }
        public Point4D RippleA { get => Get<Point4D>(RippleAProperty); set => SetValue(RippleAProperty, value); }
        public Point4D RippleB { get => Get<Point4D>(RippleBProperty); set => SetValue(RippleBProperty, value); }
        public Color ColorA { get => Get<Color>(ColorAProperty); set => SetValue(ColorAProperty, value); }
        public Color ColorB { get => Get<Color>(ColorBProperty); set => SetValue(ColorBProperty, value); }
        public Color ColorC { get => Get<Color>(ColorCProperty); set => SetValue(ColorCProperty, value); }

        private static DependencyProperty Constant<T>(string name, int register) where T : struct =>
            DependencyProperty.Register(name, typeof(T), typeof(ParticleEffect), new UIPropertyMetadata(default(T), PixelShaderConstantCallback(register)));

        private T Get<T>(DependencyProperty property) => (T)GetValue(property);
    }
}
