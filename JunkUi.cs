using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Settings > "Clean junk files": scans a few well-known temporary places and lets the user free the space. Nothing personal is listed.
public sealed partial class MainWindow
{
    void Junk_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.SkipJunk = JunkSkipSwitch.IsOn; JunkRules.Skip = cfg.SkipJunk; SaveSettings();
    }

    async void JunkClean_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var cts = new CancellationTokenSource();
        try
        {
            var groups = JunkCleaner.Groups();
            var boxes = new Dictionary<JunkGroup, CheckBox>();
            var labels = new Dictionary<JunkGroup, TextBlock>();
            bool scanned = false, sure = false, busy = false;
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Looking for junk files..." };
            var clean = new Button { Content = "Clean ticked items", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var panel = new StackPanel { Spacing = 8, MinWidth = 440 };
            panel.Children.Add(new TextBlock { Text = "Only temporary files, caches and crash reports of your own account are listed. Your documents, photos and downloads are never touched. Files that are in use are skipped.", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
            foreach (var g in groups)
            {
                var label = new TextBlock { Text = g.Name + "\nScanning...", TextWrapping = TextWrapping.Wrap };
                var box = new CheckBox { IsChecked = g.Default, IsEnabled = false, Content = label };
                labels[g] = label; boxes[g] = box;
                panel.Children.Add(box);
                panel.Children.Add(new TextBlock { Text = g.Note, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, -6, 0, 4) });
            }
            // automatic clean: the same safe list (groups ticked by default), about once a week, while MOVE IT is running
            var auto = new ToggleSwitch { Header = "Clean automatically", OnContent = "On: about once a week, only the items that are ticked by default", OffContent = "Off: clean only when you press the button", IsOn = cfg.AutoJunkOn, Margin = new Thickness(0, 10, 0, 0) };
            auto.Toggled += (_, _) => { cfg.AutoJunkOn = auto.IsOn; SaveSettings(); RefreshAutoSummary(); };
            panel.Children.Add(status); panel.Children.Add(clean); panel.Children.Add(auto);
            panel.Children.Add(new TextBlock { Text = "Automatic cleaning needs MOVE IT to be running. You can pause everything in Automatic updates.", FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

            long Ticked() => groups.Where(g => boxes[g].IsChecked == true).Sum(g => g.Bytes);
            void Update()
            {
                sure = false; long t = Ticked();
                clean.Content = t > 0 ? $"Clean ticked items ({Fmt(t)})" : "Clean ticked items";
                clean.IsEnabled = scanned && !busy && t > 0;
            }
            foreach (var b in boxes.Values) { b.Checked += (_, _) => Update(); b.Unchecked += (_, _) => Update(); }

            async Task ScanAll()
            {
                busy = true; scanned = false; clean.IsEnabled = false; var q = DispatcherQueue;
                foreach (var g in groups) { labels[g].Text = g.Name + "\nScanning..."; boxes[g].IsEnabled = false; }
                try
                {
                    await Task.Run(() =>
                    {
                        foreach (var g in groups)
                        {
                            JunkCleaner.Scan(g, cts.Token);
                            var gg = g; q.TryEnqueue(() => { labels[gg].Text = gg.Name + "\n" + (gg.Count == 0 ? "Nothing to clean" : $"{gg.Count} file(s), {Fmt(gg.Bytes)}"); boxes[gg].IsEnabled = gg.Count > 0; if (gg.Count == 0) boxes[gg].IsChecked = false; });
                        }
                    });
                    status.Text = groups.Sum(g => g.Bytes) > 0 ? $"You can free up to {Fmt(groups.Sum(g => g.Bytes))}." : "This laptop has no junk files to clean.";
                    scanned = true;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { status.Text = "Scan failed: " + ex.Message; }
                busy = false; Update();
            }

            clean.Click += async (_, _) =>
            {
                if (busy) return;
                if (!sure) { sure = true; clean.Content = $"Press again to delete {Fmt(Ticked())} of junk"; return; }
                var pick = groups.Where(g => boxes[g].IsChecked == true && g.Count > 0).ToList();
                busy = true; clean.IsEnabled = false; status.Text = "Cleaning...";
                int ok = 0, bad = 0; long freed = 0;
                try
                {
                    var r = await Task.Run(() => { int o = 0, b = 0; long f = 0; foreach (var g in pick) { var x = JunkCleaner.Clean(g, cts.Token); o += x.deleted; b += x.failed; f += x.freed; } return (o, b, f); });
                    ok = r.o; bad = r.b; freed = r.f;
                }
                catch (OperationCanceledException) { }
                busy = false;
                await ScanAll();
                status.Text = $"Freed {Fmt(freed)} ({ok} file(s)). " + (bad > 0 ? $"{bad} file(s) are in use and were left. " : "") + status.Text;
            };

            await ShowToolPage("Clean junk files", panel, () => { _ = ScanAll(); }, () => cts.Cancel());
        }
        finally { cts.Cancel(); dialogOpen = false; }
    }
}
