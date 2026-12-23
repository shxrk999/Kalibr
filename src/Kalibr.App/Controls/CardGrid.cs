using System.Windows;
using System.Windows.Controls;

namespace Kalibr.App.Controls;

/// <summary>
/// Сетка карточек в N колонок на всю ширину. Высота каждой строки — по самой высокой карточке этой строки,
/// поэтому нет пустого места под короткими строками.
/// </summary>
public class CardGrid : Panel
{
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(CardGrid), new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(CardGrid), new FrameworkPropertyMetadata(12d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int columns = Math.Max(1, Columns);
        double width = double.IsInfinity(availableSize.Width) ? columns * 300 + (columns - 1) * Spacing : availableSize.Width;
        double columnWidth = Math.Max(0, (width - (columns - 1) * Spacing) / columns);
        double total = 0;
        double rowHeight = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if (i % columns == columns - 1 || i == InternalChildren.Count - 1)
            {
                total += rowHeight + (i < InternalChildren.Count - 1 ? Spacing : 0);
                rowHeight = 0;
            }
        }

        return new Size(width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int columns = Math.Max(1, Columns);
        double columnWidth = Math.Max(0, (finalSize.Width - (columns - 1) * Spacing) / columns);
        double y = 0;
        for (int start = 0; start < InternalChildren.Count; start += columns)
        {
            int end = Math.Min(start + columns, InternalChildren.Count);
            double rowHeight = 0;
            for (int i = start; i < end; i++)
            {
                rowHeight = Math.Max(rowHeight, InternalChildren[i].DesiredSize.Height);
            }

            for (int i = start; i < end; i++)
            {
                double x = (i - start) * (columnWidth + Spacing);
                InternalChildren[i].Arrange(new Rect(x, y, columnWidth, rowHeight));
            }

            y += rowHeight + Spacing;
        }

        return finalSize;
    }
}
