using System.Windows;
using System.Windows.Controls;

namespace eWeb.UI.Controls;

/// <summary>Questions about the page in front, one below the other. No answer has the focus, so typing cannot grant anything.</summary>
public sealed partial class PromptList : ItemList
{
    public PromptList() => InitializeComponent();

    private void OnShown(object sender, RoutedEventArgs e) => Motion.SlideIn((UIElement)sender, 0, -8);
}