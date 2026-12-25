using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Card "Folders MOVE IT keeps organized": every folder with background sorting turned on, with its mode, how many files were moved,
// when it was sorted last, and the buttons Sort now / Turn off / Undo sorting. Shown on the Organize page and on the Folder Sync dashboard.
public sealed partial class MainWindow
{
    // Tool pages (Auto updater, Organize a folder...) keep dialogOpen = true while they are on screen, so Confirm() would silently answer "no" there.
    // This question box has its own guard, so it works on top of a tool page, and it never shows two boxes at once.
    bool toolAsk;
    async Task<bool> AskOnToolPage(string title, string text, string yes, string no)
    {
        if (toolAsk) return false;
        toolAsk = true;
        try
        {
            var r = await new MiDialog
            {
                Title = title, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 420, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } },
                PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            return r == ContentDialogResult.Primary;
        }
        finally { toolAsk = false; }
    }

    static string ModeName(string m) => m switch { "size" => "by size", "date" => "by date", "custom" => "own rules", _ => "by type" };

    static string? SafeRoot(string? path) { try { return string.IsNullOrEmpty(path) ? null : Path.GetPathRoot(path); } catch { return null; } }
    static bool SameRoot(string a, string b) => string.Equals(SafeRoot(a), SafeRoot(b), StringComparison.OrdinalIgnoreCase);

    // drive = only the folders on that drive; showHead = false when the caller draws its own heading (the Organize folders dashboard)
    StackPanel BuildKeptFoldersCard(Action? onChanged, string? drive = null, bool showHead = true)
    {
        var host = new StackPanel { Spacing = 10, Margin = showHead ? new Thickness(0, 16, 0, 0) : new Thickness(0) };
        void Draw()
        {
            host.Children.Clear();
            if (showHead) host.Children.Add(ToolHead("Folders Move It keeps organized"));
            var list = FolderAuto.All().Where(a => drive == null || SameRoot(a.Folder, drive)).ToList();
            if (list.Count == 0)
            {
                host.Children.Add(new TextBlock { Text = drive != null ? "No folder on this drive is kept sorted in the background yet. Press \"Organize a folder\" and turn on \"Keep this folder sorted in the background\"." : "No folder is sorted in the background yet. Turn on \"Keep this folder sorted in the background\" above.", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] });
                return;
            }
            if (showHead) host.Children.Add(new TextBlock { Text = "Sorting runs while Move It is open (also hidden in the tray). If you close Move It completely, sorting pauses and runs once when it starts again.", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] });
            foreach (var c in list)
            {
                var f = c; var (total, last, undoable) = FolderOrganizer.Stats(f.Folder);
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                var title = new TextBlock { Text = f.Folder, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                var info = new TextBlock
                {
                    Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap,
                    Text = $"Sorted {ModeName(f.Mode)}" + (f.IncludeSub ? " (including sub-folders)" : "") + $"  •  {total} file(s) moved so far  •  last sorted: {(last?.ToString("g") ?? "not yet")}" + (Directory.Exists(f.Folder) ? "" : "  •  folder not found")
                };
                var sortNow = new Button { Content = "Sort now" }; ToolStyle(sortNow, true);
                var off = new Button { Content = "Turn off" }; ToolStyle(off);
                var undo = new Button { Content = "Undo sorting", IsEnabled = undoable > 0 || FolderOrganizer.LoadJournal(f.Folder).Created.Count > 0 }; ToolStyle(undo);
                sortNow.Click += async (_, _) =>
                {
                    sortNow.IsEnabled = false; status.Text = "Sorting…";
                    try { int n = await Task.Run(() => FolderAuto.SortNow(f)); if (n > 0) Toasts.Notify("Folder sorted", $"Moved {n} file(s) in {Path.GetFileName(f.Folder.TrimEnd((char)92))}."); status.Text = n == 0 ? "Nothing to sort right now." : $"Moved {n} file(s)."; }
                    catch (Exception ex) { status.Text = Plain.Why(ex); }
                    onChanged?.Invoke(); Draw();
                };
                off.Click += (_, _) => { FolderAuto.TurnOff(f.Folder); onChanged?.Invoke(); Draw(); };
                undo.Click += async (_, _) =>
                {
                    if (!await AskOnToolPage("Undo sorting?", "Every file that Move It sorted in this folder goes back to where it was. Background sorting for this folder is turned off first, so it does not sort again at once.", "Undo sorting", "Cancel")) return;
                    FolderAuto.TurnOff(f.Folder);
                    var (back, errs) = FolderOrganizer.Undo(f.Folder);
                    status.Text = $"Put {back} file(s) back. Background sorting is off." + (errs.Count > 0 ? " " + string.Join("; ", errs.Take(3)) : "");
                    onChanged?.Invoke(); Draw();
                    host.Children.Add(new TextBlock { Text = status.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
                };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                buttons.Children.Add(sortNow); buttons.Children.Add(off); buttons.Children.Add(undo);
                host.Children.Add(new StackPanel { Spacing = 6, Padding = new Thickness(0, 6, 0, 6), Children = { title, info, buttons, status } });
            }
        }
        Draw();
        return host;
    }

    // ---------- Organize folders dashboard ----------
    // For every drive: the folders Move It keeps sorted there, with Sort now / Turn off / Undo.
    // drive == null: all drives (More > Organize folders). drive == "C:\\": only that drive (Storage manager, after a scan).
    // organize(null) = choose a folder in the Organize tool; organize(path) = open it with that folder.
    StackPanel BuildOrganizeDashboard(string? drive, Action<string?> organize)
    {
        var p = new StackPanel { Spacing = 14, MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24) };
        p.ChildrenTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection { new Microsoft.UI.Xaml.Media.Animation.EntranceThemeTransition { FromVerticalOffset = 18 } };
        var logo = ClnIcon("\uE8B7", StepAnim.Violet, 72); logo.CornerRadius = new CornerRadius(22); logo.HorizontalAlignment = HorizontalAlignment.Center;
        if (logo.Child is FontIcon li) li.FontSize = 34;
        p.Children.Add(logo);
        p.Children.Add(new TextBlock { Text = "Organize folders", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center });
        var sub = Caption(drive == null
            ? "Every drive and the folders Move It keeps sorted on it. Sorting runs while Move It is open (also hidden in the tray). Nothing is ever deleted."
            : $"The folders Move It keeps sorted on {SafeRoot(drive)?.TrimEnd('\\')}. Sorting runs while Move It is open (also hidden in the tray). Nothing is ever deleted.");
        sub.TextAlignment = TextAlignment.Center; sub.MaxWidth = 540; sub.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(sub);

        var add = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }; ToolStyle(add, true);
        var ac = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        ac.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 14 }); ac.Children.Add(new TextBlock { Text = "Organize a folder" });
        add.Content = ac; add.Click += (_, _) => organize(null); p.Children.Add(add);

        var roots = new List<string>();
        void AddRoot(string? r) { if (!string.IsNullOrEmpty(r) && !roots.Contains(r, StringComparer.OrdinalIgnoreCase)) roots.Add(r); }
        if (drive != null) AddRoot(SafeRoot(drive));
        else
        {
            try { foreach (var d in DriveInfo.GetDrives()) { try { if (d.DriveType == DriveType.Fixed && d.IsReady) AddRoot(d.Name); } catch { } } } catch { }
            foreach (var a in FolderAuto.All()) AddRoot(SafeRoot(a.Folder));   // a drive that is not connected right now keeps its entry
        }
        foreach (var root in roots) p.Children.Add(OrganizeDriveSection(root));
        if (roots.Count == 0) p.Children.Add(Caption("No drive could be read."));
        return p;
    }

    FrameworkElement OrganizeDriveSection(string root)
    {
        string name = root.TrimEnd('\\'), lab = "", space = "Not connected right now";
        try { var d = new DriveInfo(root); if (d.IsReady) { lab = d.VolumeLabel; space = $"{CleanFmt.Bytes(d.AvailableFreeSpace)} free of {CleanFmt.Bytes(d.TotalSize)}"; } } catch { }
        var body = new StackPanel { Spacing = 10 };
        var head = ClnCols(ClnAuto, ClnStar, ClnAuto); head.ColumnSpacing = 14;
        head.Children.Add(ClnIcon("\uEDA2", StepAnim.Cyan, 44));
        var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(lab) ? name : $"{lab} ({name})", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        tx.Children.Add(Caption(space));
        Grid.SetColumn(tx, 1); head.Children.Add(tx);
        var chip = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        void Chip()
        {
            int n = FolderAuto.All().Count(a => SameRoot(a.Folder, root));
            chip.Content = SmChip(n == 0 ? "None yet" : n == 1 ? "1 folder organized" : $"{n} folders organized", n == 0 ? ClnGrey : StepAnim.Green);
        }
        Chip(); Grid.SetColumn(chip, 2); head.Children.Add(chip);
        body.Children.Add(head);
        body.Children.Add(BuildKeptFoldersCard(Chip, root, false));
        return SmPanel(body);
    }

    // More > Organize folders: the dashboard as its own page, all drives. The Organize tool opens from here and this page comes back when it closes.
    async void OrganizeDash_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        void Organize(string? folder) { organizeStart = folder; FromDash(FolderTools_Click, OrganizeDash_Click); }
        await ShowToolPage("Organize folders", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = BuildOrganizeDashboard(null, Organize) }, null, null);
    });
}
