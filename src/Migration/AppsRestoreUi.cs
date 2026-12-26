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

    ContentDialog ArDialog(string title, object content) => new MiDialog
    {
        Title = title, Content = content, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
    };

    async void AppsRestore_Click(object s, RoutedEventArgs e) => await AppsRestoreFlow();

    async Task AppsRestoreFlow()
    {
        if (arBusy || dialogOpen) return;
        arBusy = true; arLog.Clear(); MigrationReport.Begin();
        try
        {
            var recv = savedTo != "" ? savedTo : dest;
            var folder = Path.Combine(recv, "AppList");
            var json = Path.Combine(folder, "apps.json");
            var oldApps = await Task.Run(() => SoftwareInventory.ParseExport(Path.Combine(folder, "installed_apps.txt")));
            int other = 0;
            bool canInstall = StoreEdition.Allows(StoreFeature.WingetInstall);
            if (canInstall && File.Exists(json)) canInstall = await WingetConsent();   // "Not now": the Store search rows are shown instead
            var ids = canInstall && File.Exists(json) ? await Task.Run(() => Winget.ParseIds(json, out other)) : new List<string>();
            var oldVer = File.Exists(json) ? await Task.Run(() => Winget.ParseVersions(json)) : new Dictionary<string, string>();
            bool sameVersion = false;
            var localApps = await Task.Run(SoftwareInventory.ReadLocal);
            var settingsPlan = await Task.Run(() => AppSettingsRestore.Plan(recv, localApps));
            if (ids.Count == 0 && settingsPlan.Count == 0 && oldApps.Count == 0 && !canInstall)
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
            bool autoAll = false; ContentDialog? open = null;
            var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // "Popular apps" ticks, kept while the window is shown again
            while (true)
            {
                var boxes = new List<(CheckBox Box, string Id)>();
                var rows = new StackPanel { Spacing = 2 };
                var searchable = new List<(CheckBox Box, string Text)>();   // every app checkbox, for the search box
                foreach (var id in ids.OrderBy(i => state.TryGetValue(i, out var x) && x == WgState.Installable ? 0 : 1).ThenBy(i => i, StringComparer.OrdinalIgnoreCase))
                {
                    var st = state.TryGetValue(id, out var v) ? v : WgState.Unchecked;
                    var cb = new CheckBox { Content = $"{id}  •  {Winget.Label(st)}", IsChecked = st == WgState.Installable, IsEnabled = st == WgState.Installable, MinWidth = 0 };
                    if (st == WgState.Installable) boxes.Add((cb, id));
                    searchable.Add((cb, id));
                    rows.Children.Add(cb);
                }
                int installable = boxes.Count, ready = ids.Count(i => state.TryGetValue(i, out var x) && x == WgState.Installed);
                if (!canInstall)
                    foreach (var app in oldApps) rows.Children.Add(ArStoreRow(app.Name));
                var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = pc + "\n\n" + (!canInstall
                    ? $"{oldApps.Count} app(s) were on the old laptop. Tap \"Find in Store\" for each one you want. Some are only available from their maker."
                    : ids.Count == 0 && oldApps.Count == 0
                    ? "Tick the apps you want under \"Popular apps\", then press Install."
                    : ids.Count == 0
                    ? "The old laptop sent no winget list (winget was not available there, or \"Installed apps list\" was not ticked)."
                    : $"{ids.Count} app(s) in the old laptop's winget list: {ready} already installed here, {installable} can be installed now, {ids.Count - ready - installable} cannot be installed from winget." +
                      (other > 0 ? $"\n{other} more app(s) come from other sources (Microsoft Store ...) and are not installed by Move It." : "")) };
                var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12, Text = "The newest version from the official source is installed (not the old version number). An installer may ask for administrator permission. Licences and sign-ins are never transferred." };
                var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
                panel.Children.Add(head);
                if (installable > 0)   // Automatic mode: everything that fits this laptop, without ticking one by one
                {
                    var auto = new Button { Content = $"Automatic: install all ({installable})" };
                    auto.Click += (_, _) => { autoAll = true; foreach (var b in boxes) b.Box.IsChecked = true; open?.Hide(); };
                    panel.Children.Add(auto);
                    panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Text = "Automatic takes every app that fits. Manual: tick the apps you want, then press Install. You confirm the list and the terms once." });
                }
                if (StoreEdition.IsStore && canInstall && oldApps.Count > 0)   // manual way: opening the Store never counts as installed
                {
                    var find = new StackPanel { Spacing = 2 };
                    foreach (var app in oldApps) find.Children.Add(ArStoreRow(app.Name));
                    panel.Children.Add(new Expander { Header = "Get an app from the Microsoft Store instead", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 190, Content = find } });
                }
                TextBox? search = null;
                if (ids.Count + BulkCatalog.All.Count > 12 && canInstall)   // a long list: let the person find an app by name, id or group
                {
                    search = new TextBox { PlaceholderText = "Search apps", Margin = new Thickness(0, 0, 0, 2) };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search apps");
                    panel.Children.Add(search);
                }
                if (rows.Children.Count > 0) panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 190, Content = rows });
                var popular = new List<(CheckBox Box, CatalogApp App)>();
                if (canInstall)
                {
                    var cat = new StackPanel { Spacing = 2 };
                    foreach (var group in BulkCatalog.All.Where(a => !ids.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).GroupBy(a => a.Group))
                    {
                        cat.Children.Add(new TextBlock { Text = group.Key, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
                        foreach (var a in group)
                        {
                            var cb = new CheckBox { Content = a.Name, IsChecked = picked.Contains(a.Id), MinWidth = 0 };
                            popular.Add((cb, a)); searchable.Add((cb, a.Name + " " + a.Id + " " + group.Key)); cat.Children.Add(cb);
                        }
                    }
                    panel.Children.Add(new Expander { Header = "Popular apps", IsExpanded = installable == 0 || picked.Count > 0, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220, Content = cat } });
                }
                panel.Children.Add(note);
                CheckBox? verBox = null;
                if (installable > 0 && oldVer.Count > 0)   // only the old laptop's apps have an old version
                {
                    verBox = new CheckBox { Content = "Try the same version as on the old laptop (older versions can lack security fixes; if one is not available the newest is installed)", IsChecked = sameVersion };
                    panel.Children.Add(verBox);
                }
                int okSteps = settingsPlan.Count(x => x.Skip == null);
                panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = settingsPlan.Count == 0 ? "No app settings were found in the received folder." : $"App settings found: {string.Join(", ", settingsPlan.Select(x => x.App.Name).Distinct())}. {okSteps} file(s) can be restored now." });
                panel.Children.Add(new Expander { Header = "What cannot move, and what to do by hand", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 220, Content = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Text = AppLimits.Text(limits) } } });

                var dlg = open = ArDialog("Install and restore apps", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = panel });
                bool canPick = installable > 0 || popular.Count > 0;
                dlg.SecondaryButtonText = settingsPlan.Count > 0 ? "Restore app settings" : ""; dlg.CloseButtonText = "Close"; dlg.DefaultButton = ContentDialogButton.Close;
                void Recount()
                {
                    int n = boxes.Count(b => b.Box.IsChecked == true) + popular.Count(b => b.Box.IsChecked == true);
                    dlg.PrimaryButtonText = canPick ? $"Install ({n})" : ""; dlg.IsPrimaryButtonEnabled = n > 0;
                }
                foreach (var b in boxes.Select(x => x.Box).Concat(popular.Select(x => x.Box))) { b.Checked += (_, _) => Recount(); b.Unchecked += (_, _) => Recount(); }
                Recount();
                if (search != null)
                {
                    var box = search;
                    box.TextChanged += (_, _) =>
                    {
                        var q = box.Text.Trim();
                        foreach (var (cb, text) in searchable)
                            cb.Visibility = q.Length == 0 || text.Contains(q, StringComparison.OrdinalIgnoreCase) || (cb.Content as string ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                    };
                }
                var r = await dlg.ShowAsync();
                if (autoAll) { autoAll = false; r = ContentDialogResult.Primary; }
                if (verBox != null) sameVersion = verBox.IsChecked == true;
                picked = popular.Where(b => b.Box.IsChecked == true).Select(b => b.App.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

                if (r == ContentDialogResult.Primary)
                {
                    var todo = boxes.Where(b => b.Box.IsChecked == true)
                        .Select(b => new BulkJob { Id = b.Id, Name = b.Id, Version = sameVersion && oldVer.TryGetValue(b.Id, out var vv) ? vv : null })
                        .Concat(popular.Where(b => b.Box.IsChecked == true).Select(b => b.App.ToJob()))
                        .ToList();
                    if (!await BulkInstallFlow(todo)) continue;
                    foreach (var j in todo) { arLog.AppendLine($"{BulkText(j.State)}  {j.Id}" + (j.Note == "" ? "" : $"  ({j.Note})")); if (j.Done) { state[j.Id] = WgState.Installed; picked.Remove(j.Id); } }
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
                    if (rr.Restored > 0) MigrationReport.Record(ReportGroup.AutoApplied, $"{rr.Restored} app settings file(s) restored (older files kept as .moveit-backup)");
                    if (rr.Failed > 0) MigrationReport.Record(ReportGroup.NeedsManualStep, $"{rr.Failed} app settings file(s) could not be restored");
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

            if (MigrationReport.HasEntries)   // what was installed, restored and left for you, in one place
            {
                var mp = MigrationReport.SaveReceiver();
                await Msg("Migration report", MigrationReport.Receiver() + (mp != null ? "\nSaved: " + mp : ""));
            }

            // drivers are never copied: offer the Phase 10 updater
            if (StoreEdition.Allows(StoreFeature.DriverScan) && await Confirm("Drivers", "Drivers are never copied from the old laptop. Check this laptop for driver updates now? (Same as Settings > Auto updater for drivers.)", "Check drivers", "Not now"))
            {
                arBusy = false;
                DriverUpdates_Click(this, null!);
                return;
            }
        }
        catch (Exception ex) { await Msg("Could not finish", Plain.Why(ex)); }
        finally { arBusy = false; }
    }

    // Store edition: the person installs from the Microsoft Store; Move It only opens the search
    UIElement ArStoreRow(string name)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var find = new Button { Content = "Find in Store" };
        find.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-windows-store://search/?query=" + Uri.EscapeDataString(name)));
        Grid.SetColumn(find, 1); row.Children.Add(find);
        return row;
    }
}
