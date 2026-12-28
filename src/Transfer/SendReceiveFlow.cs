using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Phase 10: the Send and Receive home flows on top of the unified discovery (Core/) and the existing pages. No protocol changes.
//
// SEND  (Home > Send from this laptop)
//   SendIntentPage  two separate actions:  Complete Data Migration  |  Transfer Some Files
//   Complete Data Migration  -> the existing laptop search (ScanPage) -> pairing code -> Send page opened in "Complete migration" mode (MigrationCatalog / PlanMigration, unchanged)
//   Transfer Some Files      -> SendPickPage (files and folders are chosen once and kept) -> NearbyPage (NearbyUi.cs: laptops + phones in one list, search starts by itself)
//                               -> the existing pairing, acceptance and transfer. Nothing found: retry, code / IP, phone address, cable, local link + QR, global link + QR.
// RECEIVE (Home > Receive on this laptop)
//   RxRadarPage     radar of the phones and tablets that have the Move It app open (DiscoverySources.cs PhoneAppSource, the same question as PhoneFindUi.cs).
//                   Tap one: the same "MOVEIT-CALL" as before, then the phone starts the normal pairing and this laptop opens the right page (WakeFor).
//                   Nothing found: retry, pairing code + IP (laptop sender), local receive link + QR, global receive link + QR, more ways (the old 3-card page).
// Being listed gives a device no access to anything: the person here still decides, and the receiving side still accepts.
// Written, NOT compiled, NOT tested on real devices.
public sealed partial class MainWindow
{
    Grid SendIntentPage = null!, SendPickPage = null!, RxRadarPage = null!;
    bool sendFlow;          // the Send page flow started on SendIntentPage: Back returns there
    bool migrationIntent;   // "Complete Data Migration" was chosen: GoSend opens the Send page in migration mode
    bool nearbyFromPick;    // the device list was opened from SendPickPage: Back returns there, with the selection kept
    bool rxFlow;            // the Receive flow started on RxRadarPage: Back returns there

    // ---------- build ----------
    void BuildSendReceiveFlow()
    {
        BuildSendIntentPage(); BuildSendPickPage(); BuildRxRadarPage();
        if (!StoreEdition.Allows(StoreFeature.AutoUpdates)) AutoRow.Visibility = Visibility.Collapsed;
        SessionManager.Shared.Devices.Changed += () => DispatcherQueue.TryEnqueue(() => { if (current == RxRadarPage) RenderRxRadar(); });
        SessionManager.Shared.SessionChanged += s => { if (s.Incoming) DispatcherQueue.TryEnqueue(() => { if (current == RxRadarPage) RenderRxRadar(); }); };
    }

