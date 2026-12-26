using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace eWeb.UI.Pages;

public sealed partial class ShortcutsPage : UserControl
{
    public ShortcutsPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopListening(); };
    }

    private void OnLeave(object sender, KeyboardFocusChangedEventArgs e) => StopListening();

    private void StopListening() => (DataContext as ShortcutsViewModel)?.StopListening();
}