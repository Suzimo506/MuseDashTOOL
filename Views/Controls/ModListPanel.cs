using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MdModManager.Views.Controls;

public sealed class ModListPanel : Panel
{
    private int _columns = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        // 缩放取整会让测量宽度和最终宽度略有差异。两次布局共用列数，避免按单列计算双列的滚动高度。
        var width = availableSize.Width;
        if (UseLayoutRounding && double.IsFinite(width))
            width = LayoutHelper.RoundLayoutValueUp(width, LayoutHelper.GetLayoutScale(this));
        _columns = double.IsFinite(width) && width >= 840 ? 2 : 1;
        return LayoutRows(width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutRows(double width, bool arrange)
    {
        var cell = new Size(width / _columns, double.PositiveInfinity);
        int column = 0;
        double top = 0, rowHeight = 0, maxWidth = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            if (arrange)
                child.Arrange(new Rect(column * cell.Width, top, cell.Width, child.DesiredSize.Height));
            else
            {
                child.Measure(cell);
                maxWidth = Math.Max(maxWidth, child.DesiredSize.Width);
            }

            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if (++column == _columns)
            {
                top += rowHeight;
                rowHeight = 0;
                column = 0;
            }
        }

        return new Size(Math.Min(width, maxWidth * _columns), top + rowHeight);
    }
}
