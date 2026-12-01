using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace MoveIt;

// Small looping animations for the backup screens (plain XAML storyboards, no images).
static class BackupAnim
{
    internal static readonly SolidColorBrush Blue = new(Color.FromArgb(255, 59, 130, 246));
    static readonly SolidColorBrush Faint = new(Color.FromArgb(90, 128, 128, 128));

    static DoubleAnimation Loop(DependencyObject target, string prop, double from, double to, double secs, double delay = 0)
    {
        var a = new DoubleAnimation { From = from, To = to, Duration = new Duration(TimeSpan.FromSeconds(secs)), BeginTime = TimeSpan.FromSeconds(delay), RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(a, target); Storyboard.SetTargetProperty(a, prop);
        return a;
    }

    static Ellipse PulseRing(double size, double delay, Storyboard sb)
    {
        var t = new CompositeTransform { CenterX = size / 2, CenterY = size / 2 };
        var e = new Ellipse { Width = size, Height = size, Stroke = Blue, StrokeThickness = 2, Opacity = 0, RenderTransform = t, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        sb.Children.Add(Loop(t, "ScaleX", 0.35, 1, 2.4, delay));
        sb.Children.Add(Loop(t, "ScaleY", 0.35, 1, 2.4, delay));
        sb.Children.Add(Loop(e, "Opacity", 0.8, 0, 2.4, delay));
        return e;
    }

    // "Connect your drive": rings spread out while a drive slides into a port, again and again
    public static FrameworkElement ConnectPanel()
    {
        var sb = new Storyboard();
        var stage = new Grid { Width = 240, Height = 170, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++) stage.Children.Add(PulseRing(150, i * 0.8, sb));
        stage.Children.Add(new Border { Width = 18, Height = 54, CornerRadius = new CornerRadius(4), Background = Faint, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) });
        var move = new TranslateTransform();
        stage.Children.Add(new Border
        {
            Width = 84, Height = 54, CornerRadius = new CornerRadius(8), Background = Blue, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = move,
            Child = new FontIcon { Glyph = "\uE88E", FontSize = 28, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }
        });
        var kf = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = -70 });
        kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.1)), Value = 28, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        kf.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.4)), Value = 28 });
        Storyboard.SetTarget(kf, move); Storyboard.SetTargetProperty(kf, "X"); sb.Children.Add(kf);
        stage.Loaded += (_, _) => sb.Begin();
        stage.Unloaded += (_, _) => sb.Stop();
        return stage;
    }
}

// Radar-style scan: a sweep turns round while the totals count up. The numbers come from the real scan.
sealed class ScanView : StackPanel
{
    public readonly TextBlock Now = new() { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460, FontSize = 12 };
    public readonly TextBlock Totals = new() { FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Storyboard sb = new();

    public ScanView()
    {
        Spacing = 12; HorizontalAlignment = HorizontalAlignment.Center;
        var radar = new Grid { Width = 170, Height = 170, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var d in new[] { 170.0, 112.0, 54.0 })
            radar.Children.Add(new Ellipse { Width = d, Height = d, Stroke = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128)), StrokeThickness = 1 });
        var rot = new RotateTransform { CenterX = 85, CenterY = 85 };
        var sweep = new Grid { Width = 170, Height = 170, RenderTransform = rot };
        sweep.Children.Add(new Border { Width = 3, Height = 85, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Background = BackupAnim.Blue, CornerRadius = new CornerRadius(2) });
        radar.Children.Add(sweep);
        radar.Children.Add(new FontIcon { Glyph = "\uE721", FontSize = 26 });
        var a = new DoubleAnimation { From = 0, To = 360, Duration = new Duration(TimeSpan.FromSeconds(2)), RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(a, rot); Storyboard.SetTargetProperty(a, "Angle"); sb.Children.Add(a);
        Loaded += (_, _) => sb.Begin();
        Unloaded += (_, _) => sb.Stop();
        Children.Add(radar); Children.Add(Totals); Children.Add(Now);
    }
}
