using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace MoveIt;

// Settings > "Auto updater for drivers". Two parts:
//  1. "Set up my graphics card and accessories": finds NVIDIA / Intel / AMD graphics and keyboard / mouse / headset brands, then goes step by step:
//     download the maker's app (winget), install it, the last clicks inside the maker's app, and keeping it up to date (DriverSetup.cs).
//  2. "Check Windows Update drivers": scan animation, the drivers Windows Update offers for this laptop, then an install with the Windows
//     administrator question. Optional restore point first.
// Nothing is installed without a button press.
public sealed partial class MainWindow
{
    static UIElement DriverScanAnim()
    {
        var sb = new Storyboard();
        var g = new Grid { Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            var sc = new ScaleTransform { CenterX = 40, CenterY = 40 };
            var ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 80, Height = 80, Stroke = new SolidColorBrush(StepAnim.Violet), StrokeThickness = 2, RenderTransform = sc, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(ring);
            foreach (var prop in new[] { "ScaleX", "ScaleY" }) { var a = new DoubleAnimation { From = 0.6, To = 1.8, Duration = TimeSpan.FromSeconds(2.4), BeginTime = TimeSpan.FromSeconds(i * 0.8), RepeatBehavior = RepeatBehavior.Forever }; Storyboard.SetTarget(a, sc); Storyboard.SetTargetProperty(a, prop); sb.Children.Add(a); }
            var o = new DoubleAnimation { From = 0.8, To = 0, Duration = TimeSpan.FromSeconds(2.4), BeginTime = TimeSpan.FromSeconds(i * 0.8), RepeatBehavior = RepeatBehavior.Forever }; Storyboard.SetTarget(o, ring); Storyboard.SetTargetProperty(o, "Opacity"); sb.Children.Add(o);
        }
        g.Children.Add(new Border { Width = 76, Height = 76, CornerRadius = new CornerRadius(38), Background = new SolidColorBrush(StepAnim.Violet), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE950", FontSize = 34, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });   // chip
        g.Loaded += (_, _) => { try { sb.Begin(); } catch { } }; g.Unloaded += (_, _) => { try { sb.Stop(); } catch { } };
        return g;
    }

    // ---------- one graphics card / accessory brand: header + step list + one big button ----------
    // States of a step: todo (grey number), active (spinner), done (green tick), you (amber number: the person's turn inside the maker's app), fail (red cross).
    Border GearCard(GearFound f, CancellationToken pageCt)
    {
        var a = f.App;
        var accent = a.Key switch
        {
            "nvidia" => Windows.UI.Color.FromArgb(255, 118, 185, 0), "intel" => Windows.UI.Color.FromArgb(255, 0, 113, 197), "amd" => Windows.UI.Color.FromArgb(255, 237, 28, 36), _ => StepAnim.Violet
        };
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var root = new StackPanel { Spacing = 10 };

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(accent), VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = a.Kind == "gpu" ? "\uE7F4" : "\uE765", FontSize = 22, Foreground = white } });
        var ht = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        ht.Children.Add(new TextBlock { Text = a.Kind == "gpu" ? a.Name + " graphics" : a.Name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var meta = string.Join("  •  ", new[] { f.Device, f.Detail }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (meta.Length > 0) ht.Children.Add(Caption(meta));
        ht.Children.Add(Caption("Driver app: " + a.AppName));
        Grid.SetColumn(ht, 1); head.Children.Add(ht); root.Children.Add(head);

        // the steps
        string? legacy = a.Kind == "gpu" ? GearCatalog.LegacyNote(a.Key, f.Device) : null;   // an old card: no installer, only the maker's page and an honest sentence
        bool auto = a.WingetId.Length > 0 && legacy == null && StoreEdition.Allows(StoreFeature.DriverInstall);   // the Store edition never installs a maker's app: it opens the official page
        var steps = new List<(string Title, string Text)>();
        if (legacy != null) steps.Add(("This graphics card is old", legacy));
        else if (auto) { steps.Add(("Download " + a.AppName, "Move It gets it from the maker through winget.")); steps.Add(("Install it", "Windows asks once for permission.")); }
        else steps.Add(("Open the maker's page", StoreEdition.IsStore ? "It opens in your browser. Download the driver or the maker's app there; the Microsoft Store edition does not install it for you." : "It opens in your browser. Move It cannot fetch this one by itself."));
        int firstYou = steps.Count;
        if (legacy == null) foreach (var h in a.Hint) steps.Add((h, ""));
        if (legacy == null) steps.Add(("It stays up to date", a.Kind == "gpu" ? a.AppName + " looks after the graphics driver. Move It keeps " + a.AppName + " itself up to date (switch below)." : "Move It keeps the app up to date (switch below). The app updates the firmware."));
        int last = steps.Count - 1;

        var dots = new List<Border>();
        for (int i = 0; i < steps.Count; i++)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(70, 128, 128, 128)) };
            dots.Add(dot); row.Children.Add(dot);
            var tx = new StackPanel { Spacing = 1 };
            tx.Children.Add(new TextBlock { Text = steps[i].Title, TextWrapping = TextWrapping.Wrap, FontWeight = i < firstYou || i == last ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
            if (steps[i].Text.Length > 0) tx.Children.Add(Caption(steps[i].Text));
            Grid.SetColumn(tx, 1); row.Children.Add(tx); root.Children.Add(row);
        }
        void SetState(int i, string st)
        {
            if (i < 0 || i >= dots.Count) return;
            var d = dots[i];
            switch (st)
            {
                case "active": d.Background = new SolidColorBrush(accent); d.Child = new ProgressRing { IsActive = true, Width = 16, Height = 16, Foreground = white }; break;
                case "done": d.Background = new SolidColorBrush(StepAnim.Green); d.Child = new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = white }; break;
                case "fail": d.Background = new SolidColorBrush(StepAnim.Red); d.Child = new FontIcon { Glyph = "\uE711", FontSize = 13, Foreground = white }; break;
                case "you": d.Background = new SolidColorBrush(StepAnim.Amber); d.Child = new TextBlock { Text = (i - firstYou + 1).ToString(), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; break;
                default: d.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(70, 128, 128, 128)); d.Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 12, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; break;
            }
        }
        for (int i = 0; i < steps.Count; i++) SetState(i, "todo");

        var pb = new ProgressBar { Visibility = Visibility.Collapsed, Minimum = 0, Maximum = 1 };
        var live = Caption(""); live.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(pb); root.Children.Add(live);

        var go = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
        var keepSw = new ToggleSwitch { Header = "Keep updating in the background", OnContent = "On: it goes on when you close this page", OffContent = "Off: it stops when you close this page", IsOn = cfg.KeepBgUpdates, Visibility = auto ? Visibility.Visible : Visibility.Collapsed };
        keepSw.Toggled += (_, _) => { cfg.KeepBgUpdates = keepSw.IsOn; SaveSettings(); };
        root.Children.Add(keepSw);
        var link = new HyperlinkButton { Content = "Open the maker's page", NavigateUri = new Uri(a.Url), Padding = new Thickness(0), FontSize = 12 };
        root.Children.Add(go); root.Children.Add(link);

        string mode = "";   // "install" | "open" | "page" | "running"
        CancellationTokenSource? run = null; bool bgMine = false;
        void YourTurn(int doneUpTo)
        {
            for (int i = 0; i <= doneUpTo && i < steps.Count; i++) SetState(i, "done");
            for (int i = firstYou; i < last; i++) SetState(i, "you");
        }
        void Ready()
        {
            if (auto && GearCatalog.InstalledExe(a) != null) { mode = "open"; go.Content = "Open " + a.AppName; YourTurn(firstYou - 1); live.Text = a.AppName + " is on this PC. Follow the numbered steps in it."; }
            else if (auto) { mode = "install"; go.Content = "Install " + a.AppName; live.Text = ""; }
            else { mode = "page"; go.Content = "Open the maker's page"; live.Text = ""; }
        }
        Ready();

        go.Click += async (_, _) =>
        {
            if (mode == "running") { try { if (bgMine) StopBackground(); else run?.Cancel(); } catch { } return; }
            if (mode == "open") { GearCatalog.Open(a); return; }
            if (mode == "page")
            {
                GearCatalog.Open(a);
                YourTurn(firstYou - 1);
                live.Text = "The page is open. Follow the numbered steps.";
                go.Content = "Open the page again"; mode = "page2";
                return;
            }
            if (mode == "page2") { GearCatalog.Open(a); return; }
            // install through winget (the person says "Continue" once per session)
            try { if (!await EnsureWingetTerms()) return; } catch { return; }
            if (rxReceiving || Sending) { await Msg("A transfer is running", "Wait until the transfer is finished, then set this up."); return; }
            if (bgBusy) { await Msg("An update is already running", "Wait until it is finished, or stop it first."); return; }
            mode = "running"; go.Content = "Cancel";
            SetState(0, "active"); pb.Visibility = Visibility.Visible; pb.IsIndeterminate = true; live.Text = "Starting...";
            bool ok = false, cancelled = false; string msg;
            CancellationTokenSource? my = null;
            bool viaBg = keepSw.IsOn;   // chosen at the moment the button was pressed
            if (viaBg)
            {
                // the background engine (BackgroundUpdates.cs): closing this page does not stop it, the notification says done or failed
                bgMine = true; keepSw.IsEnabled = false;
                live.Text = "Installing in the background. You can close this page.";
                var results = await RunBackground("Getting", new List<BgJob> { new BgJob(a.AppName, a.WingetId, true) }, (job, text, frac) =>
                {
                    live.Text = text;
                    if (text.StartsWith("Installing", StringComparison.OrdinalIgnoreCase)) { SetState(0, "done"); SetState(1, "active"); }
                    if (frac is double fr2) { pb.IsIndeterminate = false; pb.Value = Math.Clamp(fr2, 0, 1); } else pb.IsIndeterminate = true;
                });
                bgMine = false; keepSw.IsEnabled = true;
                var one = results?.FirstOrDefault();
                ok = one?.Ok ?? false; cancelled = one?.Cancelled ?? false; msg = one?.Message ?? "Another update is already running.";
                pb.Visibility = Visibility.Collapsed;
            }
            else
            {
                run = CancellationTokenSource.CreateLinkedTokenSource(pageCt); my = run;
                Toasts.Progress("Getting " + a.AppName, 0, "", "Starting...");
                try
                {
                    var res = await RunWingetUpdate(a.WingetId, my.Token, (text, frac) =>
                    {
                        live.Text = text;
                        if (text.StartsWith("Installing", StringComparison.OrdinalIgnoreCase)) { SetState(0, "done"); SetState(1, "active"); }
                        Toasts.Progress("Getting " + a.AppName, frac ?? 0, frac is double pf ? (int)Math.Round(pf * 100) + "%" : "", text);
                        if (frac is double fr) { pb.IsIndeterminate = false; pb.Value = Math.Clamp(fr, 0, 1); } else pb.IsIndeterminate = true;
                    }, true);
                    ok = res.Ok; msg = res.Message;
                }
                catch (OperationCanceledException) { cancelled = true; msg = "Cancelled."; }
                catch (System.ComponentModel.Win32Exception) { msg = "winget was not found on this PC."; }
                catch (Exception ex) { msg = "It could not start: " + Plain.Why(ex); }
                run = null; my.Dispose(); pb.Visibility = Visibility.Collapsed;
            }
            if (ok)
            {
                if (!viaBg) Toasts.Done(a.AppName + " is ready", "Open it and follow the steps shown in Move It.");
                YourTurn(firstYou - 1);
                mode = "open"; go.Content = "Open " + a.AppName;
                live.Text = a.AppName + " is installed. Now follow the numbered steps. The driver itself is chosen inside " + a.AppName + ".";
                if (!viaBg) GearCatalog.Open(a);   // in the background the person is elsewhere: no window pops up by itself
            }
            else
            {
                if (!viaBg) Toasts.Done("Setup stopped", a.AppName + ": " + msg);
                SetState(0, "todo"); SetState(1, "todo");
                if (cancelled) { mode = "install"; go.Content = "Install " + a.AppName; live.Text = msg; }
                else { mode = "page"; go.Content = "Open the maker's page"; live.Text = msg + " Use the maker's page instead."; }
            }
        };
        return new Border { Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)), Child = root };
    }

    static string DriverIconGlyph(string cls) => (cls ?? "").ToLowerInvariant() switch
    {
        "display" => "\uE7F4", "net" => "\uE839", "bluetooth" => "\uE702", "media" => "\uE767", "audioendpoint" => "\uE767", "camera" or "image" => "\uE722",
        "system" => "\uE950", "hidclass" or "keyboard" or "mouse" => "\uE765", "usb" => "\uE88E", "firmware" => "\uE964", "printer" => "\uE749", _ => "\uE950"
    };

    async void DriverUpdates_Click(object s, RoutedEventArgs e)
    {
        if (await AdminReady(StoreFeature.DriverScan)) DriverUpdatesOpen(s, e);   // looking is allowed in both editions; installing is gated separately (StoreFeature.DriverInstall)
    }

    async void DriverUpdatesOpen(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        CancellationTokenSource? work = null; bool closed = false;
        TextBlock Title(string t) => new() { Text = t, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        StackPanel Page(double w = 580) => new() { Spacing = 14, MaxWidth = w, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 20) };
        bool onDash = false;
        void Show(UIElement c) { onDash = false; ToolBody.MaxWidth = 1000; FitBody(ToolScroll, ToolBody); stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = c }; }
        void ShowFixed(Grid g) { onDash = true; stage.Content = FixedToolPage(g); }   // the dashboard: fills the window, the page itself never scrolls

        // ---------- the dashboard: everything the scan found on ONE screen. The page never scrolls, only the driver list inside it does. ----------
        List<DriverItem> offered = new(), ignoredList = new();   // what the last scan found: offered = can be installed, ignored = ignored by the person
        List<DeviceDriver> devs = new(); StaleScan? staleRes = null; List<GearFound> gearList = new();
        bool scanned = false, policyOff = false, devsLoading = false, devsTried = false; DateTime scannedAt = default; string filter = "all";
        bool canInstall = StoreEdition.Allows(StoreFeature.DriverInstall);   // false in the Store edition: Windows Update installs, Move It only checks and links
        static DateTime? DrvDate(string s) => DateTime.TryParse(s, out var t) ? t : null;

        bool SameDevice(DeviceDriver d, DriverItem o)
        {
            if (!string.Equals(d.Class, o.Class, StringComparison.OrdinalIgnoreCase)) return false;
            if (o.Model.Length > 0 && d.Name.Contains(o.Model, StringComparison.OrdinalIgnoreCase)) return true;
            if (o.Title.Contains(d.Name, StringComparison.OrdinalIgnoreCase)) return true;
            return o.Maker.Length > 0 && d.Maker.Length > 0 && string.Equals(o.Maker, d.Maker, StringComparison.OrdinalIgnoreCase);
        }
        // update = Windows Update offers a newer one, old = driver date older than 3 years, ok = checked and fine, unchecked = no scan yet
        string StatusOf(DeviceDriver d)
        {
            if (scanned && offered.Any(o => SameDevice(d, o))) return "update";
            var t = DrvDate(d.Date);
            if (t != null && t < DateTime.Now.AddYears(-3)) return "old";
            return scanned ? "ok" : "unchecked";
        }

        // the list of devices is read once when the page opens (a few seconds); the Windows Update scan is the button
        async Task LoadDevices()
        {
            devsLoading = true; devsTried = true;
            try { devs = await DriverDevices.ReadAsync(CancellationToken.None); } catch { }
            devsLoading = false;
            if (!closed && onDash) Intro();
        }

        Grid QuickRow(string glyph, Windows.UI.Color c, string title, string text, string btn, bool enabled, Action go)
        {
            var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(c), VerticalAlignment = VerticalAlignment.Center, Child = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
            var tx = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var cap = Caption(text); cap.TextWrapping = TextWrapping.NoWrap; cap.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(cap);
            Grid.SetColumn(tx, 1); g.Children.Add(tx);
            var b = new Button { Content = btn, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center }; ToolStyle(b); b.Click += (_, _) => go();
            Grid.SetColumn(b, 2); g.Children.Add(b);
            return g;
        }

        async void OpenWindowsUpdate() { try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:windowsupdate-optionalupdates")); } catch { } }

        void Intro()
        {
            if (!devsTried && !devsLoading) _ = LoadDevices();
            int nUpdate = scanned ? offered.Count : 0;
            int nOld = devs.Count(d => StatusOf(d) == "old");
            int nOk = devs.Count(d => StatusOf(d) == "ok");
            int nStale = staleRes?.Stale.Count ?? 0;

            var root = new Grid { Tag = "wide", ColumnSpacing = 24 };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });

            // ----- left: health, four numbers, three quick rows and the ONE main button -----
            var left = new Grid { RowSpacing = 12 };
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var info = new StackPanel { Spacing = 12 };

            string head, sub; Windows.UI.Color hc; string hg;
            if (!scanned) { head = "Not checked yet"; sub = "Press the button to check all your drivers at once."; hc = StepAnim.Violet; hg = "\uE950"; }
            else if (policyOff) { head = "Windows hides driver updates"; sub = "A Windows setting tells Windows Update not to offer drivers. Move It respects that."; hc = StepAnim.Amber; hg = "\uE7BA"; }
            else if (nUpdate == 0 && nOld == 0) { head = "All drivers are healthy"; sub = "Nothing newer is offered and no driver is old."; hc = StepAnim.Green; hg = "\uE73E"; }
            else { int n = nUpdate + nOld; head = n == 1 ? "1 driver needs a look" : n + " drivers need a look"; sub = "Updates: " + nUpdate + ". Drivers older than 3 years: " + nOld + "."; hc = StepAnim.Amber; hg = "\uE7BA"; }
            if (!canInstall && scanned && !policyOff && nUpdate > 0) sub += " Windows Update installs them. Move It only checks.";
            var hb = new Grid { ColumnSpacing = 14 };
            hb.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); hb.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hb.Children.Add(new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Background = new SolidColorBrush(hc), VerticalAlignment = VerticalAlignment.Center, Child = new FontIcon { Glyph = hg, FontSize = 28, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } });
            var ht = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            ht.Children.Add(new TextBlock { Text = head, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            ht.Children.Add(Caption(sub));
            if (scanned) ht.Children.Add(Caption("Last scan: " + scannedAt.ToString("t")));
            Grid.SetColumn(ht, 1); hb.Children.Add(ht); info.Children.Add(hb);

            info.Children.Add(StepAnim.TileRow(StepAnim.Tile(devs.Count.ToString(), "Drivers installed", StepAnim.Violet, "\uE950"), StepAnim.Tile(scanned ? nOk.ToString() : "-", "Up to date", StepAnim.Green, "\uE73E")));
            info.Children.Add(StepAnim.TileRow(StepAnim.Tile(scanned ? nUpdate.ToString() : "-", "Updates available", StepAnim.Amber, "\uE896"), StepAnim.Tile(nOld.ToString(), "Old drivers", StepAnim.Red, "\uE7BA")));

            string gearText = gearList.Count > 0 ? string.Join(", ", gearList.Select(x => x.App.Name).Distinct()) : scanned ? "None found. You can pick a brand yourself." : "Found during the scan";
            info.Children.Add(QuickRow("\uE7F4", StepAnim.Blue, "Graphics card and accessories", gearText, "Set up", true, Gear));
            info.Children.Add(QuickRow("\uE74D", StepAnim.Green, "Old driver copies", !canInstall ? "Direct download only (needs administrator permission)" : staleRes == null ? "Found during the scan" : nStale == 0 ? "Nothing to clean" : nStale + " old copies, frees " + Fmt(staleRes.StaleSize), "Clean", canInstall && nStale > 0, Stale));
            info.Children.Add(QuickRow("\uE8D8", StepAnim.Violet, "Ignored updates", ignoredList.Count == 0 ? "None" : ignoredList.Count + " ignored", "Open", ignoredList.Count > 0, () => Ignored()));
            left.Children.Add(new ScrollViewer { Content = info, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled });

            var btns = new Grid { ColumnSpacing = 8 };
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var main = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; ToolStyle(main, true);
            bool canUpdate = scanned && !policyOff && offered.Count > 0;
            bool viaWindows = canUpdate && !canInstall;   // Store edition: the button opens Windows Update, where the drivers are installed
            main.Content = viaWindows ? "Open Windows Update" : canUpdate ? (offered.Count == 1 ? "Update 1 driver" : $"Update {offered.Count} drivers") : scanned ? "Scan again" : "Scan for driver updates";
            main.Click += (_, _) => { if (viaWindows) OpenWindowsUpdate(); else if (canUpdate) Choose(); else ScanEverything(); };
            btns.Children.Add(main);
            if (canUpdate) { var again = new Button { Content = "Scan again" }; ToolStyle(again); again.Click += (_, _) => ScanEverything(); Grid.SetColumn(again, 1); btns.Children.Add(again); }
            Grid.SetRow(btns, 1); left.Children.Add(btns);
            root.Children.Add(left);

            // ----- right: the driver list (only this part scrolls) -----
            var right = new Grid { RowSpacing = 10 };
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var top = new Grid { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.Children.Add(new TextBlock { Text = DriverDevices.Pc.Length > 0 ? "Drivers on " + DriverDevices.Pc : "Drivers on this PC", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            int col = 1;
            foreach (var (key, text) in new[] { ("all", "All"), ("update", "Updates"), ("old", "Old") })
            {
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var f = new Button { Content = text }; ToolStyle(f, filter == key); var k = key; f.Click += (_, _) => { filter = k; Intro(); };
                Grid.SetColumn(f, col++); top.Children.Add(f);
            }
            right.Children.Add(top);

            var list = new StackPanel { Spacing = 8 };
            var shown = devs.Where(d => filter == "all" || StatusOf(d) == filter).ToList();
            if (devs.Count == 0)
            {
                var wait = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };
                if (devsLoading) { wait.Children.Add(new ProgressRing { IsActive = true, Width = 36, Height = 36 }); wait.Children.Add(Caption("Reading your devices...")); }
                else wait.Children.Add(Caption("No devices could be read. Press the scan button."));
                list.Children.Add(wait);
            }
            else if (shown.Count == 0) list.Children.Add(new TextBlock { Text = filter == "update" ? "No updates found." : "No old drivers.", Margin = new Thickness(0, 30, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7 });
            foreach (var d in shown)
            {
                var st = StatusOf(d); var src = DriverDevices.SourceFor(d);
                var (chipText, chipCol) = st switch { "update" => ("Update available", StepAnim.Amber), "old" => ("Old driver", StepAnim.Red), "ok" => ("Up to date", StepAnim.Green), _ => ("Installed", Windows.UI.Color.FromArgb(255, 128, 128, 128)) };
                if (d.Problem != 0) { chipText = "Needs attention"; chipCol = StepAnim.Red; }   // Windows itself reports a problem with this device
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new FontIcon { Glyph = DriverIconGlyph(d.Class), FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
                var tx = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = d.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                var cap = Caption(string.Join("  •  ", new[] { d.Maker, d.Version.Length > 0 ? "driver " + d.Version : "", d.Date, d.Problem != 0 ? DriverFacts.ProblemText(d.Problem) : "" }.Where(x => x.Length > 0))); cap.TextWrapping = TextWrapping.NoWrap; cap.TextTrimming = TextTrimming.CharacterEllipsis; tx.Children.Add(cap);
                Grid.SetColumn(tx, 1); row.Children.Add(tx);
                var tip = new List<string>();
                if (d.Problem != 0) tip.Add(DriverFacts.ProblemText(d.Problem) + " (Device Manager code " + d.Problem + ")");
                if (d.Provider.Length > 0) tip.Add("Driver provider: " + d.Provider);
                if (d.HardwareIds is { Length: > 0 }) tip.Add("Hardware ID: " + d.HardwareIds[0]);
                if (tip.Count > 0) ToolTipService.SetToolTip(row, string.Join("\n", tip));
                var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(48, chipCol.R, chipCol.G, chipCol.B)), Child = new TextBlock { Text = chipText, FontSize = 12, Foreground = new SolidColorBrush(chipCol) } };
                Grid.SetColumn(chip, 2); row.Children.Add(chip);
                var open = new Button { Content = "Open", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(open); ToolTipService.SetToolTip(open, "Newer driver: " + src.Label);
                open.Click += async (_, _) => { try { await Windows.System.Launcher.LaunchUriAsync(new Uri(src.Url)); } catch { } };
                Grid.SetColumn(open, 3); row.Children.Add(open);
                list.Children.Add(row);
            }
            var ls = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
            Grid.SetRow(ls, 1); right.Children.Add(ls);
            Grid.SetColumn(right, 1); root.Children.Add(right);
            ShowFixed(root);
        }

        void Message(string head, string text, bool good = false, Action? retry = null, string retryText = "Scan again")
        {
            var p = Page(460);
            p.Children.Add(StepAnim.Badge(good, good ? null : StepAnim.Amber));
            p.Children.Add(Title(head));
            var c = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }; p.Children.Add(c);
            var again = new Button { Content = retryText, HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += (_, _) => { if (retry != null) retry(); else ScanEverything(); };
            p.Children.Add(again);
            if (retry != null) { var home = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(home); home.Click += (_, _) => Intro(); p.Children.Add(home); }
            Show(p);
        }

        // graphics card + accessories: scan, then one card with steps per thing found, a list for brands that were not found, and the auto-update switch
        async void Gear()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var w = Page(460);
            w.Children.Add(DriverScanAnim()); w.Children.Add(Title("Looking for your graphics card and accessories"));
            w.Children.Add(new ProgressBar { IsIndeterminate = true });
            var wc = Caption("Move It reads which graphics cards and USB keyboards, mice and headsets are connected. Nothing is installed yet."); wc.TextAlignment = TextAlignment.Center; w.Children.Add(wc);
            var cn = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cn); cn.Click += (_, _) => { work?.Cancel(); Intro(); }; w.Children.Add(cn);
            Show(w);
            List<GearFound> gpus, gear;
            try
            {
                if (StoreEdition.IsStore) { gpus = GearScan.GpusFromInventory(await DriverDevices.ReadAsync(ct)); gear = new(); }   // native list, no PowerShell; accessory brands are picked by hand
                else { gpus = await GearScan.GpusAsync(ct); gear = await GearScan.GearAsync(ct); }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { if (!closed) Message("The scan could not finish", Plain.Why(ex), false, Gear, "Try again"); return; }
            if (closed || ct.IsCancellationRequested) return;

            var p = Page();
            p.Children.Add(Title("Your graphics card and accessories"));
            var sub = Caption(gpus.Count + gear.Count == 0
                ? "No known graphics card or accessory brand was found. If you use one, pick its brand in the list below."
                : StoreEdition.IsStore ? "Each card opens the maker's official page. You download the driver or the maker's app there yourself."
                : "Each card shows the steps. Move It downloads the maker's app. The driver itself is installed inside the maker's app.");
            sub.TextAlignment = TextAlignment.Center; p.Children.Add(sub);
            var cards = new StackPanel { Spacing = 12 };
            var shown = new HashSet<string>();
            foreach (var f in gpus.Concat(gear)) if (shown.Add(f.App.Key)) cards.Children.Add(GearCard(f, ct));
            p.Children.Add(cards);

            // brands that were not found (for example a keyboard that is not plugged in right now)
            var brands = new List<GearApp> { GearCatalog.Nvidia, GearCatalog.Intel, GearCatalog.Amd }; brands.AddRange(GearCatalog.Gear);
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "My brand is not listed above" };
            foreach (var b in brands) combo.Items.Add(b.Name);
            var addBtn = new Button { Content = "Add", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(addBtn);
            var pick = new Grid { ColumnSpacing = 10 };
            pick.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); pick.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pick.Children.Add(combo); Grid.SetColumn(addBtn, 1); pick.Children.Add(addBtn);
            addBtn.Click += (_, _) =>
            {
                int i = combo.SelectedIndex; if (i < 0 || i >= brands.Count) return;
                var app = brands[i]; if (!shown.Add(app.Key)) return;
                cards.Children.Add(GearCard(new GearFound(app, "", ""), ct));
            };
            p.Children.Add(pick);

            var auto = new ToggleSwitch { Header = "Keep these maker apps up to date", OnContent = "On: Move It updates the maker apps by itself", OffContent = "Off: you update them yourself", IsOn = cfg.AutoDriversOn };
            auto.Toggled += (_, _) => { cfg.AutoDriversOn = auto.IsOn; SaveSettings(); };
            if (StoreEdition.Allows(StoreFeature.AutoUpdates)) p.Children.Add(auto);   // the Store edition does not update maker apps by itself
            var back = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(back); back.Click += (_, _) => { work?.Cancel(); Intro(); }; p.Children.Add(back);
            Show(p);
        }

        // ONE scan for everything: the device list, Windows Update drivers, graphics card / accessory brands and old driver copies.
        // Nothing is installed here. Only the first two are needed; the other two may fail without stopping the scan.
        async void ScanEverything()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var p = Page(460);
            p.Children.Add(DriverScanAnim()); p.Children.Add(Title("Checking your drivers"));
            var bar = new ProgressBar { Minimum = 0, Maximum = 4, Value = 0 }; p.Children.Add(bar);
            var c = Caption("Reading your devices..."); c.TextAlignment = TextAlignment.Center; p.Children.Add(c);
            var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel); cancel.Click += (_, _) => { work?.Cancel(); Intro(); }; p.Children.Add(cancel);
            Show(p);
            try
            {
                devs = await DriverDevices.ReadAsync(ct); devsTried = true; bar.Value = 1; c.Text = "Asking Windows Update. This can take up to a minute.";
                var res = await DriverEngine.ScanAllAsync(ct);
                offered = res.Offered; ignoredList = res.Ignored; policyOff = res.Disabled; bar.Value = 2; c.Text = "Looking for your graphics card and accessories...";
                try { gearList = StoreEdition.IsStore ? GearScan.GpusFromInventory(devs) : (await GearScan.GpusAsync(ct)).Concat(await GearScan.GearAsync(ct)).ToList(); } catch (OperationCanceledException) { throw; } catch { gearList = new(); }
                bar.Value = 3; c.Text = "Looking for old driver copies...";
                if (canInstall) try { var sr = await DriverStale.ScanAsync(ct); staleRes = sr.ListFailed ? null : sr; } catch (OperationCanceledException) { throw; } catch { staleRes = null; }
                bar.Value = 4;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { if (!closed) Message("The scan could not finish", Plain.Why(ex), false, ScanEverything, "Try again"); return; }
            if (closed || ct.IsCancellationRequested) return;
            scanned = true; scannedAt = DateTime.Now; cfg.AutoLastDrivers = scannedAt; SaveSettings();
            Intro();
        }

        string Versions(DriverItem d)
        {
            var now = string.Join(" ", new[] { d.CurrentVersion, d.CurrentDate }.Where(x => x.Length > 0));
            return now.Length > 0 ? "Installed now: " + now + "  →  new: " + (d.Date.Length > 0 ? d.Date : "newer") : "";
        }

        // updates the person ignored (or that are hidden in Windows Update): they are never installed, and can be brought back
        void Ignored(string? head = null, string? note = null)
        {
            var p = Page();
            p.Children.Add(Title(head ?? "Ignored updates"));
            var sc = Caption(note ?? "These updates are never installed by Move It, also not in automatic mode. Press Bring back to offer one again."); sc.TextAlignment = TextAlignment.Center; p.Children.Add(sc);
            var status = Caption(""); p.Children.Add(status);
            foreach (var d in ignoredList.ToList())
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = d.Title, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                tx.Children.Add(Caption(string.Join("  •  ", new[] { d.Maker, d.Class, d.Date }.Where(x => !string.IsNullOrWhiteSpace(x)))));
                row.Children.Add(tx);
                var back = new Button { Content = "Bring back", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(back);
                back.Click += async (_, _) =>
                {
                    back.IsEnabled = false;
                    string note2 = ""; try { note2 = await DriverIgnore.SetAsync(d.Id, false, CancellationToken.None); } catch { }
                    ignoredList.Remove(d); offered.Add(d with { Hidden = false });
                    if (closed) return;
                    if (note2.Length > 0) status.Text = note2;
                    row.Visibility = Visibility.Collapsed;
                };
                Grid.SetColumn(back, 1); row.Children.Add(back); p.Children.Add(row);
            }
            var done = new Button { Content = "Back to the dashboard", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(done, true); done.Click += (_, _) => { Intro(); }; p.Children.Add(done);
            Show(p);
        }

        // step 2: the person ticks what to update, then installs. "Ignore" takes an update out of the list for good.
        void Choose()
        {
            var list = offered;
            var p = Page();
            p.Children.Add(Title("Choose what to update"));
            p.Children.Add(StepAnim.TileRow(StepAnim.Tile(list.Count.ToString(), "Driver updates found", StepAnim.Violet, "\uE950"), StepAnim.Tile(Fmt(list.Sum(x => x.Size)), "Total download", StepAnim.Blue, "\uE896")));
            var all = new CheckBox { Content = "Select all", IsChecked = true };
            p.Children.Add(all);
            var boxes = new List<(CheckBox cb, DriverItem d)>();
            bool sync = false;
            var go = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
            var status = Caption("");
            void Refresh() { int n = boxes.Count(b => b.cb.IsChecked == true && b.cb.Visibility == Visibility.Visible); go.Content = n == 0 ? "Choose at least one driver" : $"Install {n} driver(s)"; go.IsEnabled = n > 0; }
            foreach (var d in list)
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var cb = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(cb);
                var ic = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(StepAnim.Violet), VerticalAlignment = VerticalAlignment.Center, Child = new FontIcon { Glyph = DriverIconGlyph(d.Class), FontSize = 18, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
                Grid.SetColumn(ic, 1); row.Children.Add(ic);
                var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = d.Title, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var meta = string.Join("  •  ", new[] { d.Maker.Length > 0 ? d.Maker : d.Provider, d.Class, d.Date, d.Size > 0 ? Fmt(d.Size) : "" }.Where(x => !string.IsNullOrWhiteSpace(x)));
                if (meta.Length > 0) tx.Children.Add(Caption(meta));
                var vs = Versions(d); if (vs.Length > 0) tx.Children.Add(Caption(vs));
                var risk = DriverGuard.Grade(d); if (risk.Level != DriverRisk.Normal) tx.Children.Add(Caption((risk.Level == DriverRisk.High ? "Careful: " : "Note: ") + risk.Note));
                Grid.SetColumn(tx, 2); row.Children.Add(tx);
                var ign = new HyperlinkButton { Content = "Ignore", FontSize = 12, VerticalAlignment = VerticalAlignment.Center }; ToolTipService.SetToolTip(ign, "Never offer this update again. You can bring it back later.");
                ign.Click += async (_, _) =>
                {
                    ign.IsEnabled = false; cb.IsChecked = false;
                    string n2 = ""; try { n2 = await DriverIgnore.SetAsync(d.Id, true, CancellationToken.None); } catch { }
                    offered.Remove(d); ignoredList.Add(d with { Hidden = true });
                    if (closed) return;
                    row.Visibility = Visibility.Collapsed; cb.Visibility = Visibility.Collapsed; status.Text = n2.Length > 0 ? n2 : "Ignored. Windows Update will not offer it either.";
                    Refresh();
                };
                Grid.SetColumn(ign, 3); row.Children.Add(ign);
                boxes.Add((cb, d)); p.Children.Add(row);
                cb.Checked += (_, _) => { if (!sync) Refresh(); };
                cb.Unchecked += (_, _) => { if (!sync) { sync = true; all.IsChecked = false; sync = false; Refresh(); } };
            }
            all.Checked += (_, _) => { if (sync) return; sync = true; foreach (var b in boxes.Where(b => b.cb.Visibility == Visibility.Visible)) b.cb.IsChecked = true; sync = false; Refresh(); };
            all.Unchecked += (_, _) => { if (sync) return; sync = true; foreach (var b in boxes) b.cb.IsChecked = false; sync = false; Refresh(); };
            var restore = new CheckBox { Content = "Make a restore point first (recommended)", IsChecked = true };
            var note = Caption(DriverEngine.IsAdmin() ? "Move It already has administrator rights." : "Windows will ask once for administrator permission.");
            go.Click += async (_, _) =>
            {
                var ids = boxes.Where(b => b.cb.IsChecked == true && b.cb.Visibility == Visibility.Visible).Select(b => b.d.Id).ToList(); if (ids.Count == 0) return;
                if (rxReceiving || Sending) { await Msg("A transfer is running", "Wait until the transfer is finished, then install the drivers."); return; }
                bool rp = restore.IsChecked == true;
                work?.Cancel(); work = new CancellationTokenSource();
                var ip = Page(460);
                var anim = StepAnim.Icon("\uE896", StepAnim.Green, "slide"); anim.HorizontalAlignment = HorizontalAlignment.Center; anim.Margin = new Thickness(0, 24, 0, 0); ip.Children.Add(anim);
                ip.Children.Add(Title("Installing drivers"));
                ip.Children.Add(new ProgressBar { IsIndeterminate = true });
                var ic2 = Caption("Downloading and installing. Do not turn off the laptop. The screen may flicker for a moment."); ic2.TextAlignment = TextAlignment.Center; ip.Children.Add(ic2);
                Show(ip);
                DriverResult r;
                try { r = await DriverGuard.InstallAsync(ids, new DriverInstallOptions(RestorePoint: rp), new Progress<DriverProgress>(pr => { if (!closed) ic2.Text = DriverGuard.PhaseText(pr); }), work.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { r = new(false, false, 0, 0, Plain.Why(ex), new()); }
                if (closed) return;
                var dp = Page(520);
                dp.Children.Add(StepAnim.Badge(r.Ok && r.Failed == 0, (r.Ok && r.Failed == 0) ? null : StepAnim.Amber));
                dp.Children.Add(Title(!r.Ok ? "Drivers were not installed" : r.Failed == 0 ? "Drivers installed" : "Finished with problems"));
                if (!r.Ok) dp.Children.Add(new TextBlock { Text = r.Error, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                else
                {
                    dp.Children.Add(StepAnim.TileRow(StepAnim.Tile(r.Installed.ToString(), "Installed", StepAnim.Green, "\uE73E"), StepAnim.Tile(r.Failed.ToString(), "Not installed", r.Failed == 0 ? StepAnim.Blue : StepAnim.Red, "\uE7BA")));
                    foreach (var l in r.Lines) dp.Children.Add(Caption(l));
                    if (r.Reboot) dp.Children.Add(new TextBlock { Text = "Restart the laptop to finish installing the new drivers.", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                }
                if (r.Ok && r.Installed > 0) Toasts.Notify("Drivers updated", $"{r.Installed} driver(s) installed" + (r.Reboot ? ". Restart to finish." : "."));
                var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again); again.Click += (_, _) => ScanEverything();
                var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(done, true); done.Click += (_, _) => CloseToolPage();
                dp.Children.Add(done); dp.Children.Add(again);
                Show(dp);
            };
            p.Children.Add(restore); p.Children.Add(note); p.Children.Add(status); p.Children.Add(go);
            var back = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(back); back.Click += (_, _) => { Intro(); }; p.Children.Add(back);
            Refresh(); Show(p);
        }

        // old copies of drivers that Windows keeps after an update (the driver store). Safe rules are in DriverStale.cs.
        async void Stale()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var w = Page(460);
            w.Children.Add(DriverScanAnim()); w.Children.Add(Title("Looking for old driver copies"));
            w.Children.Add(new ProgressBar { IsIndeterminate = true });
            var wc = Caption("Move It reads the driver store and checks which drivers real devices use. Nothing is removed yet."); wc.TextAlignment = TextAlignment.Center; w.Children.Add(wc);
            var cn = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cn); cn.Click += (_, _) => { work?.Cancel(); Intro(); }; w.Children.Add(cn);
            Show(w);
            StaleScan res;
            try { res = await DriverStale.ScanAsync(ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { if (!closed) Message("The scan could not finish", Plain.Why(ex), false, Stale, "Try again"); return; }
            if (closed || ct.IsCancellationRequested) return;
            if (res.ListFailed) { Message("The driver list could not be read", "Move It could not read the installed drivers or the devices that use them, so it offers nothing. This is the safe choice.", false, Stale, "Try again"); return; }
            var stale = res.Stale;
            if (stale.Count == 0) { Message("No old copies found", "Every driver in the driver store is either the newest copy or cannot be proven old. Nothing to clean.", true, Stale, "Scan again"); return; }

            var p = Page();
            p.Children.Add(Title(stale.Count == 1 ? "1 old driver copy" : $"{stale.Count} old driver copies"));
            var sc = Caption("A newer copy of each of these drivers is in use. The old copies only take space. Tick the ones to remove. Drivers in use are never offered."); sc.TextAlignment = TextAlignment.Center; p.Children.Add(sc);
            p.Children.Add(StepAnim.TileRow(StepAnim.Tile(stale.Count.ToString(), "Old copies", StepAnim.Violet, "\uE950"), StepAnim.Tile(Fmt(res.StaleSize), "Can be freed", StepAnim.Green, "\uE74D")));
            var boxes = new List<(CheckBox cb, StalePackage d)>();
            var go = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
            void Refresh() { int n = boxes.Count(b => b.cb.IsChecked == true); long sz = boxes.Where(b => b.cb.IsChecked == true).Sum(b => b.d.Size); go.Content = n == 0 ? "Choose at least one" : $"Remove {n} old copy(ies), frees {Fmt(sz)}"; go.IsEnabled = n > 0; }
            foreach (var d in stale)
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cb = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(cb);
                var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = d.Provider + "  -  " + d.Class, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                tx.Children.Add(Caption(string.Join("  •  ", new[] { d.Original, d.Version.Length > 0 ? "version " + d.Version : "", d.Date, d.Size > 0 ? Fmt(d.Size) : "" }.Where(x => x.Length > 0))));
                Grid.SetColumn(tx, 1); row.Children.Add(tx); p.Children.Add(row);
                boxes.Add((cb, d)); cb.Checked += (_, _) => Refresh(); cb.Unchecked += (_, _) => Refresh();
            }
            var restore = new CheckBox { Content = "Make a restore point first (recommended)", IsChecked = true };
            var note = Caption(DriverEngine.IsAdmin() ? "Move It already has administrator rights." : "Windows will ask once for administrator permission.");
            go.Click += async (_, _) =>
            {
                var names = boxes.Where(b => b.cb.IsChecked == true).Select(b => b.d.Published).ToList(); if (names.Count == 0) return;
                if (rxReceiving || Sending) { await Msg("A transfer is running", "Wait until the transfer is finished, then clean the drivers."); return; }
                bool rp = restore.IsChecked == true;
                work?.Cancel(); work = new CancellationTokenSource();
                var ip = Page(460);
                ip.Children.Add(DriverScanAnim()); ip.Children.Add(Title("Removing old driver copies"));
                ip.Children.Add(new ProgressBar { IsIndeterminate = true });
                var ic2 = Caption("Please wait. Drivers that a device uses are skipped."); ic2.TextAlignment = TextAlignment.Center; ip.Children.Add(ic2);
                Show(ip);
                StaleResult r;
                try { r = await DriverStale.CleanAsync(names, rp, work.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { r = new(false, 0, 0, 0, Plain.Why(ex), new()); }
                if (closed) return;
                var dp = Page(520);
                bool good = r.Ok && r.Failed == 0;
                dp.Children.Add(StepAnim.Badge(good, good ? null : StepAnim.Amber));
                dp.Children.Add(Title(!r.Ok ? "Nothing was removed" : good ? "Old copies removed" : "Finished with problems"));
                if (!r.Ok) dp.Children.Add(new TextBlock { Text = r.Error, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                else
                {
                    dp.Children.Add(StepAnim.TileRow(StepAnim.Tile(r.Removed.ToString(), "Removed", StepAnim.Green, "\uE73E"), StepAnim.Tile(Fmt(r.Freed), "Freed", StepAnim.Blue, "\uE74D")));
                    foreach (var l in r.Lines.Take(30)) dp.Children.Add(Caption(l));
                    if (r.Removed > 0) Toasts.Notify("Old drivers removed", $"{r.Removed} old copy(ies) removed, {Fmt(r.Freed)} freed.");
                }
                var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again); again.Click += (_, _) => Stale();
                var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(done, true); done.Click += (_, _) => Intro();
                dp.Children.Add(done); dp.Children.Add(again);
                Show(dp);
            };
            p.Children.Add(restore); p.Children.Add(note); p.Children.Add(go);
            var back = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(back); back.Click += (_, _) => Intro(); p.Children.Add(back);
            Refresh(); Show(p);
        }

        try { await ShowToolPage("Auto updater for drivers", stage, Intro, () => { closed = true; try { work?.Cancel(); } catch { } }); }
        finally { dialogOpen = false; }
    });
}
