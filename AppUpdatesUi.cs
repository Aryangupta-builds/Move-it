using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Win32;

namespace MoveIt;

// "Auto updater for apps": winget's official source only. A scan animation runs while winget looks for outdated apps,
// then every app that has an update is listed with its icon, the old and the new version and an Update button.
// Nothing is installed without a button press; agreements are never auto-accepted.
// Also here: the "Auto updater" switch in Settings for MOVE IT itself (check at start, download + verify, ask once to restart).
public sealed partial class MainWindow
{
    sealed record AppUpd(string Name, string Id, string Version, string Available);
    static bool autoUpdateTried;

    // ---------- Settings: Auto updater switch for MOVE IT itself ----------
    void AutoUpdate_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.AutoUpdate = AutoUpdateSwitch.IsOn; SaveSettings(); if (cfg.AutoUpdate) _ = AutoUpdateOnStart(true); }

    // called once after start (and when the switch is turned on): quiet check, verified download, then ONE question
    async Task AutoUpdateOnStart(bool force = false)
    {
        if (!cfg.AutoUpdate || string.IsNullOrWhiteSpace(cfg.UpdateUrl)) return;
        if (autoUpdateTried && !force) return;
        autoUpdateTried = true;
        try
        {
            var u = await Updater.CheckAsync(cfg.UpdateUrl);
            if (u == null) { UpdateText.Text = $"Auto updater: you have the latest version ({AppInfo.Version})."; return; }
            UpdateText.Text = $"Auto updater: downloading version {u.Version}...";
            var path = await Updater.DownloadVerifiedAsync(u, new Progress<double>(p => UpdateText.Text = $"Auto updater: downloading version {u.Version}... {p:0}%"));
            UpdateText.Text = $"Auto updater: version {u.Version} is downloaded and verified.";
            if (rxReceiving || Sending) return;   // never interrupt a transfer; the next start tries again
            if (!await Confirm("MOVE IT " + u.Version + " is ready", "The new version was downloaded and its checksum matches. Restart MOVE IT to install it now? Your settings and history are kept.", "Install now", "Later")) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            closeConfirmed = true; Close();
        }
        catch (Exception ex) { UpdateText.Text = "Auto updater: " + ex.Message; }
    }

    // ---------- parsing 'winget upgrade' ----------
    static List<AppUpd> ParseWinget(string output)
    {
        var rows = new List<AppUpd>();
        var lines = output.Replace("\r", "").Split('\n');
        int h = Array.FindIndex(lines, l => l.Contains(" Id ") && l.Contains("Version") && l.Contains("Available"));
        if (h < 0) return rows;
        var head = lines[h];
        int idI = head.IndexOf(" Id ") + 1, verI = head.IndexOf("Version"), avI = head.IndexOf("Available"), srcI = head.IndexOf("Source");
        for (int i = h + 2; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim().Length == 0 || l.Length <= avI || Regex.IsMatch(l.Trim(), @"^\d+ upgrades? available", RegexOptions.IgnoreCase)) break;
            string Cut(int a, int b) { int end = (b < 0 || b > l.Length) ? l.Length : b; return a >= end ? "" : l.Substring(a, end - a).Trim(); }
            var u = new AppUpd(Cut(0, idI), Cut(idI, verI), Cut(verI, avI), Cut(avI, srcI));
            if (u.Id.Length > 0 && Regex.IsMatch(u.Id, @"^[A-Za-z0-9][A-Za-z0-9._+\-]*$")) rows.Add(u);
        }
        return rows;
    }

    // icon of an installed app: the DisplayIcon from Windows' list of installed programs (no internet needed)
    static string? IconPathFor(string name)
    {
        string[] keys = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var k in keys)
            {
                try
                {
                    using var root = hive.OpenSubKey(k); if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        using var a = root.OpenSubKey(sub);
                        var dn = a?.GetValue("DisplayName") as string; if (dn == null) continue;
                        if (!dn.Equals(name, StringComparison.OrdinalIgnoreCase) && !dn.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                        var ic = (a!.GetValue("DisplayIcon") as string ?? "").Trim().Trim('"');
                        int comma = ic.LastIndexOf(','); if (comma > 3) ic = ic.Substring(0, comma).Trim('"');
                        if (ic.Length > 0 && File.Exists(ic)) return ic;
                    }
                }
                catch { }
            }
        return null;
    }

    // the app's real icon when Windows knows it, otherwise a coloured tile with its first letter
    UIElement AppIcon(AppUpd a)
    {
        var colors = new[] { "#2563EB", "#7C3AED", "#DB2777", "#EA580C", "#059669", "#0891B2", "#CA8A04" };
        var hex = colors[(a.Name.Length == 0 ? 0 : (int)(a.Name.Select(ch => (int)ch).Sum() % colors.Length))];
        var c = Windows.UI.Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
        var letter = new TextBlock { Text = a.Name.Length > 0 ? a.Name.Substring(0, 1).ToUpperInvariant() : "?", Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var img = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform };
        var tile = new Grid { Width = 44, Height = 44 };
        var back = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(c) };
        tile.Children.Add(back); tile.Children.Add(letter); tile.Children.Add(img);
        async void Load()
        {
            try
            {
                var path = await Task.Run(() => IconPathFor(a.Name)); if (path == null) return;
                var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 64);
                if (th == null || th.Type != Windows.Storage.FileProperties.ThumbnailType.Image) return;
                var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(); await bi.SetSourceAsync(th);
                img.Source = bi; letter.Visibility = Visibility.Collapsed;
                back.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128));   // real logo: neutral tile
            }
            catch { }
        }
        Load();
        return tile;
    }

    // spinning ring + two pulses while winget scans
    static UIElement UpdateScanAnim()
    {
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248));
        var sb = new Storyboard();
        var g = new Grid { Width = 140, Height = 140, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 2; i++)
        {
            var sc = new ScaleTransform { CenterX = 45, CenterY = 45 };
            var ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 90, Height = 90, Stroke = accent, StrokeThickness = 2, RenderTransform = sc, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(ring);
            Anim(sb, sc, "ScaleX", 0.5, 1.5, 1.8, i * 0.9); Anim(sb, sc, "ScaleY", 0.5, 1.5, 1.8, i * 0.9); Anim(sb, ring, "Opacity", 0.9, 0, 1.8, i * 0.9);
        }
        var rot = new RotateTransform { CenterX = 28, CenterY = 28 };
        g.Children.Add(new FontIcon { Glyph = "\uE895", FontSize = 56, Foreground = accent, RenderTransform = rot, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Anim(sb, rot, "Angle", 0, 360, 2.2, 0);
        g.Loaded += (_, _) => sb.Begin(); g.Unloaded += (_, _) => sb.Stop();
        return g;
    }

    static async Task<string> RunWinget(CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo("winget") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var read = p.StandardOutput.ReadToEndAsync();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(120));
        try { await p.WaitForExitAsync(to.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; throw new TimeoutException("winget did not answer. Run 'winget upgrade' once in a terminal, then try again."); }
        return await read;
    }

    async void AppUpdates_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        CancellationTokenSource? work = null;
        DispatcherTimer? lines = null;
        TextBlock Title(string t) => new() { Text = t, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

        void ShowMessage(string head, string text)
        {
            var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += (_, _) => Scan();
            var p = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(Title(head)); p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center }); p.Children.Add(again);
            stage.Content = p;
        }

        async void Scan()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var status = new TextBlock { Text = "Reading the apps installed on this laptop...", HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] };
            var steps = new[] { "Reading the apps installed on this laptop...", "Asking winget's official source for newer versions...", "Comparing version numbers...", "Almost done..." };
            int n = 0; lines?.Stop(); lines = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            lines.Tick += (_, _) => { n = Math.Min(n + 1, steps.Length - 1); status.Text = steps[n]; };
            var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel);
            cancel.Click += (_, _) => { work?.Cancel(); CloseToolPage(); };
            var p = new StackPanel { Spacing = 16, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(UpdateScanAnim()); p.Children.Add(Title("Scanning for outdated apps")); p.Children.Add(new ProgressBar { IsIndeterminate = true }); p.Children.Add(status); p.Children.Add(cancel);
            stage.Content = p; lines.Start();
            string output;
            try { output = await RunWinget(ct, "upgrade", "--source", "winget"); }
            catch (OperationCanceledException) { return; }
            catch (System.ComponentModel.Win32Exception) { lines.Stop(); ShowMessage("winget was not found", "Install 'App Installer' from the Microsoft Store, then scan again."); return; }
            catch (Exception ex) { lines.Stop(); ShowMessage("The scan could not finish", ex.Message); return; }
            lines.Stop();
            if (ct.IsCancellationRequested) return;
            ShowResults(ParseWinget(output), output);
        }

        void ShowResults(List<AppUpd> list, string raw)
        {
            var p = new StackPanel { Spacing = 10, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center };
            if (list.Count == 0)
            {
                bool clean = raw.Trim().Length < 400 || raw.Contains("No installed package found", StringComparison.OrdinalIgnoreCase) || raw.Contains("No applicable", StringComparison.OrdinalIgnoreCase);
                p.Children.Add(new FontIcon { Glyph = "\uE930", FontSize = 56, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 61, 220, 132)), HorizontalAlignment = HorizontalAlignment.Center });
                p.Children.Add(Title(clean ? "All your apps are up to date" : "The update list could not be read"));
                if (!clean) p.Children.Add(new ScrollViewer { MaxHeight = 220, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Text = raw.Trim(), FontFamily = new FontFamily("Consolas"), IsTextSelectionEnabled = true } });
                var rescan = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(rescan); rescan.Click += (_, _) => Scan();
                p.Children.Add(rescan); stage.Content = p; return;
            }
            p.Children.Add(Title($"{list.Count} app update(s) available"));
            p.Children.Add(Caption("Tick the apps you want to update, then press the button. winget installs them from its official source."));
            var rowsUi = new List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)>();
            var selectAll = new CheckBox { Content = "Select all", IsChecked = true };
            var go = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
            var overall = new ProgressBar { Minimum = 0, Maximum = list.Count, Value = 0, Visibility = Visibility.Collapsed };
            var overallText = new TextBlock { Style = (Style)Application.Current.Resources["MiCaption"], HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            bool busy = false, syncing = false;
            void Refresh()
            {
                int n = rowsUi.Count(r => r.cb.IsChecked == true && r.b.IsEnabled);
                go.Content = n == 0 ? "Choose at least one app" : $"Update selected ({n})"; go.IsEnabled = n > 0 && !busy;
            }
            async Task<bool> UpdateOne((CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb) r)
            {
                r.b.IsEnabled = false; r.cb.IsEnabled = false; r.pb.Visibility = Visibility.Visible; r.pb.IsIndeterminate = true;
                r.st.Text = "Updating... follow any prompt that opens";
                bool ok = false;
                try
                {
                    var run = new ProcessStartInfo("winget") { UseShellExecute = false };
                    foreach (var x in new[] { "upgrade", "--id", r.a.Id, "--exact", "--source", "winget" }) run.ArgumentList.Add(x);
                    using var u = Process.Start(run)!; await u.WaitForExitAsync();
                    ok = u.ExitCode == 0;
                    r.st.Text = ok ? "Updated" : $"Not completed (code {u.ExitCode})";
                }
                catch (Exception ex) { r.st.Text = ex.Message; }
                r.pb.IsIndeterminate = false; r.pb.Maximum = 1; r.pb.Value = ok ? 1 : 0;
                r.b.Content = ok ? "Done" : "Try again"; r.b.IsEnabled = !ok; r.cb.IsEnabled = !ok; if (ok) r.cb.IsChecked = false;
                return ok;
            }
            foreach (var a in list)
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 6, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var cb = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(cb);
                var icon = AppIcon(a); Grid.SetColumn((FrameworkElement)icon, 1); row.Children.Add(icon);
                var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var st = new TextBlock { Text = $"{a.Version}  >  {a.Available}", Style = (Style)Application.Current.Resources["MiCaption"], Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
                var pb = new ProgressBar { Visibility = Visibility.Collapsed, Minimum = 0, Maximum = 1 };
                tx.Children.Add(st); tx.Children.Add(pb); Grid.SetColumn(tx, 2); row.Children.Add(tx);
                var b = new Button { Content = "Update", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(b);
                Grid.SetColumn(b, 3); row.Children.Add(b);
                var r = (cb, b, a, st, pb); rowsUi.Add(r);
                cb.Checked += (_, _) => { if (!syncing) Refresh(); }; cb.Unchecked += (_, _) => { if (!syncing) { syncing = true; selectAll.IsChecked = false; syncing = false; Refresh(); } };
                b.Click += async (_, _) => { if (busy) return; busy = true; Refresh(); await UpdateOne(r); busy = false; Refresh(); };
                p.Children.Add(row);
            }
            selectAll.Checked += (_, _) => { if (syncing) return; syncing = true; foreach (var r in rowsUi) if (r.cb.IsEnabled) r.cb.IsChecked = true; syncing = false; Refresh(); };
            selectAll.Unchecked += (_, _) => { if (syncing) return; syncing = true; foreach (var r in rowsUi) if (r.cb.IsEnabled) r.cb.IsChecked = false; syncing = false; Refresh(); };
            go.Click += async (_, _) =>
            {
                if (busy) return;
                var todo = rowsUi.Where(r => r.cb.IsChecked == true && r.b.IsEnabled).ToList();
                if (todo.Count == 0) return;
                if (!await Confirm("Update the selected apps?", $"winget will update {todo.Count} app(s) one after the other from its official source. Some may ask you for permission.", "Update", "Cancel")) return;
                busy = true; Refresh();
                overall.Maximum = todo.Count; overall.Value = 0; overall.Visibility = Visibility.Visible; overallText.Visibility = Visibility.Visible;
                int done = 0, ok = 0;
                foreach (var r in todo) { overallText.Text = $"Updating {r.a.Name}  ({done + 1} of {todo.Count})"; if (await UpdateOne(r)) ok++; done++; overall.Value = done; }
                overallText.Text = $"Finished: {ok} of {todo.Count} app(s) updated.";
                busy = false; Refresh();
            };
            var scanAgain = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(scanAgain); scanAgain.Click += (_, _) => Scan();
            p.Children.Insert(2, selectAll);
            p.Children.Add(overall); p.Children.Add(overallText); p.Children.Add(go); p.Children.Add(scanAgain);
            Refresh();
            stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p };
        }

        try
        {
            await ShowToolPage("Auto updater for apps", stage, Scan, () => { lines?.Stop(); work?.Cancel(); });
        }
        finally { dialogOpen = false; }
    });
}
