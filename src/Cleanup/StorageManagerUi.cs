using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" => ("\uE714", StepAnim.Violet),
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".raw" => ("\uE91B", StepAnim.Cyan),
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" => ("\uE8D6", StepAnim.Amber),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => ("\uE7B8", StepAnim.Red),
            ".exe" or ".msi" or ".msix" => ("\uE7B8", StepAnim.Blue),
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" => ("\uE8A5", StepAnim.Green),
            _ => ("\uE8A5", Windows.UI.Color.FromArgb(255, 120, 130, 150))
        };
    }

    // ---- look of the Storage manager (rounded cards, a ring for the drive, soft colour chips) ----
    static Border SmCard(UIElement child, double radius = 18, Thickness? pad = null)
        => new() { Style = (Style)Application.Current.Resources["GlassCard"], CornerRadius = new CornerRadius(radius), Padding = pad ?? new Thickness(16), Child = child };

    // small rounded label, e.g. "41%" or "Almost full"
    static Border SmChip(string text, Windows.UI.Color col)
        => new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Center, Background = ClnBr(col, 38),
                   Child = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ClnBr(col) } };

    // a drive as a ring with the used percentage in the middle
    static FrameworkElement SmRing(long total, long free, double size)
    {
        long used = Math.Max(0, total - free); double f = total > 0 ? Math.Clamp((double)used / total, 0, 1) : 0;
        var col = f >= .9 ? StepAnim.Red : f >= .75 ? StepAnim.Amber : StepAnim.Blue;
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new ProgressRing { IsIndeterminate = false, Minimum = 0, Maximum = 100, Value = Math.Max(1, f * 100), Width = size, Height = size, Foreground = ClnBr(col), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 40) });
        g.Children.Add(new TextBlock { Text = $"{f * 100:0}%", FontSize = size * 0.24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }

    static (string text, Windows.UI.Color col) SmDriveState(long total, long free)
    {
        double f = total > 0 ? (double)Math.Max(0, total - free) / total : 0;
        return f >= .9 ? ("Almost full", StepAnim.Red) : f >= .75 ? ("Getting full", StepAnim.Amber) : ("Plenty of space", StepAnim.Green);
    }

    // number + label on a card, with a coloured icon
    static FrameworkElement SmStat(string glyph, Windows.UI.Color col, string value, string label)
    {
        var g = ClnCols(ClnAuto, ClnStar); g.ColumnSpacing = 12;
        g.Children.Add(ClnIcon(glyph, col, 40));
        var t = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = value, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        t.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["MiCaption"], TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        Grid.SetColumn(t, 1); g.Children.Add(t);
        return SmCard(g, 16, new Thickness(14, 12, 14, 12));
    }

    // plain-words answer to "what happens if I delete this?" for the (i) button; system and unknown places get a clear warning
    static string SmWhatHappens(string path, bool folder)
    {
        string p = (path ?? "").Replace('/', '\\'); string l = p.ToLowerInvariant(); string name = Path.GetFileName(p.TrimEnd('\\')); string ext = Path.GetExtension(p).ToLowerInvariant();
        string recycle = "Move It only sends things to the Recycle Bin, so you can restore it from there until you empty the bin.";
        bool prot = false; try { prot = StorageManagerEngine.IsProtected(p); } catch { }
        if (l.EndsWith("\\hiberfil.sys")) return "Hibernation file. Windows saves your session here for Hibernate and Fast Startup. Move It cannot delete it. To get the space back, use Clean junk files or run powercfg /h off.";
        if (l.EndsWith("\\pagefile.sys") || l.EndsWith("\\swapfile.sys")) return "Windows virtual memory file. Windows needs it to run programs when RAM is full. Never delete it. Change it only in Windows (System > Advanced > Performance).";
        if (l.Contains("system volume information")) return "Windows keeps restore points here. Move It cannot open it. Manage it in Windows (System Protection).";
        if (l.Contains("\\windows\\winsxs") || l.EndsWith("\\windows") || l.Contains("\\windows\\system32")) return "Core Windows files. Deleting anything here can stop Windows from starting. Move It will not delete it. Use Windows Settings > Storage or Disk Cleanup instead.";
        if (prot || l.Contains("\\program files")) return "Installed programs live here. Deleting it breaks the program and may leave Windows with a half-removed app. Uninstall the program from Settings > Apps instead. Move It does not delete this place.";
        if (l.Contains("\\programdata")) return "Shared data for installed programs (settings, licences, caches). Deleting it can reset or break those programs. If you do not know what a folder here belongs to, leave it.";
        if (l.Contains("\\appdata\\")) return "Settings, logins and caches of your apps. Deleting can sign you out or reset an app, and some data cannot be rebuilt. Move It does not delete AppData. Use the app's own Clear cache option.";
        if (l.EndsWith("\\users") || l.Contains("\\users\\default") || name.Equals("ntuser.dat", StringComparison.OrdinalIgnoreCase)) return "Windows user profile data. Deleting it can lock you out of your account or lose your settings. Do not delete.";
        if (ext is ".dll" or ".sys" or ".drv") return "A program or driver component. Programs that need it may stop working or Windows may fail to start something. Delete only if you know what installed it. " + recycle;
        if (ext is ".exe" or ".msi") return "A program or an installer. If it is an installer you already used, deleting it is usually fine. If it is an installed program, it will stop working. " + recycle;
        if (ext is ".iso" or ".zip" or ".rar" or ".7z" or ".tar" or ".gz") return "An archive or disk image. Deleting it removes only this file. Anything you extracted from it stays. Check you do not still need the contents. " + recycle;
        if (ext is ".vhd" or ".vhdx" or ".vmdk" or ".ova" or ".wsl") return "A virtual machine or WSL disk. Deleting it removes everything stored inside that virtual machine. " + recycle;
        if (ext is ".mp4" or ".mkv" or ".avi" or ".mov" or ".jpg" or ".jpeg" or ".png" or ".heic" or ".raw" or ".mp3" or ".wav" or ".flac") return "Your own photo, video or music. Deleting removes only this file from this PC. If there is no other copy or backup, it is gone once you empty the Recycle Bin. " + recycle;
        if (ext is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt") return "Your own document. Deleting removes only this file. If there is no other copy or backup, it is gone once you empty the Recycle Bin. " + recycle;
        if (folder) return "A folder and everything inside it. Nothing outside the folder is changed. If you do not recognise it, open it first and look at what is inside. If a program created it, that program may make it again or stop working. " + recycle;
        return "A file Move It cannot identify. If you did not make or download it and do not know what it is, leave it. Deleting only this file does not change other files. " + recycle;
    }

    // round icon-only button (Show in Explorer, Copy path, Up)
    static Button SmIconButton(string glyph, string tip)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Width = 38, Height = 38, Padding = new Thickness(0), CornerRadius = new CornerRadius(19), VerticalAlignment = VerticalAlignment.Center };
        ToolStyle(b); b.CornerRadius = new CornerRadius(19); b.MinHeight = 38; b.Padding = new Thickness(0); b.Width = 38;
        ToolTipService.SetToolTip(b, tip); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        return b;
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
            StackPanel Page(double max = 680)
            {
                var sp = new StackPanel { Spacing = 14, MaxWidth = max, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };
                sp.ChildrenTransitions = new TransitionCollection { new EntranceThemeTransition { FromVerticalOffset = 18 } };   // the page eases in
                return sp;
            }
            TextBlock Title(string t) => new() { Text = t, FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };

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
                var p = Page(640);
                var logo = ClnIcon("\uEDA2", StepAnim.Cyan, 72); logo.CornerRadius = new CornerRadius(22); logo.HorizontalAlignment = HorizontalAlignment.Center;
                if (logo.Child is FontIcon li) li.FontSize = 34;
                p.Children.Add(logo);
                p.Children.Add(Title("What is filling your disk?"));
                var sub = Caption("Pick a drive. Move It measures every folder and draws a map you can open one folder at a time. Scanning only reads, it never changes anything. You decide what goes to the Recycle Bin.");
                sub.TextAlignment = TextAlignment.Center; sub.MaxWidth = 520; sub.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(sub);

                var drives = new List<DriveInfo>();
                try { foreach (var d in DriveInfo.GetDrives()) { try { if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(d); } catch { } } } catch { }
                foreach (var d in drives)
                {
                    try
                    {
                        string name = d.Name.TrimEnd('\\'); string lab = ""; try { lab = d.VolumeLabel; } catch { }
                        long total = d.TotalSize, free = d.AvailableFreeSpace, used = Math.Max(0, total - free);
                        var (stateText, stateCol) = SmDriveState(total, free);
                        var card = ClnCols(ClnAuto, ClnStar, ClnAuto); card.ColumnSpacing = 18;
                        card.Children.Add(SmRing(total, free, 72));
                        var mid = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                        head.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(lab) ? name : $"{lab} ({name})", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                        head.Children.Add(SmChip(stateText, stateCol));
                        mid.Children.Add(head);
                        mid.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(free)} free of {CleanFmt.Bytes(total)}" });
                        mid.Children.Add(Caption($"{CleanFmt.Bytes(used)} used  \u2022  Tap to scan this drive"));
                        Grid.SetColumn(mid, 1); card.Children.Add(mid);
                        var go = new FontIcon { Glyph = "\uE76C", FontSize = 14, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(go, 2); card.Children.Add(go);
                        var btn = new Button { Style = (Style)Application.Current.Resources["CardButton"], Content = card, MinHeight = 108, CornerRadius = new CornerRadius(22), Padding = new Thickness(20, 16, 20, 16) };
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"Scan drive {name}");
                        var path = d.Name; btn.Click += async (_, _) => await Scan(path);
                        p.Children.Add(btn);
                    }
                    catch { }
                }
                if (drives.Count == 0) p.Children.Add(Caption("No drive could be read. Use \"Other folder...\" below."));

                var other = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                var oc = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
                oc.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 15 }); oc.Children.Add(new TextBlock { Text = "Other folder..." });
                other.Content = oc; ToolStyle(other);
                other.Click += async (_, _) =>
                {
                    string? f = null;
                    try { var pk = Init(new FolderPicker()); pk.FileTypeFilter.Add("*"); var got = await pk.PickSingleFolderAsync(); f = string.IsNullOrEmpty(got?.Path) ? null : got!.Path; } catch { }
                    if (f != null) await Scan(f);
                };
                p.Children.Add(other);
                var foot = Caption("A whole drive can take a few minutes. You can press Cancel any time."); foot.TextAlignment = TextAlignment.Center; p.Children.Add(foot);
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
                    pk.FileTypeChoices.Add("Excel workbook (with chart)", new List<string> { ".xlsx" });
                    pk.FileTypeChoices.Add("Text file", new List<string> { ".txt" });
                    var f = await pk.PickSaveFileAsync();
                    if (f == null || string.IsNullOrEmpty(f.Path)) return;
                    long? tot = hasDrive ? driveTotal : (long?)null, fr = hasDrive ? driveFree : (long?)null;
                    if (f.Path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                    {
                        var t0 = tree!; var bf = big.ToList();
                        await Task.Run(() => XlsxReport.Write(f.Path, t0, rootPath, bf, tot, fr, DateTime.Now));
                    }
                    else
                    {
                        var text = SpaceReport.Build(tree!, rootPath, big, tot, fr, DateTime.Now);
                        await File.WriteAllTextAsync(f.Path, text);
                    }
                    await ClnNote("Report saved", f.Path);
                }
                catch (Exception ex) { await ClnNote("Report problem", ex.Message); }
            }

            // ---------- 3: result ----------
            void Results()
            {
                var t = tree!; var sc = scanner!;
                var p = Page(720);

                // summary: the drive as a ring (or the folder total) next to its numbers
                {
                    var hero = ClnCols(ClnAuto, ClnStar); hero.ColumnSpacing = 20;
                    var mid = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    if (hasDrive)
                    {
                        hero.Children.Add(SmRing(driveTotal, driveFree, 92));
                        var (stText, stCol) = SmDriveState(driveTotal, driveFree);
                        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                        head.Children.Add(new TextBlock { Text = rootPath.TrimEnd('\\'), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                        head.Children.Add(SmChip(stText, stCol));
                        mid.Children.Add(head);
                        mid.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(driveFree)} free of {CleanFmt.Bytes(driveTotal)}" });
                        if (driveTotal > 0 && (double)(driveTotal - driveFree) / driveTotal >= .9) { var warn = Caption("This drive is almost full. Cleaning now will help."); warn.Foreground = ClnBr(StepAnim.Red); mid.Children.Add(warn); }
                    }
                    else
                    {
                        hero.Children.Add(ClnIcon("\uE8B7", StepAnim.Blue, 72));
                        mid.Children.Add(new TextBlock { Text = t.Name, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                        mid.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(t.Size)} in this folder" });
                    }
                    Grid.SetColumn(mid, 1); hero.Children.Add(mid);
                    p.Children.Add(SmCard(hero, 22, new Thickness(22, 18, 22, 18)));
                }

                p.Children.Add(StepAnim.TileRow(
                    SmStat("\uE8A5", StepAnim.Blue, sc.Files.ToString("N0"), "Files measured"),
                    SmStat("\uEDA2", StepAnim.Violet, CleanFmt.Bytes(t.Size), "Found in total"),
                    SmStat("\uE823", StepAnim.Amber, CleanFmt.Bytes(old.Sum(x => x.Size)), "In old files (listed)")));
                if (sc.Unreadable > 0) p.Children.Add(Caption($"{sc.Unreadable:N0} folders could not be opened (system places or no permission). They are not counted."));
                if (stale) p.Children.Add(Caption("You moved files to the Recycle Bin. Folder sizes below are from the scan. Press Rescan for fresh numbers."));

                // segmented switch: one pill, the chosen part is filled with the accent colour
                var segHost = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(4), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 30) };
                var seg = new Grid { ColumnSpacing = 4 };
                var names = new[] { "Folders", $"Big files ({big.Count})", $"Old files ({old.Count})" };
                for (int i = 0; i < names.Length; i++)
                {
                    seg.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    var ix = i; var b = new Button { Content = names[i], HorizontalAlignment = HorizontalAlignment.Stretch };
                    if (i == viewIx) { b.Style = (Style)Application.Current.Resources["MiPrimaryButton"]; b.MinHeight = 38; }
                    else { ToolStyle(b); b.Background = ClnBr(Microsoft.UI.Colors.Transparent, 0); b.BorderThickness = new Thickness(0); b.MinHeight = 38; }
                    b.CornerRadius = new CornerRadius(20);
                    b.Click += (_, _) => { viewIx = ix; sure = false; Results(); };
                    Grid.SetColumn(b, i); seg.Children.Add(b);
                }
                segHost.Child = seg; p.Children.Add(segHost);

                if (viewIx == 0) FoldersView(p); else FilesView(p, viewIx == 1 ? big : old, viewIx == 2);

                var bottom = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                var texts = new[] { "Export report", "Rescan", "Another drive" };
                var icons = new[] { "\uE74E", "\uE72C", "\uEDA2" };
                for (int i = 0; i < texts.Length; i++)
                {
                    bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    var b = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; ToolStyle(b);
                    var cc = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
                    cc.Children.Add(new FontIcon { Glyph = icons[i], FontSize = 14 }); cc.Children.Add(new TextBlock { Text = texts[i], TextTrimming = TextTrimming.CharacterEllipsis });
                    b.Content = cc;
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
                var up = SmIconButton("\uE74A", "Up one folder"); up.IsEnabled = node.Parent != null;
                up.Click += (_, _) => { if (node.Parent != null) { cur = node.Parent; Results(); } };
                nav.Children.Add(up);
                var chain = new List<SpaceNode>(); for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);
                var crumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                for (int i = 0; i < chain.Count; i++)
                {
                    var c = chain[i];
                    if (i > 0) crumbs.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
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
                    var bar = new Grid { Height = 16, ColumnSpacing = 3 };
                    long shown = 0; int pieces = Math.Min(kids.Count, SpacePalette.Length);
                    void Piece(long size, Windows.UI.Color col, string tip)
                    {
                        var ix = bar.ColumnDefinitions.Count;
                        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, (double)size / parent), GridUnitType.Star) });
                        var seg = new Border { CornerRadius = new CornerRadius(6), Background = ClnBr(col) }; ToolTipService.SetToolTip(seg, tip);
                        Grid.SetColumn(seg, ix); bar.Children.Add(seg);
                    }
                    for (int i = 0; i < pieces; i++) { Piece(kids[i].Size, SpacePalette[i], $"{kids[i].Name}: {CleanFmt.Bytes(kids[i].Size)}"); shown += kids[i].Size; }
                    if (node.Size - shown > 0) Piece(node.Size - shown, ClnGrey, $"Everything else: {CleanFmt.Bytes(node.Size - shown)}");
                    p.Children.Add(bar);
                }

                // one row: coloured icon, name, share of the parent, size bar, size, buttons
                FrameworkElement Row(string glyph, Windows.UI.Color col, string name, string detail, long size, string? path, SpaceNode? open, string? pct = null)
                {
                    var g = ClnCols(ClnAuto, ClnStar, ClnAuto, ClnAuto); g.ColumnSpacing = 14;
                    g.Children.Add(ClnIcon(glyph, col, 42));
                    var tx = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                    var nm = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    nm.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300 });
                    if (pct != null) nm.Children.Add(SmChip(pct, col));
                    tx.Children.Add(nm);
                    var d = Caption(detail); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = parent, Value = Math.Min(size, parent), Height = 4, CornerRadius = new CornerRadius(2), Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 1); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(size), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 2); g.Children.Add(sz);
                    var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    if (open != null) { var ob = new Button { Content = "Open" }; ToolStyle(ob, true); ob.MinHeight = 36; ob.Padding = new Thickness(16, 4, 16, 4); ob.Click += (_, _) => { cur = open; Results(); }; btns.Children.Add(ob); }
                    {
                        var inf = SmIconButton("\uE946", "What happens if I delete this?");
                        var infoPath = path ?? name; var infoFolder = open != null || glyph == "\uE8B7";
                        inf.Click += async (_, _) => await ClnNote("What happens if you delete this?", SmWhatHappens(infoPath, infoFolder));
                        btns.Children.Add(inf);
                    }
                    if (path != null)
                    {
                        var sh = SmIconButton("\uE838", "Show in Explorer");
                        sh.Click += (_, _) => CleanShell.Reveal(path); btns.Children.Add(sh);
                        var cp = SmIconButton("\uE8C8", "Copy path");
                        cp.Click += (_, _) =>
                        {
                            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(path); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); ((FontIcon)cp.Content).Glyph = "\uE73E"; } catch { }
                        };
                        btns.Children.Add(cp);
                    }
                    Grid.SetColumn(btns, 3); g.Children.Add(btns);
                    return SmCard(g, 16, new Thickness(14, 11, 14, 11));
                }
                string Pct(long size) { double v = size * 100.0 / parent; return v < 1 ? "<1%" : $"{v:0}%"; }

                const int MaxRows = 80;
                for (int i = 0; i < kids.Count && i < MaxRows; i++)
                {
                    var c = kids[i]; var col = i < SpacePalette.Length ? SpacePalette[i] : ClnGrey;
                    string sub = c.Children.Count > 0 ? $"{c.Children.Count:N0} folders inside" : "of this folder";
                    p.Children.Add(Row("\uE8B7", col, c.Name, sub, c.Size, c.FullPath, c.Children.Count > 0 ? c : null, Pct(c.Size)));
                }
                if (kids.Count > MaxRows) p.Children.Add(Caption($"{kids.Count - MaxRows:N0} smaller folders are not shown."));
                if (node.FileCount > 0)
                    p.Children.Add(Row("\uE8A5", ClnGrey, $"Files in this folder ({node.FileCount:N0})", "Files sitting directly here", node.FileBytes, node.FullPath, null, Pct(node.FileBytes)));
                if (node == tree && hasDrive && IsDriveRoot(rootPath))
                {
                    long locked = (driveTotal - driveFree) - tree!.Size;
                    if (locked > 1024L * 1024 * 1024)
                    {
                        var lk = Row("\uE72E", ClnGrey, "Locked system files", "Windows keeps these closed: paging file, hibernation file, restore points, System Volume Information. Move It cannot read them.", locked, null, null);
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
                var recycle = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; ToolStyle(recycle, true);
                void Sum()
                {
                    sure = false;
                    sum.Text = ticked.Count == 0 ? "Tick the files you want to remove" : $"{ticked.Count} file(s) ticked  \u2022  {CleanFmt.Bytes(TickedBytes())} can be freed";
                    recycle.Content = ticked.Count == 0 ? "Move ticked files to the Recycle Bin" : $"Move {ticked.Count} file(s) to the Recycle Bin";
                    recycle.IsEnabled = !busy && ticked.Count > 0;
                }

                long max = Math.Max(1, src.Select(x => x.Size).DefaultIfEmpty(1).Max());
                foreach (var f in src.Take(100))
                {
                    var (glyph, col) = FileKind(f.FullPath);
                    var g = ClnCols(ClnAuto, ClnAuto, ClnStar, ClnAuto, ClnAuto); g.ColumnSpacing = 12;
                    var cb = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsEnabled = CanRecycle(f.FullPath), IsChecked = ticked.Contains(f.FullPath) };
                    var path = f.FullPath; cb.Click += (_, _) => { if (cb.IsChecked == true) ticked.Add(path); else ticked.Remove(path); Sum(); };
                    g.Children.Add(cb);
                    var ic = ClnIcon(glyph, col, 42); Grid.SetColumn(ic, 1); g.Children.Add(ic);
                    var tx = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(new TextBlock { Text = Path.GetFileName(f.FullPath), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var d = Caption($"{f.Modified:d MMM yyyy} ({CleanFmt.Ago(f.Modified)})  \u2022  {f.FullPath}"); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = max, Value = f.Size, Height = 4, CornerRadius = new CornerRadius(2), Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 2); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(f.Size), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 3); g.Children.Add(sz);
                    var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    var inf = SmIconButton("\uE946", "What happens if I delete this?");
                    inf.Click += async (_, _) => await ClnNote("What happens if you delete this?", SmWhatHappens(path, false));
                    btnRow.Children.Add(inf);
                    var sh = SmIconButton("\uE838", "Show in Explorer");
                    sh.Click += (_, _) => CleanShell.Reveal(path); btnRow.Children.Add(sh);
                    Grid.SetColumn(btnRow, 4); g.Children.Add(btnRow);
                    var card = SmCard(g, 16, new Thickness(12, 10, 12, 10));
                    if (!CanRecycle(f.FullPath)) card.Opacity = 0.6;
                    p.Children.Add(card);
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
