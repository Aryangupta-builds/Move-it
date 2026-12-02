using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// Small, calm animations for the Windows and Android logos on the device cards (Receive / Send pages).
// Windows: the four panes pop one after the other. Android: the antennas twitch and the eyes blink. Nothing is animated when Windows animations are off.
public sealed partial class MainWindow
{
    void WinLogo_Loaded(object s, RoutedEventArgs e) { if (s is Canvas c) LogoAnim.Windows(c); }
    void DroidLogo_Loaded(object s, RoutedEventArgs e) { if (s is Canvas c) LogoAnim.Android(c); }
    void BrowserLogo_Loaded(object s, RoutedEventArgs e) { if (s is Canvas c) LogoAnim.Browser(c); }
}

static class LogoAnim
{
    const double Loop = 4.0;   // seconds for one round

    static bool On()
    {
        try { return new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { return true; }
    }

    static DoubleAnimationUsingKeyFrames Keys(DependencyObject target, string prop, params (double t, double v)[] frames)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        foreach (var (t, v) in frames)
            a.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t)), Value = v, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        Storyboard.SetTarget(a, target); Storyboard.SetTargetProperty(a, prop);
        return a;
    }

    static void Run(Canvas c, Storyboard sb)
    {
        c.Tag = sb;                       // keeps the storyboard alive
        c.Unloaded += (_, _) => { try { sb.Stop(); } catch { } };
        sb.Begin();
    }

    public static void Windows(Canvas c)
    {
        if (!On() || c.Tag is Storyboard) return;
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        int i = 0;
        foreach (var r in c.Children.OfType<Rectangle>())
        {
            var st = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
            r.RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5); r.RenderTransform = st;
            double b = 0.3 + i * 0.25;
            sb.Children.Add(Keys(st, "ScaleX", (0, 1), (b, 1), (b + 0.3, 0.84), (b + 0.7, 1), (Loop, 1)));
            sb.Children.Add(Keys(st, "ScaleY", (0, 1), (b, 1), (b + 0.3, 0.84), (b + 0.7, 1), (Loop, 1)));
            sb.Children.Add(Keys(r, "Opacity", (0, 1), (b, 1), (b + 0.3, 0.6), (b + 0.7, 1), (Loop, 1)));
            i++;
        }
        Run(c, sb);
    }

    public static void Android(Canvas c)
    {
        if (!On() || c.Tag is Storyboard) return;
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        int side = 0;
        foreach (var l in c.Children.OfType<Line>())
        {
            // the antennas turn around their lower end, one to each side
            var rt = new RotateTransform { CenterX = l.X1, CenterY = l.Y1, Angle = 0 };
            l.RenderTransform = rt;
            double d = side == 0 ? -14 : 14; side++;
            sb.Children.Add(Keys(rt, "Angle", (0, 0), (0.6, 0), (0.85, d), (1.1, 0), (1.35, d * 0.7), (1.6, 0), (Loop, 0)));
        }
        foreach (var e in c.Children.OfType<Ellipse>())
        {
            // the eyes blink
            var st = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
            e.RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5); e.RenderTransform = st;
            sb.Children.Add(Keys(st, "ScaleY", (0, 1), (2.6, 1), (2.72, 0.1), (2.86, 1), (Loop, 1)));
        }
        Run(c, sb);
    }

    public static void Browser(Canvas c)
    {
        if (!On() || c.Tag is Storyboard) return;
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        // the globe turns: the centre meridian squeezes and opens again, the latitude lines breathe a little
        int n = 0;
        foreach (var el in c.Children.OfType<Ellipse>())
        {
            if (n++ == 0) continue;   // the outer ring stays still
            var st = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
            el.RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 0.5); el.RenderTransform = st;
            sb.Children.Add(Keys(st, "ScaleX", (0, 1), (1.0, 0.12), (2.0, 1), (3.0, 0.12), (Loop, 1)));
        }
        foreach (var ln in c.Children.OfType<Line>())
            sb.Children.Add(Keys(ln, "Opacity", (0, 1), (1.0, 0.55), (2.0, 1), (3.0, 0.55), (Loop, 1)));
        Run(c, sb);
    }
}
