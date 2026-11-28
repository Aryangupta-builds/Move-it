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

    // ---------- the question ----------
    async Task<bool> AskLink(LinkUse use)
    {
        if (dialogOpen) return false;
        dialogOpen = true;
        try
        {
            bool? cable = await PickLink(use);
            if (cable == null) return false;
            if (cable == false) { ApplyLink(use, null); return true; }
            return await CableStep(use);
        }
        finally { dialogOpen = false; }
    }

    async Task<bool?> PickLink(LinkUse use)
    {
        bool phone = use == LinkUse.ReceivePhone;
        bool? picked = null;
        var panel = new StackPanel { Spacing = 12, MinWidth = 340 };
        var dlg = new ContentDialog
        {
            Title = use == LinkUse.Send ? "How do you want to send?" : "How do you want to receive?",
            Content = panel, CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        void Add(bool isCable, string brush, string title, string desc)
        {
            var g = new Grid { ColumnSpacing = 14 };
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(LinkTile(isCable, brush));
            var t = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            t.Children.Add(ATb(title, "MiSubhead")); t.Children.Add(ATb(desc, "MiCaption"));
            Grid.SetColumn(t, 1); g.Children.Add(t);
            var b = new Button { Style = Sty("CardButton"), Content = g };
            b.Click += (_, _) => { picked = isCable; dlg.Hide(); };
            AName(b, title);
            panel.Children.Add(b);
        }
        Add(false, "TileBlue", "Wireless", phone ? "Phone and this laptop on the same Wi-Fi." : "Both laptops on the same Wi-Fi network.");
        Add(true, "TileGreen", "Cable", phone ? "USB cable from the phone, with USB tethering turned on." : "LAN, USB network or Thunderbolt cable between the two laptops.");
        await dlg.ShowAsync();
        return picked;
    }

    // Wi-Fi logo / USB cable logo, drawn as vectors so they look the same on every Windows version
    static Border LinkTile(bool cable, string brush)
    {
        const string line = "Stroke='White' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'";
        string art = cable
            ? $"<Path {line} StrokeThickness='1.8' Data='M 8.5,8 L 8.5,2 L 15.5,2 L 15.5,8'/>" +
              "<Path Fill='White' Data='M 10,4 L 11.4,4 L 11.4,5.8 L 10,5.8 Z M 12.6,4 L 14,4 L 14,5.8 L 12.6,5.8 Z'/>" +
              "<Path Fill='White' Data='M 6,8 L 18,8 L 18,13 Q 18,16 15,16 L 9,16 Q 6,16 6,13 Z'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 12,16 L 12,18 C 12,22.5 19,22.5 21,20'/>"
            : $"<Path {line} StrokeThickness='2.2' Data='M 2.5,10 A 13.5,13.5 0 0 1 21.5,10'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 5.6,13.1 A 9,9 0 0 1 18.4,13.1'/>" +
              $"<Path {line} StrokeThickness='2.2' Data='M 8.8,16.3 A 4.5,4.5 0 0 1 15.2,16.3'/>" +
              "<Path Fill='White' Data='M 10.2,19.5 A 1.8,1.8 0 1 1 13.8,19.5 A 1.8,1.8 0 1 1 10.2,19.5 Z'/>";
        var logo = (UIElement)XamlReader.Load("<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='28' Height='28'><Canvas Width='24' Height='24'>" + art + "</Canvas></Viewbox>");
        return new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(16), Background = (Brush)Application.Current.Resources[brush], VerticalAlignment = VerticalAlignment.Center, Child = logo };
    }

    // Shows the cable steps and continues only when Windows really reports a cable network link.
    async Task<bool> CableStep(LinkUse use)
    {
        bool phone = use == LinkUse.ReceivePhone;
        while (true)
        {
            var cards = await Task.Run(() => CableCards(phone));
            bool found = cards.Count > 0;
            var p = new StackPanel { Spacing = 10 };
            p.Children.Add(ATb(found ? $"Cable connection found: {cards[0].Name} ({cards[0].Address})" : "No cable connection found yet.", "MiSubhead"));
            p.Children.Add(ATb(phone
                ? "1. Connect the phone to this laptop with a USB data cable.\n2. On the phone open Settings > Hotspot & tethering and turn on USB tethering.\n3. Wait a few seconds, then continue.\n\nUSB tethering can let this laptop use the phone's mobile data. Turn mobile data off if you do not want that."
                : "1. Connect both laptops with a LAN (Ethernet), USB network/bridge or Thunderbolt cable.\n2. Wait up to a minute for Windows to set up the connection.\n3. Choose Cable on both laptops.\n\nA normal USB charging cable between two laptops does not work.", "MiBody"));
            if (use != LinkUse.Send)
            {
                var fwText = ATb("", "MiCaption");
                var fw = new HyperlinkButton { Content = "Cannot connect? Allow in Windows Firewall", Padding = new Thickness(0) };
                fw.Click += async (_, _) => fwText.Text = await AllowCableFirewall() ? "Allowed for devices on the local network." : "The firewall rule was not added.";
                p.Children.Add(fw); p.Children.Add(fwText);
            }
            var r = await new ContentDialog
            {
                Title = "Connect with a cable", Content = new ScrollViewer { Content = p },
                PrimaryButtonText = found ? "Continue" : "Check again", SecondaryButtonText = "Use wireless", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            if (r == ContentDialogResult.Secondary) { ApplyLink(use, null); return true; }
            if (r != ContentDialogResult.Primary) return false;
            if (!found) continue;
            var now = await Task.Run(() => CableCards(phone));
            if (now.Count > 0) { ApplyLink(use, now[0]); return true; }   // unplugged meanwhile: show the steps again
        }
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
        Net.BindIp = savedBindIp; Net.ShareIp = null; useCable = false; linkActive = false;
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
