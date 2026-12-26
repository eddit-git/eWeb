using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Shows how much Shield stopped on the active page, and its menu for that site.</summary>
public sealed partial class ShieldButton : UserControl, IToolbarPart
{
    private BrowserWindowViewModel? _window;
    private TabViewModel? _tab;

    public ShieldButton()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as BrowserWindowViewModel);
    }

    public void ClosePopup() => Menu.IsOpen = false;

    public void OpenTo(System.Windows.Controls.Primitives.PlacementMode side) => Menu.Placement = side;

    private void Attach(BrowserWindowViewModel? window)
    {
        if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
        _window = window;
        if (window is not null) window.PropertyChanged += OnWindowChanged;
        FollowTab();
    }

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserWindowViewModel.ActiveTab)) FollowTab();
    }

    private void FollowTab()
    {
        if (_tab is not null) _tab.PropertyChanged -= OnTabChanged;
        _tab = _window?.ActiveTab;
        if (_tab is not null) _tab.PropertyChanged += OnTabChanged;
        Menu.IsOpen = false;
        UpdateBadge();
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.BlockedCount)) UpdateBadge();
        if (Menu.IsOpen && e.PropertyName is nameof(TabViewModel.BlockedCount) or nameof(TabViewModel.Address)) _window!.Shield.Refresh();
    }

    private void UpdateBadge()
    {
        var count = _tab?.BlockedCount ?? 0;
        if (count > 0 && Badge.Visibility != Visibility.Visible) Motion.SlideIn(Badge, 0, 6, 180);
        Badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Count.Text = count > 99 ? "99+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        System.Windows.Automation.AutomationProperties.SetHelpText(Opener, $"{count} requests blocked on this page");
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        _window!.Shield.Refresh();
        Menu.IsOpen = true;
        Motion.SlideIn(Panel, 0, -8, 150);
        Panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Menu.IsOpen = false;
        Opener.Focus();
    }

    private void OnLeave(object sender, RoutedEventArgs e) => Menu.IsOpen = false;
}
