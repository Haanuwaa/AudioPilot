using System.Windows;
using System.Windows.Controls;

namespace AudioPilot.Controls;

/// <summary>Centers each horizontal row independently when translated controls wrap.</summary>
public sealed class CenteredWrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren) child.Measure(availableSize);
        return LayoutRows(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutRows(double width, bool arrange)
    {
        var children = InternalChildren;
        double widest = 0, top = 0;
        for (int start = 0; start < children.Count;)
        {
            double rowWidth = 0, height = 0;
            int end = start;
            while (end < children.Count)
            {
                var size = children[end].DesiredSize;
                if (end > start && rowWidth + size.Width > width) break;
                rowWidth += size.Width;
                height = Math.Max(height, size.Height);
                end++;
            }
            if (arrange)
            {
                double left = Math.Max(0, (width - rowWidth) / 2);
                for (int i = start; i < end; i++)
                {
                    double childWidth = children[i].DesiredSize.Width;
                    children[i].Arrange(new Rect(left, top, childWidth, height));
                    left += childWidth;
                }
            }
            widest = Math.Max(widest, rowWidth);
            top += height;
            start = end;
        }
        return new Size(widest, top);
    }
}
