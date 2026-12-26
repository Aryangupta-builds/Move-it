using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace MoveIt;

// PHASE 13: the question "where should the data of the old laptop go?" on the NEW laptop. The rules are in MigrationPlacement.cs; this file only shows them.
// Asked after the pairing code and the Allow question, before a single byte is sent. The old laptop waits for the answer.
// Closing the window with Cancel = nothing is sent (the old laptop is told "not allowed").
public sealed partial class MainWindow
{
    // called by the Receiver (any thread)
    Task<PlacementPlan?> AskPlacementAsync(MigrationOffer offer, string ip)
    {
        var tcs = new TaskCompletionSource<PlacementPlan?>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try { tcs.TrySetResult(await PlacementFlow(offer)); }
            catch { tcs.TrySetResult(null); }
        });
        return tcs.Task;
    }

    async Task PlaceMsg(string title, string text)
    {
        await new MiDialog { Title = title, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 360, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } }, CloseButtonText = "OK", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
    }

    async Task<PlacementPlan?> PlacementFlow(MigrationOffer o)
    {
        for (int i = 0; i < 480 && (pairDialogOpen || dialogOpen); i++) await Task.Delay(250);   // the Allow question comes first (about 2 minutes at most)
        if (pairDialogOpen || dialogOpen) return null;
        dialogOpen = true;
        try
        {
            var env = PlaceEnv.Current();
            var lay = await Task.Run(DiskProbe.Read);
            if (MigrationPrefs.Mode == MigrationMode.Auto)   // Smart Autopilot: no question when a safe place exists. Same drives first, else <your profile>\Migrated\<old laptop>\<drive>; otherwise the dialog below asks.
            {
                var (autoA, _) = PlacementEngine.PlanSameDrives(o, lay, env);
                if (autoA != null) return autoA;
                try
                {
                    var migrated = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Migrated");
                    var (autoF, autoProblems) = PlacementEngine.PlanFolder(o, migrated, lay);
                    if (autoF != null && autoProblems.Count == 0) return autoF;
                }
                catch { }
            }
            while (true)
            {
                var (planA, probA) = PlacementEngine.PlanSameDrives(o, lay, env);
                var (props, probB) = PlacementEngine.ProposeNewDrive(o, lay);

                var panel = new StackPanel { Spacing = 6, MinWidth = 480 };
                panel.Children.Add(new TextBlock { Text = $"{o.FromName} ({OsInfo.Name(o.FromOs)}) wants to move {Fmt(o.DataBytes)} ({o.DataFiles} file{(o.DataFiles == 1 ? "" : "s")}) to this laptop. Nothing is sent before you choose where it goes.", TextWrapping = TextWrapping.Wrap });
                foreach (var g in o.Groups)
                    panel.Children.Add(new TextBlock { Text = o.IsUserGroup(g) ? $"Old {g.Letter}: user folders, {Fmt(g.Bytes)}" : $"Old {g.Letter}: {Fmt(g.Bytes)}" + (g.DriveTotal > 0 ? $" (a {Fmt(g.DriveTotal)} drive)" : ""), Opacity = 0.8, Margin = new Thickness(12, 0, 0, 0) });

                TextBlock Note(string t, Brush? b = null) { var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(32, 0, 0, 0), Opacity = b == null ? 0.8 : 1 }; if (b != null) tb.Foreground = b; return tb; }
                RadioButton Radio(string title, bool on, bool enabled) => new RadioButton { GroupName = "place", Content = title, IsChecked = on, IsEnabled = enabled, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };

                // a) same drives
                var rbA = Radio("Same drives as the old laptop", planA != null, planA != null);
                panel.Children.Add(rbA);
                if (planA != null) foreach (var l in planA.Lines) panel.Children.Add(Note(l));
                else foreach (var pr in probA) panel.Children.Add(Note("Not possible: " + pr, Res("WarnBrush")));
                panel.Children.Add(Note("Windows itself is never copied. The old C: only fills your own folders."));

                // b) one new drive
                var rbB = Radio($"One new drive named \"{PlacementEngine.DriveLabel(o.FromName)}\"", false, props.Count > 0);
                if (StoreEdition.Allows(StoreFeature.DiskChange)) panel.Children.Add(rbB);   // hidden only where an edition cannot change drives (Phase 7: the Store edition can, after the same preview and the Windows question)
                var combo = new ComboBox { Margin = new Thickness(32, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
                if (props.Count > 0 && StoreEdition.Allows(StoreFeature.DiskChange))
                {
                    foreach (var p in props) combo.Items.Add($"{p.Letter}:  {Fmt(p.NewSize)}  -  {p.Where}");
                    combo.SelectedIndex = 0; panel.Children.Add(combo);
                    panel.Children.Add(Note("A new, empty drive is made from free space. Existing drives are never formatted or deleted. You will see a preview and a backup warning first."));
                }
                foreach (var pr in probB) panel.Children.Add(Note((props.Count > 0 ? "Note: " : "Not possible: ") + pr, Res("WarnBrush")));

                // c) a folder
                bool noneYet = planA == null;
                var rbC = Radio("A folder I choose", noneYet, true);
                panel.Children.Add(rbC);
                panel.Children.Add(Note($"Everything goes into <folder>\\{PlacementEngine.FolderName(o.FromName)}\\ (for example on an external disk)."));
                if (planA == null && props.Count == 0) panel.Children.Add(Note("Choose this when there is not enough room on a drive of this laptop.", Res("WarnBrush")));

                var dlg = new MiDialog
                {
                    Title = "Where should the data go?", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 520, Content = panel },
                    PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                };
                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;

                if (rbA.IsChecked == true && planA != null) return planA;
                if (rbB.IsChecked == true && props.Count > 0)
                {
                    var made = await MakeNewDrive(o, props[Math.Max(0, combo.SelectedIndex)]);
                    if (made != null) return made;
                    lay = await Task.Run(DiskProbe.Read);   // the disks may have changed
                    continue;
                }
                if (rbC.IsChecked == true)
                {
                    var f = await ChooseFolderPlan(o, lay);
                    if (f != null) return f;
                }
            }
        }
        finally { dialogOpen = false; }
    }

    async Task<PlacementPlan?> ChooseFolderPlan(MigrationOffer o, DiskLayout lay)
    {
        var pk = Init(new FolderPicker()); pk.FileTypeFilter.Add("*");
        var f = await pk.PickSingleFolderAsync(); if (f == null) return null;
        var (plan, problems) = PlacementEngine.PlanFolder(o, f.Path, lay);
        if (plan == null) { await PlaceMsg("This folder cannot be used", string.Join("\n", problems)); return null; }
        string? err = await Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(plan.Base!);
                var t = Path.Combine(plan.Base!, ".moveit-write-test-" + Guid.NewGuid().ToString("N")[..6]);
                File.WriteAllText(t, "x"); File.Delete(t); return (string?)null;
            }
            catch (Exception ex) { return Plain.Why(ex); }
        });
        if (err != null) { await PlaceMsg("Move It cannot write to this folder", err + "\nChoose another folder."); return null; }
        return plan;
    }

    // b) preview + backup warning + explicit confirmation, then the one elevated step, then the new drive is the place.
    async Task<PlacementPlan?> MakeNewDrive(MigrationOffer o, NewDriveProposal p)
    {
        bool brand = cfg.BrandingOn;
        var panel = new StackPanel { Spacing = 8, MinWidth = 480 };
        void T(string t, bool bold = false, Brush? br = null) { var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal }; if (br != null) tb.Foreground = br; panel.Children.Add(tb); }
        T("This is what Move It will do:", true);
        if (p.ShrinkLetter != null) T($"1. Make drive {p.ShrinkLetter}: smaller by {Fmt(p.ShrinkBytes)} (only free space is taken; nothing on it is deleted or formatted).");
        else T($"1. Use unallocated space on disk {p.Disk}. No existing drive is changed.");
        T($"2. Make a new, empty drive {p.Letter}: named \"{p.Label}\", {Fmt(p.NewSize)}, NTFS" + (p.Smaller ? $" (smaller than the ideal {Fmt(p.IdealSize)}, because this disk has no more room)." : "."));
        T(brand ? "3. The new drive gets the Move It icon (Settings > MOVE IT branding is on)." : "3. The new drive keeps the normal drive icon (MOVE IT branding is off).");
        T("Existing partitions are never formatted or deleted. Only the new, empty partition is formatted. If the new drive cannot be made after the shrink, Move It makes the first drive as big as before again.");
        T("Windows will ask for administrator permission once. Do not switch the laptop off or close Move It while this runs (it can take a few minutes).");
        T("BACKUP WARNING: changing the layout of a disk is normally safe, but a power cut or a disk error during the change can cost data. Back up anything you cannot lose first.", true, Res("WarnBrush"));
        var ok = new CheckBox { Content = "I have a backup of anything important and I want Move It to change the disk." };
        panel.Children.Add(ok);
        var dlg = new MiDialog
        {
            Title = "Make a new drive?", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 480, Content = panel },
            PrimaryButtonText = "Make the drive", CloseButtonText = "Back", DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = false,
            XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        ok.Checked += (_, _) => dlg.IsPrimaryButtonEnabled = true;
        ok.Unchecked += (_, _) => dlg.IsPrimaryButtonEnabled = false;
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;

        var wait = new MiDialog
        {
            Title = "Making the new drive…",
            Content = new StackPanel { Spacing = 12, Children = { new ProgressRing { IsActive = true, Width = 48, Height = 48 }, new TextBlock { Text = "This can take a few minutes. Do not close Move It or switch the laptop off.", TextWrapping = TextWrapping.Wrap } } },
            XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        var shown = wait.ShowAsync();   // not awaited: it stays open while the disk step runs
        PartResult r;
        try { r = await PartitionRunner.RunAsync(p, brand, CancellationToken.None); }
        catch (Exception ex) { r = new PartResult(false, "", "The disk step failed: " + Plain.Why(ex), false, false); }
        finally { wait.Hide(); }
        try { await shown; } catch { }
        if (!r.Ok) { await PlaceMsg("The new drive was not made", r.Message); return null; }

        var lay2 = await Task.Run(DiskProbe.Read);
        var (plan, problems) = PlacementEngine.PlanFolder(o, r.Letter + ":\\", lay2, PlaceMode.NewDrive);
        if (plan == null) { await PlaceMsg($"The new drive {r.Letter}: was made, but cannot be used", string.Join("\n", problems) + "\nChoose another place (the drive stays; you can use it later)."); return null; }
        plan.Lines.Insert(0, $"New drive {r.Letter}: \"{p.Label}\" was made ({Fmt(p.NewSize)})" + (p.ShrinkLetter != null ? $" from free space of {p.ShrinkLetter}:." : " from unallocated space."));
        return plan;
    }
}
