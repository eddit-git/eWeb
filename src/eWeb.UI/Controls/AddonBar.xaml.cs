using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using eWeb.UI.Pages;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>The buttons of pinned add-ons, and the menu with all of them.</summary>
public sealed partial class AddonBar : UserControl, IToolbarPart
{
    public AddonBar() => InitializeComponent();

    /// <summary>Where the window of an add-on appears.</summary>
    public FrameworkElement Anchor => Opener;

    public void ClosePopup() => Menu.IsOpen = false;

    public void OpenTo(System.Windows.Controls.Primitives.PlacementMode side) => Menu.Placement = side;

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        Menu.IsOpen = true;
        Motion.SlideIn(Panel, 0, -8, 150);
        Panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnAddon(object sender, RoutedEventArgs e)
    {
        Menu.IsOpen = false;
        ((BrowserWindowViewModel)DataContext).Addons.Open((AddonRow)((FrameworkElement)sender).DataContext);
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
