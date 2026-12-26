using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace eWeb.UI.Controls;

/// <summary>Lays out tabs in a row or column, shares the space equally, scrolls when they no longer fit, and animates every change.</summary>
public sealed class TabStripPanel : Panel
{
    private const double Gap = 4, MinLength = 76, MaxLength = 230, PinnedLength = 42, MaxHeader = 150, HeaderHeight = 28;

    /// <summary>A group's name, which takes as much room as it needs.</summary>
    public static readonly DependencyProperty IsHeaderProperty = DependencyProperty.RegisterAttached("IsHeader", typeof(bool), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.RegisterAttached("IsPinned", typeof(bool), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached("IsActive", typeof(bool), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    /// <summary>How deep a tab is nested below its parents. Only used when vertical.</summary>
    public static readonly DependencyProperty DepthProperty = DependencyProperty.RegisterAttached("Depth", typeof(int), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Height of a tab, whichever way they are arranged.</summary>
    public static readonly DependencyProperty TabHeightProperty = DependencyProperty.Register(nameof(TabHeight), typeof(double), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(36.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private readonly Dictionary<UIElement, Point> _positions = [];
    private readonly List<double> _lengths = [];
    private UIElement? _scrolledTo;
    private double _offset;
    private double _total;
    private UIElement? _dragged;
    private double _dragPosition;

    public TabStripPanel()
    {
        ClipToBounds = true;
        // Lets the wheel work between tabs as well.
        Background = System.Windows.Media.Brushes.Transparent;
    }

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double TabHeight
    {
        get => (double)GetValue(TabHeightProperty);
        set => SetValue(TabHeightProperty, value);
    }

    private bool IsVertical => Orientation == Orientation.Vertical;

    public static void SetIsPinned(DependencyObject o, bool value) => o.SetValue(IsPinnedProperty, value);
    public static bool GetIsPinned(DependencyObject o) => (bool)o.GetValue(IsPinnedProperty);
    public static void SetIsHeader(DependencyObject o, bool value) => o.SetValue(IsHeaderProperty, value);
    public static bool GetIsHeader(DependencyObject o) => (bool)o.GetValue(IsHeaderProperty);
    public static void SetIsActive(DependencyObject o, bool value) => o.SetValue(IsActiveProperty, value);
    public static bool GetIsActive(DependencyObject o) => (bool)o.GetValue(IsActiveProperty);
    public static void SetDepth(DependencyObject o, int value) => o.SetValue(DepthProperty, value);
    public static int GetDepth(DependencyObject o) => (int)o.GetValue(DepthProperty);

    /// <summary>The slot a tab dropped at <paramref name="point"/> would take.</summary>
    public int IndexAt(Point point)
    {
        var position = (IsVertical ? point.Y : point.X) + _offset;
        var start = 0.0;
        for (var i = 0; i < _lengths.Count; i++)
        {
            if (position < start + _lengths[i] + Gap / 2) return i;
            start += _lengths[i] + Gap;
        }
        return Math.Max(0, _lengths.Count - 1);
    }

    /// <summary>Keeps a tab under the pointer. Pass null to let it settle into its slot.</summary>
    /// <param name="start">Where the tab's leading edge should be.</param>
    public void Drag(UIElement? element, double start = 0)
    {
        var released = element is null ? _dragged : null;
        _dragged = element;
        _dragPosition = start;
        if (released is not null)
        {
            SetZIndex(released, 0);
            Motion.GlideFrom(released, default);
        }
        else if (element is not null) SetZIndex(element, 10);
        InvalidateArrange();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var viewport = IsVertical ? ActualHeight : ActualWidth;
        if (_total <= viewport) return;
        _offset -= e.Delta * 0.6;
        e.Handled = true;
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size available)
    {
        _lengths.Clear();
        var children = InternalChildren.Cast<UIElement>().ToList();
        if (IsVertical) _lengths.AddRange(children.Select(c => GetIsHeader(c) ? HeaderHeight : TabHeight));
        else
        {
            foreach (var header in children.Where(GetIsHeader)) header.Measure(new Size(MaxHeader, TabHeight));
            var pinned = children.Count(GetIsPinned);
            var tabs = children.Count(c => !GetIsPinned(c) && !GetIsHeader(c));
            var width = double.IsFinite(available.Width) ? available.Width : MaxLength * children.Count;
            var free = width - pinned * (PinnedLength + Gap) - children.Where(GetIsHeader).Sum(h => h.DesiredSize.Width + Gap);
            var shared = tabs == 0 ? 0 : Math.Clamp(free / tabs - Gap, MinLength, MaxLength);
            _lengths.AddRange(children.Select(c => GetIsHeader(c) ? c.DesiredSize.Width : GetIsPinned(c) ? PinnedLength : shared));
        }
        for (var i = 0; i < children.Count; i++)
            children[i].Measure(IsVertical ? new Size(available.Width, _lengths[i]) : new Size(_lengths[i], TabHeight));

        _total = _lengths.Sum() + Gap * Math.Max(0, _lengths.Count - 1);
        return IsVertical
            ? new Size(double.IsFinite(available.Width) ? available.Width : MaxLength, Math.Min(_total, available.Height))
            : new Size(Math.Min(_total, available.Width), TabHeight);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var viewport = IsVertical ? final.Height : final.Width;
        ScrollToActive(viewport);
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _total - viewport));

        var previous = new Dictionary<UIElement, Point>(_positions);
        _positions.Clear();
        var start = -_offset;
        for (var i = 0; i < InternalChildren.Count && i < _lengths.Count; i++)
        {
            var child = InternalChildren[i];
            var indent = IsVertical ? Math.Min(GetDepth(child), 6) * 14.0 : 0;
            var position = IsVertical ? new Point(indent, start) : new Point(start, 0);
            child.Arrange(new Rect(position, IsVertical ? new Size(Math.Max(0, final.Width - indent), _lengths[i]) : new Size(_lengths[i], final.Height)));
            _positions[child] = position;

            if (child == _dragged) Motion.Hold(child, IsVertical ? 0 : _dragPosition - position.X, IsVertical ? _dragPosition - position.Y : 0);
            else if (!previous.TryGetValue(child, out var old)) Motion.SlideIn(child, IsVertical ? -12 : 0, IsVertical ? 0 : 10);
            else if (old != position) Motion.GlideFrom(child, old - position);
            start += _lengths[i] + Gap;
        }
        return final;
    }

    private void ScrollToActive(double viewport)
    {
        var start = 0.0;
        for (var i = 0; i < InternalChildren.Count && i < _lengths.Count; i++)
        {
            var child = InternalChildren[i];
            if (GetIsActive(child))
            {
                // Only when the active tab changes, so the wheel can still scroll away from it.
                if (child == _scrolledTo) return;
                _scrolledTo = child;
                _offset = Math.Min(_offset, start);
                _offset = Math.Max(_offset, start + _lengths[i] - viewport);
                return;
            }
            start += _lengths[i] + Gap;
        }
    }
}

/// <summary>Gives its first child what is left after the others, keeping them directly behind it.</summary>
public sealed class LeadingPanel : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(LeadingPanel),
        new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        var vertical = Orientation == Orientation.Vertical;
        double used = 0, across = 0;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var child = InternalChildren[i];
            var left = Math.Max(0, (vertical ? available.Height : available.Width) - used);
            child.Measure(vertical ? new Size(available.Width, left) : new Size(left, available.Height));
            used += vertical ? child.DesiredSize.Height : child.DesiredSize.Width;
            across = Math.Max(across, vertical ? child.DesiredSize.Width : child.DesiredSize.Height);
        }
        return vertical ? new Size(across, used) : new Size(used, across);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var vertical = Orientation == Orientation.Vertical;
        var start = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(vertical ? new Rect(0, start, final.Width, child.DesiredSize.Height) : new Rect(start, 0, child.DesiredSize.Width, final.Height));
            start += vertical ? child.DesiredSize.Height : child.DesiredSize.Width;
        }
        return final;
    }
}
