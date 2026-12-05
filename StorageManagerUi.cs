using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace MoveIt;

// Storage manager as a dashboard page: choose where to look, a radar scan animation with live totals, result tiles,
// then cards for the biggest files / old files / biggest folders with a size bar. Files only go to the Recycle Bin (never a permanent delete).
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

    static (string glyph, Windows.UI.Color col) FileKind(string path)
    {
        var e = Path.GetExtension(path).ToLowerInvariant();
        return e switch
        {
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" => ("\uE714", StepAnim.Violet),
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".raw" => ("\uEB9F", StepAnim.Cyan),
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" => ("\uE8D6", StepAnim.Amber),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => ("\uF012", StepAnim.Red),
            ".exe" or ".msi" or ".msix" => ("\uE74C", StepAnim.Blue),
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" => ("\uE8A5", StepAnim.Green),
            _ => ("\uE7C3", Windows.UI.Color.FromArgb(255, 120, 130, 150))
        };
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
            int viewIx = 0; bool sure = false;
            var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Show(UIElement c) { stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = c }; }
            StackPanel Page() => new() { Spacing = 14, MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };
            TextBlock Title(string t) => new() { Text = t, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

            async Task<string?> Choose()
            {
                try { var pk = Init(new FolderPicker()); pk.FileTypeFilter.Add("*"); var got = await pk.PickSingleFolderAsync(); return string.IsNullOrEmpty(got?.Path) ? null : got!.Path; }
                catch { return null; }
            }

            // ---------- 1: where to look ----------
            void Intro()
            {
                var p = Page();
                p.Children.Add(new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(StepAnim.Cyan), HorizontalAlignment = HorizontalAlignment.Center, Child = new FontIcon { Glyph = "\uEDA2", FontSize = 34, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
                p.Children.Add(Title("Find what fills your disk"));
                var sub = Caption("Move It counts the files in a folder and shows the biggest and the oldest ones. You choose what goes to the Recycle Bin. Nothing is deleted for good."); sub.TextAlignment = TextAlignment.Center; p.Children.Add(sub);
                var where = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                where.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); where.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                where.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 22, VerticalAlignment = VerticalAlignment.Center });
                var wt = new StackPanel { Spacing = 1 }; wt.Children.Add(new TextBlock { Text = "Folder to scan", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); wt.Children.Add(Caption(root));
                Grid.SetColumn(wt, 1); where.Children.Add(wt); p.Children.Add(where);
                var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
                void Quick(string name, string path) { var b = new Button { Content = name }; ToolStyle(b); b.Click += (_, _) => { root = path; Intro(); }; quick.Children.Add(b); }
                Quick("My folder", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                Quick("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
                var other = new Button { Content = "Other folder..." }; ToolStyle(other); other.Click += async (_, _) => { var f = await Choose(); if (f != null) { root = f; Intro(); } }; quick.Children.Add(other);
                p.Children.Add(quick);
                var go = new Button { Content = "Scan", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true); go.Click += async (_, _) => await Scan();
                p.Children.Add(go);
                Show(p);
            }

            // ---------- 2: scan with the radar animation ----------
            async Task Scan()
            {
                if (scanning != null) return;
                var cts = new CancellationTokenSource(); scanning = cts; ticked.Clear(); result = null;
                var sv = new ScanView(); sv.Totals.Text = Fmt(0); sv.Now.Text = "Starting...";
                var p = Page(); p.MaxWidth = 460;
                p.Children.Add(Title("Scanning")); p.Children.Add(sv);
                var path = Caption(root); path.TextAlignment = TextAlignment.Center; p.Children.Add(path);
                var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel); cancel.Click += (_, _) => cts.Cancel(); p.Children.Add(cancel);
                Show(p);
                var queue = DispatcherQueue; var folder = root; string? err = null;
                try
                {
                    result = await Task.Run(() => StorageManagerEngine.Scan(folder, 100, 365, (n, b) => queue.TryEnqueue(() => { if (scanning == cts) { sv.Totals.Text = Fmt(b); sv.Now.Text = $"{n:N0} files found"; } }), cts.Token));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { err = ex.Message; }
                scanning = null; cts.Dispose();
                if (err != null) { await Msg("Scan failed", err); Intro(); return; }
                if (result == null) { Intro(); return; }
                Results();
            }

            // ---------- 3: results ----------
            void Results()
            {
                var r = result!;
                var p = Page();
                p.Children.Add(StepAnim.TileRow(
                    StepAnim.Tile(r.FileCount.ToString("N0"), "Files found", StepAnim.Blue, "\uE8A5"),
                    StepAnim.Tile(Fmt(r.TotalBytes), "Total size", StepAnim.Violet, "\uEDA2"),
                    StepAnim.Tile(Fmt(r.Old.Sum(x => x.Size)), "In old files (listed)", StepAnim.Amber, "\uE916")));
                if (r.Skipped > 0) p.Children.Add(Caption($"{r.Skipped} places could not be read. Lists show up to 100 entries. Greyed files are protected here."));
                else p.Children.Add(Caption("Lists show up to 100 entries. Greyed files are protected here."));

                // segmented switch
                var seg = new Grid { ColumnSpacing = 6 };
                var names = new[] { "Biggest files", "Old files", "Biggest folders" };
                var list = new StackPanel { Spacing = 6 };
                var bottom = new StackPanel { Spacing = 8 };
                var sum = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 14 };
                var recycle = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(recycle, true);
                void Sum()
                {
                    sure = false; long bytes = 0; foreach (var f in r.Biggest.Concat(r.Old).GroupBy(x => x.Path).Select(g => g.First())) if (ticked.Contains(f.Path)) bytes += f.Size;
                    sum.Text = ticked.Count == 0 ? "Tick the files you want to remove" : $"{ticked.Count} file(s) ticked  •  {Fmt(bytes)} can be freed";
                    recycle.Content = ticked.Count == 0 ? "Move ticked files to the Recycle Bin" : $"Move {ticked.Count} file(s) to the Recycle Bin";
                    recycle.IsEnabled = ticked.Count > 0;
                }
                void Fill()
                {
                    list.Children.Clear();
                    if (viewIx == 2)
                    {
                        long max = Math.Max(1, r.Folders.Select(x => x.Size).DefaultIfEmpty(1).Max());
                        foreach (var f in r.Folders) list.Children.Add(Card(null, "\uE8B7", StepAnim.Blue, Path.GetFileName(f.Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : f.Path, f.Path, f.Size, max));
                    }
                    else
                    {
                        var src = viewIx == 0 ? r.Biggest : r.Old; long max = Math.Max(1, src.Select(x => x.Size).DefaultIfEmpty(1).Max());
                        foreach (var f in src)
                        {
                            var (g, c) = FileKind(f.Path);
                            list.Children.Add(Card(f, g, c, Path.GetFileName(f.Path), $"{f.Modified:d MMM yyyy}  •  {f.Path}", f.Size, max));
                        }
                    }
                    if (list.Children.Count == 0) list.Children.Add(Caption("Nothing to show here."));
                    bottom.Visibility = viewIx == 2 ? Visibility.Collapsed : Visibility.Visible;
                    Sum();
                }
                FrameworkElement Card(StorageManagerEngine.FileRow? f, string glyph, Windows.UI.Color col, string name, string detail, long size, long max)
                {
                    var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 128, 128, 128)) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    if (f != null)
                    {
                        var cb = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsEnabled = CanRecycle(f.Path), IsChecked = ticked.Contains(f.Path) };
                        var path = f.Path; cb.Checked += (_, _) => { ticked.Add(path); Sum(); }; cb.Unchecked += (_, _) => { ticked.Remove(path); Sum(); };
                        g.Children.Add(cb);
                    }
                    var ic = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(col), VerticalAlignment = VerticalAlignment.Center, Child = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
                    Grid.SetColumn(ic, 1); g.Children.Add(ic);
                    var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var d = Caption(detail); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = max, Value = size, Height = 4, Foreground = new SolidColorBrush(col) });
                    Grid.SetColumn(tx, 2); g.Children.Add(tx);
                    var sz = new TextBlock { Text = Fmt(size), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 3); g.Children.Add(sz);
                    return g;
                }
                for (int i = 0; i < names.Length; i++)
                {
                    seg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var ix = i; var b = new Button { Content = names[i], HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b, i == viewIx);
                    b.Click += (_, _) => { viewIx = ix; Results(); };
                    Grid.SetColumn(b, i); seg.Children.Add(b);
                }
                p.Children.Add(seg); p.Children.Add(list);
                recycle.Click += async (_, _) =>
                {
                    var paths = ticked.Where(CanRecycle).ToList(); if (paths.Count == 0) return;
                    if (!sure) { sure = true; recycle.Content = $"Press again to move {paths.Count} file(s) to the Recycle Bin"; return; }
                    var failed = StorageManagerEngine.Delete(paths, false);
                    int moved = paths.Count - failed.Count; ticked.Clear();
                    await Scan();
                    if (moved > 0 || failed.Count > 0) await Msg("Recycle Bin", $"Moved: {moved}. Not moved: {failed.Count}.");
                };
                bottom.Children.Add(sum); bottom.Children.Add(recycle); p.Children.Add(bottom);
                var again = new Button { Content = "Scan another folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again); again.Click += (_, _) => Intro(); p.Children.Add(again);
                Fill(); Show(p);
            }

            await ShowToolPage("Storage manager", stage, Intro, () => scanning?.Cancel());
        }
        finally { scanning?.Cancel(); dialogOpen = false; }
    }
}
