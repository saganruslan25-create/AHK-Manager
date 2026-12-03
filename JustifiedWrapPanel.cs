using System.Windows;
using System.Windows.Controls;

namespace AHKManager;

public sealed class JustifiedWrapPanel : Panel
{
    private const double MinimumCellWidth = 262;
    private const int MaximumColumns = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        var itemCount = InternalChildren.Count;
        if (itemCount == 0)
        {
            return new Size(0, 0);
        }

        var availableWidth = double.IsInfinity(availableSize.Width)
            ? MinimumCellWidth * Math.Min(itemCount, MaximumColumns)
            : Math.Max(0, availableSize.Width);
        var columns = GetColumnCount(availableWidth, itemCount);
        var desiredHeight = 0d;

        for (var rowStart = 0; rowStart < itemCount; rowStart += columns)
        {
            var itemsInRow = Math.Min(columns, itemCount - rowStart);
            var itemWidth = availableWidth / itemsInRow;
            var rowHeight = 0d;

            for (var index = rowStart; index < rowStart + itemsInRow; index++)
            {
                var child = InternalChildren[index];
                child.Measure(new Size(itemWidth, availableSize.Height));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }

            desiredHeight += rowHeight;
        }

        var desiredWidth = double.IsInfinity(availableSize.Width)
            ? availableWidth
            : availableSize.Width;
        return new Size(desiredWidth, desiredHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var itemCount = InternalChildren.Count;
        if (itemCount == 0)
        {
            return finalSize;
        }

        var columns = GetColumnCount(finalSize.Width, itemCount);
        var y = 0d;

        for (var rowStart = 0; rowStart < itemCount; rowStart += columns)
        {
            var itemsInRow = Math.Min(columns, itemCount - rowStart);
            var itemWidth = finalSize.Width / itemsInRow;
            var rowHeight = 0d;

            for (var index = rowStart; index < rowStart + itemsInRow; index++)
            {
                rowHeight = Math.Max(rowHeight, InternalChildren[index].DesiredSize.Height);
            }

            for (var index = rowStart; index < rowStart + itemsInRow; index++)
            {
                InternalChildren[index].Arrange(new Rect(
                    (index - rowStart) * itemWidth,
                    y,
                    itemWidth,
                    rowHeight));
            }

            y += rowHeight;
        }

        return finalSize;
    }

    private static int GetColumnCount(double availableWidth, int itemCount)
    {
        var fittingColumns = double.IsInfinity(availableWidth)
            ? MaximumColumns
            : (int)Math.Floor(availableWidth / MinimumCellWidth);
        return Math.Max(1, Math.Min(itemCount, Math.Min(MaximumColumns, fittingColumns)));
    }
}
