using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Owner's side of a running link (added to the live screen of ShareLinkUi.cs): server status and real counts, the shared files,
// "New link" (revoke the old one without closing the server) and the network choice for a local link.
public sealed partial class MainWindow
{
    TextBlock? lsDashNow, lsDashTotals, lsDashBlocked;
    System.Net.IPAddress? lsLanChoice;   // the network the person picked for local links; null = the best one
    string lsLanName = "";               // the network of the running local link

    UIElement ShareDashCard(LinkShare s)
    {
        var c = new StackPanel { Spacing = 6 };
        c.Children.Add(ATb(lsLocal ? "Local server" : "Global server", "MiSubhead", 1, false));
        if (lsLocal && lsLanName != "") c.Children.Add(ATb("Network: " + lsLanName, "MiCaption", 0.85, true));
        c.Children.Add(ATb($"Link ends {s.ExpiresUtc.ToLocalTime():g}", "MiCaption", 0.85, true));
        lsDashNow = ATb("", "MiBody", 1, true); c.Children.Add(lsDashNow);
        Polite(lsDashNow);   // a screen reader says when a download starts or ends
        lsDashTotals = ATb("", "MiCaption", 0.85, true); c.Children.Add(lsDashTotals);
        lsDashBlocked = ATb("", "MiCaption", 0.75, true); c.Children.Add(lsDashBlocked);
        c.Children.Add(ATb($"Limits: {LinkShare.MaxParallel} downloads at once ({LinkShare.MaxPerClient} per visitor), {LinkShare.MaxFiles:N0} files per link. Move It sets no size limit per file; what can be sent depends on disk space, the network{(lsLocal ? "" : ", the tunnel provider")} and this laptop staying on.", "MiCaption", 0.7, true));
        lsDashTunnel = null;
        if (!lsLocal)
        {
            // global link: the tunnel state is real (QuickTunnel.State), and the limits are said plainly
            lsDashTunnel = ATb(ShareTunnelStatus(), "MiCaption", 0.85, true); c.Children.Add(lsDashTunnel);
            c.Children.Add(ATb(GlobalHonestNote, "MiCaption", 0.7, true));
        }
        var renew = ABtn("New link (revoke the old one)", ShareRenew);
        renew.Margin = new Thickness(0, 6, 0, 0); c.Children.Add(renew);
        ShareDashTick(s);
        return ShareCard(c);
    }

    void ShareDashTick(LinkShare s)
    {
        if (lsDashNow == null || lsDashTotals == null) return;
        var t = s.Stats();
        if (lsDashTunnel != null) lsDashTunnel.Text = ShareTunnelStatus();
        if (lsDashBlocked != null) { var b = s.Blocked(); lsDashBlocked.Text = $"Refused: {b.WrongLinks:N0} wrong link address(es)  •  {b.WrongPasswords:N0} wrong password(s)  •  {b.RateLimited:N0} request(s) paused for too many tries"; }
        SayIfChanged(lsDashNow, $"Downloading now: {t.Active}  •  Visitors in the last 2 minutes: {t.Visitors}");
        lsDashTotals.Text = $"Completed: {t.Completed}  •  Failed or interrupted: {t.Failed}  •  Sent so far: {Fmt(t.Sent)}";
    }

