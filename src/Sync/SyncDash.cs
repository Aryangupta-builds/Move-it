using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Spec 20: saved folder pairs. A pair is only stored after the user finished the consent/setup flow and agreed to save it. Nothing here syncs by itself.
public sealed class SyncPair
{
    public string A { get; set; } = ""; public string B { get; set; } = "";
    public bool TwoWay { get; set; }
    public bool Paused { get; set; }
    public bool Remote { get; set; }             // B is a folder on the other laptop (reached over MoveIt). The pairing code is NEVER stored: it is asked at every sync.
    public string RemoteName { get; set; } = "";  // other laptop name + its allowed folder name, e.g. "LAPTOP-B"
    public string RemoteRoot { get; set; } = "";
    public bool AutoApply { get; set; }          // explicit consent given: copies NEW/MODIFIED files only (old version kept in .moveit-sync-trash); never deletes, never touches conflicts
    public bool AutoCheck { get; set; }          // periodic CHECK only (shows pending changes); it never copies or deletes
    public DateTime? LastSync { get; set; }
    public string LastResult { get; set; } = "";
    public int LastErrors { get; set; }
    public int LastPending { get; set; } = -1;   // -1 = not checked
    public DateTime? LastChecked { get; set; }
}

public static class SyncPairStore
{
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "sync_pairs.json");
    static bool Same(SyncPair p, string a, string b) => string.Equals(p.A, a, StringComparison.OrdinalIgnoreCase) && string.Equals(p.B, b, StringComparison.OrdinalIgnoreCase);

    public static List<SyncPair> Load() { try { return File.Exists(FilePath) ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJson.Default.ListSyncPair) ?? new() : new(); } catch { return new(); } }
    public static void Save(List<SyncPair> l)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); var tmp = FilePath + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(l, AppJson.Default.ListSyncPair)); File.Move(tmp, FilePath, true); } catch { }
    }
    public static string RemoteKey(string name, string root) => "moveit://" + name + "/" + root;
    public static void Add(string a, string b, bool two, string? remoteName = null, string? remoteRoot = null)
    { var l = Load(); if (!l.Any(p => Same(p, a, b))) { l.Add(new SyncPair { A = a, B = b, TwoWay = two, Remote = remoteName != null, RemoteName = remoteName ?? "", RemoteRoot = remoteRoot ?? "" }); Save(l); } }
    public static bool Exists(string a, string b) => Load().Any(p => Same(p, a, b));
    public static void Touch(string a, string b, bool two, string result, int errors)
    {
        var l = Load(); var p = l.FirstOrDefault(x => Same(x, a, b)); if (p == null) return;
        p.LastSync = DateTime.Now; p.LastResult = result; p.LastErrors = errors; p.TwoWay = two; Save(l);
    }
    public static void Remove(SyncPair x) { var l = Load(); l.RemoveAll(p => Same(p, x.A, x.B)); Save(l); }
}

public sealed partial class MainWindow
{
    Microsoft.UI.Dispatching.DispatcherQueueTimer? syncTimer; bool syncChecking;

