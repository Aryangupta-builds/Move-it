using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MoveIt;

// "Share locally" (SEND > Share with a link > Share locally). NOT a second web server: LinkShare.cs keeps the only HTTP server (HttpListener on 127.0.0.1, which needs no
// administrator rights). This class is a small TCP door in front of it:
//   - it listens ONLY on one private IPv4 address of this laptop (the active Wi-Fi or Ethernet card, never a virtual or VPN card), on a port that Windows picks (no port conflicts),
//   - it accepts ONLY clients whose address is in a private range (127/8, 10/8, 172.16/12, 192.168/16, 169.254/16); everybody else is closed at once,
//   - for each connection it reads the request head, removes every header a visitor could use to pretend to be someone else, adds the real client address, forces
//     "Connection: close" (one request per connection, so every request gets the same treatment) and passes the bytes on to the loopback server,
//   - the token, the password, the wrong-password lock and the "chosen files only" rules are the ones in LinkShare.cs, because the request ends up in the same handler.
// The connection is plain HTTP: it is NOT encrypted. The tunnel (QuickTunnel.cs) is never started for a local link.
// The relay closes when the link stops (Dispose), and it reports AddressLost when the Wi-Fi/Ethernet address it listens on disappears (the link cannot follow a network change).
public sealed class LanRelay : IDisposable
{
    public IPAddress Address { get; }
    public int Port { get; private set; }
    public Action? AddressLost;   // the network address this relay listens on is gone (Wi-Fi changed, cable pulled)

    const int MaxHead = 16 * 1024, MaxConnections = 64, MaxPerAddress = 16;   // MaxPerAddress: one device on the Wi-Fi cannot use up all 64 places
    const long MaxUpload = 64 * 1024;   // the only thing a visitor sends is a password form (bytes after the request head)
    readonly Dictionary<IPAddress, int> perAddress = new();
    readonly int target;   // the port of the loopback server in LinkShare
    readonly CancellationTokenSource cts = new();
    readonly object netLock = new();
    TcpListener? l; volatile bool closed; int conns;
    public int Connections => Volatile.Read(ref conns);
    NetworkAddressChangedEventHandler? onNet; Timer? netTimer;

    public LanRelay(IPAddress address, int loopbackPort) { Address = address; target = loopbackPort; }

    // private ranges only: loopback, 10/8, 172.16/12, 192.168/16 and link-local 169.254/16 (IPv4; an IPv4 address inside an IPv6 socket is unwrapped first)
    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 127 || b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    // The cards a local link can use, best first: a card with a gateway (the one that is really on the network), then a normal address before a 169.254 one, then the faster card.
    // Only Wi-Fi and Ethernet with a private address. NetPaths.Discover already leaves out virtual, VPN, tunnel and loopback adapters.
    // Blocking (asks Windows): call it from a worker thread.
    public static List<NetPath> Candidates() => NetPaths.Discover()
        .Where(p => (p.Kind is "Wi-Fi" or "Ethernet") && IsPrivate(p.Local))
        .OrderByDescending(p => p.HasGateway).ThenBy(p => p.Local.GetAddressBytes()[0] == 169 ? 1 : 0).ThenByDescending(p => p.NegotiatedBps).ToList();

    public static NetPath? PickAdapter() => Candidates().FirstOrDefault();

    public void Start()
    {
        if (!IsPrivate(Address)) throw new InvalidOperationException("The local link only works on a private network address.");
        l = new TcpListener(Address, 0);   // only this address, not "any": other cards (VPN, virtual, a second network) are not opened
        l.Start(256);
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
        onNet = (_, _) => { lock (netLock) { if (closed) return; netTimer?.Dispose(); netTimer = new Timer(_ => CheckAddress(), null, 2500, Timeout.Infinite); } };   // wait a moment: Windows sends several events for one change
        NetworkChange.NetworkAddressChanged += onNet;
    }

