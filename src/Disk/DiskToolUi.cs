using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Phase 7: "Disks and drives" (More features > Disks and drives). One page: the disks and drives of this laptop (read only), and two changes behind a preview:
// "Make a drive smaller" and "Make a new drive". The rules are in DiskPlan.cs, the administrator step in DiskRun.cs and MigrationPlacement.cs (PartitionRunner).
// Nothing is changed before the person has seen the preview and ticked the backup box; Windows then asks for administrator permission once.
// The page uses the normal tool page, dialogs and buttons of the app: no new look.
public sealed partial class MainWindow
{
    const long DiskGiB = 1L << 30;

    async Task<ContentDialogResult> DiskDialog(MiDialog dlg)
    {
        dialogOpen = true;
        try { return await dlg.ShowAsync(); }
        finally { dialogOpen = false; }
    }

    MiDialog DiskBox(string title, FrameworkElement body, string primary, string close, bool primaryOn) => new()
    {
        Title = title, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 480, Content = body },
        PrimaryButtonText = primary, CloseButtonText = close, DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = primaryOn,
        XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
    };

    static TextBlock DiskText(string t, bool bold = false, Brush? brush = null, double opacity = 1)
    {
        var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Opacity = opacity, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        if (brush != null) tb.Foreground = brush;
        return tb;
    }

    // a message box: no primary button (an empty text hides it), only OK
    async Task DiskMsg(string title, string text) => await DiskDialog(DiskBox(title, DiskText(text), "", "OK", false));

    /// preview of the steps + backup warning + the tick box; true only when the person ticked the box and pressed the button
    async Task<bool> DiskConfirm(string title, IEnumerable<string> steps, string primary)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 480 };
        panel.Children.Add(DiskText("This is what Move It will do:", true));
        int n = 1; foreach (var t in steps) panel.Children.Add(DiskText($"{n++}. {t}"));
        panel.Children.Add(DiskText("Windows will ask for administrator permission once. Do not switch the laptop off or close Move It while this runs (it can take a few minutes)."));
        panel.Children.Add(DiskText("BACKUP WARNING: changing the layout of a disk is normally safe, but a power cut or a disk error during the change can cost data. Back up anything you cannot lose first.", true, Res("WarnBrush")));
        var ok = new CheckBox { Content = "I have a backup of anything important and I want Move It to change the disk." };
        panel.Children.Add(ok);
        var dlg = DiskBox(title, panel, primary, "Back", false);
        ok.Checked += (_, _) => dlg.IsPrimaryButtonEnabled = true;
        ok.Unchecked += (_, _) => dlg.IsPrimaryButtonEnabled = false;
        return await DiskDialog(dlg) == ContentDialogResult.Primary;
    }

    async Task<T> DiskBusy<T>(string title, Func<Task<T>> work)
    {
        var wait = new MiDialog
        {
            Title = title,
            Content = new StackPanel { Spacing = 12, Children = { new ProgressRing { IsActive = true, Width = 48, Height = 48 }, new TextBlock { Text = "This can take a few minutes. Do not close Move It or switch the laptop off.", TextWrapping = TextWrapping.Wrap } } },
            XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        dialogOpen = true;
        var shown = wait.ShowAsync();   // not awaited: it stays open while the disk step runs
        try { return await work(); }
        finally { wait.Hide(); try { await shown; } catch { } dialogOpen = false; }
    }

    static Border DiskCard(FrameworkElement c) => new() { Style = (Style)Application.Current.Resources["SettingCard"], Child = c };

    // how the disk is divided: one segment per partition, width by size (small ones keep a visible minimum)
    static FrameworkElement DiskMap(List<PartInfo> parts, long unallocated)
    {
        var map = new Grid { Height = 10, ColumnSpacing = 2 };
        void Segment(long size, double opacity, string tip)
        {
            map.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, size), GridUnitType.Star), MinWidth = 6 });
            var seg = new Microsoft.UI.Xaml.Shapes.Rectangle { RadiusX = 3, RadiusY = 3, Opacity = opacity, Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
            ToolTipService.SetToolTip(seg, tip);
            Grid.SetColumn(seg, map.ColumnDefinitions.Count - 1); map.Children.Add(seg);
        }
        foreach (var q in parts) Segment(q.Size, q.Letter.Length == 1 ? 0.9 : 0.45, q.Letter.Length == 1 ? $"{q.Letter}:  {Fmt(q.Size)}" : DiskPlanner.PartLine(q));
        if (unallocated > 0) Segment(unallocated, 0.18, $"Unallocated: {Fmt(unallocated)}");
        return map;
    }

    // one drive: the full plain-words line, and how full it is
    static FrameworkElement DiskVolumeRow(VolumeInfo v)
    {
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(DiskText(DiskPlanner.VolumeLine(v)));
        if (v.Ready && v.Total > 0)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 100.0 * (v.Total - v.Free) / v.Total };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, $"Drive {v.Letter} used space");
            row.Children.Add(bar);
        }
        return row;
    }

    async void DiskTools_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        var host = new StackPanel { Spacing = 12 };
        DiskLayout lay = new();
        bool loading = false;
        void Draw(string? note)
        {
            host.Children.Clear();
            host.Children.Add(DiskText("This is how the disks of this laptop look now. Move It only reads them on this page. A change needs your OK after a preview, and Windows asks for administrator permission once."));
            if (!lay.Detailed)
                host.Children.Add(DiskText("Move It could not read the disk layout" + (lay.Note.Length > 0 ? " (" + lay.Note + ")" : "") + ". The drives are shown without details and cannot be changed here.", false, Res("WarnBrush")));
            foreach (var d in lay.Disks.OrderBy(x => x.Number))
            {
                var card = new StackPanel { Spacing = 10 };
                card.Children.Add(DiskText(DiskPlanner.DiskTitle(d), true));
                var parts = lay.Partitions.Where(x => x.Disk == d.Number).OrderBy(x => x.Number).ToList();
                long room = DiskPlanner.UnallocatedRoom(d);
                if (parts.Count > 0) card.Children.Add(DiskMap(parts, room));
                foreach (var v in lay.Volumes.Where(x => x.Disk == d.Number).OrderBy(x => x.Letter)) card.Children.Add(DiskVolumeRow(v));
                foreach (var q in parts.Where(x => x.Letter.Length != 1 || lay.Vol(x.Letter) == null)) card.Children.Add(DiskText(DiskPlanner.PartLine(q), false, null, 0.65));
                if (room > 0) card.Children.Add(DiskText($"Unallocated space: {Fmt(room)} (a new drive can use it)", false, null, 0.85));
                host.Children.Add(DiskCard(card));
            }
            var other = lay.Volumes.Where(x => x.Disk < 0).OrderBy(x => x.Letter).ToList();
            if (other.Count > 0)
            {
                var card = new StackPanel { Spacing = 10 };
                card.Children.Add(DiskText(lay.Detailed ? "Other drives (USB, network, DVD)" : "Drives", true));
                foreach (var v in other) card.Children.Add(DiskVolumeRow(v));
                host.Children.Add(DiskCard(card));
            }
            bool canChange = lay.Detailed && StoreEdition.Allows(StoreFeature.DiskChange);
            if (!StoreEdition.Allows(StoreFeature.DiskChange)) host.Children.Add(DiskText(StoreEdition.Explain(StoreFeature.DiskChange)));
            var shrink = new Button { Content = "Make a drive smaller…", IsEnabled = canChange }; ToolStyle(shrink);
            var make = new Button { Content = "Make a new drive…", IsEnabled = canChange }; ToolStyle(make, true);
            var refresh = new Button { Content = "Refresh" }; ToolStyle(refresh);
            shrink.Click += async (_, _) => { if (dialogOpen || loading) return; var n = await DiskShrinkFlow(lay); await Reload(n); };
            make.Click += async (_, _) => { if (dialogOpen || loading) return; var n = await DiskNewDriveFlow(lay); await Reload(n); };
            refresh.Click += async (_, _) => { if (dialogOpen || loading) return; await Reload(null); };
            host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { shrink, make, refresh } });
            if (canChange) host.Children.Add(DiskText("Changing a drive needs administrator permission. You see a preview first.", false, null, 0.65));
            if (!string.IsNullOrEmpty(note)) host.Children.Add(DiskText(note));
        }
        async Task Reload(string? note)
        {
            if (loading) return;
            loading = true;
            host.Children.Clear();
            host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new ProgressRing { IsActive = true, Width = 24, Height = 24 }, new TextBlock { Text = "Reading the disks…", VerticalAlignment = VerticalAlignment.Center } } });
            try { lay = await Task.Run(DiskProbe.Read); }
            catch (Exception ex) { lay = new DiskLayout { Note = Plain.Why(ex) }; }
            loading = false;
            Draw(note);
        }
        await ShowToolPage("Disks and drives", host, opened: () => { _ = Reload(null); });
    });

    // ---------- make a drive smaller ----------
    async Task<string?> DiskShrinkFlow(DiskLayout lay)
    {
        var items = new List<(VolumeInfo V, ShrinkRoom R)>(); var notes = new List<string>();
        foreach (var v in lay.Volumes.Where(x => x.Type == DriveType.Fixed).OrderBy(x => x.Letter))
        {
            var r = DiskPlanner.RoomFor(v, lay, newPartition: false);
            if (r.Eligible) items.Add((v, r)); else if (r.Problem != null) notes.Add(r.Problem);
        }
        if (items.Count == 0) { await DiskMsg("No drive can be made smaller", notes.Count > 0 ? string.Join("\n", notes) : "No drive has free space that can be given away."); return null; }

        var combo = new ComboBox { Header = "Which drive?", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (v, r) in items) combo.Items.Add(new ComboBoxItem { Content = $"{DiskPlanner.VolumeLine(v)}  -  can give up to {Fmt(r.Max)}", Tag = v.Letter });
        var gb = new NumberBox { Header = "How many GB to take", Minimum = 1, SmallChange = 1, LargeChange = 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] };
        void Sync()
        {
            var (v, r) = items[Math.Max(0, combo.SelectedIndex)];
            gb.Maximum = r.Max / DiskGiB;
            gb.Value = Math.Min(r.Max / DiskGiB, Math.Max(1, double.IsNaN(gb.Value) ? 1 : gb.Value));
            info.Text = $"{v.Letter}: has {Fmt(v.Free)} free. Up to {Fmt(r.Max)} can be taken; the drive keeps at least {Fmt(r.Reserve)} free." + (v.MinSize < 0 ? " Windows checks the exact limit again when you confirm." : "");
        }
        combo.SelectionChanged += (_, _) => Sync();
        combo.SelectedIndex = 0; Sync();
        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        panel.Children.Add(DiskText("Only free space is taken. Nothing on the drive is deleted or formatted."));
        panel.Children.Add(combo); panel.Children.Add(gb); panel.Children.Add(info);
        foreach (var n in notes) panel.Children.Add(DiskText("Not possible: " + n, false, Res("WarnBrush"), 0.9));
        if (await DiskDialog(DiskBox("Make a drive smaller", panel, "Preview", "Cancel", true)) != ContentDialogResult.Primary) return null;

        if (double.IsNaN(gb.Value)) { await DiskMsg("Choose a size", "Type how many GB to take."); return null; }
        string letter = (string)((ComboBoxItem)combo.SelectedItem).Tag;
        var (p, why) = DiskPlanner.ProposeShrink(lay, letter, (long)Math.Floor(gb.Value));
        if (p == null) { await DiskMsg("This cannot be done", why ?? "The size is not allowed."); return null; }
        if (!await DiskConfirm("Make drive " + p.Letter + ": smaller?", DiskPlanner.ShrinkSteps(p), "Make it smaller")) return null;

        ShrinkResult r2;
        try { r2 = await DiskBusy("Making the drive smaller…", () => ShrinkRunner.RunAsync(p)); }
        catch (Exception ex) { r2 = new ShrinkResult(false, "The disk step failed: " + Plain.Why(ex), 0); }
        if (!r2.Ok) { await DiskMsg("The drive was not changed", r2.Message); return null; }
        return $"Drive {p.Letter}: is now {Fmt(p.Bytes)} smaller. The freed space is unallocated: use \"Make a new drive\" for it, or Disk Management > Extend Volume to give it back.";
    }

    // ---------- make a new drive ----------
    async Task<string?> DiskNewDriveFlow(DiskLayout lay)
    {
        var combo = new ComboBox { Header = "Where does the space come from?", HorizontalAlignment = HorizontalAlignment.Stretch };
        var max = new List<long>(); var notes = new List<string>();
        foreach (var d in lay.Disks.OrderBy(x => x.Number))
        {
            long room = DiskPlanner.UnallocatedRoom(d); if (room == 0) continue;
            if (string.Equals(d.Style, "MBR", StringComparison.OrdinalIgnoreCase) && d.Parts >= 4) { notes.Add($"Disk {d.Number} already has 4 partitions (the most an MBR disk allows)."); continue; }
            combo.Items.Add(new ComboBoxItem { Content = $"Unallocated space on disk {d.Number} ({d.Name}), {Fmt(room)}  -  nothing is shrunk", Tag = "U:" + d.Number }); max.Add(room);
        }
        foreach (var v in lay.Volumes.Where(x => x.Type == DriveType.Fixed).OrderBy(x => x.Letter))
        {
            var r = DiskPlanner.RoomFor(v, lay, newPartition: true);
            if (r.Eligible) { combo.Items.Add(new ComboBoxItem { Content = $"Take it from {v.Letter}:  -  up to {Fmt(r.Max)} (the drive keeps {Fmt(r.Reserve)} free)", Tag = "V:" + v.Letter }); max.Add(r.Max); }
            else if (r.Problem != null) notes.Add(r.Problem);
        }
        if (combo.Items.Count == 0) { await DiskMsg("No new drive can be made", notes.Count > 0 ? string.Join("\n", notes) : "There is no unallocated space and no drive with enough free space."); return null; }

        var gb = new NumberBox { Header = "Size of the new drive in GB", Minimum = 1, SmallChange = 1, LargeChange = 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        var label = new TextBox { Header = "Name of the new drive", Text = "New drive", MaxLength = 32, HorizontalAlignment = HorizontalAlignment.Stretch };
        void Sync()
        {
            long m = max[Math.Max(0, combo.SelectedIndex)];
            gb.Maximum = m / DiskGiB;
            gb.Value = Math.Min(m / DiskGiB, Math.Max(1, double.IsNaN(gb.Value) ? 1 : gb.Value));
        }
        combo.SelectionChanged += (_, _) => Sync();
        combo.SelectedIndex = 0; Sync();
        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        panel.Children.Add(DiskText("A new, empty drive is made from free space. Existing drives are never formatted or deleted."));
        panel.Children.Add(combo); panel.Children.Add(gb); panel.Children.Add(label);
        foreach (var n in notes) panel.Children.Add(DiskText("Note: " + n, false, Res("WarnBrush"), 0.9));
        if (await DiskDialog(DiskBox("Make a new drive", panel, "Preview", "Cancel", true)) != ContentDialogResult.Primary) return null;

        if (double.IsNaN(gb.Value)) { await DiskMsg("Choose a size", "Type how many GB the new drive should have."); return null; }
        string tag = (string)((ComboBoxItem)combo.SelectedItem).Tag;
        NewDriveProposal? p; string? why;
        if (tag.StartsWith("U:") && int.TryParse(tag.AsSpan(2), out int disk)) (p, why) = DiskPlanner.ProposeNew(lay, disk, null, (long)Math.Floor(gb.Value), label.Text);
        else if (tag.StartsWith("V:") && tag.Length == 3) { var v = lay.Vol(tag.Substring(2)); (p, why) = v == null ? (null, "That drive was not found.") : DiskPlanner.ProposeNew(lay, v.Disk, v.Letter, (long)Math.Floor(gb.Value), label.Text); }
        else { p = null; why = "That choice is not valid."; }
        if (p == null) { await DiskMsg("This cannot be done", why ?? "The size is not allowed."); return null; }

        var steps = new List<string>
        {
            p.ShrinkLetter != null ? $"Make drive {p.ShrinkLetter}: smaller by {Fmt(p.ShrinkBytes)} (only free space is taken; nothing on it is deleted or formatted)." : $"Use unallocated space on disk {p.Disk}. No existing drive is changed.",
            $"Make a new, empty drive {p.Letter}: named \"{p.Label}\", {Fmt(p.NewSize)}, NTFS. It keeps the normal drive icon.",
            "Existing partitions are never formatted or deleted. Only the new, empty partition is formatted. If the new drive cannot be made after a shrink, Move It makes the first drive as big as before again."
        };
        if (!await DiskConfirm("Make a new drive?", steps, "Make the drive")) return null;

        PartResult r2;
        try { r2 = await DiskBusy("Making the new drive…", () => PartitionRunner.RunAsync(p, false, CancellationToken.None)); }
        catch (Exception ex) { r2 = new PartResult(false, "", "The disk step failed: " + Plain.Why(ex), false, false); }
        if (!r2.Ok) { await DiskMsg("The new drive was not made", r2.Message); return null; }
        return $"New drive {r2.Letter}: \"{p.Label}\" was made ({Fmt(p.NewSize)}). It is empty and ready to use.";
    }
}
