using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// One radar for sending: laptops on their Receive screen and phones waiting to receive, in one list.
// The scans are the existing ones (Core/DiscoverySources.cs) and picking a device opens the existing flow:
// laptop = pairing code, then the Send page; phone = the PC to Phone page with its 4-digit code.
// Being listed gives a device nothing: the receiving side still has to accept.
public sealed partial class MainWindow
{
    Grid NearbyPage = null!;
    StackPanel nbEmpty = null!;
    TextBlock nbTitle = null!, nbNote = null!;
    DeviceRadar nbRadar = null!;   // Controls/DeviceRadar.cs: one circle per device
    CancellationTokenSource? nbCts;
    DispatcherTimer? nbTimer;
    long nbStarted;
    IReadOnlyList<string>? nearbyPaths;   // a selection that came with the person (Explorer panel); null = files are chosen on the next page
    PhoneFound? phoneTarget;              // the phone picked here: the PC to Phone page offers it first
    TextBlock nbSel = null!; Border nbSelChip = null!;   // "what is being sent" chip above the device list

    void BuildNearbyPage()
    {
        // wide window: the radar on the left, the text and the other ways on the right; narrow window: stacked (FitLayout.TwoColumns)
        var right = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        nbRadar = new DeviceRadar { ActionVerb = "Send to " };
        nbRadar.DeviceChosen += key => { var d = SessionManager.Shared.Devices.Devices.FirstOrDefault(x => NbKey(x) == key); if (d != null) NearbyPick(d); };
        right.Children.Add(ATb("Choose a device", "MiTitle", 1, true));
        nbSel = new TextBlock { Style = Sty("MiCaption"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var nbSelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nbSelRow.Children.Add(new FontIcon { Glyph = "\uE8A5", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        nbSelRow.Children.Add(nbSel);
        nbSelChip = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(24, 128, 128, 128)), Child = nbSelRow };
        right.Children.Add(nbSelChip);
        nbTitle = ATb("", "MiSubhead", 1, true); right.Children.Add(nbTitle);   // the live status: searching, N devices found
        right.Children.Add(ATb("Laptop: open Move It and tap Receive, then Pairing code. Phone or tablet: open Move It and tap PC to Phone. Point at a circle to see the full name, click it to send.", "MiCaption", 0.85, true));
        right.Children.Add(ATb("While this page is open, laptops on their Receive screen can see that this laptop is searching (its name only).", "MiCaption", 0.85, true));
        nbNote = ATb("", "MiCaption", 1, true); nbNote.Visibility = Visibility.Collapsed; right.Children.Add(nbNote);

        nbEmpty = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        nbEmpty.Children.Add(ATb("No device found yet", "MiSubhead", 1, false));
        nbEmpty.Children.Add(ATb("Put both devices on the same network and allow Move It in Windows Firewall. You can keep waiting, or use one of the ways below.", "MiCaption", 0.85, true));
        right.Children.Add(nbEmpty);

        var other = new StackPanel { Spacing = 10 };
        other.Children.Add(ATb("Other ways to connect", "MiSubhead", 1, false));
        var row = new WrapRow { HSpacing = 10, VSpacing = 10 };
        row.Children.Add(ABtn("Retry scan", StartNearby));
        row.Children.Add(ABtn("Laptop code or IP", () => { if (NearbyUseSelection()) Manual_Click(this, new RoutedEventArgs()); }));
        row.Children.Add(ABtn("Phone address", () => NearbyPhone(null)));
        row.Children.Add(ABtn("Use a cable (laptop)", () => { if (NearbyUseSelection()) TxToLaptop_Click(this, new RoutedEventArgs()); }));
        // the two QR buttons: a light runs around the capsule border while the link is made, then the live page opens with the QR already on it
        BusyCapsule? nbLocalCap = null, nbGlobalCap = null;
        nbLocalCap = new BusyCapsule(ABtn("QR code: same Wi-Fi", () => NearbyLink(ShareRoute.LocalLink, nbLocalCap!)));
        nbGlobalCap = new BusyCapsule(ABtn("QR code: any network", () => NearbyLink(ShareRoute.GlobalLink, nbGlobalCap!))); nbGlobalCap.Btn.IsEnabled = QuickTunnel.Available;
        nbLinkCaps = new[] { nbLocalCap, nbGlobalCap };
        row.Children.Add(nbLocalCap); row.Children.Add(nbGlobalCap);
        other.Children.Add(row);
        right.Children.Add(ShareCard(other));
        var body = FitLayout.TwoColumns(nbRadar, right, 900, 5, 6, 28);
        body.MaxWidth = 1100; body.HorizontalAlignment = HorizontalAlignment.Center; body.Margin = new Thickness(12, 8, 12, 28);

        NearbyPage = new Grid { Visibility = Visibility.Collapsed };
        NearbyPage.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = body, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(NearbyPage); Fx.Fade(NearbyPage);
        SessionManager.Shared.Devices.Changed += () => DispatcherQueue.TryEnqueue(() => { if (current == NearbyPage) RenderNearby(); });
    }

    void OpenNearby(IReadOnlyList<string>? paths, bool fromPick = false)
    {
        nearbyPaths = paths; nearbyFromPick = fromPick;
        ResetLink();   // search on the normal network; the cable has its own button
        ShowPage(NearbyPage);
    }

    void TxNearby_Click(object s, RoutedEventArgs e) => OpenNearby(null);

    void StartNearby()
    {
        StopNearby();
        NearbyShowSelection();
        var registry = SessionManager.Shared.Devices;
        registry.Clear();
        nbNote.Visibility = Visibility.Collapsed;
        nbCts = new CancellationTokenSource(); var stop = nbCts.Token;
        nbStarted = Environment.TickCount64;
        nbRadar.DeviceLabel = DeviceName; nbRadar.Update(Array.Empty<RadarDevice>()); nbRadar.Start();
        _ = SenderBeacon.Announce(() => DeviceName, stop);   // lets a laptop on its Receive radar list this one; stops with this search
        _ = registry.ScanAsync(new IDiscoverySource[] { new LaptopReceiverSource(), new PhoneReceiverSource() }, stop, (channel, ex) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (stop.IsCancellationRequested) return;
                nbNote.Text = (channel == DiscoveryChannel.LaptopReceiver ? "Laptop search problem: " : "Phone search problem: ") + Plain.Why(ex);
                nbNote.Visibility = Visibility.Visible;
            }));
        nbTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        nbTimer.Tick -= NearbyTick; nbTimer.Tick += NearbyTick; nbTimer.Start();
        RenderNearby();
    }

