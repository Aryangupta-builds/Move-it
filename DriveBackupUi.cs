using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// "Back up to an external drive" as a normal tool page with steps:
// 1 connect a drive (animated, waits until one appears)  2 choose folders  3 scan (animated, real numbers)  4 summary with the total size  5 copy.
public sealed partial class MainWindow
{
    // ready drives that are not the system drive
    List<(string root, string label)> ReadyDrives()
    {
        var l = new List<(string root, string label)>();
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed)) continue;
                if (string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)) continue;
                l.Add((d.Name, $"{d.Name} {d.VolumeLabel}  ({Fmt(d.AvailableFreeSpace)} free, {d.DriveFormat})"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return l;
    }

    static TextBlock Caption(string t) => new() { Text = t, Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap };

    // animated "connect your drive" page; returns the drive root as soon as one is plugged in, or null if the page is closed.
    // Used by "Back up files" so no folder window opens before a backup device is connected.
    async Task<string?> ConnectDeviceAsync(string pageTitle)
    {
        var now = ReadyDrives(); if (now.Count > 0) return now[0].root;
        var tcs = new TaskCompletionSource<string?>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) => { var d = ReadyDrives(); if (d.Count > 0) { timer.Stop(); tcs.TrySetResult(d[0].root); CloseToolPage(); } };
        var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(BackupAnim.ConnectPanel());
        panel.Children.Add(new TextBlock { Text = "Connect your backup drive", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        var hint = Caption("Plug in a USB drive or an external disk. MOVE IT notices it on its own."); hint.TextAlignment = TextAlignment.Center; hint.MaxWidth = 380;
        panel.Children.Add(hint);
        var page = ShowToolPage(pageTitle, panel, () => timer.Start(), () => { timer.Stop(); tcs.TrySetResult(null); });
        var r = await tcs.Task; await page; return r;
    }

    async void DriveBackup_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var queue = DispatcherQueue;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        CancellationTokenSource? work = null;
        string? drive = null; string? customDest = null; bool skipScan = false;
        string Target() => customDest ?? drive!;   // the drive, or another place the user picked
        async void ChoosePlace(Action then) { var f = await PickDir(); if (f != null) { customDest = f; then(); } }
        var folderOn = DriveBackupEngine.DefaultFolders().ToDictionary(f => f, _ => true, StringComparer.OrdinalIgnoreCase);
        List<string> Chosen() => folderOn.Where(k => k.Value).Select(k => k.Key).ToList();
        string Nice(string f) { var n = Path.GetFileName(f.TrimEnd('\\', '/')); return n.Length > 0 ? n : f; }
        TextBlock Title(string t) => new() { Text = t, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

        UIElement Step(string n, string head, string text)
        {
            var g = new Grid { ColumnSpacing = 14 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = n, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Top });
            var t = new StackPanel { Spacing = 2 }; t.Children.Add(new TextBlock { Text = head, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); t.Children.Add(Caption(text));
            Grid.SetColumn(t, 1); g.Children.Add(t); return g;
        }

        // first page: what MOVE IT will do, in plain words, with the logo. The scan is optional.
        void ShowWelcome()
        {
            timer.Stop();
            var p = new StackPanel { Spacing = 18, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center });
            p.Children.Add(Title("How your backup works"));
            p.Children.Add(StepAnim.Step(1, "\uE88E", StepAnim.Blue, "slide", "Connect a drive", "Plug in a USB drive or an external disk. MOVE IT notices it by itself."));
            p.Children.Add(StepAnim.Step(2, "\uE721", StepAnim.Violet, "pulse", "Scan first (optional)", "MOVE IT counts your files and tells you how many GB you have and how much space is left on the drive. Nothing is copied during the scan."));
            p.Children.Add(StepAnim.Step(3, "\uE78C", StepAnim.Green, "bob", "Start the backup", "Files are copied and checked one by one. If you prefer, you can save to another place instead of the drive."));
            var scanFirst = new Button { Content = "Scan my folders first", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(scanFirst, true);
            var direct = new Button { Content = "Skip the scan and back up now", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(direct);
            void Next() { if (ReadyDrives().Count > 0) ShowIntro(); else ShowConnect(); }
            scanFirst.Click += (_, _) => { skipScan = false; Next(); };
            direct.Click += (_, _) => { skipScan = true; Next(); };
            p.Children.Add(scanFirst); p.Children.Add(direct);
            stage.Content = p;
        }

        void ShowConnect()
        {
            var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(BackupAnim.ConnectPanel());
            panel.Children.Add(Title("Connect your backup drive"));
            var hint = Caption("Plug in a USB drive or an external disk. MOVE IT notices it on its own."); hint.TextAlignment = TextAlignment.Center; hint.MaxWidth = 380;
            panel.Children.Add(hint);
            stage.Content = panel; timer.Start();
        }

        void ShowIntro()
        {
            timer.Stop();
            var list = ReadyDrives();
            if (list.Count == 0) { ShowConnect(); return; }
            var box = new ComboBox { Header = "Back up to this drive", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var (root, label) in list) box.Items.Add(new ComboBoxItem { Content = label, Tag = root });
            box.SelectedIndex = Math.Max(0, list.FindIndex(x => string.Equals(x.root, drive, StringComparison.OrdinalIgnoreCase)));
            drive = list[box.SelectedIndex].root;
            box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem it && it.Tag is string r) drive = r; };
            var fl = new StackPanel { Spacing = 2 };
            foreach (var f in folderOn.Keys.ToList())
            {
                var path = f;
                var cb = new CheckBox { Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap }, IsChecked = folderOn[path] };
                cb.Checked += (_, _) => folderOn[path] = true; cb.Unchecked += (_, _) => folderOn[path] = false;
                fl.Children.Add(cb);
            }
            var add = new Button { Content = "Add a folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(add);
            var go = new Button { Content = skipScan ? "Start backup" : "Scan my folders", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
            var place = new Button { Content = "Save somewhere else", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(place);
            place.Click += (_, _) => ChoosePlace(ShowIntro);
            var msg = new TextBlock { TextWrapping = TextWrapping.Wrap };
            add.Click += async (_, _) => { var f = await PickDir(); if (f != null) { folderOn[f] = true; ShowIntro(); } };
            go.Click += (_, _) => { if (Chosen().Count == 0) { msg.Text = "Choose at least one folder."; return; } if (skipScan) ShowBackup(0, null); else ShowScan(); };
            var p = new StackPanel { Spacing = 10, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(ToolHead("Drive found"));
            p.Children.Add(box);
            p.Children.Add(ToolHead("Folders to back up"));
            p.Children.Add(fl); p.Children.Add(add);
            p.Children.Add(Caption(skipScan ? "The scan is skipped: the backup starts straight away and shows its progress as it copies." : "First, MOVE IT scans these folders to find out how big the backup will be. Nothing is copied during the scan."));
            p.Children.Add(Caption("Saving to: " + Target()));
            p.Children.Add(go); p.Children.Add(place);
            if (skipScan) { var sc = new Button { Content = "Scan first instead", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(sc); sc.Click += (_, _) => { skipScan = false; ShowIntro(); }; p.Children.Add(sc); }
            p.Children.Add(msg);
            stage.Content = p;
        }

        async void ShowScan()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var chosen = Chosen();
            var sv = new ScanView(); sv.Totals.Text = Fmt(0); sv.Now.Text = "Starting...";
            var rows = new StackPanel { Spacing = 4, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
            var sizeTexts = new Dictionary<string, TextBlock>();
            foreach (var f in chosen)
            {
                var t = new TextBlock { Text = "waiting", Style = (Style)Application.Current.Resources["MiCaption"], HorizontalAlignment = HorizontalAlignment.Right };
                sizeTexts[f] = t;
                var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var n = new TextBlock { Text = Nice(f), TextTrimming = TextTrimming.CharacterEllipsis }; Grid.SetColumn(t, 1);
                g.Children.Add(n); g.Children.Add(t); rows.Children.Add(g);
            }
            var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel);
            cancel.Click += (_, _) => { work?.Cancel(); ShowIntro(); };
            var p = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(Title("Scanning your folders")); p.Children.Add(sv); p.Children.Add(rows); p.Children.Add(cancel);
            stage.Content = p;
            long total = 0; int files = 0; var per = new List<(string name, long bytes, int files)>();
            try
            {
                foreach (var f in chosen)
                {
                    long b0 = total; int n0 = files; var folder = f;
                    var (b, n) = await Task.Run(() => DriveBackupEngine.MeasureLive(folder, ct, (bytes, count, dir) => queue.TryEnqueue(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        sv.Totals.Text = Fmt(b0 + bytes); sv.Now.Text = $"{n0 + count:N0} files  -  {dir}"; sizeTexts[folder].Text = Fmt(bytes);
                    })), ct);
                    total += b; files += n; per.Add((f, b, n)); sizeTexts[f].Text = Fmt(b) + "  done";
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { stage.Content = new TextBlock { Text = "The scan failed: " + ex.Message, TextWrapping = TextWrapping.Wrap }; return; }
            if (ct.IsCancellationRequested) return;
            ShowSummary(total, files, per);
        }

        void ShowSummary(long total, int files, List<(string name, long bytes, int files)> per)
        {
            long free = 0; string? warn = null; bool fits = true;
            try
            {
                var info = new DriveInfo(Target()); free = info.AvailableFreeSpace;
                bool today = Directory.Exists(Path.Combine(Target(), "MOVE IT Backup", DateTime.Now.ToString("yyyy-MM-dd")));
                fits = today || total <= free;
                if (info.DriveFormat == "FAT32") warn = "This drive is FAT32: files over 4 GB cannot be copied to it.";
            }
            catch (Exception) { fits = false; warn = "The drive is not available any more. Reconnect it and scan again."; }
            var p = new StackPanel { Spacing = 10, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(new TextBlock { Text = Fmt(total), FontSize = 40, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            p.Children.Add(new TextBlock { Text = $"{files:N0} files in {per.Count} folder(s) will be backed up", HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            p.Children.Add(new TextBlock { Text = fits ? $"{Target()}  has {Fmt(free)} free. After the backup {Fmt(Math.Max(0, free - total))} will be left." : $"Not enough space: {Fmt(total)} needed, {Fmt(free)} free on {Target()}.", HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            if (warn != null) p.Children.Add(new TextBlock { Text = warn, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
            foreach (var x in per) p.Children.Add(Caption($"{Nice(x.name)}:  {Fmt(x.bytes)}  ({x.files:N0} files)"));
            var start = new Button { Content = "Start backup", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = fits && total > 0 }; ToolStyle(start, true);
            var again = new Button { Content = "Choose folders again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again);
            var elsewhere = new Button { Content = "Save somewhere else", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(elsewhere);
            start.Click += (_, _) => ShowBackup(files, warn);
            again.Click += (_, _) => ShowIntro();
            elsewhere.Click += (_, _) => ChoosePlace(() => ShowSummary(total, files, per));
            p.Children.Add(start); p.Children.Add(elsewhere); p.Children.Add(again);
            stage.Content = p;
        }

        async void ShowBackup(int files, string? warn)
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var chosen = Chosen();
            var bar = new ProgressBar { Maximum = 1000, IsIndeterminate = files <= 0 };
            var status = new TextBlock { Text = "Starting...", TextWrapping = TextWrapping.Wrap };
            var stop = new Button { Content = "Stop backup", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(stop);
            stop.Click += (_, _) => work?.Cancel();
            var p = new StackPanel { Spacing = 14, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(Title("Backing up")); p.Children.Add(bar); p.Children.Add(status); p.Children.Add(stop);
            stage.Content = p;
            var w = warn == null ? "" : "\n" + warn;
            try
            {
                var r = await Task.Run(() => DriveBackupEngine.Run(chosen, Target(), true, (done, copied, name) => queue.TryEnqueue(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    if (files > 0) bar.Value = Math.Min(1000.0, 1000.0 * done / files);
                    status.Text = $"{done:N0}" + (files > 0 ? $" of {files:N0}" : "") + $" files  -  {Fmt(copied)} copied\n{name}{w}";
                }), ct));
                bar.IsIndeterminate = false; bar.Value = 1000;
                p.Children.Insert(0, StepAnim.Badge(r.Failed == 0 && r.VerifyBad == 0, (r.Failed == 0 && r.VerifyBad == 0) ? null : StepAnim.Amber));
                status.Text = $"Backup finished.\nCopied: {r.Copied}\nAlready there: {r.Skipped}\nSkipped (in use or no access): {r.InUse}\nFailed: {r.Failed}\nSize check failed: {r.VerifyBad}\nData: {Fmt(r.Bytes)}{w}"
                    + (r.Problems.Count > 0 ? "\n\n" + string.Join("\n", r.Problems.Take(10)) : "");
            }
            catch (OperationCanceledException) { status.Text = "Backup stopped. Run it again today to continue: copied files are skipped."; }
            catch (Exception ex) { status.Text = "Backup failed: " + ex.Message; }
            var done2 = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(done2, true);
            done2.Click += (_, _) => CloseToolPage();
            p.Children.Remove(stop); p.Children.Add(done2);
        }

        timer.Tick += (_, _) => { if (ReadyDrives().Count > 0) { timer.Stop(); ShowIntro(); } };
        try
        {
            ShowWelcome();
            await ShowToolPage("Back up to an external drive", stage, null, () => { timer.Stop(); work?.Cancel(); });
        }
        finally { dialogOpen = false; }
    });
}
