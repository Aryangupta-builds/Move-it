using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MoveIt;

// Local Chat, optional automatic router port (Phase 9D). OFF by default and only possible while remote access is ON: it is a separate switch the person turns on in the remote access dialog.
// What it does: it asks the home router (UPnP, the standard "Internet Gateway Device" protocol) to forward ONE port (the chat port) to this laptop, so a paired device outside the home can connect
// directly without a relay or a manual port-forward. What it does NOT do: it never talks to anything outside the local network (only to the router, found on a private address), it does not use a server
// of its own, and it asks for a short lease (at most 10 minutes, renewed while remote access is on), so a crash cannot leave the port open for long. The mapping is removed when remote access
// ends or is turned off, when this switch is turned off, or when chat stops. Routers that only offer permanent mappings are NOT used. The answers of the router are treated as untrusted:
// only a private router address that matches the one that answered is ever contacted, replies are size limited and XML is read with DTDs prohibited.
// Honest limits: many routers have UPnP switched off, and some internet providers give several customers one shared address (CGNAT); then the port cannot be reached from outside
// (the status says so). Everything that passes through the port is still the same signed handshake and end-to-end encrypted channel as anywhere else.
public static class ChatUpnp
{
    /// what is going on, in words for the person (empty = not used)
    public static string Status { get; private set; } = "";
    public static event Action? StatusChanged;
    static void SetStatus(string s) { if (Status == s) return; Status = s; try { StatusChanged?.Invoke(); } catch { } }

    sealed record Gateway(Uri Control, string Service, IPAddress Router, IPAddress Local);

    static readonly object gate = new();
    static CancellationTokenSource? run;
    static volatile Gateway? mapped;   // the mapping that is open right now (so it can be removed when the program ends)

