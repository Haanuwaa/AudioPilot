using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;

namespace AudioPilot.Tests.Helpers;

internal static class WpfVisualAssertions
{
    internal static void ObsFieldLabels(AudioPilot.Controls.ObsConnectionPanel panel)
    {
        var labels = WpfVisualTree.Descendants(panel.Fields).OfType<Label>().ToArray();
        Assert.Equal(2, labels.Length);
        Assert.Contains(labels, label => label.Target == panel.Port);
        Assert.Contains(labels, label => label.Target == panel.Password);
        var expected = ((SolidColorBrush)panel.FindResource("TextBrush")).Color;
        Assert.All(labels, label =>
        {
            Assert.Equal(expected, ((SolidColorBrush)label.Foreground).Color);
            Assert.True(label.ActualWidth > 0);
        });
    }

    // An unnamed item peer can fall back to the model's ToString even when every child is named.
    internal static void RowNames(ItemsControl list, string expected)
    {
        var rows = UIElementAutomationPeer.CreatePeerForElement(list)!.GetChildren();
        Assert.NotEmpty(rows);
        Assert.All(rows, peer => Assert.Equal(expected, peer.GetName()));
    }

    internal static void SelectedOptionName(ComboBox box, string expected)
    {
        // A closed dropdown can expose a virtual item without a realized ComboBoxItem.
        Assert.False(box.IsDropDownOpen);
        // With no UI Automation client, WPF can return a null selection provider
        // until the window and the path to the combo box have been connected.
        var window = Window.GetWindow(box);
        Assert.NotNull(window);
        Assert.NotNull(AutomationElement.FromHandle(new WindowInteropHelper(window).Handle));
        var peer = UIElementAutomationPeer.CreatePeerForElement(box)!;
        Assert.True(ContainsPeer(UIElementAutomationPeer.CreatePeerForElement(window)!, peer));
        var provider = Assert.IsType<ISelectionProvider>(peer.GetPattern(PatternInterface.Selection), exactMatch: false);
        var selection = Assert.Single(provider.GetSelection());
        Assert.NotNull(selection);
        Assert.Equal(expected, selection.GetPropertyValue(AutomationElementIdentifiers.NameProperty.Id));

        static bool ContainsPeer(AutomationPeer root, AutomationPeer target) =>
            root == target || root.GetChildren()?.Any(child => ContainsPeer(child, target)) == true;
    }

    internal static void NoBindingErrors(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var errors = new List<string>();
        int bindingCount = 0;
        pending.Push(root);
        while (pending.TryPop(out DependencyObject? element))
        {
            LocalValueEnumerator values = element.GetLocalValueEnumerator();
            while (values.MoveNext())
            {
                LocalValueEntry entry = values.Current;
                if (entry.Value is not BindingExpressionBase binding) continue;
                bindingCount++;
                if (binding.Status is BindingStatus.PathError or BindingStatus.UpdateSourceError or BindingStatus.UpdateTargetError)
                    errors.Add($"{element.GetType().Name} '{(element as FrameworkElement)?.Name}'.{entry.Property.Name}: {binding.Status}");
            }
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                pending.Push(VisualTreeHelper.GetChild(element, index));
        }
        Assert.True(bindingCount > 0, "The rendered visual tree must contain bindings to validate.");
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}
