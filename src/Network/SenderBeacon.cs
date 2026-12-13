using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MoveIt;

// Phase 10: a laptop that is searching for a receiver (its device-search page is open) says so on the local network,
// so a laptop on its Receive radar can list it. This is an addition: no existing port or message is changed, and
// older Move It versions do not listen on this port, so they simply never see it.
//
//   UDP 50512, broadcast every 2 s:   MOVEIT-SENDER1:<32 hex instance id>:<laptop name>
//
// It carries the name only. Seeing it gives nobody access to anything: tapping the entry on the radar just opens this
// laptop's normal Receive screen (pairing code), and the sender still has to type that code and this laptop still asks.
static class SenderBeacon
{
    public const int Port = 50512;
    const string Prefix = "MOVEIT-SENDER1:";
    static readonly string InstanceId = Guid.NewGuid().ToString("N");   // lets a laptop ignore its own announcement

    static string Clean(string name)
    {
        var t = new string((name ?? "").Where(c => !char.IsControl(c) && c != ':').ToArray()).Trim();
        return t.Length > 40 ? t[..40] : t;
    }

    static byte[] Message(string name) => Encoding.UTF8.GetBytes(Prefix + InstanceId + ":" + Clean(name));

    // false for anything that is not a well-formed announcement from another Move It
    public static bool TryRead(byte[] data, out string name)
    {
        name = "";
        if (data == null || data.Length < Prefix.Length + 34 || data.Length > 160) return false;
        string text;
        try { text = Encoding.UTF8.GetString(data); } catch { return false; }
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var rest = text[Prefix.Length..];
        int cut = rest.IndexOf(':');
        if (cut != 32) return false;
        var id = rest[..32];
        if (!id.All(Uri.IsHexDigit) || id == InstanceId) return false;
        name = Clean(rest[(cut + 1)..]);
        if (name.Length == 0) name = "Windows laptop";
        return true;
    }

    // runs until "stop" is cancelled; send problems are ignored, the next round tries again
    public static async Task Announce(Func<string> name, CancellationToken stop)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            while (!stop.IsCancellationRequested)
            {
                var msg = Message(name());
                foreach (var b in PhoneSender.Broadcasts()) { try { await udp.SendAsync(msg, msg.Length, new IPEndPoint(b, Port)); } catch (SocketException) { } }
                await Task.Delay(2000, stop);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }
}

// the Receive radar's way to see those laptops
public sealed class LaptopSenderSource : IDiscoverySource
{
    public DiscoveryChannel Channel => DiscoveryChannel.LaptopSender;
    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken stop)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, SenderBeacon.Port));
        while (true)
        {
            try
            {
                var r = await udp.ReceiveAsync(stop);
                if (SenderBeacon.TryRead(r.Buffer, out var name)) found(new DiscoveredDevice(Channel, r.RemoteEndPoint.Address.ToString(), name, 0));
            }
            catch (SocketException) { await Task.Delay(100, stop); }
        }
    }
}