    // the files that go with the person to the device search: how many and how big (sizes come from the counting that ran on the Send Files page; nothing is estimated)
    void NearbyShowSelection()
    {
        var paths = nearbyPaths;
        if (paths == null || paths.Count == 0) { nbSelChip.Visibility = Visibility.Collapsed; return; }
        long total = 0; int files = 0; bool pending = false;
        foreach (var p in paths) { if (lsInfo.TryGetValue(p, out var i)) { total += i.Size; files += i.Count; } else pending = true; }
        nbSel.Text = $"Sending {paths.Count:N0} item{(paths.Count == 1 ? "" : "s")}, {files:N0} file{(files == 1 ? "" : "s")}, {Fmt(total)}" + (pending ? " …" : "");
        nbSelChip.Visibility = Visibility.Visible;
    }

    void StopNearby()
    {
        nbTimer?.Stop();
        nbCts?.Cancel(); nbCts = null;
        nbRadar?.Stop();
    }

    void NearbyTick(object? o, object? e)
    {
        if (current != NearbyPage) { StopNearby(); return; }
        NearbyEmptyState(nbRadar.Count);
    }

    void NearbyEmptyState(int count)
    {
        bool long_ = Environment.TickCount64 - nbStarted >= 8000;
        nbEmpty.Visibility = count == 0 && long_ ? Visibility.Visible : Visibility.Collapsed;
        nbTitle.Text = count > 0 ? $"{count} device{(count == 1 ? "" : "s")} found. Tap one" : long_ ? "Still searching…" : "Searching for nearby devices…";
    }

