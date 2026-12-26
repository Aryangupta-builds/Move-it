using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// AUTOMATIC MODE for apps, drivers and junk cleaning. Everything is OFF until the person turns it on; one switch pauses all of it.
// It is a timer inside MOVE IT (every 10 minutes), so it only works while MOVE IT is running (the tray option keeps it running).
// It never runs during a transfer. Apps: winget, official source only. Drivers: installed automatically only when MOVE IT already runs as
// administrator, otherwise only a notification. Junk: the same safe list as "Clean junk files", only the groups ticked by default, about weekly.
public sealed partial class MainWindow
{
    DispatcherTimer? autoTimer;
    CancellationTokenSource? autoCts;
    bool autoBusy;
    string autoStatus = "";

    void StartAutoScheduler()
    {
        if (autoTimer != null) return;   // started once (from the constructor, so it also runs when Move It starts hidden in the tray)
        autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Lean.LowRam ? 3 : 1) };   // first look one minute after start, then every 10 minutes
        autoTimer.Tick += async (_, _) => { autoTimer!.Interval = TimeSpan.FromMinutes(10); await AutoTick(false); await StoreUpdateTick(); };
        autoTimer.Start();
        // the first line of update-log.txt after every start: proves the scheduler runs and shows the settings it works with
        // the settings text is read here (UI thread, no disk); the file lookup and the log write run on the thread pool so the first screen never waits for the disk
        string settingsText = $"Move It started. Auto updates: apps={cfg.AutoAppsOn}, ask={cfg.AskUpdatesOn}, drivers={cfg.AutoDriversOn}, junk={cfg.AutoJunkOn}, paused={cfg.AutoPaused}, smart={cfg.AutoSmart}, days={cfg.AutoDays}, network={cfg.AutoNet}.";
        _ = Task.Run(() => { try { string wg = WingetExe(); bool wgFound = wg == "winget" || File.Exists(wg); UpdLog($"{settingsText} winget: {wg} (looked up by name: {wgFound})"); } catch { } });
    }

    // the full path of winget when it is in the usual place (the App Installer alias), so it is found even when PATH of this process is short
    static string WingetExe()
    {
        try
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(p)) return p;
        }
        catch { }
        return "winget";
    }

    // Phase 14 (Store edition): once a day, while Move It runs, ask the Microsoft Store about Move It's own update and tell the person once per version.
    // Nothing is downloaded or installed here (that needs the button in About). Follows the same switches as the other automatic work: notifications on, not paused, no transfer, allowed network.
    bool storeUpdBusy;
    async Task StoreUpdateTick()
    {
        if (!StoreEdition.IsStore || !StoreEdition.Allows(StoreFeature.StoreSelfUpdate) || storeUpdBusy) return;
        if (!cfg.AutoNotify || cfg.AutoPaused || rxReceiving || Sending) return;
        if (!StoreSelfUpdate.Due(cfg.StoreUpdateLast, DateTime.Now) || !NetworkAllowed(cfg.AutoNet)) return;
        storeUpdBusy = true;
        try
        {
            cfg.StoreUpdateLast = DateTime.Now; SaveSettings();
            var r = await StoreSelfUpdate.CheckAsync(WinRT.Interop.WindowNative.GetWindowHandle(this));
            UpdLog("store update check: " + r.State + (r.Version.Length > 0 ? " " + r.Version : ""));
            if (StoreSelfUpdate.ShouldNotify(r.State, r.Version, cfg.StoreUpdateTold))
            {
                cfg.StoreUpdateTold = r.Version; SaveSettings();
                Toasts.Notify("Move It update available", "Open Move It > About > Check for updates to install it from the Microsoft Store.");
            }
        }
        catch { }
        finally { storeUpdBusy = false; }
    }

    string autoLastSkip = "";
    void AutoSkip(string why) { if (why != autoLastSkip) { autoLastSkip = why; UpdLog("auto: nothing done - " + why); } }

    // mode: 0 Wi-Fi or cable (not metered), 1 only Wi-Fi (not metered), 2 only cable (not metered), 3 any connection that has internet (also metered / mobile data)
    static bool NetworkAllowed(int mode)
    {
        try
        {
            var p = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (p == null || p.GetNetworkConnectivityLevel() != Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess) return false;
            if (mode == 3) return true;
            var cost = p.GetConnectionCost();
            if (cost.NetworkCostType != Windows.Networking.Connectivity.NetworkCostType.Unrestricted) return false;
            if (p.IsWwanConnectionProfile) return false;
            uint kind = 0; try { kind = p.NetworkAdapter?.IanaInterfaceType ?? 0; } catch { }   // 71 = Wi-Fi, 6 = Ethernet cable
            if (mode == 1) return kind == 71;
            if (mode == 2) return kind == 6;
            return true;
        }
        catch { return false; }
    }

    bool DayOk() => (cfg.AutoDays & (1 << (int)DateTime.Now.DayOfWeek)) != 0;

    bool AutoTimeOk() => cfg.AutoSmart ? NetworkAllowed(cfg.AutoNet) : DateTime.Now.Hour >= cfg.AutoHour && NetworkAllowed(cfg.AutoNet);

    static bool DueDaily(DateTime last) => last.Date < DateTime.Now.Date && (DateTime.Now - last).TotalHours >= 12;

    async Task AutoTick(bool force)
    {
        if (autoBusy || !StoreEdition.Allows(StoreFeature.AutoUpdates)) return;
        if (!force)
        {
            if (cfg.AutoPaused) { AutoSkip("paused"); return; }
            if (!(cfg.AutoAppsOn || cfg.AutoDriversOn || cfg.AutoJunkOn || AskActive)) return;
            if (rxReceiving || Sending) { AutoSkip("a transfer is running"); return; }   // never during a transfer
            if (!DayOk()) { AutoSkip("today is not one of the chosen days"); return; }   // only on the days the person chose
            if (!AutoTimeOk()) { AutoSkip("the network is not connected or not allowed by the Network setting"); return; }
        }
        if (!StoreEdition.MayRunWinget && (cfg.AutoAppsOn || AskActive)) { AutoSkip("Windows Package Manager was not allowed yet"); if (!force) return; }
        bool doApps = force ? cfg.AutoAppsOn : cfg.AutoAppsOn && DueDaily(cfg.AutoLastApps);
        bool doDrv = force ? cfg.AutoDriversOn : cfg.AutoDriversOn && DueDaily(cfg.AutoLastDrivers);
        bool doJunk = force ? cfg.AutoJunkOn : cfg.AutoJunkOn && (DateTime.Now - cfg.AutoLastJunk).TotalDays >= 7;
        bool doAsk = !force && AskActive && DueDaily(cfg.AskLast);   // not when "always update" is on: then the apps are simply updated
        if (!doApps && !doDrv && !doJunk && !doAsk) { if (!force) AutoSkip("nothing is due yet (each job runs once a day, junk once a week)"); return; }
        autoLastSkip = "";
        UpdLog($"auto: run starts (apps={doApps}, ask={doAsk}, drivers={doDrv}, junk={doJunk}, force={force})");

        autoBusy = true; autoCts = new CancellationTokenSource(); var ct = autoCts.Token;
        var done = new List<string>();
        try
        {
            if (doAsk)
            {
                autoStatus = "Looking for app updates...";
                try { await AskAboutUpdates(ct); }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            if (doApps)
            {
                autoStatus = "Looking for outdated apps...";
                int ok = 0, total = 0; string? listError = null;
                try
                {
                    var raw = await RunWinget(ct, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity");
                    // only a CLEAR update (the new version number is higher) is installed by itself; unclear rows are left for the person
                    var all = ParseWinget(raw); var list = all.Where(x => x.Order == VersionOrder.Newer).ToList();
                    if (all.Count > list.Count) UpdLog($"auto: {all.Count - list.Count} app(s) listed by winget were left alone (version numbers not clearly newer)");
                    total = list.Count;
                    UpdLog($"auto: winget upgrade listed {total} app(s)" + (total == 0 ? ". winget said: " + (raw.Length > 300 ? raw[^300..] : raw).Replace("\r", " ").Replace("\n", " | ") : ""));
                    foreach (var a in list)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (rxReceiving || Sending) break;
                        autoStatus = $"Updating {a.Name} ({ok + 1} of {total})...";
                        if (await AutoWingetUpgrade(a.Id, ct)) ok++;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { listError = ex.Message; UpdLog("auto: could not ask winget for outdated apps: " + ex.GetType().Name + ": " + ex.Message); }
                cfg.AutoLastApps = DateTime.Now;
                done.Add(listError != null ? "Apps: could not check (" + listError + ")" : total == 0 ? "Apps: all up to date" : $"Apps: {ok} of {total} updated");
            }
            if (doDrv)
            {
                autoStatus = "Looking for driver updates...";
                try
                {
                    var scanned = await DriverEngine.ScanAllAsync(ct);   // respects the Windows "no drivers from Windows Update" setting and the ignore list
                    var found = scanned.Offered;
                    if (scanned.Disabled) done.Add("Drivers: Windows is set to leave drivers out of Windows Update, so none are offered");
                    else if (found.Count == 0) done.Add(scanned.Ignored.Count > 0 ? $"Drivers: all up to date ({scanned.Ignored.Count} ignored)" : "Drivers: all up to date");
                    else if (DriverEngine.IsAdmin())
                    {
                        var (safe, held) = DriverGuard.SplitForAuto(found);   // BIOS / firmware / storage controller drivers are never installed automatically
                        string heldNote = held.Count > 0 ? $" ({held.Count} left for you: open Auto updater for drivers)" : "";
                        if (safe.Count == 0) done.Add("Drivers: nothing safe to install automatically" + heldNote);
                        else
                        {
                            autoStatus = $"Installing {safe.Count} driver update(s)...";
                            var r = await DriverGuard.InstallAsync(safe.Select(x => x.Id), new DriverInstallOptions(), new Progress<DriverProgress>(pr => autoStatus = DriverGuard.PhaseText(pr)), ct);
                            done.Add((r.Ok ? $"Drivers: {r.Installed} installed" + (r.Failed > 0 ? $", {r.Failed} not installed" : "") + (r.Reboot ? " (restart needed)" : "") : "Drivers: " + r.Error) + heldNote);
                        }
                    }
                    else done.Add($"Drivers: {found.Count} update(s) found. Open Auto updater for drivers to install them.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { done.Add("Drivers: " + ex.Message); }
                // the maker apps from "Set up graphics card and accessories" (NVIDIA App, Intel DSA, G HUB, Synapse ...) that winget says are outdated
                try
                {
                    autoStatus = "Looking for newer maker apps...";
                    var outdated = ParseWinget(await RunWinget(ct, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"));
                    var mine = GearCatalog.WingetIds();
                    var gearUp = outdated.Where(a => mine.Contains(a.Id, StringComparer.OrdinalIgnoreCase) && a.Order == VersionOrder.Newer).ToList();
                    int gok = 0;
                    foreach (var a in gearUp)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (rxReceiving || Sending) break;
                        autoStatus = $"Updating {a.Name}...";
                        if (await AutoWingetUpgrade(a.Id, ct)) gok++;
                    }
                    if (gearUp.Count > 0) done.Add($"Maker apps: {gok} of {gearUp.Count} updated");
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                cfg.AutoLastDrivers = DateTime.Now;
            }
            if (doJunk)
            {
                autoStatus = "Cleaning junk files...";
                try
                {
                    long freed = await Task.Run(() => CleanRunner.AutoClean(ct), ct);
                    done.Add("Junk: freed " + Fmt(freed));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { done.Add("Junk: " + ex.Message); }
                cfg.AutoLastJunk = DateTime.Now;
            }
            autoStatus = "Finished: " + string.Join("   ", done);
            if (cfg.AutoNotify && done.Count > 0) Toasts.Notify("Move It: automatic updates", string.Join("\n", done));
        }
        catch (OperationCanceledException) { autoStatus = "Stopped."; }
        finally { autoBusy = false; try { SaveSettings(); } catch { } }
    }

    // one app, no window, no questions. If winget needs a licence agreement or a prompt it simply fails and the app stays as it was.
    static async Task<bool> AutoWingetUpgrade(string id, CancellationToken ct)
    {
        if (!StoreEdition.Allows(StoreFeature.AutoUpdates) || !StoreEdition.MayRunWinget) return false;   // winget only after the person agreed
        try
        {
            var psi = new ProcessStartInfo(WingetExe()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var x in new[] { "upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity", "--accept-package-agreements", "--accept-source-agreements" }) psi.ArgumentList.Add(x);
            UpdLog("auto update: winget " + string.Join(" ", psi.ArgumentList));
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromMinutes(20));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return false; }
            UpdLog("auto update: exit code " + p.ExitCode + " for " + id);
            return p.ExitCode == 0;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { UpdLog("auto update error for " + id + ": " + ex.Message); return false; }
    }

    // one line under "Automatic updates" in Settings: what is on, or that it is off / paused
    void RefreshAutoSummary()
    {
        try
        {
            var parts = new List<string>(); if (cfg.AutoAppsOn) parts.Add("apps"); if (cfg.AutoDriversOn) parts.Add("drivers"); if (cfg.AutoJunkOn) parts.Add("junk cleaning"); if (AskActive) parts.Add("asks before updating apps");
            AutoRow.Caption = parts.Count == 0 ? "Off. Let Move It update apps and drivers and clean junk by itself"
                : cfg.AutoPaused ? "Paused (" + string.Join(", ", parts) + " are set up)"
                : "On: " + string.Join(", ", parts);
        }
        catch { }
    }

    static string AutoWhen(DateTime d) => d == DateTime.MinValue ? "never" : d.Date == DateTime.Now.Date ? "today " + d.ToString("HH:mm") : d.ToString("d MMM, HH:mm");

    async void AutoUpdates_Click(object s, RoutedEventArgs e)
    {
        if (await AdminReady(StoreFeature.AutoUpdates)) AutoUpdatesOpen(s, e);
    }

    async void AutoUpdatesOpen(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        DispatcherTimer? ui = null;
        try
        {
            bool loading = true; string iconKey = ""; Action refreshHook = () => { };
            var p = new StackPanel { Spacing = 14, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };

            // top: big status
            var head = new Grid { ColumnSpacing = 16, Padding = new Thickness(16), CornerRadius = new CornerRadius(16) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new ContentControl(); var title = new TextBlock { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var sub = Caption("");
            var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center }; tx.Children.Add(title); tx.Children.Add(sub);
            Grid.SetColumn(tx, 1); head.Children.Add(icon); head.Children.Add(tx); p.Children.Add(head);

            ToggleSwitch Sw(string header, string on, string off, bool v, Action<bool> set)
            {
                var t = new ToggleSwitch { Header = header, OnContent = on, OffContent = off, IsOn = v };
                t.Toggled += async (_, _) =>
                {
                    if (loading) return;
                    if (t.IsOn && header.Contains("apps") && !await WingetConsent(remember: true)) { loading = true; t.IsOn = false; loading = false; return; }   // Store edition: winget only after the person agreed
                    set(t.IsOn); SaveSettings(); refreshHook();
                };
                return t;
            }
            Border Card(string heading, params UIElement[] items)
            {
                var sp = new StackPanel { Spacing = 8 }; sp.Children.Add(new TextBlock { Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16 });
                foreach (var i in items) sp.Children.Add(i);
                return new Border { Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 128, 128, 128)), Child = sp };
            }

            var swApps = Sw("Update my apps", "On: outdated apps are updated by themselves (winget, official source). This accepts the package terms of each publisher", "Off", cfg.AutoAppsOn, v => cfg.AutoAppsOn = v);
            var swAsk = Sw("Ask me before updating apps", "On: when an app has a new version, a notification asks Update, Skip or Always update", "Off", cfg.AskUpdatesOn, v => cfg.AskUpdatesOn = v);
            var swDrv = Sw("Update my drivers", "On: drivers are looked for by themselves", "Off", cfg.AutoDriversOn, v => cfg.AutoDriversOn = v);
            var drvNote = Caption("Also keeps the maker apps you set up in Auto updater for drivers (NVIDIA App, Intel, Logitech, Razer and others) up to date. " + (DriverEngine.IsAdmin() ? "Move It runs as administrator, so driver updates found by Windows Update are installed by themselves." : "Move It does not run as administrator, so driver updates found by Windows Update are only announced. You install them with one press."));
            var swJunk = Sw("Clean junk files", "On: about once a week, only the safe list ticked by default", "Off", cfg.AutoJunkOn, v => cfg.AutoJunkOn = v);
            p.Children.Add(Card("What to do automatically", swApps, swAsk, swDrv, drvNote, swJunk));

            var mode = new RadioButtons { Header = "When" };
            mode.Items.Add("Smart: whenever the network chosen below is connected");
            mode.Items.Add("At a fixed time, once a day");
            mode.SelectedIndex = cfg.AutoSmart ? 0 : 1;
            var hour = new ComboBox { Header = "Start after", MinWidth = 140 };
            for (int h = 0; h < 24; h++) hour.Items.Add($"{h:00}:00");
            hour.SelectedIndex = Math.Clamp(cfg.AutoHour, 0, 23);
            void ModeUi() { hour.Visibility = cfg.AutoSmart ? Visibility.Collapsed : Visibility.Visible; }
            mode.SelectionChanged += (_, _) => { if (loading) return; cfg.AutoSmart = mode.SelectedIndex == 0; SaveSettings(); ModeUi(); };
            hour.SelectionChanged += (_, _) => { if (loading || hour.SelectedIndex < 0) return; cfg.AutoHour = hour.SelectedIndex; SaveSettings(); };
            var daysHead = Caption("Days of the week");
            var days = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            string[] dayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
            foreach (int d0 in new[] { 1, 2, 3, 4, 5, 6, 0 })
            {
                int d = d0;
                var cb = new CheckBox { Content = dayNames[d], MinWidth = 0, IsChecked = (cfg.AutoDays & (1 << d)) != 0 };
                cb.Click += (_, _) =>
                {
                    if (loading) return;
                    int m = cfg.AutoDays; if (cb.IsChecked == true) m |= 1 << d; else m &= ~(1 << d);
                    if (m == 0) { cb.IsChecked = true; return; }   // at least one day stays on (use "Pause everything" to stop)
                    cfg.AutoDays = m; SaveSettings();
                };
                days.Children.Add(cb);
            }
            var net = new ComboBox { Header = "Network", HorizontalAlignment = HorizontalAlignment.Stretch };
            net.Items.Add("Wi-Fi or cable (not a mobile data plan)"); net.Items.Add("Only Wi-Fi (not a mobile data plan)"); net.Items.Add("Only cable (not a mobile data plan)"); net.Items.Add("Any connection, even mobile data");
            net.SelectedIndex = Math.Clamp(cfg.AutoNet, 0, 3);
            net.SelectionChanged += (_, _) => { if (loading || net.SelectedIndex < 0) return; cfg.AutoNet = net.SelectedIndex; SaveSettings(); };
            var swNotify = Sw("Notifications", "On: Windows shows what was updated, found or cleaned", "Off: work in silence", cfg.AutoNotify, v => cfg.AutoNotify = v);
            p.Children.Add(Card("When to run", mode, hour, daysHead, days, net, swNotify));

            var swPause = Sw("Pause everything", "Paused: nothing runs automatically (your choices are kept)", "Not paused", cfg.AutoPaused, v => cfg.AutoPaused = v);
            var last = Caption("");
            var live = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            var run = new Button { Content = "Run now", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(run, true);
            var stop = new Button { Content = "Stop now", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(stop);
            run.Click += async (_, _) => { if (rxReceiving || Sending) { await Msg("A transfer is running", "Automatic updates wait until the transfer is finished."); return; } if (!(cfg.AutoAppsOn || cfg.AutoDriversOn || cfg.AutoJunkOn)) { await Msg("Nothing is turned on", "Turn on at least one switch above first."); return; } _ = AutoTick(true); refreshHook(); };
            stop.Click += (_, _) => { try { autoCts?.Cancel(); } catch { } };
            var btns = new Grid { ColumnSpacing = 10 }; btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(stop, 1); btns.Children.Add(run); btns.Children.Add(stop);
            p.Children.Add(Card("Control", swPause, btns, live, last));

            var honest = Caption(cfg.TrayEnabled ? "Automatic work happens while Move It is running. The tray option is on, so Move It keeps running after you close the window."
                : "Automatic work only happens while Move It is running. Turn on the tray option in Settings to keep Move It running after you close the window.");
            p.Children.Add(honest);

            void Refresh()
            {
                bool any = cfg.AutoAppsOn || cfg.AutoDriversOn || cfg.AutoJunkOn;
                var col = cfg.AutoPaused ? StepAnim.Amber : any ? StepAnim.Green : StepAnim.Blue;
                head.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(34, col.R, col.G, col.B));
                var key = (cfg.AutoPaused ? "p" : any ? "a" : "o");
                if (key != iconKey) { iconKey = key; icon.Content = StepAnim.Icon(cfg.AutoPaused ? "\uE769" : "\uE895", col, cfg.AutoPaused || !any ? "bob" : "pulse"); }
                title.Text = cfg.AutoPaused ? "Automatic updates are paused" : any ? (autoBusy ? "Working now..." : "Automatic updates are on") : "Automatic updates are off";
                var parts = new List<string>(); if (cfg.AutoAppsOn) parts.Add("apps"); if (cfg.AutoDriversOn) parts.Add("drivers"); if (cfg.AutoJunkOn) parts.Add("junk cleaning");
                sub.Text = any ? "Looking after: " + string.Join(", ", parts) : "Turn on a switch below to let Move It look after your laptop.";
                last.Text = $"Last run:  apps {AutoWhen(cfg.AutoLastApps)}  •  drivers {AutoWhen(cfg.AutoLastDrivers)}  •  junk {AutoWhen(cfg.AutoLastJunk)}";
                live.Text = autoStatus;
                run.IsEnabled = !autoBusy; stop.IsEnabled = autoBusy;
            }
            refreshHook = Refresh; ModeUi(); loading = false; Refresh();
            ui = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; ui.Tick += (_, _) => Refresh(); ui.Start();
            await ShowToolPage("Automatic updates", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = p }, null, () => ui?.Stop());
        }
        finally { ui?.Stop(); dialogOpen = false; RefreshAutoSummary(); }
    });
}
