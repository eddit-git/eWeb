using System.Windows;
using System.Windows.Controls;
using eWeb.UI.Controls;

namespace eWeb.UI.Pages;

public sealed partial class ThemesPage : UserControl
{
    public ThemesPage() => InitializeComponent();

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = Menus.ForTheme((ThemesViewModel)DataContext, (ThemeCard)button.DataContext);
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}