using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AudioPilot.Controls;

// The checkboxes expose their own positions, including after a move. A separate
// automation item for each row would announce that position twice on entry.
internal sealed class DeviceCycleRows : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new DeviceGroupPeer(this);

    // WPF caches the visual child order separately from the collection.
    internal void RefreshOrder()
    {
        if (UIElementAutomationPeer.FromElement(this) is DeviceGroupPeer peer) peer.RefreshOrder();
    }

    private sealed class DeviceGroupPeer(DeviceCycleRows owner) : FrameworkElementAutomationPeer(owner)
    {
        internal void RefreshOrder() => ResetChildrenCache();

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }
}
