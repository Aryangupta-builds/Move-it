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
        autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };   // first look one minute after start, then every 10 minutes
        autoTimer.Tick += async (_, _) => { autoTimer!.Interval = TimeSpan.FromMinutes(10); await AutoTick(false); };
        autoTimer.Start();
    }

    // true = a network is connected and it is not metered (Wi-Fi or cable, not a mobile data plan)
    static bool NetworkIsFastAndFree()
    {
        try
        {
            var p = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (p == null || p.GetNetworkConnectivityLevel() != Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess) return false;
            var cost = p.GetConnectionCost();
            if (cost.NetworkCostType != Windows.Networking.Connectivity.NetworkCostType.Unrestricted) return false;
            if (p.IsWwanConnectionProfile) return false;
            return true;
        }
        catch { return false; }
    }

    bool AutoTimeOk() => cfg.AutoSmart ? NetworkIsFastAndFree() : DateTime.Now.Hour >= cfg.AutoHour && NetworkIsFastAndFree();

    static bool DueDaily(DateTime last) => last.Date < DateTime.Now.Date && (DateTime.Now - last).TotalHours >= 12;

    async Task AutoTick(bool force)
    {
        if (autoBusy) return;
        if (!force)
        {
            if (cfg.AutoPaused || !(cfg.AutoAppsOn || cfg.AutoDriversOn || cfg.AutoJunkOn)) return;
            if (rxReceiving || Sending) return;   // never during a transfer
            if (!AutoTimeOk()) return;
        }
        bool doApps = force ? cfg.AutoAppsOn : cfg.AutoAppsOn && DueDaily(cfg.AutoLastApps);
        bool doDrv = force ? cfg.AutoDriversOn : cfg.AutoDriversOn && DueDaily(cfg.AutoLastDrivers);
        bool doJunk = force ? cfg.AutoJunkOn : cfg.AutoJunkOn && (DateTime.Now - cfg.AutoLastJunk).TotalDays >= 7;
        if (!doApps && !doDrv && !doJunk) return;

        autoBusy = true; autoCts = new CancellationTokenSource(); var ct = autoCts.Token;
        var done = new List<string>();
        try
        {
            if (doApps)
            {
                autoStatus = "Looking for outdated apps...";
                int ok = 0, total = 0;
                try
                {
                    var list = ParseWinget(await RunWinget(ct, "upgrade", "--source", "winget"));
                    total = list.Count;
                    foreach (var a in list)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (rxReceiving || Sending) break;
                        autoStatus = $"Updating {a.Name} ({ok + 1} of {total})...";
                        if (await AutoWingetUpgrade(a.Id, ct)) ok++;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                cfg.AutoLastApps = DateTime.Now;
                done.Add(total == 0 ? "Apps: all up to date" : $"Apps: {ok} of {total} updated");
            }
            if (doDrv)
            {
                autoStatus = "Looking for driver updates...";
                try
                {
                    var found = await DriverEngine.ScanAsync(ct);
                    if (found.Count == 0) done.Add("Drivers: all up to date");
                    else if (DriverEngine.IsAdmin())
                    {
                        autoStatus = $"Installing {found.Count} driver update(s)...";
                        var r = await DriverEngine.InstallAsync(found.Select(x => x.Id), true, ct);
                        done.Add(r.Ok ? $"Drivers: {r.Installed} installed" + (r.Reboot ? " (restart needed)" : "") : "Drivers: " + r.Error);
                    }
                    else done.Add($"Drivers: {found.Count} update(s) found. Open Auto updater for drivers to install them.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { done.Add("Drivers: " + ex.Message); }
                // the maker apps from "Set up graphics card and accessories" (NVIDIA App, Intel DSA, G HUB, Synapse ...) that winget says are outdated
                try
                {
                    autoStatus = "Looking for newer maker apps...";
                    var outdated = ParseWinget(await RunWinget(ct, "upgrade", "--source", "winget"));
                    var mine = GearCatalog.WingetIds();
                    var gearUp = outdated.Where(a => mine.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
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
                    long freed = await Task.Run(() =>
                    {
                        long f = 0;
                        foreach (var g in JunkCleaner.Groups().Where(x => x.Default)) { JunkCleaner.Scan(g, ct); f += JunkCleaner.Clean(g, ct).freed; }
                        return f;
                    }, ct);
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
        try
        {
            var psi = new ProcessStartInfo("winget") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var x in new[] { "upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity" }) psi.ArgumentList.Add(x);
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
            var parts = new List<string>(); if (cfg.AutoAppsOn) parts.Add("apps"); if (cfg.AutoDriversOn) parts.Add("drivers"); if (cfg.AutoJunkOn) parts.Add("junk cleaning");
            AutoRow.Caption = parts.Count == 0 ? "Off. Let Move It update apps and drivers and clean junk by itself"
                : cfg.AutoPaused ? "Paused (" + string.Join(", ", parts) + " are set up)"
                : "On: " + string.Join(", ", parts);
        }
        catch { }
    }

    static string AutoWhen(DateTime d) => d == DateTime.MinValue ? "never" : d.Date == DateTime.Now.Date ? "today " + d.ToString("HH:mm") : d.ToString("d MMM, HH:mm");

    async void AutoUpdates_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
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
                t.Toggled += (_, _) => { if (loading) return; set(t.IsOn); SaveSettings(); refreshHook(); };
                return t;
            }
            Border Card(string heading, params UIElement[] items)
            {
                var sp = new StackPanel { Spacing = 8 }; sp.Children.Add(new TextBlock { Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16 });
                foreach (var i in items) sp.Children.Add(i);
                return new Border { Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 128, 128, 128)), Child = sp };
            }

            var swApps = Sw("Update my apps", "On: outdated apps are updated by themselves (winget, official source)", "Off", cfg.AutoAppsOn, v => cfg.AutoAppsOn = v);
            var swDrv = Sw("Update my drivers", "On: drivers are looked for by themselves", "Off", cfg.AutoDriversOn, v => cfg.AutoDriversOn = v);
            var drvNote = Caption("Also keeps the maker apps you set up in Auto updater for drivers (NVIDIA App, Intel, Logitech, Razer and others) up to date. " + (DriverEngine.IsAdmin() ? "Move It runs as administrator, so driver updates found by Windows Update are installed by themselves." : "Move It does not run as administrator, so driver updates found by Windows Update are only announced. You install them with one press."));
            var swJunk = Sw("Clean junk files", "On: about once a week, only the safe list ticked by default", "Off", cfg.AutoJunkOn, v => cfg.AutoJunkOn = v);
            p.Children.Add(Card("What to do automatically", swApps, swDrv, drvNote, swJunk));

            var mode = new RadioButtons { Header = "When" };
            mode.Items.Add("Smart: when a fast network is connected (Wi-Fi or cable, not a mobile data plan)");
            mode.Items.Add("At a fixed time, once a day");
            mode.SelectedIndex = cfg.AutoSmart ? 0 : 1;
            var hour = new ComboBox { Header = "Start after", MinWidth = 140 };
            for (int h = 0; h < 24; h++) hour.Items.Add($"{h:00}:00");
            hour.SelectedIndex = Math.Clamp(cfg.AutoHour, 0, 23);
            void ModeUi() { hour.Visibility = cfg.AutoSmart ? Visibility.Collapsed : Visibility.Visible; }
            mode.SelectionChanged += (_, _) => { if (loading) return; cfg.AutoSmart = mode.SelectedIndex == 0; SaveSettings(); ModeUi(); };
            hour.SelectionChanged += (_, _) => { if (loading || hour.SelectedIndex < 0) return; cfg.AutoHour = hour.SelectedIndex; SaveSettings(); };
            var swNotify = Sw("Notifications", "On: Windows shows what was updated, found or cleaned", "Off: work in silence", cfg.AutoNotify, v => cfg.AutoNotify = v);
            p.Children.Add(Card("When to run", mode, hour, swNotify));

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
            await ShowToolPage("Automatic updates", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p }, null, () => ui?.Stop());
        }
        finally { ui?.Stop(); dialogOpen = false; RefreshAutoSummary(); }
    });
}
