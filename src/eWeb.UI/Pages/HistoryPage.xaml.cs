using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace eWeb.UI.Pages;

public sealed partial class HistoryPage : UserControl
{
    public HistoryPage() => InitializeComponent();

    private void OnRowDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        ((HistoryViewModel)DataContext).OpenInNewTab(new Uri(((VisitRow)((FrameworkElement)sender).DataContext).Address));
    }
}