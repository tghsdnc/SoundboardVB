using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace SoundboardVB;

/// <summary>
/// Minimal zero-dependency horizontal WrapPanel for WinUI 3 (replaces WPF's WrapPanel).
/// </summary>
public sealed partial class WrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double maxW = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        double lineW = 0;
        double lineH = 0;
        double totalW = 0;
        double totalH = 0;

        foreach (var child in Children)
        {
            child.Measure(new Size(maxW, double.PositiveInfinity));
            var ds = child.DesiredSize;

            if (lineW > 0 && lineW + ds.Width > maxW)
            {
                totalW = Math.Max(totalW, lineW);
                totalH += lineH;
                lineW = ds.Width;
                lineH = ds.Height;
            }
            else
            {
                lineW += ds.Width;
                lineH = Math.Max(lineH, ds.Height);
            }
        }

        totalW = Math.Max(totalW, lineW);
        totalH += lineH;
        return new Size(totalW, totalH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double maxW = finalSize.Width;
        double x = 0;
        double y = 0;
        double lineH = 0;

        foreach (var child in Children)
        {
            var ds = child.DesiredSize;
            if (x > 0 && x + ds.Width > maxW)
            {
                x = 0;
                y += lineH;
                lineH = 0;
            }

            child.Arrange(new Rect(x, y, ds.Width, ds.Height));
            x += ds.Width;
            lineH = Math.Max(lineH, ds.Height);
        }

        return new Size(finalSize.Width, y + lineH);
    }
}
