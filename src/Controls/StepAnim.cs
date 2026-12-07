using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace MoveIt;

// Shared building blocks for the "how it works" screens: a numbered step whose icon moves a little
// (pulse, bob or slide), and big result tiles. Plain XAML storyboards, no images.
static class StepAnim
{
    public static readonly Color Blue = Color.FromArgb(255, 59, 130, 246), Green = Color.FromArgb(255, 34, 197, 94),
        Amber = Color.FromArgb(255, 245, 158, 11), Red = Color.FromArgb(255, 239, 68, 68), Violet = Color.FromArgb(255, 139, 92, 246), Cyan = Color.FromArgb(255, 6, 182, 212);

    // kind: "pulse" (soft ring spreading out), "bob" (icon moves up and down), "slide" (icon slides in from the left and repeats)
    public static FrameworkElement Icon(string glyph, Color c, string kind, double delay = 0)
    {
        var sb = new Storyboard();
        var g = new Grid { Width = 64, Height = 64 };
        if (kind == "pulse")
        {
            var sc = new ScaleTransform { CenterX = 32, CenterY = 32 };
            var ring = new Ellipse { Width = 64, Height = 64, Stroke = new SolidColorBrush(c), StrokeThickness = 2, Opacity = 0, RenderTransform = sc };
            g.Children.Add(ring);
            foreach (var p in new[] { "ScaleX", "ScaleY" }) sb.Children.Add(Anim(sc, p, 0.7, 1.35, 2.2, delay));
            sb.Children.Add(Anim(ring, "Opacity", 0.8, 0, 2.2, delay));
        }
        var fi = new FontIcon { Glyph = glyph, FontSize = 24, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        var tile = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(c), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = fi };
        var tr = new TranslateTransform(); fi.RenderTransform = tr;
        if (kind == "bob")
        {
            var kf = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 3 });
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.8)), Value = -4, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.6)), Value = 3, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            Storyboard.SetTarget(kf, tr); Storyboard.SetTargetProperty(kf, "Y"); sb.Children.Add(kf);
        }
        else if (kind == "slide")
        {
            var kf = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = -26 });
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.9)), Value = 0, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.2)), Value = 0 });
            Storyboard.SetTarget(kf, tr); Storyboard.SetTargetProperty(kf, "X"); sb.Children.Add(kf);
            var fade = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 0 });
            fade.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.5)), Value = 1 });
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.2)), Value = 1 });
            Storyboard.SetTarget(fade, fi); Storyboard.SetTargetProperty(fade, "Opacity"); sb.Children.Add(fade);
        }
        g.Children.Add(tile);
        g.Loaded += (_, _) => { try { sb.Begin(); } catch { } };
        g.Unloaded += (_, _) => { try { sb.Stop(); } catch { } };
        return g;
    }

    static DoubleAnimation Anim(DependencyObject t, string prop, double from, double to, double secs, double delay)
    {
        var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromSeconds(secs), BeginTime = TimeSpan.FromSeconds(delay), RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(a, t); Storyboard.SetTargetProperty(a, prop); return a;
    }

    // one numbered step: animated icon on the left, bold title and a short explanation on the right
    public static FrameworkElement Step(int n, string glyph, Color c, string kind, string title, string text)
    {
        var g = new Grid { ColumnSpacing = 16, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Icon(glyph, c, kind, n * 0.35));
        var t = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = $"{n}.  {title}", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        t.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(t, 1); g.Children.Add(t);
        return g;
    }

    // coloured result tile: big number, small label (used for the backup check and other summaries)
    public static FrameworkElement Tile(string value, string label, Color c, string glyph)
    {
        var sp = new StackPanel { Spacing = 4, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(28, c.R, c.G, c.B)), HorizontalAlignment = HorizontalAlignment.Stretch };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, Foreground = new SolidColorBrush(c), HorizontalAlignment = HorizontalAlignment.Left });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    public static Grid TileRow(params FrameworkElement[] tiles)
    {
        var g = new Grid { ColumnSpacing = 10 };
        for (int i = 0; i < tiles.Length; i++) { g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); Grid.SetColumn(tiles[i], i); g.Children.Add(tiles[i]); }
        return g;
    }

    // big round badge that pops in with a small spring: tick (ok) or cross
    public static FrameworkElement Badge(bool ok, Color? colour = null)
    {
        var col = colour ?? (ok ? Green : Red);
        var badge = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
        badge.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(40, col.R, col.G, col.B)) });
        badge.Children.Add(new Border { Width = 66, Height = 66, CornerRadius = new CornerRadius(33), Background = new SolidColorBrush(col), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = ok ? "\uE73E" : "\uE711", FontSize = 30, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
        var st = new ScaleTransform { ScaleX = 0.2, ScaleY = 0.2 }; badge.RenderTransform = st;
        badge.Loaded += (_, _) =>
        {
            try
            {
                var pop = new Storyboard();
                foreach (var prop in new[] { "ScaleX", "ScaleY" }) { var a = new DoubleAnimation { From = 0.2, To = 1, Duration = TimeSpan.FromMilliseconds(520), EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } }; Storyboard.SetTarget(a, st); Storyboard.SetTargetProperty(a, prop); pop.Children.Add(a); }
                pop.Begin();
            }
            catch { st.ScaleX = 1; st.ScaleY = 1; }
        };
        return badge;
    }
}