    // Periodic check only, and only for pairs the user switched on. Never copies, replaces or deletes. Not real-time.
    void InitSyncWatch()
    {
        syncTimer = DispatcherQueue.CreateTimer(); syncTimer.Interval = TimeSpan.FromMinutes(15);
        syncTimer.Tick += async (_, _) =>
        {
            if (syncChecking || Sending || rxReceiving) return;
            var list = SyncPairStore.Load(); if (!list.Any(p => p.AutoCheck && !p.Paused && !p.Remote)) return;
            syncChecking = true;
            try
            {
                foreach (var p in list.Where(x => x.AutoCheck && !x.Paused && !x.Remote))
                {
                    int n = await Task.Run(async () =>
                    {
                        try
                        {
                            if (!Directory.Exists(p.A) || !Directory.Exists(p.B)) return -1;
                            var last = FolderSync.LoadState(p.A, p.B); using var la = new LocalSide(p.A); using var lb = new LocalSide(p.B);
                            var plan = await FolderSync.PlanAsync(la, lb, last, p.TwoWay, CancellationToken.None);
                            if (p.AutoApply && plan.Copies.Count > 0)
                            {
                                long fb = Net.FreeSpace(p.B), fa = Net.FreeSpace(p.A);
                                if ((fb < 0 || plan.CopyBytes <= fb) && (!p.TwoWay || fa < 0 || plan.CopyBytes <= fa))
                                {
                                    plan.Deletions.Clear();   // deletions are never automatic
                                    var (st, errs, copied) = await FolderSync.ApplyAsync(la, lb, plan, last, null, true, null, CancellationToken.None);
                                    FolderSync.SaveState(p.A, p.B, st);
                                    try { Directory.CreateDirectory(ReportStore.Folder); File.AppendAllText(Path.Combine(ReportStore.Folder, "folder-sync-history.txt"), $"{DateTime.Now:g} | AUTO | {p.A} -> {p.B} | copied {copied}, errors {errs.Count}\n"); } catch { }
                                    p.LastSync = DateTime.Now; p.LastResult = errs.Count == 0 ? "Auto sync finished" : "Auto sync with errors"; p.LastErrors = errs.Count;
                                    return plan.Conflicts.Count;
                                }
                            }
                            return plan.Pending;
                        }
                        catch { return -1; }
                    });
                    p.LastPending = n; p.LastChecked = DateTime.Now;
                }
                var fresh = SyncPairStore.Load();   // keep changes the user made meanwhile
                foreach (var p in list) { var f = fresh.FirstOrDefault(x => x.A == p.A && x.B == p.B); if (f != null) { f.LastPending = p.LastPending; f.LastChecked = p.LastChecked; f.LastSync = p.LastSync ?? f.LastSync; if (p.LastResult != "") f.LastResult = p.LastResult; f.LastErrors = p.LastErrors; } }
                SyncPairStore.Save(fresh);
            }
            finally { syncChecking = false; }
        };
        syncTimer.Start();
    }

    async Task OfferSavePair(string a, string b, bool two)
    {
        if (SyncPairStore.Exists(a, b)) return;
        if (await Confirm("Add to the Folder Sync dashboard?", "The dashboard lets you run Sync now, pause, resume or stop this pair and see its history. A saved pair never syncs by itself. You can stop it any time.", "Save pair", "Don't save"))
            { SyncPairStore.Add(a, b, two); FolderIcons.AutoSyncIcon(a); FolderIcons.AutoSyncIcon(b); }
    }

