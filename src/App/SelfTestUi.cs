using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace MoveIt;

// Settings > "Run self-check (this PC only)" as a normal page: a checking animation, then one row per test that
// appears one after the other with a green tick or a red cross, and a big result at the top.
public sealed partial class MainWindow
{
    static readonly Color Good = Color.FromArgb(255, 34, 197, 94), Bad = Color.FromArgb(255, 239, 68, 68), Blue2 = Color.FromArgb(255, 56, 189, 248);

    static UIElement CheckingAnim()
    {
        var sb = new Storyboard();
        var g = new Grid { Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            var sc = new ScaleTransform { CenterX = 40, CenterY = 40 };
            var ring = new Ellipse { Width = 80, Height = 80, Stroke = new SolidColorBrush(Blue2), StrokeThickness = 2, RenderTransform = sc, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(ring);
            foreach (var prop in new[] { "ScaleX", "ScaleY" }) { var a = new DoubleAnimation { From = 0.6, To = 1.8, Duration = TimeSpan.FromSeconds(2.4), BeginTime = TimeSpan.FromSeconds(i * 0.8), RepeatBehavior = RepeatBehavior.Forever }; Storyboard.SetTarget(a, sc); Storyboard.SetTargetProperty(a, prop); sb.Children.Add(a); }
            var o = new DoubleAnimation { From = 0.8, To = 0, Duration = TimeSpan.FromSeconds(2.4), BeginTime = TimeSpan.FromSeconds(i * 0.8), RepeatBehavior = RepeatBehavior.Forever }; Storyboard.SetTarget(o, ring); Storyboard.SetTargetProperty(o, "Opacity"); sb.Children.Add(o);
        }
        g.Children.Add(new Border { Width = 76, Height = 76, CornerRadius = new CornerRadius(38), Background = new SolidColorBrush(Blue2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uEA18", FontSize = 36, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });   // shield
        g.Loaded += (_, _) => sb.Begin(); g.Unloaded += (_, _) => sb.Stop();
        return g;
    }

    async void SelfTest_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        bool closed = false;
        try
        {
            async Task Run()
            {
                var wait = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
                wait.Children.Add(CheckingAnim());
                wait.Children.Add(new TextBlock { Text = "Checking Move It on this laptop", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                wait.Children.Add(new ProgressBar { IsIndeterminate = true });
                wait.Children.Add(new TextBlock { Text = "Running automatic checks with temporary files. Your own files are not touched.", Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                stage.Content = wait;
                List<SelfTest.Result> res;
                try { res = await Task.Run(() => SelfTest.RunAll(CancellationToken.None)); }
                catch (Exception ex) { stage.Content = new TextBlock { Text = "The self-check could not run: " + Plain.Why(ex), TextWrapping = TextWrapping.Wrap }; return; }
                if (closed) return;
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Reports");
                try { Directory.CreateDirectory(dir); await File.WriteAllTextAsync(System.IO.Path.Combine(dir, $"self-check-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), SelfTest.Format(res)); } catch { }

                int pass = res.Count(x => x.Ok); bool all = pass == res.Count;
                var col = all ? Good : Bad;
                var p = new StackPanel { Spacing = 10, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Center };
                // big result
                var badge = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
                badge.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(40, col.R, col.G, col.B)) });
                badge.Children.Add(new Border { Width = 66, Height = 66, CornerRadius = new CornerRadius(33), Background = new SolidColorBrush(col), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon { Glyph = all ? "\uE73E" : "\uE711", FontSize = 30, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
                var st = new ScaleTransform { ScaleX = 0.2, ScaleY = 0.2 }; badge.RenderTransform = st;
                var pop = new Storyboard();
                foreach (var prop in new[] { "ScaleX", "ScaleY" }) { var a = new DoubleAnimation { From = 0.2, To = 1, Duration = TimeSpan.FromMilliseconds(520), EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } }; Storyboard.SetTarget(a, st); Storyboard.SetTargetProperty(a, prop); pop.Children.Add(a); }
                p.Children.Add(badge);
                p.Children.Add(new TextBlock { Text = all ? "All checks passed" : "Some checks failed", FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                p.Children.Add(new TextBlock { Text = $"{pass} of {res.Count} checks passed", FontSize = 15, Foreground = new SolidColorBrush(col), HorizontalAlignment = HorizontalAlignment.Center });
                var bar = new ProgressBar { Minimum = 0, Maximum = res.Count, Value = pass, Foreground = new SolidColorBrush(col), Margin = new Thickness(40, 2, 40, 8) };
                p.Children.Add(bar);
                // grouped by area; a group with a problem is listed first and shows what failed
                var rows = new List<FrameworkElement>();
                var groups = res.GroupBy(x => x.Name.Contains('|') ? x.Name[..x.Name.IndexOf('|')] : "General").OrderBy(g => g.All(x => x.Ok) ? 1 : 0).ToList();
                foreach (var g in groups)
                {
                    int gp = g.Count(x => x.Ok);
                    var head = new Grid { Margin = new Thickness(2, 10, 2, 0), Opacity = 0 };
                    head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    head.Children.Add(new TextBlock { Text = g.Key, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var cnt = new TextBlock { Text = gp == g.Count() ? "All passed" : $"{g.Count() - gp} failed", FontSize = 12, Foreground = new SolidColorBrush(gp == g.Count() ? Good : Bad), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(cnt, 1); head.Children.Add(cnt);
                    rows.Add(head); p.Children.Add(head);
                    foreach (var r in g.OrderBy(x => x.Ok ? 1 : 0))
                    {
                        string title = r.Name.Contains('|') ? r.Name[(r.Name.IndexOf('|') + 1)..] : r.Name;
                        var rc = r.Ok ? Good : Bad;
                        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(22, 128, 128, 128)), Opacity = 0 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(rc), VerticalAlignment = VerticalAlignment.Top,
                            Child = new FontIcon { Glyph = r.Ok ? "\uE73E" : "\uE711", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
                        var tx = new StackPanel { Spacing = 1 };
                        tx.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                        if (!r.Ok && r.Detail.Length > 0) tx.Children.Add(new TextBlock { Text = r.Detail, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Bad), FontSize = 12 });
                        Grid.SetColumn(tx, 1); row.Children.Add(tx);
                        rows.Add(row); p.Children.Add(row);
                    }
                }
                p.Children.Add(new TextBlock { Text = "Automatic checks on this PC only. A full report is saved so you can share it if you ask for support.", Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
                var btns = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 6, 0, 0) };
                btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var again = new Button { Content = "Run again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += async (_, _) => await Run();
                var open = new Button { Content = "Open saved report", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(open);
                open.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true }); } catch { } };
                Grid.SetColumn(open, 1); btns.Children.Add(again); btns.Children.Add(open); p.Children.Add(btns);
                stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = p };
                try { pop.Begin(); } catch { badge.RenderTransform = null; }
                // rows appear one after the other
                for (int i = 0; i < rows.Count; i++)
                {
                    if (closed) return;
                    try { Fx.Rise(rows[i], 10, 260, 0); } catch { }
                    rows[i].Opacity = 1;
                    await Task.Delay(rows.Count > 40 ? 35 : 70);
                }
            }
            await ShowToolPage("Self-check", stage, () => { _ = Run(); }, () => closed = true);
        }
        finally { dialogOpen = false; }
    });
}
