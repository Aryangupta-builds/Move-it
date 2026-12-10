using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MoveIt;

// ===== NETWORK INTELLIGENCE (Task 6) =====
// What is here: (1) the list of network paths this laptop can really use, built on Connections.Detect (same filters: no virtual adapters, no tunnels, Bluetooth is never used),
// (2) route measurement and the automatic choice of the best route, (3) a stability monitor for the running connection (round trip, resent data, adapter state) that only LIMITS the stream count of the
// adaptive engine, never raises or forces it.
// Rules: a negotiated link speed is shown as "negotiated" and is never used as a measured number. Every speed here comes from a real test or from Windows' own TCP statistics.
// No new protocol messages are needed for the route choice itself: it uses the existing probe connection (same pairing code, same encryption). Multi-path striping is NOT implemented (see the notes in Transfer.cs / the report).

/// <summary>One usable network adapter with an IPv4 address. NegotiatedBps is what the adapter reports (bits per second), NOT a measurement.</summary>
public sealed record NetPath(string Name, string Kind, IPAddress Local, IPAddress Mask, bool HasGateway, bool PhoneUsb, long NegotiatedBps, bool WifiDirectLikely)
{
    public bool Wired => Kind is "Wired (USB network)" or "Ethernet";
    /// <summary>Plain words for the user. "Wi-Fi Direct" is only a guess from the usual group address range of Android, so it says "likely".</summary>
    public string Label => (PhoneUsb ? "USB tethering" : WifiDirectLikely ? "Wi-Fi (Wi-Fi Direct group, likely)" : Kind == "Wired (USB network)" ? "USB network cable" : Kind) + " (" + Name + ")";
}

public static class NetPaths
{
    /// <summary>Every adapter that is up, has an IPv4 address and is allowed by Connections.Detect (CanCarryTransfer). Blocking (asks Windows): call it from a worker thread.</summary>
    public static List<NetPath> Discover()
    {
        var list = new List<NetPath>();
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
                var b = u.Address.GetAddressBytes();
                bool wfd = link.Kind == "Wi-Fi" && b[0] == 192 && b[1] == 168 && b[2] == 49;   // Android's usual Wi-Fi Direct group range: a hint for the label only
                list.Add(new NetPath(ni.Name, link.Kind, u.Address, u.IPv4Mask, gateway, phone, link.LinkSpeedBps, wfd));
            }
        }
        catch { }
        return list;
    }

    public static bool SameSubnet(IPAddress local, IPAddress mask, string ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        var x = a.GetAddressBytes(); var y = local.GetAddressBytes(); var m = mask.GetAddressBytes();
        if (m.All(v => v == 0)) return false;
        for (int i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
        return true;
    }

    public static NetPath? ForLocal(string? localIp) => localIp == null ? null : Discover().FirstOrDefault(x => x.Local.ToString() == localIp);

    // The adapter address Windows itself would use to reach host (UDP connect sends no data). Binding a source address does not force Windows to use that adapter
    // (it picks the interface from its routing table), so two adapters on the same subnet are one route, not two.
    internal static string? WindowsChoice(string host)
    {
        try { using var u = new UdpClient(); u.Connect(host, Net.Port); return ((IPEndPoint)u.Client.LocalEndPoint!).Address.ToString(); }
        catch { return null; }
    }
}

public sealed record RouteOption(NetPath Path, string PeerIp, SpeedResult? Test, string? Failure)
{
    /// <summary>Bytes per second this laptop could SEND on this route in the short test (the direction of a file transfer), reduced to half when pings were lost or the delay varied a lot. 0 = no usable test.</summary>
    public double Score => Test == null || Test.UploadBps <= 0 ? 0 : Test.UploadBps * (Test.LostPings > 0 || Test.JitterMs > 50 ? 0.5 : 1.0);
}
public sealed record RouteChoice(RouteOption Best, IReadOnlyList<RouteOption> All, string Explanation);

public static class NetRoutes
{
    public const int TestMb = 8;   // size of the short test in each direction (the receiver accepts up to 64 MB)
    static readonly object gate = new();
    static readonly Dictionary<string, (double Bps, long At)> measured = new();   // key = local IP; the upload speed that the route test measured there

    /// <summary>The upload speed measured on the route that uses this local address (0 = not measured in the last 10 minutes).</summary>
    public static double MeasuredBps(string? localIp)
    {
        if (localIp == null) return 0;
        lock (gate) return measured.TryGetValue(localIp, out var m) && Environment.TickCount64 - m.At < 600_000 ? m.Bps : 0;
    }

