using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace MoveIt;

// Storage manager as a SPACE MAP (engine: SpaceMap.cs). Pages: choose a drive -> radar scan with live numbers -> result.
// Result has three views: Folders (a coloured bar + rows you can open one by one), Big files and Old files (tick and send to the Recycle Bin).
// Scanning only READS. Files only ever go to the Recycle Bin (never a permanent delete). Look and feel: design.md.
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
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" => ("", StepAnim.Violet),
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".raw" => ("", StepAnim.Cyan),
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" => ("", StepAnim.Amber),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => ("", StepAnim.Red),
            ".exe" or ".msi" or ".msix" => ("", StepAnim.Blue),
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" => ("", StepAnim.Green),
            _ => ("", Windows.UI.Color.FromArgb(255, 120, 130, 150))
        };
    }

    // colours of the biggest folders (same colour in the bar and in the row); everything after them is grey
    static readonly Windows.UI.Color[] SpacePalette = { StepAnim.Blue, StepAnim.Violet, StepAnim.Cyan, StepAnim.Green, StepAnim.Amber, StepAnim.Red };

    async void StorageManager_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var cts = new CancellationTokenSource();               // the page: cancelled when the page is closed
        CancellationTokenSource? run = null;                   // one scan: cancelled by Cancel
        DispatcherTimer? timer = null;
        try
        {
            // ---------- state ----------
            string rootPath = "";
            bool hasDrive = false; long driveTotal = 0, driveFree = 0;
            SpaceScanner? scanner = null; SpaceNode? tree = null, cur = null;
            var big = new List<SpaceFile>(); var old = new List<SpaceFile>();
            var ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int viewIx = 0; bool sure = false, busy = false, stale = false;

            var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void Show(UIElement c) { stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = c }; }
            StackPanel Page(double max = 680) => new() { Spacing = 14, MaxWidth = max, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };
            TextBlock Title(string t) => new() { Text = t, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

            void ReadDrive(string path)
            {
                hasDrive = false;
                try
                {
                    var r = Path.GetPathRoot(path);
                    if (string.IsNullOrEmpty(r)) return;
                    var d = new DriveInfo(r);
                    if (d.IsReady) { driveTotal = d.TotalSize; driveFree = d.AvailableFreeSpace; hasDrive = true; }
                }
                catch { }
            }
            bool IsDriveRoot(string path) { try { return string.Equals(Path.GetPathRoot(path)?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); } catch { return false; } }
            long TickedBytes() => big.Concat(old).GroupBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase).Where(g => ticked.Contains(g.Key)).Sum(g => g.First().Size);

            // ---------- 1: choose a drive ----------
            void Start()
            {
                timer?.Stop();
                var p = Page();
                var logo = ClnIcon("", StepAnim.Cyan, 64); logo.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(logo);
                p.Children.Add(Title("What is filling your disk?"));
                var sub = Caption("Pick a drive. Move It measures every folder and draws a map you can open one folder at a time. Scanning only reads, it never changes anything. You decide what goes to the Recycle Bin.");
                sub.TextAlignment = TextAlignment.Center; p.Children.Add(sub);

                var drives = new List<DriveInfo>();
                try { foreach (var d in DriveInfo.GetDrives()) { try { if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(d); } catch { } } } catch { }
                foreach (var d in drives)
                {
                    try
                    {
                        string name = d.Name.TrimEnd('\\'); string lab = ""; try { lab = d.VolumeLabel; } catch { }
                        var card = ClnCols(ClnAuto, ClnStar, ClnAuto); card.ColumnSpacing = 16;
                        card.Children.Add(ClnIcon("", StepAnim.Blue, 44));
                        var mid = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                        mid.Children.Add(ClnDriveBar(string.IsNullOrEmpty(lab) ? name : $"{lab} ({name})", d.TotalSize, d.AvailableFreeSpace));
                        mid.Children.Add(Caption("Tap to scan this drive"));
                        Grid.SetColumn(mid, 1); card.Children.Add(mid);
                        var go = new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(go, 2); card.Children.Add(go);
                        var btn = new Button { Style = (Style)Application.Current.Resources["CardButton"], Content = card };
                        var path = d.Name; btn.Click += async (_, _) => await Scan(path);
                        p.Children.Add(btn);
                    }
                    catch { }
                }
                if (drives.Count == 0) p.Children.Add(Caption("No drive could be read. Use \"Other folder...\" below."));

                var other = new Button { Content = "Other folder...", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(other);
                other.Click += async (_, _) =>
                {
                    string? f = null;
                    try { var pk = Init(new FolderPicker()); pk.FileTypeFilter.Add("*"); var got = await pk.PickSingleFolderAsync(); f = string.IsNullOrEmpty(got?.Path) ? null : got!.Path; } catch { }
                    if (f != null) await Scan(f);
                };
                p.Children.Add(other);
                p.Children.Add(Caption("A whole drive can take a few minutes. You can press Cancel any time."));
                Show(p);
            }

            // ---------- 2: scan with the radar ----------
            async Task Scan(string path)
            {
                if (busy) return;
                busy = true; sure = false; stale = false; ticked.Clear(); tree = null; cur = null; big.Clear(); old.Clear();
                rootPath = path; ReadDrive(path);
                var mine = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); run = mine; var tok = mine.Token;
                var sc = new SpaceScanner(); scanner = sc;
                var sv = new ScanView(); sv.Totals.Text = CleanFmt.Bytes(0); sv.Now.Text = "Starting...";
                var p = Page(460);
                p.Children.Add(Title("Measuring folders")); p.Children.Add(sv);
                var pc = Caption(path); pc.TextAlignment = TextAlignment.Center; p.Children.Add(pc);
                var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel); cancel.Click += (_, _) => mine.Cancel(); p.Children.Add(cancel);
                Show(p);
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                t.Tick += (_, _) => { sv.Totals.Text = CleanFmt.Bytes(sc.Bytes); sv.Now.Text = $"{sc.Files:N0} files looked at"; };
                timer = t; t.Start();
                SpaceNode? node = null; string? err = null;
                try { node = await Task.Run(() => sc.Scan(path, tok)); }
                catch (Exception ex) { if (!tok.IsCancellationRequested) err = ex.Message; }
                t.Stop(); if (timer == t) timer = null;
                busy = false; if (run == mine) run = null; mine.Dispose();
                if (cts.IsCancellationRequested) return;
                if (err != null) { await ClnNote("Scan problem", err); Start(); return; }
                if (node == null || tok.IsCancellationRequested) { Start(); return; }
                tree = node; cur = node; big.AddRange(sc.BigFiles); old.AddRange(sc.OldFiles); viewIx = 0;
                Results();
            }

            // ---------- export ----------
            async Task Export()
            {
                try
                {
                    var pk = Init(new FileSavePicker()); pk.SuggestedFileName = $"MoveIt space report {DateTime.Now:yyyy-MM-dd}";
                    pk.FileTypeChoices.Add("Text file", new List<string> { ".txt" });
                    var f = await pk.PickSaveFileAsync();
                    if (f == null || string.IsNullOrEmpty(f.Path)) return;
                    long? tot = hasDrive ? driveTotal : (long?)null, fr = hasDrive ? driveFree : (long?)null;
                    var text = SpaceReport.Build(tree!, rootPath, big, tot, fr, DateTime.Now);
                    await File.WriteAllTextAsync(f.Path, text);
                    await ClnNote("Report saved", f.Path);
                }
                catch (Exception ex) { await ClnNote("Report problem", ex.Message); }
            }

            // ---------- 3: result ----------
            void Results()
            {
                var t = tree!; var sc = scanner!;
                var p = Page();
                p.Children.Add(StepAnim.TileRow(
                    StepAnim.Tile(sc.Files.ToString("N0"), "Files measured", StepAnim.Blue, ""),
                    StepAnim.Tile(CleanFmt.Bytes(t.Size), "Found in total", StepAnim.Violet, ""),
                    StepAnim.Tile(CleanFmt.Bytes(old.Sum(x => x.Size)), "In old files (listed)", StepAnim.Amber, "")));
                if (hasDrive) p.Children.Add(ClnDriveBar(rootPath.TrimEnd('\\'), driveTotal, driveFree));
                if (sc.Unreadable > 0) p.Children.Add(Caption($"{sc.Unreadable:N0} folders could not be opened (system places or no permission). They are not counted."));
                if (stale) p.Children.Add(Caption("You moved files to the Recycle Bin. Folder sizes below are from the scan. Press Rescan for fresh numbers."));

                // segmented switch
                var seg = new Grid { ColumnSpacing = 6 };
                var names = new[] { "Folders", $"Big files ({big.Count})", $"Old files ({old.Count})" };
                for (int i = 0; i < names.Length; i++)
                {
                    seg.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    var ix = i; var b = new Button { Content = names[i], HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b, i == viewIx);
                    b.Click += (_, _) => { viewIx = ix; sure = false; Results(); };
                    Grid.SetColumn(b, i); seg.Children.Add(b);
                }
                p.Children.Add(seg);

                if (viewIx == 0) FoldersView(p); else FilesView(p, viewIx == 1 ? big : old, viewIx == 2);

                var bottom = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                var texts = new[] { "Export report", "Rescan", "Another drive" };
                for (int i = 0; i < texts.Length; i++)
                {
                    bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    var b = new Button { Content = texts[i], HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b);
                    if (i == 0) b.Click += async (_, _) => await Export();
                    else if (i == 1) b.Click += async (_, _) => await Scan(rootPath);
                    else b.Click += (_, _) => Start();
                    Grid.SetColumn(b, i); bottom.Children.Add(b);
                }
                p.Children.Add(bottom);
                Show(p);
            }

            // ---------- 3a: folders ----------
            void FoldersView(StackPanel p)
            {
                var node = cur!;
                long parent = Math.Max(1, node.Size);

                // breadcrumb + Up
                var nav = ClnCols(ClnAuto, ClnStar);
                var up = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, IsEnabled = node.Parent != null }; ToolStyle(up);
                ToolTipService.SetToolTip(up, "Up one folder"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(up, "Up one folder");
                up.Click += (_, _) => { if (node.Parent != null) { cur = node.Parent; Results(); } };
                nav.Children.Add(up);
                var chain = new List<SpaceNode>(); for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);
                var crumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                for (int i = 0; i < chain.Count; i++)
                {
                    var c = chain[i];
                    if (i > 0) crumbs.Children.Add(new TextBlock { Text = "›", Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
                    if (i == chain.Count - 1) crumbs.Children.Add(new TextBlock { Text = c.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
                    else { var hb = new HyperlinkButton { Content = c.Name, Padding = new Thickness(6, 2, 6, 2) }; hb.Click += (_, _) => { cur = c; Results(); }; crumbs.Children.Add(hb); }
                }
                var sv = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, Content = crumbs };
                Grid.SetColumn(sv, 1); nav.Children.Add(sv);
                p.Children.Add(nav);
                p.Children.Add(Caption($"{CleanFmt.Bytes(node.Size)} in {node.FullPath}"));

                // the space bar: one coloured piece per big folder, grey for the rest
                var kids = node.Children.Where(c => c.Size > 0).ToList();
                if (node.Size > 0)
                {
                    var bar = new Grid { Height = 14, ColumnSpacing = 2 };
                    long shown = 0; int pieces = Math.Min(kids.Count, SpacePalette.Length);
                    void Piece(long size, Windows.UI.Color col, string tip)
                    {
                        var ix = bar.ColumnDefinitions.Count;
                        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, (double)size / parent), GridUnitType.Star) });
                        var seg = new Border { CornerRadius = new CornerRadius(5), Background = ClnBr(col) }; ToolTipService.SetToolTip(seg, tip);
                        Grid.SetColumn(seg, ix); bar.Children.Add(seg);
                    }
                    for (int i = 0; i < pieces; i++) { Piece(kids[i].Size, SpacePalette[i], $"{kids[i].Name}: {CleanFmt.Bytes(kids[i].Size)}"); shown += kids[i].Size; }
                    if (node.Size - shown > 0) Piece(node.Size - shown, ClnGrey, $"Everything else: {CleanFmt.Bytes(node.Size - shown)}");
                    p.Children.Add(bar);
                }

                // one row: coloured icon, name, share of the parent, size bar, size, buttons
                FrameworkElement Row(string glyph, Windows.UI.Color col, string name, string detail, long size, string? path, SpaceNode? open)
                {
                    var g = ClnCols(ClnAuto, ClnStar, ClnAuto, ClnAuto);
                    g.Padding = new Thickness(12, 9, 12, 9); g.CornerRadius = new CornerRadius(12); g.Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 20);
                    g.Children.Add(ClnIcon(glyph, col));
                    var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var d = Caption(detail); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = parent, Value = Math.Min(size, parent), Height = 4, Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 1); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(size), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 2); g.Children.Add(sz);
                    var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    if (open != null) { var ob = new Button { Content = "Open" }; ToolStyle(ob); ob.Click += (_, _) => { cur = open; Results(); }; btns.Children.Add(ob); }
                    if (path != null)
                    {
                        var sh = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 } }; ToolStyle(sh); ToolTipService.SetToolTip(sh, "Show in Explorer"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sh, "Show in Explorer");
                        sh.Click += (_, _) => CleanShell.Reveal(path); btns.Children.Add(sh);
                        var cp = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 } }; ToolStyle(cp); ToolTipService.SetToolTip(cp, "Copy path"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cp, "Copy path");
                        cp.Click += (_, _) =>
                        {
                            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(path); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); ((FontIcon)cp.Content).Glyph = ""; } catch { }
                        };
                        btns.Children.Add(cp);
                    }
                    Grid.SetColumn(btns, 3); g.Children.Add(btns);
                    return g;
                }
                string Pct(long size) { double v = size * 100.0 / parent; return v < 1 ? "less than 1%" : $"{v:0}%"; }

                const int MaxRows = 80;
                for (int i = 0; i < kids.Count && i < MaxRows; i++)
                {
                    var c = kids[i]; var col = i < SpacePalette.Length ? SpacePalette[i] : ClnGrey;
                    string sub = c.Children.Count > 0 ? $"{Pct(c.Size)} of this folder  •  {c.Children.Count:N0} folders inside" : $"{Pct(c.Size)} of this folder";
                    p.Children.Add(Row("", col, c.Name, sub, c.Size, c.FullPath, c.Children.Count > 0 ? c : null));
                }
                if (kids.Count > MaxRows) p.Children.Add(Caption($"{kids.Count - MaxRows:N0} smaller folders are not shown."));
                if (node.FileCount > 0)
                    p.Children.Add(Row("", ClnGrey, $"Files in this folder ({node.FileCount:N0})", $"{Pct(node.FileBytes)} of this folder  •  files sitting directly here", node.FileBytes, node.FullPath, null));
                if (node == tree && hasDrive && IsDriveRoot(rootPath))
                {
                    long locked = (driveTotal - driveFree) - tree!.Size;
                    if (locked > 1024L * 1024 * 1024)
                    {
                        var lk = Row("", ClnGrey, "Locked system files", "Windows keeps these closed: paging file, hibernation file, restore points, System Volume Information. Move It cannot read them.", locked, null, null);
                        p.Children.Add(lk);
                        p.Children.Add(Caption("To get back the hibernation file, use Clean junk files. The rest is managed by Windows (Settings > System > Storage)."));
                    }
                }
                if (kids.Count == 0 && node.FileCount == 0) p.Children.Add(Caption("This folder is empty."));
            }

            // ---------- 3b: big files / old files ----------
            void FilesView(StackPanel p, List<SpaceFile> src, bool isOld)
            {
                p.Children.Add(Caption(isOld
                    ? "Files over 20 MB that were not changed for a year. Only you know if you still need them. Ticked files go to the Recycle Bin, not away for good."
                    : "The biggest files found (over 50 MB). Ticked files go to the Recycle Bin, not away for good."));
                p.Children.Add(Caption("Greyed files are protected here (Windows, Program Files, AppData, network or removable drives)."));

                var sum = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 14 };
                var recycle = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(recycle, true);
                void Sum()
                {
                    sure = false;
                    sum.Text = ticked.Count == 0 ? "Tick the files you want to remove" : $"{ticked.Count} file(s) ticked  •  {CleanFmt.Bytes(TickedBytes())} can be freed";
                    recycle.Content = ticked.Count == 0 ? "Move ticked files to the Recycle Bin" : $"Move {ticked.Count} file(s) to the Recycle Bin";
                    recycle.IsEnabled = !busy && ticked.Count > 0;
                }

                long max = Math.Max(1, src.Select(x => x.Size).DefaultIfEmpty(1).Max());
                foreach (var f in src.Take(100))
                {
                    var (glyph, col) = FileKind(f.FullPath);
                    var g = ClnCols(ClnAuto, ClnAuto, ClnStar, ClnAuto, ClnAuto);
                    g.Padding = new Thickness(12, 9, 12, 9); g.CornerRadius = new CornerRadius(12); g.Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 20);
                    var cb = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsEnabled = CanRecycle(f.FullPath), IsChecked = ticked.Contains(f.FullPath) };
                    var path = f.FullPath; cb.Click += (_, _) => { if (cb.IsChecked == true) ticked.Add(path); else ticked.Remove(path); Sum(); };
                    g.Children.Add(cb);
                    var ic = ClnIcon(glyph, col); Grid.SetColumn(ic, 1); g.Children.Add(ic);
                    var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(new TextBlock { Text = Path.GetFileName(f.FullPath), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var d = Caption($"{f.Modified:d MMM yyyy} ({CleanFmt.Ago(f.Modified)})  •  {f.FullPath}"); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = max, Value = f.Size, Height = 4, Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 2); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(f.Size), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 3); g.Children.Add(sz);
                    var sh = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 }, VerticalAlignment = VerticalAlignment.Center }; ToolStyle(sh); ToolTipService.SetToolTip(sh, "Show in Explorer"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sh, "Show in Explorer");
                    sh.Click += (_, _) => CleanShell.Reveal(path); Grid.SetColumn(sh, 4); g.Children.Add(sh);
                    p.Children.Add(g);
                }
                if (src.Count == 0) p.Children.Add(Caption("Nothing to show here."));

                recycle.Click += async (_, _) =>
                {
                    if (busy) return;
                    var paths = ticked.Where(CanRecycle).ToList(); if (paths.Count == 0) return;
                    if (!sure) { sure = true; recycle.Content = $"Press again to move {paths.Count} file(s) to the Recycle Bin"; return; }
                    busy = true; recycle.IsEnabled = false;
                    List<string> failed;
                    try { failed = await Task.Run(() => StorageManagerEngine.Delete(paths, false)); } catch { failed = paths; }
                    busy = false;
                    if (cts.IsCancellationRequested) return;
                    var gone = paths.Except(failed, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    big.RemoveAll(x => gone.Contains(x.FullPath)); old.RemoveAll(x => gone.Contains(x.FullPath)); ticked.ExceptWith(gone);
                    if (gone.Count > 0) stale = true;
                    sure = false; Results();
                    await ClnNote("Recycle Bin", $"Moved: {gone.Count}. Not moved: {failed.Count}. Folder sizes are from the scan, press Rescan to refresh them. The space comes back when you empty the Recycle Bin.");
                };
                p.Children.Add(sum); p.Children.Add(recycle); Sum();
            }

            await ShowToolPage("Storage manager", stage, Start, () => { cts.Cancel(); timer?.Stop(); });
        }
        finally { cts.Cancel(); timer?.Stop(); dialogOpen = false; }
    }
}
