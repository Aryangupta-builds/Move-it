using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MoveIt;

/// Responsive helpers for every page (Phase 4): one place that decides "side by side or stacked" and "how tall may this list be",
/// so a page fits a 16:9 window (1366x768 at 125 %, 1920x1080) and still works in a small or a very large window.
static class FitLayout
{
    /// Two columns side by side from [breakWidth] pixels up (leftStar : rightStar), stacked below it.
    ///public static Grid TwoColumns(UIElement left, UIElement right, double breakWidth = 880, double leftStar = 5, double rightStar = 6, double gap = 20)
   public static Grid TwoColumns(FrameworkElement left, FrameworkElement right, double breakWidth = 880, double leftStar = 5, double rightStar = 6, double gap = 20)
    {
        var g = new Grid { ColumnSpacing = gap, RowSpacing = 16 };
        g.Children.Add(left); g.Children.Add(right);
        bool? narrow = null;
        void Arrange(double w)
        {
            bool nw = w < breakWidth;
            if (narrow == nw) return;
            narrow = nw;
            g.ColumnDefinitions.Clear(); g.RowDefinitions.Clear();
            if (nw)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(right, 1); Grid.SetColumn(right, 0);
            }
            else
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftStar, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightStar, GridUnitType.Star) });
                Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(right, 0); Grid.SetColumn(right, 1);
            }
        }
        Arrange(breakWidth + 1);
        g.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        return g;
    }

    /// Keeps a size limit equal to "the height of [host] minus [reserve]" (never below [floor]): a list then scrolls inside its card instead of the whole page growing.
    public static void FollowHeight(FrameworkElement host, double reserve, double floor, Action<double> apply)
    {
        void Do() { if (host.ActualHeight > 0) apply(Math.Max(floor, host.ActualHeight - reserve)); }
        host.SizeChanged += (_, _) => Do();
        host.Loaded += (_, _) => Do();
        Do();
    }

    /// Pages that are only a little taller than the window shrink a little (never below [minScale]) instead of showing a scroll bar.
    /// A page that is really long keeps its normal scrolling, at full size.
    public static void ShrinkPage(Panel page, double minScale = 0.8)
    {
        var sv = page.Children.OfType<ScrollViewer>().FirstOrDefault();
        if (sv == null || sv.Content is not FrameworkElement c || c is FitPanel) return;
        var fp = new FitPanel { MinScale = minScale, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = c.VerticalAlignment };
        sv.Content = null;
        c.VerticalAlignment = VerticalAlignment.Top;
        fp.Children.Add(c);
        sv.Content = fp;
        sv.SizeChanged += (_, _) => fp.ViewportHeight = sv.ActualHeight;
        fp.ViewportHeight = sv.ActualHeight;
    }
}

/// Holds one child. When the child is taller than the viewport but would fit at MinScale or more, it is drawn smaller so that it fits.
sealed class FitPanel : Panel
{
    public double MinScale = 0.8;
    double viewportHeight, scale = 1;

    public double ViewportHeight
    {
        get => viewportHeight;
        set { if (Math.Abs(viewportHeight - value) < 0.5) return; viewportHeight = value; InvalidateMeasure(); }
    }

    protected override Size MeasureOverride(Size avail)
    {
        scale = 1;
        if (Children.Count == 0) return new Size(0, 0);
        var c = Children[0];
        double w = double.IsInfinity(avail.Width) ? 0 : avail.Width;
        c.Measure(new Size(avail.Width, double.PositiveInfinity));
        double h = c.DesiredSize.Height;
        if (w > 0 && viewportHeight > 0 && h > viewportHeight)
        {
            double s = viewportHeight / h;
            if (s >= MinScale)
            {
                c.Measure(new Size(w / s, double.PositiveInfinity));   // wider while drawn smaller: the text wraps like it will look
                double h2 = c.DesiredSize.Height;
                if (h2 * s <= viewportHeight + 0.5) { scale = s; h = h2; }
                else { c.Measure(new Size(avail.Width, double.PositiveInfinity)); h = c.DesiredSize.Height; }
            }
        }
        return new Size(w, h * scale);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Children.Count == 0) return final;
        var c = Children[0];
        c.RenderTransform = scale < 1 ? new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = scale, ScaleY = scale } : null;
        c.Arrange(new Rect(0, 0, final.Width / scale, c.DesiredSize.Height));
        return final;
    }
}