    /// <summary>Highest adaptive tier (0..4; streams 1,1,2,4,6) that makes sense on this route: more streams cannot help a slow link. 4 = no limit (nothing measured or a fast link).
    /// The values are chosen limits, not benchmarks. It only ever lowers what the adaptive engine may use.</summary>
    public static int TierCap(string? localIp)
    {
        double b = MeasuredBps(localIp);
        return b <= 0 ? 4 : b < 4e6 ? 1 : b < 20e6 ? 2 : 4;
    }

    /// <summary>Routes = (adapter, address of the other laptop) where the address is on the adapter's own network. One route per peer address: when two adapters reach the same address, only the one Windows really uses counts.</summary>
    public static List<(NetPath Path, string PeerIp)> Pairs(IEnumerable<NetPath> allowed, IEnumerable<string> peerIps)
    {
        var res = new List<(NetPath, string)>(); var list = allowed.ToList();
        foreach (var ip in peerIps.Distinct())
        {
            var on = list.Where(p => NetPaths.SameSubnet(p.Local, p.Mask, ip)).ToList();
            if (on.Count == 0) continue;
            string? pick = on.Count > 1 ? NetPaths.WindowsChoice(ip) : null;
            res.Add((on.FirstOrDefault(p => p.Local.ToString() == pick) ?? on[0], ip));
        }
        return res;
    }

    /// <summary>Measures every route one after the other with the existing probe connection (latency from pings, speed from a short real transfer in both directions, nothing is stored on the other laptop) and returns the best one.
    /// A route is rejected when it fails, or when another device answers (the random instance id of the other Move It, or its name when it is an older version without one, must match).
    /// Returns null when no route could be measured. Cancellation is thrown.</summary>
    public static async Task<RouteChoice?> ChooseAsync(IReadOnlyList<(NetPath Path, string PeerIp)> pairs, string code, string? expectInst, string expectName, CancellationToken ct)
    {
        var all = new List<RouteOption>();
        foreach (var (path, ip) in pairs)
        {
            ct.ThrowIfCancellationRequested();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(12));
            SpeedResult? r = null; string? fail = null;
            try { r = await Sender.SpeedTest(ip, code, TestMb, to.Token, path.Local.ToString()); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { fail = "the test timed out"; }
            catch (Exception ex) { fail = ex.Message; }
            if (r != null)
            {
                bool sameDevice = expectInst != null && r.PeerInst != null ? expectInst == r.PeerInst : expectName.Length == 0 || string.Equals(r.PeerName, expectName, StringComparison.OrdinalIgnoreCase);
                if (!sameDevice) { fail = "another device answered on this address"; r = null; }
                else if (r.UploadBps <= 0) { fail = "no speed could be measured"; r = null; }
            }
            var opt = new RouteOption(path, ip, r, fail); all.Add(opt);
            if (r != null) lock (gate) measured[path.Local.ToString()] = (r.UploadBps, Environment.TickCount64);
        }
        var ok = all.Where(o => o.Test != null).OrderByDescending(o => o.Score).ToList();
        if (ok.Count == 0) return null;
        // routes within 10% of the fastest count as equal: then the lower delay wins, then a cable over wireless (steadier)
        var best = ok.Where(o => o.Score >= ok[0].Score * 0.9).OrderBy(o => o.Test!.LatencyMs < 0 ? double.MaxValue : o.Test.LatencyMs).ThenBy(o => o.Path.Wired ? 0 : 1).First();
        var sb = new System.Text.StringBuilder();
        foreach (var o in all)
            sb.AppendLine(o.Test != null ? $"{o.Path.Label} to {o.PeerIp}: {o.Test.UploadBps / 1e6:0.0} MB/s sending, {(o.Test.LatencyMs < 0 ? "no" : o.Test.LatencyMs.ToString("0.#"))} ms delay"
                                         : $"{o.Path.Label} to {o.PeerIp}: not usable ({o.Failure})");
        sb.Append($"Using {best.Path.Label}. Speeds come from a short {TestMb} MB test of each route, not from the adapter's negotiated speed. Combining two networks does not add up their speeds, so only one route is used.");
        return new RouteChoice(best, all, sb.ToString());
    }
}

public enum LinkHealth { Unknown, Stable, Degraded, Unstable, Lost }

