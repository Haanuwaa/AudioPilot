using System.Windows;
using System.Windows.Media;

namespace AudioPilot.Tests.Helpers;

internal static class WpfVisualTree
{
    internal static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        // Keep the next sibling index per level so even a partial walk stays lazy and in visual order.
        var pending = new Stack<(DependencyObject Parent, int Index)>();
        pending.Push((parent, 0));
        while (pending.TryPop(out var cursor))
        {
            if (cursor.Index >= VisualTreeHelper.GetChildrenCount(cursor.Parent)) continue;
            DependencyObject child = VisualTreeHelper.GetChild(cursor.Parent, cursor.Index);
            yield return child;
            pending.Push((cursor.Parent, cursor.Index + 1));
            pending.Push((child, 0));
        }
    }
}