    void RenderNearby()
    {
        var found = SessionManager.Shared.Devices.Devices.Where(d => d.Channel is DiscoveryChannel.LaptopReceiver or DiscoveryChannel.PhoneReceiver).ToList();
        nbRadar.Update(found.Select(d => new RadarDevice(NbKey(d), d.Name, d.Platform == DevicePlatform.Windows,
            (d.Platform == DevicePlatform.Windows ? "Windows laptop" : "Android phone or tablet") + "  •  " + d.Address + "\n" + NearbyState(d))).ToList());
        NearbyEmptyState(found.Count);
    }

    static string NbKey(DiscoveredDevice d) => d.Channel + "|" + d.Address;

    static string NearbyState(DiscoveredDevice d)
    {
        var last = SessionManager.Shared.Sessions.LastOrDefault(s => !s.Incoming && s.Device.Channel == d.Channel && s.Device.Address == d.Address);
        return last?.Now.State switch
        {
            SessionState.Completed => "Last transfer completed",
            SessionState.Cancelled => "Last transfer cancelled",
            SessionState.Failed => "Last transfer failed",
            _ => d.Channel == DiscoveryChannel.LaptopReceiver ? "Ready. Needs the 6-digit code shown on it" : "Waiting to receive. Check the code on the next page",
        };
    }

    // puts a selection that came with the person into the laptop Send list
    bool NearbyUseSelection()
    {
        if (Sending || dialogOpen) return false;
        if (nearbyPaths != null)
        {
            ModeRadio.SelectedIndex = 1;   // several files and folders
            items.Clear();
            foreach (var p in nearbyPaths) if (File.Exists(p) || Directory.Exists(p)) AddItem(p, Directory.Exists(p));
            RefreshItemsUi();
        }
        return true;
    }

    void NearbyPick(DiscoveredDevice d)
    {
        if (d.Channel == DiscoveryChannel.PhoneReceiver) NearbyPhone(new PhoneFound(d.Name, d.Address, d.Port));
        else if (NearbyUseSelection()) ChooseTarget(d.Address, d.Name);
    }

    void NearbyPhone(PhoneFound? phone)
    {
        if (Sending || dialogOpen) return;
        phoneTarget = phone;
        if (nearbyPaths != null) { sharedPaths.Clear(); sharedPaths.AddRange(nearbyPaths); }   // the PC to Phone page takes these
        PhoneSend_Click(this, new RoutedEventArgs());
    }

    BusyCapsule[] nbLinkCaps = Array.Empty<BusyCapsule>();

    // files already chosen: make the link right here (the light runs on the button) and open the live page when the QR is ready.
    // No files chosen yet, or a link is already running: the normal share page opens, as before.
    void NearbyLink(ShareRoute route, BusyCapsule cap)
    {
        if (lsStarting || nbLinkCaps.Any(c => c.Busy)) return;
        if (nearbyPaths == null || (lshare != null && !lshare.Stopped)) { TxShareLink_Click(this, new RoutedEventArgs()); return; }
        lsPicked.Clear(); lsInfo.Clear();
        foreach (var p in nearbyPaths) ShareAdd(p);
        lsRoute = route; lsNote = "";
        cap.Start();
        lsQuick = ok =>
        {
            foreach (var c in nbLinkCaps) c.Stop();
            if (!ok) return;
            if (current == NearbyPage) ShowPage(SharePage);
            else if (current != SharePage) ShareStop();   // the person left while the link was being made
        };
        // let the button's light start drawing first; the start-up work can block the UI thread for a moment
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShareBegin(route == ShareRoute.LocalLink));
    }
}
