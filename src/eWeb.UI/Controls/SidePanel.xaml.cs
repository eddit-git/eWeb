using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Bookmarks, history, downloads and the reading list beside the page.</summary>
public sealed partial class SidePanel : UserControl
{
    public SidePanel() => InitializeComponent();

    private SidePanelViewModel Model => (SidePanelViewModel)DataContext;

    private void OnItemUp(object sender, MouseButtonEventArgs e)
    {
        var entry = (SideEntry)((FrameworkElement)sender).DataContext;
        switch (e.ChangedButton)
        {
            case MouseButton.Left: Model.Open(entry, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); break;
            case MouseButton.Middle: Model.Open(entry, inNewTab: true); break;
            case MouseButton.Right when entry.Bookmark is { } bookmark: Menus.ForBookmark(Model.Window, bookmark).IsOpen = true; break;
            case MouseButton.Right when entry.Address is { } address:
                var menu = Menus.ForAddress(Model.Window, address);
                if (Model.HasPanels) Menus.Add(menu, "Remove from the side panel", "\uE74D", () => Model.RemovePanel(address));
                menu.IsOpen = true;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || List.SelectedItem is not SideEntry entry) return;
        e.Handled = true;
        Model.Open(entry, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }
}
