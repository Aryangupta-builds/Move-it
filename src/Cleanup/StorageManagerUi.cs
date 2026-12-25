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
    // a card like the ones on Clean junk files (JunkUi.cs): soft grey fill, radius 16, optional thin edge in the row colour
    static Border SmPanel(UIElement child, Windows.UI.Color? edge = null, Thickness? pad = null)
        => new() { CornerRadius = new CornerRadius(16), Padding = pad ?? new Thickness(16, 14, 16, 14), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 20),
                   BorderBrush = edge == null ? null : ClnBr(edge.Value, 60), BorderThickness = new Thickness(edge == null ? 0 : 1), Child = child };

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

    // "..." button with a small menu: keeps a row short (no squeezed row of four buttons) and still offers every action
    static Button SmMore(params (string glyph, string text, Action act)[] items)
    {
        var b = SmIconButton("\uE712", "More actions");
        var fly = new MiMenu();
        foreach (var (g, tx, act) in items)
        {
            var mi = new MenuFlyoutItem { Text = tx, Icon = new FontIcon { Glyph = g } };
            var a = act; mi.Click += (_, _) => { try { a(); } catch { } };
            fly.Items.Add(mi);
        }
        b.Flyout = fly;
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
            StackPanel list = null!;   // result rows: the only part of the result page that scrolls
            StackPanel pinned = null!; // buttons at the bottom of the left column: always in view, never scrolled away
            bool junkStarted = false;  // the junk look-up starts with the first scan (not before the person chose a drive)

            // detailed report card (kept across redraws of the result page)
            CancellationTokenSource? repCts = null; bool repPicking = false, repShown = false;
            var repTitle = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var repBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, CornerRadius = new CornerRadius(3) };
            var repText = Caption("");
            var repBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var repBody = new StackPanel { Spacing = 10 };
            repBody.Children.Add(repTitle); repBody.Children.Add(repBar); repBody.Children.Add(repText); repBody.Children.Add(repBtns);
            var repCard = SmPanel(repBody, StepAnim.Blue);
            StackPanel? repHost = null; Button? exportBtn = null;

            var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void Show(UIElement c) { ToolBody.MaxWidth = c is Grid { Tag: "wide" } ? 1400 : 1000; FitBody(ToolScroll, ToolBody); stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = c }; }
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

            // ---------- junk card: only the safe caches (same list as the automatic clean). Press twice to remove. ----------
            List<CleanJob>? junk = null; bool junkBusy = true, junkSure = false; string junkNote = "";
            var junkBody = new StackPanel { Spacing = 8 };
            var junkCard = SmPanel(junkBody, StepAnim.Green);
            StackPanel? junkHost = null;
            void JunkDraw()
            {
                junkBody.Children.Clear(); Button? junkGo = null;
                long size = junk?.Sum(j => j.Items.Sum(i => i.Size)) ?? 0;
                junkBody.Children.Add(new TextBlock { Text = junkBusy ? (junk == null ? "Looking for junk files..." : "Removing junk files...") : size > 0 ? $"{CleanFmt.Bytes(size)} of junk can be removed" : "No safe junk found", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                if (junkBusy) junkBody.Children.Add(new ProgressBar { IsIndeterminate = true });
                if (junkNote != "") junkBody.Children.Add(Caption(junkNote));
                if (!junkBusy && size > 0)
                {
                    junkBody.Children.Add(Caption("Temporary files, app and browser caches and crash reports. They are deleted for good; apps make them again when needed. Downloads and the Recycle Bin are not touched."));
                    junkGo = new Button { Content = junkSure ? $"Press again to remove {CleanFmt.Bytes(size)}" : "Remove junk", HorizontalAlignment = HorizontalAlignment.Stretch };
                    ToolStyle(junkGo, true); junkGo.Click += async (_, _) => await JunkRemove();
                }
                var all = new Button { Content = "Review all junk", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(all);
                all.Click += (_, _) => OpenUtil(JunkClean_Click);
                if (junkGo == null) junkBody.Children.Add(all);
                else
                {
                    // Remove junk and Review all junk share one row: the card stays short so the left column needs no scrolling
                    var jr = new Grid { ColumnSpacing = 8 };
                    jr.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar }); jr.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    Grid.SetColumn(all, 1); jr.Children.Add(junkGo); jr.Children.Add(all); junkBody.Children.Add(jr);
                }
            }
            async Task JunkScan()
            {
                junk = null; junkBusy = true; JunkDraw();
                var tok = cts.Token;
                try { junk = await Task.Run(() => CleanRunner.SafeJobs(tok)); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { junk = new(); junkNote = "Junk scan problem: " + Plain.Why(ex); }
                junkBusy = false; if (!tok.IsCancellationRequested) JunkDraw();
            }
            async Task JunkRemove()
            {
                if (junkBusy || junk == null || junk.Count == 0) return;
                if (!junkSure) { junkSure = true; JunkDraw(); return; }
                junkSure = false; junkBusy = true; junkNote = ""; JunkDraw();
                var jobs = junk; var tok = cts.Token;
                try
                {
                    var r = await Task.Run(() => CleanRunner.Run(jobs, null, false, tok));
                    if (r.Freed > 0) { cfg.JunkFreedTotal += r.Freed; SaveSettings(); }
                    junkNote = $"Freed {CleanFmt.Bytes(r.Freed)}. Files in use were skipped.";
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { junkNote = "Could not finish: " + Plain.Why(ex); }
                if (tok.IsCancellationRequested) return;
                await JunkScan();
                if (tree != null && !busy) { ReadDrive(rootPath); stale = true; Results(); }
            }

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
                if (!junkStarted) { junkStarted = true; _ = JunkScan(); }
                var mine = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); run = mine; var tok = mine.Token;
                var sc = new SpaceScanner(); scanner = sc;
                var sv = new ScanView(); sv.Totals.Text = CleanFmt.Bytes(0); sv.Now.Text = "Starting...";
                var p = Page(460);
                p.Children.Add(Title("Measuring folders")); p.Children.Add(sv);
                var pc = Caption(path); pc.TextAlignment = TextAlignment.Center; p.Children.Add(pc);
                var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel); cancel.Click += (_, _) => mine.Cancel(); p.Children.Add(cancel);
                p.VerticalAlignment = VerticalAlignment.Center;
                var middle = new Grid(); middle.Children.Add(p); FillToolHeight(middle);
                Show(middle);
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                t.Tick += (_, _) => { sv.Totals.Text = CleanFmt.Bytes(sc.Bytes); sv.Now.Text = $"{sc.Files:N0} files looked at"; };
                timer = t; t.Start();
                SpaceNode? node = null; string? err = null;
                try { node = await Task.Run(() => sc.Scan(path, tok)); }
                catch (Exception ex) { if (!tok.IsCancellationRequested) err = Plain.Why(ex); }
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
                        var t0 = tree!; var bf = big.ToList(); var devName = DeviceName; bool brand = cfg.BrandingOn;
                        await Task.Run(() => XlsxReport.Write(f.Path, t0, rootPath, bf, tot, fr, DateTime.Now, devName, brand));
                    }
                    else
                    {
                        var text = SpaceReport.Build(tree!, rootPath, big, tot, fr, DateTime.Now);
                        await File.WriteAllTextAsync(f.Path, text);
                    }
                    await ClnNote("Report saved", f.Path);
                }
                catch (Exception ex) { await ClnNote("Report problem", Plain.Why(ex)); }
            }

            // the detailed report walks the disk again. It runs inside a card in the left column (no pop-up), so the page stays usable.
            void RepSync()
            {
                repCard.Visibility = repShown ? Visibility.Visible : Visibility.Collapsed;
                if (exportBtn != null) exportBtn.Visibility = repShown ? Visibility.Collapsed : Visibility.Visible;
            }
            Button RepButton(string text, Action go, bool accent = false)
            {
                var b = new Button { Content = text }; ToolStyle(b, accent); b.MinHeight = 36; b.Click += (_, _) => go(); return b;
            }
            void RepClose() { repShown = false; RepSync(); }
            void RepEnd(string title, string text, string? file)
            {
                repTitle.Text = title; repText.Text = text; repBar.Visibility = Visibility.Collapsed; repBar.IsIndeterminate = false;
                repBtns.Children.Clear();
                if (file != null) repBtns.Children.Add(RepButton("Open folder", () => CleanShell.Reveal(file), true));
                repBtns.Children.Add(RepButton("Done", RepClose));
            }

            async Task ExportDetailed()
            {
                if (busy || repCts != null || repPicking) return;
                string? file = null;
                try
                {
                    repPicking = true;
                    var pk = Init(new FileSavePicker()); pk.SuggestedFileName = $"MoveIt detailed report {DateTime.Now:yyyy-MM-dd}";
                    pk.FileTypeChoices.Add("AI-ready report (Markdown)", new List<string> { ".md" });
                    pk.FileTypeChoices.Add("Text file", new List<string> { ".txt" });
                    var f = await pk.PickSaveFileAsync();
                    repPicking = false;
                    if (f == null || string.IsNullOrEmpty(f.Path) || cts.IsCancellationRequested) return;
                    file = f.Path;
                    long? tot = hasDrive ? driveTotal : (long?)null, fr = hasDrive ? driveFree : (long?)null;
                    var path = rootPath;

                    // folders found by the scan = the expected total for the percent
                    int total = 0; var todo = new Stack<SpaceNode>(); if (tree != null) todo.Push(tree);
                    while (todo.Count > 0) { var n = todo.Pop(); total++; foreach (var c in n.Children) todo.Push(c); }

                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    repCts = stop; var tok = stop.Token;
                    repTitle.Text = $"Making the detailed report ({path})";
                    repText.Text = "Reading folders...";
                    repBar.Visibility = Visibility.Visible; repBar.IsIndeterminate = true; repBar.Value = 0;
                    repBtns.Children.Clear(); repBtns.Children.Add(RepButton("Cancel", () => { try { stop.Cancel(); } catch { } }));
                    repShown = true; RepSync();

                    void Progress(int n) => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (repCts != stop) return;
                        bool known = total >= 200 && n <= total;   // otherwise the percent would be a bad guess
                        repBar.IsIndeterminate = !known;
                        double pct = known ? Math.Min(99, n * 100.0 / total) : 0;
                        repBar.Value = pct;
                        repText.Text = known ? $"{pct:0}%  \u2022  {n:N0} folders read" : $"{n:N0} folders read";
                    });
                    await Task.Run(async () =>
                    {
                        var text = DetailedReport.Build(path, tot, fr, DateTime.Now, Progress, tok);
                        await File.WriteAllTextAsync(file, text, tok);
                    });
                    repCts = null;
                    if (cts.IsCancellationRequested) return;
                    RepEnd("Report ready", Path.GetFileName(file) + "\nIt contains your file and folder names. Share it only with an AI or person you trust.", file);
                }
                catch (OperationCanceledException)
                {
                    repCts = null;
                    try { if (file != null && new FileInfo(file) is { Exists: true, Length: 0 }) File.Delete(file); } catch { }
                    RepClose();
                }
                catch (Exception ex)
                {
                    repCts = null; repPicking = false;
                    if (cts.IsCancellationRequested) return;
                    repShown = true; RepEnd("Report failed", Plain.Why(ex), null); RepSync();
                }
            }

            // ---------- Organize folder dashboard of the scanned drive (button above "Export report") ----------
            // an in-page view, so the scan result stays and "Back" returns to it at once (no new scan)
            void OrganizeDash()
            {
                var dash = BuildOrganizeDashboard(rootPath, folder => { organizeStart = folder; OpenUtil(FolderTools_Click); });
                var back = new Button { Content = "Back to the space map", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(back);
                back.Click += (_, _) => Results();
                dash.Children.Add(back);
                Show(dash);
            }

            // ---------- 3: result ----------
            // Same layout as Clean junk files (JunkUi.cs): LEFT = the drive, the numbers and the buttons that matter (always together), RIGHT = tabs and the list.
            // One column below 860 px. Everything wraps or trims, nothing scrolls sideways.
            void Results()
            {
                var t = tree!; var sc = scanner!;
                var left = new StackPanel { Spacing = 10 };
                pinned = new StackPanel { Spacing = 8 };   // Organize / Export / Rescan / Another drive: pinned under the scrolling part
                var p = new StackPanel { Spacing = 10 };   // fixed head of the right side: tabs, path, usage bar
                list = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 14, 12) };

                // summary: the drive as a ring (or the folder total) next to its numbers
                {
                    var hero = ClnCols(ClnAuto, ClnStar); hero.ColumnSpacing = 16;
                    var mid = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    if (hasDrive)
                    {
                        hero.Children.Add(SmRing(driveTotal, driveFree, 68));
                        var (stText, stCol) = SmDriveState(driveTotal, driveFree);
                        var head = ClnCols(ClnAuto, ClnAuto); head.ColumnSpacing = 10;
                        head.Children.Add(new TextBlock { Text = rootPath.TrimEnd('\\'), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                        var chip = SmChip(stText, stCol); Grid.SetColumn(chip, 1); head.Children.Add(chip);
                        mid.Children.Add(head);
                        mid.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(driveFree)} free of {CleanFmt.Bytes(driveTotal)}", TextWrapping = TextWrapping.Wrap });
                        if (driveTotal > 0 && (double)(driveTotal - driveFree) / driveTotal >= .9) { var warn = Caption("This drive is almost full. Cleaning now will help."); warn.Foreground = ClnBr(StepAnim.Red); mid.Children.Add(warn); }
                    }
                    else
                    {
                        hero.Children.Add(ClnIcon("\uE8B7", StepAnim.Blue, 64));
                        mid.Children.Add(new TextBlock { Text = t.Name, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                        mid.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(t.Size)} in this folder" });
                    }
                    Grid.SetColumn(mid, 1); hero.Children.Add(mid);
                    left.Children.Add(SmPanel(hero, null, new Thickness(16, 10, 16, 10)));
                }

                junkHost?.Children.Remove(junkCard); left.Children.Add(junkCard); junkHost = left;

                left.Children.Add(StepAnim.TileRow(
                    StepAnim.Tile(sc.Files.ToString("N0"), "Files measured", StepAnim.Blue, "\uE8A5"),
                    StepAnim.Tile(CleanFmt.Bytes(t.Size), "Found in total", StepAnim.Violet, "\uEDA2"),
                    StepAnim.Tile(CleanFmt.Bytes(old.Sum(x => x.Size)), "In old files (listed)", StepAnim.Amber, "\uE823")));
                if (sc.Unreadable > 0) left.Children.Add(Caption($"{sc.Unreadable:N0} folders could not be opened (system places or no permission). They are not counted."));
                if (stale) left.Children.Add(Caption("Files were removed. Folder sizes are from the scan. Press Rescan for fresh numbers."));

                // tabs: one pill, the chosen part is filled with the accent colour (same height and button style as the rest of the cleanup screens)
                var segHost = new Border { CornerRadius = new CornerRadius(22), Padding = new Thickness(4), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 30) };
                var seg = new Grid { ColumnSpacing = 4 };
                var names = new[] { "Folders", $"Big files ({big.Count})", $"Old files ({old.Count})" };
                for (int i = 0; i < names.Length; i++)
                {
                    seg.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                    var ix = i; var b = new Button { Content = names[i], HorizontalAlignment = HorizontalAlignment.Stretch };
                    if (i == viewIx) { b.Style = (Style)Application.Current.Resources["MiPrimaryButton"]; b.MinHeight = 36; }
                    else { ToolStyle(b); b.Background = ClnBr(Microsoft.UI.Colors.Transparent, 0); b.BorderThickness = new Thickness(0); b.MinHeight = 36; }
                    b.CornerRadius = new CornerRadius(18);
                    b.Click += (_, _) => { viewIx = ix; sure = false; Results(); };
                    Grid.SetColumn(b, i); seg.Children.Add(b);
                }
                segHost.Child = seg; p.Children.Add(segHost);

                if (viewIx == 0) FoldersView(p); else FilesView(p, left, viewIx == 1 ? big : old, viewIx == 2);

                // the three actions, full width in the left column like "Scan again" on Clean junk files
                Button Act(string text, string glyph, Func<Task> go, bool accent = false)
                {
                    var b = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; ToolStyle(b, accent);
                    var cc = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
                    cc.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 }); cc.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
                    b.Content = cc; b.Click += async (_, _) => await go();
                    return b;
                }
                var export = Act("Export report", "\uE74E", () => Task.CompletedTask);
                var choose = new MiMenu { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
                var brief = new MenuFlyoutItem { Text = "Summary report (Excel or text)" }; brief.Click += async (_, _) => await Export();
                var full = new MenuFlyoutItem { Text = "Detailed report (for AI)" }; full.Click += async (_, _) => await ExportDetailed();
                choose.Items.Add(brief); choose.Items.Add(full); export.Flyout = choose;
                repHost?.Children.Remove(repCard); pinned.Children.Insert(0, repCard); repHost = pinned;
                var org = Act("Organize folders", "\uE8B7", () => { OrganizeDash(); return Task.CompletedTask; });
                var one = new Grid { ColumnSpacing = 8 };   // Organize folders + Export report share a row, Rescan + Another drive the next: the buttons take little height
                one.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar }); one.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                Grid.SetColumn(export, 1); one.Children.Add(org); one.Children.Add(export);
                pinned.Children.Add(one);
                exportBtn = export; RepSync();
                var two = new Grid { ColumnSpacing = 8 };
                two.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar }); two.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                var rs = Act("Rescan", "\uE72C", () => Scan(rootPath)); var ad = Act("Another drive", "\uEDA2", () => { Start(); return Task.CompletedTask; });
                Grid.SetColumn(ad, 1); two.Children.Add(rs); two.Children.Add(ad);
                pinned.Children.Add(two);

                var leftScroll = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };   // everything fits a 16:9 window; the bar is hidden even if a very small window must scroll
                var leftCol = new Grid { RowSpacing = 10 };   // the scrolling part takes what is left, the buttons below it are never cut off
                leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); leftCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(pinned, 1); leftCol.Children.Add(leftScroll); leftCol.Children.Add(pinned);
                var right = new Grid { RowSpacing = 10 };
                right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var listScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
                Grid.SetRow(listScroll, 1); right.Children.Add(p); right.Children.Add(listScroll);
                var wrap = new Grid { Tag = "wide", ColumnSpacing = 28, RowSpacing = 18, Padding = new Thickness(0, 6, 0, 0) };
                wrap.ChildrenTransitions = new TransitionCollection { new EntranceThemeTransition { FromVerticalOffset = 18 } };   // the page eases in
                wrap.Children.Add(leftCol); wrap.Children.Add(right);
                bool? narrowS = null;
                void Arrange()
                {
                    double w = Math.Max(320, ToolScroll.ActualWidth - 48), h = ToolScroll.ActualHeight;
                    bool nw = w < 860 || h < 560;   // small window: one column, the whole page scrolls so nothing is cut off
                    wrap.Height = nw ? double.NaN : h - 96;   // 96 = page title and margins
                    if (narrowS == nw) return;
                    narrowS = nw;
                    wrap.ColumnDefinitions.Clear(); wrap.RowDefinitions.Clear();
                    if (nw)
                    {
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                        wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        Grid.SetRow(leftCol, 0); Grid.SetRow(right, 1); Grid.SetColumn(right, 0);
                    }
                    else
                    {
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
                        Grid.SetRow(leftCol, 0); Grid.SetRow(right, 0); Grid.SetColumn(right, 1);
                    }
                }
                SizeChangedEventHandler resized = (_, _) => Arrange();
                wrap.Loaded += (_, _) => { ToolScroll.SizeChanged -= resized; ToolScroll.SizeChanged += resized; Arrange(); };
                wrap.Unloaded += (_, _) => ToolScroll.SizeChanged -= resized;
                Arrange();
                Show(wrap);
            }

            // ---------- 3a: folders ----------
            void FoldersView(StackPanel p)
            {
                var node = cur!;
                long parent = Math.Max(1, node.Size);

                // Up + the last three folders of the path (no sideways scrolling; a long path is shortened with "...")
                var nav = ClnCols(ClnAuto, ClnStar);
                var up = SmIconButton("\uE74A", "Up one folder"); up.IsEnabled = node.Parent != null;
                up.Click += (_, _) => { if (node.Parent != null) { cur = node.Parent; Results(); } };
                nav.Children.Add(up);
                var chain = new List<SpaceNode>(); for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);
                var crumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                int first = Math.Max(0, chain.Count - 3);
                if (first > 0) { var ell = new HyperlinkButton { Content = "...", Padding = new Thickness(6, 2, 6, 2) }; var target = chain[first - 1]; ell.Click += (_, _) => { cur = target; Results(); }; crumbs.Children.Add(ell); }
                for (int i = first; i < chain.Count; i++)
                {
                    var c = chain[i];
                    if (i > first || first > 0) crumbs.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
                    if (i == chain.Count - 1) crumbs.Children.Add(new TextBlock { Text = c.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0), MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis });
                    else { var hb = new HyperlinkButton { Content = new TextBlock { Text = c.Name, MaxWidth = 90, TextTrimming = TextTrimming.CharacterEllipsis }, Padding = new Thickness(6, 2, 6, 2) }; hb.Click += (_, _) => { cur = c; Results(); }; crumbs.Children.Add(hb); }
                }
                Grid.SetColumn(crumbs, 1); nav.Children.Add(crumbs);
                p.Children.Add(nav);
                var loc = Caption($"{CleanFmt.Bytes(node.Size)} in {node.FullPath}"); loc.TextWrapping = TextWrapping.NoWrap; loc.TextTrimming = TextTrimming.CharacterEllipsis; p.Children.Add(loc);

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

                // one row (card like on Clean junk files): coloured icon, name + share, detail, size bar | size | Open + "..." menu
                FrameworkElement Row(string glyph, Windows.UI.Color col, string name, string detail, long size, string? path, SpaceNode? open, string? pct = null, bool wrapDetail = false)
                {
                    var g = ClnCols(ClnAuto, ClnStar, ClnAuto, ClnAuto); g.ColumnSpacing = 14;
                    g.Children.Add(ClnIcon(glyph, col, 44));
                    var tx = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                    var nm = ClnCols(ClnStar, ClnAuto); nm.ColumnSpacing = 8;
                    nm.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                    if (pct != null) { var chip = SmChip(pct, col); Grid.SetColumn(chip, 1); nm.Children.Add(chip); }
                    tx.Children.Add(nm);
                    var d = Caption(detail); if (!wrapDetail) { d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; } tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = parent, Value = Math.Min(size, parent), Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 4, 0, 0), Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 1); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(size), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Right }; Grid.SetColumn(sz, 2); g.Children.Add(sz);
                    var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    if (open != null) { var ob = new Button { Content = "Open" }; ToolStyle(ob, true); ob.MinHeight = 36; ob.Padding = new Thickness(16, 4, 16, 4); ob.Click += (_, _) => { cur = open; Results(); }; btns.Children.Add(ob); }
                    var infoPath = path ?? name; var infoFolder = open != null || glyph == "\uE8B7";
                    Action info = async () => await ClnNote("What happens if you delete this?", SmWhatHappens(infoPath, infoFolder));
                    var items = new List<(string, string, Action)> { ("\uE946", "What happens if I delete this?", info) };
                    if (path != null)
                    {
                        var pp = path;
                        items.Add(("\uE838", "Show in Explorer", () => CleanShell.Reveal(pp)));
                        items.Add(("\uE8C8", "Copy path", () => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(pp); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); }));
                    }
                    if (path != null && Directory.Exists(path) && !FolderNotAllowed(path))
                    {
                        var folderPath = path;
                        items.Add(("\uE8B7", "Organize this folder", () => { organizeStart = folderPath; OpenUtil(FolderTools_Click); }));
                    }
                    btns.Children.Add(SmMore(items.ToArray()));
                    Grid.SetColumn(btns, 3); g.Children.Add(btns);
                    return SmPanel(g, col);
                }
                string Pct(long size) { double v = size * 100.0 / parent; return v < 1 ? "<1%" : $"{v:0}%"; }

                const int MaxRows = 80;
                for (int i = 0; i < kids.Count && i < MaxRows; i++)
                {
                    var c = kids[i]; var col = i < SpacePalette.Length ? SpacePalette[i] : ClnGrey;
                    string sub = c.Children.Count > 0 ? $"{c.Children.Count:N0} folders inside" : "of this folder";
                    list.Children.Add(Row("\uE8B7", col, c.Name, sub, c.Size, c.FullPath, c.Children.Count > 0 ? c : null, Pct(c.Size)));
                }
                if (kids.Count > MaxRows) list.Children.Add(Caption($"{kids.Count - MaxRows:N0} smaller folders are not shown."));
                if (node.FileCount > 0)
                    list.Children.Add(Row("\uE8A5", ClnGrey, $"Files in this folder ({node.FileCount:N0})", "Files sitting directly here", node.FileBytes, node.FullPath, null, Pct(node.FileBytes)));
                if (node == tree && hasDrive && IsDriveRoot(rootPath))
                {
                    long locked = (driveTotal - driveFree) - tree!.Size;
                    if (locked > 1024L * 1024 * 1024)
                    {
                        list.Children.Add(Row("\uE72E", ClnGrey, "Locked system files", "Windows keeps these closed: paging file, hibernation file, restore points, System Volume Information. Move It cannot read them.", locked, null, null, null, true));
                        list.Children.Add(Caption("To get back the hibernation file, use Clean junk files. The rest is managed by Windows (Settings > System > Storage)."));
                    }
                }
                if (kids.Count == 0 && node.FileCount == 0) list.Children.Add(Caption("This folder is empty."));
            }

            // ---------- 3b: big files / old files ----------
            // the list is on the right; the tick summary and the Recycle Bin button are in the left column so they stay in view (like "Clean" on Clean junk files)
            void FilesView(StackPanel p, StackPanel left, List<SpaceFile> src, bool isOld)
            {
                p.Children.Add(Caption(isOld
                    ? "Files over 20 MB that were not changed for a year. Only you know if you still need them. Ticked files go to the Recycle Bin, not away for good."
                    : "The biggest files found (over 50 MB). Ticked files go to the Recycle Bin, not away for good."));
                p.Children.Add(Caption("Greyed files are protected here (Windows, Program Files, AppData, network or removable drives)."));

                var sum = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 14, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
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
                    var ic = ClnIcon(glyph, col, 44); Grid.SetColumn(ic, 1); g.Children.Add(ic);
                    var tx = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(new TextBlock { Text = Path.GetFileName(f.FullPath), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    var d = Caption($"{f.Modified:d MMM yyyy} ({CleanFmt.Ago(f.Modified)})  \u2022  {f.FullPath}"); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(d);
                    tx.Children.Add(new ProgressBar { Minimum = 0, Maximum = max, Value = f.Size, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 4, 0, 0), Foreground = ClnBr(col) });
                    Grid.SetColumn(tx, 2); g.Children.Add(tx);
                    var sz = new TextBlock { Text = CleanFmt.Bytes(f.Size), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Right }; Grid.SetColumn(sz, 3); g.Children.Add(sz);
                    Action info = async () => await ClnNote("What happens if you delete this?", SmWhatHappens(path, false));
                    var more = SmMore(("\uE946", "What happens if I delete this?", info), ("\uE838", "Show in Explorer", () => CleanShell.Reveal(path)));
                    Grid.SetColumn(more, 4); g.Children.Add(more);
                    var card = SmPanel(g, col);
                    if (!CanRecycle(f.FullPath)) card.Opacity = 0.6;
                    list.Children.Add(card);
                }
                if (src.Count == 0) list.Children.Add(Caption("Nothing to show here."));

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
                pinned.Children.Add(sum); pinned.Children.Add(recycle); Sum();
            }

            await ShowToolPage("Storage manager", stage, () => Start(), () => { cts.Cancel(); timer?.Stop(); });   // the person chooses the drive first; nothing is scanned before that
        }
        finally { cts.Cancel(); timer?.Stop(); dialogOpen = false; }
    }
}
