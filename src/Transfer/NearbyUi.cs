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
    StackPanel nbList = null!, nbEmpty = null!;
    TextBlock nbTitle = null!, nbNote = null!;
    Radar nbRadar = null!;
    CancellationTokenSource? nbCts;
    DispatcherTimer? nbTimer;
    long nbStarted;
    IReadOnlyList<string>? nearbyPaths;   // a selection that came with the person (Explorer panel); null = files are chosen on the next page
    PhoneFound? phoneTarget;              // the phone picked here: the PC to Phone page offers it first

    void BuildNearbyPage()
    {
        var body = new StackPanel { MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 14, Margin = new Thickness(12, 8, 12, 28) };
        nbRadar = new Radar();
        body.Children.Add(new Viewbox { Width = 230, Height = 230, Child = nbRadar, HorizontalAlignment = HorizontalAlignment.Center });
        nbTitle = Centered("", "MiTitle"); body.Children.Add(nbTitle);
        body.Children.Add(Centered("Laptop: open Move It and tap Receive, then Pairing code. Phone or tablet: open Move It and tap PC to Phone.", "MiCaption"));
        body.Children.Add(Centered("While this page is open, laptops on their Receive screen can see that this laptop is searching (its name only).", "MiCaption"));
        nbNote = Centered("", "MiCaption"); nbNote.Visibility = Visibility.Collapsed; body.Children.Add(nbNote);
        nbList = new StackPanel { Spacing = 10 }; body.Children.Add(nbList);

        nbEmpty = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        nbEmpty.Children.Add(ATb("No device found yet", "MiSubhead", 1, false));
        nbEmpty.Children.Add(ATb("Put both devices on the same network and allow Move It in Windows Firewall. You can keep waiting, or use one of the ways below.", "MiCaption", 0.85, true));
        body.Children.Add(nbEmpty);

        var other = new StackPanel { Spacing = 10 };
        other.Children.Add(ATb("Other ways to connect", "MiSubhead", 1, false));
        var row = new WrapRow { HSpacing = 10, VSpacing = 10 };
        row.Children.Add(ABtn("Retry scan", StartNearby));
        row.Children.Add(ABtn("Laptop code or IP", () => { if (NearbyUseSelection()) Manual_Click(this, new RoutedEventArgs()); }));
        row.Children.Add(ABtn("Phone address", () => NearbyPhone(null)));
        row.Children.Add(ABtn("Use a cable (laptop)", () => { if (NearbyUseSelection()) TxToLaptop_Click(this, new RoutedEventArgs()); }));
        row.Children.Add(ABtn("Local link + QR code", () => NearbyLink(ShareRoute.LocalLink)));
        var global = ABtn("Global link + QR code", () => NearbyLink(ShareRoute.GlobalLink)); global.IsEnabled = QuickTunnel.Available;
        row.Children.Add(global);
        other.Children.Add(row);
        body.Children.Add(ShareCard(other));

        NearbyPage = new Grid { Visibility = Visibility.Collapsed };
        NearbyPage.Children.Add(new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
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
        var registry = SessionManager.Shared.Devices;
        registry.Clear();
        nbNote.Visibility = Visibility.Collapsed;
        nbCts = new CancellationTokenSource(); var stop = nbCts.Token;
        nbStarted = Environment.TickCount64;
        nbRadar.DeviceLabel = DeviceName; nbRadar.Start();
        _ = SenderBeacon.Announce(() => DeviceName, stop);   // lets a laptop on its Receive radar list this one; stops with this search
        _ = registry.ScanAsync(new IDiscoverySource[] { new LaptopReceiverSource(), new PhoneReceiverSource() }, stop, (channel, ex) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (stop.IsCancellationRequested) return;
                nbNote.Text = (channel == DiscoveryChannel.LaptopReceiver ? "Laptop search problem: " : "Phone search problem: ") + ex.Message;
                nbNote.Visibility = Visibility.Visible;
            }));
        nbTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        nbTimer.Tick -= NearbyTick; nbTimer.Tick += NearbyTick; nbTimer.Start();
        RenderNearby();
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
        NearbyEmptyState(nbList.Children.Count);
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
        nbList.Children.Clear();
        foreach (var device in found)
        {
            var d = device;
            bool laptop = d.Platform == DevicePlatform.Windows;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            row.Children.Add(ATile(laptop ? "\uE7F8" : "\uE8EA", laptop ? "TileBlue" : "TileGreen", 44));
            var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(ATb(d.Name, "MiSubhead", 1, false));
            tx.Children.Add(ATb((laptop ? "Windows laptop" : "Android phone or tablet") + "  •  " + d.Address, "MiCaption", 0.75, false));
            tx.Children.Add(ATb(NearbyState(d), "MiCaption", 0.85, false));
            row.Children.Add(tx);
            var b = new Button { Style = Sty("CardButton"), Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AName(b, "Send to " + d.Name);
            b.Click += (_, _) => NearbyPick(d);
            nbList.Children.Add(b);
        }
        NearbyEmptyState(found.Count);
    }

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

    void NearbyLink(ShareRoute route)
    {
        if (lsStarting) return;
        if (nearbyPaths == null || (lshare != null && !lshare.Stopped)) TxShareLink_Click(this, new RoutedEventArgs());
        else OpenLinkWith(nearbyPaths, route);
    }
}
