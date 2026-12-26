using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

public sealed partial class TestBar : UserControl
{
    public TestBar() => InitializeComponent();

    private TestBarViewModel Model => (TestBarViewModel)DataContext;

    private void OnSizeKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Model.UseSizeCommand.Execute(null);
        e.Handled = true;
    }

    private void OnSizeLeft(object sender, RoutedEventArgs e) => Model.UseSizeCommand.Execute(null);

    private void OnBlock(object sender, RoutedEventArgs e)
    {
        BlockPopup.IsOpen = true;
        Patterns.Focus();
    }

    private void OnBlockClosed(object sender, EventArgs e) { if (DataContext is TestBarViewModel model) model.UseBlockedCommand.Execute(null); }

    private void OnBlockDone(object sender, RoutedEventArgs e) => BlockPopup.IsOpen = false;
}