    Button FlowCard(string glyph, string tile, string title, string text, Action click, string name)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(ATile(glyph, tile, 56));
        var tx = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(ATb(title, "MiHeading", 1, true));
        tx.Children.Add(ATb(text, "MiCaption", 0.8, true));
        Grid.SetColumn(tx, 1); row.Children.Add(tx);
        var b = new Button { Style = Sty("CardButton"), Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(20) };
        AName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    // ---------- SEND: two actions ----------
    void BuildSendIntentPage()
    {
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 700, Spacing = 16, Margin = new Thickness(12, 8, 12, 28) };
        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Centered("Send from this laptop", "MiTitle"));
        head.Children.Add(Centered("What do you want to do?", "MiBody"));
        body.Children.Add(head);
        body.Children.Add(FlowCard("\uE71D", "TileViolet", "Complete Data Migration",
            "Set up a new laptop from this one. You choose what to move and see a summary before anything starts. Passwords and sign-ins are not copied. Move It must be on both laptops.",
            OpenMigrationIntent, "Complete data migration to another laptop"));
        body.Children.Add(FlowCard("\uE8A5", "TileBlue", "Transfer Some Files",
            "Choose files and folders, then pick a nearby laptop, phone or tablet. No device found? Share them with a local or global link instead.",
            OpenSendPick, "Transfer some files"));
        siStatus = new StackPanel();   // the running link, if any (filled when the page opens)
        body.Children.Add(siStatus);
        var other = new HyperlinkButton { Content = "Choose by device type instead (laptop, phone, link)", HorizontalAlignment = HorizontalAlignment.Center };
        other.Click += (_, _) => { sendFlow = false; ShowPage(TxChoosePage); };
        body.Children.Add(other);
        SendIntentPage = new Grid { Visibility = Visibility.Collapsed };
        SendIntentPage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = body, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(SendIntentPage); Fx.Fade(SendIntentPage);
    }

    StackPanel siStatus = null!;

    void OpenSendIntent() { sendFlow = true; migrationIntent = false; ShowPage(SendIntentPage); }   // ShowPage fills the status

    void RefreshSendIntentStatus()
    {
        siStatus.Children.Clear();
        if (ShareStatusCard(RefreshSendIntentStatus) is { } running) siStatus.Children.Add(running);
    }

    // the existing laptop search and pairing; GoSend then opens the Send page in "Complete migration" mode
    void OpenMigrationIntent()
    {
        sendFlow = true; migrationIntent = true;
        ChooseLink(LinkUse.Send, () => { ShowPage(ScanPage); StartScan(); });
    }

    // called by GoSend: the two actions never mix. A migration goes to "Complete migration"; a file transfer never lands in it.
    void ApplySendIntent()
    {
        if (migrationIntent) { ModeRadio.SelectedIndex = 2; SelectAll_Click(this, new RoutedEventArgs()); }   // one click: everything is already ticked
        else if (sendFlow && ModeRadio.SelectedIndex == 2) ModeRadio.SelectedIndex = 1;
        migrationIntent = false;
    }

    // ---------- SEND: choose the files once ----------
    StackPanel spBody = null!;
    readonly List<string> spPaths = new();
    string spNote = "";

    void BuildSendPickPage()
    {
        spBody = new StackPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 760, Spacing = 16, Margin = new Thickness(12, 8, 12, 28) };
        SendPickPage = new Grid { Visibility = Visibility.Collapsed, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        SendPickPage.DragOver += (_, ev) =>
        {
            if (!ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            ev.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            ev.DragUIOverride.Caption = "Add to the files to send";
        };
        SendPickPage.Drop += async (_, ev) =>
        {
            if (!ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            var def = ev.GetDeferral();
            try { foreach (var si in await ev.DataView.GetStorageItemsAsync()) SpAdd(si.Path); }
            catch { spNote = "Could not read the dropped items."; }
            finally { def.Complete(); }
            if (current == SendPickPage) RenderSendPick();
        };
        var paste = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.V, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        paste.Invoked += async (_, ev) => { if (current != SendPickPage) return; ev.Handled = true; await SpPaste(); };
        SendPickPage.KeyboardAccelerators.Add(paste);
        SendPickPage.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        SendPickPage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = spBody, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(SendPickPage); Fx.Fade(SendPickPage);
    }

    void OpenSendPick() { sendFlow = true; migrationIntent = false; ShowPage(SendPickPage); }   // ShowPage draws it

    void SpAdd(string path)
    {
        if (string.IsNullOrEmpty(path) || spPaths.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        spPaths.Add(path); ShareMeasure(path);
    }

    // Ctrl+V reaches this page from the window too (the page itself may not have the keyboard focus)
    Task SendPickPasteAsync(IReadOnlyList<Windows.Storage.IStorageItem> items)
    {
        foreach (var si in items) SpAdd(si.Path);
        if (current == SendPickPage) RenderSendPick();
        return Task.CompletedTask;
    }

    async Task SpPaste()
    {
        try
        {
            var data = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                foreach (var si in await data.GetStorageItemsAsync()) SpAdd(si.Path);
            else if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap)) SpAdd(await SavePastedPictureAsync(data));   // a copied picture or screenshot
            else spNote = "Copy files, a folder or a picture first, then press Ctrl+V.";
        }
        catch { spNote = "Could not read the clipboard."; }
        if (current == SendPickPage) RenderSendPick();
    }

    async Task SpPick(bool folder)
    {
        try
        {
            if (folder) { var p = Init(new Windows.Storage.Pickers.FolderPicker()); p.FileTypeFilter.Add("*"); var f = await p.PickSingleFolderAsync(); if (f != null) SpAdd(f.Path); }
            else { var p = Init(new Windows.Storage.Pickers.FileOpenPicker()); p.FileTypeFilter.Add("*"); var fs = await p.PickMultipleFilesAsync(); if (fs != null) foreach (var f in fs) SpAdd(f.Path); }
        }
        catch { spNote = "Could not open the file picker."; }
        if (current == SendPickPage) RenderSendPick();
    }

    void RenderSendPick()
    {
        int gone = spPaths.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));   // moved or deleted since they were chosen
        if (gone > 0) spNote = $"{gone:N0} item(s) were moved or deleted and were removed from the list.";
        spBody.Children.Clear(); lsRowSub.Clear(); lsSummaryText = null;

        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(ATb("Transfer some files", "MiTitle", 1, true));
        head.Children.Add(ATb("Choose what to send. Next, Move It looks for nearby laptops and phones by itself. Your original files are never changed or deleted.", "MiBody", 0.85, true));
        spBody.Children.Add(head);
        if (ShareStatusCard(RenderSendPick) is { } running) spBody.Children.Add(running);
        if (spNote != "") { var n = ATb(spNote, "MiCaption", 1, true); n.Foreground = Res("WarnBrush"); spBody.Children.Add(n); spNote = ""; }

        var fc = new StackPanel { Spacing = 12 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(ATb("Selected items", "MiSubhead", 1, false));
        lsSummaryText = new TextBlock { Style = Sty("MiCaption"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lsSummaryText, 1); top.Children.Add(lsSummaryText);
        var clear = ABtn("Clear all", () => { spPaths.Clear(); RenderSendPick(); });
        clear.IsEnabled = spPaths.Count > 0; Grid.SetColumn(clear, 2); top.Children.Add(clear);
        fc.Children.Add(top);
        if (spPaths.Count == 0) fc.Children.Add(ATb("Drop files or folders here, or press Ctrl+V to paste.", "MiSubhead", 0.8, true));
        else
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var path in spPaths.Take(100))
            {
                var p = path;
                list.Children.Add(ShareFileRow(p, () => { spPaths.Remove(p); RenderSendPick(); }));
            }
            if (spPaths.Count > 100) list.Children.Add(ATb($"and {spPaths.Count - 100:N0} more item(s), also included", "MiCaption", 0.8, true));
            fc.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 260, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        var add = new WrapRow { HSpacing = 10, VSpacing = 10 };
        add.Children.Add(ABtn("Add files", async () => await SpPick(false)));
        add.Children.Add(ABtn("Add a folder", async () => await SpPick(true)));
        fc.Children.Add(add);
        fc.Margin = new Thickness(20);
        var box = new Grid { MinHeight = 260 };
        box.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Stroke = new SolidColorBrush(Microsoft.UI.Colors.Gray), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 }, RadiusX = 20, RadiusY = 20 });
        box.Children.Add(fc);
        spBody.Children.Add(box);

        if (spPaths.Count > 0) spBody.Children.Add(ABtn("Find device", SpFind, true));
        ShareRefreshInfo();
    }

    async void SpFind()
    {
        int before = spPaths.Count;
        spPaths.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
        if (spPaths.Count != before || spPaths.Count == 0) { spNote = before != spPaths.Count ? "Some items were moved or deleted and were removed from the list." : ""; RenderSendPick(); return; }
        if (ExBusy()) { await Msg("Move It is busy", "Wait until the current transfer is finished."); return; }
        OpenNearby(spPaths.ToList(), true);   // the search starts as soon as the page opens; the selection stays here for Back
    }

    // ---------- RECEIVE: radar ----------
    StackPanel rrEmpty = null!;
    TextBlock rrTitle = null!, rrNote = null!;
    DeviceRadar rrRadar = null!;   // Controls/DeviceRadar.cs: one circle per device
    CancellationTokenSource? rrCts;
    DispatcherTimer? rrTimer;
    long rrStarted;
    bool rrAskedShown;
    string pfPairedIp = ""; long pfPairedAt;   // set by PhoneFindTookIt: the tapped phone has started pairing

    void BuildRxRadarPage()
    {
        // wide window: the radar on the left, the text and the other ways on the right; narrow window: stacked (FitLayout.TwoColumns)
        var right = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        rrRadar = new DeviceRadar { ActionVerb = "Connect to " };
        rrRadar.DeviceChosen += key => { var d = SessionManager.Shared.Devices.Devices.FirstOrDefault(x => DevKey(x) == key); if (d != null) RxPick(d); };
        rrTitle = ATb("", "MiTitle", 1, true); right.Children.Add(rrTitle);
        right.Children.Add(ATb("Phones and tablets with Move It open, and laptops that are searching for a receiver, appear as circles on the radar. Point at a circle to see its full name, click it to connect. Seeing a device gives it no access to your files.", "MiCaption", 0.85, true));
        rrNote = ATb("", "MiCaption", 1, true); rrNote.Visibility = Visibility.Collapsed; right.Children.Add(rrNote);

        rrEmpty = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        rrEmpty.Children.Add(ATb("No device found yet", "MiSubhead", 1, false));
        rrEmpty.Children.Add(ATb("Put both devices on the same network and allow Move It in Windows Firewall. A sending laptop appears here while its device-search page is open. You can keep waiting, or use one of the ways below.", "MiCaption", 0.85, true));
        right.Children.Add(rrEmpty);

        var other = new StackPanel { Spacing = 10 };
        other.Children.Add(ATb("Other ways to receive", "MiSubhead", 1, false));
        var row = new WrapRow { HSpacing = 10, VSpacing = 10 };
        row.Children.Add(ABtn("Retry scan", StartRxRadar));
        row.Children.Add(ABtn("Pairing code and IP (laptop sender)", () => RxFromLaptop_Click(this, new RoutedEventArgs())));
        // the two QR buttons: a light runs around the capsule border while the link is made, then the QR page opens with the QR already on it
        BusyCapsule? rxLocalCap = null, rxGlobalCap = null;
        rxLocalCap = new BusyCapsule(ABtn("QR code: same Wi-Fi", () => RxLinkQr(rxLocalCap!, false)));
        rxGlobalCap = new BusyCapsule(ABtn("QR code: any network", () => RxLinkQr(rxGlobalCap!, true))); rxGlobalCap.Btn.IsEnabled = QuickTunnel.Available;
        rxLinkCaps = new[] { rxLocalCap, rxGlobalCap };
        row.Children.Add(rxLocalCap); row.Children.Add(rxGlobalCap);
        row.Children.Add(ABtn("More ways to receive", () => ShowPage(RxChoosePage)));
        other.Children.Add(row);
        other.Children.Add(ATb("QR code: same Wi-Fi: for a phone on the same Wi-Fi as this laptop. QR code: any network: works from anywhere, through a secure tunnel; this laptop must stay on and online. Every incoming batch from the any-network QR needs your Accept.", "MiCaption", 0.8, true));
        right.Children.Add(ShareCard(other));
        var body = FitLayout.TwoColumns(rrRadar, right, 900, 5, 6, 28);
        body.MaxWidth = 1100; body.HorizontalAlignment = HorizontalAlignment.Center; body.Margin = new Thickness(12, 8, 12, 28);

        RxRadarPage = new Grid { Visibility = Visibility.Collapsed };
        RxRadarPage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = body, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(RxRadarPage); Fx.Fade(RxRadarPage);
    }

    // the old direct start (this laptop only waits for a laptop) is kept when "Receive from my phone or tablet" is off in Settings
    void OpenReceiveRadar()
    {
        if (!cfg.MobileShare) { ChooseLink(LinkUse.ReceiveLaptop, () => StartReceiving(false)); return; }
        ResetLink();   // search on the normal network; cable stays under "More ways to receive"
        rxFlow = true;
        ShowPage(RxRadarPage);   // starts the scan
    }

    // "Local / Global link + QR code" on the Receive radar: stay here with a running light on the button until the link and QR are ready, then open the QR page
    BusyCapsule[] rxLinkCaps = Array.Empty<BusyCapsule>();
    Action? rxPending;     // runs once the QR is on the Receive page (or the start failed)
    bool rxDefer;          // StartReceiving: do not open the Receive page yet

    void RxLinkQr(BusyCapsule cap, bool global)
    {
        if (rxPending != null || rxLinkCaps.Any(c => c.Busy)) return;
        if (global && !QuickTunnel.Available) return;
        cap.Start();
        rxPending = () =>
        {
            foreach (var c in rxLinkCaps) c.Stop();
            if (current == RxRadarPage) ShowPage(RxPage);
            else if (current != RxPage) StopAll();   // the person left while the link was being made: do not leave a hidden receiver running
        };
        var mine = rxPending;
        rxDefer = true;
        rxAnywhere = global;
        // let the button's light start drawing first; the start-up work below can block the UI thread for a moment
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (rxPending != mine) return;   // Back / Retry was pressed in the meantime: nothing is started
            ApplyLink(LinkUse.ReceivePhone, null);
            StartReceiving(true);
        });
    }

    // Back (or Retry) while a link is still being made: stop everything now, so nothing keeps running or shows up again later
    void RxCancelLink()
    {
        bool had = rxPending != null || rxDefer;
        rxPending = null; rxDefer = false;
        foreach (var c in rxLinkCaps) c.Stop();
        if (had) { StopAll(); RxSessionCancel(); }
    }

    void FinishRxPending() { var a = rxPending; rxPending = null; a?.Invoke(); }

    void RxGlobalLink()
    {
        if (!QuickTunnel.Available) return;
        rxAnywhere = true;
        ApplyLink(LinkUse.ReceivePhone, null);
        StartReceiving(true);
    }

    void StartRxRadar()
    {
        if (rxPending != null) { rxPending = null; rxDefer = false; foreach (var c in rxLinkCaps) c.Stop(); StopAll(); }
        StopRxRadar();
        var registry = SessionManager.Shared.Devices;
        registry.Clear();
        rrNote.Visibility = Visibility.Collapsed;
        rrCts = new CancellationTokenSource(); var stop = rrCts.Token;
        rrStarted = Environment.TickCount64;
        rrRadar.DeviceLabel = DeviceName; rrRadar.Update(Array.Empty<RadarDevice>()); rrRadar.Start();
        _ = registry.ScanAsync(new IDiscoverySource[] { new PhoneAppSource(), new LaptopSenderSource() }, stop, (channel, ex) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (stop.IsCancellationRequested) return;
                rrNote.Text = (channel == DiscoveryChannel.LaptopSender ? "Laptop search problem: " : "Phone search problem: ") + Plain.Why(ex);
                rrNote.Visibility = Visibility.Visible;
            }));
        rrTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        rrTimer.Tick -= RxRadarTick; rrTimer.Tick += RxRadarTick; rrTimer.Start();
        RenderRxRadar();
    }

    void StopRxRadar()
    {
        rrTimer?.Stop();
        rrCts?.Cancel(); rrCts = null;
        rrRadar?.Stop();
    }

    void RxRadarTick(object? o, object? e)
    {
        if (current != RxRadarPage) { StopRxRadar(); return; }
        if (rrAskedShown && Environment.TickCount64 - pfTapAt >= 60000) { rrAskedShown = false; RenderRxRadar(); return; }   // "Asked" ends after the 60 s the pairing request is allowed
        RxRadarEmptyState(rrRadar.Count);
    }

    void RxRadarEmptyState(int count)
    {
        bool long_ = Environment.TickCount64 - rrStarted >= 8000;
        rrEmpty.Visibility = count == 0 && long_ ? Visibility.Visible : Visibility.Collapsed;
        rrTitle.Text = count > 0 ? $"{count} device{(count == 1 ? "" : "s")} found. Tap one" : long_ ? "Still searching…" : "Searching for nearby devices…";
    }

    void RenderRxRadar()
    {
        var found = SessionManager.Shared.Devices.Devices.Where(d => d.Channel is DiscoveryChannel.PhoneApp or DiscoveryChannel.LaptopSender).ToList();
        rrRadar.Update(found.Select(d => new RadarDevice(DevKey(d), d.Name, d.Platform == DevicePlatform.Windows,
            (d.Platform == DevicePlatform.Windows ? "Windows laptop" : "Android phone or tablet") + "  •  " + d.Address + "\n" + RxDeviceState(d))).ToList());
        RxRadarEmptyState(found.Count);
    }

    static string DevKey(DiscoveredDevice d) => d.Channel + "|" + d.Address;   // a device keeps its circle while its channel and address stay the same

    // what the session record and the call state say about one listed device
    string RxDeviceState(DiscoveredDevice d)
    {
        bool laptop = d.Platform == DevicePlatform.Windows;
        var last = SessionManager.Shared.Sessions.LastOrDefault(s => s.Incoming && s.Device.Channel == d.Channel && s.Device.Address == d.Address);
        string? fromSession = last?.Now.State switch
        {
            SessionState.Transferring => "Receiving from it…",
            SessionState.AwaitingApproval => "Waiting for your answer",
            SessionState.Connected => "Connected. Waiting for the files",
            SessionState.Completed => "Last transfer completed",
            SessionState.Cancelled => "Last transfer cancelled",
            SessionState.Failed => "Last transfer failed",
            _ => null,
        };
        if (fromSession != null) return fromSession;
        bool connecting = pfPairedIp == d.Address && Environment.TickCount64 - pfPairedAt < 60000;
        bool asked = !connecting && pfAsked == d.Name && pfTapIp == d.Address && Environment.TickCount64 - pfTapAt < 60000;
        if (asked) rrAskedShown = true;
        if (connecting) return "Connecting. Pairing has started…";
        if (asked) return "Asked. Choose what to do on the phone…";
        if (last?.Now.State is SessionState.Pairing) return laptop ? "Ready. Waiting for the sender to enter your code" : "Asked. Choose what to do on the phone…";
        return laptop ? "Is searching for a receiver. Tap to show your pairing code" : "Move It is open on it. Tap to connect";
    }

    void RxPick(DiscoveredDevice d)
    {
        if (Sending || rxReceiving || dialogOpen) return;
        if (d.Channel == DiscoveryChannel.LaptopSender) { RxOpenIncoming(d); RxFromLaptop_Click(this, new RoutedEventArgs()); }   // the normal Receive screen with its 6-digit code
        else RxCallPhone(d);
    }

    // ---------- the record of a transfer coming in (Core/TransferSession.cs, Incoming = true) ----------
    // It follows the existing receive code and changes nothing in it: tap -> Pairing, pairing seen -> Connected, the sender's question
    // (AskReceiveAsync) -> AwaitingApproval -> Allowed / Denied, progress -> Transferring, the final event -> Completed / Cancelled / Failed.
    TransferSession? rxSession;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? rxSessTimer;

    TransferSession RxOpenIncoming(DiscoveredDevice d)
    {
        RxSessionCancel();   // an earlier tap that never connected ends here
        var s = SessionManager.Shared.Open(d, true);
        s.Select(); s.BeginPairing();
        rxSession = s;
        rxSessTimer?.Stop();
        rxSessTimer = DispatcherQueue.CreateTimer();
        rxSessTimer.Interval = TimeSpan.FromSeconds(60); rxSessTimer.IsRepeating = false;
        rxSessTimer.Tick += (_, _) => { if (s.Now.State == SessionState.Pairing && d.Channel == DiscoveryChannel.PhoneApp) s.Fail(SessionErrorKind.Disconnected, "The phone did not start pairing in time."); };
        rxSessTimer.Start();
        return s;
    }

    // the person left without anything arriving (Home, Back): nothing stays "in progress"
    void RxSessionCancel()
    {
        var s = rxSession; rxSession = null;
        rxSessTimer?.Stop();
        s?.Cancel();   // no effect on a session that already ended
    }

    // pairing seen from PhoneFindTookIt (worker thread)
    void RxSessionPaired(string ip)
    {
        var s = rxSession;
        if (s != null && s.Device.Address == ip) s.Connected();
    }

    // called from background threads (OnRxProg)
    void RxSessionProgress(Prog p)
    {
        var s = rxSession; if (s == null) return;
        if (s.Now.State is SessionState.Selected or SessionState.Pairing) s.Connected();
        s.Report(p);
    }

    // AskReceiveAsync: this laptop asks the person; the record follows the answer
    void RxSessionAsk(Task<bool> answer)
    {
        var s = rxSession; if (s == null) return;
        if (s.Now.State is SessionState.Selected or SessionState.Pairing) s.Connected();
        s.AwaitApproval();
        _ = answer.ContinueWith(t => { if (t.IsCompletedSuccessfully) s.Decide(t.Result); else s.Fail(SessionErrorKind.Other, "The question could not be shown."); }, TaskScheduler.Default);
    }

    void RxSessionFinish(RxEvent ev)
    {
        var s = rxSession; if (s == null) return;
        rxSession = null; rxSessTimer?.Stop();
        switch (ev.State)
        {
            case RxState.Complete: s.Complete(); break;
            case RxState.Cancelled: s.Cancel(); break;
            case RxState.Disconnected: s.Fail(SessionErrorKind.Disconnected, ev.Message); break;
            default: s.Fail(SessionErrorKind.Other, ev.Message); break;
        }
    }

    // the same call as PhoneFindUi.cs: the phone then asks "Complete data migration or share some files?" and starts the normal pairing.
    // That one pairing request from this phone is let through without a second Allow question (PhoneFindTookIt, 60 s, matched by IP).
    void RxCallPhone(DiscoveredDevice d)
    {
        if (Sending || rxReceiving || dialogOpen) return;
        try
        {
            ApplyLink(LinkUse.ReceivePhone, null);   // wireless: the address the phone is told to use
            using var udp = new UdpClient();
            var msg = Encoding.UTF8.GetBytes("MOVEIT-CALL:" + WebShare.Port + ":" + DeviceName.Replace(":", " "));
            udp.Send(msg, msg.Length, new IPEndPoint(IPAddress.Parse(d.Address), PhoneAppProtocol.Port));
            pfAsked = d.Name; pfTapIp = d.Address; pfTapAt = Environment.TickCount64; rrAskedShown = true;
            RxOpenIncoming(d);
            rrNote.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            rrNote.Text = "Could not reach " + d.Name + ": " + Plain.Why(ex);
            rrNote.Visibility = Visibility.Visible;
        }
        RenderRxRadar();
    }
}
