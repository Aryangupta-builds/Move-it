using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// The panel behind "Share with MOVE IT" in File Explorer: the selected items, then three ways to share them.
// It moves no data itself. Nearby Device uses the existing laptop / phone pages, the two links use the existing
// Share with a link pages (ShareLinkUi.cs). Built in code, like ShareLinkUi.cs.
public sealed partial class MainWindow
{
    Grid ExplorerPage = null!; StackPanel exBody = null!;
    TextBlock? exStatus;
    readonly List<string> exPaths = new();
    bool exUsed;     // the selection was already handed to a transfer or a link: the next one starts a new list
    bool exReturn;   // Back on the first page of a flow started here returns to this panel
    string exNote = "";
    ShareRoute? lsRoute;   // the link type chosen here: "Create link" then skips the "locally or globally" question

    void BuildExplorerPanel()
    {
        exBody = new StackPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 760, Spacing = 16, Margin = new Thickness(12, 8, 12, 28) };
        ExplorerPage = new Grid { Visibility = Visibility.Collapsed, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        ExplorerPage.DragOver += (_, ev) =>
        {
            if (!ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            ev.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            ev.DragUIOverride.Caption = "Add to the files to share";
        };
        ExplorerPage.Drop += async (_, ev) =>
        {
            if (!ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            var def = ev.GetDeferral();
            try { await ExPasteAsync(await ev.DataView.GetStorageItemsAsync()); }
            catch { exNote = "Could not read the dropped items."; RenderExplorerPanel(); }
            finally { def.Complete(); }
        };
        ExplorerPage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = exBody, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(ExplorerPage); Fx.Fade(ExplorerPage);
        SessionManager.Shared.SessionChanged += _ => DispatcherQueue.TryEnqueue(() => { if (current == ExplorerPage) ExShowStatus(); });
    }

    // called with what File Explorer sent (ShellShare.cs); items selected earlier and not yet shared stay in the list
    async Task OpenExplorerPanel(IReadOnlyList<string> paths)
    {
        // a list already handed on is replaced, unless the person is still on the way there (device search)
        if (exUsed && !(exReturn && (current == ScanPage || current == LinkPage || current == NearbyPage))) exPaths.Clear();
        exUsed = false;
        foreach (var p in paths) ExAdd(p);
        if (current == SetupPage || current == MigrationPage || ExBusy() || dialogOpen)
        {
            const string kept = "Your selection is kept. When the current step is finished, choose Share with MOVE IT again.";
            if (dialogOpen) Toasts.Notify("Move It is busy", kept); else await Msg("Move It is busy", kept);
            return;
        }
        if (current == ScanPage) { scanCts?.Cancel(); ScanRadar.Stop(); ResetLink(); }
        if (current == ExplorerPage) RenderExplorerPanel(); else ShowPage(ExplorerPage);   // ShowPage draws it
    }

    bool ExBusy() => Sending || rxReceiving || queueRunning || aTransfer;

    void ExAdd(string path)
    {
        if (string.IsNullOrEmpty(path) || exPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        exPaths.Add(path); ShareMeasure(path);
    }

    Task ExPasteAsync(IReadOnlyList<Windows.Storage.IStorageItem> items)
    {
        foreach (var si in items) ExAdd(si.Path);
        RenderExplorerPanel();
        return Task.CompletedTask;
    }

    // items that were moved or deleted since they were selected leave the list
    void ExDropMissing()
    {
        int gone = exPaths.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
        if (gone > 0) exNote = $"{gone:N0} item(s) were moved or deleted and were removed from the list.";
    }

    static bool ExCanRead(string path)
    {
        try
        {
            if (Directory.Exists(path)) { using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator(); e.MoveNext(); }
            else { using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            return true;
        }
        catch { return false; }
    }

    // the last check before an action: everything in the list exists and can be opened
    async Task<bool> ExReady()
    {
        int before = exPaths.Count;
        ExDropMissing();
        if (exPaths.Count != before || exPaths.Count == 0) { RenderExplorerPanel(); return false; }   // show what changed first
        var list = exPaths.ToList();
        var bad = await Task.Run(() => list.Where(p => !ExCanRead(p)).ToList());
        if (current != ExplorerPage) return false;
        if (bad.Count > 0) { await Msg("Some items cannot be opened", "Remove them from the list, or check that you have permission:\n\n" + string.Join("\n", bad.Take(8))); return false; }
        if (ExBusy()) { await Msg("Move It is busy", "Wait until the current transfer is finished."); return false; }
        return true;
    }

    // ---------- the three actions ----------
    async void ExSendNearby()
    {
        if (!await ExReady()) return;
        exUsed = exReturn = true;
        OpenNearby(exPaths.ToList());   // NearbyUi.cs: laptops and phones in one list
    }

    async void ExShareLink(ShareRoute route)
    {
        if (lsStarting || (lshare != null && !lshare.Stopped)) { RenderExplorerPanel(); return; }
        if (!await ExReady()) return;
        exUsed = exReturn = true;
        OpenLinkWith(exPaths.ToList(), route);
    }

    void OpenLinkWith(IReadOnlyList<string> paths, ShareRoute route)
    {
        lsPicked.Clear(); lsInfo.Clear();
        foreach (var p in paths) ShareAdd(p);
        lsRoute = route; lsNote = "";
        ShowPage(SharePage); RenderSharePick();   // lifetime and password are chosen there
    }

    // Back from a flow started here; false = the normal Back applies
    bool ExplorerBack()
    {
        if (!exReturn) return false;
        bool fromScan = current == ScanPage, fromLink = current == LinkPage && !linkCableStep;
        bool fromShare = current == SharePage && !lsChoosing && !lsStarting && (lshare == null || lshare.Stopped);
        if (!fromScan && !fromLink && !fromShare && current != NearbyPage) return false;
        if (fromScan) { StopAll(); ResetLink(); }
        if (fromShare) { exPaths.Clear(); exPaths.AddRange(lsPicked); }   // changes made on the link page are kept
        exUsed = exReturn = false; lsRoute = null;
        ShowPage(ExplorerPage);
        return true;
    }

    // ---------- the page ----------
    void RenderExplorerPanel()
    {
        exUsed = false;   // the list is on screen again
        ExDropMissing();
        exBody.Children.Clear(); lsRowSub.Clear(); lsSummaryText = null;

        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(ATb("Share with MOVE IT", "MiTitle", 1, true));
        head.Children.Add(ATb("Check your selection, then choose how to share it. Your original files are never changed or deleted.", "MiBody", 0.85, true));
        exBody.Children.Add(head);
        if (exNote != "") { var n = ATb(exNote, "MiCaption", 1, true); n.Foreground = Res("WarnBrush"); exBody.Children.Add(n); exNote = ""; }

        // selected items
        var fc = new StackPanel { Spacing = 12 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(ATb("Selected items", "MiSubhead", 1, false));
        lsSummaryText = new TextBlock { Style = Sty("MiCaption"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lsSummaryText, 1); top.Children.Add(lsSummaryText);
        var clear = ABtn("Clear all", () => { exPaths.Clear(); RenderExplorerPanel(); });
        clear.IsEnabled = exPaths.Count > 0; Grid.SetColumn(clear, 2); top.Children.Add(clear);
        fc.Children.Add(top);
        if (exPaths.Count == 0) fc.Children.Add(ATb("Nothing is selected. Add files here, or drag them onto this page.", "MiBody", 0.8, true));
        else
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var path in exPaths.Take(100))
            {
                var p = path;
                list.Children.Add(ShareFileRow(p, () => { exPaths.Remove(p); RenderExplorerPanel(); }));
            }
            if (exPaths.Count > 100) list.Children.Add(ATb($"and {exPaths.Count - 100:N0} more item(s), also included", "MiCaption", 0.8, true));
            fc.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 260, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        var add = new WrapRow { HSpacing = 10, VSpacing = 10 };
        add.Children.Add(ABtn("Add files", async () => await ExPick(false)));
        add.Children.Add(ABtn("Add a folder", async () => await ExPick(true)));
        fc.Children.Add(add);
        fc.Margin = new Thickness(20);
        var box = new Grid { MinHeight = 200 };   // the drop box: same look as the Send page
        box.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Stroke = new SolidColorBrush(Microsoft.UI.Colors.Gray), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 }, RadiusX = 20, RadiusY = 20 });
        box.Children.Add(fc);
        exBody.Children.Add(box);

        bool any = exPaths.Count > 0;
        bool linkOn = lshare != null && !lshare.Stopped;

        // ONE clear action for a device near you, then the two kinds of link side by side
        var send = ABtn("Send", ExSendNearby, true); send.IsEnabled = any; send.HorizontalAlignment = HorizontalAlignment.Stretch; send.MinHeight = 48;
        exBody.Children.Add(send);
        exStatus = ATb("", "MiCaption", 0.85, true); exBody.Children.Add(exStatus);

        exBody.Children.Add(ATb("Or share with a link and QR code", "MiSubhead", 1, false));
        var two = new Grid { ColumnSpacing = 12 };
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var localCard = FlowCard("\uE701", "TileBlue", "Local", "Same Wi-Fi. Not encrypted. No internet needed.", () => ExShareLink(ShareRoute.LocalLink), "Create local link");
        var globalCard = FlowCard("\uE774", "TileViolet", "Global", "Works from anywhere, over https.", () => ExShareLink(ShareRoute.GlobalLink), "Create global link");
        localCard.IsEnabled = any && !linkOn && !lsStarting;
        globalCard.IsEnabled = any && !linkOn && !lsStarting && QuickTunnel.Available;
        Grid.SetColumn(globalCard, 1);
        two.Children.Add(localCard); two.Children.Add(globalCard);
        exBody.Children.Add(two);
        if (!QuickTunnel.Available) exBody.Children.Add(ATb("Global link is not available: the tunnel program is not inside this copy of Move It.", "MiCaption", 0.85, true));
        else exBody.Children.Add(ATb("A global link runs through a tunnel provider (Cloudflare). This laptop must stay on and online; nothing is stored there.", "MiCaption", 0.7, true));
        if (linkOn)
        {
            exBody.Children.Add(ATb("A link is already running. Stop it before you create another one.", "MiCaption", 0.85, true));
            if (ShareStatusCard(RenderExplorerPanel) is { } running) exBody.Children.Add(running);
        }

        ShareRefreshInfo();
        ExShowStatus();
    }

    async Task ExPick(bool folder)
    {
        try
        {
            if (folder) { var p = Init(new Windows.Storage.Pickers.FolderPicker()); p.FileTypeFilter.Add("*"); var f = await p.PickSingleFolderAsync(); if (f != null) ExAdd(f.Path); }
            else { var p = Init(new Windows.Storage.Pickers.FileOpenPicker()); p.FileTypeFilter.Add("*"); var fs = await p.PickMultipleFilesAsync(); if (fs != null) foreach (var f in fs) ExAdd(f.Path); }
        }
        catch { exNote = "Could not open the file picker."; }
        if (current == ExplorerPage) RenderExplorerPanel();
    }

    // the latest transfer known to the session manager (laptop transfers report to it, see Send_Click)
    void ExShowStatus()
    {
        if (exStatus == null) return;
        var s = SessionManager.Shared.Sessions.LastOrDefault(x => !x.Incoming);
        var now = s?.Now;
        exStatus.Text = s == null || now == null ? "" : now.State switch
        {
            SessionState.Completed => $"Last transfer to {s.Device.Name}: completed.",
            SessionState.Cancelled => $"Last transfer to {s.Device.Name}: cancelled.",
            SessionState.Failed => $"Last transfer to {s.Device.Name}: failed. {now.Error?.Message}",
            _ => $"A transfer to {s.Device.Name} is in progress.",
        };
        exStatus.Visibility = exStatus.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }
}