    static ChatUpnp()
    {
        // the program ends normally (window closed, Windows shutting down): take the port away at once instead of waiting for the lease to run out
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            var g = mapped; if (g == null) return;
            try { using var t = new CancellationTokenSource(2500); Call(g, "DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + ChatEngine.Port + "</NewExternalPort><NewProtocol>TCP</NewProtocol>", t.Token).Wait(2500); } catch { }
        };
    }
    static readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(4) }) { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 262144 };

    /// starts or stops the mapping to match the settings: [chatRunning] and remote access ON and this switch ON. Called whenever any of that changes.
    public static void Refresh(bool chatRunning)
    {
        var want = chatRunning && ChatRemote.Upnp;
        lock (gate)
        {
            if (want && run != null) return;
            if (!want)
            {
                if (run != null) { var old = run; run = null; try { old.Cancel(); } catch { } }   // the loop removes the mapping
                else SetStatus("");
                return;
            }
            var cts = new CancellationTokenSource(); run = cts;
            _ = Task.Run(() => Loop(cts));
        }
    }

    /// the network changed: the router or this laptop's address may be different now, so the mapping is made again
    public static void Restart(bool chatRunning)
    {
        lock (gate) { if (run != null) { var old = run; run = null; try { old.Cancel(); } catch { } } }
        Refresh(chatRunning);
    }

    static int LeaseSeconds()
    {
        var left = ChatRemote.RemainingMs / 1000;
        return left <= 0 ? 0 : (int)Math.Min(600, left + 30);   // never longer than remote access itself lasts, and never more than 10 minutes
    }

    static async Task Loop(CancellationTokenSource cts)
    {
        var ct = cts.Token; Gateway? gw = null; var added = false; var backoff = 5000; var port = ChatEngine.Port;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (gw == null) { SetStatus("Looking for the router..."); gw = await Discover(ct); }
                    if (gw == null) { SetStatus(LocalAddresses().Count == 0 ? "This device has no Wi-Fi or cable connection with a private address, so there is no router to ask." : "No router with UPnP was found. Turn UPnP on in the router, or open the port by hand (port " + port + ")."); await Task.Delay(backoff, ct); backoff = Math.Min(backoff * 2, 120_000); continue; }
                    var secs = LeaseSeconds();
                    if (secs <= 0) break;   // remote access is over
                    var args = "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>TCP</NewProtocol><NewInternalPort>" + port + "</NewInternalPort><NewInternalClient>" + gw.Local + "</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>Move It chat</NewPortMappingDescription><NewLeaseDuration>" + secs + "</NewLeaseDuration>";
                    var (err, _) = await Call(gw, "AddPortMapping", args, ct);
                    if (err != 0)
                    {
                        SetStatus(Explain(err)); if (err < 0 || err == 725) gw = null;   // not reachable now, or only permanent mappings: look again later, never use a permanent one
                        await Task.Delay(backoff, ct); backoff = Math.Min(backoff * 2, 120_000); continue;
                    }
                    added = true; mapped = gw; backoff = 5000;
                    string? ext = null;
                    try { var (e2, doc) = await Call(gw, "GetExternalIPAddress", "", ct); if (e2 == 0) ext = doc?.Descendants().FirstOrDefault(x => x.Name.LocalName == "NewExternalIPAddress")?.Value.Trim(); } catch (OperationCanceledException) { throw; } catch { }
                    SetStatus(Describe(ext, port));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(30, secs / 2)), ct);   // renewed halfway through the lease
                }
                catch (OperationCanceledException) { break; }
                catch { gw = null; SetStatus("The router did not answer."); try { await Task.Delay(backoff, ct); } catch { break; } backoff = Math.Min(backoff * 2, 120_000); }
            }
        }
        finally
        {
            bool last; lock (gate) { last = run == null || ReferenceEquals(run, cts); if (ReferenceEquals(run, cts)) run = null; }   // a newer run (network change) makes its own mapping
            if (added && gw != null && last)
            {
                mapped = null;
                try { using var t = new CancellationTokenSource(4000); await Call(gw, "DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>TCP</NewProtocol>", t.Token); } catch { }
            }
            if (last) SetStatus("");
        }
    }

    static string Describe(string? ext, int port)
    {
        if (!IPAddress.TryParse(ext, out var ip)) return "Router port " + port + " is open (the router did not tell its public address).";
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && (ChatPairNet.IsPrivate(ip) || (b[0] == 100 && (b[1] & 0xC0) == 64)))
            return "The router opened port " + port + ", but its address (" + ip + ") is not a public one: your internet provider shares one address between customers, so nobody outside can reach it. Use a relay or a VPN.";
        return "Router port " + port + " is open. From outside, this laptop is " + ip + ":" + port + ". It closes when remote access ends.";
    }

    static string Explain(int err) => err switch
    {
        -1 => "The router did not answer.",
        718 => "That port is already used by another device on the network.",
        725 => "The router only allows permanent port mappings. Move It does not use those.",
        606 or 729 => "The router does not allow this (UPnP control is probably disabled).",
        _ => "The router refused the request (code " + err + ")."
    };

    // ---- finding the router ----

    static List<IPAddress> LocalAddresses()
    {
        var r = new List<IPAddress>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var name = (n.Name + " " + n.Description).ToLowerInvariant();
                if (name.Contains("virtual") || name.Contains("vmware") || name.Contains("vethernet") || name.Contains("hyper-v") || name.Contains("vbox") || name.Contains("bluetooth")) continue;
                foreach (var u in n.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && ChatPairNet.IsPrivate(u.Address) && !u.Address.ToString().StartsWith("169.254.")) r.Add(u.Address);
            }
        }
        catch { }
        return r.Take(4).ToList();
    }

    static IPAddress? GatewayOf(IPAddress local)
    {
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                var p = n.GetIPProperties();
                if (!p.UnicastAddresses.Any(u => u.Address.Equals(local))) continue;
                return p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && ChatPairNet.IsPrivate(a));
            }
        }
        catch { }
        return null;
    }

    static async Task<Gateway?> Discover(CancellationToken ct)
    {
        foreach (var local in LocalAddresses())
        {
            ct.ThrowIfCancellationRequested();
            try { var g = await DiscoverOn(local, ct); if (g != null) return g; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        return null;
    }

    static async Task<Gateway?> DiscoverOn(IPAddress local, CancellationToken ct)
    {
        using var udp = new UdpClient(new IPEndPoint(local, 0));
        try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2); } catch { }
        var gate4 = GatewayOf(local);   // also asked directly (not only by multicast): a firewall that drops multicast does not stop that
        foreach (var version in new[] { "1", "2" })
        {
            var msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:" + version + "\r\n\r\n");
            await udp.SendAsync(msg, msg.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            if (gate4 != null) await udp.SendAsync(msg, msg.Length, new IPEndPoint(gate4, 1900));
        }
        var end = Environment.TickCount64 + 3000; var tried = 0;
        while (Environment.TickCount64 < end && tried < 4)
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter((int)Math.Max(100, end - Environment.TickCount64));
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(t.Token); }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; break; }
            if (!ChatPairNet.IsPrivate(r.RemoteEndPoint.Address)) continue;   // only a device on a private network is ever asked
            var text = Encoding.ASCII.GetString(r.Buffer, 0, Math.Min(r.Buffer.Length, 2048));
            var loc = Header(text, "LOCATION");
            if (!Uri.TryCreate(loc, UriKind.Absolute, out var u) || u.Scheme != "http" || !IPAddress.TryParse(u.Host, out var h) || !h.Equals(r.RemoteEndPoint.Address)) continue;   // the description must come from the very device that answered
            tried++;
            var g = await Describe(u, r.RemoteEndPoint.Address, local, ct);
            if (g != null) return g;
        }
        return null;
    }

    static string? Header(string text, string name)
    {
        foreach (var l in text.Split('\n'))
        {
            var i = l.IndexOf(':');
            if (i > 0 && l.Substring(0, i).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return l.Substring(i + 1).Trim();
        }
        return null;
    }

    static XDocument? ParseXml(string text)
    {
        try
        {
            using var sr = new StringReader(text);
            using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 300_000 });
            return XDocument.Load(xr);
        }
        catch { return null; }
    }

    static async Task<Gateway?> Describe(Uri location, IPAddress router, IPAddress local, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(location, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var doc = ParseXml(await resp.Content.ReadAsStringAsync(ct));
            if (doc == null) return null;
            var baseText = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "URLBase")?.Value.Trim();
            var baseUri = Uri.TryCreate(baseText, UriKind.Absolute, out var b) && b.Scheme == "http" ? b : location;
            foreach (var s in doc.Descendants().Where(x => x.Name.LocalName == "service"))
            {
                var type = s.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value.Trim() ?? "";
                if (type is not ("urn:schemas-upnp-org:service:WANIPConnection:1" or "urn:schemas-upnp-org:service:WANIPConnection:2" or "urn:schemas-upnp-org:service:WANPPPConnection:1")) continue;
                var ctl = s.Elements().FirstOrDefault(x => x.Name.LocalName == "controlURL")?.Value.Trim();
                if (string.IsNullOrEmpty(ctl) || !Uri.TryCreate(baseUri, ctl, out var cu) || cu.Scheme != "http" || !IPAddress.TryParse(cu.Host, out var ch) || !ch.Equals(router)) continue;   // the control address must be the router itself
                return new Gateway(cu, type, router, local);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return null;
    }

    /// one SOAP action. Err: 0 = done, -1 = no (usable) answer, otherwise the UPnP error code of the router.
    static async Task<(int Err, XDocument? Doc)> Call(Gateway g, string action, string args, CancellationToken ct)
    {
        var body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" + action + " xmlns:u=\"" + g.Service + "\">" + args + "</u:" + action + "></s:Body></s:Envelope>";
        using var req = new HttpRequestMessage(HttpMethod.Post, g.Control) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        req.Headers.TryAddWithoutValidation("SOAPAction", "\"" + g.Service + "#" + action + "\"");
        try
        {
            using var resp = await http.SendAsync(req, ct);
            var doc = ParseXml(await resp.Content.ReadAsStringAsync(ct));
            if (resp.IsSuccessStatusCode) return (0, doc);
            var code = doc?.Descendants().FirstOrDefault(x => x.Name.LocalName == "errorCode")?.Value.Trim();
            return (int.TryParse(code, out var n) && n > 0 ? n : -1, doc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return (-1, null); }
    }
}