    UIElement ShareItemsCard(LinkShare s)
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var it in s.Items.Take(100)) list.Children.Add(ATb($"{it.Rel}  ({Fmt(it.Size)})", "MiCaption", 0.9, true));
        if (s.Items.Count > 100) list.Children.Add(ATb($"and {s.Items.Count - 100:N0} more file(s)", "MiCaption", 0.7, true));
        var c = new StackPanel { Spacing = 8 };
        c.Children.Add(ATb("Shared files (only these can be downloaded)", "MiSubhead", 1, true));
        c.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 300, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return ShareCard(c);
    }

    // The running link on pages outside its own screen (Explorer panel, Send): what is running, when it ends, and the two actions that matter.
    // null when nothing runs. The card follows the link while it is on screen (opening, running, expired). "refresh" redraws the calling page
    // after Stop, and also when the link was closed or replaced from somewhere else (tray, notification, end of its time).
    UIElement? ShareStatusCard(Action refresh)
    {
        var s = lshare;
        if (s == null || s.Stopped) return null;
        var c = new StackPanel { Spacing = 8 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(dot);
        var title = ATb("", "MiSubhead", 1, false); Polite(title);
        head.Children.Add(title);
        c.Children.Add(head);
        var info = ATb("", "MiCaption", 0.85, true); c.Children.Add(info);
        var row = new WrapRow { HSpacing = 10, VSpacing = 10 };
        row.Children.Add(ABtn("Open dashboard", () => { exReturn = false; TxShareLink_Click(this, new RoutedEventArgs()); }, true));
        row.Children.Add(RedButton("Stop sharing", () => { ShareClose("You stopped sharing. The link no longer works."); refresh(); }));
        c.Children.Add(row);
        var card = ShareCard(c);

        void Update()
        {
            bool ended = s.IsExpired, lost = !lsLocal && lsTunnelLost, opening = !lsLocal && !lost && lsUrl == "";
            dot.Fill = Res(ended || lost || opening ? "WarnBrush" : "OkBrush");
            SayIfChanged(title, ended ? "A link has expired. The server closes shortly" : lost ? "The internet link stopped. Open the dashboard to reconnect" : opening ? "Opening a secure link…" : lsLocal ? "Local sharing is running" : "Global sharing is running");
            var text = $"{s.Items.Count:N0} file(s)  •  " + (ended ? "no new downloads" : $"link ends {s.ExpiresUtc.ToLocalTime():g}") + (s.HasPassword ? "  •  password on" : "  •  no password");
            if (info.Text != text) info.Text = text;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (!card.IsLoaded) { timer.Stop(); return; }
            if (!OnScreen(card)) return;   // a hidden page is drawn again when it is opened
            if (lshare != s || s.Stopped) { timer.Stop(); refresh(); return; }
            Update();
        };
        card.Loaded += (_, _) => timer.Start();
        card.Unloaded += (_, _) => { if (!card.IsLoaded) timer.Stop(); };
        Update();
        return card;
    }

    static bool OnScreen(DependencyObject? d)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    static void Polite(TextBlock t) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(t, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

    // WinUI does not announce a live region by itself: the event has to be raised when the text changes
    static void SayIfChanged(TextBlock t, string text)
    {
        if (t.Text == text) return;
        t.Text = text;
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(t)?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    async void ShareRenew()
    {
        var s = lshare; var tun = ltunnel;
        if (s == null || s.Stopped || s.IsExpired) return;
        if (!lsLocal && (tun == null || tun.Url == "")) return;   // a global link can be renewed only while its tunnel is up
        if (!await Confirm("Make a new link?", "The old link and QR code stop working at once and running downloads are cut. Give people the new link.", "Make new link", "Keep this one")) return;
        if (lshare != s || s.Stopped || s.IsExpired || (!lsLocal && ltunnel != tun)) return;
        s.RenewLink();
        if (lsLocal) { lsUrl = s.LanUrl; lsDirect = s.LanUrl; }
        else ShareApplyTunnelUrl(s, tun!.Url);   // same tunnel address, new secret in the path
        await LoadShareQr();
        if (lshare == s && current == SharePage) RenderShareLive();
    }

    // shown on the file page only when this laptop is on more than one local network
    async void ShareFillNetworks(StackPanel box)
    {
        try
        {
            var cards = await Task.Run(() => LanRelay.Candidates());
            if (cards.Count < 2) return;
            var combo = new ComboBox { Header = "Network for a local link", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var card in cards) combo.Items.Add($"{card.Label}  •  {card.Local}");
            int chosen = cards.FindIndex(x => x.Local.Equals(lsLanChoice));
            combo.SelectedIndex = chosen < 0 ? 0 : chosen;
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) lsLanChoice = cards[combo.SelectedIndex].Local; };
            box.Children.Add(combo);
        }
        catch { }   // the best network is used
    }
}