    static async Task<string> PairStatus(SyncPair p)
    {
        if (p.Paused) return "Status: Paused";
        if (p.Remote) return $"Status: Remote pair with {p.RemoteName}. It is checked only when you press Sync now (the other laptop must be on its Receive screen, have allowed Folder Sync, and you enter its code).";
        return await Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(p.A) || !Directory.Exists(p.B)) return "Status: Disconnected (a folder is not reachable)";
                var plan = FolderSync.Plan(p.A, p.B, FolderSync.LoadState(p.A, p.B), p.TwoWay);
                int Count(ChangeKind k) => plan.Copies.Count(c => c.Kind == k);
                return $"Status: Ready\nPending changes: {plan.Pending}\nNew files: {Count(ChangeKind.New)}\nModified files: {Count(ChangeKind.Modified)}\nRenamed: {Count(ChangeKind.Renamed)}\nConflicts: {plan.Conflicts.Count}\nDeletions to review: {plan.Deletions.Count}";
            }
            catch (Exception ex) { return "Status: Error: " + ex.Message; }
        });
    }

    // Folder Sync dashboard: now a normal page inside the app (ToolPage), not a pop-up. Every action runs on the page and then the page is redrawn.
    // Small questions (Confirm / Msg) still use short pop-up confirmations, which is fine.
    async void SyncDash_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        int idx = 0; bool closed = false, busy = false;
        var pairs = new List<SyncPair>();
        var host = new StackPanel { Spacing = 10, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };

        SyncPair? Cur() => pairs.Count == 0 ? null : pairs[Math.Clamp(idx, 0, pairs.Count - 1)];
        void Mutate(Action<SyncPair> f)
        {
            var c = Cur(); if (c == null) return;
            var l = SyncPairStore.Load(); var q = l.FirstOrDefault(x => x.A == c.A && x.B == c.B);
            if (q != null) { f(q); SyncPairStore.Save(l); }
        }

        // the two ways to make a pair: two equal cards side by side
        FrameworkElement NewPair()
        {
            Button Make(string glyph, string tile, string title, string line, RoutedEventHandler open)
            {
                var row = new StackPanel { Spacing = 8 };
                var icon = ATile(glyph, tile, 40); icon.HorizontalAlignment = HorizontalAlignment.Left;
                row.Children.Add(icon); row.Children.Add(ATb(title, "MiSubhead", 1, true)); row.Children.Add(ATb(line, "MiCaption", 0.7, true));
                var b = new Button { Style = (Style)Application.Current.Resources["CardButton"], Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(18), CornerRadius = new CornerRadius(18) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, title + ". " + line);
                b.Click += (_, _) => FromDash(open, SyncDash_Click); return b;
            }
            return ToolCols(Make("\uE968", "TileTeal", "Pair with the other laptop", "Over the Move It connection.", SyncRemote_Click),
                            Make("\uE8B7", "TileBlue", "Pair two folders here", "Both folders are on this laptop.", Sync_Click), 12, 0);
        }

        // one card per saved pair: where from and to, state, Sync now, a menu and the two automatic switches
        FrameworkElement PairCard(int n, TextBlock status)
        {
            var pair = pairs[n];
            var body = new StackPanel { Spacing = 10 };
            var head = new Grid { ColumnSpacing = 14 };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            head.Children.Add(ATile("\uE895", pair.Paused ? "TileAmber" : "TileTeal", 44));
            var names = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (text, style) in new[] { (pair.A, "MiSubhead"), ($"{(pair.TwoWay ? "↔" : "→")}  {pair.B}", "MiCaption") })
            {
                var line = ATb(text, style, 1, false); line.TextTrimming = TextTrimming.CharacterEllipsis; ToolTipService.SetToolTip(line, text); names.Children.Add(line);
            }
            Grid.SetColumn(names, 1); head.Children.Add(names);
            var sync = new Button { Content = pair.Paused ? "Resume" : "Sync now", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(sync, true);
            sync.Click += async (_, _) => { idx = n; await Act(pair.Paused ? "pause" : "sync"); };
            Grid.SetColumn(sync, 2); head.Children.Add(sync);
            void Run(string key) { idx = n; _ = Act(key); }
            var more = SmMore(("\uE769", pair.Paused ? "Resume" : "Pause", () => Run("pause")), ("\uE8B7", "Change folders", () => Run("change")),
                              ("\uE81C", "History", () => Run("history")), ("\uE74D", "Stop sync", () => Run("stop")));
            Grid.SetColumn(more, 3); head.Children.Add(more);
            body.Children.Add(head);

            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            chips.Children.Add(SmChip(pair.Paused ? "Paused" : pair.TwoWay ? "Two-way" : "One-way", pair.Paused ? StepAnim.Amber : StepAnim.Blue));
            chips.Children.Add(SmChip("Last sync: " + (pair.LastSync?.ToString("g") ?? "never"), StepAnim.Green));
            if (pair.LastErrors > 0) chips.Children.Add(SmChip($"{pair.LastErrors} error(s)", StepAnim.Red));
            body.Children.Add(chips);
            status.Text = "Checking…"; status.TextWrapping = TextWrapping.Wrap; status.Opacity = 0.75; status.IsTextSelectionEnabled = true;
            body.Children.Add(status);

            var auto = new ToggleSwitch { Header = "Check every 15 min", OnContent = "Shows pending changes, never copies", OffContent = "Off", IsOn = pair.AutoCheck };
            var apply = new ToggleSwitch { Header = "Copy changes automatically", OnContent = "Never deletes or touches conflicts", OffContent = "Off", IsOn = pair.AutoApply };
            auto.Toggled += (_, _) => { idx = n; Mutate(q => q.AutoCheck = auto.IsOn); };
            apply.Toggled += async (_, _) =>
            {
                idx = n;
                if (!apply.IsOn) { Mutate(q => q.AutoApply = false); return; }
                if (pair.Remote) await Msg("Not available", "Automatic copy is only for folders this PC can reach. Remote pairs need the pairing code each time.");
                else if (await Confirm("Turn on automatic apply?", "While Move It is open, every 15 minutes this pair copies NEW and CHANGED files by itself. A replaced file's old version is kept in .moveit-sync-trash. Deletions and conflicts are never automatic: they wait for you. It is not real-time, and it stops when Move It closes. Pause or Stop sync any time.", "Turn on", "Keep manual"))
                    Mutate(q => { q.AutoApply = true; q.AutoCheck = true; });
                await Redraw();
            };
            body.Children.Add(ToolCols(auto, apply, 16, 0));
            return new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(18), Child = body };
        }

        async Task Redraw()
        {
            if (closed) return;
            pairs = SyncPairStore.Load(); host.Children.Clear();
            host.Children.Add(ATb(pairs.Count == 0 ? "No folder pairs yet. Choose how to pair." : $"{pairs.Count} folder pair(s). Nothing is copied until you press Sync now or turn automatic copy on.", "MiCaption", 0.75, true));
            var states = new List<TextBlock>();
            for (int n = 0; n < pairs.Count; n++) { var t = new TextBlock(); states.Add(t); host.Children.Add(PairCard(n, t)); }
            if (pairs.Count > 0) host.Children.Add(ToolHead("Add a pair"));
            host.Children.Add(NewPair());
            var groupsBtn = new Button { Content = "Sync three or more folders…", HorizontalAlignment = HorizontalAlignment.Left }; ToolStyle(groupsBtn);
            groupsBtn.Click += (_, _) => FromDash(SyncGroups_Click, SyncDash_Click);
            host.Children.Add(groupsBtn);
            host.Children.Add(BuildKeptFoldersCard(null));

            var list = pairs;
            for (int n = 0; n < list.Count; n++)
            {
                var st = await PairStatus(list[n]);
                if (closed || pairs != list) return;
                states[n].Text = st + (list[n].AutoCheck && list[n].LastPending >= 0 ? $"\nLast automatic check: {list[n].LastPending} pending ({list[n].LastChecked:g})" : "");
            }
        }

        async Task Act(string act)
        {
            var cur = Cur(); if (cur == null || busy) return;
            busy = true;
            try
            {
                if (act == "pause") Mutate(q => q.Paused = !q.Paused);
                else if (act == "change")
                {
                    if (cur.Remote) { await Msg("Remote pair", "To use other folders, press Stop sync and set up a new pair."); return; }
                    if (!await Confirm("Change the folders of this pair?", "You will choose a new source and destination. The old pair is replaced and nothing is copied, replaced or deleted now. The new pair starts with no history: files that exist on both sides but differ are shown as conflicts for you to decide, and nothing is overwritten without your confirmation.", "Change folders", "Cancel")) return;
                    await Msg("Step 1", "Choose the new SOURCE folder."); var na = await PickDir(); if (na == null) return;
                    await Msg("Step 2", "Choose the new DESTINATION folder."); var nb = await PickDir(); if (nb == null) return;
                    string xa = Path.TrimEndingDirectorySeparator(na) + "\\", xb = Path.TrimEndingDirectorySeparator(nb) + "\\";
                    if (BadSyncFolder(na) || BadSyncFolder(nb) || xa.StartsWith(xb, StringComparison.OrdinalIgnoreCase) || xb.StartsWith(xa, StringComparison.OrdinalIgnoreCase))
                    { await Msg("Folder not allowed", "Do not choose a drive, your whole profile, system or app folders, or one folder inside the other."); return; }
                    if (SyncPairStore.Exists(na, nb)) { await Msg("Already saved", "This pair is already on the dashboard."); return; }
                    Mutate(q => { q.A = na; q.B = nb; q.LastSync = null; q.LastResult = ""; q.LastErrors = 0; q.LastPending = -1; q.LastChecked = null; });
                }
                else if (act == "stop")
                {
                    if (await Confirm("Stop Folder Sync for this pair?", "The pair is removed from the dashboard and will not be checked again. Files on both laptops stay exactly as they are. Nothing is deleted.", "Stop sync", "Cancel")) SyncPairStore.Remove(cur);
                }
                else if (act == "history")
                {
                    var f = Path.Combine(ReportStore.Folder, "folder-sync-history.txt");
                    if (!File.Exists(f)) await Msg("No history yet", "Sync history is written after the first sync.");
                    else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true });
                    return;
                }
                else if (act == "sync")
                {
                    if (cur.Paused) { await Msg("Sync is paused", "Press Resume first."); return; }
                    if (cur.Remote) await RunRemotePair(cur); else await RunSync(cur.A, cur.B, cur.TwoWay);
                }
            }
            finally { busy = false; await Redraw(); }
        }

        await ShowToolPage("Folder Sync", host, () => { _ = Redraw(); }, () => closed = true);
    });

    // a tool opened from a dashboard (Folder Sync, Apps & Updates): close the dashboard (only one tool runs at a time), run the tool, then come back
    async void FromDash(RoutedEventHandler open, RoutedEventHandler back)
    {
        CloseToolPage();
        var origin = current;
        await Task.Delay(100);
        open(this, null!);
        do await Task.Delay(400); while (toolBusy || dialogOpen || current == ToolPage);
        if (current == origin) back(this, null!);
    }
}
