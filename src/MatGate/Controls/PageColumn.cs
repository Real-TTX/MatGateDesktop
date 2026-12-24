using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MatGate.Controls;

/// <summary>The column of a page: at the left edge, as wide as its MaxWidth (or as there is room) – never as wide as its longest text, so the page keeps its
/// width from tab to tab.</summary>
public class PageColumn : StackPanel
{
    public PageColumn() => HorizontalAlignment = HorizontalAlignment.Left;

    protected override Type StyleKeyOverride => typeof(StackPanel);

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        return double.IsInfinity(availableSize.Width) ? size : size.WithWidth(availableSize.Width);
    }
}
