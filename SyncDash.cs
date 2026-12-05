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

    public static List<SyncPair> Load() { try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<SyncPair>>(File.ReadAllText(FilePath)) ?? new() : new(); } catch { return new(); } }
    public static void Save(List<SyncPair> l)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); var tmp = FilePath + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(l)); File.Move(tmp, FilePath, true); } catch { }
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
        if (SyncPairStore.Load().Count == 0 && FolderAuto.All().Count == 0) { await Msg("No saved folder pairs", "Folder Sync is off. Use \"Folder Sync (optional)\" to set up a pair; it is never enabled automatically."); return; }
        int idx = 0; bool closed = false, busy = false;
        var pairs = new List<SyncPair>();
        var host = new StackPanel { Spacing = 10, MinWidth = 440 };

        SyncPair? Cur() => pairs.Count == 0 ? null : pairs[Math.Clamp(idx, 0, pairs.Count - 1)];
        void Mutate(Action<SyncPair> f)
        {
            var c = Cur(); if (c == null) return;
            var l = SyncPairStore.Load(); var q = l.FirstOrDefault(x => x.A == c.A && x.B == c.B);
            if (q != null) { f(q); SyncPairStore.Save(l); }
        }

        async Task Redraw()
        {
            if (closed) return;
            pairs = SyncPairStore.Load(); host.Children.Clear();
            if (pairs.Count == 0)
            {
                host.Children.Add(new TextBlock { Text = "No saved folder pairs. Folder Sync is off. Use \"Folder Sync (optional)\" in Settings to set up a pair; it is never enabled automatically.", TextWrapping = TextWrapping.Wrap });
                host.Children.Add(BuildKeptFoldersCard(null));
                return;
            }
            idx = Math.Clamp(idx, 0, pairs.Count - 1);
            var cur = pairs[idx];
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = pairs.Select(p => $"{p.A}  {(p.TwoWay ? "↔" : "→")}  {p.B}").ToList(), SelectedIndex = idx };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0 && combo.SelectedIndex != idx) { idx = combo.SelectedIndex; _ = Redraw(); } };
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Checking…", IsTextSelectionEnabled = true };
            var auto = new CheckBox { Content = "Check for changes every 15 min while Move It is open (only shows pending changes, never copies)", IsChecked = cur.AutoCheck };
            var autoApply = new CheckBox { Content = "Apply new/changed files automatically every 15 min while Move It is open (never deletes, never touches conflicts)", IsChecked = cur.AutoApply };
            auto.Click += (_, _) => Mutate(q => q.AutoCheck = auto.IsChecked == true);
            autoApply.Click += async (_, _) =>
            {
                if (autoApply.IsChecked != true) { Mutate(q => q.AutoApply = false); return; }
                autoApply.IsChecked = false;   // consent is asked first
                var c = Cur(); if (c == null) return;
                if (c.Remote) { await Msg("Not available", "Automatic apply is only for folders this PC can reach. Remote pairs need the pairing code each time."); return; }
                if (await Confirm("Turn on automatic apply?", "While Move It is open, every 15 minutes this pair copies NEW and CHANGED files by itself. A replaced file's old version is kept in .moveit-sync-trash. Deletions and conflicts are never automatic: they wait for you. It is not real-time, and it stops when Move It closes. Pause or Stop sync any time.", "Turn on", "Keep manual"))
                    Mutate(q => { q.AutoApply = true; q.AutoCheck = true; });
                await Redraw();
            };

            Button Btn(string text, string key, bool accent = false)
            {
                var b = new Button { Content = text }; if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                b.Click += async (_, _) => await Act(key); return b;
            }
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row1.Children.Add(Btn("Sync now", "sync", true)); row1.Children.Add(Btn(cur.Paused ? "Resume" : "Pause", "pause"));
            var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row2.Children.Add(Btn("Change folders", "change")); row2.Children.Add(Btn("Stop sync", "stop")); row2.Children.Add(Btn("History", "history"));
            host.Children.Add(combo); host.Children.Add(info); host.Children.Add(auto); host.Children.Add(autoApply); host.Children.Add(row1); host.Children.Add(row2);
            host.Children.Add(BuildKeptFoldersCard(null));

            var st = await PairStatus(cur);
            if (closed || Cur() != cur) return;
            info.Text = $"Source: {cur.A}\nDestination: {cur.B}\nMode: {(cur.TwoWay ? "Two-way" : "One-way")}\nLast sync: {(cur.LastSync?.ToString("g") ?? "never")}{(cur.LastResult != "" ? " (" + cur.LastResult + ")" : "")}\nLast errors: {cur.LastErrors}\n"
                + st + (cur.AutoCheck && cur.LastPending >= 0 ? $"\nLast automatic check: {cur.LastPending} pending ({cur.LastChecked:g})" : "");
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

        await ShowToolPage("Folder Sync dashboard", host, () => { _ = Redraw(); }, () => closed = true);
    });
}
