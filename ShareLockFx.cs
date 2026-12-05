using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace MoveIt;

// "Opening a secure link" animation (Share with a link): a file tile slides into an open padlock, the padlock closes, a ring pulses and a hex line scrolls.
// It is a picture of what happens (the link is an HTTPS address, so everything between the two devices is encrypted by TLS). No fake key sizes are shown.
public sealed partial class MainWindow
{
    static void Kf(Storyboard sb, DependencyObject target, string prop, params (double Sec, double Val, bool Ease)[] frames)
    {
        var kf = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        foreach (var f in frames)
        {
            var k = new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(f.Sec)), Value = f.Val };
            if (f.Ease) k.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            kf.KeyFrames.Add(k);
        }
        Storyboard.SetTarget(kf, target); Storyboard.SetTargetProperty(kf, prop); sb.Children.Add(kf);
    }

    static UIElement ShareLockFx()
    {
        var sb = new Storyboard();
        var blue = Windows.UI.Color.FromArgb(255, 47, 123, 255);
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var stage = new Grid { Width = 190, Height = 190, HorizontalAlignment = HorizontalAlignment.Center };

        // ring that pulses when the padlock closes
        var ringScale = new ScaleTransform { CenterX = 45, CenterY = 45 };
        var ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 90, Height = 90, Stroke = new SolidColorBrush(blue), StrokeThickness = 3, RenderTransform = ringScale, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stage.Children.Add(ring);
        Kf(sb, ringScale, "ScaleX", (0, 1, false), (1.1, 1, false), (2.3, 2.0, true), (3.6, 2.0, false));
        Kf(sb, ringScale, "ScaleY", (0, 1, false), (1.1, 1, false), (2.3, 2.0, true), (3.6, 2.0, false));
        Kf(sb, ring, "Opacity", (0, 0, false), (1.1, 0.9, false), (2.3, 0, false), (3.6, 0, false));

        // the file tile on the left drops towards the padlock and fades
        var fileMove = new TranslateTransform();
        var file = new Border { Width = 40, Height = 48, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 211, 238)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = fileMove,
            Child = new FontIcon { Glyph = "", FontSize = 20, Foreground = white } };
        stage.Children.Add(file);
        Kf(sb, fileMove, "Y", (0, -78, false), (0.9, -4, true), (3.0, -4, false), (3.6, -78, false));
        Kf(sb, file, "Opacity", (0, 1, false), (0.9, 1, false), (1.2, 0, false), (3.3, 0, false), (3.6, 1, false));

        // padlock: open icon, then closed icon (cross-fade at the moment the file is inside)
        var lockMove = new TranslateTransform();
        var disc = new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(42), Background = new SolidColorBrush(blue), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = lockMove };
        var inner = new Grid();
        var open = new FontIcon { Glyph = "", FontSize = 38, Foreground = white };
        var shut = new FontIcon { Glyph = "", FontSize = 38, Foreground = white, Opacity = 0 };
        inner.Children.Add(open); inner.Children.Add(shut); disc.Child = inner;
        stage.Children.Add(disc);
        Kf(sb, open, "Opacity", (0, 1, false), (1.1, 1, false), (1.25, 0, false), (3.4, 0, false), (3.6, 1, false));
        Kf(sb, shut, "Opacity", (0, 0, false), (1.1, 0, false), (1.25, 1, false), (3.4, 1, false), (3.6, 0, false));
        Kf(sb, lockMove, "Y", (0, 0, false), (1.1, 0, false), (1.2, 6, true), (1.5, 0, true), (3.6, 0, false));   // small "click" when it closes

        // scrolling hex line under the lock (decoration only)
        var hex = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 11, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Text = "" };
        stage.Children.Add(hex);
        var rnd = new Random();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        timer.Tick += (_, _) => { var b = new byte[8]; rnd.NextBytes(b); hex.Text = BitConverter.ToString(b).Replace("-", " "); };

        stage.Loaded += (_, _) => { try { sb.Begin(); timer.Start(); } catch { } };
        stage.Unloaded += (_, _) => { try { sb.Stop(); timer.Stop(); } catch { } };
        return stage;
    }
}
