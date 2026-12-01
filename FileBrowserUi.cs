using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace MoveIt;

// Phase 2: ONE in-app browser for individual files and folders.
// Navigate real folders (This PC, drives, Desktop, Documents, ...), search by name, filter by type,
// tick files and whole folders, Select all / Deselect all, live count and total size.
// Passwords, keys and login data (Sensitive) are never listed. Nothing here changes or deletes any file.
public sealed partial class MainWindow
{
    // public on purpose: the XAML {Binding} inside the DataTemplate cannot read a private type at runtime.
    public sealed class BrowseRow : INotifyPropertyChanged
    {
        public string Full { get; init; } = "";
        public bool Folder { get; init; }
        public bool Drive { get; init; }
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        public long Size { get; init; }
        public string Cat { get; init; } = "";
        public string Glyph => Drive ? "\uEDA2" : Folder ? "\uE8B7" : "\uE8A5";
        public Visibility CheckVis { get; init; } = Visibility.Visible;
        public Visibility OpenVis => Folder ? Visibility.Visible : Visibility.Collapsed;

        bool on;
        public Action<BrowseRow, bool>? Changed;
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool? IsChecked
        {
            get => on;
            set { bool v = value == true; if (v == on) return; on = v; Raise(); Changed?.Invoke(this, v); }
        }
        // Change the box without telling the selection store (used when the store itself changed it).
        public void SetQuiet(bool v) { if (v == on) return; on = v; Raise(); }
        void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
    }

    const string BrowseRowXaml =
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
        "<Grid ColumnSpacing='10' MinHeight='46' Padding='0,2'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='36'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<CheckBox IsChecked='{Binding IsChecked, Mode=TwoWay}' Visibility='{Binding CheckVis}' MinWidth='0' Width='32' VerticalAlignment='Center' AutomationProperties.Name='Select this item'/>" +
        "<FontIcon Grid.Column='1' Glyph='{Binding Glyph}' FontSize='18' VerticalAlignment='Center'/>" +
        "<StackPanel Grid.Column='2' VerticalAlignment='Center'>" +
        "<TextBlock Text='{Binding Name}' TextTrimming='CharacterEllipsis'/>" +
        "<TextBlock Text='{Binding Detail}' FontSize='12' Opacity='0.65' TextTrimming='CharacterEllipsis'/>" +
        "</StackPanel>" +
        "<FontIcon Grid.Column='3' Glyph='&#xE76C;' FontSize='12' Opacity='0.6' Visibility='{Binding OpenVis}' VerticalAlignment='Center'/>" +
        "</Grid></DataTemplate>";

    static readonly string[] BrowseCats = { "All types", "Photos", "Videos", "Audio", "Documents", "Archives", "Other" };