    void CheckAddress()
    {
        if (closed) return;
        bool still;
        try { still = NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(Address))); }
        catch { still = true; }   // cannot tell: keep the link
        if (!still) { try { AddressLost?.Invoke(); } catch { } }
    }

    async Task AcceptLoop()
    {
        while (!closed)
        {
            TcpClient c;
            try { c = await l!.AcceptTcpClientAsync(); } catch { break; }
            IPAddress? from = (c.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (from == null || !IsPrivate(from) || Volatile.Read(ref conns) >= MaxConnections) { try { c.Close(); } catch { } continue; }
            bool room; lock (perAddress) { perAddress.TryGetValue(from, out var k); room = k < MaxPerAddress; if (room) perAddress[from] = k + 1; }
            if (!room) { try { c.Close(); } catch { } continue; }   // not from a private network, or too many: closed without an answer
            Interlocked.Increment(ref conns);
            _ = Task.Run(async () =>
            {
                try { await Pipe(c, from); } catch { }
                finally { try { c.Close(); } catch { } Interlocked.Decrement(ref conns); lock (perAddress) { if (perAddress.TryGetValue(from, out var k)) { if (k <= 1) perAddress.Remove(from); else perAddress[from] = k - 1; } } }
            });
        }
    }

    // headers that a visitor must never be able to set on their own: they are removed, the real values are added below
    static readonly HashSet<string> Dropped = new(StringComparer.OrdinalIgnoreCase)
    { "host", "connection", "proxy-connection", "keep-alive", "upgrade", "x-moveit-client", "cf-connecting-ip", "x-forwarded-for", "x-forwarded-proto", "x-forwarded-host", "forwarded", "x-real-ip" };

    static int HeadEnd(byte[] b, int n)
    {
        for (int i = 3; i < n; i++) if (b[i] == '\n' && b[i - 1] == '\r' && b[i - 2] == '\n' && b[i - 3] == '\r') return i + 1;
        return -1;
    }

    async Task Pipe(TcpClient c, IPAddress client)
    {
        c.NoDelay = true;
        var cs = c.GetStream();
        var buf = new byte[MaxHead]; int n = 0, end = -1;
        using (var hc = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
        {
            hc.CancelAfter(TimeSpan.FromSeconds(10));   // a connection that does not send a request head in 10 s is dropped
            while (end < 0)
            {
                if (n == buf.Length) return;   // head too big
                int r = await cs.ReadAsync(buf.AsMemory(n), hc.Token);
                if (r == 0) return;
                n += r; end = HeadEnd(buf, n);
            }
        }
        var lines = Encoding.Latin1.GetString(buf, 0, end - 4).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !(first[0] is "GET" or "HEAD" or "POST") || !first[1].StartsWith('/') || !first[2].StartsWith("HTTP/", StringComparison.Ordinal)) return;   // only what the link page itself needs
        var head = new StringBuilder();
        head.Append(first[0]).Append(' ').Append(first[1]).Append(" HTTP/1.1\r\n");
        for (int i = 1; i < lines.Length; i++)
        {
            var ln = lines[i]; int colon = ln.IndexOf(':');
            if (colon <= 0 || ln.Contains('\r') || ln.Contains('\n')) continue;
            if (Dropped.Contains(ln.Substring(0, colon).Trim())) continue;
            head.Append(ln).Append("\r\n");
        }
        head.Append("Host: 127.0.0.1:").Append(target).Append("\r\n");   // the loopback server only knows this name
        head.Append("X-MoveIt-Client: ").Append(client).Append("\r\n");   // the real address, set here and nowhere else
        head.Append("Connection: close\r\n\r\n");

        using var up = new TcpClient();
        await up.ConnectAsync(IPAddress.Loopback, target, cts.Token);
        up.NoDelay = true;
        var us = up.GetStream();
        var hb = Encoding.Latin1.GetBytes(head.ToString());
        await us.WriteAsync(hb, cts.Token);
        if (n > end) await us.WriteAsync(buf.AsMemory(end, n - end), cts.Token);   // the start of a request body that came with the head

        using var pc = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        var up2 = CopyLimited(cs, us, MaxUpload - Math.Max(0, n - end), pc.Token);   // visitor -> server (a login form): never more than MaxUpload bytes in total
        var down = us.CopyToAsync(cs, 81920, pc.Token);   // server -> visitor (page or file)
        try { await down; } catch { }
        pc.Cancel();
        try { await up2; } catch { }
    }

    static async Task CopyLimited(Stream from, Stream to, long max, CancellationToken ct)
    {
        var b = new byte[8192]; long total = 0;
        while (total < max)
        {
            int r = await from.ReadAsync(b.AsMemory(0, (int)Math.Min(b.Length, max - total)), ct);
            if (r <= 0) return;
            await to.WriteAsync(b.AsMemory(0, r), ct); total += r;
        }
        // limit reached: the rest is not forwarded (the connection is closed when the answer is done)
    }

    public void Dispose()
    {
        lock (netLock) { if (closed) return; closed = true; try { netTimer?.Dispose(); } catch { } }
        try { if (onNet != null) NetworkChange.NetworkAddressChanged -= onNet; } catch { }
        try { l?.Stop(); } catch { }
        try { cts.Cancel(); } catch { }   // also ends the connections that are still passing a download
    }
}
