using System.Windows;
using System.Windows.Controls;

namespace GVT.App.Controls;

/// <summary>
/// 自适应网格：按可用宽度自动决定列数（每列至少 MinItemWidth），子元素拉伸铺满一行；
/// 同一行的高度取这一行里最高的子元素。窗口变宽时自动变成更多列，不会在右边空出一大块。
/// </summary>
public sealed class AdaptiveGrid : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(AdaptiveGrid),
        new FrameworkPropertyMetadata(190.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(AdaptiveGrid),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveGrid),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    /// <summary>最多几列；0 = 不限。</summary>
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    /// <summary>给定宽度下的列数和每列宽度。</summary>
    internal static (int Columns, double ItemWidth) Layout(double width, double minItem, double spacing, int maxColumns, int count)
    {
        if (double.IsInfinity(width) || width <= 0) return (Math.Max(1, Math.Min(count, maxColumns > 0 ? maxColumns : 3)), minItem);
        int cols = Math.Max(1, (int)Math.Floor((width + spacing) / (minItem + spacing)));
        if (maxColumns > 0) cols = Math.Min(cols, maxColumns);
        double item = (width - spacing * (cols - 1)) / cols;
        return (cols, Math.Max(0, item));
    }

    private int VisibleCount => InternalChildren.Cast<UIElement>().Count(c => c.Visibility != Visibility.Collapsed);

    protected override Size MeasureOverride(Size available)
    {
        var (cols, itemW) = Layout(available.Width, MinItemWidth, Spacing, MaxColumns, VisibleCount);
        double total = 0, rowH = 0;
        int i = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) continue;
            c.Measure(new Size(itemW, double.PositiveInfinity));
            rowH = Math.Max(rowH, c.DesiredSize.Height);
            if (++i % cols == 0) { total += rowH + Spacing; rowH = 0; }
        }
        if (i % cols != 0) total += rowH; else if (i > 0) total -= Spacing;
        double w = double.IsInfinity(available.Width) ? cols * itemW + (cols - 1) * Spacing : available.Width;
        return new Size(w, Math.Max(0, total));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (cols, itemW) = Layout(final.Width, MinItemWidth, Spacing, MaxColumns, VisibleCount);
        var visible = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        double y = 0;
        for (int r = 0; r * cols < visible.Count; r++)
        {
            var row = visible.Skip(r * cols).Take(cols).ToList();
            double h = row.Max(c => c.DesiredSize.Height);
            for (int k = 0; k < row.Count; k++)
                row[k].Arrange(new Rect(k * (itemW + Spacing), y, itemW, h));
            y += h + Spacing;
        }
        return final;
    }
}
