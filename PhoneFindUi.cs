using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// RECEIVE > ANDROID: this laptop looks for phones nearby (the other way round from QR / code).
// 1) the laptop broadcasts "MOVEIT-FIND?" to UDP 50511 every ~1.5 s while the page is open
// 2) a phone that has the MOVE IT app open answers {"app":"moveit-phone","name":"..."}
// 3) tap a phone in the list: the laptop sends "MOVEIT-CALL:<port>:<laptop name>" to that phone
// 4) the phone asks "Complete data migration or share some files?" and then uses the existing WAKE + /pair flow (Nearby.cs, WakeFor),
//    so the laptop opens the right page by itself. No QR code, no typing.
// 5) the laptop does not ask "Connect a phone? Allow" again for the phone that was just tapped: PhoneFindTookIt(ip) lets the /pair request of that IP through once, within 60 s.
//    Any other phone, or a late request, still gets the Allow / Deny question. If broadcast is blocked on the Wi-Fi/router the list stays empty: the code / QR way still works.
// Ports: UDP 50511 = FIND / CALL (this file + startFindResponder in MainActivity.kt), UDP 50509 = NEARBY / WAKE (NearbyBeacon.cs), UDP 50510 + TCP 50508 = laptop -> phone send (PhoneSend.cs), TCP 50507 = WebShare (/pair, /hello ...).
// Written, NOT compiled, NOT tested on a real phone.
public sealed partial class MainWindow
{
    const int PhoneFindPort = 50511;   // the phone app listens here while it is open
    readonly Dictionary<string, (string Name, long Seen)> pfPhones = new();   // phone ip -> name + last time it answered
    UdpClient? pfUdp;
    CancellationTokenSource? pfCts;
    DispatcherQueueTimer? pfTimer;
    string pfAsked = "";   // name of the phone the person tapped last (shown as "Asked ...")
    string pfTapIp = ""; long pfTapAt;   // the phone the person tapped on this laptop: its /pair request is allowed by itself, once, for 60 s (see AskPairAsync in PairPrompt.cs)

    void OpenPhoneFind() { ShowPage(RxAndroidPage); StartPhoneFind(); }

    void StartPhoneFind()
    {
        StopPhoneFind();
        lock (pfPhones) pfPhones.Clear();
        pfAsked = "";
        pfCts = new CancellationTokenSource();
        var pfToken = pfCts.Token;
        try { pfUdp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true }; } catch { pfUdp = null; }
        var pfSock = pfUdp;
        if (pfSock != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!pfToken.IsCancellationRequested)
                    {
                        var pfRes = await pfSock.ReceiveAsync(pfToken);
                        try
                        {
                            using var pfDoc = JsonDocument.Parse(Encoding.UTF8.GetString(pfRes.Buffer));
                            var pfRoot = pfDoc.RootElement;
                            if (!pfRoot.TryGetProperty("app", out var pfApp) || pfApp.GetString() != "moveit-phone") continue;
                            string pfName = pfRoot.TryGetProperty("name", out var pfNm) ? (pfNm.GetString() ?? "") : "";
                            if (pfName.Length == 0) pfName = "Android phone";
                            lock (pfPhones) pfPhones[pfRes.RemoteEndPoint.Address.ToString()] = (pfName, Environment.TickCount64);
                        }
                        catch (JsonException) { }
                    }
                }
                catch { }
            });
        }
        pfTimer = DispatcherQueue.CreateTimer();
        pfTimer.Interval = TimeSpan.FromMilliseconds(1500);
        pfTimer.Tick += (_, _) => PhoneFindTick();
        pfTimer.Start();
        PhoneFindTick();
    }

    // true once for the phone that was tapped in the last 60 s (matched by IP, not by name: a name can be faked by anyone on the Wi-Fi)
    bool PhoneFindTookIt(string ip)
    {
        if (pfTapIp.Length == 0 || ip != pfTapIp || Environment.TickCount64 - pfTapAt > 60000) return false;
        pfTapIp = "";
        return true;
    }

    void StopPhoneFind()
    {
        try { pfTimer?.Stop(); } catch { }
        pfTimer = null;
        try { pfCts?.Cancel(); } catch { }
        pfCts = null;
        try { pfUdp?.Close(); } catch { }
        pfUdp = null;
    }

    void PhoneFindTick()
    {
        if (current != RxAndroidPage) { StopPhoneFind(); StopPfApk(); return; }   // the person left this page (Back, or a phone connected and the next page opened)
        var pfSock = pfUdp;
        if (pfSock != null)
        {
            var pfQ = Encoding.ASCII.GetBytes("MOVEIT-FIND?");
            foreach (var pfB in PhoneSender.Broadcasts()) { try { pfSock.Send(pfQ, pfQ.Length, new IPEndPoint(pfB, PhoneFindPort)); } catch { } }
        }
        RenderPhoneFind();
    }

    void RenderPhoneFind()
    {
        if (PfList == null) return;
        var pfNow = Environment.TickCount64;
        List<KeyValuePair<string, (string Name, long Seen)>> pfLive;
        lock (pfPhones) pfLive = pfPhones.Where(p => pfNow - p.Value.Seen < 8000).ToList();
        PfRing.IsActive = pfLive.Count == 0;
        PfRing.Visibility = pfLive.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PfTitle.Text = pfLive.Count == 0 ? "Looking for your phone…" : (pfLive.Count == 1 ? "Phone found" : "Phones found");
        PfList.Children.Clear();
        if (pfLive.Count == 0) return;
        foreach (var pfItem in pfLive)
        {
            string pfIp = pfItem.Key, pfName = pfItem.Value.Name;
            var pfRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Left };
            pfRow.Children.Add(ATile("\uE8EA", "TileBlue", 44));
            var pfTxt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            pfTxt.Children.Add(ATb(pfName, "MiHeading", 1, false));
            pfTxt.Children.Add(ATb(pfAsked == pfName ? "Asked. Choose on the phone…" : "Tap to connect", "MiCaption", 0.7, false));
            pfRow.Children.Add(pfTxt);
            var pfBtn = new Button { Style = Sty("CardButton"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Content = pfRow };
            AName(pfBtn, "Connect to " + pfName);
            pfBtn.Click += (_, _) => CallPhone(pfIp, pfName);
            PfList.Children.Add(pfBtn);
        }
    }

    // tells the phone "this laptop wants to connect"; the phone then asks what to do and starts the normal pairing
    void CallPhone(string ip, string name)
    {
        try
        {
            var pfSock = pfUdp; if (pfSock == null) return;
            var pfMsg = Encoding.UTF8.GetBytes("MOVEIT-CALL:" + WebShare.Port + ":" + DeviceName.Replace(":", " "));
            pfSock.Send(pfMsg, pfMsg.Length, new IPEndPoint(IPAddress.Parse(ip), PhoneFindPort));
            pfAsked = name; pfTapIp = ip; pfTapAt = Environment.TickCount64;
            RenderPhoneFind();
        }
        catch { }
    }
}
