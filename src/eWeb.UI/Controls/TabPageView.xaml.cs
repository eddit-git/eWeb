using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>The area below the toolbar for one tab: a web page, an eweb:// page or an error.</summary>
public sealed partial class TabPageView : UserControl
{
    public TabPageView()
    {
        InitializeComponent();
        // Web pages are drawn by another process, which no animation here reaches.
        IsVisibleChanged += (_, _) => { if (IsVisible && DataContext is TabViewModel { Content: not TabContent.Page }) Motion.FadeIn(Page, 140); };
    }

    public void Release()
    {
        BindingOperations.ClearBinding(Page, ContentPresenter.ContentProperty);
        Page.Content = null;
    }

    private void OnOpenPlain(object sender, RoutedEventArgs e) => ((TabViewModel)DataContext).OpenWithoutEncryption();

    private void OnRetry(object sender, RoutedEventArgs e) => ((TabViewModel)DataContext).Reload(ignoreCache: false);
}
