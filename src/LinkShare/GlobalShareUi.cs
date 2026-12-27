using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Phase 7: GLOBAL browser sharing (a visitor opens an https link in a browser). It is the same LinkShare server as the local link,
// with the public tunnel (QuickTunnel.cs) in front of it. This file holds what belongs to the tunnel only: starting it, what happens when it
// is lost, reconnecting, and the honest status text. It is NOT device-to-device transfer (that is Nearby / Send, which has its own sessions).
//
// Security boundary, as it really is: visitor <-https-> Cloudflare <-tunnel (cloudflared)-> this laptop (127.0.0.1, plain http inside the laptop).
// Cloudflare carries (and technically can see) the traffic; nothing is stored in a cloud; the link works only while this laptop is on, online and Move It runs.
// Read through for errors, NOT yet compiled (WinUI builds only on Windows) and NOT yet tested over a real tunnel: do the two-device tunnel QA before release.
public sealed partial class MainWindow
{
    bool lsTunnelLost;          // the tunnel of the running global link ended: the public address is dead, the server is still up
    string lsTunnelWhy = "";
    TextBlock? lsDashTunnel;    // status line of the dashboard card (global link)

    public const string GlobalHonestNote = "This laptop must stay on, online and Move It must keep running. Cloudflare carries the traffic through a tunnel; nothing is stored in a cloud, and Cloudflare's own limits can apply.";

    // the public address is known (or changed): both forms of the link follow it
    void ShareApplyTunnelUrl(LinkShare s, string tunnelUrl)
    {
        lsDirect = LinkShare.DirectLink(tunnelUrl, s.Token);
        lsUrl = LinkShare.ShortLink(LinkShare.DefaultWorker, tunnelUrl, s.Token);
    }

    // starts the tunnel in front of the running server. reconnect = the first one was lost: a failure then keeps the server and shows the "lost" screen
    void StartShareTunnel(LinkShare s, bool reconnect)
    {
        var t = new QuickTunnel(); ltunnel = t;
        bool Current() => lshare == s && ltunnel == t && !s.Stopped;   // an old tunnel can never change what the screen shows
        t.Ready = url => DispatcherQueue.TryEnqueue(async () =>
        {
            if (!Current()) return;
            lsTunnelLost = false; lsTunnelWhy = "";
            ShareApplyTunnelUrl(s, url);
            await LoadShareQr(); if (!Current()) return;
            Toasts.ShareOn($"{s.Items.Count:N0} file(s) can be downloaded with your link. Press Stop sharing to close it.");
            if (current == SharePage || lsQuick != null) RenderShareLive();
            QuickDone(true);   // the Send radar's "Global link + QR code" button waits for this: the live page opens with the QR on it
        });
        t.Failed = msg => DispatcherQueue.TryEnqueue(() =>
        {
            if (!Current()) return;
            if (reconnect) { ShareTunnelLost(s, msg); return; }   // the server stays: the person can try again
            bool quick = lsQuick != null;
            ShareStop(); lsNote = msg; if (current == SharePage) RenderSharePick();
            QuickDone(false);
            if (quick) _ = Msg("Could not open the global link", msg);
        });
        t.Lost = msg => DispatcherQueue.TryEnqueue(() => { if (Current()) ShareTunnelLost(s, msg); });
        if (!t.Start(s.Port)) t.Failed?.Invoke(QuickTunnel.UnavailableReason);
    }

    // the tunnel ended while the link was live: the public address is dead. The old link is revoked too (a new tunnel gets a new address anyway)
    void ShareTunnelLost(LinkShare s, string why)
    {
        if (lshare != s || s.Stopped) return;
        lsTunnelLost = true; lsTunnelWhy = why;
        lsUrl = ""; lsDirect = ""; lsQr = null;
        try { s.RenewLink(); } catch { }
        var t = ltunnel; ltunnel = null; try { t?.Dispose(); } catch { }
        Toasts.ShareOff();
        try { Toasts.Notify("Global link stopped", "The internet link is not working any more. Open Move It to reconnect with a new link, or stop sharing."); } catch { }
        if (current == SharePage) RenderShareLive();
    }

    void ShareReconnect()
    {
        var s = lshare;
        if (s == null || s.Stopped || s.IsExpired || lsLocal || !lsTunnelLost) return;
        if (!QuickTunnel.Available) { lsTunnelWhy = QuickTunnel.UnavailableReason; RenderShareLive(); return; }
        lsTunnelLost = false; lsUrl = ""; lsDirect = ""; lsQr = null;
        StartShareTunnel(s, true);
        if (current == SharePage) RenderShareLive();   // the waiting screen
    }

    // shown instead of the live screen while the tunnel is lost
    void RenderShareTunnelLost(LinkShare s)
    {
        lsTimer?.Stop(); lsWait?.Stop(); lsWaitText = null; lsDlList = null; lsStopsText = null; lsPwText = null; lsEmpty = null; lsRows.Clear(); lsDashTunnel = null;
        shareBody.Children.Clear(); ShareWide(false);
        var col = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 460, Margin = new Thickness(0, 40, 0, 40) };
        var tile = ATile("\uE7BA", "TileBlue", 72); tile.HorizontalAlignment = HorizontalAlignment.Center; col.Children.Add(tile);
        col.Children.Add(Centered("The internet link stopped", "MiTitle"));
        var info = Centered(lsTunnelWhy == "" ? "The tunnel to the internet ended." : lsTunnelWhy, "MiCaption"); info.Opacity = 0.85; col.Children.Add(info);
        var what = Centered("The old link and QR code no longer work. Reconnect to get a new link (the address changes). Your files stay on this laptop and the same files, password and end time are kept.", "MiCaption"); what.Opacity = 0.7; col.Children.Add(what);
        var again = ABtn("Reconnect with a new link", ShareReconnect, true); again.HorizontalAlignment = HorizontalAlignment.Center; again.MinWidth = 240; again.IsEnabled = QuickTunnel.Available; col.Children.Add(again);
        var stop = RedButton("Stop sharing", () => ShareClose("You stopped sharing. The link no longer works.")); stop.HorizontalAlignment = HorizontalAlignment.Center; stop.MinWidth = 240; col.Children.Add(stop);
        shareBody.Children.Add(col);
    }

    // the tunnel line of the dashboard card (global link only)
    string ShareTunnelStatus()
    {
        var t = ltunnel;
        if (t == null) return lsTunnelLost ? "Internet link: lost" : "Internet link: not running";
        return t.State switch
        {
            TunnelState.Starting => "Internet link: opening…",
            TunnelState.Connected => t.Confirmed ? "Internet link: connected (Cloudflare quick tunnel)" : "Internet link: opened (not yet confirmed by the tunnel)",
            TunnelState.Lost => "Internet link: lost",
            TunnelState.Failed => "Internet link: failed to open",
            _ => "Internet link: closed",
        };
    }
}
