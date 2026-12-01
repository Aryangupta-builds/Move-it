using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// "Wireless or Cable?" Asked after Send, and after choosing the sending device on Receive.
// Cable means a network link over a cable: LAN / USB network / Thunderbolt between laptops, USB tethering for Android.
// The choice lasts until the user is back on Home. When Cable is chosen MoveIt never silently falls back to Wi-Fi.
public sealed partial class MainWindow
{
    enum LinkUse { Send, ReceiveLaptop, ReceivePhone }

    sealed record NetCard(string Kind, string Name, IPAddress Address, IPAddress Mask, bool HasGateway, bool PhoneUsb);

    bool useCable, linkActive, cableForPhone;
    string? savedBindIp;   // the Settings > "Connection for sending" choice, restored on Home

    static List<NetCard> NetCards()
    {
        var list = new List<NetCard>();
        try
        {
            var usable = Connections.Detect().Where(x => x.CanCarryTransfer).ToList();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                var link = usable.FirstOrDefault(x => x.Name == ni.Name); if (link == null) continue;
                var p = ni.GetIPProperties();
                var u = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork); if (u == null) continue;
                bool gateway = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var d = ni.Description ?? "";
                bool phone = link.Kind == "Wired (USB network)" && (d.Contains("NDIS", StringComparison.OrdinalIgnoreCase) || d.Contains("NCM", StringComparison.OrdinalIgnoreCase));
                list.Add(new NetCard(link.Kind, ni.Name, u.Address, u.IPv4Mask, gateway, phone));
            }
        }
        catch { }
        return list;
    }

    // Best card first: USB network, then a direct cable (no gateway), then Ethernet to a router.
    static List<NetCard> CableCards(bool phone) => NetCards()
        .Where(c => phone ? c.PhoneUsb : c.Kind is "Wired (USB network)" or "Ethernet")
        .OrderBy(c => c.Kind == "Wired (USB network)" ? 0 : 1).ThenBy(c => c.HasGateway ? 1 : 0).ToList();

    static List<NetCard> WifiCards() => NetCards().Where(c => c.Kind == "Wi-Fi").OrderBy(c => c.HasGateway ? 0 : 1).ToList();

    static bool SameSubnet(NetCard c, string ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        var x = a.GetAddressBytes(); var y = c.Address.GetAddressBytes(); var m = c.Mask.GetAddressBytes();
        if (m.All(b => b == 0)) return false;
        for (int i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
        return true;
    }

    // ---------- the question: a full page with two big boxes, like "Receive from which device?" ----------
    Grid LinkPage = null!; StackPanel linkBody = null!;
    LinkUse linkUse; Action? linkNext; bool linkCableStep; int linkGen;

    void BuildLinkPage()
    {
        linkBody = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 760, Spacing = 24, Margin = new Thickness(12, 8, 12, 28) };
        LinkPage = new Grid { Visibility = Visibility.Collapsed };
        LinkPage.Children.Add(new ScrollViewer { HorizontalAlignment = HorizontalAlignment.Stretch, Content = linkBody, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PagesHost.Children.Add(LinkPage); Fx.Fade(LinkPage);
    }

    void ChooseLink(LinkUse use, Action next) { linkUse = use; linkNext = next; ShowPage(LinkPage); RenderLinkPick(); }

    void LinkBack()
    {
        if (linkCableStep) RenderLinkPick();
        else ShowPage(linkUse == LinkUse.Send ? TxChoosePage : linkUse == LinkUse.ReceivePhone || (linkUse == LinkUse.ReceiveLaptop && cfg.MobileShare) ? RxChoosePage : HomePage);
    }

    void FinishLink(NetCard? cable) { linkGen++; ApplyLink(linkUse, cable); linkNext?.Invoke(); }

    static TextBlock Centered(string text, string style) { var t = ATb(text, style); t.HorizontalAlignment = HorizontalAlignment.Center; t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; }

    void LinkHeader(string title, string subtitle)
    {
        linkBody.Children.Clear();
        var h = new StackPanel { Spacing = 4 };
        h.Children.Add(Centered(title, "MiTitle")); h.Children.Add(Centered(subtitle, "MiBody"));
        linkBody.Children.Add(h);
    }

    void RenderLinkPick()
    {
        linkGen++; linkCableStep = false;
        bool phone = linkUse == LinkUse.ReceivePhone;
        LinkHeader(linkUse == LinkUse.Send ? "How do you want to send?" : "How do you want to receive?", "Choose how the two devices are connected");
        var g = new Grid { ColumnSpacing = 20 };
        g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        void Add(int col, string title, string desc)
        {
            var p = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8) };
            p.Children.Add(LinkLogo(col == 1, col == 1 ? "#3DDC84" : "#0078D4", 76));
            p.Children.Add(Centered(title, "MiHeading")); p.Children.Add(Centered(desc, "MiCaption"));
            var b = new Button { Style = Sty("CardButton"), Content = p, MinHeight = 260, VerticalAlignment = VerticalAlignment.Stretch };
            b.Click += (_, _) => { if (col == 1) RenderCableStep(); else FinishLink(null); };
            AName(b, title); Grid.SetColumn(b, col); g.Children.Add(b);
        }
        Add(0, "Wireless", phone ? "Phone or tablet and this laptop on the same Wi-Fi." : "Both laptops on the same Wi-Fi network.");
        Add(1, "Cable", phone ? "USB cable from the phone or tablet, with USB tethering turned on." : "LAN, USB network or Thunderbolt cable between the two laptops.");
        linkBody.Children.Add(g);
    }

    // Cable steps on the same page. Continue is enabled only while Windows really reports a cable network link.
    async void RenderCableStep()
    {
        int gen = ++linkGen; linkCableStep = true;
        bool phone = linkUse == LinkUse.ReceivePhone;
        LinkHeader("Connect with a cable", phone
            ? "1. Connect the phone with a USB data cable.\n2. On the phone turn on USB tethering (Settings > Hotspot & tethering).\n3. Press Continue. Tethering may use the phone's mobile data, turn it off if needed."
            : "1. Connect both laptops with a LAN, USB network/bridge or Thunderbolt cable.\n2. Choose Cable on both laptops.\nA normal USB charging cable does not work.");
        linkBody.Children.Add(LinkLogo(true, "#3DDC84", 96));
        var status = Centered("Looking for the cable connection…", "MiSubhead"); linkBody.Children.Add(status);
        NetCard? card = null;
        var go = ABtn("Continue", () => { if (card != null) FinishLink(card); }, true); go.IsEnabled = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(go); row.Children.Add(ABtn("Use wireless instead", () => FinishLink(null)));
        linkBody.Children.Add(row);
        if (linkUse != LinkUse.Send)
        {
            var fw = new HyperlinkButton { Content = "Cannot connect? Allow in Windows Firewall", HorizontalAlignment = HorizontalAlignment.Center };
            fw.Click += async (_, _) => fw.Content = await AllowCableFirewall() ? "Allowed for the local network" : "Firewall rule was not added. Try again";
            linkBody.Children.Add(fw);
        }
        while (gen == linkGen)
        {
            var found = await Task.Run(() => CableCards(phone));
            if (gen != linkGen) return;
            card = found.FirstOrDefault(); go.IsEnabled = card != null;
            status.Text = card == null ? "No cable connection found yet" : $"Cable connected: {card.Name} ({card.Address})";
            await Task.Delay(1500);
        }
    }

    // Wi-Fi logo / USB cable logo, drawn as vectors so they look the same on every Windows version
    static UIElement LinkLogo(bool cable, string color, int size)
    {
        string line = $"Stroke='{color}' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'";
        string art = cable
            ? $"<Path {line} StrokeThickness='1.8' Data='M 8.5,8 L 8.5,2 L 15.5,2 L 15.5,8'/>" +
              "<Path Fill='Black' Data='M 10,4 L 11.4,4 L 11.4,5.8 L 10,5.8 Z M 12.6,4 L 14,4 L 14,5.8 L 12.6,5.8 Z'/>" +
              $"<Path Fill='{color}' Data='M 6,8 L 18,8 L 18,13 Q 18,16 15,16 L 9,16 Q 6,16 6,13 Z'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 12,16 L 12,18 C 12,22.5 19,22.5 21,20'/>"
            : $"<Path {line} StrokeThickness='2.2' Data='M 2.5,10 A 13.5,13.5 0 0 1 21.5,10'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 5.6,13.1 A 9,9 0 0 1 18.4,13.1'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 8.8,16.3 A 4.5,4.5 0 0 1 15.2,16.3'/>" +
              $"<Path Fill='{color}' Data='M 10.2,19.5 A 1.8,1.8 0 1 1 13.8,19.5 A 1.8,1.8 0 1 1 10.2,19.5 Z'/>";
        return (UIElement)XamlReader.Load($"<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='{size}' Height='{size}' HorizontalAlignment='Center'><Canvas Width='24' Height='24'>{art}</Canvas></Viewbox>");
    }

    static async Task<bool> AllowCableFirewall()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("netsh",
                $"advfirewall firewall add rule name=\"MoveIt\" dir=in action=allow program=\"{Environment.ProcessPath}\" profile=private,public remoteip=localsubnet enable=yes")
            { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            using var p = System.Diagnostics.Process.Start(psi)!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    // cable == null means Wireless
    void ApplyLink(LinkUse use, NetCard? cable)
    {
        if (!linkActive) { savedBindIp = Net.BindIp; linkActive = true; }
        useCable = cable != null; cableForPhone = use == LinkUse.ReceivePhone;
        Net.BindIp = null;
        // the address shown to the other device (pairing screen, QR code, link)
        Net.ShareIp = use == LinkUse.Send ? null : (cable ?? WifiCards().FirstOrDefault())?.Address.ToString();
        ApplyLinkTexts();
    }

    void ResetLink()
    {
        if (!linkActive) return;
        linkGen++; Net.BindIp = savedBindIp; Net.ShareIp = null; useCable = false; linkActive = false;
    }

    // Send side: pick the adapter that reaches this laptop. In cable mode an address outside the cable network is refused.
    bool PrepareRoute(string peerIp)
    {
        if (!linkActive) return true;
        var card = (useCable ? CableCards(false) : WifiCards()).FirstOrDefault(c => SameSubnet(c, peerIp));
        Net.BindIp = card?.Address.ToString();
        return !useCable || card != null;
    }

    async Task<List<(string Ip, string Name)>> LinkScan()
    {
        if (!linkActive) return await Sender.Scan();
        bool cable = useCable;
        var locals = await Task.Run(() => (cable ? CableCards(false) : WifiCards()).Select(c => c.Address.ToString()).ToList());
        if (cable && locals.Count == 0) return new List<(string Ip, string Name)>();
        return await Sender.Scan(locals);
    }

    // Replaces the "WiFi" wording on the search and QR screens when Cable is chosen (set from code, XAML unchanged).
    void ApplyLinkTexts()
    {
        if (ScanLoading.Child is StackPanel l && l.Children.Count > 1 && l.Children[1] is TextBlock lt)
            lt.Text = useCable ? "Searching on the cable…" : "Searching your WiFi…";
        if (ScanEmpty.Child is Grid g && g.Children.Count > 1 && g.Children[1] is StackPanel es && es.Children.Count > 1 && es.Children[1] is TextBlock et)
            et.Text = useCable
                ? "•  Check that the cable is connected on both laptops.\n•  On the other laptop choose Receive, Windows laptop, Cable.\n•  Allow MoveIt on that laptop's firewall (link on its cable screen).\n•  Still nothing? Use the pairing code and IP address."
                : "•  Both laptops must be on the same WiFi network.\n•  The other laptop must be on the Receive screen.\n•  If Windows asked about network access, choose Allow.\n•  Still nothing? Use the pairing code and IP address.";
        RxInstallHint.Text = "MOVE IT should be installed on your new laptop and on the other laptop." + (useCable ? " Keep the cable connected." : "");
        if (PhoneCard.Child is StackPanel a && a.Children.Count > 1 && a.Children[1] is StackPanel b && b.Children.Count > 1 && b.Children[1] is TextBlock hint)
            hint.Text = useCable && cableForPhone ? "Keep the USB cable connected and USB tethering on. No app needed." : "Both devices must be on the same WiFi. No app needed.";
    }
}
