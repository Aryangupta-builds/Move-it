using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MoveIt;

// Screen for StorageManagerEngine: find big and old files, move chosen ones to the Recycle Bin (never a permanent delete).
public sealed partial class MainWindow
{
    // files that this screen never offers to delete: system places, app data, and drives without a Recycle Bin
    static bool CanRecycle(string path)
    {
        try
        {
            if (StorageManagerEngine.IsProtected(path) || path.StartsWith(@"\\") || path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)) return false;
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    async void StorageManager_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        CancellationTokenSource? scanning = null;
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            StorageManagerEngine.ScanResult? result = null;
            bool sure = false;
            var whereText = new TextBlock { Text = root, TextWrapping = TextWrapping.Wrap };
            var choose = new Button { Content = "Choose another folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(choose);
            var scan = new Button { Content = "Scan", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(scan, true);
            var view = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var t in new[] { "Biggest files", "Old files (not changed for a year)", "Biggest folders" }) view.Items.Add(t);
            view.SelectedIndex = 0;
            var rows = new StackPanel();
            var recycle = new Button { Content = "Move ticked files to the Recycle Bin", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(recycle);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap };

            List<string> Ticked() => rows.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            void Changed() { sure = false; recycle.Content = "Move ticked files to the Recycle Bin"; recycle.IsEnabled = scanning == null && Ticked().Count > 0; }
            void Show()
            {
                rows.Children.Clear();
                if (result != null)
                {
                    if (view.SelectedIndex == 2)
                        foreach (var f in result.Folders) rows.Children.Add(new TextBlock { Text = $"{Fmt(f.Size)}   {f.Path}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) });
                    else
                        foreach (var f in view.SelectedIndex == 0 ? result.Biggest : result.Old)
                        {
                            var box = new CheckBox { Tag = f.Path, IsEnabled = CanRecycle(f.Path),
                                Content = new TextBlock { Text = $"{Fmt(f.Size)}  -  {f.Modified:d}\n{f.Path}", TextWrapping = TextWrapping.Wrap, FontSize = 12 } };
                            box.Checked += (_, _) => Changed(); box.Unchecked += (_, _) => Changed();
                            rows.Children.Add(box);
                        }
                    if (rows.Children.Count == 0) rows.Children.Add(new TextBlock { Text = "Nothing to show here." });
                }
                Changed();
            }
            async Task Scan()
            {
                if (scanning != null) return;
                var cts = new CancellationTokenSource(); scanning = cts;
                scan.IsEnabled = choose.IsEnabled = view.IsEnabled = recycle.IsEnabled = false;
                result = null; rows.Children.Clear(); status.Text = "Scanning...";
                var queue = DispatcherQueue; var folder = root;
                try
                {
                    var r = await Task.Run(() => StorageManagerEngine.Scan(folder, 100, 365, (n, b) => queue.TryEnqueue(() => { if (scanning == cts) status.Text = $"{n} files, {Fmt(b)}..."; }), cts.Token));
                    result = r;
                    status.Text = $"{r.FileCount} files, {Fmt(r.TotalBytes)}" + (r.Skipped > 0 ? $"  ({r.Skipped} places could not be read)" : "") + "\nLists show up to 100 entries. Greyed files are protected here.";
                }
                catch (OperationCanceledException) { status.Text = "Scan stopped."; }
                catch (Exception ex) { status.Text = "Scan failed: " + ex.Message; }
                scanning = null; cts.Dispose();
                scan.IsEnabled = choose.IsEnabled = view.IsEnabled = true;
                Show();
            }

            // LEFT = where to look. RIGHT = the result list and the one action on it.
            var left = new StackPanel { Spacing = 10 };
            left.Children.Add(ToolHead("1  Choose where to look"));
            foreach (var el in new UIElement[] { whereText, choose, scan, view, status }) left.Children.Add(el);
            var right = new StackPanel { Spacing = 10 };
            right.Children.Add(ToolHead("2  Pick what to remove"));
            right.Children.Add(new ScrollViewer { Content = rows, MinHeight = 220, MaxHeight = 380 });
            right.Children.Add(recycle);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(ToolCols(left, right));
            view.SelectionChanged += (_, _) => Show();
            scan.Click += async (_, _) => await Scan();
            choose.Click += async (_, _) =>
            {
                try
                {
                    var picker = Init(new FolderPicker()); picker.FileTypeFilter.Add("*");
                    var got = await picker.PickSingleFolderAsync();
                    if (got != null && !string.IsNullOrEmpty(got.Path)) { root = got.Path; whereText.Text = root; result = null; Show(); status.Text = "Press Scan."; }
                }
                catch (Exception ex) { status.Text = "Could not choose the folder: " + ex.Message; }
            };
            recycle.Click += async (_, _) =>
            {
                var paths = Ticked().Where(CanRecycle).ToList();
                if (paths.Count == 0) return;
                if (!sure) { sure = true; recycle.Content = $"Press again to move {paths.Count} file(s) to the Recycle Bin"; return; }
                var failed = StorageManagerEngine.Delete(paths, false);
                await Scan();
                status.Text = $"Moved: {paths.Count - failed.Count}. Not moved: {failed.Count}.\n" + status.Text;
            };
            await ShowToolPage("Storage manager", panel, null, () => scanning?.Cancel());
        }
        finally { scanning?.Cancel(); dialogOpen = false; }
    }
}
