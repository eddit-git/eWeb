using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using eWeb.Core;

namespace eWeb.UI.Controls;

public enum WindowPart { Tabs, Toolbar, Bookmarks, SidePanel, Facts, Status, Page }

public enum WindowEdge { Left, Top, Right, Bottom }

/// <summary>A small drawing of the window. Where <see cref="IsEditable"/> is set, its parts can be dragged to another edge.</summary>
public sealed class LayoutMap : FrameworkElement
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(Layout), typeof(LayoutMap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(nameof(IsEditable), typeof(bool), typeof(LayoutMap), new FrameworkPropertyMetadata(false));
    public static readonly DependencyProperty MoveCommandProperty = DependencyProperty.Register(nameof(MoveCommand), typeof(ICommand), typeof(LayoutMap));

    private WindowPart? _dragged;
    private WindowPart? _pointed;
    private WindowEdge? _target;
    private Point _pressedAt;
    private bool _isDragging;

    public LayoutMap()
    {
        // Drawn with the colors of the theme, so it has to be drawn again when they change.
        Loaded += (_, _) => InvalidateVisual();
        IsVisibleChanged += (_, _) => InvalidateVisual();
    }

    public Layout? Layout { get => (Layout?)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }
    public bool IsEditable { get => (bool)GetValue(IsEditableProperty); set => SetValue(IsEditableProperty, value); }

    /// <summary>Receives a tuple of the part and the edge it was dropped at.</summary>
    public ICommand? MoveCommand { get => (ICommand?)GetValue(MoveCommandProperty); set => SetValue(MoveCommandProperty, value); }

    public static T Get<T>(Layout layout, Setting<T> setting) where T : notnull => (T)layout.Values.GetValueOrDefault(setting, setting.Default);

    /// <summary>Where each part is, from the outside to the inside like in the real window.</summary>
    internal static IReadOnlyList<(WindowPart Part, Rect Area)> Arrange(Layout layout, Size size)
    {
        var bar = Math.Max(6, size.Height * 0.085);
        var thin = bar * 0.55;
        var free = new Rect(size);
        var parts = new List<(WindowPart, Rect)>();
        var tabs = Get(layout, BrowserSettings.TabPosition);
        var isToolbarBottom = Get(layout, BrowserSettings.ToolbarPosition) == EdgePosition.Bottom;
        var hasBookmarks = Get(layout, BrowserSettings.BookmarkBar) != BookmarkBarMode.Never;
        var isBookmarksBottom = Get(layout, BrowserSettings.BookmarkBarPosition) == EdgePosition.Bottom;

        // The title bar holds the tabs, or the toolbar when the tabs are elsewhere.
        if (tabs == TabPosition.Top) Take(WindowPart.Tabs, WindowEdge.Top, bar);
        if (!isToolbarBottom) Take(WindowPart.Toolbar, WindowEdge.Top, bar);
        else if (tabs != TabPosition.Top) Take(null, WindowEdge.Top, bar);
        if (hasBookmarks && !isBookmarksBottom) Take(WindowPart.Bookmarks, WindowEdge.Top, thin);
        if (Get(layout, BrowserSettings.ShowStatusBar)) Take(WindowPart.Status, WindowEdge.Bottom, thin);
        if (Get(layout, BrowserSettings.ShowDeveloperBar)) Take(WindowPart.Facts, WindowEdge.Bottom, thin);
        if (tabs == TabPosition.Bottom) Take(WindowPart.Tabs, WindowEdge.Bottom, bar);
        if (isToolbarBottom) Take(WindowPart.Toolbar, WindowEdge.Bottom, bar);
        if (hasBookmarks && isBookmarksBottom) Take(WindowPart.Bookmarks, WindowEdge.Bottom, thin);
        var tabsWidth = Math.Clamp(Get(layout, BrowserSettings.SideTabsWidth) / 1400.0, 0.05, 0.3) * size.Width;
        if (tabs == TabPosition.Left) Take(WindowPart.Tabs, WindowEdge.Left, tabsWidth);
        if (tabs == TabPosition.Right) Take(WindowPart.Tabs, WindowEdge.Right, tabsWidth);
        Take(WindowPart.SidePanel, Get(layout, BrowserSettings.SidePanelPosition) == PanelSide.Right ? WindowEdge.Right : WindowEdge.Left, size.Width * 0.17);
        parts.Add((WindowPart.Page, free));
        return parts;

        void Take(WindowPart? part, WindowEdge edge, double length)
        {
            var area = edge switch
            {
                WindowEdge.Top => new Rect(free.X, free.Y, free.Width, length), WindowEdge.Bottom => new Rect(free.X, free.Bottom - length, free.Width, length),
                WindowEdge.Left => new Rect(free.X, free.Y, length, free.Height), _ => new Rect(free.Right - length, free.Y, length, free.Height),
            };
            free = edge switch
            {
                WindowEdge.Top => new Rect(free.X, area.Bottom, free.Width, free.Height - length), WindowEdge.Bottom => new Rect(free.X, free.Y, free.Width, free.Height - length),
                WindowEdge.Left => new Rect(area.Right, free.Y, free.Width - length, free.Height), _ => new Rect(free.X, free.Y, free.Width - length, free.Height),
            };
            if (part is { } known) parts.Add((known, area));
        }
    }

    internal static IReadOnlyList<WindowEdge> GetEdges(WindowPart part) => part switch
    {
        WindowPart.Tabs => [WindowEdge.Top, WindowEdge.Left, WindowEdge.Right, WindowEdge.Bottom],
        WindowPart.Toolbar or WindowPart.Bookmarks => [WindowEdge.Top, WindowEdge.Bottom],
        WindowPart.SidePanel => [WindowEdge.Left, WindowEdge.Right],
        _ => [],
    };

    /// <summary>The closest edge that the part can go to.</summary>
    internal static WindowEdge? FindEdge(WindowPart part, Point point, Size size) =>
        GetEdges(part) is { Count: > 0 } edges ? edges.MinBy(e => e switch
        {
            WindowEdge.Left => point.X / size.Width, WindowEdge.Right => 1 - point.X / size.Width, WindowEdge.Top => point.Y / size.Height, _ => 1 - point.Y / size.Height,
        }) : null;

    protected override void OnRender(DrawingContext drawing)
    {
        if (Layout is not { } layout || ActualWidth < 20 || ActualHeight < 20) return;
        var size = new Size(ActualWidth, ActualHeight);
        var border = new Pen(Find("BorderBrush"), 1);
        var radius = IsEditable ? 10.0 : 5.0;
        drawing.PushClip(new RectangleGeometry(new Rect(size), radius, radius));
        drawing.DrawRectangle(Find("SurfaceBrush"), null, new Rect(size));
        foreach (var (part, area) in Arrange(layout, size))
        {
            var inner = area;
            inner.Inflate(-Math.Min(1, area.Width / 4), -Math.Min(1, area.Height / 4));
            var fill = Find(part switch { WindowPart.Tabs => "AccentBrush", WindowPart.Toolbar => "HighlightBrush", WindowPart.Bookmarks => "WarningBrush", WindowPart.SidePanel => "SuccessBrush", WindowPart.Page => "BackgroundBrush", _ => "MutedTextBrush" });
            drawing.PushOpacity(part == WindowPart.Page ? 1 : _isDragging && part == _dragged ? 0.25 : !_isDragging && IsEditable && part == _pointed ? 0.75 : 0.5);
            drawing.DrawRoundedRectangle(fill, null, inner, 2, 2);
            drawing.Pop();
            if (IsEditable && GetTitle(part) is { Length: > 0 } title) DrawTitle(drawing, title, inner);
        }
        if (_isDragging && _target is { } edge)
        {
            var (w, h) = (size.Width, size.Height);
            const double Mark = 5;
            drawing.DrawRectangle(Find("TextBrush"), null, edge switch { WindowEdge.Left => new Rect(0, 0, Mark, h), WindowEdge.Right => new Rect(w - Mark, 0, Mark, h), WindowEdge.Top => new Rect(0, 0, w, Mark), _ => new Rect(0, h - Mark, w, Mark) });
        }
        drawing.Pop();
        drawing.DrawRoundedRectangle(null, border, new Rect(0.5, 0.5, size.Width - 1, size.Height - 1), radius, radius);
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEditable || PartAt(e.GetPosition(this)) is not { } part || GetEdges(part).Count == 0) return;
        (_dragged, _pressedAt) = (part, e.GetPosition(this));
        e.Handled = CaptureMouse();
        if (Window.GetWindow(this) is { } window) window.PreviewKeyDown += OnWindowKey;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsEditable) return;
        var point = e.GetPosition(this);
        if (_dragged is not { } part)
        {
            var pointed = PartAt(point) is { } p && GetEdges(p).Count > 0 ? p : (WindowPart?)null;
            Cursor = pointed is null ? null : Cursors.SizeAll;
            if (pointed == _pointed) return;
            _pointed = pointed;
        }
        else
        {
            if (!_isDragging && (point - _pressedAt).Length < 5) return;
            _isDragging = true;
            _target = FindEdge(part, point, RenderSize);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _pointed = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var drop = _isDragging && _dragged is { } part && _target is { } edge ? (part, edge) : ((WindowPart, WindowEdge)?)null;
        Stop();
        if (drop is { } move) MoveCommand?.Execute(move);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => Stop();

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Stop();
    }

    private void Stop()
    {
        if (Window.GetWindow(this) is { } window) window.PreviewKeyDown -= OnWindowKey;
        (_dragged, _target, _isDragging) = (null, null, false);
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    private WindowPart? PartAt(Point point)
    {
        if (Layout is not { } layout) return null;
        foreach (var (part, area) in Arrange(layout, RenderSize)) if (area.Contains(point)) return part;
        return null;
    }

    private static string GetTitle(WindowPart part) => part switch
    {
        WindowPart.Tabs => "Tabs", WindowPart.Toolbar => "Address bar and buttons", WindowPart.Bookmarks => "Bookmarks", WindowPart.SidePanel => "Side panel", WindowPart.Facts => "Facts about the page", WindowPart.Status => "Status bar", _ => "Page",
    };

    private void DrawTitle(DrawingContext drawing, string title, Rect area)
    {
        var text = new FormattedText(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 12, Find("TextBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.Height > area.Height + 4) text.SetFontSize(Math.Max(8, area.Height - 2));
        if (text.Width > area.Width - 6) { text.MaxTextWidth = Math.Max(10, area.Width - 6); text.MaxLineCount = 3; text.TextAlignment = TextAlignment.Center; drawing.DrawText(text, new Point(area.X + 3, area.Y + Math.Max(0, (area.Height - text.Height) / 2))); }
        else drawing.DrawText(text, new Point(area.X + (area.Width - text.Width) / 2, area.Y + (area.Height - text.Height) / 2));
    }

    private Brush Find(string name) => (Brush)FindResource(name);
}