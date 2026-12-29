using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AudioPilot.Controls;

internal static class LiveStatus
{
    internal static void Announce(TextBlock status)
    {
        if (!status.IsVisible || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        var peer = UIElementAutomationPeer.FromElement(status) ?? UIElementAutomationPeer.CreatePeerForElement(status);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
