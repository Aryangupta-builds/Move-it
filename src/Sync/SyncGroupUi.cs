using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Upgrade Phase 3: the screens of Folder Sync groups.
//   QueueSync        File Explorer "Sync Selected Folders" arrives here (ShellShare.cs). It waits until all folders of the selection have arrived.
//   SyncSetup        the setup page: review the folders, choose the direction (NO default), filters, conflict / deletion / monitoring choices, read what will happen, confirm.
//   RunGroupInteractive   compare, show a preview, ask about deletions, then copy. The first run only builds the starting point and never deletes.
//   SyncGroups_Click the management page: status, Sync now, Pause / Resume, Stop, review conflicts and deletions, recent activity, options.
// Written, NOT compiled, NOT run on a real PC.
public sealed partial class MainWindow
{
    // ------------------------------------------------------------------ arriving from File Explorer
    readonly List<string> syncQueue = new();
    int syncRound, syncDeclaredIn;
    Action<IReadOnlyList<string>, int>? syncIntake;   // set while the setup page is open

    public async void QueueSync(IReadOnlyList<string> paths, int declared = 0)
    {
        try
        {
            ShowFromTray();
            syncQueue.AddRange(paths);
            if (declared != 0) syncDeclaredIn = declared;
            int round = ++syncRound;
            await Task.Delay(700);   // the direct build starts one Move It per selected folder: wait until they stop arriving, then show ONE setup page
            for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);   // first launch: the window is still loading
            if (round != syncRound) return;
            if (syncIntake == null && (Sending || dialogOpen || toolBusy))
            {   // Phase 5: a running transfer or another page never loses the selection. It stays queued and the setup page opens when Move It is free.
                Toasts.Notify("Folder Sync is waiting", "Your folders are kept. The setup page opens when the current page is closed.");
                for (int i = 0; i < 1800 && syncIntake == null && (Sending || dialogOpen || toolBusy) && round == syncRound; i++) await Task.Delay(1000);
                if (round != syncRound) return;   // a newer arrival took over; the queue still holds every folder
                if (syncIntake == null && (Sending || dialogOpen || toolBusy)) { Toasts.Notify("Folder Sync could not open", "Close the current page, then use Sync Selected Folders again."); syncQueue.Clear(); return; }
            }
            var got = syncQueue.ToList(); syncQueue.Clear(); int dec = syncDeclaredIn; syncDeclaredIn = 0;
            if (syncIntake != null) { syncIntake(got, dec); return; }   // the setup page is already open: a folder that arrived late is added to it
            bool made = false;
            await RunTool(async () => made = await SyncSetup(got, dec));
            if (made) await RunTool(SyncGroupsPage);
        }
        catch (Exception) { syncQueue.Clear(); Toasts.Notify("Could not open Folder Sync", "Open Settings > Sync > Sync groups and add the folders there."); }
    }

    async void SyncGroups_Click(object s, RoutedEventArgs e) => await RunTool(SyncGroupsPage);
    async void SyncGroupNew_Click(object s, RoutedEventArgs e) => await RunTool(() => SyncSetup(Array.Empty<string>(), 0));
    async void SyncGroupEdit(string id) { var g = SyncGroupStore.Find(id); if (g != null) await RunTool(() => SyncSetup(Array.Empty<string>(), 0, g)); }

    static Microsoft.UI.Xaml.Media.Brush WarnBrush => new SolidColorBrush(StepAnim.Amber);
    static Microsoft.UI.Xaml.Media.Brush BadBrush => new SolidColorBrush(StepAnim.Red);

    async Task<ContentDialogResult> GroupDialog(string title, FrameworkElement body, string? primary, string close)
    {
        while (dialogOpen) await Task.Delay(100);
        dialogOpen = true;
        try
        {
            return await new MiDialog { Title = title, Content = body, PrimaryButtonText = primary ?? "", CloseButtonText = close, DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
        }
        finally { dialogOpen = false; }
    }

    static string FolderTitle(SyncGroup g, string id) { var f = g.Folders.FirstOrDefault(x => x.Id == id); return f == null ? "?" : SyncGroupStore.FolderName(f); }
    static string GLines(IEnumerable<string> l) => string.Join("\r", l);
    static string[] GSplit(string t) => t.Split('\r', '\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();

    // ------------------------------------------------------------------ options shared by the setup page and "Change options"
    (FrameworkElement View, Action Apply, Func<string?> Validate) BuildGroupOptions(SyncGroup d, Action changed)
    {
        var panel = new StackPanel { Spacing = 16 };
        var sub = new ToggleSwitch { Header = "Subfolders", OnContent = "Include everything inside the folders", OffContent = "Only files directly in the folders", IsOn = d.IncludeSubfolders };
        var inc = new TextBox { Header = "Only these files (optional)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 120, PlaceholderText = "One per line, e.g. *.docx or Reports", Text = GLines(d.Include) };
        var exc = new TextBox { Header = "Leave these out (optional)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 120, PlaceholderText = "One per line, e.g. *.tmp, node_modules, Thumbs.db", Text = GLines(d.Exclude) };
        var hint = ATb("A name matches a file or folder at any depth (* = any characters). Use docs/drafts to match one path. Files left out are never deleted.", "MiCaption", 0.65, true);
        var conf = new RadioButtons { Header = "If the same file changed in two folders (a conflict)" };
        conf.Items.Add("Ask me. The conflict waits in a review list and nothing is overwritten. (recommended)");
        conf.Items.Add("Keep both. The newest version becomes the file; the other is saved beside it as \"name (conflict copy ...)\".");
        conf.Items.Add("Newest wins. The older version is replaced; it is first saved in the .moveit-sync-trash folder.");
        conf.SelectedIndex = (int)d.Conflicts;
        var del = new RadioButtons { Header = "If a file was deleted in one folder" };
        del.Items.Add("Ask me. Deleted files are listed for review; nothing is removed by itself. (recommended)");
        del.Items.Add("Move the other copies to .moveit-sync-trash automatically. Never on the first sync; large batches still ask.");
        del.SelectedIndex = (int)d.Deletes;
        var mon = new RadioButtons { Header = "When should it sync?" };
        mon.Items.Add("Only when I press Sync now");
        mon.Items.Add("Check regularly and copy changes");
        mon.Items.Add("Watch the folders and copy changes soon after they happen");
        mon.SelectedIndex = (int)d.Monitor;
        var every = new ComboBox { Header = "Check every", Visibility = d.Monitor == MonitorMode.Interval ? Visibility.Visible : Visibility.Collapsed };
        foreach (var (text, _) in new[] { ("5 minutes", 5), ("15 minutes", 15), ("1 hour", 60) }) every.Items.Add(text);
        every.SelectedIndex = d.IntervalMinutes <= 5 ? 0 : d.IntervalMinutes <= 15 ? 1 : 2;
        var monNote = ATb("Automatic modes run only while Move It is running (it can stay in the system tray). They copy new and changed files. Deletions and conflicts follow your choices above. The first sync is always started by you.", "MiCaption", 0.65, true);

        sub.Toggled += (_, _) => changed();
        inc.TextChanged += (_, _) => changed(); exc.TextChanged += (_, _) => changed();
        conf.SelectionChanged += (_, _) => changed(); del.SelectionChanged += (_, _) => changed(); every.SelectionChanged += (_, _) => changed();
        mon.SelectionChanged += (_, _) => { every.Visibility = mon.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; changed(); };

        foreach (UIElement u in new UIElement[] { sub, inc, exc, hint, conf, del, mon, every, monNote }) panel.Children.Add(u);

        void Apply()
        {
            d.IncludeSubfolders = sub.IsOn;
            d.Include = SyncFilter.Clean(GSplit(inc.Text)); d.Exclude = SyncFilter.Clean(GSplit(exc.Text));
            d.Conflicts = (GroupConflictPolicy)Math.Max(0, conf.SelectedIndex); d.Deletes = (DeletePolicy)Math.Max(0, del.SelectedIndex);
            d.Monitor = (MonitorMode)Math.Max(0, mon.SelectedIndex);
            d.IntervalMinutes = every.SelectedIndex == 0 ? 5 : every.SelectedIndex == 2 ? 60 : 15;
        }
        string? Validate() => SyncFilter.Validate(GSplit(inc.Text)) ?? SyncFilter.Validate(GSplit(exc.Text));
        return (panel, Apply, Validate);
    }

    static string DescribeGroup(SyncGroup g)
    {
        var names = g.Folders.Select(SyncGroupStore.FolderName).ToList();
        var sb = new System.Text.StringBuilder();
        if (g.Mode == GroupMode.TwoWay) sb.Append($"All {g.Folders.Count} folders are kept the same: a new or changed file in any of them is copied to the others.");
        else
        {
            var s = g.Folders.First(f => f.IsSource);
            sb.Append($"\"{SyncGroupStore.FolderName(s)}\" is the source. Its files are copied to {string.Join(", ", g.Folders.Where(f => !f.IsSource).Select(f => "\"" + SyncGroupStore.FolderName(f) + "\""))}. Files that exist only in a destination are not touched, and edits made in a destination are left alone.");
        }
        sb.Append(g.IncludeSubfolders ? " Subfolders are included." : " Only files directly in the folders are synced.");
        if (g.Include.Count > 0) sb.Append($" Only files matching {g.Include.Count} pattern(s) are synced.");
        if (g.Exclude.Count > 0) sb.Append($" {g.Exclude.Count} pattern(s) are left out.");
        if (g.Mode == GroupMode.OneWay && g.Conflicts != GroupConflictPolicy.Ask) sb.Append("\n\nIn a one-way group the source version is always the one kept in a conflict.");
        sb.Append("\n\nConflicts: " + g.Conflicts switch { GroupConflictPolicy.Ask => "you decide each one; nothing is overwritten until you do.", GroupConflictPolicy.KeepBoth => "both versions are kept (the older one is saved beside the file).", _ => "the newest version wins; the older one is saved in .moveit-sync-trash first." });
        sb.Append("\nDeletions: " + (g.Deletes == DeletePolicy.Ask ? "deleted files are listed for your approval; nothing is removed by itself." : "files deleted in one folder are moved to .moveit-sync-trash in the others (not erased), except on the first sync, after a large batch, or when a folder looks empty."));
        sb.Append("\nTiming: " + g.Monitor switch { MonitorMode.Manual => "only when you press Sync now.", MonitorMode.Interval => $"checks about every {g.IntervalMinutes} minutes while Move It is running.", _ => "watches the folders while Move It is running and syncs a few seconds after a change." });
        sb.Append("\n\nThe first sync only sets the starting point: files missing from some folders are copied, files that differ are treated as conflicts, and nothing is deleted. Replaced or deleted files are moved to a .moveit-sync-trash folder inside the folder, not erased.");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ setup page
    // Returns true when a group was created or changed. edit != null: the same page changes an existing group.
    async Task<bool> SyncSetup(IReadOnlyList<string> initial, int declared, SyncGroup? edit = null)
    {
        if (edit != null && SyncGroupRunner.IsRunning(edit.Id)) { await Msg("This group is syncing", "Wait until it finishes, or press Stop, then change it."); return false; }
        var folders = new List<SyncGroupFolder>();
        bool confirming = false, structural = false;
        bool fillingSource = false;
        string? sourceId = null; GroupMode? mode = null;
        var notes = new List<string>();
        SyncGroup? created = null;

        bool TryAdd(string path)
        {
            try
            {
                var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (p.StartsWith(@"\\?\", StringComparison.Ordinal) && p.Length > 6 && p[5] == ':' && p.Length < 248) p = p[4..];   // an ordinary path that only carries the long-path prefix
                if (!Directory.Exists(p)) return false;
                if (folders.Any(f => string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase))) return true;
                folders.Add(new SyncGroupFolder { Id = Guid.NewGuid().ToString("N")[..8], Path = p });
                return true;
            }
            catch { return false; }
        }
        if (edit != null) { foreach (var f in edit.Folders) folders.Add(new SyncGroupFolder { Id = f.Id, Path = f.Path, IsSource = f.IsSource }); sourceId = edit.Folders.FirstOrDefault(f => f.IsSource)?.Id; }
        foreach (var p in initial) TryAdd(p);
        if (declared > 0 && initial.Count < declared) notes.Add($"{declared - initial.Count} selected item(s) are not folders on this PC, so they were left out.");
        if (declared < 0) notes.Add("The selection was too large to pass on from File Explorer. Add the folders with \"Add folder\".");

        var draft = new SyncGroup { Folders = folders };
        if (edit != null) { draft.IncludeSubfolders = edit.IncludeSubfolders; draft.Include = edit.Include.ToList(); draft.Exclude = edit.Exclude.ToList(); draft.Conflicts = edit.Conflicts; draft.Deletes = edit.Deletes; draft.Monitor = edit.Monitor; draft.IntervalMinutes = edit.IntervalMinutes; }
        var host = new StackPanel { Spacing = 12, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
        var noteText = ATb("", "MiCaption", 0.85, true);
        var folderBox = new StackPanel { Spacing = 8 };
        var source = new ComboBox { Header = "Source folder (copied FROM)", PlaceholderText = "Choose the source folder", HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        var summary = ATb("", "MiBody", 0.9, true); summary.IsTextSelectionEnabled = true;
        var problem = ATb("", "MiCaption", 1, true); problem.Foreground = BadBrush;
        var start = new Button { Content = edit == null ? "Review and start" : "Review and save" }; ToolStyle(start, true);
        Action refresh = () => { };
        var opts = BuildGroupOptions(draft, () => refresh());

        string? Problem()
        {
            if (mode == null) return folders.Count < 2 ? "Choose at least two folders." : "Choose how the folders should sync.";
            foreach (var f in folders) f.IsSource = mode == GroupMode.OneWay && f.Id == sourceId;
            if (mode == GroupMode.OneWay && sourceId == null) return "Choose which folder is the source.";
            var bad = SyncGroupRules.Validate(folders, mode.Value) ?? SyncGroupRules.OverlapWithOtherGroups(folders, edit?.Id); if (bad != null) return bad;
            var missing = folders.FirstOrDefault(f => !Directory.Exists(f.Path)); if (missing != null) return "This folder is not available: " + missing.Path;
            return opts.Validate();
        }

        var count = ATb("", "MiSubhead", 1, true);
        void FillFolders()
        {
            folderBox.Children.Clear();
            count.Text = folders.Count == 1 ? "1 folder selected" : $"{folders.Count} folders selected";
            foreach (var f in folders.ToList())
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { Spacing = 2 };
                left.Children.Add(ATb(SyncGroupStore.FolderName(f), "MiSubhead", 1, false));
                var path = ATb(f.Path, "MiCaption", 0.7, true); path.IsTextSelectionEnabled = true; left.Children.Add(path);
                if (SyncGroupRules.BadFolder(f.Path)) { var t = ATb("Not allowed: drives, your whole user folder, system and app folders cannot be synced.", "MiCaption", 1, true); t.Foreground = BadBrush; left.Children.Add(t); }
                row.Children.Add(left);
                var rm = new Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(rm);
                rm.Click += (_, _) => { folders.Remove(f); if (sourceId == f.Id) sourceId = null; FillSource(); refresh(); };
                Grid.SetColumn(rm, 1); row.Children.Add(rm);
                folderBox.Children.Add(row);
            }
        }
        void FillSource()
        {
            fillingSource = true;
            source.Items.Clear();
            foreach (var f in folders) source.Items.Add($"{SyncGroupStore.FolderName(f)}   ({f.Path})");
            source.SelectedIndex = sourceId == null ? -1 : folders.FindIndex(f => f.Id == sourceId);
            fillingSource = false;
        }
        refresh = () =>
        {
            FillFolders();
            var all = new List<string>(notes);
            if (folders.Count == 1) all.Add("Add at least one more folder to sync with.");
            noteText.Text = string.Join("\n", all); noteText.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var p = Problem();
            if (p == null) { opts.Apply(); draft.Mode = mode!.Value; draft.Folders = folders; summary.Text = DescribeGroup(draft); }
            else { opts.Apply(); summary.Text = "Choose the folders and the direction to see exactly what will happen."; }
            problem.Text = p ?? ""; problem.Visibility = p == null || (mode == null && folders.Count >= 2) ? Visibility.Collapsed : Visibility.Visible;
            start.IsEnabled = p == null;
        };

        // direction: no default. The person has to choose.
        var dir = new RadioButtons { Header = "How should these folders sync?" };
        dir.Items.Add("Two-way. All folders are kept the same: changes in any folder are copied to the others.");
        dir.Items.Add("One-way. One folder is the source; its files are copied to the other folders.");
        dir.SelectionChanged += (_, _) =>
        {
            mode = dir.SelectedIndex == 0 ? GroupMode.TwoWay : dir.SelectedIndex == 1 ? GroupMode.OneWay : null;
            source.Visibility = mode == GroupMode.OneWay ? Visibility.Visible : Visibility.Collapsed;
            if (mode != GroupMode.OneWay) sourceId = null;
            FillSource(); refresh();
        };
        source.SelectionChanged += (_, _) => { if (fillingSource) return; sourceId = source.SelectedIndex >= 0 && source.SelectedIndex < folders.Count ? folders[source.SelectedIndex].Id : null; refresh(); };

        var add = new Button { Content = "Add folder…" }; ToolStyle(add);
        add.Click += async (_, _) =>
        {
            var p = await PickDir(); if (p == null) return;
            if (!TryAdd(p)) notes.Add("That folder is not available."); FillSource(); refresh();
        };

        Border Card(params UIElement[] kids)
        {
            var s = new StackPanel { Spacing = 10 }; foreach (var k in kids) s.Children.Add(k);
            return new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(18), Child = s };
        }
        var head = new Grid { ColumnSpacing = 14 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(ATile("\uE895", "TileTeal", 48));
        var ht = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        ht.Children.Add(ATb(edit == null ? "Sync selected folders" : "Change folders and options", "MiHeading", 1, true));
        ht.Children.Add(ATb(edit == null ? "Nothing is copied or deleted until you review and confirm." : "Changing the folders or the direction starts this group over with a new first sync (nothing is deleted). Changing only the options keeps everything.", "MiCaption", 0.7, true));
        Grid.SetColumn(ht, 1); head.Children.Add(ht);

        host.Children.Add(head);
        host.Children.Add(noteText);
        host.Children.Add(Card(count, folderBox, add));
        host.Children.Add(Card(dir, source));
        host.Children.Add(Card(opts.View));
        host.Children.Add(Card(ATb("What will happen", "MiSubhead", 1, true), summary, problem, start));

        start.Click += async (_, _) =>
        {
            opts.Apply();
            var p = Problem(); if (p != null) { await Msg("Not ready yet", p); return; }
            draft.Mode = mode!.Value; draft.Folders = folders;
            draft.Name = SyncGroupStore.DefaultName(folders);
            var text = DescribeGroup(draft);
            if (edit != null)
            {
                structural = draft.Mode != edit.Mode || folders.Count != edit.Folders.Count
                    || folders.Any(f => !edit.Folders.Any(o => string.Equals(o.Path, f.Path, StringComparison.OrdinalIgnoreCase) && o.IsSource == f.IsSource));
                if (structural) text += "\n\nYou changed the folders or the direction, so this group starts over: it is compared again as a first sync. Nothing is deleted, files missing from some folders are copied, and files that differ are treated as conflicts.";
            }
            confirming = true;
            bool yes = await Confirm(edit == null ? "Create this sync group?" : "Save these changes?", text, edit == null ? "Create and compare" : "Save", "Back");
            confirming = false;
            if (!yes) return;
            var snapshot = folders.Select(f => new SyncGroupFolder { Id = f.Id, Path = f.Path, IsSource = f.IsSource }).ToList();
            if (edit == null)
            {
                created = SyncGroupStore.Add(new SyncGroup
                {
                    Name = draft.Name, Folders = snapshot, Mode = draft.Mode,
                    IncludeSubfolders = draft.IncludeSubfolders, Include = draft.Include, Exclude = draft.Exclude, Conflicts = draft.Conflicts, Deletes = draft.Deletes,
                    Monitor = draft.Monitor, IntervalMinutes = draft.IntervalMinutes
                });
                SyncGroupStore.Log(created.Id, "info", $"Group created: {created.Folders.Count} folders, {(created.Mode == GroupMode.TwoWay ? "two-way" : "one-way")}");
            }
            else
            {
                SyncGroupRunner.StopMonitoring(edit.Id);
                SyncGroupStore.Mutate(edit.Id, x =>
                {
                    x.Name = draft.Name; x.Folders = snapshot; x.Mode = draft.Mode;
                    x.IncludeSubfolders = draft.IncludeSubfolders; x.Include = draft.Include; x.Exclude = draft.Exclude; x.Conflicts = draft.Conflicts; x.Deletes = draft.Deletes;
                    x.Monitor = draft.Monitor; x.IntervalMinutes = draft.IntervalMinutes;
                    if (structural) { x.Baselined = false; x.PendingConflicts = 0; x.PendingDeletions = 0; x.LastResult = "Changed: waiting for a new first sync"; x.LastErrors = 0; }
                });
                if (structural) SyncGroupStore.SaveState(edit.Id, new SyncGroupState());   // the old baseline no longer describes these folders
                SyncGroupStore.Log(edit.Id, "info", structural ? "Folders or direction changed: the group starts over with a first sync" : "Options changed");
                created = SyncGroupStore.Find(edit.Id);
            }
            CloseToolPage();
        };

        if (edit == null)
        {
            syncIntake = (paths, dec) =>
            {
                if (confirming) { Toasts.Notify("Finish the question first", "Then use Sync Selected Folders again."); return; }
                foreach (var p in paths) TryAdd(p);
                if (dec > 0 && paths.Count < dec) notes.Add($"{dec - paths.Count} selected item(s) are not folders on this PC, so they were left out.");
                FillSource(); refresh();
            };
        }
        if (edit != null) dir.SelectedIndex = (int)edit.Mode;
        FillSource(); refresh();
        try { await ShowToolPage(edit == null ? "Sync selected folders" : "Change group", host); }
        finally { syncIntake = null; }
        if (created == null) return false;
        if (edit == null || structural) await RunGroupInteractive(created.Id);
        else { var fresh = SyncGroupStore.Find(created.Id); if (fresh != null) SyncGroupRunner.Start(fresh); }
        await OfferStartupForSync(created.Id);
        return true;
    }

    // Automatic sync only works while Move It is running. If it does not start with Windows, offer that (the person decides; Windows may forbid it).
    async Task OfferStartupForSync(string id)
    {
        var g = SyncGroupStore.Find(id);
        if (g == null || g.Monitor == MonitorMode.Manual) return;
        var st = await Task.Run(() => StartupReg.State());
        if (st is StartupState.On or StartupState.OnByPolicy) return;
        if (st is StartupState.BlockedByUser or StartupState.BlockedByPolicy) { await Msg("Automatic sync needs Move It running", StartupReg.Explain(st)); return; }
        if (!await Confirm("Keep automatic sync running?", "Automatic sync only works while Move It is running. Start Move It in the tray when you sign in to Windows?", "Start with Windows", "Not now")) return;
        var ok = await Task.Run(() => StartupReg.Set(true));
        if (!ok) await Msg("Could not turn it on", StartupReg.Explain(await Task.Run(() => StartupReg.State())));
    }

    // ------------------------------------------------------------------ one interactive run: compare, preview, approve deletions, copy
    async Task RunGroupInteractive(string id)
    {
        var g = SyncGroupStore.Find(id); if (g == null) return;
        if (g.Paused) { await Msg("Sync is paused", "Press Resume first."); return; }
        using var lease = SyncGroupRunner.TryBegin(id, "Comparing folders…");
        if (lease == null) { await Msg("Already syncing", "This group is being synced right now."); return; }
        PreparedRun? run = null;
        try
        {
            ShowToolStatus("Comparing folders…");
            run = await SyncGroupEngine.Prepare(g, t => { lease.Status(t); ShowToolStatus(t); }, lease.Ct);
            HideToolStatus();
            var plan = run.Plan;
            int copies = plan.Copies.Sum(c => c.TargetIds.Count);
            if (plan.Pending > 0)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append($"{copies} file copy(ies) ({Fmt(plan.CopyBytes)}), {plan.Renames.Count} rename(s), {plan.Conflicts.Count} conflict(s), {plan.Deletes.Count} deletion(s) to review.\n\n");
                if (run.FirstRun) sb.Append("This is the first sync. It sets the starting point: files missing from some folders are copied, files that differ are conflicts, and nothing is deleted.\n\n");
                if (plan.Conflicts.Count > 0) sb.Append(g.Conflicts == GroupConflictPolicy.Ask ? "Conflicts are not changed: you decide each one afterwards.\n\n" : g.Conflicts == GroupConflictPolicy.KeepBoth ? "Conflicts: both versions are kept.\n\n" : "Conflicts: the newest version wins; the older one is saved in .moveit-sync-trash.\n\n");
                if (plan.Skipped.Count > 0) sb.Append($"{plan.Skipped.Count} file(s) are inside folders Move It could not open and were not checked.\n\n");
                sb.Append("A replaced or deleted file is moved to .moveit-sync-trash inside its folder, not erased.");
                if (!await Confirm(run.FirstRun ? "Start the first sync?" : "Sync now?", sb.ToString(), "Start", "Not now"))
                {
                    SyncGroupStore.Log(id, "info", "Sync was not started (preview declined). Nothing was changed.");
                    return;
                }
            }
            var approved = SyncGroupEngine.AutoApproved(run);
            if (approved.Count == 0 && plan.Deletes.Count > 0 && !run.FirstRun) approved = await PickGroupDeletions(g, plan.Deletes, g.Deletes == DeletePolicy.AutoToTrash ? plan.DeleteGuardReason : null);
            ShowToolStatus("Syncing…", 0);
            var res = await SyncGroupEngine.Execute(run, approved, (t, d, n) => { lease.Status($"Syncing {d} of {n}"); ShowToolStatus($"Syncing {d} of {n}: {t}", n == 0 ? null : d * 100.0 / n); }, lease.Ct);
            HideToolStatus();
            var lines = new List<string> { $"{res.Summary}: {res.Copied} copied, {res.Renamed} renamed, {res.Trashed} moved to sync trash." };
            if (run.State.Conflicts.Count > 0) lines.Add($"{run.State.Conflicts.Count} conflict(s) need your decision (Sync groups > Review).");
            if (run.State.Deletions.Count > 0) lines.Add($"{run.State.Deletions.Count} deletion(s) are waiting for your approval (Sync groups > Review).");
            if (res.Errors.Count > 0) lines.Add($"{res.Errors.Count} problem(s):\n{Some(res.Errors)}");
            if (res.Errors.Count > 0 || res.Cancelled || res.Aborted) await Msg("Folder Sync needs your attention", string.Join("\n\n", lines));
            else Toasts.Notify("Folder Sync finished", string.Join(" ", lines));
        }
        catch (GroupUnavailableException ex) { SyncGroupStore.Log(id, "warn", "Not started: " + string.Join(", ", ex.Folders) + " is not available."); await Msg("A folder is not available", "Nothing was changed.\n\n" + string.Join("\n", ex.Folders) + "\n\nReconnect the drive or fix the folder, then press Sync now."); }
        catch (OperationCanceledException) { SyncGroupStore.Log(id, "info", "Stopped by the user."); }
        catch (Exception ex) { SyncGroupStore.Log(id, "error", Plain.Why(ex)); await Msg("Folder Sync stopped", Plain.Why(ex) + "\n\nNothing was deleted. Press Sync now to continue."); }
        finally
        {
            HideToolStatus(); run?.Dispose();
            var fresh = SyncGroupStore.Find(id); if (fresh != null) SyncGroupRunner.Start(fresh);   // monitoring starts only after the first sync finished
        }
    }

    // Nothing is ticked by default; unticked files stay in every folder.
    async Task<HashSet<string>> PickGroupDeletions(SyncGroup g, IReadOnlyList<GroupDelete> dels, string? guard)
    {
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (dels.Count == 0 || dialogOpen) return res;
        string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(i => FolderTitle(g, i)));
        var list = new StackPanel { Spacing = 6 }; var boxes = new List<(CheckBox b, GroupDelete d)>();
        foreach (var d in dels.Take(500))
        {
            var cb = new CheckBox { Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = $"{d.Rel}\nDeleted in {Names(d.DeletedIn)}. Would be moved to the sync trash in {Names(d.TrashIn)}." } };
            boxes.Add((cb, d)); list.Children.Add(cb);
        }
        var all = new Button { Content = "Tick all" }; all.Click += (_, _) => { foreach (var (b, _) in boxes) b.IsChecked = true; };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = (guard != null ? guard + "\n\n" : "") + $"{dels.Count} file(s) were deleted in one folder. Tick the ones whose other copies may be moved to .moveit-sync-trash (not erased). Unticked files stay where they are and are listed again later." + (dels.Count > 500 ? " Only the first 500 are shown." : "") });
        panel.Children.Add(all); panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 300, Content = list });
        var r = await GroupDialog("Review deletions", panel, "Move ticked files to trash", "Keep all files");
        if (r == ContentDialogResult.Primary) foreach (var (b, d) in boxes) if (b.IsChecked == true) res.Add(d.Rel);
        return res;
    }

    // ------------------------------------------------------------------ conflicts and deletions waiting for a decision
    async Task ReviewGroupConflicts(string id)
    {
        var g = SyncGroupStore.Find(id); if (g == null) return;
        var list = SyncGroupStore.LoadState(id).Conflicts.ToList();
        if (list.Count == 0) { await Msg("Nothing to review", "There are no conflicts waiting."); return; }
        string? all = null; int resolved = 0; var errors = new List<string>();
        foreach (var c in list)
        {
            string choice = all ?? await GroupConflictChoice(g, c, list.Count > 1);
            if (choice == "leave") continue;
            if (choice.EndsWith('*')) { choice = choice.TrimEnd('*'); all = choice; }
            try { await SyncGroupEngine.ResolveConflict(id, c, choice, CancellationToken.None); resolved++; }
            catch (Exception ex) { errors.Add($"{c.Rel}: {Plain.Why(ex)}"); }
        }
        if (errors.Count > 0) await Msg("Some conflicts were not resolved", Some(errors));
        else if (resolved > 0) Toasts.Notify("Conflicts resolved", $"{resolved} file(s) resolved. Replaced versions are in .moveit-sync-trash.");
    }

    // choice: "use:<folder id>" | "newer" | "both" | "delete" | "leave"; a trailing "*" = use it for the remaining conflicts
    async Task<string> GroupConflictChoice(SyncGroup g, GroupConflict c, bool offerAll)
    {
        string Info(FileSig s) => $"{Fmt(s.Size)}, changed {new DateTime(s.MTimeTicks, DateTimeKind.Utc).ToLocalTime():g}";
        var sb = new System.Text.StringBuilder(c.Kind == "delete-vs-edit" ? "This file was deleted in one folder and changed in another.\n\n" : "This file was changed in more than one folder.\n\n");
        foreach (var kv in c.Versions) sb.Append($"{FolderTitle(g, kv.Key)}: {Info(kv.Value)}\n");
        foreach (var d in c.DeletedIn) sb.Append($"{FolderTitle(g, d)}: deleted\n");
        sb.Append("\nA replaced version is saved in .moveit-sync-trash first.");
        string pick = "leave"; ContentDialog? dlg = null;
        var all = new CheckBox { Content = "Use the newest-version or keep-both choice for the remaining conflicts", Visibility = offerAll ? Visibility.Visible : Visibility.Collapsed };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = sb.ToString(), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        Button Btn(string text, string key) { var x = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch }; x.Click += (_, _) => { pick = key; dlg!.Hide(); }; panel.Children.Add(x); return x; }
        foreach (var id in c.Versions.Keys) if (g.Mode == GroupMode.TwoWay || g.Folders.First(x => x.IsSource).Id == id) Btn($"Keep the version in \"{FolderTitle(g, id)}\"", "use:" + id);   // one-way: the source is never overwritten
        if (g.Mode == GroupMode.OneWay) Btn("Keep the source version, save the other beside it", "both");
        else if (c.Kind == "delete-vs-edit") { Btn("Keep the newest version everywhere", "newer"); Btn("Delete it everywhere (saved in sync trash)", "delete"); }
        else if (g.Mode == GroupMode.TwoWay) { Btn("Keep the newest, save the others beside it", "both"); Btn("Keep the newest, replace the others", "newer"); }
        panel.Children.Add(all);
        while (dialogOpen) await Task.Delay(100);
        dlg = new MiDialog { Title = "Conflict: " + c.Rel, Content = new ScrollViewer { Content = panel, MaxHeight = 460 }, CloseButtonText = "Decide later", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme };
        dialogOpen = true; try { await dlg.ShowAsync(); } finally { dialogOpen = false; }
        return pick + (all.IsChecked == true && (pick == "both" || pick == "newer") ? "*" : "");
    }

    async Task ReviewGroupDeletions(string id)
    {
        var g = SyncGroupStore.Find(id); if (g == null) return;
        var list = SyncGroupStore.LoadState(id).Deletions.ToList();
        if (list.Count == 0) { await Msg("Nothing to review", "No deletions are waiting."); return; }
        var ok = await PickGroupDeletions(g, list, null);
        if (ok.Count == 0) return;
        try
        {
            var (n, errors) = await SyncGroupEngine.ApplyDeletes(id, list.Where(d => ok.Contains(d.Rel)), CancellationToken.None);
            if (errors.Count > 0) await Msg("Some files were kept", Some(errors)); else Toasts.Notify("Deletions applied", $"{n} file copy(ies) moved to .moveit-sync-trash.");
        }
        catch (GroupUnavailableException ex) { await Msg("A folder is not available", "Nothing was changed.\n" + string.Join("\n", ex.Folders)); }
        catch (Exception ex) { await Msg("Could not apply the deletions", Plain.Why(ex)); }
    }

    async Task ShowGroupActivity(SyncGroup g)
    {
        var only = new CheckBox { Content = "Only warnings and errors" };
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        void Fill()
        {
            var l = SyncGroupStore.Recent(g.Id, 200).Where(a => !(only.IsChecked == true) || a.Level != "info").Take(80).ToList();
            text.Text = l.Count == 0 ? "Nothing to show yet." : string.Join("\n", l.Select(a => $"{a.When:dd MMM HH:mm}  {(a.Level == "error" ? "Error: " : a.Level == "warn" ? "Warning: " : "")}{a.Text}"));
        }
        only.Checked += (_, _) => Fill(); only.Unchecked += (_, _) => Fill(); Fill();
        var panel = new StackPanel { Spacing = 8 }; panel.Children.Add(only); panel.Children.Add(new ScrollViewer { MaxHeight = 360, Content = text });
        await GroupDialog("Recent activity: " + g.Name, panel, null, "Close");
    }

    async Task ChangeGroupOptions(string id)
    {
        var g = SyncGroupStore.Find(id); if (g == null) return;
        var copy = new SyncGroup { Folders = g.Folders, Mode = g.Mode, IncludeSubfolders = g.IncludeSubfolders, Include = g.Include.ToList(), Exclude = g.Exclude.ToList(), Conflicts = g.Conflicts, Deletes = g.Deletes, Monitor = g.Monitor, IntervalMinutes = g.IntervalMinutes };
        var o = BuildGroupOptions(copy, () => { });
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(ATb("Folders and direction are changed with \"Change folders or direction\". Files that a new pattern leaves out are never deleted.", "MiCaption", 0.75, true));
        panel.Children.Add(o.View);
        while (true)
        {
            var r = await GroupDialog("Options: " + g.Name, new ScrollViewer { Content = panel, MaxHeight = 520 }, "Save", "Cancel");
            if (r != ContentDialogResult.Primary) return;
            var bad = o.Validate(); if (bad != null) { await Msg("Check the patterns", bad); continue; }
            o.Apply(); break;
        }
        SyncGroupStore.Mutate(id, x => { x.IncludeSubfolders = copy.IncludeSubfolders; x.Include = copy.Include; x.Exclude = copy.Exclude; x.Conflicts = copy.Conflicts; x.Deletes = copy.Deletes; x.Monitor = copy.Monitor; x.IntervalMinutes = copy.IntervalMinutes; });
        SyncGroupStore.Log(id, "info", "Options changed");
        var fresh = SyncGroupStore.Find(id); if (fresh != null) SyncGroupRunner.Start(fresh);
        await OfferStartupForSync(id);
    }

    // ------------------------------------------------------------------ management page
    async Task SyncGroupsPage()
    {
        bool closed = false;
        var host = new StackPanel { Spacing = 10, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
        var statuses = new Dictionary<string, TextBlock>();

        string StatusText(SyncGroup g)
        {
            var live = SyncGroupRunner.StatusOf(g.Id);
            if (g.Paused) return "Paused. Nothing is synced until you press Resume.";
            if (live.Length > 0) return live;
            return g.LastSync == null ? "Not synced yet." : g.LastResult + " · " + g.LastSync.Value.ToString("g");
        }

        FrameworkElement GroupCard(SyncGroup g)
        {
            var body = new StackPanel { Spacing = 10 };
            var head = new Grid { ColumnSpacing = 14 };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            head.Children.Add(ATile("\uE895", g.Paused ? "TileAmber" : "TileTeal", 44));
            var names = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var title = ATb(g.Name.Length > 0 ? g.Name : SyncGroupStore.DefaultName(g.Folders), "MiSubhead", 1, false); title.TextTrimming = TextTrimming.CharacterEllipsis; names.Children.Add(title);
            names.Children.Add(ATb($"{g.Folders.Count} folders · {(g.Mode == GroupMode.TwoWay ? "two-way" : "one-way")}", "MiCaption", 0.7, false));
            Grid.SetColumn(names, 1); head.Children.Add(names);
            var running = SyncGroupRunner.IsRunning(g.Id);
            var sync = new Button { Content = running ? "Stop" : g.Paused ? "Resume" : "Sync now", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(sync, !running);
            sync.Click += async (_, _) =>
            {
                if (running) { SyncGroupRunner.CancelRun(g.Id); return; }
                if (g.Paused) SyncGroupRunner.Resume(g.Id); else await RunGroupInteractive(g.Id);
                Redraw();
            };
            Grid.SetColumn(sync, 2); head.Children.Add(sync);
            var more = SmMore(
                ("\uE769", g.Paused ? "Resume" : "Pause", () => { if (g.Paused) SyncGroupRunner.Resume(g.Id); else SyncGroupRunner.Pause(g.Id); Redraw(); }),
                ("\uE81C", "Recent activity and errors", () => _ = ShowGroupActivity(g)),
                ("\uE70F", "Change folders or direction", () => FromDash((_, _) => SyncGroupEdit(g.Id), SyncGroups_Click)),
                ("\uE713", "Change options", async () => { await ChangeGroupOptions(g.Id); Redraw(); }),
                ("\uE74D", "Stop syncing this group", async () =>
                {
                    if (!await Confirm("Stop syncing this group?", $"Move It forgets this group and will not check these {g.Folders.Count} folders again. Files in the folders stay exactly as they are, and any .moveit-sync-trash folders are kept.", "Stop syncing", "Cancel")) return;
                    SyncGroupRunner.Remove(g.Id); Redraw();
                }));
            Grid.SetColumn(more, 3); head.Children.Add(more);
            body.Children.Add(head);

            foreach (var f in g.Folders.Take(6))
            {
                var line = ATb((g.Mode == GroupMode.OneWay && f.IsSource ? "Source: " : "") + SyncGroupStore.FolderName(f) + "   " + f.Path, "MiCaption", 0.75, false);
                line.TextTrimming = TextTrimming.CharacterEllipsis; ToolTipService.SetToolTip(line, f.Path);
                if (!Directory.Exists(f.Path)) { line.Foreground = WarnBrush; line.Opacity = 1; line.Text += "  (not available)"; }
                body.Children.Add(line);
            }
            if (g.Folders.Count > 6) body.Children.Add(ATb($"and {g.Folders.Count - 6} more", "MiCaption", 0.6, false));

            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            chips.Children.Add(SmChip(g.Paused ? "Paused" : g.Monitor == MonitorMode.Manual ? "Manual" : g.Monitor == MonitorMode.Interval ? $"Every {g.IntervalMinutes} min" : "Watching", g.Paused ? StepAnim.Amber : StepAnim.Blue));
            if (g.PendingConflicts > 0) chips.Children.Add(SmChip($"{g.PendingConflicts} conflict(s)", StepAnim.Amber));
            if (g.PendingDeletions > 0) chips.Children.Add(SmChip($"{g.PendingDeletions} deletion(s) to review", StepAnim.Amber));
            if (g.LastErrors > 0) chips.Children.Add(SmChip($"{g.LastErrors} error(s)", StepAnim.Red));
            body.Children.Add(chips);

            var st = ATb(StatusText(g), "MiCaption", 0.8, true); st.IsTextSelectionEnabled = true; statuses[g.Id] = st; body.Children.Add(st);

            if (g.PendingConflicts > 0 || g.PendingDeletions > 0)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                if (g.PendingConflicts > 0) { var b = new Button { Content = $"Resolve {g.PendingConflicts} conflict(s)" }; ToolStyle(b); b.Click += async (_, _) => { await ReviewGroupConflicts(g.Id); Redraw(); }; row.Children.Add(b); }
                if (g.PendingDeletions > 0) { var b = new Button { Content = $"Review {g.PendingDeletions} deletion(s)" }; ToolStyle(b); b.Click += async (_, _) => { await ReviewGroupDeletions(g.Id); Redraw(); }; row.Children.Add(b); }
                body.Children.Add(row);
            }
            return new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(18), Child = body };
        }

        void Redraw()
        {
            if (closed) return;
            statuses.Clear(); host.Children.Clear();
            var groups = SyncGroupStore.Load();
            host.Children.Add(ATb(groups.Count == 0 ? "No sync groups yet. In File Explorer, select two or more folders, right-click and choose Sync Selected Folders, or create one here." : $"{groups.Count} sync group(s). Nothing changes unless you press Sync now or chose an automatic mode.", "MiCaption", 0.75, true));
            foreach (var g in groups) host.Children.Add(GroupCard(g));
            var add = new Button { Content = "New group from folders…", HorizontalAlignment = HorizontalAlignment.Left }; ToolStyle(add, groups.Count == 0);
            add.Click += (_, _) => FromDash(SyncGroupNew_Click, SyncGroups_Click);
            host.Children.Add(add);
        }

        Action<string> onChanged = id => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed) return;
            if (SyncGroupRunner.IsRunning(id) && statuses.TryGetValue(id, out var tb)) { var g = SyncGroupStore.Find(id); if (g != null) tb.Text = StatusText(g); }   // progress: only the text changes, so buttons do not flicker
            else Redraw();
        });
        SyncGroupRunner.Changed += onChanged;
        Redraw();
        try { await ShowToolPage("Sync groups", host, null, () => closed = true); }
        finally { closed = true; SyncGroupRunner.Changed -= onChanged; }
    }
}