    static string BrowseCategory(string name)
    {
        var e = Path.GetExtension(name).ToLowerInvariant();
        return e switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".heif" or ".tif" or ".tiff" or ".raw" or ".dng" or ".svg" => "Photos",
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm" or ".m4v" or ".3gp" or ".flv" => "Videos",
            ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".wma" or ".opus" => "Audio",
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".rtf" or ".odt" or ".ods" or ".odp" or ".csv" or ".md" or ".epub" => "Documents",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => "Archives",
            _ => "Other"
        };
    }

    static long BrowseDirSize(string root, CancellationToken ct)
    {
        long n = 0;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opt))
            {
                if (ct.IsCancellationRequested) return -1;
                if (Sensitive.IsBlockedFile(f.FullName)) continue;
                try { n += f.Length; } catch { }
            }
        }
        catch { }
        return n;
    }

    const int BrowseLimit = 5000;

    static List<BrowseRow> BrowseEnumerate(string? dir, bool single, out bool truncated)
    {
        truncated = false;
        var rows = new List<BrowseRow>();
        if (dir == null)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local disk" : d.VolumeLabel;
                    rows.Add(new BrowseRow { Full = d.RootDirectory.FullName, Folder = true, Drive = true, Name = $"{label} ({d.Name.TrimEnd('\\')})", Detail = $"{AppInfo.Fmt(d.AvailableFreeSpace)} free of {AppInfo.Fmt(d.TotalSize)}", CheckVis = Visibility.Collapsed });
                }
                catch { }
            }
            return rows;
        }
        var dirs = new List<BrowseRow>(); var files = new List<BrowseRow>();
        try
        {
            int seen = 0;
            foreach (var fsi in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (++seen > BrowseLimit) { truncated = true; break; }
                try
                {
                    var at = fsi.Attributes;
                    if ((at & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (fsi is DirectoryInfo di)
                    {
                        if ((at & FileAttributes.ReparsePoint) != 0 || Sensitive.IsBlockedDir(di.FullName)) continue;
                        dirs.Add(new BrowseRow { Full = di.FullName, Folder = true, Name = di.Name, Detail = "Folder  •  " + di.LastWriteTime.ToString("d MMM yyyy"), CheckVis = single ? Visibility.Collapsed : Visibility.Visible });
                    }
                    else if (fsi is FileInfo fi)
                    {
                        if (Sensitive.IsBlockedFile(fi.FullName)) continue;
                        files.Add(new BrowseRow { Full = fi.FullName, Name = fi.Name, Size = fi.Length, Cat = BrowseCategory(fi.Name), Detail = AppInfo.Fmt(fi.Length) + "  •  " + fi.LastWriteTime.ToString("d MMM yyyy") });
                    }
                }
                catch { }
            }
        }
        catch { }
        dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        rows.AddRange(dirs); rows.AddRange(files);
        return rows;
    }

    // Returns the ticked files and folders (full paths), or null when cancelled.
    async Task<List<(string path, bool folder)>?> BrowseFiles(bool single)
    {
        if (dialogOpen) return null;
        var sel = new Dictionary<string, (bool folder, long size)>(StringComparer.OrdinalIgnoreCase);
        var folderSize = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var cts = new CancellationTokenSource();
        string? cur = null; int ticket = 0; bool truncated = false, loading = false;
        List<BrowseRow> all = new(), shown = new();

        var up = new Button { Content = new FontIcon { Glyph = "\uE74A", FontSize = 14 }, IsEnabled = false, MinWidth = 40 };
        ToolTipService.SetToolTip(up, "Up one folder"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(up, "Up one folder");
        var where = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var go = new ComboBox { PlaceholderText = "Go to", MinWidth = 140 };
        string[] goNames = { "This PC", "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music" };
        foreach (var g in goNames) go.Items.Add(g);
        var search = new TextBox { PlaceholderText = "Search in this folder", MinWidth = 220 };
        var cat = new ComboBox { MinWidth = 140 };
        foreach (var c in BrowseCats) cat.Items.Add(c);
        cat.SelectedIndex = 0;
        var all1 = new Button { Content = "Select all" }; var none1 = new Button { Content = "Deselect all" }; var clr = new Button { Content = "Clear selection" };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var empty = new TextBlock { Opacity = 0.7, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Height = 330, ItemTemplate = (DataTemplate)XamlReader.Load(BrowseRowXaml) };

        void Summary()
        {
            int files = sel.Count(k => !k.Value.folder), folders = sel.Count - files;
            long bytes = sel.Where(k => !k.Value.folder).Sum(k => k.Value.size);
            bool pending = false;
            foreach (var k in sel.Where(k => k.Value.folder)) { if (folderSize.TryGetValue(k.Key, out var n) && n >= 0) bytes += n; else pending = true; }
            string t = sel.Count == 0 ? "Nothing selected yet" :
                $"{files} file{(files == 1 ? "" : "s")}" + (folders > 0 ? $", {folders} folder{(folders == 1 ? "" : "s")}" : "") + $"  •  {AppInfo.Fmt(bytes)}" + (pending ? " (calculating folder sizes…)" : "");
            summary.Text = t;
        }

        async void SizeFolder(string p)
        {
            if (folderSize.ContainsKey(p)) return;
            folderSize[p] = -1;
            long n = await Task.Run(() => BrowseDirSize(p, cts.Token));
            if (cts.IsCancellationRequested) return;
            folderSize[p] = n; Summary();
        }

        void Toggled(BrowseRow r, bool v)
        {
            if (loading) return;
            if (v)
            {
                if (single)
                {
                    sel.Clear();
                    foreach (var o in all) if (!ReferenceEquals(o, r)) o.SetQuiet(false);
                }
                sel[r.Full] = (r.Folder, r.Size);
                if (r.Folder) SizeFolder(r.Full);
            }
            else sel.Remove(r.Full);
            Summary();
        }

        void Apply()
        {
            string q = search.Text.Trim(); string c = cat.SelectedItem as string ?? "All types";
            shown = all.Where(r => (q.Length == 0 || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) && (c == "All types" || r.Folder || r.Cat == c)).ToList();
            list.ItemsSource = shown;
            empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = all.Count == 0 ? (cur == null ? "No drives found." : "This folder is empty.") : "Nothing matches your search or filter.";
            if (truncated) empty.Text = ""; // the list itself is not empty here
            all1.IsEnabled = none1.IsEnabled = shown.Any(r => r.CheckVis == Visibility.Visible);
        }

        async Task Load(string? dir)
        {
            cur = dir; int my = ++ticket;
            where.Text = dir ?? "This PC"; up.IsEnabled = dir != null;
            search.Text = "";
            var rows = await Task.Run(() => { var r = BrowseEnumerate(dir, single, out var tr); return (r, tr); });
            if (my != ticket) return;
            loading = true;
            all = rows.r; truncated = rows.tr;
            foreach (var r in all) { r.Changed = Toggled; r.SetQuiet(sel.ContainsKey(r.Full)); }
            loading = false;
            Apply();
            if (truncated) where.Text += $"   (first {BrowseLimit} entries shown, use search)";
        }

        string Known(string name) => name switch
        {
            "Desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "Documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "Videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "Music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "Downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            _ => ""
        };

        bool goLock = false;
        go.SelectionChanged += async (_, _) =>
        {
            if (goLock || go.SelectedItem is not string s) return;
            string p = Known(s);
            goLock = true; go.SelectedIndex = -1; goLock = false;
            if (s == "This PC") await Load(null);
            else if (p.Length > 0 && Directory.Exists(p)) await Load(p);
        };
        up.Click += async (_, _) =>
        {
            if (cur == null) return;
            var parent = Directory.GetParent(cur.TrimEnd('\\', '/'));
            await Load(parent?.FullName);
        };
        list.ItemClick += async (_, e) =>
        {
            if (e.ClickedItem is not BrowseRow r) return;
            if (r.Folder) await Load(r.Full);
            else r.IsChecked = !(r.IsChecked == true);
        };
        search.TextChanged += (_, _) => Apply();
        cat.SelectionChanged += (_, _) => Apply();
        all1.Click += (_, _) =>
        {
            if (single) return;
            loading = true;
            foreach (var r in shown.Where(r => r.CheckVis == Visibility.Visible)) { sel[r.Full] = (r.Folder, r.Size); r.SetQuiet(true); if (r.Folder) SizeFolder(r.Full); }
            loading = false; Summary();
        };
        none1.Click += (_, _) =>
        {
            loading = true;
            foreach (var r in shown) { sel.Remove(r.Full); r.SetQuiet(false); }
            loading = false; Summary();
        };
        clr.Click += (_, _) =>
        {
            loading = true; sel.Clear(); foreach (var r in all) r.SetQuiet(false); loading = false; Summary();
        };
        if (single) all1.Visibility = Visibility.Collapsed;

        var nav = new Grid { ColumnSpacing = 8 };
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.Children.Add(up); Grid.SetColumn(where, 1); nav.Children.Add(where); Grid.SetColumn(go, 2); nav.Children.Add(go);
        var filt = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; filt.Children.Add(search); filt.Children.Add(cat);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; acts.Children.Add(all1); acts.Children.Add(none1); acts.Children.Add(clr);
        var panel = new StackPanel { Spacing = 10, MinWidth = 560 };
        panel.Children.Add(nav); panel.Children.Add(filt); panel.Children.Add(acts); panel.Children.Add(summary); panel.Children.Add(list); panel.Children.Add(empty);

        var dlg = new ContentDialog
        {
            Title = single ? "Choose a file" : "Choose files and folders",
            Content = panel, PrimaryButtonText = "Add to send list", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 820.0;
        dlg.Opened += async (_, _) => { Summary(); await Load(Known("Desktop") is { Length: > 0 } d && Directory.Exists(d) ? d : null); };
        dialogOpen = true;
        try { if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null; }
        finally { dialogOpen = false; cts.Cancel(); }
        return sel.Select(k => (k.Key, k.Value.folder)).ToList();
    }

    async void Browse_Click(object s, RoutedEventArgs e)
    {
        bool single = ModeRadio.SelectedIndex == 0;
        var picked = await BrowseFiles(single);
        if (picked == null) return;
        if (single) items.Clear();
        foreach (var (p, folder) in picked) AddItem(p, folder);
    }
}
