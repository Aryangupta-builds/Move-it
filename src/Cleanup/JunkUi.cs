using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Settings > "Clean junk files". ONE scan of many well-known places, split in two tiers:
//   SAFE      caches and leftovers that apps rebuild by themselves (ticked by default)
//   YOUR CALL old installers, big old downloads, unplayed games, uninstalled-app folders, Windows.old, hibernation file (never ticked, always asked)
// Nothing personal is listed except in "your call", and there every file is shown by name so the user decides. Files in use are skipped, never forced.
// The engine is in CleanSafe.cs / CleanFinders.cs / CleanScan.cs. Look and feel: see design.md (SAFE green, YOUR CALL amber, tiles, drive bar, cards).
public sealed partial class MainWindow
{
    void Junk_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.SkipJunk = JunkSkipSwitch.IsOn; JunkRules.Skip = cfg.SkipJunk; SaveSettings();
    }

    // ---- small shared UI helpers for the two cleanup screens (Cln prefix: never clash with older members) ----
    static SolidColorBrush ClnBr(Windows.UI.Color c, byte a = 255) => new(Windows.UI.Color.FromArgb(a, c.R, c.G, c.B));
    static readonly Windows.UI.Color ClnGrey = Windows.UI.Color.FromArgb(255, 120, 130, 150);
    static readonly GridLength ClnAuto = GridLength.Auto;
    static readonly GridLength ClnStar = new GridLength(1, GridUnitType.Star);

    static Border ClnIcon(string glyph, Windows.UI.Color col, double size = 38) =>
        new() { Width = size, Height = size, CornerRadius = new CornerRadius(10), Background = ClnBr(col), VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = glyph, FontSize = size * 0.45, Foreground = ClnBr(Microsoft.UI.Colors.White) } };

    static Grid ClnCols(params GridLength[] widths)
    {
        var g = new Grid { ColumnSpacing = 12 };
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    // a drive as a bar: "C: 120 GB free of 476 GB" (blue, amber from 75% used, red from 90%)
    static FrameworkElement ClnDriveBar(string title, long total, long free)
    {
        long used = Math.Max(0, total - free); double f = total > 0 ? (double)used / total : 0;
        var col = f >= .9 ? StepAnim.Red : f >= .75 ? StepAnim.Amber : StepAnim.Blue;
        var sp = new StackPanel { Spacing = 8, Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(16), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 20) };
        var top = ClnCols(ClnStar, ClnAuto);
        top.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var r = new TextBlock { Text = $"{CleanFmt.Bytes(free)} free of {CleanFmt.Bytes(total)}" }; Grid.SetColumn(r, 1); top.Children.Add(r);
        sp.Children.Add(top);
        sp.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = f * 100, Height = 8, CornerRadius = new CornerRadius(4), Foreground = ClnBr(col) });
        if (f >= .9) sp.Children.Add(new TextBlock { Text = "This drive is almost full. Cleaning now will help.", FontSize = 12, Foreground = ClnBr(StepAnim.Red), TextWrapping = TextWrapping.Wrap });
        else sp.Children.Add(new TextBlock { Text = $"{CleanFmt.Bytes(used)} used", Style = (Style)Application.Current.Resources["MiCaption"] });
        return sp;
    }

    // a message on a tool page (plain Msg() shows nothing while a tool page is open)
    async Task ClnNote(string title, string text) { await AskOnToolPage(title, text, "OK", "Close"); }

    async void JunkClean_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var cts = new CancellationTokenSource();               // the page: cancelled when the page is closed
        CancellationTokenSource? run = null;                   // one scan / one clean: cancelled by Cancel / Stop
        try
        {
            var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void Show(UIElement c) { stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = c }; }
            StackPanel Page(double max = 680) => new() { Spacing = 14, MaxWidth = max, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };
            TextBlock Title(string t) => new() { Text = t, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            CancellationToken NewRun() { run = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); return run.Token; }

            var cats = new List<CleanupCategory>();
            var picked = new HashSet<CleanupItem>();
            bool busy = false, sure = false;
            DriveInfo? drive = null; try { drive = new DriveInfo(CleanEnv.SystemRoot); } catch { }

            static bool CanSelect(CleanupCategory c) => !c.Blocked && c.Size > 0 && (c.Action == CleanAction.Delete || c.Action == CleanAction.EmptyRecycleBin);

            // a calm page for "stopped" with a way to start again
            void Idle(string text)
            {
                var p = Page(460);
                p.Children.Add(Title(text));
                var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += async (_, _) => await ScanAll(); p.Children.Add(again);
                Show(p);
            }

            // ---------- 1: scan ----------
            async Task ScanAll()
            {
                if (busy) return;
                busy = true; sure = false; picked.Clear(); cats.Clear();
                var tok = NewRun(); var mine = run;
                var sv = new ScanView(); sv.Totals.Text = CleanFmt.Bytes(0); sv.Now.Text = "Starting...";
                var p = Page(460);
                p.Children.Add(Title("Looking for space to free")); p.Children.Add(sv);
                var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel); cancel.Click += (_, _) => mine?.Cancel(); p.Children.Add(cancel);
                Show(p);
                var q = DispatcherQueue; var results = new List<CleanupCategory>(); string? err = null;
                try
                {
                    await Task.Run(() =>
                    {
                        var ctx = new CleanScanContext { IsAdmin = CleanAdmin.IsElevated, Token = tok };
                        long found = 0;
                        foreach (var step in CleanScanner.Steps)
                        {
                            tok.ThrowIfCancellationRequested();
                            var title = step.Title; q.TryEnqueue(() => sv.Now.Text = "Checking " + title.ToLowerInvariant() + "...");
                            CleanupCategory? cat = null;
                            try { cat = step.Run(ctx); } catch (OperationCanceledException) { throw; } catch { }
                            if (cat == null) continue;
                            results.Add(cat);
                            if (cat.Safety == CleanSafety.Safe && !cat.Blocked) { found += cat.Size; var f = found; q.TryEnqueue(() => sv.Totals.Text = CleanFmt.Bytes(f)); }
                        }
                    });
                }
                catch (OperationCanceledException) { busy = false; if (!cts.IsCancellationRequested) Idle("Scan stopped"); return; }
                catch (Exception ex) { err = ex.Message; }
                busy = false;
                if (cts.IsCancellationRequested) return;
                if (err != null) await ClnNote("Scan problem", err);
                // safe tier first (scan order), then "your call" biggest first. Empty ones are hidden, except the one that needs admin.
                var shown = results.Where(c => c.Size > 0 || c.Blocked).ToList();
                cats.AddRange(shown.Where(c => c.Safety == CleanSafety.Safe));
                cats.AddRange(shown.Where(c => c.Safety == CleanSafety.Review && !c.Blocked).OrderByDescending(c => c.Size));
                foreach (var c in cats) if (c.SelectedByDefault && CanSelect(c)) foreach (var i in c.Items) picked.Add(i);
                Results();
            }

            // ---------- 2: results ----------
            void Results()
            {
                // two columns on a wide window: LEFT = summary + the Clean button (always in view, no scrolling), RIGHT = what was found. One column when narrow.
                var left = new StackPanel { Spacing = 14 };
                var p = new StackPanel { Spacing = 10 };
                long safeTotal = cats.Where(c => c.Safety == CleanSafety.Safe && !c.Blocked).Sum(c => c.Size);
                long reviewTotal = cats.Where(c => c.Safety == CleanSafety.Review).Sum(c => c.Size);
                left.Children.Add(StepAnim.TileRow(
                    StepAnim.Tile(CleanFmt.Bytes(safeTotal), "Safe to clean", StepAnim.Green, "\uE73E"),
                    StepAnim.Tile(CleanFmt.Bytes(reviewTotal), "Your call", StepAnim.Amber, "\uE7BA"),
                    StepAnim.Tile(CleanFmt.Bytes(cfg.JunkFreedTotal), "Freed so far", StepAnim.Blue, "\uE74D")));
                try { if (drive != null && drive.IsReady) left.Children.Add(ClnDriveBar($"This laptop ({CleanEnv.SystemRoot.TrimEnd('\\')})", drive.TotalSize, drive.AvailableFreeSpace)); } catch { }
                left.Children.Add(Caption("Safe items are ticked: apps and Windows build them again by themselves. \"Your call\" items are never ticked, because only you know if you still need them. Files that are in use are skipped."));

                var sum = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 14 };
                var clean = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(clean, true);
                var syncers = new List<Action>();
                void Sum()
                {
                    sure = false;
                    long total = picked.Sum(i => i.Size);
                    sum.Text = picked.Count == 0 ? "Tick what you want to clean" : $"{picked.Count} item(s) ticked  •  {CleanFmt.Bytes(total)}";
                    clean.Content = total > 0 ? $"Clean {CleanFmt.Bytes(total)}" : "Clean";
                    clean.IsEnabled = !busy && picked.Count > 0;
                }

                long maxCat = cats.Where(k => !k.Blocked).Select(k => k.Size).DefaultIfEmpty(0).Max();
                FrameworkElement CatCard(CleanupCategory c)
                {
                    bool safe = c.Safety == CleanSafety.Safe;
                    var col = c.Blocked ? ClnGrey : safe ? StepAnim.Green : StepAnim.Amber;
                    var card = new StackPanel { Spacing = 8, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(12), Background = ClnBr(Windows.UI.Color.FromArgb(255, 128, 128, 128), 20), BorderBrush = ClnBr(col, 60), BorderThickness = new Thickness(1) };
                    var head = ClnCols(ClnAuto, ClnAuto, ClnStar, ClnAuto, ClnAuto);
                    var details = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };

                    CheckBox? catBox = null;
                    if (CanSelect(c))
                    {
                        catBox = new CheckBox { MinWidth = 0, IsThreeState = true, VerticalAlignment = VerticalAlignment.Center };
                        catBox.Click += (_, _) =>
                        {
                            bool all = c.Items.All(picked.Contains);
                            foreach (var it in c.Items) { if (all) picked.Remove(it); else picked.Add(it); }
                            foreach (var sy in syncers) sy();
                            Sum();
                        };
                        head.Children.Add(catBox);
                    }
                    var ic = ClnIcon(c.Glyph, col, 36); Grid.SetColumn(ic, 1); head.Children.Add(ic);
                    var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    titleRow.Children.Add(new TextBlock { Text = c.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    if (c.Blocked) titleRow.Children.Add(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center, Background = ClnBr(col, 40),
                        Child = new TextBlock { Text = c.Blocked ? "NEEDS ADMIN" : safe ? "SAFE" : "YOUR CALL", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ClnBr(col) } });
                    tx.Children.Add(titleRow); var about = Caption(c.Description); about.MaxLines = 1; about.TextTrimming = TextTrimming.CharacterEllipsis; ToolTipService.SetToolTip(about, c.Description); tx.Children.Add(about);
                    Grid.SetColumn(tx, 2); head.Children.Add(tx);
                    var size = new TextBlock { Text = c.Blocked ? "N/A" : CleanFmt.Bytes(c.Size), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(size, 3); head.Children.Add(size);

                    bool hasDetails = (c.ShowItems && c.Items.Count > 0) || c.Note != null || c.Action == CleanAction.OpenSettings || c.Action == CleanAction.TurnOffHibernation;
                    if (hasDetails)
                    {
                        var chev = new Button { Content = new FontIcon { Glyph = "\uE70D", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center }; ToolStyle(chev);
                        chev.Click += (_, _) => { bool open = details.Visibility != Visibility.Visible; details.Visibility = open ? Visibility.Visible : Visibility.Collapsed; ((FontIcon)chev.Content).Glyph = open ? "\uE70E" : "\uE70D"; };
                        Grid.SetColumn(chev, 4); head.Children.Add(chev);
                    }
                    card.Children.Add(head);

                    if (c.Note != null) details.Children.Add(Caption(c.Note));
                    if (c.Action == CleanAction.OpenSettings)
                    {
                        var ob = new Button { Content = "Open Windows Settings (Storage)" }; ToolStyle(ob); ob.Click += (_, _) => CleanShell.Open("ms-settings:storagesense"); details.Children.Add(ob);
                    }
                    if (c.Action == CleanAction.TurnOffHibernation)
                    {
                        var hb = new Button { Content = "Turn off hibernation" }; ToolStyle(hb);
                        hb.Click += async (_, _) =>
                        {
                            if (busy) return;
                            if (!await AskOnToolPage("Turn off hibernation?", "Windows asks for administrator permission once. Hibernate and Fast Startup stop working and the file is removed. You can turn it on again later with \"powercfg /hibernate on\".", "Turn off", "Cancel")) return;
                            hb.IsEnabled = false;
                            bool ok = await CleanHibernation.SetAsync(false);
                            if (!ok) { hb.IsEnabled = true; await ClnNote("Hibernation", "Nothing was changed (permission was not given, or Windows said no)."); return; }
                            await ScanAll();
                        };
                        details.Children.Add(hb);
                    }
                    if (c.ShowItems)
                    {
                        const int MaxVisible = 40;
                        var boxes = new Dictionary<CleanupItem, CheckBox>();
                        void AddRow(CleanupItem it)
                        {
                            var row = ClnCols(ClnAuto, ClnStar, ClnAuto, ClnAuto); row.Padding = new Thickness(4, 2, 0, 2);
                            if (CanSelect(c))
                            {
                                var cb = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsChecked = picked.Contains(it) };
                                cb.Click += (_, _) => { if (cb.IsChecked == true) picked.Add(it); else picked.Remove(it); foreach (var sy in syncers) sy(); Sum(); };
                                boxes[it] = cb; row.Children.Add(cb);
                            }
                            var nm = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                            nm.Children.Add(new TextBlock { Text = it.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                            if (!string.IsNullOrEmpty(it.Detail)) { var d = Caption(it.Detail); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; nm.Children.Add(d); }
                            Grid.SetColumn(nm, 1); row.Children.Add(nm);
                            var sz = new TextBlock { Text = CleanFmt.Bytes(it.Size), VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(sz, 2); row.Children.Add(sz);
                            if (c.Action == CleanAction.SteamUninstall && !string.IsNullOrEmpty(it.AppId))
                            {
                                var ub = new Button { Content = "Uninstall in Steam" }; ToolStyle(ub); var id = it.AppId; ub.Click += (_, _) => CleanShell.Open("steam://uninstall/" + id); Grid.SetColumn(ub, 3); row.Children.Add(ub);
                            }
                            else if (it.Paths.Count > 0 && !it.Paths[0].StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                            {
                                var sh = new Button { Content = new FontIcon { Glyph = "\uE8B7", FontSize = 13 } }; ToolStyle(sh); ToolTipService.SetToolTip(sh, "Show in Explorer");
                                var path = it.Paths[0]; sh.Click += (_, _) => CleanShell.Reveal(path); Grid.SetColumn(sh, 3); row.Children.Add(sh);
                            }
                            details.Children.Add(row);
                        }
                        foreach (var it in c.Items.Take(MaxVisible)) AddRow(it);
                        if (c.Items.Count > MaxVisible)
                        {
                            var more = new Button { Content = $"Show {c.Items.Count - MaxVisible} more" }; ToolStyle(more);
                            more.Click += (_, _) => { details.Children.Remove(more); foreach (var it in c.Items.Skip(MaxVisible)) AddRow(it); };
                            details.Children.Add(more);
                        }
                        syncers.Add(() => { foreach (var kv in boxes) kv.Value.IsChecked = picked.Contains(kv.Key); });
                    }
                    if (catBox != null)
                        syncers.Add(() => { int n = c.Items.Count(picked.Contains); catBox.IsChecked = n == 0 ? false : n == c.Items.Count ? true : (bool?)null; });
                    card.Children.Add(details);
                    return card;
                }

                if (cats.Count == 0) p.Children.Add(Caption("This laptop has nothing to clean in the places Move It checks."));
                bool sawReview = false, sawSafe = false;
                foreach (var c in cats)
                {
                    if (!sawSafe && c.Safety == CleanSafety.Safe) { sawSafe = true; p.Children.Add(ToolHead("Safe to clean")); }
                    if (!sawReview && c.Safety == CleanSafety.Review) { sawReview = true; p.Children.Add(ToolHead("Your call")); p.Children.Add(Caption("Move It cannot know if you still need these. Look at them and tick only what you are sure about.")); }
                    p.Children.Add(CatCard(c));
                }
                foreach (var sy in syncers) sy();

                if (sawReview)
                {
                    var rec = new ToggleSwitch { Header = "\"Your call\" files", OnContent = "Go to the Recycle Bin (you can get them back)", OffContent = "Deleted for good", IsOn = cfg.JunkRecycle, Margin = new Thickness(0, 6, 0, 0) };
                    rec.Toggled += (_, _) => { cfg.JunkRecycle = rec.IsOn; SaveSettings(); };
                    p.Children.Add(rec);
                }

                clean.Click += async (_, _) =>
                {
                    if (busy || picked.Count == 0) return;
                    var jobs = cats.Where(c => CanSelect(c)).Select(c => new CleanJob(c, c.Items.Where(picked.Contains).ToList())).Where(j => j.Items.Count > 0).ToList();
                    if (jobs.Count == 0) return;
                    var review = jobs.Where(j => j.Category.Safety == CleanSafety.Review).ToList();
                    bool toBin = cfg.JunkRecycle;
                    if (review.Count > 0)
                    {
                        int n = review.Sum(j => j.Items.Count); long bytes = review.Sum(j => j.Items.Sum(i => i.Size));
                        string what = $"You picked {n} {CleanFmt.Items(n)} from \"Your call\" ({CleanFmt.Bytes(bytes)}). ";
                        bool ok = toBin
                            ? await AskOnToolPage("Move these to the Recycle Bin?", what + "You can restore them from the Recycle Bin if you change your mind. The space comes back when you empty it.", "Move to Recycle Bin", "Cancel")
                            : await AskOnToolPage("Delete these for good?", what + "They are deleted permanently, not moved to the Recycle Bin. Make sure you do not need them.", "Delete for good", "Cancel");
                        if (!ok) return;
                    }
                    else if (!sure) { sure = true; clean.Content = $"Press again to clean {CleanFmt.Bytes(picked.Sum(i => i.Size))}"; return; }
                    await DoClean(jobs, toBin);
                };
                left.Children.Add(sum); left.Children.Add(clean); Sum();

                // automatic clean: ONLY the safe caches, about once a week, while Move It is running
                var auto = new ToggleSwitch { Header = "Clean automatically", OnContent = "On: about once a week, only temporary files, browser and app caches, crash reports", OffContent = "Off: clean only when you press the button", IsOn = cfg.AutoJunkOn, Margin = new Thickness(0, 10, 0, 0) };
                auto.Toggled += (_, _) => { cfg.AutoJunkOn = auto.IsOn; SaveSettings(); RefreshAutoSummary(); };
                left.Children.Add(auto);
                left.Children.Add(Caption("Automatic cleaning needs Move It to be running. It never empties the Recycle Bin and never touches your Downloads. You can pause everything in Automatic updates."));
                var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again); again.Click += async (_, _) => await ScanAll(); left.Children.Add(again);

                var wrap = new Grid { ColumnSpacing = 28, RowSpacing = 18, MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 6, 0, 24) };
                wrap.Children.Add(left); wrap.Children.Add(p);
                bool? narrowJ = null;
                void Arrange(double w)
                {
                    bool nw = w < 860;
                    if (narrowJ == nw) return;
                    narrowJ = nw;
                    wrap.ColumnDefinitions.Clear(); wrap.RowDefinitions.Clear();
                    if (nw)
                    {
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = ClnStar });
                        wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); wrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(p, 1); Grid.SetColumn(p, 0);
                    }
                    else
                    {
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
                        wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });
                        Grid.SetRow(left, 0); Grid.SetColumn(left, 0); Grid.SetRow(p, 0); Grid.SetColumn(p, 1);
                    }
                }
                Arrange(2000);
                wrap.SizeChanged += (_, ev) => Arrange(ev.NewSize.Width);
                Show(wrap);
            }

            // ---------- 3: cleaning ----------
            async Task DoClean(List<CleanJob> jobs, bool toBin)
            {
                busy = true;
                var tok = NewRun(); var mine = run;
                // one ring, one number, one line: what is being cleaned right now
                var ring = new ProgressRing { IsIndeterminate = false, Minimum = 0, Maximum = 100, Value = 0, Width = 180, Height = 180, Foreground = ClnBr(StepAnim.Green) };
                var pct = new TextBlock { Text = "0%", FontSize = 40, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var dial = new Grid { Width = 180, Height = 180, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) };
                dial.Children.Add(ring); dial.Children.Add(pct);
                var step = new TextBlock { Text = "Getting started...", HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
                var p = Page(460); p.Children.Add(Title("Cleaning")); p.Children.Add(dial); p.Children.Add(step);
                var stop = new Button { Content = "Stop", HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 140 }; ToolStyle(stop); stop.Click += (_, _) => mine?.Cancel(); p.Children.Add(stop);
                Show(p);
                CleanResult? r = null; string? err = null;
                try
                {
                    var prog = new Progress<(double Fraction, string Step)>(x => { ring.Value = Math.Clamp(x.Fraction, 0, 1) * 100; pct.Text = $"{ring.Value:0}%"; step.Text = x.Step; });
                    r = await Task.Run(() => CleanRunner.Run(jobs, prog, toBin, tok));
                }
                catch (OperationCanceledException) { busy = false; if (!cts.IsCancellationRequested) Idle("Cleaning stopped. What was already cleaned stays cleaned."); return; }
                catch (Exception ex) { err = ex.Message; }
                busy = false;
                if (cts.IsCancellationRequested) return;
                if (err != null) await ClnNote("Cleaning stopped", err);
                if (r != null && r.Freed > 0) { cfg.JunkFreedTotal += r.Freed; SaveSettings(); }
                Done(r);
            }

            // ---------- 4: done ----------
            void Done(CleanResult? r)
            {
                var p = Page(560);
                long freed = r?.Freed ?? 0;
                p.Children.Add(StepAnim.Badge(r != null));
                p.Children.Add(Title(r == null ? "Nothing was cleaned" : freed > 0 ? $"Freed {CleanFmt.Bytes(freed)}" : r.Recycled > 0 ? "Moved to the Recycle Bin" : "Nothing could be freed"));
                if (r != null)
                {
                    // a short receipt instead of three tiles
                    var receipt = new StackPanel { Spacing = 10 };
                    void Line(string label, string value)
                    {
                        var g = new Grid();
                        g.Children.Add(new TextBlock { Text = label, Opacity = 0.7 });
                        g.Children.Add(new TextBlock { Text = value, HorizontalAlignment = HorizontalAlignment.Right, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                        receipt.Children.Add(g);
                    }
                    Line("Space freed", CleanFmt.Bytes(freed));
                    Line("Files removed", r.Files.ToString("N0"));
                    if (r.Skipped > 0) Line("Left because in use", CleanFmt.Bytes(r.Skipped));
                    p.Children.Add(new Border { Padding = new Thickness(18), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Child = receipt });
                    if (r.Recycled > 0) p.Children.Add(Caption($"{CleanFmt.Bytes(r.Recycled)} went to the Recycle Bin. Empty it when you are sure, to get that space too."));
                    if (r.Skipped > 0) p.Children.Add(Caption("Files that an app is using right now are never forced. Close the app (a browser, for example) and clean again to get the rest."));
                }
                try { if (drive != null && drive.IsReady) p.Children.Add(ClnDriveBar($"This laptop ({CleanEnv.SystemRoot.TrimEnd('\\')}) now", drive.TotalSize, drive.AvailableFreeSpace)); } catch { }
                var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += async (_, _) => await ScanAll(); p.Children.Add(again);
                Show(p);
            }

            await ShowToolPage("Clean junk files", stage, () => { _ = ScanAll(); }, () => cts.Cancel());
        }
        finally { cts.Cancel(); dialogOpen = false; }
    }
}
