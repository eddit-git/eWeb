using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>The tabs and group names of a strip, readable for screen readers.</summary>
public sealed class StripItems : ItemsControl
{
    protected override DependencyObject GetContainerForItemOverride() => new StripItem();
    protected override bool IsItemItsOwnContainerOverride(object item) => item is StripItem;
    protected override AutomationPeer OnCreateAutomationPeer() => new StripPeer(this);

    private sealed class StripPeer(StripItems owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;
        protected override string GetClassNameCore() => nameof(TabStrip);
        protected override string GetNameCore() => "Tabs";
    }
}

public sealed class StripItem : ContentPresenter
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ItemPeer(this);

    /// <summary>Opens or folds, like a click.</summary>
    public event EventHandler? Invoked;

    private sealed class ItemPeer(StripItem owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);
        protected override AutomationControlType GetAutomationControlTypeCore() => ((StripItem)Owner).Content is TabViewModel ? AutomationControlType.TabItem : AutomationControlType.Button;
        protected override string GetClassNameCore() => nameof(StripItem);
        protected override string GetItemStatusCore() => ((StripItem)Owner).Content switch
        {
            TabViewModel { IsActive: true } => "Selected",
            TabViewModel { IsAsleep: true } => "Asleep",
            TabViewModel { Content: TabContent.Unloaded } => "Not loaded",
            TabGroupViewModel { IsCollapsed: true } => "Collapsed",
            _ => "",
        };

        // The caller waits until this returns, so the work is done afterwards.
        public void Invoke() => Owner.Dispatcher.BeginInvoke(() => ((StripItem)Owner).Invoked?.Invoke(Owner, EventArgs.Empty));
    }
}
