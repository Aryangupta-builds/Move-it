using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// A few files were transferred (not a full data migration): a full-window screen with a green tick and "Transfer completed",
// then Move It goes back to the Home screen by itself (or at once with "Done"). Nothing else is shown here.
public sealed partial class MainWindow
{
    bool transferDoneOpen;

    void ShowTransferDone(string detail)
    {
        if (transferDoneOpen) return;
        transferDoneOpen = true;
        var green = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74));
        var tick = new Grid { Width = 128, Height = 128, HorizontalAlignment = HorizontalAlignment.Center };
        tick.Children.Add(new Ellipse { Fill = green });
        tick.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 68, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        tick.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var scale = new ScaleTransform { ScaleX = 0.4, ScaleY = 0.4 }; tick.RenderTransform = scale;

        var title = new TextBlock { Text = "Transfer completed", FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var sub = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.8, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center };
        var done = new Button { Content = "Done", MinWidth = 180, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        if (Application.Current.Resources.TryGetValue("MiPrimaryButton", out var st) && st is Style ps) done.Style = ps;
        var panel = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        panel.Children.Add(tick); panel.Children.Add(title); panel.Children.Add(sub); panel.Children.Add(done);
        // RootGrid.Background is see-through (alpha 0xC8) so the page below showed through: use the same colour, fully solid
        var solid = RootGrid.Background is SolidColorBrush sb ? Windows.UI.Color.FromArgb(255, sb.Color.R, sb.Color.G, sb.Color.B) : Windows.UI.Color.FromArgb(255, 16, 17, 20);
        var overlay = new Grid { Background = new SolidColorBrush(solid) };
        overlay.Children.Add(panel);
        Grid.SetRow(overlay, 0); Grid.SetRowSpan(overlay, 2); Canvas.SetZIndex(overlay, 1000);
        RootGrid.Children.Add(overlay);

        bool closed = false;
        void Close()
        {
            if (closed) return; closed = true; transferDoneOpen = false;
            try { RootGrid.Children.Remove(overlay); } catch { }
            if (current == ToolPage) CloseToolPage();
            if (current == RxPage) { savedTo = ""; StopAll(); }   // received: end the receive session before Home
            ShowPage(HomePage);
        }
        done.Click += (_, _) => Close();
        // the tick pops in, then Home comes back after a few seconds
        var anim = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var prop in new[] { "ScaleX", "ScaleY" })
        {
            var a = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { To = 1, Duration = TimeSpan.FromMilliseconds(380), EasingFunction = new Microsoft.UI.Xaml.Media.Animation.BackEase { Amplitude = 0.5, EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut } };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, scale); Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, prop); anim.Children.Add(a);
        }
        anim.Begin();
        _ = Task.Delay(3500).ContinueWith(_ => DispatcherQueue.TryEnqueue(Close));
    }
}
