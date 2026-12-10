using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MoveIt;

// Local Chat, connection paths (Phase 9A). Local only: nothing here talks to the internet and nothing leaves the local network.
// What it does: (1) finds the network links of this laptop and says what kind each one is (wired, USB tethering, Wi-Fi, Wi-Fi Direct), (2) puts the saved addresses of a device in a sensible order
// (an address that lies inside one of OUR networks first, wired before wireless), (3) says which kind of link a live chat uses, (4) tells the chat when the networks changed, so a connection
// that was using an address that is gone is closed and the next send connects again over what is there now.
// What it cannot do: make two devices reach each other when the network or a firewall separates them (a guest Wi-Fi with client isolation, for example).
public sealed record ChatLink(string Name, string Kind, IPAddress Ip, int Prefix);

public static class ChatNet
{
    // kinds, best first: ethernet, usb, wifi, wifidirect, other, virtual
    static int Rank(string kind) => kind switch { "ethernet" => 0, "usb" => 1, "wifi" => 2, "wifidirect" => 3, "other" => 4, _ => 5 };

    public static string Label(string kind) => kind switch
    {
        "ethernet" => "Ethernet (wired)", "usb" => "USB tethering", "wifi" => "Wi-Fi", "wifidirect" => "Wi-Fi Direct", "routed" => "local network (routed)", "remote" => "Remote (internet)", "virtual" => "virtual adapter", _ => "local network"
    };

    static string Classify(NetworkInterface ni)
    {
        var text = (ni.Name + " " + ni.Description).ToLowerInvariant();
        if (text.Contains("virtual") || text.Contains("vmware") || text.Contains("hyper-v") || text.Contains("vethernet") || text.Contains("vbox") || text.Contains("bluetooth") || text.Contains("wsl")) return "virtual";
        if (text.Contains("wi-fi direct") || text.Contains("wifi direct") || text.Contains("wifi-direct")) return "wifidirect";
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return "wifi";
        if (text.Contains("rndis") || text.Contains("remote ndis") || text.Contains("usb") || text.Contains("tether") || text.Contains("android") || text.Contains("ncm")) return "usb";
        if (ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT) return "ethernet";
        return "other";
    }

    /// the private IPv4 networks this laptop is on right now
    public static List<ChatLink> Links()
    {
        var res = new List<ChatLink>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var kind = Classify(ni);
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && ChatPairNet.IsPrivate(u.Address) && u.PrefixLength is > 0 and <= 32)
                        res.Add(new ChatLink(ni.Name, kind, u.Address, u.PrefixLength));
            }
        }
        catch { }
        return res;
    }

    static bool Inside(ChatLink l, IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var a = l.Ip.GetAddressBytes(); var b = ip.GetAddressBytes();
        var bits = l.Prefix;
        for (var i = 0; i < 4 && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (0xFF << (8 - bits)) & 0xFF;
            if ((a[i] & mask) != (b[i] & mask)) return false;
        }
        return true;
    }

    /// the saved addresses of a device, best first: inside one of our networks (wired before wireless) and, after them, the others in their saved order
    public static List<string> Order(IEnumerable<string> saved)
    {
        var links = Links();
        var ranked = new List<(string Ip, int Rank, int Pos)>();
        var pos = 0;
        foreach (var s in saved)
        {
            var rank = 9;
            if (IPAddress.TryParse(s, out var ip)) foreach (var l in links.Where(l => Inside(l, ip))) rank = Math.Min(rank, Rank(l.Kind));
            ranked.Add((s, rank, pos++));
        }
        return ranked.OrderBy(x => x.Rank).ThenBy(x => x.Pos).Select(x => x.Ip).ToList();
    }

    /// the kind of link that reaches [remote]: ethernet, usb, wifi, wifidirect, other, virtual, or "routed" (not inside any network of this laptop)
    public static string KindOf(IPAddress remote)
    {
        if (!ChatPairNet.IsPrivate(remote)) return "remote";   // outside the private ranges = reached over the internet (Phase 9B)
        string? best = null;
        foreach (var l in Links().Where(l => Inside(l, remote))) if (best == null || Rank(l.Kind) < Rank(best)) best = l.Kind;
        return best ?? "routed";
    }

    /// is [ip] still an address of this laptop on a network that is up?
    public static bool IsLocalAddress(string ip) => Links().Any(l => l.Ip.ToString() == ip);

    // ---- network changes ----
    static readonly object gate = new();
    static System.Threading.Timer? timer;
    static int watchers;
    public static event Action? Changed;   // raised once, about 2 seconds after the networks stopped changing

    static void OnAddress(object? s, EventArgs e) { lock (gate) timer?.Change(2000, Timeout.Infinite); }

    public static void Watch()
    {
        lock (gate)
        {
            if (watchers++ > 0) return;
            timer = new System.Threading.Timer(_ => { try { Changed?.Invoke(); } catch { } });
            NetworkChange.NetworkAddressChanged += OnAddress;
        }
    }

    public static void Unwatch()
    {
        lock (gate)
        {
            if (watchers == 0 || --watchers > 0) return;
            NetworkChange.NetworkAddressChanged -= OnAddress;
            timer?.Dispose(); timer = null;
        }
    }
}
