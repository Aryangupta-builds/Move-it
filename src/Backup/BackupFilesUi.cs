using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Storage.Pickers;

namespace MoveIt;

// "Back up files": after the drive is connected, a page where the user chooses what to back up:
// pick files or a folder (as often as needed) or drag and drop them; every file shows a small preview with a remove button.
public sealed partial class MainWindow
{
    // a few file icons fly into the drive, again and again
    static UIElement FilesToDriveAnim()
    {
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248));
        var sb = new Storyboard();
        var g = new Grid { Width = 300, Height = 90, HorizontalAlignment = HorizontalAlignment.Center };
        g.Children.Add(new FontIcon { Glyph = "\uE78C", FontSize = 60, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = accent });
        for (int i = 0; i < 3; i++)
        {
            var tr = new TranslateTransform();
            var f = new FontIcon { Glyph = "\uE8A5", FontSize = 28, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, (i - 1) * 22, 0, 0), RenderTransform = tr, Opacity = 0 };
            g.Children.Add(f);
            Anim(sb, tr, "X", 0, 190, 1.8, i * 0.6);
            Anim(sb, f, "Opacity", 1, 0, 1.8, i * 0.6);
        }
        g.Loaded += (_, _) => sb.Begin(); g.Unloaded += (_, _) => sb.Stop();
        return g;
    }

    UIElement ChosenFileRow(string path, string sub, Action remove)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var thumb = new Image { Width = 44, Height = 44, Stretch = Stretch.UniformToFill };
        row.Children.Add(new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(8), Child = thumb, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128)) });
        async void Load()
        {
            try
            {
                var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 96);
                if (th == null) return;
                var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(); await bi.SetSourceAsync(th); thumb.Source = bi;
            }
            catch { }
        }
        Load();
        long len = 0; try { len = new FileInfo(path).Length; } catch { }
        var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis });
        tx.Children.Add(new TextBlock { Text = (sub.Length > 0 ? sub + "  -  " : "") + Fmt(len), Style = (Style)Application.Current.Resources["MiCaption"], Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(tx, 1); row.Children.Add(tx);
        var rm = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(rm, "Remove from the list");
        rm.Click += (_, _) => remove();
        Grid.SetColumn(rm, 2); row.Children.Add(rm);
        return row;
    }

    // returns the chosen file paths, or null when the page is closed
    async Task<List<string>?> ChooseBackupFilesAsync(string drive)
    {
        var files = new List<string>(); var subs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tcs = new TaskCompletionSource<List<string>?>();
        const int Max = 20000;
        var summary = new TextBlock { Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        var status = new TextBlock { Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        var list = new StackPanel { Spacing = 2 };
        var scroll = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list };
        var pick = new Button { Content = "Choose files", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(pick);
        var folder = new Button { Content = "Choose a folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(folder);
        var clear = new Button { Content = "Clear all", HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed }; ToolStyle(clear);
        var go = new Button { Content = "Back up", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(go, true);

        void Add(string path, string sub) { if (files.Count < Max && !subs.ContainsKey(path)) { files.Add(path); subs[path] = sub; } }
        void Refresh()
        {
            list.Children.Clear();
            long size = 0; foreach (var f in files) { try { size += new FileInfo(f).Length; } catch { } }
            summary.Text = files.Count == 0 ? "No files chosen yet." : $"{files.Count:N0} file(s) selected, {Fmt(size)}";
            foreach (var f in files.Take(40)) { var p = f; list.Children.Add(ChosenFileRow(p, subs[p], () => { files.Remove(p); subs.Remove(p); Refresh(); })); }
            if (files.Count > 40) list.Children.Add(new TextBlock { Text = $"and {files.Count - 40:N0} more file(s)", Style = (Style)Application.Current.Resources["MiCaption"] });
            clear.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            go.IsEnabled = files.Count > 0; go.Content = files.Count > 0 ? $"Back up {files.Count:N0} file(s)" : "Back up";
        }
        void AddFolder(string root)
        {
            var name = Path.GetFileName(root.TrimEnd('\\', '/')); if (name.Length == 0) name = "Drive";
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opt)) { if (files.Count >= Max) break; Add(f.FullName, name); }
        }
        pick.Click += async (_, _) =>
        {
            try { var pk = Init(new FileOpenPicker()); pk.FileTypeFilter.Add("*"); var got = await pk.PickMultipleFilesAsync(); if (got == null) return; foreach (var f in got) if (!string.IsNullOrEmpty(f.Path)) Add(f.Path, ""); Refresh(); }
            catch (Exception ex) { status.Text = "Could not read the files: " + Plain.Why(ex); }
        };
        folder.Click += async (_, _) =>
        {
            try { var d = await PickDir(); if (d == null) return; status.Text = "Reading the folder..."; await Task.Run(() => AddFolder(d)); status.Text = files.Count >= Max ? "Only the first files are listed (limit reached)." : ""; Refresh(); }
            catch (Exception ex) { status.Text = "Could not read the folder: " + Plain.Why(ex); }
        };
        clear.Click += (_, _) => { files.Clear(); subs.Clear(); Refresh(); };
        go.Click += (_, _) => { tcs.TrySetResult(files.ToList()); CloseToolPage(); };

        var panel = new StackPanel { Spacing = 14, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, AllowDrop = true, MinHeight = 480, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        panel.DragOver += (_, ev) => { if (ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) { ev.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; ev.DragUIOverride.Caption = "Add to the backup"; } };
        panel.Drop += async (_, ev) =>
        {
            if (!ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            var def = ev.GetDeferral();
            try
            {
                status.Text = "Reading what you dropped...";
                foreach (var si in await ev.DataView.GetStorageItemsAsync())
                {
                    if (string.IsNullOrEmpty(si.Path)) continue;
                    if (si is Windows.Storage.StorageFolder) { var r = si.Path; await Task.Run(() => AddFolder(r)); } else Add(si.Path, "");
                }
                status.Text = ""; Refresh();
            }
            catch (Exception ex) { status.Text = "Could not read what you dropped: " + Plain.Why(ex); }
            finally { def.Complete(); }
        };
        panel.Children.Add(FilesToDriveAnim());
        panel.Children.Add(new TextBlock { Text = "Choose the files to back up", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        var hint = Caption($"Pick files or a folder, drag and drop them anywhere on this page, or copy them in File Explorer and press Ctrl+V. They will be saved on {drive}."); hint.TextAlignment = TextAlignment.Center; panel.Children.Add(hint);
        panel.Children.Add(pick); panel.Children.Add(folder); panel.Children.Add(summary); panel.Children.Add(scroll); panel.Children.Add(clear); panel.Children.Add(status); panel.Children.Add(go);
        Refresh();
        // Ctrl+V: files or folders copied in File Explorer are added the same way as dropped ones
        async Task PasteItems(IReadOnlyList<Windows.Storage.IStorageItem> items)
        {
            try
            {
                status.Text = "Reading what you pasted...";
                foreach (var si in items)
                {
                    if (string.IsNullOrEmpty(si.Path)) continue;
                    if (si is Windows.Storage.StorageFolder) { var r = si.Path; await Task.Run(() => AddFolder(r)); } else Add(si.Path, "");
                }
                status.Text = ""; Refresh();
            }
            catch (Exception ex) { status.Text = "Could not read what you pasted: " + Plain.Why(ex); }
        }
        var page = ShowToolPage("Back up files", panel, () => toolPaste = PasteItems, () => tcs.TrySetResult(null));
        var res = await tcs.Task; await page; return res;
    }
}
