using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace MoveIt;

// Settings > "Organize a folder and its icon": pick any folder (or one of the synced folders), sort its files by type / size / date / own rules,
// and give the folder one of 4 preset icons or the user's own picture (the "+" tile). Everything is previewed first; sorting can be undone.
public sealed partial class MainWindow
{
    static async Task<BitmapImage> PngImage(byte[] png, int px)
    {
        var bi = new BitmapImage { DecodePixelWidth = px };
        using var ras = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(ras)) { w.WriteBytes(png); await w.StoreAsync(); w.DetachStream(); }
        ras.Seek(0);
        await bi.SetSourceAsync(ras);
        return bi;
    }

    static bool FolderNotAllowed(string f) => BadSyncFolder(f) || StorageManagerEngine.IsProtected(f);

    async void FolderTools_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        string? folder = null; OrgPlan? plan = null; OrgOptions opts = new();
        var where = new TextBlock { Text = "No folder chosen yet.", TextWrapping = TextWrapping.Wrap };
        var choose = new Button { Content = "Choose a folder", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(choose);
        var synced = new ComboBox { Header = "Or one of your synced folders", HorizontalAlignment = HorizontalAlignment.Stretch };
        var syncedPaths = SyncPairStore.Load().SelectMany(p => new[] { p.A, p.B }).Where(x => !x.StartsWith("moveit://") && Directory.Exists(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var x in syncedPaths) synced.Items.Add(x);
        synced.Visibility = syncedPaths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var basis = new ComboBox { Header = "Sort the files by", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var t in new[] { "File type (Images, Videos, Documents...)", "Size (small, medium, large, huge)", "Date changed (year-month)", "My own rules" }) basis.Items.Add(t);
        basis.SelectedIndex = 0;
        var rules = new TextBox { Header = "One rule per line:  Folder name = .ext name:word >100MB <10KB", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, Text = FolderOrganizer.SampleRules, Visibility = Visibility.Collapsed };
        var preview = new Button { Content = "Preview", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(preview);
        var apply = new Button { Content = "Sort the files now", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(apply, true);
        var undo = new Button { Content = "Undo sorting of this folder", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(undo);
        var unsort = new Button { Content = "Unsort everything (put all files back in the main folder)", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(unsort);
        void UndoState() { bool has = folder != null && FolderOrganizer.HasUndo(folder); undo.IsEnabled = has; unsort.IsEnabled = folder != null && Directory.Exists(folder) && (has || FolderOrganizer.LoadJournal(folder).Created.Count > 0); }
        var previewText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };

        var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var reset = new Button { Content = "Use the normal folder icon", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(reset);

        var auto = new ToggleSwitch { Header = "Keep this folder sorted in the background", OnContent = "On: new files are sorted automatically", OffContent = "Off" };
        bool settingAuto = false;

        string Mode() => basis.SelectedIndex switch { 1 => "size", 2 => "date", 3 => "custom", _ => "type" };
        void Refresh() { plan = null; apply.IsEnabled = false; previewText.Text = ""; if (auto.IsOn && folder != null) FolderAuto.Set(folder, Mode(), rules.Text, true, opts); UndoState(); }
        bool Ready() { if (folder != null && Directory.Exists(folder)) return true; status.Text = "Choose a folder first."; return false; }
        void SetFolder(string f)
        {
            if (FolderNotAllowed(f)) { status.Text = "This folder is not allowed (a drive, your whole profile, or system/app folders)."; return; }
            folder = f; where.Text = f;
            status.Text = "";
            try   // every chosen folder gets the default Move It icon at once; it can be changed on the right
            {
                if (FolderIcons.Current(f) == null) { var d0 = FolderIcons.Presets[0]; FolderIcons.Apply(f, FolderIcons.PresetIco(d0), d0.Id); status.Text = "This folder now has the default Move It icon. You can pick another one on the right."; }
                else status.Text = "This folder has a Move It icon (" + FolderIcons.Current(f) + ").";
            }
            catch (Exception ex) { status.Text = "Could not set the default icon: " + Plain.Why(ex); }
            opts = FolderOrganizer.SavedChoice(f) ?? new OrgOptions();
            settingAuto = true; auto.IsOn = FolderAuto.IsOn(f); settingAuto = false;
            Refresh();
        }

        choose.Click += async (_, _) => { var f = await PickDir(); if (f != null) SetFolder(f); };
        synced.SelectionChanged += (_, _) => { if (synced.SelectedItem is string x) SetFolder(x); };
        basis.SelectionChanged += (_, _) => { rules.Visibility = basis.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed; Refresh(); };
        rules.TextChanged += (_, _) => Refresh();
        // asked once per sort when the folder already has sub-folders: one dialog, 3 choices, "remember" box
        async Task<bool> AskSubFolders()
        {
            if (folder == null) return false;
            var saved = FolderOrganizer.SavedChoice(folder);
            if (saved != null) { opts = saved; return true; }
            if (FolderOrganizer.ExistingSubFolders(folder).Count == 0) { opts = new OrgOptions(); return true; }
            if (toolAsk) return false;
            var q1 = new RadioButtons { Header = "Sort the files inside the existing sub-folders too?" }; q1.Items.Add("No, only the files directly in the folder"); q1.Items.Add("Yes, include the sub-folders (Move It's own folders and system or app folders are never touched)"); q1.SelectedIndex = 0;
            var q2 = new RadioButtons { Header = "What should happen to the existing folders?" }; q2.Items.Add("Keep them where they are"); q2.Items.Add("Move their files into the new sorted folders and delete the folders that become empty"); q2.Items.Add("Ask me before deleting any folder"); q2.SelectedIndex = 0;
            var rem = new CheckBox { Content = "Remember my choice for this folder" };
            var body = new StackPanel { Spacing = 14 }; body.Children.Add(q1); body.Children.Add(q2); body.Children.Add(rem);
            body.Children.Add(new TextBlock { Text = "Only folders that are completely empty after the move can be deleted. You see them in the preview first.", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] });
            toolAsk = true;
            try
            {
                var r = await new MiDialog { Title = "This folder already has sub-folders", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = body, MaxHeight = 460 }, PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                if (r != ContentDialogResult.Primary) return false;
                bool sub = q1.SelectedIndex == 1;
                opts = new OrgOptions(sub, !sub ? "keep" : q2.SelectedIndex == 1 ? "merge" : q2.SelectedIndex == 2 ? "ask" : "keep");
                if (rem.IsChecked == true) FolderOrganizer.SaveChoice(folder, opts);
                return true;
            }
            finally { toolAsk = false; }
        }

        preview.Click += async (_, _) =>
        {
            if (!Ready()) return;
            try
            {
                if (!await AskSubFolders()) return;
                var p = FolderOrganizer.PlanFull(folder!, Mode(), rules.Text, opts, out var err);
                if (err != null) { status.Text = err; Refresh(); return; }
                plan = p; apply.IsEnabled = p.Moves.Count > 0;
                var groups = p.Moves.GroupBy(m => Path.GetFileName(Path.GetDirectoryName(m.To)!)).Select(g => $"{g.Key}: {g.Count()} file(s)");
                var sb = new System.Text.StringBuilder();
                if (p.Moves.Count == 0) sb.Append(opts.IncludeSub ? "Nothing to sort here (hidden files and Move It's own folders are skipped)." : "Nothing to sort here (only files directly inside the folder are sorted; hidden files are skipped).");
                else
                {
                    sb.Append($"{p.Moves.Count} file(s) will move:\n" + string.Join("\n", groups));
                    if (p.NewDirs.Count > 0) sb.Append("\n\nThese folders will be created:\n" + string.Join("\n", p.NewDirs.Select(d => Path.GetFileName(d))));
                    if (p.EmptyDirs.Count > 0) sb.Append((opts.Existing == "ask" ? "\n\nThese empty folders could be deleted (I will ask you first):\n" : "\n\nThese empty folders will be deleted:\n") + string.Join("\n", p.EmptyDirs.Select(d => Path.GetRelativePath(folder!, d))));
                }
                previewText.Text = sb.ToString(); status.Text = "";
            }
            catch (Exception ex) { status.Text = Plain.Why(ex); }
        };
        apply.Click += async (_, _) =>
        {
            if (plan == null || plan.Moves.Count == 0 || folder == null) return;
            bool del = opts.Existing == "merge";
            if (opts.Existing == "ask" && plan.EmptyDirs.Count > 0)
                del = await AskOnToolPage("Delete these empty folders?", string.Join("\n", plan.EmptyDirs.Take(15).Select(d => Path.GetRelativePath(folder, d))) + (plan.EmptyDirs.Count > 15 ? "\n..." : "") + "\n\nThey hold no files after the move. Undo brings the files back and makes the folders again.", "Delete them", "Keep them");
            var (n, errs, gone) = FolderOrganizer.Apply(folder, plan, del);
            if (n > 0) Toasts.Notify("Folder sorted", $"Moved {n} file(s) in {Path.GetFileName(folder.TrimEnd((char)92))}.");
            status.Text = $"Moved {n} file(s)." + (gone > 0 ? $" Deleted {gone} empty folder(s)." : "") + (errs.Count > 0 ? $" {errs.Count} could not be moved: " + string.Join("; ", errs.Take(3)) : "") + " You can undo this below, also after restarting Move It.";
            Refresh();
        };
        undo.Click += (_, _) =>
        {
            if (folder == null) return;
            var (back, errs) = FolderOrganizer.Undo(folder);
            status.Text = $"Put {back} file(s) back." + (errs.Count > 0 ? " " + string.Join("; ", errs.Take(3)) : "");
            Refresh();
        };
        unsort.Click += async (_, _) =>
        {
            if (folder == null || !Directory.Exists(folder)) return;
            if (!await AskOnToolPage("Unsort everything?", "Background sorting for this folder is turned off first. Then every file inside the folders Move It made goes back into the main folder, and those folders are removed when empty. Your own folders are not touched.", "Unsort", "Cancel")) return;
            settingAuto = true; auto.IsOn = false; settingAuto = false; FolderAuto.TurnOff(folder);   // off first, so it does not sort again at once
            var (back, errs) = FolderOrganizer.UnsortAll(folder);
            status.Text = $"Background sorting is off. Put {back} file(s) back in the main folder." + (errs.Count > 0 ? " " + string.Join("; ", errs.Take(3)) : "");
            Refresh();
        };

        auto.Toggled += async (_, _) =>
        {
            if (settingAuto) return;
            if (!Ready()) { settingAuto = true; auto.IsOn = false; settingAuto = false; return; }
            try
            {
                var blue = FolderIcons.Presets[0]; var green = FolderIcons.Presets[1];
                if (auto.IsOn)
                {
                    if (!await AskSubFolders()) { settingAuto = true; auto.IsOn = false; settingAuto = false; return; }
                    FolderOrganizer.PlanFull(folder!, Mode(), rules.Text, opts, out var err);
                    if (err != null) { status.Text = err; settingAuto = true; auto.IsOn = false; settingAuto = false; return; }
                    FolderAuto.Set(folder!, Mode(), rules.Text, true, opts);
                    if (FolderIcons.Current(folder!) is null or "blue") FolderIcons.Apply(folder!, FolderIcons.PresetIco(green), green.Id);   // the icon changes while sorting runs
                    status.Text = "New files in this folder are now sorted in the background while Move It runs (turn on the tray in Settings to keep it running with the window closed). If Move It is closed completely, sorting pauses and runs once when Move It starts again. The folder icon turned green." + (opts.Existing == "ask" ? " In the background nothing is deleted, because I cannot ask you then." : "");
                }
                else
                {
                    FolderAuto.Set(folder!, Mode(), rules.Text, false);
                    if (FolderIcons.Current(folder!) == "green") FolderIcons.Apply(folder!, FolderIcons.PresetIco(blue), blue.Id);
                    status.Text = "Background sorting is off for this folder.";
                }
            }
            catch (Exception ex) { status.Text = Plain.Why(ex); }
        };

        foreach (var pr in FolderIcons.Presets.Where(p => p.Id != "sync"))   // the purple Sync icon is reserved for Folder Sync (set automatically on synced folders)
        {
            var preset = pr;
            var img = new Image { Width = 44, Height = 44, Source = await PngImage(FolderIcons.PresetPng(preset), 44) };
            var b = new Button { Content = new StackPanel { Spacing = 4, Children = { img, new TextBlock { Text = preset.Name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } } }, Padding = new Thickness(8) };
            b.Click += (_, _) =>
            {
                if (!Ready()) return;
                try { FolderIcons.Apply(folder!, FolderIcons.PresetIco(preset), preset.Id); status.Text = $"The folder now has the {preset.Name} icon. Windows may take a moment to show it."; }
                catch (Exception ex) { status.Text = "Could not change the icon: " + Plain.Why(ex); }
            };
            tiles.Children.Add(b);
        }
        var plus = new Button { Content = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "+", FontSize = 30, Width = 44, Height = 44, TextAlignment = TextAlignment.Center }, new TextBlock { Text = "Your own", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } } }, Padding = new Thickness(8) };
        plus.Click += async (_, _) =>
        {
            if (!Ready()) return;
            try
            {
                var fp = Init(new FileOpenPicker());
                foreach (var x in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico" }) fp.FileTypeFilter.Add(x);
                var file = await fp.PickSingleFileAsync(); if (file == null) return;
                FolderIcons.Apply(folder!, await FolderIcons.CustomIco(file.Path), "custom");
                status.Text = "Your picture is now the folder icon.";
            }
            catch (Exception ex) { status.Text = "Could not use this picture: " + Plain.Why(ex); }
        };
        tiles.Children.Add(plus);
        reset.Click += (_, _) =>
        {
            if (!Ready()) return;
            try { FolderIcons.Reset(folder!); status.Text = "The normal folder icon is back."; } catch (Exception ex) { status.Text = Plain.Why(ex); }
        };

        // Two cards that fill the window: LEFT = 1 pick the folder and sort its files, RIGHT = 2 the folder icon and the folders Move It keeps sorted.
        // Only the preview text and the kept-folders list scroll; the buttons stay where they are.
        where.TextWrapping = TextWrapping.NoWrap; where.TextTrimming = TextTrimming.CharacterEllipsis; where.VerticalAlignment = VerticalAlignment.Center;
        choose.Content = "Choose a folder"; choose.HorizontalAlignment = HorizontalAlignment.Right;
        preview.Content = "Preview"; apply.Content = "Sort now"; undo.Content = "Undo sorting"; unsort.Content = "Unsort all";
        ToolTipService.SetToolTip(undo, "Undo sorting of this folder"); ToolTipService.SetToolTip(unsort, "Unsort everything: put all files back in the main folder");
        Grid Pair(FrameworkElement x, FrameworkElement y)
        {
            var g = new Grid { ColumnSpacing = 8 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(y, 1); g.Children.Add(x); g.Children.Add(y); return g;
        }
        var pickRow = new Grid { ColumnSpacing = 10 };
        pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); pickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pickRow.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(where, 1); pickRow.Children.Add(where); Grid.SetColumn(choose, 2); pickRow.Children.Add(choose);

        var leftTop = new StackPanel { Spacing = 10 };
        leftTop.Children.Add(ToolHead("1  Sort the files"));
        leftTop.Children.Add(pickRow); leftTop.Children.Add(synced); leftTop.Children.Add(basis); leftTop.Children.Add(rules);
        leftTop.Children.Add(Pair(preview, apply)); leftTop.Children.Add(Pair(undo, unsort)); leftTop.Children.Add(auto);
        var leftGrid = new Grid { RowSpacing = 8 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var prevScroll = new ScrollViewer { Content = previewText, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
        Grid.SetRow(prevScroll, 1); leftGrid.Children.Add(leftTop); leftGrid.Children.Add(prevScroll);
        var leftCard = SoftCard(leftGrid);   // the card is as tall as the window, so the preview text scrolls inside it

        var iconBox = new StackPanel { Spacing = 10 };
        iconBox.Children.Add(ToolHead("2  Folder icon"));
        iconBox.Children.Add(new TextBlock { Text = "Pick a colour or your own picture for the chosen folder.", Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
        iconBox.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, Content = tiles });
        iconBox.Children.Add(reset); iconBox.Children.Add(status);
        var rightGrid = new Grid { RowSpacing = 14 };
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var keptScroll = new ScrollViewer { Content = BuildKeptFoldersCard(null), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };   // the same list is on the Folder Sync dashboard
        Grid.SetRow(keptScroll, 1); rightGrid.Children.Add(SoftCard(iconBox)); rightGrid.Children.Add(keptScroll);
        var panel = TwoColPage(leftCard, rightGrid, 1, 1);

        if (organizeStart != null) { var first = organizeStart; organizeStart = null; if (Directory.Exists(first)) SetFolder(first); }   // from "Organize this folder" in File Explorer: only chooses the folder; nothing moves until Preview and "Sort now"
        dialogOpen = true;
        try { await ShowToolPage("Organize a folder and its icon", panel); }
        finally { dialogOpen = false; }
    });
}
