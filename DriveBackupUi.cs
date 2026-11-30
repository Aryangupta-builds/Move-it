using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MoveIt;

// Screen for DriveBackupEngine: copy chosen folders to an external or second drive.
public sealed partial class MainWindow
{
    async void DriveBackup_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        CancellationTokenSource? running = null;
        try
        {
            var folders = new StackPanel();
            void AddFolder(string path)
            {
                if (folders.Children.OfType<CheckBox>().Any(c => string.Equals(c.Tag as string, path, StringComparison.OrdinalIgnoreCase))) return;
                folders.Children.Add(new CheckBox { Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap }, Tag = path, IsChecked = true });
            }
            foreach (var f in DriveBackupEngine.DefaultFolders()) AddFolder(f);

            var add = new Button { Content = "Add a folder", HorizontalAlignment = HorizontalAlignment.Stretch };
            var drives = new ComboBox { Header = "Back up to this drive", HorizontalAlignment = HorizontalAlignment.Stretch };
            var refresh = new Button { Content = "Refresh drives", HorizontalAlignment = HorizontalAlignment.Stretch };
            var start = new Button { Content = "Start backup", HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var bar = new ProgressBar { Maximum = 1000, Visibility = Visibility.Collapsed };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap };

            void ListDrives()
            {
                drives.Items.Clear();
                var system = Path.GetPathRoot(Environment.SystemDirectory);
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady || (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed)) continue;
                        if (string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)) continue;
                        drives.Items.Add(new ComboBoxItem { Content = $"{d.Name} {d.VolumeLabel}  ({Fmt(d.AvailableFreeSpace)} free, {d.DriveFormat})", Tag = d.Name });
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (drives.Items.Count > 0) drives.SelectedIndex = 0;
                status.Text = drives.Items.Count == 0 ? "Connect an external drive, then press Refresh drives." : "";
            }

            var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
            foreach (var el in new UIElement[] { folders, add, drives, refresh, start, bar, status }) panel.Children.Add(el);
            var dialog = new ContentDialog
            {
                Title = "Back up to a drive", Content = new ScrollViewer { Content = panel }, CloseButtonText = "Close",
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            };
            ListDrives();
            refresh.Click += (_, _) => ListDrives();
            add.Click += async (_, _) =>
            {
                try
                {
                    var picker = Init(new FolderPicker()); picker.FileTypeFilter.Add("*");
                    var folder = await picker.PickSingleFolderAsync();
                    if (folder != null && !string.IsNullOrEmpty(folder.Path)) AddFolder(folder.Path);
                }
                catch (Exception ex) { status.Text = "Could not add the folder: " + ex.Message; }
            };
            start.Click += async (_, _) =>
            {
                if (running != null) return;
                var chosen = folders.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                if (chosen.Count == 0) { status.Text = "Choose at least one folder."; return; }
                if (drives.SelectedItem is not ComboBoxItem item || item.Tag is not string drive) { status.Text = "Choose a drive."; return; }
                if (chosen.Any(f => string.Equals(Path.GetPathRoot(f), drive, StringComparison.OrdinalIgnoreCase)))
                { status.Text = "A chosen folder is on that same drive. Pick another drive or untick the folder."; return; }
                var cts = new CancellationTokenSource(); running = cts;
                add.IsEnabled = refresh.IsEnabled = start.IsEnabled = drives.IsEnabled = folders.IsHitTestVisible = false;
                dialog.CloseButtonText = "Stop backup";
                bar.Value = 0; bar.Visibility = Visibility.Visible; status.Text = "Counting files...";
                var queue = DispatcherQueue;
                try
                {
                    var (bytes, files) = await Task.Run(() => DriveBackupEngine.Measure(chosen, cts.Token));
                    var info = new DriveInfo(drive);
                    bool before = Directory.Exists(Path.Combine(drive, "MOVE IT Backup", DateTime.Now.ToString("yyyy-MM-dd")));
                    if (!before && bytes > info.AvailableFreeSpace) status.Text = $"Not enough space: {Fmt(bytes)} needed, {Fmt(info.AvailableFreeSpace)} free.";
                    else
                    {
                        string warn = info.DriveFormat == "FAT32" ? "\nThis drive is FAT32: files over 4 GB cannot be copied to it." : "";
                        var r = await Task.Run(() => DriveBackupEngine.Run(chosen, drive, true, (done, copied, name) => queue.TryEnqueue(() =>
                        {
                            if (running != cts) return;
                            bar.Value = files > 0 ? Math.Min(1000.0, 1000.0 * done / files) : 0;
                            status.Text = $"{done} of {files} files  -  {Fmt(copied)} copied\n{name}{warn}";
                        }), cts.Token));
                        running = null;
                        status.Text = $"Backup finished.\nCopied: {r.Copied}\nAlready there: {r.Skipped}\nSkipped (in use or no access): {r.InUse}\nFailed: {r.Failed}\nSize check failed: {r.VerifyBad}\nData: {Fmt(r.Bytes)}{warn}"
                            + (r.Problems.Count > 0 ? "\n\n" + string.Join("\n", r.Problems.Take(10)) : "");
                    }
                }
                catch (OperationCanceledException) { status.Text = "Backup stopped. Run it again today to continue: copied files are skipped."; }
                catch (Exception ex) { status.Text = "Backup failed: " + ex.Message; }
                running = null; cts.Dispose();
                bar.Visibility = Visibility.Collapsed;
                add.IsEnabled = refresh.IsEnabled = start.IsEnabled = drives.IsEnabled = folders.IsHitTestVisible = true;
                dialog.CloseButtonText = "Close";
            };
            dialog.Closing += (_, args) => { if (running != null) { running.Cancel(); args.Cancel = true; } };
            await dialog.ShowAsync();
        }
        finally { running?.Cancel(); dialogOpen = false; }
    }
}
