using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace MoveIt;

// SEND > "Share with a link" (third card on "Send to which device?"). The page is built in code, like LinkChoiceUi.cs.
// Pick files/folders -> expiry + optional password -> Start. This laptop is the server (LinkShare.cs), QuickTunnel.cs gives the public https address.
// Live panel: link, QR, who is downloading, Stop. The link dies on Stop, on expiry, on Back (after asking) and when the app closes.
// Written, NOT compiled, NOT tested over a real tunnel.
public sealed partial class MainWindow
{
    Grid SharePage = null!; StackPanel shareBody = null!;
    LinkShare? lshare; QuickTunnel? ltunnel; DispatcherTimer? lsTimer;
    readonly List<string> lsPicked = new();
    string lsUrl = "", lsNote = "", lsPw = ""; int lsHours = 24;
    BitmapImage? lsQr; StackPanel? lsDlList;
    static string ShareNoticeFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "share-notice.txt");

    void BuildSharePage()
    {
        shareBody = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 720, Width = 600, Spacing = 18, Margin = new Thickness(12, 8, 12, 28) };
        SharePage = new Grid { Visibility = Visibility.Collapsed };
        SharePage.Children.Add(new ScrollViewer { HorizontalAlignment = HorizontalAlignment.Stretch, Content = shareBody, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(SharePage); Fx.Fade(SharePage);
    }

    void TxShareLink_Click(object s, RoutedEventArgs e)
    {
        ShowPage(SharePage);
        if (lshare != null && !lshare.Stopped) RenderShareLive(); else RenderSharePick();
    }

    // ---------- step 1: choose, expiry, password ----------
    void RenderSharePick()
    {
        lsTimer?.Stop(); lsDlList = null;
        shareBody.Children.Clear();
        shareBody.Children.Add(Centered("Share with a link", "MiTitle"));
        shareBody.Children.Add(Centered("Anyone with the link can download the files you choose, from any network. They come straight from this laptop. Nothing is uploaded to a cloud.", "MiBody"));
        if (!QuickTunnel.Available) { var w = Centered("The internet tunnel program is not inside this copy of MOVE IT, so I cannot make a link yet.", "MiCaption"); w.Foreground = Res("WarnBrush") as Microsoft.UI.Xaml.Media.Brush; w.Opacity = 1; shareBody.Children.Add(w); }
        if (lsNote != "") { var n = Centered(lsNote, "MiCaption"); n.Opacity = 1; shareBody.Children.Add(n); }

        var summary = ATb(lsPicked.Count == 0 ? "Nothing chosen yet." : $"{lsPicked.Count} item(s) chosen.", "MiSubhead", 1, true);
        var addFiles = ABtn("Add files", async () => { await SharePick(false); summary.Text = $"{lsPicked.Count} item(s) chosen."; });
        var addFolder = ABtn("Add a folder", async () => { await SharePick(true); summary.Text = $"{lsPicked.Count} item(s) chosen."; });
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 }; pickRow.Children.Add(addFiles); pickRow.Children.Add(addFolder);
        var clear = ABtn("Clear", () => { lsPicked.Clear(); summary.Text = "Nothing chosen yet."; });
        pickRow.Children.Add(clear);
        shareBody.Children.Add(summary); shareBody.Children.Add(pickRow);

        var exp = new ComboBox { Header = "Link works for", MinWidth = 220 };
        foreach (var (label, h) in new[] { ("1 hour", 1), ("6 hours", 6), ("24 hours", 24), ("7 days", 168) }) exp.Items.Add(new ComboBoxItem { Content = label, Tag = h });
        exp.SelectedIndex = lsHours switch { 1 => 0, 6 => 1, 168 => 3, _ => 2 };
        exp.SelectionChanged += (_, _) => { if (exp.SelectedItem is ComboBoxItem ci && ci.Tag is int h) lsHours = h; };
        var pw = new PasswordBox { Header = "Password (optional)", PlaceholderText = "Leave empty for no password", Password = lsPw, MinWidth = 220 };
        pw.PasswordChanged += (_, _) => lsPw = pw.Password;
        var opts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 }; opts.Children.Add(exp); opts.Children.Add(pw);
        shareBody.Children.Add(opts);

        var start = ABtn("Create link", ShareStart, true); start.HorizontalAlignment = HorizontalAlignment.Stretch; start.IsEnabled = QuickTunnel.Available;
        shareBody.Children.Add(start);
        lsNote = "";
    }

    async Task SharePick(bool folder)
    {
        try
        {
            if (folder) { var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*"); var f = await p.PickSingleFolderAsync(); if (f != null && !string.IsNullOrEmpty(f.Path) && !lsPicked.Contains(f.Path)) lsPicked.Add(f.Path); }
            else { var p = Init(new FileOpenPicker()); p.FileTypeFilter.Add("*"); var fs = await p.PickMultipleFilesAsync(); if (fs != null) foreach (var f in fs) if (!string.IsNullOrEmpty(f.Path) && !lsPicked.Contains(f.Path)) lsPicked.Add(f.Path); }
        }
        catch { }
    }

    // ---------- start ----------
    async void ShareStart()
    {
        if (lsPicked.Count == 0) { await Msg("Nothing to share", "Choose at least one file or folder."); return; }
        if (!QuickTunnel.Available) return;
        if (!File.Exists(ShareNoticeFile))
        {
            if (!await Confirm("Before you share", "Anyone who has the link can download these files until I stop sharing, the link expires, or MOVE IT closes. Share the link only with people you trust. A password is a good idea.", "I understand", "Cancel")) return;
            try { Directory.CreateDirectory(Path.GetDirectoryName(ShareNoticeFile)!); File.WriteAllText(ShareNoticeFile, "ok"); } catch { }
        }
        var items = await Task.Run(() => LinkShare.Collect(lsPicked));
        if (items.Count == 0) { await Msg("Nothing to share", "I could not read any file from your choice."); return; }
        ShareStop();
        var s = new LinkShare(items, DeviceName, lsPw, TimeSpan.FromHours(lsHours));
        try { s.Start(); } catch (Exception ex) { await Msg("Could not start", ex.Message); return; }
        lshare = s; lsUrl = ""; lsQr = null;
        s.Ended = () => DispatcherQueue.TryEnqueue(() => { if (lshare != s) return; ShareStop(); lsNote = "Sharing stopped. The link no longer works."; if (current == SharePage) RenderSharePick(); });
        var t = new QuickTunnel(); ltunnel = t;
        t.Ready = url => DispatcherQueue.TryEnqueue(async () => { if (lshare != s) return; lsUrl = url + "/s/" + s.Token + "/"; await LoadShareQr(); if (lshare == s && current == SharePage) RenderShareLive(); });
        t.Failed = msg => DispatcherQueue.TryEnqueue(() => { if (lshare != s) return; ShareStop(); lsNote = msg; if (current == SharePage) RenderSharePick(); });
        t.Start(s.Port);
        RenderShareLive();
    }

    async Task LoadShareQr()
    {
        try
        {
            var png = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(lsUrl, QRCodeGenerator.ECCLevel.M)).GetGraphic(8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms); lsQr = bi;
        }
        catch { lsQr = null; }
    }

    // ---------- step 2: live panel ----------
    void RenderShareLive()
    {
        var s = lshare; if (s == null) { RenderSharePick(); return; }
        shareBody.Children.Clear();
        shareBody.Children.Add(Centered(lsUrl == "" ? "Opening a secure link…" : "Sharing", "MiTitle"));
        if (lsUrl == "")
        {
            shareBody.Children.Add(new ProgressRing { IsActive = true, Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center });
            shareBody.Children.Add(ABtn("Cancel", () => { ShareStop(); RenderSharePick(); }));
            return;
        }
        var qr = new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(20), Padding = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = lsQr, Width = 220, Height = 220 } };
        shareBody.Children.Add(qr);
        var link = new TextBlock { Text = lsUrl, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 13, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        shareBody.Children.Add(link);
        var copy = ABtn("Copy link", () => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(lsUrl); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); });
        copy.HorizontalAlignment = HorizontalAlignment.Center; shareBody.Children.Add(copy);
        long total = s.Items.Sum(i => i.Size);
        shareBody.Children.Add(Centered($"{s.Items.Count} file(s), {Fmt(total)}. Works until {s.ExpiresUtc.ToLocalTime():g}" + (lsPw != "" ? ", with a password." : ", no password."), "MiCaption"));
        shareBody.Children.Add(ATb("Downloads", "MiSubhead", 1, true));
        lsDlList = new StackPanel { Spacing = 8 }; shareBody.Children.Add(lsDlList);
        var stop = ABtn("Stop sharing", () => { ShareStop(); lsNote = "Sharing stopped. The link no longer works."; RenderSharePick(); }, true); stop.HorizontalAlignment = HorizontalAlignment.Stretch;
        shareBody.Children.Add(stop);
        lsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        lsTimer.Tick -= ShareTick; lsTimer.Tick += ShareTick; lsTimer.Start(); ShareTick(null, null);
    }

    void ShareTick(object? o, object? e)
    {
        var s = lshare; var list = lsDlList; if (s == null || list == null || current != SharePage) return;
        list.Children.Clear();
        var dls = s.Downloads();
        if (dls.Count == 0) { list.Children.Add(ATb("Nobody has started a download yet.", "MiCaption", 0.8, true)); return; }
        foreach (var d in dls)
        {
            double pct = d.Total > 0 ? 100.0 * d.Sent / d.Total : 0;
            var row = new StackPanel { Spacing = 3 };
            row.Children.Add(ATb($"{d.Name}  •  {d.Ip}", "MiBody", 1, false));
            row.Children.Add(new ProgressBar { Maximum = 100, Value = d.Done ? 100 : pct, CornerRadius = new CornerRadius(4) });
            row.Children.Add(ATb(d.Done ? "Finished" : d.Failed ? "Stopped (can be resumed)" : $"{Fmt(d.Sent)} of {Fmt(d.Total)}", "MiCaption", 0.8, true));
            list.Children.Add(row);
        }
    }

    // ---------- stop / back / close ----------
    void ShareStop()
    {
        try { lsTimer?.Stop(); } catch { }
        var s = lshare; var t = ltunnel; lshare = null; ltunnel = null; lsUrl = ""; lsQr = null;
        try { s?.Stop(); } catch { }
        try { t?.Dispose(); } catch { }
    }

    async Task ShareBack()
    {
        if (lshare != null && !lshare.Stopped)
        {
            if (!await Confirm("Stop sharing?", "If you leave this page the link stops working.", "Stop sharing", "Keep sharing")) return;
            ShareStop(); lsNote = "";
        }
        ShowPage(TxChoosePage);
    }
}
