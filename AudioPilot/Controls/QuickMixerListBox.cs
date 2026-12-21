using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AudioPilot.ViewModels;

namespace AudioPilot.Controls;

internal sealed class QuickMixerListBox : ListBox
{
    // The virtualizing panel recycles rows scrolled out of view. A collection Move
    // instead detaches the container. Reuse at most one during the next layout.
    private ListBoxItem? _moved;

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        if (ItemsSource is QuickMixerRows { MovingRow: { } moving } && ReferenceEquals(item, moving) &&
            element is ListBoxItem { IsSelected: false, IsKeyboardFocusWithin: false, IsMouseCaptureWithin: false } row &&
            VisualTreeHelper.GetParent(row) == null)
            _moved = row;
    }

    protected override DependencyObject GetContainerForItemOverride()
    {
        var row = _moved;
        _moved = null;
        if (row != null && VisualTreeHelper.GetParent(row) == null && row.Parent == null &&
            ItemContainerGenerator.ItemFromContainer(row) == DependencyProperty.UnsetValue)
            return row;
        return base.GetContainerForItemOverride();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        try { return base.MeasureOverride(constraint); }
        finally { _moved = null; }
    }
}
