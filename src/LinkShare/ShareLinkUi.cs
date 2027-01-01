using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace MoveIt;

// SEND > "Share with a link" (third card on "Send to which device?"). The page is built in code, like LinkChoiceUi.cs.
// Pick page (cards, like the rest of the app): header card -> files card (drop zone when empty, preview list with thumbnails when not,
// total count + size, remove per item, drag and drop anywhere on the page) -> options card (link lifetime as a segmented choice, optional
// password with show/hide) -> "Create link" (disabled until a file is chosen).
// "Create link" opens a full-page choice (like Wireless / Cable in LinkChoiceUi.cs): Share locally (same Wi-Fi/LAN only, plain http, no tunnel: LanRelay.cs) or
// Share globally (anywhere: tunnel + short link). The choice decides the link, the QR and the card.
// Then "Opening a secure link..." (global only; one centred column, waiting text) and the live screen: QR + link + Copy / Share by email, stops-in countdown,
// password on/off, list of downloads with progress, red "Stop sharing".
// This laptop is the server (LinkShare.cs), QuickTunnel.cs gives the public https address.
// The link dies on Stop, on expiry, on Back (after asking) and when the app closes.
// Read through for errors, NOT yet compiled (WinUI builds only on Windows) and NOT yet tested over a real tunnel: do the two-device tunnel QA before release.
public sealed partial class MainWindow
{
    Grid SharePage = null!; StackPanel shareBody = null!;
    StackPanel? lsDoneBox; TextBlock? lsDoneText;
    LinkShare? lshare; QuickTunnel? ltunnel; DispatcherTimer? lsTimer, lsWait;
    int lsWaitSecs; TextBlock? lsWaitText;   // "Opening a secure link" screen: seconds waited + its status line
    readonly List<string> lsPicked = new();
    readonly Dictionary<string, BitmapImage> lsThumbs = new(StringComparer.OrdinalIgnoreCase);                  // small previews, kept so the page does not flicker when it is redrawn
    readonly Dictionary<string, (long Size, int Count)> lsInfo = new(StringComparer.OrdinalIgnoreCase);          // size + file count of each chosen path (folders are counted in the background)
    readonly Dictionary<string, TextBlock> lsRowSub = new(StringComparer.OrdinalIgnoreCase);                     // the small grey line of each row, updated when a folder has been counted
    string lsUrl = "", lsDirect = "", lsNote = "", lsPw = ""; int lsHours = 24; bool lsStopWhenDone; int lsKeepMin;   // lsKeepMin: minutes the link keeps working after the last download (0 = turn off right away)   // lsUrl = the Move It link people get (QR, copy, email); lsDirect = the plain tunnel address
    int lsTab;   // the open tab on the live screen (Downloads, Files, Statistics, Password)
    BitmapImage? lsQr; StackPanel? lsDlList; TextBlock? lsSummaryText, lsStopsText, lsPwText, lsEmpty;
    sealed class ShareRow { public StackPanel Row = null!; public ProgressBar Bar = null!; public TextBlock Sub = null!; public bool Final; }
    readonly Dictionary<string, ShareRow> lsRows = new();   // one row per file + visitor, updated in place (no rebuild, no flicker)
    static string ShareNoticeFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "share-notice.txt");

    bool lsLocal, lsChoosing, lsStarting;   // lsLocal: the running link is a local (LAN) link; lsChoosing: the "locally or globally" page is open; lsStarting: a start is in progress (no second start)
    static string ShareNoticeLocalFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "share-notice-local.txt");

    string lsClosedWhy = "";   // why the server was closed (shown on the "Server has been closed" screen)

    void BuildSharePage()
    {
        // "Stop sharing" in the notification: works with the window hidden in the tray
        Toasts.StopShareRequested += () => DispatcherQueue.TryEnqueue(() => ShareClose("Sharing stopped from the notification. The link no longer works."));
        shareBody = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 720, Width = 640, Spacing = 16, Margin = new Thickness(12, 8, 12, 28) };
        // AllowDrop + a transparent background: files can be dropped anywhere on the page
        SharePage = new Grid { Visibility = Visibility.Collapsed, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        SharePage.DragOver += ShareDragOver; SharePage.Drop += ShareDrop;
        SharePage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalAlignment = HorizontalAlignment.Stretch, Content = shareBody, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(SharePage); Fx.Fade(SharePage);
    }

    void TxShareLink_Click(object s, RoutedEventArgs e)
    {
        lsRoute = null;
        ShowPage(SharePage);
        if (lshare != null && !lshare.Stopped) RenderShareLive(); else RenderSharePick();
    }

    // ---------- small helpers ----------
    static Border ShareCard(UIElement child) => new() { Style = Sty("GlassCard"), Padding = new Thickness(20), CornerRadius = new CornerRadius(24), Child = child };

    // a red "Stop"-style button (the accent button style would turn blue again on hover, so its colour resources are replaced on this button only)
    static Button RedButton(string text, Action a)
    {
        var b = new Button { Content = text, Style = Sty("MiPrimaryButton") };
        var red = (Brush)Application.Current.Resources["ErrBrush"];
        var dark = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 220, 38, 38));
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        b.Resources["AccentButtonBackground"] = red; b.Resources["AccentButtonBackgroundPointerOver"] = dark; b.Resources["AccentButtonBackgroundPressed"] = dark;
        b.Resources["AccentButtonForeground"] = white; b.Resources["AccentButtonForegroundPointerOver"] = white; b.Resources["AccentButtonForegroundPressed"] = white;
        b.Click += (_, _) => a();
        return b;
    }

    static string ShareKind(string ext) => ext switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".tif" or ".tiff" => "image",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm" or ".m4v" => "video",
        ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" or ".ogg" => "audio",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "zip",
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".rtf" or ".csv" => "doc",
        _ => "other"
    };

    // ---------- choosing files ----------
    void ShareAdd(string path)
    {
        if (string.IsNullOrEmpty(path) || lsPicked.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        lsPicked.Add(path); ShareMeasure(path);
    }

    // size + file count; a folder is counted in the background and the page text is refreshed when it is done
    async void ShareMeasure(string p)
    {
        try
        {
            if (File.Exists(p)) { lsInfo[p] = (new FileInfo(p).Length, 1); return; }
            if (!Directory.Exists(p)) { lsInfo[p] = (0, 0); return; }
            var r = await Task.Run(() => { var l = LinkShare.Collect(new[] { p }); return (l.Sum(i => i.Size), l.Count); });
            lsInfo[p] = r; ShareRefreshInfo();
        }
        catch { lsInfo[p] = (0, 0); }
    }

    string ShareSub(string path)
    {
        bool dir = Directory.Exists(path);
        if (!lsInfo.TryGetValue(path, out var i)) return dir ? "Folder, counting files…" : "";
        return dir ? $"Folder, {i.Count:N0} file(s), {Fmt(i.Size)}" : Fmt(i.Size);
    }

    // total line + the grey line of every folder row
    void ShareRefreshInfo()
    {
        if (current == SendPickPage) { SendFilesRefresh(); return; }   // the premium Send Files page draws its own summary (SendFilesUi.cs)
        if (lsSummaryText == null) return;
        long total = 0; int files = 0; bool pending = false;
        var shown = current == ExplorerPage ? exPaths : current == SendPickPage ? spPaths : lsPicked;
        foreach (var p in shown) { if (lsInfo.TryGetValue(p, out var i)) { total += i.Size; files += i.Count; } else pending = true; }
        lsSummaryText.Text = shown.Count == 0 ? "" : $"{files:N0} file(s), {Fmt(total)}" + (pending ? " …" : "");
        foreach (var kv in lsRowSub) kv.Value.Text = ShareSub(kv.Key);
    }

    async Task SharePick(bool folder)
    {
        try
        {
            if (folder) { var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*"); var f = await p.PickSingleFolderAsync(); if (f != null) ShareAdd(f.Path); }
            else { var p = Init(new FileOpenPicker()); p.FileTypeFilter.Add("*"); var fs = await p.PickMultipleFilesAsync(); if (fs != null) foreach (var f in fs) ShareAdd(f.Path); }
        }
        catch { }
    }

    void ShareDragOver(object s, DragEventArgs ev)
    {
        if (lshare != null || !ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        ev.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        ev.DragUIOverride.Caption = "Add to the files to share";
    }

    async void ShareDrop(object s, DragEventArgs ev)
    {
        if (lshare != null || !ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        var def = ev.GetDeferral();
        try
        {
            foreach (var si in await ev.DataView.GetStorageItemsAsync()) ShareAdd(si.Path);
            if (current == SharePage) RenderSharePick();
        }
        catch { }
        finally { def.Complete(); }
    }

    // ---------- one row of the preview list ----------
    UIElement ShareFileRow(string path, Action? remove = null)
    {
        bool dir = Directory.Exists(path);
        var kind = dir ? "folder" : ShareKind(Path.GetExtension(path).ToLowerInvariant());
        var (glyph, brush) = kind switch
        {
            "folder" => ("\uE8B7", "TileAmber"), "image" => ("\uEB9F", "TilePink"), "video" => ("\uE714", "TileViolet"),
            "audio" => ("\uE8D6", "TileTeal"), "zip" => ("\uE7B8", "TileGreen"), "doc" => ("\uE8A5", "TileBlue"), _ => ("\uE8A5", "TileBlue")
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // type icon tile first; for photos and videos the real thumbnail covers it as soon as Windows has it
        var tile = new Grid { Width = 48, Height = 48 };
        tile.Children.Add(ATile(glyph, brush, 48));
        if (kind is "image" or "video")
        {
            var img = new Image { Width = 48, Height = 48, Stretch = Stretch.UniformToFill };
            tile.Children.Add(new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(16), Child = img });
            if (lsThumbs.TryGetValue(path, out var cached)) img.Source = cached; else LoadShareThumb(path, img);
        }
        row.Children.Add(tile);

        var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var name = Path.GetFileName(path.TrimEnd('\\', '/')); if (name.Length == 0) name = path;
        tx.Children.Add(new TextBlock { Text = name, Style = Sty("MiBody"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = ShareSub(path), Style = Sty("MiCaption"), Opacity = 0.7, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        lsRowSub[path] = sub; tx.Children.Add(sub);
        Grid.SetColumn(tx, 1); row.Children.Add(tx);

        var rm = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(10), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(rm, "Remove from the list"); AName(rm, "Remove " + name);
        rm.Click += (_, _) => { if (remove != null) { remove(); return; } lsPicked.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)); lsInfo.Remove(path); RenderSharePick(); };
        Grid.SetColumn(rm, 2); row.Children.Add(rm);
        return row;
    }

    async void LoadShareThumb(string path, Image img)
    {
        try
        {
            var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 96);
            if (th == null || th.Type != Windows.Storage.FileProperties.ThumbnailType.Image) return;   // only real previews; plain icons keep the coloured tile
            var bi = new BitmapImage(); await bi.SetSourceAsync(th);
            lsThumbs[path] = bi; img.Source = bi;
        }
        catch { }
    }

    // ---------- step 1: choose, expiry, password ----------
    void RenderSharePick()
    {
        lsChoosing = false;
        lsTimer?.Stop(); lsWait?.Stop(); lsWaitText = null; lsDlList = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear(); lsRowSub.Clear();
        shareBody.Children.Clear(); ShareWide(true);   // 16:9: files on the left, options on the right
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        // header card: the promise in one line
        var hdr = new Grid { ColumnSpacing = 16 };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ht = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        ht.Children.Add(ATb("Share with a link", "MiHeading", 1, true));
        ht.Children.Add(ATb("Files go straight from this laptop. Nothing is uploaded to a cloud.", "MiBody", 0.85, true));
        var hi = ATile("\uE71B", "TileBlue", 40); Grid.SetColumn(ht, 1); hdr.Children.Add(hi); hdr.Children.Add(ht);
        shareBody.Children.Add(ShareCard(hdr));
        if (!QuickTunnel.Available) { var w = ATb(QuickTunnel.UnavailableReason + " \"Share globally\" is not available. \"Share locally\" still works.", "MiCaption", 1, true); w.Foreground = Res("WarnBrush"); shareBody.Children.Add(w); }
        if (lsNote != "") shareBody.Children.Add(ATb(lsNote, "MiCaption", 1, true));

        // files card
        var fc = new StackPanel { Spacing = 12 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(ATb("Files to share", "MiSubhead", 1, false));
        lsSummaryText = new TextBlock { Style = Sty("MiCaption"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        Grid.SetColumn(lsSummaryText, 1); top.Children.Add(lsSummaryText);
        if (lsPicked.Count > 0)
        {
            var clear = new Button { Content = "Clear all", Style = Sty("MiButton"), MinHeight = 32, Padding = new Thickness(12, 2, 12, 2) };
            clear.Click += (_, _) => { lsPicked.Clear(); lsInfo.Clear(); RenderSharePick(); };
            Grid.SetColumn(clear, 2); top.Children.Add(clear);
        }
        fc.Children.Add(top);

        var addFiles = ABtn("Add files", async () => { await SharePick(false); RenderSharePick(); }, lsPicked.Count == 0);
        var addFolder = ABtn("Add a folder", async () => { await SharePick(true); RenderSharePick(); });
        if (lsPicked.Count == 0)
        {
            // empty state: a big drop zone
            var dz = new Grid { MinHeight = 190 };
            dz.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Stroke = accent, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 }, RadiusX = 20, RadiusY = 20, Opacity = 0.55 });
            var inner = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
            inner.Children.Add(new FontIcon { Glyph = "\uE898", FontSize = 40, Foreground = accent, HorizontalAlignment = HorizontalAlignment.Center });
            inner.Children.Add(Centered("Drag files or folders here, or press Ctrl+V to paste copied files", "MiSubhead"));
            var orText = Centered("or choose them with a button", "MiCaption"); orText.Opacity = 0.8; inner.Children.Add(orText);
            var br = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            br.Children.Add(addFiles); br.Children.Add(addFolder); inner.Children.Add(br);
            dz.Children.Add(inner);
            fc.Children.Add(dz);
        }
        else
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var p in lsPicked.Take(60).ToList()) list.Children.Add(ShareFileRow(p));
            if (lsPicked.Count > 60) list.Children.Add(ATb($"and {lsPicked.Count - 60:N0} more item(s)", "MiCaption", 0.8, true));
            fc.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var br = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            br.Children.Add(addFiles); br.Children.Add(addFolder); fc.Children.Add(br);
            fc.Children.Add(ATb("You can also drag more files or folders onto this page, or copy them in File Explorer and press Ctrl+V.", "MiCaption", 0.7, true));
        }
        var leftCol = new StackPanel { Spacing = 12 };
        leftCol.Children.Add(ShareCard(fc));

        // options card: how long, password
        var oc = new StackPanel { Spacing = 14 };
        oc.Children.Add(ATb("Link works for", "MiSubhead", 1, false));
        if (lsHours != 1 && lsHours != 24 && lsHours != 168) lsHours = 24;
        var seg = new Grid { ColumnSpacing = 8 };
        var segBtns = new List<(Button B, int H)>();
        int ci = 0;
        foreach (var (label, h) in new[] { ("1 hour", 1), ("24 hours", 24), ("7 days", 168) })
        {
            seg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44, Style = Sty(h == lsHours ? "MiPrimaryButton" : "MiButton") };
            AName(b, "Link works for " + label);
            int hours = h;
            b.Click += (_, _) => { lsHours = hours; foreach (var x in segBtns) x.B.Style = Sty(x.H == lsHours ? "MiPrimaryButton" : "MiButton"); };
            Grid.SetColumn(b, ci++); seg.Children.Add(b); segBtns.Add((b, h));
        }
        oc.Children.Add(seg);

        oc.Children.Add(ATb("Password (optional)", "MiSubhead", 1, false));
        var pwGrid = new Grid { ColumnSpacing = 8 };
        pwGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pwGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // ONE PasswordBox: the eye button only switches PasswordRevealMode (Hidden <-> Visible). The text is never copied, swapped or cleared, so it cannot get lost.
        var pw = new PasswordBox { PlaceholderText = "Leave empty for no password", Password = lsPw, PasswordRevealMode = PasswordRevealMode.Hidden, Height = 40, MinHeight = 40, VerticalAlignment = VerticalAlignment.Center };   // Hidden: our own eye button does the show/hide
        pw.PasswordChanged += (_, _) => { lsPw = pw.Password; };
        var eyeIcon = new FontIcon { Glyph = "\uE7B3", FontSize = 16 };
        var eye = new Button { Style = Sty("MiButton"), Content = eyeIcon, Width = 44, MinWidth = 44, Height = 40, MinHeight = 40, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(eye, "Show password"); AName(eye, "Show password");
        eye.Click += (_, _) =>
        {
            bool show = pw.PasswordRevealMode == PasswordRevealMode.Hidden;
            pw.PasswordRevealMode = show ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
            eyeIcon.Glyph = show ? "\uED1A" : "\uE7B3";   // eye / eye-off
            string tip = show ? "Hide password" : "Show password";
            ToolTipService.SetToolTip(eye, tip); AName(eye, tip);
            pw.Focus(FocusState.Programmatic);   // keep typing without clicking again
        };
        pwGrid.Children.Add(pw); Grid.SetColumn(eye, 1); pwGrid.Children.Add(eye);
        oc.Children.Add(pwGrid);
        oc.Children.Add(ATb("With a password, people must type it before they can download.", "MiCaption", 0.75, true));
        var swDone = new ToggleSwitch { Header = "Turn off the server when all files are downloaded", OnContent = "On", OffContent = "Off", IsOn = lsStopWhenDone, Margin = new Thickness(0, 12, 0, 0) };
        swDone.Toggled += (_, _) => { lsStopWhenDone = swDone.IsOn; };
        oc.Children.Add(swDone);
        oc.Children.Add(ATb("A file counts as downloaded once this computer has sent it completely. When every file has been sent, the link turns off (visitors then see \"This link has been expired\").", "MiCaption", 0.75, true));
        var keepHead = ATb("After the last download, keep the link working for", "MiSubhead", 1, false); keepHead.Margin = new Thickness(0, 6, 0, 0); oc.Children.Add(keepHead);
        var keepSeg = new Grid { ColumnSpacing = 8 }; var keepBtns = new List<(Button B, int M)>(); int ki = 0;
        foreach (var (label, mins) in new[] { ("Right away", 0), ("5 min", 5), ("15 min", 15), ("1 hour", 60) })
        {
            keepSeg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var kb = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 40, Style = Sty(mins == lsKeepMin ? "MiPrimaryButton" : "MiButton") };
            AName(kb, "Keep the link working: " + label); int mm = mins;
            kb.Click += (_, _) => { lsKeepMin = mm; foreach (var x in keepBtns) x.B.Style = Sty(x.M == lsKeepMin ? "MiPrimaryButton" : "MiButton"); };
            Grid.SetColumn(kb, ki++); keepSeg.Children.Add(kb); keepBtns.Add((kb, mins));
        }
        keepHead.Opacity = keepSeg.Opacity = lsStopWhenDone ? 1 : 0.45; keepSeg.IsHitTestVisible = lsStopWhenDone;   // only meaningful when the switch above is on
        swDone.Toggled += (_, _) => { keepHead.Opacity = keepSeg.Opacity = swDone.IsOn ? 1 : 0.45; keepSeg.IsHitTestVisible = swDone.IsOn; };
        oc.Children.Add(keepSeg);
        oc.Children.Add(ATb("Switch off: the link stays on until its time above is over. Windows shows a notification when the link ends. You can also stop it from the Move It tray icon.", "MiCaption", 0.75, true));
        if (lsRoute != ShareRoute.GlobalLink) { var nets = new StackPanel(); oc.Children.Add(nets); ShareFillNetworks(nets); }
        var rightCard = ShareCard(oc);

        var start = ABtn(lsRoute switch { ShareRoute.LocalLink => "Create local link", ShareRoute.GlobalLink => "Create global link", _ => "Create link" }, ShareStart, true); start.HorizontalAlignment = HorizontalAlignment.Stretch; start.IsEnabled = lsPicked.Count > 0;   // Share locally needs no tunnel; the choice page switches Share globally off when the tunnel program is missing
        leftCol.Children.Add(start);
        if (lsPicked.Count == 0) { var hint = Centered("Add at least one file or folder to continue.", "MiCaption"); hint.Opacity = 0.75; leftCol.Children.Add(hint); }
        var two = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        two.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        two.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftCol.VerticalAlignment = VerticalAlignment.Top; rightCard.VerticalAlignment = VerticalAlignment.Top;
        two.Children.Add(leftCol); two.Children.Add(rightCard);
        two.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 760;
            Grid.SetColumnSpan(leftCol, narrow ? 2 : 1); Grid.SetColumnSpan(rightCard, narrow ? 2 : 1);
            Grid.SetColumn(rightCard, narrow ? 0 : 1); Grid.SetRow(rightCard, narrow ? 1 : 0);
        };
        shareBody.Children.Add(two);
        ShareRefreshInfo();
        lsNote = "";
    }

    // ---------- start ----------
    // "Create link": first the full-page choice, then ShareBegin(local) does the work.
    async void ShareStart()
    {
        if (lsPicked.Count == 0) { await Msg("Nothing to share", "Choose at least one file or folder."); return; }
        if (lsPw.Length > 0 && lsPw.Length < 6) { await Msg("Password is too short", "Use at least 6 characters, or leave the password empty."); return; }
        if (lsRoute is ShareRoute route) ShareBegin(route == ShareRoute.LocalLink);   // already chosen in the File Explorer panel
        else RenderShareMode();
    }

    // Wi-Fi style logo for "locally" is LinkLogo(false, ...) (LinkChoiceUi.cs); this is the matching globe for "globally", drawn as a vector in the same style
    static UIElement ShareGlobeLogo(string color, int size)
    {
        string line = $"Stroke='{color}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' StrokeThickness='1.8'";
        string art = $"<Path {line} Data='M 3,12 A 9,9 0 1 1 21,12 A 9,9 0 1 1 3,12 Z'/>" +
                     $"<Path {line} Data='M 3.4,9 L 20.6,9'/><Path {line} Data='M 3.4,15 L 20.6,15'/>" +
                     $"<Path {line} Data='M 12,3 C 7.6,7.2 7.6,16.8 12,21 C 16.4,16.8 16.4,7.2 12,3 Z'/>";
        return (UIElement)Microsoft.UI.Xaml.Markup.XamlReader.Load($"<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='{size}' Height='{size}' HorizontalAlignment='Center'><Canvas Width='24' Height='24'>{art}</Canvas></Viewbox>");
    }

    // the choice: two big boxes side by side, like "Wireless / Cable" (LinkChoiceUi.cs RenderLinkPick)
    void RenderShareMode()
    {
        lsChoosing = true;
        lsTimer?.Stop(); lsWait?.Stop(); lsWaitText = null; lsDlList = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear(); lsRowSub.Clear(); lsSummaryText = null;
        shareBody.Children.Clear(); ShareWide(false);
        var h = new StackPanel { Spacing = 4 };
        h.Children.Add(Centered("How do you want to share?", "MiTitle")); h.Children.Add(Centered("Choose who can open the link", "MiBody"));
        shareBody.Children.Add(h);
        var g = new Grid { ColumnSpacing = 20 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Add(int col, UIElement icon, string title, string desc, string note, bool enabled, Action go)
        {
            var p = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8) };
            p.Children.Add(icon); p.Children.Add(Centered(title, "MiHeading")); p.Children.Add(Centered(desc, "MiCaption"));
            if (note != "") { var n = Centered(note, "MiCaption"); n.Opacity = 0.75; p.Children.Add(n); }
            var b = new Button { Style = Sty("CardButton"), Content = p, MinHeight = 260, VerticalAlignment = VerticalAlignment.Stretch, IsEnabled = enabled };
            b.Click += (_, _) => go(); AName(b, title); Grid.SetColumn(b, col); g.Children.Add(b);
        }
        Add(0, LinkLogo(false, "#0078D4", 76), "Share locally", "Only people on the same Wi-Fi or network as this laptop can open it. No internet needed, fast.",
            "Not encrypted (plain http). Use it at home or in the office.", true, () => ShareBegin(true));
        Add(1, ShareGlobeLogo("#3DDC84", 76), "Share globally", "Works from anywhere, over the internet, with a secure https link.",
            QuickTunnel.Available ? "" : QuickTunnel.UnavailableReason, QuickTunnel.Available, () => ShareBegin(false));
        shareBody.Children.Add(g);
        var back = ABtn("Back", () => RenderSharePick()); back.HorizontalAlignment = HorizontalAlignment.Center; back.MinWidth = 140;
        shareBody.Children.Add(back);
    }

    // set by the Send radar's link + QR buttons (NearbyUi.cs): called once with true when the QR is ready, or false when no link was made
    Action<bool>? lsQuick; bool lsQuickWait;
    void QuickDone(bool ok) { var a = lsQuick; lsQuick = null; lsQuickWait = false; a?.Invoke(ok); }

    async void ShareBegin(bool local)
    {
        if (lsStarting) { QuickDone(false); return; }
        lsQuickWait = false;
        if (lsPicked.Count == 0) { QuickDone(false); RenderSharePick(); return; }
        if (!local && !QuickTunnel.Available && !await EnsureTunnelProgramAsync()) { QuickDone(false); return; }   // direct build: download the pinned tunnel program once
        if (!local && !QuickTunnel.Available) { QuickDone(false); return; }
        lsStarting = true;
        try
        {
            var notice = local ? ShareNoticeLocalFile : ShareNoticeFile;
            if (!File.Exists(notice))
            {
                // "I understand, create link" is the blue default button (Enter); Cancel is the plain button (Escape)
                var warn = new StackPanel { Spacing = 12, Width = 420 };
                var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                top.Children.Add(ATile("\uE72E", "TileBlue", 40));
                var head = ATb(local ? "Anyone on this network with the link can download these files." : "Anyone with the link can download these files.", "MiSubhead", 1, true); head.VerticalAlignment = VerticalAlignment.Center; head.MaxWidth = 340; top.Children.Add(head);
                warn.Children.Add(top);
                warn.Children.Add(ATb("They can until you stop sharing, the link expires, or Move It closes.", "MiBody", 1, true));
                if (local) warn.Children.Add(ATb("A local link is not encrypted (plain http): other people on the same Wi-Fi could see what is sent, including a password. Use it only on a network you trust.", "MiBody", 0.85, true));
                warn.Children.Add(ATb("Share the link only with people you trust. A password is a good idea.", "MiBody", 0.85, true));
                if (!await ConfirmAccent("Before you share", warn, "I understand, create link", "Cancel")) return;
                try { Directory.CreateDirectory(Path.GetDirectoryName(notice)!); File.WriteAllText(notice, "ok"); } catch { }
            }
            var items = await Task.Run(() => LinkShare.Collect(lsPicked));
            if (items.Count == 0) { await Msg("Nothing to share", "I could not read any file from your choice."); return; }
            if (items.Count >= LinkShare.MaxFiles) await Msg("Very large selection", $"One link shares at most {LinkShare.MaxFiles:N0} files. Only the first {LinkShare.MaxFiles:N0} files of your choice are shared. Use a second link for the rest.");
            System.Net.IPAddress? lan = null;
            if (local)
            {
                // the active Wi-Fi or Ethernet card with a private address (virtual, VPN and tunnel cards are not used)
                var cards = await Task.Run(() => LanRelay.Candidates());
                var card = cards.FirstOrDefault(c => c.Local.Equals(lsLanChoice)) ?? cards.FirstOrDefault();
                if (card == null) { await Msg("No local network found", "Connect this laptop to Wi-Fi or a cable network first. A local link needs a Wi-Fi or Ethernet connection with a private address (for example 192.168.x.x)."); return; }
                lan = card.Local; lsLanName = card.Label;
            }
            ShareStop();
            var s = new LinkShare(items, DeviceName, lsPw, TimeSpan.FromHours(lsHours)) { StopWhenDone = lsStopWhenDone, KeepAfterDone = TimeSpan.FromMinutes(lsKeepMin), LanAddress = lan };
            try { s.Start(); } catch (Exception ex) { await Msg("Could not start", Plain.Why(ex)); return; }
            lsRoute = null;
            lshare = s; lsLocal = local; lsUrl = ""; lsDirect = ""; lsQr = null; lsChoosing = false;
            s.Ended = () => DispatcherQueue.TryEnqueue(() => { if (lshare != s) return; ShareClose("Sharing finished. The link has expired."); });
            // all files sent (or time up): the link already shows "expired" to visitors; the server (and the tunnel of a global link) close by themselves after the grace time (LinkShare.Grace)
            s.Expired = () => DispatcherQueue.TryEnqueue(() => { if (lshare != s) return; lsNote = "The link has expired."; Toasts.ShareOff(); try { Toasts.Notify("Link expired", "The link has ended. New visitors cannot download any more."); } catch { } if (current == SharePage) RenderShareLive(); });   // NOT ShareStop(): the server (and tunnel) must stay up for the grace time so visitors see the expired page, not Cloudflare's Error 1033
            // the Wi-Fi or cable address of a local link disappeared: the link cannot work any more, so it is closed (a new link gets the new address)
            s.LanLost = () => DispatcherQueue.TryEnqueue(() => { if (lshare != s) return; ShareClose("The network changed, so the local link stopped working. Create a new link."); });
            if (local)
            {
                // no tunnel, no short link: the link is the LAN address itself
                lsUrl = s.LanUrl; lsDirect = s.LanUrl;
                await LoadShareQr(); if (lshare != s) return;
                Toasts.ShareOn($"{s.Items.Count:N0} file(s) can be downloaded on this Wi-Fi or network with your link. Press Stop sharing to close it.");
                RenderShareLive();
                QuickDone(true);
                return;
            }
            lsQuickWait = lsQuick != null;   // a global link: the QR comes later, when the tunnel is open (GlobalShareUi.cs calls QuickDone)
            StartShareTunnel(s, false);   // GlobalShareUi.cs: tunnel start, loss and reconnect
            RenderShareLive();
        }
        finally { lsStarting = false; if (!lsQuickWait) QuickDone(false); }
    }

    async Task LoadShareQr()
    {
        try
        {
            var png = await LogoQr.PngAsync(lsUrl, 8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms); lsQr = bi;
        }
        catch { lsQr = null; }
    }

    // ---------- step 2: opening the link, then the live screen ----------
    void RenderShareLive()
    {
        var s = lshare; if (s == null) { RenderSharePick(); return; }
        shareBody.Children.Clear();
        lsWait?.Stop(); lsWaitText = null; lsSummaryText = null; lsRowSub.Clear(); lsRows.Clear(); lsEmpty = null; lsPwText = null;
        if (lsTunnelLost) { if (s.IsExpired) RenderShareEnded(s); else RenderShareTunnelLost(s); return; }   // the tunnel ended: reconnect or stop (GlobalShareUi.cs)
        if (lsUrl == "")
        {
            ShareWide(false);
            // one centred column: title, spinner, status line, Cancel (everything on the same centre line)
            var col = new StackPanel { Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420, Margin = new Thickness(0, 40, 0, 40) };
            col.Children.Add(Centered("Opening a secure link…", "MiTitle"));
            col.Children.Add(ShareLockFx());
            var status = Centered("Starting the tunnel… usually 5-15 s", "MiCaption"); status.Opacity = 0.85; col.Children.Add(status);
            var tls = Centered("Your link will be an HTTPS address. Visitors connect to the tunnel provider (Cloudflare) over HTTPS and Cloudflare passes the traffic on to this laptop. Nothing is stored in a cloud.", "MiCaption"); tls.Opacity = 0.7; col.Children.Add(tls);
            var cancel = ABtn("Cancel", () => { ShareStop(); RenderSharePick(); }); cancel.HorizontalAlignment = HorizontalAlignment.Center; cancel.MinWidth = 140;
            col.Children.Add(cancel);
            shareBody.Children.Add(col);
            // the status line follows the wait; at about 30 s QuickTunnel gives up by itself and the share page comes back with the reason
            lsWaitText = status; lsWaitSecs = 0;
            lsWait ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            lsWait.Tick -= ShareWaitTick; lsWait.Tick += ShareWaitTick; lsWait.Start();
            return;
        }

        if (s.IsExpired) { RenderShareEnded(s); return; }   // all files sent or the time is up: show that clearly, do not keep the live screen

        // the live screen uses the whole 16:9 window: left = link, facts, password; right = downloads + Stop (one column when the window is narrow)
        ShareWide(true);
        // status row: a green dot that gently pulses + "Server is open"
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94)), VerticalAlignment = VerticalAlignment.Center };
        bool animOn = true; try { animOn = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { }   // Windows "Show animations" off: the dot stays still
        if (animOn) try
        {
            var pulse = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { From = 1, To = 0.3, Duration = new Duration(TimeSpan.FromMilliseconds(900)), AutoReverse = true, RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(pulse, dot); Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(pulse, "Opacity");
            var sbp = new Microsoft.UI.Xaml.Media.Animation.Storyboard(); sbp.Children.Add(pulse); sbp.Begin();
        }
        catch { }
        statusRow.Children.Add(dot); statusRow.Children.Add(ATb(lsLocal ? "Local server is open" : "Global server is open", "MiTitle", 1, false));
        shareBody.Children.Add(statusRow);
        var sub = ATb(lsLocal ? "People on the same Wi-Fi or network can download now. If you close this window, sharing keeps running in the tray until you press Stop sharing."
                              : "Your files can be downloaded now. If you close this window, sharing keeps running in the tray until you press Stop sharing.", "MiCaption", 0.8, true); shareBody.Children.Add(sub);
        var lcol = new StackPanel { Spacing = 16 }; var rcol = new Grid { RowSpacing = 12 };   // right side: tabs, the open tab (takes the free height), Stop sharing

        // link card: QR on the left; link, Copy and Share on the right
        var lg = new Grid { ColumnSpacing = 20 };
        var qr = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(20), Padding = new Thickness(10), VerticalAlignment = VerticalAlignment.Center, Child = lsQr != null ? new Image { Source = lsQr, Width = 168, Height = 168 } : ATb("The QR code could not be made. Copy the link instead.", "MiCaption", 0.8, true) };
        if (lsQr == null) { qr.Width = 200; qr.Height = 200; if (qr.Child is TextBlock qt) qt.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black); }
        AName(qr, lsQr != null ? "QR code for the sharing link" : "QR code not available");
        lg.Children.Add(qr);
        var rt = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };
        rt.Children.Add(ATb(lsLocal ? "Scan with a phone camera on the same Wi-Fi, or copy the link" : "Scan with a phone camera, or copy the link", "MiSubhead", 1, true));
        rt.Children.Add(new TextBlock { Text = lsUrl, FontFamily = new FontFamily("Consolas"), FontSize = 13, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
        var copy = new Button { Content = "Copy link", Style = Sty("MiPrimaryButton") };
        copy.Click += async (_, _) =>
        {
            bool copied = true;
            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(ShareText(lsUrl)); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); } catch { copied = false; }
            copy.Content = copied ? "Copied" : "Could not copy. Select the link and press Ctrl+C"; await Task.Delay(1500); copy.Content = "Copy link";
        };
        // "Share": opens the person's email app with the link ready to send (the same on every Windows version, no extra permissions)
        var share = ABtn("Share by email", async () =>
        {
            try
            {
                var subj = Uri.EscapeDataString("Files from " + DeviceName); var body = Uri.EscapeDataString(cfg.BrandingOn ? "Shared with MOVE IT\n\nDownload link: " + lsUrl : "Download link: " + lsUrl);
                await Windows.System.Launcher.LaunchUriAsync(new Uri($"mailto:?subject={subj}&body={body}"));
            }
            catch { }
        });
        var btns = new WrapRow { HSpacing = 10, VSpacing = 10 }; btns.Children.Add(copy); btns.Children.Add(share);
        {   // the card picture is always offered; its logo follows the MOVE IT branding switch
            var cardBtn = ABtn("Copy card picture", async () => { var ok = await CopyShareCardAsync(lsUrl); await Msg(ok ? "Card copied" : "Could not make the card", ok ? "The MOVE IT card and the link are on the clipboard. Paste (Ctrl+V) in WhatsApp Web, Telegram or an email to send both." : "Try again, or copy the link instead."); });
            btns.Children.Add(cardBtn);
            var qrCardBtn = ABtn("Copy QR card", async () => { var ok = await CopyShareCardAsync(lsUrl, false); await Msg(ok ? "QR card copied" : "Could not make the card", ok ? "The card with the QR code and the link is on the clipboard as a picture. Paste (Ctrl+V) in WhatsApp Web, Telegram or an email." : "Try again, or copy the link instead."); });
            btns.Children.Add(qrCardBtn);
        }
        rt.Children.Add(btns);
        // the long tunnel address (trycloudflare), for people who do not want the short link
        var direct = new HyperlinkButton { Content = "Copy direct link", Padding = new Thickness(0), FontSize = 12 };
        direct.Click += async (_, _) =>
        {
            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(lsDirect); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); } catch { }
            direct.Content = "Copied"; await Task.Delay(1500); direct.Content = "Copy direct link";
        };
        if (!lsLocal) rt.Children.Add(direct);   // the long tunnel address exists only for a global link
        else
        {
            // local link: say clearly what it is (not encrypted, same network only) and give the firewall help the cable screen already has
            var lw = ATb("Local link: works only on this Wi-Fi or network, and it is NOT encrypted (plain http).", "MiCaption", 0.85, true); lw.Foreground = Res("WarnBrush"); rt.Children.Add(lw);
            var fwText = new TextBlock { Text = "Phone cannot open it? Allow Move It in Windows Firewall", TextWrapping = TextWrapping.Wrap, FontSize = 12 };   // wraps, so a long line is never cut
            var fw = new HyperlinkButton { Content = fwText, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
            fw.Click += async (_, _) => { var fr = await FirewallAllowFlow(); if (fr != null) fwText.Text = fr.Ok ? "Allowed for the local network. Try the link again." : fr.Message; };
            rt.Children.Add(fw);
        }
        lg.Children.Add(rt);
        // wide card: QR left, text right. Narrow card (1366 px wide at 125 / 150 %, long link): QR on top, text below, so nothing is squeezed or clipped
        bool? lgStacked = null;
        void ArrangeLink(double w)
        {
            bool st = w < 480;
            if (lgStacked == st) return;
            lgStacked = st;
            lg.ColumnDefinitions.Clear(); lg.RowDefinitions.Clear();
            if (st)
            {
                lg.RowSpacing = 16;
                lg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(qr, 0); Grid.SetColumn(qr, 0); qr.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetRow(rt, 1); Grid.SetColumn(rt, 0);
            }
            else
            {
                lg.RowSpacing = 0;
                lg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                lg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(qr, 0); Grid.SetColumn(qr, 0); qr.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetRow(rt, 0); Grid.SetColumn(rt, 1);
            }
        }
        ArrangeLink(2000);
        lg.SizeChanged += (_, e) => ArrangeLink(e.NewSize.Width);
        var linkCard = ShareCard(lg); linkCard.Padding = new Thickness(16); lcol.Children.Add(linkCard);

        // facts card: stops in, password, what is shared
        long total = s.Items.Sum(i => i.Size);
        var facts = new Grid { ColumnSpacing = 12 };
        for (int i = 0; i < 3; i++) facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        StackPanel Fact(string value, string caption, int column, string glyph, out TextBlock valueBox)
        {
            var sp = new StackPanel { Spacing = 2 };
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });
            valueBox = new TextBlock { Text = value, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(valueBox); sp.Children.Add(new TextBlock { Text = caption, Style = Sty("MiCaption"), TextWrapping = TextWrapping.Wrap });
            var fcard = ShareCard(sp); fcard.Padding = new Thickness(12); Grid.SetColumn(fcard, column); facts.Children.Add(fcard); return sp;
        }
        Fact("", "Link stops in", 0, "\uE916", out var stops); lsStopsText = stops;
        Fact(s.HasPassword ? "On" : "Off", "Password", 1, "\uE72E", out var pwv); lsPwText = pwv;
        Fact($"{s.Items.Count:N0} ({Fmt(total)})", "Files shared", 2, "\uE8A5", out _);
        lcol.Children.Add(facts);
        // the less used parts (files, statistics, password) are tabs on the right, next to Downloads: the page keeps the height of the window and never scrolls
        var statsView = ShareDashCard(s); var filesView = ShareItemsCard(s);

        // password card: on / off / change while sharing (the link stays the same, nothing is stopped)
        var pc = new StackPanel { Spacing = 10 };
        pc.Children.Add(ATb("Password", "MiSubhead", 1, false));
        var pwSwitch = new ToggleSwitch { Header = "Ask for a password", OnContent = "On", OffContent = "Off", IsOn = s.HasPassword };
        var pwNew = new PasswordBox { PlaceholderText = s.HasPassword ? "New password (to change it)" : "Choose a password", Height = 40, MinHeight = 40, MaxLength = 64, Visibility = s.HasPassword ? Visibility.Visible : Visibility.Collapsed };
        var pwApply = new Button { Content = "Apply", Style = Sty("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var pwBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(4) };
        var pwInfo = ATb(s.HasPassword ? "Password is on" : "Password is off", "MiCaption", 0.8, true);
        pwSwitch.Toggled += (_, _) => { pwNew.Visibility = pwSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed; pwNew.PlaceholderText = "Choose a password"; };
        pwApply.Click += async (_, _) =>
        {
            var sh = lshare; if (sh == null || sh.Stopped) return;
            bool on = pwSwitch.IsOn; string pw = pwNew.Password;
            if (on && pw.Length == 0 && sh.HasPassword) { pwInfo.Text = "Type a new password to change it, or switch the password off."; return; }
            if (on && pw.Length < 6) { pwInfo.Text = "Use at least 6 characters."; return; }
            if (!on && !sh.HasPassword) { pwInfo.Text = "Password is off"; return; }
            pwApply.IsEnabled = false; pwSwitch.IsEnabled = false; pwNew.IsEnabled = false;
            pwBar.Visibility = Visibility.Visible; pwBar.Value = 0; pwInfo.Text = on ? "Locking the link…" : "Removing the password…";
            for (int i = 1; i <= 10; i++) { pwBar.Value = i * 10; await Task.Delay(100); }
            if (lshare != sh || sh.Stopped) return;
            sh.SetPassword(on ? pw : ""); lsPw = on ? pw : "";
            pwBar.Visibility = Visibility.Collapsed; pwNew.Password = "";
            pwInfo.Text = on ? "Password is on. People who were already inside must type it again." : "Password is off";
            if (lsPwText != null) lsPwText.Text = on ? "On" : "Off";
            pwApply.IsEnabled = true; pwSwitch.IsEnabled = true; pwNew.IsEnabled = true;
        };
        pc.Children.Add(pwSwitch); pc.Children.Add(pwNew); pc.Children.Add(pwApply); pc.Children.Add(pwBar); pc.Children.Add(pwInfo);
        var pwView = ShareCard(pc);

        // downloads card: the list scrolls inside the card (its bar is hidden), the page does not grow
        var dc = new Grid { RowSpacing = 10 };
        dc.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); dc.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        dc.Children.Add(ATb("Downloads", "MiSubhead", 1, false));
        lsDlList = new StackPanel { Spacing = 10 };
        var dlScroll = new ScrollViewer { Content = lsDlList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(dlScroll, 1); dc.Children.Add(dlScroll);
        var dlCard = ShareCard(dc); dlCard.MinHeight = 150; dlCard.VerticalAlignment = VerticalAlignment.Stretch;

        FrameworkElement Scrolled(UIElement e) => new ScrollViewer { Content = e, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var tabNames = new[] { "Downloads", "Files", "Statistics", "Password" };
        var tabViews = new FrameworkElement[] { dlCard, Scrolled(filesView), Scrolled(statsView), Scrolled(pwView) };
        var tabBtns = new Button[tabNames.Length];
        var tabContent = new Grid();
        foreach (var v in tabViews) tabContent.Children.Add(v);
        void ShowTab(int ix)
        {
            lsTab = ix;
            for (int i = 0; i < tabViews.Length; i++)
            {
                tabViews[i].Visibility = i == ix ? Visibility.Visible : Visibility.Collapsed;
                var b = tabBtns[i];
                b.Style = Sty(i == ix ? "MiPrimaryButton" : "MiButton");
                if (i == ix) { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.BorderThicknessProperty); }
                else { b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); b.BorderThickness = new Thickness(0); }
                b.MinHeight = 36; b.CornerRadius = new CornerRadius(18);
            }
        }
        var tabHost = new Border { CornerRadius = new CornerRadius(22), Padding = new Thickness(4), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(30, 128, 128, 128)) };
        var tabRow = new Grid { ColumnSpacing = 4 };
        for (int i = 0; i < tabNames.Length; i++)
        {
            tabRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int ix = i; var tb = new Button { Content = tabNames[i], HorizontalAlignment = HorizontalAlignment.Stretch };
            tb.Click += (_, _) => ShowTab(ix);
            Grid.SetColumn(tb, i); tabRow.Children.Add(tb); tabBtns[i] = tb;
        }
        tabHost.Child = tabRow;
        ShowTab(Math.Clamp(lsTab, 0, tabNames.Length - 1));

        var stop = RedButton("Stop sharing", () => ShareClose("You stopped sharing. The link no longer works."));
        stop.HorizontalAlignment = HorizontalAlignment.Stretch;
        AName(stop, lsLocal ? "Stop sharing. The local link stops working" : "Stop sharing. The global link stops working");
        lsDoneBox = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        lsDoneText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        var keepOn = new Button { Content = "Keep sharing", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
        keepOn.Click += (_, _) => { lshare?.KeepSharing(); if (lsDoneBox != null) lsDoneBox.Visibility = Visibility.Collapsed; };
        lsDoneBox.Children.Add(lsDoneText); lsDoneBox.Children.Add(keepOn);
        rcol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); rcol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rcol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); rcol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(tabContent, 1); Grid.SetRow(lsDoneBox, 2); Grid.SetRow(stop, 3);
        rcol.Children.Add(tabHost); rcol.Children.Add(tabContent); rcol.Children.Add(lsDoneBox); rcol.Children.Add(stop);

        var mainGrid = FitLayout.TwoColumns(lcol, rcol, 880, 5, 6, 20);
        shareBody.Children.Add(mainGrid);
        // 16:9 window: the two columns are exactly as tall as the page below the title, so nothing scrolls. A small or narrow window keeps the normal scrolling page.
        void FixHeight()
        {
            double w = SharePage.ActualWidth, h = SharePage.ActualHeight;
            double head = statusRow.ActualHeight > 0 ? statusRow.ActualHeight + sub.ActualHeight : 70;
            double reserve = head + shareBody.Spacing * 2 + shareBody.Margin.Top + shareBody.Margin.Bottom + 2;
            mainGrid.Height = w >= 880 + 56 && h >= 480 ? Math.Max(320, h - reserve) : double.NaN;
        }
        SizeChangedEventHandler onSize = (_, _) => FixHeight();
        SharePage.SizeChanged += onSize;
        mainGrid.Unloaded += (_, _) => SharePage.SizeChanged -= onSize;
        mainGrid.Loaded += (_, _) => FixHeight();
        FixHeight();

        lsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        lsTimer.Tick -= ShareTick; lsTimer.Tick += ShareTick; lsTimer.Start(); ShareTick(null, null);
    }

    // the wide (16:9) live screen, or the narrow column used by the pick page and the waiting screen
    void ShareWide(bool wide)
    {
        if (wide)
        {
            shareBody.Width = double.NaN; shareBody.MaxWidth = 1280; shareBody.HorizontalAlignment = HorizontalAlignment.Stretch;
            shareBody.VerticalAlignment = VerticalAlignment.Top; shareBody.Margin = new Thickness(28, 16, 28, 28);
        }
        else
        {
            shareBody.Width = 640; shareBody.MaxWidth = 720; shareBody.HorizontalAlignment = HorizontalAlignment.Center;
            shareBody.VerticalAlignment = VerticalAlignment.Center; shareBody.Margin = new Thickness(12, 8, 12, 28);
        }
    }

    // the link is finished (every file was downloaded, or the time is up). The server stays on in the background for the grace time only to show visitors
    // "This link has been expired"; this screen is free at once: Share more files / Done, no "Stop sharing?" question.
    void RenderShareEnded(LinkShare s)
    {
        lsTimer?.Stop(); lsWait?.Stop(); lsWaitText = null; lsDlList = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear();
        shareBody.Children.Clear(); ShareWide(false);
        int got = 0; try { got = s.Downloads().Count(d => d.Done); } catch { }
        bool all = s.Items.Count > 0 && got >= s.Items.Count;
        var col = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460, Margin = new Thickness(0, 40, 0, 40) };
        var tile = ATile(all ? "\uE73E" : "\uE121", "TileBlue", 72); tile.HorizontalAlignment = HorizontalAlignment.Center; col.Children.Add(tile);
        col.Children.Add(Centered(all ? "All files were downloaded" : "This link has expired", "MiTitle"));
        var info = Centered($"{got:N0} of {s.Items.Count:N0} file(s) downloaded. People who open the link now see \"This link has been expired\".", "MiCaption"); info.Opacity = 0.85; col.Children.Add(info);
        var again = ABtn("Share more files", () => { ShareStop(); lsNote = ""; RenderSharePick(); }, true); again.HorizontalAlignment = HorizontalAlignment.Center; again.MinWidth = 200; col.Children.Add(again);
        var done = ABtn("Done", () => { ShowPage(TxChoosePage); }); done.HorizontalAlignment = HorizontalAlignment.Center; done.MinWidth = 200; col.Children.Add(done);
        var note = Centered("The server closes completely by itself shortly.", "MiCaption"); note.Opacity = 0.65; col.Children.Add(note);
        shareBody.Children.Add(col);
    }

    void ShareWaitTick(object? o, object? e)
    {
        var tb = lsWaitText;
        if (tb == null || lshare == null || lsUrl != "" || current != SharePage) { lsWait?.Stop(); return; }
        lsWaitSecs++;
        tb.Text = lsWaitSecs < 15 ? $"Starting the tunnel… usually 5-15 s ({lsWaitSecs} s)"
                : lsWaitSecs < 25 ? $"Taking longer than usual… ({lsWaitSecs} s). Check your internet connection."
                : $"Still no answer ({lsWaitSecs} s). I will stop and tell you in a few seconds.";
    }

    void ShareTick(object? o, object? e)
    {
        var s = lshare; var list = lsDlList; if (s == null || list == null || current != SharePage) return;
        if (lsStopsText != null)
        {
            var left = s.ExpiresUtc - DateTime.UtcNow;
            lsStopsText.Text = s.IsExpired ? "Expired" : left.TotalSeconds <= 0 ? "Stopped" : UiKit.Duration(left.TotalSeconds);
        }
        var stopsIn = s.StopsIn;
        if (lsDoneBox != null) lsDoneBox.Visibility = stopsIn != null ? Visibility.Visible : Visibility.Collapsed;
        if (lsDoneText != null && stopsIn is TimeSpan si) lsDoneText.Text = $"All files downloaded. Stopping in {(int)si.TotalMinutes}:{si.Seconds:00}";
        ShareDashTick(s);
        var dls = s.Downloads();
        if (dls.Count == 0)
        {
            if (lsEmpty == null) { list.Children.Clear(); lsRows.Clear(); lsEmpty = ATb("Nobody has started a download yet.", "MiCaption", 0.8, true); list.Children.Add(lsEmpty); }
            return;
        }
        if (lsEmpty != null) { list.Children.Remove(lsEmpty); lsEmpty = null; }
        var keep = new HashSet<string>();
        foreach (var d in dls)
        {
            string key = d.Name + "|" + d.Ip; keep.Add(key);
            if (!lsRows.TryGetValue(key, out var r))
            {
                r = new ShareRow { Row = new StackPanel { Spacing = 3 }, Bar = new ProgressBar { Maximum = 100, CornerRadius = new CornerRadius(4) } };
                r.Row.Children.Add(ATb($"{d.Name}  •  {d.Ip}", "MiBody", 1, false));
                r.Row.Children.Add(r.Bar);
                r.Sub = ATb("", "MiCaption", 0.8, true); r.Row.Children.Add(r.Sub);
                lsRows[key] = r; list.Children.Insert(0, r.Row);
            }
            else if (r.Final && (d.Done || d.Failed)) continue;   // a finished row is never touched again
            double pct = d.Total > 0 ? 100.0 * d.Sent / d.Total : 0;
            r.Bar.Value = d.Done ? 100 : pct;
            r.Sub.Text = d.Done ? "Finished" : d.Failed ? (d.Note != "" ? d.Note : "Stopped (can be resumed)") : $"{Fmt(d.Sent)} of {Fmt(d.Total)}";
            r.Final = d.Done || d.Failed;
        }
        foreach (var k in lsRows.Keys.Where(k => !keep.Contains(k)).ToList()) { list.Children.Remove(lsRows[k].Row); lsRows.Remove(k); }
    }

    // ---------- stop / back / close ----------
    void ShareStop()
    {
        try { lsTimer?.Stop(); lsWait?.Stop(); } catch { }
        lsWaitText = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear();
        var s = lshare; var t = ltunnel; lshare = null; ltunnel = null; lsUrl = ""; lsDirect = ""; lsQr = null; lsLocal = false; lsTunnelLost = false; lsTunnelWhy = ""; lsDashTunnel = null;
        try { s?.Stop(); } catch { }
        try { t?.Dispose(); } catch { }
        if (s != null) Toasts.ShareOff();
    }

    // The server is closed (the person stopped it, the notification or tray button stopped it, or the link ended): stop everything, then say it clearly.
    // On screen: "Server has been closed". In the notification area: the same text, so it is also seen when the window is hidden.
    void ShareClose(string why)
    {
        bool wasOpen = lshare != null;
        ShareStop(); lsNote = "";
        if (!wasOpen) return;
        lsClosedWhy = why;
        Toasts.ShareOff(true);
        if (current == SharePage) RenderShareClosed();
        AfterShareClosed();
    }

    void RenderShareClosed()
    {
        lsTimer?.Stop(); lsWait?.Stop(); lsWaitText = null; lsDlList = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear();
        shareBody.Children.Clear(); ShareWide(false);
        var col = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460, Margin = new Thickness(0, 40, 0, 40) };
        var tile = ATile("\uE711", "TileBlue", 72); tile.HorizontalAlignment = HorizontalAlignment.Center; col.Children.Add(tile);
        col.Children.Add(Centered("Server has been closed", "MiTitle"));
        var info = Centered(lsClosedWhy, "MiCaption"); info.Opacity = 0.85; col.Children.Add(info);
        var gone = Centered("Anyone who opens the link now sees that it is closed. Your files stay on this laptop.", "MiCaption"); gone.Opacity = 0.65; col.Children.Add(gone);
        var again = ABtn("Share more files", () => { lsNote = ""; RenderSharePick(); }, true); again.HorizontalAlignment = HorizontalAlignment.Center; again.MinWidth = 200; col.Children.Add(again);
        var done = ABtn("Done", () => { ShowPage(TxChoosePage); }); done.HorizontalAlignment = HorizontalAlignment.Center; done.MinWidth = 200; col.Children.Add(done);
        shareBody.Children.Add(col);
    }

    async Task ShareBack()
    {
        if (lsChoosing) { RenderSharePick(); return; }   // from "Share locally / globally" back to the files
        if (lshare != null && !lshare.Stopped && !lshare.IsExpired)
        {
            if (!await Confirm("Stop sharing?", "If you leave this page the link stops working.", "Stop sharing", "Keep sharing")) return;
            ShareStop(); lsNote = "";
        }
        ShowPage(TxChoosePage);
    }
}
