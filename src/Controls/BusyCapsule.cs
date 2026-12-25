using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// A capsule button (MiButton) with a thin light that runs around its border while something is being prepared
// (for example a link and its QR code). Start() begins the run, Stop() ends it. While it runs the button ignores clicks
// but keeps its normal look (it is not greyed out).
public sealed class BusyCapsule : Grid
{
    public Button Btn { get; }
    public bool Busy { get; private set; }
    readonly Rectangle ring;
    readonly RotateTransform rot = new() { CenterX = 0.5, CenterY = 0.5 };
    Storyboard? sb;

    public BusyCapsule(Button btn)
    {
        Btn = btn; Children.Add(btn);
        var light = Windows.UI.Color.FromArgb(255, 96, 205, 255);
        var clear = Windows.UI.Color.FromArgb(0, 96, 205, 255);
        var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.5), EndPoint = new Windows.Foundation.Point(1, 0.5), RelativeTransform = rot };
        g.GradientStops.Add(new GradientStop { Offset = 0.00, Color = clear });
        g.GradientStops.Add(new GradientStop { Offset = 0.40, Color = clear });
        g.GradientStops.Add(new GradientStop { Offset = 0.50, Color = light });
        g.GradientStops.Add(new GradientStop { Offset = 0.60, Color = clear });
        g.GradientStops.Add(new GradientStop { Offset = 1.00, Color = clear });
        ring = new Rectangle { Stroke = g, StrokeThickness = 2.5, IsHitTestVisible = false, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        Children.Add(ring);
        SizeChanged += (_, e) => ring.RadiusX = ring.RadiusY = e.NewSize.Height / 2;   // capsule: the corners are half the height
    }

    public void Start()
    {
        if (Busy) return;
        Busy = true; Btn.IsHitTestVisible = false; ring.Opacity = 1;
        var a = new DoubleAnimation { From = 0, To = 360, Duration = TimeSpan.FromMilliseconds(1300), RepeatBehavior = RepeatBehavior.Forever, EnableDependentAnimation = true };
        Storyboard.SetTarget(a, rot); Storyboard.SetTargetProperty(a, "Angle");
        sb = new Storyboard(); sb.Children.Add(a); sb.Begin();
    }

    public void Stop()
    {
        if (!Busy) return;
        Busy = false; Btn.IsHitTestVisible = true; ring.Opacity = 0;
        try { sb?.Stop(); } catch { }
        sb = null;
    }
}
