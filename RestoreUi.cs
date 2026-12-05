using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace MoveIt;

// Settings > "Restore a backup" as a dashboard page:
// 1 steps (animated)  ->  2 choose the backup folder  ->  3 check result (tiles)  ->  4 restore with a progress bar  ->  5 done (tick animation + numbers).
// Nothing is replaced until the person presses "Restore now".
public sealed partial class MainWindow
{
    // The chosen folder may be the backup itself (has manifest.json) or the parent "MOVE IT Backup" folder: then the newest backup inside is used.
    static string? FindBackupDir(string dir)
    {
        try
        {
            if (File.Exists(Path.Combine(dir, "manifest.json"))) return dir;
            var sub = Directory.GetDirectories(dir, "MoveIt_Backup_*").OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => File.Exists(Path.Combine(x, "manifest.json")));
            if (sub != null) return sub;
            var inner = Path.Combine(dir, "MOVE IT Backup");
            if (Directory.Exists(inner)) return FindBackupDir(inner);
        }
        catch { }
        return null;
    }

    async void BackupRestore_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        bool closed = false;
        var cts = new CancellationTokenSource();
        TextBlock Title(string t) => new() { Text = t, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        StackPanel Page() => new() { Spacing = 14, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 20) };
        void Show(UIElement c) { stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = c }; }

        void ShowSteps()
        {
            var p = Page();
            p.Children.Add(new Microsoft.UI.Xaml.Controls.Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center });
            p.Children.Add(Title("Bring your files back"));
            var sub = Caption("Restore puts files from an earlier Move It backup back at their original places. It is safe: nothing changes until you press Restore now."); sub.TextAlignment = TextAlignment.Center; p.Children.Add(sub);
            p.Children.Add(StepAnim.Step(1, "\uE8B7", StepAnim.Blue, "bob", "Choose the backup folder", "Pick the MoveIt_Backup_… folder on your drive. You can also pick the MOVE IT Backup folder and the newest backup inside is used."));
            p.Children.Add(StepAnim.Step(2, "\uE9D9", StepAnim.Violet, "pulse", "Move It checks it", "Every file is compared with its saved fingerprint. You see how many files are good, damaged or missing."));
            p.Children.Add(StepAnim.Step(3, "\uE777", StepAnim.Green, "slide", "Restore with one press", "Files are copied back and checked one more time. Damaged copies are skipped, never restored."));
            var pick = new Button { Content = "Choose backup folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(pick, true);
            pick.Click += async (_, _) => await Pick();
            p.Children.Add(pick);
            Show(p);
        }

        async Task Pick()
        {
            var dir = await PickDir(); if (dir == null || closed) return;
            var b = FindBackupDir(dir);
            var m = b == null ? null : BackupService.Load(b);
            if (b == null || m == null || m.Entries.Count == 0) { await Msg("Not a backup folder", "Choose a MoveIt_Backup_… folder that contains manifest.json."); return; }
            // checking animation
            var wait = Page();
            wait.Children.Add(CheckingAnim());
            wait.Children.Add(Title("Checking the backup"));
            wait.Children.Add(new ProgressBar { IsIndeterminate = true });
            var wc = Caption("Reading every saved file and comparing its fingerprint."); wc.TextAlignment = TextAlignment.Center; wait.Children.Add(wc);
            Show(wait);
            var bad = await Task.Run(() => BackupService.Verify(b));
            if (closed) return;
            ShowCheck(b, m, bad);
        }

        void ShowCheck(string b, BackupManifest m, List<string> bad)
        {
            int good = Math.Max(0, m.Entries.Count - bad.Count);
            long size = m.Entries.Sum(x => x.Size);
            int exist = m.Entries.Count(x => File.Exists(x.OriginalPath));
            var p = Page();
            p.Children.Add(StepAnim.Badge(bad.Count == 0, bad.Count == 0 ? null : StepAnim.Amber));
            p.Children.Add(Title(bad.Count == 0 ? "The backup is healthy" : "Some files in the backup are damaged"));
            var cap = Caption($"Made on {m.Created:d MMM yyyy, HH:mm}  •  {Path.GetFileName(b)}"); cap.TextAlignment = TextAlignment.Center; p.Children.Add(cap);
            p.Children.Add(StepAnim.TileRow(StepAnim.Tile(m.Entries.Count.ToString("N0"), "Files in backup", StepAnim.Blue, "\uE8A5"), StepAnim.Tile(Fmt(size), "Total size", StepAnim.Violet, "\uEDA2")));
            p.Children.Add(StepAnim.TileRow(StepAnim.Tile(good.ToString("N0"), "Good and ready", StepAnim.Green, "\uE73E"), StepAnim.Tile(bad.Count.ToString("N0"), "Damaged (will be skipped)", bad.Count == 0 ? StepAnim.Green : StepAnim.Red, "\uE7BA")));
            var rep = Caption($"{exist:N0} of these files still exist on this laptop and will be replaced by the backup version. Later changes to them will be lost.");
            rep.TextAlignment = TextAlignment.Center; p.Children.Add(rep);
            var list = new Expander { Header = "Show the files", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            list.Content = new TextBlock { Text = Some(m.Entries.Select(x => x.OriginalPath)), TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true };
            p.Children.Add(list);
            var go = new Button { Content = good == 0 ? "Nothing can be restored" : $"Restore {good:N0} files now", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = good > 0 }; ToolStyle(go, true);
            go.Click += async (_, _) => await Restore(b, m);
            var other = new Button { Content = "Choose another backup", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(other);
            other.Click += (_, _) => ShowSteps();
            p.Children.Add(go); p.Children.Add(other);
            Show(p);
        }

        async Task Restore(string b, BackupManifest m)
        {
            cts = new CancellationTokenSource();
            var p = Page();
            var anim = StepAnim.Icon("\uE777", StepAnim.Green, "slide"); anim.HorizontalAlignment = HorizontalAlignment.Center; anim.Margin = new Thickness(0, 20, 0, 0); p.Children.Add(anim);
            p.Children.Add(Title("Restoring your files"));
            var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, m.Entries.Count), Value = 0, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(StepAnim.Green) }; p.Children.Add(bar);
            var count = new TextBlock { Text = $"0 of {m.Entries.Count:N0} files", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 16 }; p.Children.Add(count);
            var now = Caption(""); now.TextAlignment = TextAlignment.Center; now.TextTrimming = TextTrimming.CharacterEllipsis; now.TextWrapping = TextWrapping.NoWrap; p.Children.Add(now);
            var stop = new Button { Content = "Stop", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(stop); stop.Click += (_, _) => { cts.Cancel(); stop.IsEnabled = false; }; p.Children.Add(stop);
            Show(p);
            var t0 = DateTime.Now; var q = DispatcherQueue;
            RestoreReport r;
            try
            {
                r = await Task.Run(() => BackupService.Restore(b, cts.Token, (done, name) => q.TryEnqueue(() => { bar.Value = done; count.Text = $"{done:N0} of {m.Entries.Count:N0} files"; now.Text = name; })));
            }
            catch (OperationCanceledException) { if (!closed) { await Msg("Restore stopped", "You stopped the restore. Files that were already copied are fine; the others are unchanged."); ShowSteps(); } return; }
            if (closed) return;
            ShowDone(r, m, (DateTime.Now - t0).TotalSeconds);
        }

        void ShowDone(RestoreReport r, BackupManifest m, double secs)
        {
            bool ok = r.Failed.Count == 0;
            var p = Page();
            p.Children.Add(StepAnim.Badge(ok, ok ? null : StepAnim.Amber));
            p.Children.Add(Title(ok ? "Restore complete" : "Restore finished with problems"));
            p.Children.Add(StepAnim.TileRow(StepAnim.Tile(r.Restored.ToString("N0"), "Restored and checked", StepAnim.Green, "\uE73E"), StepAnim.Tile(r.Failed.Count.ToString("N0"), "Failed or skipped", ok ? StepAnim.Blue : StepAnim.Red, "\uE7BA"), StepAnim.Tile(UiKit.Duration(secs), "Time", StepAnim.Violet, "\uE916")));
            if (!ok) { var f = new Expander { Header = "Show the problems", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Content = new TextBlock { Text = Some(r.Failed), TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true } }; p.Children.Add(f); }
            var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(done, true); done.Click += (_, _) => CloseToolPage();
            p.Children.Add(done);
            Show(p);
        }

        try { await ShowToolPage("Restore a backup", stage, () => ShowSteps(), () => { closed = true; try { cts.Cancel(); } catch { } }); }
        finally { dialogOpen = false; }
    });
}
