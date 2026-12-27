using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MoveIt;

// A small wrapping row: children sit side by side and move to the next line when the width is not enough (WinUI 3 has no WrapPanel in the base library).
// Used for the button row of the live "Share with a link" screen so no button is ever clipped (1366 x 768, 125 % / 150 % scaling, long link text).
// Read through for errors, NOT yet compiled (WinUI builds only on Windows): the Windows CI build is the first compile.
public sealed class WrapRow : Panel
{
    public double HSpacing { get; set; } = 10;
    public double VSpacing { get; set; } = 10;

    protected override Size MeasureOverride(Size available)
    {
        double max = available.Width;
        double x = 0, rowH = 0, total = 0, used = 0; bool first = true;
        foreach (var c in Children)
        {
            c.Measure(new Size(max, double.PositiveInfinity));
            var d = c.DesiredSize;
            if (!first && !double.IsInfinity(max) && x + HSpacing + d.Width > max) { total += rowH + VSpacing; x = 0; rowH = 0; first = true; }
            x += (first ? 0 : HSpacing) + d.Width; first = false;
            rowH = Math.Max(rowH, d.Height); used = Math.Max(used, x);
        }
        return new Size(used, total + rowH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, rowH = 0; bool first = true;
        foreach (var c in Children)
        {
            var d = c.DesiredSize;
            if (!first && x + HSpacing + d.Width > finalSize.Width) { y += rowH + VSpacing; x = 0; rowH = 0; first = true; }
            if (!first) x += HSpacing;
            c.Arrange(new Rect(x, y, Math.Min(d.Width, finalSize.Width), d.Height));
            x += d.Width; first = false; rowH = Math.Max(rowH, d.Height);
        }
        return new Size(finalSize.Width, y + rowH);
    }
}
