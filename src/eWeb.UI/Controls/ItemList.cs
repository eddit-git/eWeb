using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace eWeb.UI.Controls;

/// <summary>
/// A list of things that are not selected themselves. WPF describes the rows of an ordinary <see cref="ItemsControl"/> to screen readers
/// by their type and often leaves out the buttons inside them. This one simply presents what it shows.
/// </summary>
public class ItemList : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ItemList owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(ItemList);
    }
}
