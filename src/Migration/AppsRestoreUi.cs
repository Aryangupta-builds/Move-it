using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// PHASE 12: "Install and restore apps". One window with three jobs:
//  1. reinstall the old laptop's apps from winget's official source (the user ticks which)
//  2. restore the settings of supported apps (VS Code, Windows Terminal, Notepad++, Git)
//  3. say what can NOT move and what to do by hand, and offer the driver updater (drivers are never copied)
// Nothing is installed or restored without a click. Program Files is never copied.
public sealed partial class MainWindow
{
    bool arBusy;
    readonly StringBuilder arLog = new();

    ContentDialog ArDialog(string title, object content) => new()
    {
        Title = title, Content = content, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
    };

    async void AppsRestore_Click(object s, RoutedEventArgs e) => await AppsRestoreFlow();

    async Task AppsRestoreFlow()
    {
        if (arBusy || dialogOpen) return;
        arBusy = true; arLog.Clear();
        try
        {
            var recv = savedTo != "" ? savedTo : dest;
            var folder = Path.Combine(recv, "AppList");
            var json = Path.Combine(folder, "apps.json");
            var oldApps = await Task.Run(() => SoftwareInventory.ParseExport(Path.Combine(folder, "installed_apps.txt")));
            int other = 0;
            var ids = File.Exists(json) ? await Task.Run(() => Winget.ParseIds(json, out other)) : new List<string>();
            var oldVer = File.Exists(json) ? await Task.Run(() => Winget.ParseVersions(json)) : new Dictionary<string, string>();
            bool sameVersion = false;
            var localApps = await Task.Run(SoftwareInventory.ReadLocal);
            var settingsPlan = await Task.Run(() => AppSettingsRestore.Plan(recv, localApps));
            if (ids.Count == 0 && settingsPlan.Count == 0 && oldApps.Count == 0)
            {
                await Msg("Nothing to install or restore", "The received folder has no app list and no app settings from the old laptop. Run a complete migration with \"Installed apps list\" and \"Development data\" ticked first.");
                return;
            }

            // 1. ask winget (official source) about every app of the old laptop: installed here / installer that fits this laptop / not available
            var state = new Dictionary<string, WgState>(StringComparer.OrdinalIgnoreCase);
            if (ids.Count > 0)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
                int done = 0; var gate = new SemaphoreSlim(3);
                ShowToolStatus($"Asking winget 0/{ids.Count}…", 0);
                var jobs = ids.Select(async id =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var st = cts.IsCancellationRequested ? WgState.Unchecked : await Winget.CheckAsync(id, cts.Token);
                        lock (state) state[id] = st;
                    }
                    finally { gate.Release(); var n = Interlocked.Increment(ref done); ShowToolStatus($"Asking winget {n}/{ids.Count}…", n * 100.0 / ids.Count); }
                }).ToList();
                try { await Task.WhenAll(jobs); } finally { HideToolStatus(); }
            }

            var limits = AppLimits.Build(oldApps);
            string pc = $"This laptop: {OsInfo.Name(Environment.OSVersion.VersionString)}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}. winget only offers an installer that fits this laptop (CPU type and Windows version).";
            while (true)
            {
                var boxes = new List<(CheckBox Box, string Id)>();
                var rows = new StackPanel { Spacing = 2 };
                foreach (var id in ids.OrderBy(i => state.TryGetValue(i, out var x) && x == WgState.Installable ? 0 : 1).ThenBy(i => i, StringComparer.OrdinalIgnoreCase))
                {
                    var st = state.TryGetValue(id, out var v) ? v : WgState.Unchecked;
                    var cb = new CheckBox { Content = $"{id}  •  {Winget.Label(st)}", IsChecked = st == WgState.Installable, IsEnabled = st == WgState.Installable, MinWidth = 0 };
                    if (st == WgState.Installable) boxes.Add((cb, id));
                    rows.Children.Add(cb);
                }
                int installable = boxes.Count, ready = ids.Count(i => state.TryGetValue(i, out var x) && x == WgState.Installed);
                var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = pc + "\n\n" + (ids.Count == 0
                    ? "The old laptop sent no winget list (winget was not available there, or \"Installed apps list\" was not ticked)."
                    : $"{ids.Count} app(s) in the old laptop's winget list: {ready} already installed here, {installable} can be installed now, {ids.Count - ready - installable} cannot be installed from winget." +
                      (other > 0 ? $"\n{other} more app(s) come from other sources (Microsoft Store ...) and are not installed by Move It." : "")) };
                var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12, Text = "The newest version from the official source is installed (not the old version number). An installer may ask for administrator permission. Licences and sign-ins are never transferred." };
                var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
                panel.Children.Add(head);
                if (ids.Count > 0) panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 190, Content = rows });
                panel.Children.Add(note);
                CheckBox? verBox = null;
                if (installable > 0 && oldVer.Count > 0)
                {
                    verBox = new CheckBox { Content = "Try the same version as on the old laptop (older versions can lack security fixes; if one is not available the newest is installed)", IsChecked = sameVersion };
                    panel.Children.Add(verBox);
                }
                int okSteps = settingsPlan.Count(x => x.Skip == null);
                panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = settingsPlan.Count == 0 ? "No app settings were found in the received folder." : $"App settings found: {string.Join(", ", settingsPlan.Select(x => x.App.Name).Distinct())}. {okSteps} file(s) can be restored now." });
                panel.Children.Add(new Expander { Header = "What cannot move, and what to do by hand", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 220, Content = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Text = AppLimits.Text(limits) } } });

                var dlg = ArDialog("Install and restore apps", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = panel });
                dlg.PrimaryButtonText = installable > 0 ? $"Install ticked ({installable})" : ""; dlg.IsPrimaryButtonEnabled = installable > 0;
                dlg.SecondaryButtonText = settingsPlan.Count > 0 ? "Restore app settings" : ""; dlg.CloseButtonText = "Close"; dlg.DefaultButton = ContentDialogButton.Close;
                void Recount() { int n = boxes.Count(b => b.Box.IsChecked == true); dlg.PrimaryButtonText = $"Install ticked ({n})"; dlg.IsPrimaryButtonEnabled = n > 0; }
                foreach (var b in boxes) { b.Box.Checked += (_, _) => Recount(); b.Box.Unchecked += (_, _) => Recount(); }
                if (installable > 0) Recount();
                var r = await dlg.ShowAsync();
                if (verBox != null) sameVersion = verBox.IsChecked == true;

                if (r == ContentDialogResult.Primary)
                {
                    var todo = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id).ToList();
                    var res = await ArInstall(todo, sameVersion ? oldVer : null);
                    foreach (var x in res) { arLog.AppendLine($"{(x.Ok ? "Installed" : "Not installed")}  {x.Id}  ({x.Note})"); if (x.Ok) { state[x.Id] = WgState.Installed; } }
                    int good = res.Count(x => x.Ok);
                    await Msg("Install finished", $"{good} of {todo.Count} app(s) installed and confirmed by winget." + (good < todo.Count ? "\n\nNot installed:\n" + Some(res.Where(x => !x.Ok).Select(x => x.Id + ": " + x.Note)) : "") +
                        (res.Count < todo.Count ? $"\n\n{todo.Count - res.Count} app(s) were not tried because you stopped." : "") + "\n\nNext: restore their settings (open this window again) and check the drivers.");
                    localApps = await Task.Run(SoftwareInventory.ReadLocal);
                    settingsPlan = await Task.Run(() => AppSettingsRestore.Plan(recv, localApps));   // an app installed just now can be restored now
                    continue;
                }
                if (r == ContentDialogResult.Secondary)
                {
                    var plan = settingsPlan.ToList(); var ok = plan.Where(x => x.Skip == null).ToList(); var bad = plan.Where(x => x.Skip != null).ToList();
                    string txt = $"{ok.Count} file(s) will be restored for: {string.Join(", ", ok.Select(x => x.App.Name).Distinct())}.\nA file that already exists and differs is first copied next to itself as \".moveit-backup-<time>\". Nothing is deleted." +
                        (bad.Count > 0 ? "\n\nLeft out:\n" + Some(bad.Select(x => x.App.Name + ": " + x.Skip).Distinct()) : "");
                    if (ok.Count == 0) { await Msg("Nothing to restore now", txt); settingsPlan = await Task.Run(() => AppSettingsRestore.Plan(recv, localApps)); continue; }
                    if (!await Confirm("Restore app settings?", txt, "Restore", "Cancel")) continue;
                    var rr = await Task.Run(() => AppSettingsRestore.Apply(plan));
                    foreach (var l in rr.Lines) arLog.AppendLine(l);
                    await Msg("Settings restored", $"{rr.Restored} restored, {rr.Same} already the same, {rr.Skipped} left out, {rr.Failed} failed." + (rr.Failed > 0 ? "\n\n" + Some(rr.Lines.Where(l => l.StartsWith("Failed"))) : ""));
                    settingsPlan = await Task.Run(() => AppSettingsRestore.Plan(recv, localApps));
                    continue;
                }
                break;
            }

            // report file (same folder as the other Move It reports)
            try
            {
                if (arLog.Length > 0)
                {
                    Directory.CreateDirectory(ReportStore.Folder);
                    var f = Path.Combine(ReportStore.Folder, $"apps-and-settings-{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                    await File.WriteAllTextAsync(f, "Move It apps and settings\r\n\r\n" + arLog.ToString() + "\r\nWhat cannot move:\r\n" + AppLimits.Text(limits));
                }
            }
            catch { }

            // drivers are never copied: offer the Phase 10 updater
            if (await Confirm("Drivers", "Drivers are never copied from the old laptop. Check this laptop for driver updates now? (Same as Settings > Auto updater for drivers.)", "Check drivers", "Not now"))
            {
                arBusy = false;
                DriverUpdates_Click(this, null!);
                return;
            }
        }
        catch (Exception ex) { await Msg("Could not finish", ex.Message); }
        finally { arBusy = false; }
    }

    // One app after the other. "Stop after this app" ends the loop after the running installer; the running installer is not killed.
    async Task<List<(string Id, bool Ok, string Note)>> ArInstall(List<string> todo, Dictionary<string, string>? oldVer = null)
    {
        var res = new List<(string, bool, string)>(); bool stop = false;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Starting…" };
        var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, todo.Count), Value = 0 };
        var log = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 };
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 }; panel.Children.Add(status); panel.Children.Add(bar); panel.Children.Add(log);
        var dlg = ArDialog("Installing apps", panel); dlg.CloseButtonText = "Stop after this app";
        dlg.CloseButtonClick += (_, a) => { a.Cancel = true; stop = true; dlg.CloseButtonText = ""; status.Text = "Stopping after the app that is running…"; };
        dlg.Opened += async (_, _) =>
        {
            try
            {
                for (int i = 0; i < todo.Count && !stop; i++)
                {
                    status.Text = $"Installing {i + 1} of {todo.Count}: {todo[i]}"; bar.Value = i;
                    string? ov = null; if (oldVer != null && oldVer.TryGetValue(todo[i], out var vv)) ov = vv;
                    var r = await Winget.InstallAsync(todo[i], CancellationToken.None, ov);
                    res.Add((todo[i], r.Ok, r.Ok ? r.Note + ", confirmed" : r.Note));
                    log.Text += (r.Ok ? "Installed  " : "Not installed  ") + todo[i] + "\n";
                }
                bar.Value = todo.Count;
            }
            catch (Exception ex) { log.Text += "Error: " + ex.Message + "\n"; }
            finally { dlg.Hide(); }
        };
        await dlg.ShowAsync();
        return res;
    }
}
