using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Holds the content of every tab of a window. Web pages must stay in the window while hidden, or they would be recreated.</summary>
public sealed class PageHost : Panel
{
    private const double Gap = 6;

    private readonly Dictionary<TabViewModel, TabPageView> _views = [];
    private readonly List<Thumb> _dividers = [];
    private readonly Border _frame = new() { BorderThickness = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private BrowserWindowViewModel? _window;
    private SplitViewModel? _split;
    private Size _size;

    public PageHost()
    {
        _frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        InternalChildren.Add(_frame);
        DataContextChanged += (_, _) => Attach(DataContext as BrowserWindowViewModel);
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsFinite(available.Width) ? available.Width : 0, double.IsFinite(available.Height) ? available.Height : 0);
        foreach (var (child, area) in GetAreas(size)) child.Measure(area.Size);
        return new Size(double.IsFinite(available.Width) ? available.Width : 0, double.IsFinite(available.Height) ? available.Height : 0);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _size = final;
        foreach (var (child, area) in GetAreas(final)) child.Arrange(area);
        return final;
    }

    /// <summary>Where everything goes. A page that is not part of the split view keeps the whole area, so that showing it again needs no new layout.</summary>
    private Dictionary<UIElement, Rect> GetAreas(Size size)
    {
        var whole = new Rect(size);
        var areas = InternalChildren.Cast<UIElement>().ToDictionary(c => c, _ => whole);
        if (_split is null) return areas;
        var (panes, dividers) = SplitGeometry.Arrange(_split.Layout, _split.Tabs.Count, _split.Sizes, size.Width, size.Height, Gap);
        for (var i = 0; i < panes.Count; i++)
        {
            if (!_views.TryGetValue(_split.Tabs[i], out var view)) continue;
            var pane = ToRect(panes[i]);
            // Web pages cover whatever is drawn below them, so the frame needs room of its own.
            areas[view] = new Rect(pane.X + 2, pane.Y + 2, Math.Max(0, pane.Width - 4), Math.Max(0, pane.Height - 4));
            if (_split.Tabs[i] == _window!.ActiveTab) areas[_frame] = pane;
        }
        for (var i = 0; i < _dividers.Count && i < dividers.Count; i++) areas[_dividers[i]] = ToRect(dividers[i].Area);
        return areas;

        static Rect ToRect(PaneArea area) => new(area.X, area.Y, area.Width, area.Height);
    }

    private void ShowSplit()
    {
        if (_split != _window?.Split)
        {
            if (_split is not null) _split.PropertyChanged -= OnSplitChanged;
            _split = _window?.Split;
            if (_split is not null) _split.PropertyChanged += OnSplitChanged;
        }
        foreach (var divider in _dividers) InternalChildren.Remove(divider);
        _dividers.Clear();
        _frame.Visibility = _split is null ? Visibility.Collapsed : Visibility.Visible;
        if (_split is { } split)
            foreach (var place in SplitGeometry.Arrange(split.Layout, split.Tabs.Count, split.Sizes, 1, 1, 0).Dividers)
            {
                var divider = new Thumb { Cursor = place.MovesSideways ? Cursors.SizeWE : Cursors.SizeNS, Template = DividerTemplate, Focusable = true };
                AutomationProperties.SetName(divider, "Divider between panels");
                divider.DragDelta += (_, e) => MoveDivider(divider, place, e.HorizontalChange, e.VerticalChange);
                divider.DragCompleted += (_, _) => _window?.Shell.RequestSessionSave(_window.Context);
                divider.KeyDown += (_, e) =>
                {
                    var step = e.Key switch { Key.Left or Key.Up => -20, Key.Right or Key.Down => 20, _ => 0 };
                    if (step == 0) return;
                    e.Handled = true;
                    MoveDivider(divider, place, step, step);
                };
                _dividers.Add(divider);
                InternalChildren.Add(divider);
            }
        InvalidateMeasure();
    }

    private void MoveDivider(Thumb divider, SplitDivider place, double x, double y)
    {
        if (_split is not { } split) return;
        var origin = divider.TranslatePoint(default, this);
        split.MoveDivider(place.Index, place.MovesSideways ? (origin.X + x) / Math.Max(1, _size.Width) : (origin.Y + y) / Math.Max(1, _size.Height));
    }

    private void OnSplitChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SplitViewModel.Sizes)) InvalidateMeasure();
        else ShowSplit();
    }

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserWindowViewModel.Split)) ShowSplit();
        else if (e.PropertyName == nameof(BrowserWindowViewModel.ActiveTab)) InvalidateArrange();
    }

    private static readonly ControlTemplate DividerTemplate = CreateDividerTemplate();

    private static ControlTemplate CreateDividerTemplate()
    {
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetResourceReference(Border.BackgroundProperty, "SecondaryBackgroundBrush");
        return new ControlTemplate(typeof(Thumb)) { VisualTree = line };
    }

    private void Attach(BrowserWindowViewModel? window)
    {
        if (_window is not null)
        {
            _window.AllTabsChanged -= OnTabsChanged;
            _window.PropertyChanged -= OnWindowChanged;
        }
        _window = window;
        if (window is not null)
        {
            window.AllTabsChanged += OnTabsChanged;
            window.PropertyChanged += OnWindowChanged;
        }
        Synchronize();
        ShowSplit();
    }

    private void OnTabsChanged(object? sender, EventArgs e) => Synchronize();

    private void Synchronize()
    {
        var tabs = _window?.AllTabs.ToHashSet() ?? [];
        foreach (var (tab, view) in _views.Where(v => !tabs.Contains(v.Key)).ToList())
        {
            tab.PropertyChanged -= OnTabChanged;
            _views.Remove(tab);
            // Lets go of the page so that another window can show it.
            view.Release();
            InternalChildren.Remove(view);
        }
        foreach (var tab in tabs.Where(t => !_views.ContainsKey(t)))
        {
            var view = new TabPageView { DataContext = tab };
            _views[tab] = view;
            InternalChildren.Add(view);
            tab.PropertyChanged += OnTabChanged;
            Update(tab, view);
        }
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.IsShown) && sender is TabViewModel tab && _views.TryGetValue(tab, out var view)) Update(tab, view);
    }

    private static void Update(TabViewModel tab, TabPageView view) =>
        view.Visibility = tab.IsShown ? Visibility.Visible
            : tab.Content == TabContent.Page && tab.View is not null ? Visibility.Hidden : Visibility.Collapsed;
}