/// <summary>What the monitor saw last. Warning is empty while the link is fine (the UI shows it only when there is something to say).</summary>
public sealed record LinkSnapshot(LinkHealth State, string Path, double RttMs, double BestRttMs, double ResentPercent, int Drops)
{
    public string Warning => State switch
    {
        LinkHealth.Unstable => "The connection is unstable (long delays or resent data). Move It uses fewer parallel streams until it settles.",
        LinkHealth.Lost => "The network adapter of this transfer reports that the link is down. Finished files are kept; the transfer can be resumed when the link is back.",
        _ => ""
    };
    public string Text => $"{Path}: {State.ToString().ToLowerInvariant()}" + (RttMs > 0 ? $", round trip {RttMs:0.#} ms (best {BestRttMs:0.#} ms), {ResentPercent:0.0}% resent" : "") + (Drops > 0 ? $", link lost {Drops}x" : "");
}

/// <summary>Watches the sending connection of one transfer every 2 seconds with Windows' own TCP statistics (Adaptive.ReadTcp, the same source the adaptive engine uses) and the state of the adapter.
/// It never changes anything on the wire. Its one effect: it tells the adaptive session the highest tier that suits the route (SetNetworkCap). A cap falls after two bad samples in a row and is lifted only after five good ones,
/// and it is never applied when the person chose a performance profile by hand (the adaptive engine ignores it then). Dispose ends the timer; the socket is not touched after that.</summary>
public sealed class NetMonitor : IDisposable
{
    static volatile LinkSnapshot? latest;
    public static LinkSnapshot? Latest => latest;

    readonly Socket? sock; readonly AdaptiveSession ati; readonly CancellationTokenSource cts = new(); readonly string? localIp; int drops;

    NetMonitor(Socket? sock, AdaptiveSession ati)
    {
        this.sock = sock; this.ati = ati;
        string? ip = null; try { ip = (sock?.LocalEndPoint as IPEndPoint)?.Address.ToString(); } catch { }
        localIp = ip;
        _ = Task.Run(Loop);
    }

    public static NetMonitor Start(Socket? sock, AdaptiveSession ati) => new(sock, ati);

    async Task Loop()
    {
        var ct = cts.Token;
        try
        {
            var kind = NetPaths.ForLocal(localIp);   // one look at the adapter list, not one per sample
            string label = kind?.Label ?? "Network";
            ati.SetNetworkCap(NetRoutes.TierCap(localIp));
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            Adaptive.TcpFacts? prev = null; int badRun = 0, goodRun = 0, liveCap = 4; bool lost = false;
            while (await timer.WaitForNextTickAsync(ct))
            {
                bool down = WiredStatus.WiredLost(localIp);   // the adapter that owns our address is gone or not up (works for Wi-Fi and cable alike)
                var t = Adaptive.ReadTcp(sock);
                double ratio = 0; bool spike = false;
                if (t is { } cur)
                {
                    if (prev is { } p0 && cur.BytesOut > p0.BytesOut) ratio = (double)(cur.Retrans - Math.Min(cur.Retrans, p0.Retrans)) * 1460 / (cur.BytesOut - p0.BytesOut);
                    spike = cur.RttMs > 20 && cur.MinRttMs > 0 && cur.RttMs > 3 * cur.MinRttMs;   // queueing delay: far above the best round trip seen
                    prev = cur;
                }
                bool bad = down || ratio > 0.02 || spike;
                LinkHealth st;
                if (down) { if (!lost) drops++; lost = true; goodRun = 0; badRun++; st = LinkHealth.Lost; }
                else if (bad) { lost = false; goodRun = 0; badRun++; st = badRun >= 2 ? LinkHealth.Unstable : LinkHealth.Degraded; }
                else { lost = false; badRun = 0; goodRun++; st = t == null ? LinkHealth.Unknown : LinkHealth.Stable; }
                if (badRun >= 2) liveCap = 2; else if (goodRun >= 5) liveCap = 4;
                ati.SetNetworkCap(Math.Min(NetRoutes.TierCap(localIp), liveCap));
                latest = new LinkSnapshot(st, label, t?.RttMs ?? 0, t?.MinRttMs ?? 0, ratio * 100, drops);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally { try { cts.Dispose(); } catch { } }
    }

    public void Dispose()
    {
        try { cts.Cancel(); } catch { }
        latest = null;
    }
}
