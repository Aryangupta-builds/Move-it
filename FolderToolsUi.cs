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
        string? folder = null; List<OrgMove>? plan = null;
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
        var undo = new Button { Content = "Undo the last sorting", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = FolderOrganizer.HasUndo }; ToolStyle(undo);
        var previewText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };

        var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var reset = new Button { Content = "Use the normal folder icon", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(reset);

        var auto = new ToggleSwitch { Header = "Keep this folder sorted in the background", OnContent = "On: new files are sorted automatically", OffContent = "Off" };
        bool settingAuto = false;

        string Mode() => basis.SelectedIndex switch { 1 => "size", 2 => "date", 3 => "custom", _ => "type" };
        void Refresh() { plan = null; apply.IsEnabled = false; previewText.Text = ""; if (auto.IsOn && folder != null) FolderAuto.Set(folder, Mode(), rules.Text, true); }
        bool Ready() { if (folder != null && Directory.Exists(folder)) return true; status.Text = "Choose a folder first."; return false; }
        void SetFolder(string f)
        {
            if (FolderNotAllowed(f)) { status.Text = "This folder is not allowed (a drive, your whole profile, or system/app folders)."; return; }
            folder = f; where.Text = f;
            status.Text = "";
            try   // every chosen folder gets the default MOVE IT icon at once; it can be changed on the right
            {
                if (FolderIcons.Current(f) == null) { var d0 = FolderIcons.Presets[0]; FolderIcons.Apply(f, FolderIcons.PresetIco(d0), d0.Id); status.Text = "This folder now has the default MOVE IT icon. You can pick another one on the right."; }
                else status.Text = "This folder has a MoveIt icon (" + FolderIcons.Current(f) + ").";
            }
            catch (Exception ex) { status.Text = "Could not set the default icon: " + ex.Message; }
            settingAuto = true; auto.IsOn = FolderAuto.IsOn(f); settingAuto = false;
            Refresh();
        }

        choose.Click += async (_, _) => { var f = await PickDir(); if (f != null) SetFolder(f); };
        synced.SelectionChanged += (_, _) => { if (synced.SelectedItem is string x) SetFolder(x); };
        basis.SelectionChanged += (_, _) => { rules.Visibility = basis.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed; Refresh(); };
        rules.TextChanged += (_, _) => Refresh();
        preview.Click += (_, _) =>
        {
            if (!Ready()) return;
            try
            {
                var p = FolderOrganizer.Plan(folder!, Mode(), rules.Text, out var err);
                if (err != null) { status.Text = err; Refresh(); return; }
                plan = p; apply.IsEnabled = p.Count > 0;
                var groups = p.GroupBy(m => Path.GetFileName(Path.GetDirectoryName(m.To)!)).Select(g => $"{g.Key}: {g.Count()} file(s)");
                previewText.Text = p.Count == 0 ? "Nothing to sort here (only files directly inside the folder are sorted; hidden files are skipped)." : $"{p.Count} file(s) will move into these folders:\n" + string.Join("\n", groups);
                status.Text = "";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        apply.Click += (_, _) =>
        {
            if (plan == null || plan.Count == 0) return;
            var (n, errs) = FolderOrganizer.Apply(plan);
            status.Text = $"Moved {n} file(s)." + (errs.Count > 0 ? $" {errs.Count} could not be moved: " + string.Join("; ", errs.Take(3)) : "") + " You can undo this below.";
            Refresh(); undo.IsEnabled = FolderOrganizer.HasUndo;
        };
        undo.Click += (_, _) =>
        {
            var (back, errs) = FolderOrganizer.Undo();
            status.Text = $"Put {back} file(s) back." + (errs.Count > 0 ? " " + string.Join("; ", errs.Take(3)) : "");
            undo.IsEnabled = FolderOrganizer.HasUndo; Refresh();
        };

        auto.Toggled += (_, _) =>
        {
            if (settingAuto) return;
            if (!Ready()) { settingAuto = true; auto.IsOn = false; settingAuto = false; return; }
            try
            {
                var blue = FolderIcons.Presets[0]; var green = FolderIcons.Presets[1];
                if (auto.IsOn)
                {
                    FolderOrganizer.Plan(folder!, Mode(), rules.Text, out var err);
                    if (err != null) { status.Text = err; settingAuto = true; auto.IsOn = false; settingAuto = false; return; }
                    FolderAuto.Set(folder!, Mode(), rules.Text, true);
                    if (FolderIcons.Current(folder!) is null or "blue") FolderIcons.Apply(folder!, FolderIcons.PresetIco(green), green.Id);   // the icon changes while sorting runs
                    status.Text = "New files in this folder are now sorted in the background while MOVE IT runs (turn on the tray in Settings to keep it running with the window closed). The folder icon turned green.";
                }
                else
                {
                    FolderAuto.Set(folder!, Mode(), rules.Text, false);
                    if (FolderIcons.Current(folder!) == "green") FolderIcons.Apply(folder!, FolderIcons.PresetIco(blue), blue.Id);
                    status.Text = "Background sorting is off for this folder.";
                }
            }
            catch (Exception ex) { status.Text = ex.Message; }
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
                catch (Exception ex) { status.Text = "Could not change the icon: " + ex.Message; }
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
            catch (Exception ex) { status.Text = "Could not use this picture: " + ex.Message; }
        };
        tiles.Children.Add(plus);
        reset.Click += (_, _) =>
        {
            if (!Ready()) return;
            try { FolderIcons.Reset(folder!); status.Text = "The normal folder icon is back."; } catch (Exception ex) { status.Text = ex.Message; }
        };

        // LEFT = 1 pick the folder and sort its files. RIGHT = 2 the folder icon. The page uses the full width, no box.
        var left = new StackPanel { Spacing = 10 };
        left.Children.Add(ToolHead("1  Sort the files"));
        left.Children.Add(where); left.Children.Add(choose); left.Children.Add(synced);
        left.Children.Add(basis); left.Children.Add(rules); left.Children.Add(preview);
        left.Children.Add(new ScrollViewer { MaxHeight = 150, Content = previewText });
        left.Children.Add(apply); left.Children.Add(undo); left.Children.Add(auto);
        var right = new StackPanel { Spacing = 10 };
        right.Children.Add(ToolHead("2  Folder icon"));
        right.Children.Add(new TextBlock { Text = "Pick a colour or your own picture for the chosen folder.", Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
        right.Children.Add(new ScrollViewer { HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, Content = tiles });
        right.Children.Add(reset); right.Children.Add(status);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(ToolCols(left, right));

        dialogOpen = true;
        try { await ShowToolPage("Organize a folder and its icon", panel); }
        finally { dialogOpen = false; }
    });
}
