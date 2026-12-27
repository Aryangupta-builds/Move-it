using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MoveIt;

// Small web server so a phone/tablet (Android or iPhone) can scan the QR code and send files.
// Handshake: the page calls /hello with the pairing code; /status doubles as keep-alive + cancel signal;
// /up uploads one file; /cancel and /done close a batch. All endpoints require the pairing code.
public partial class WebShare
{
    public const int Port = 50507;

    sealed class Batch { public bool Cancelled, CancelRaised; public Task<bool>? Ask; public long Done, Used; public List<ReceivedFile> Files = new(); public HashSet<long> PackDone = new(); }
    int uidSeq; readonly Dictionary<int, long> live = new();   // bytes received so far of every upload running right now (the phone may send several files at once)
    void Report(Batch b, int uid, long got, long batchTotal, string name, int idx, int count)
    {
        long sum; lock (gate) { if (got >= 0) live[uid] = got; sum = b.Done; foreach (var v in live.Values) sum += v; }
        lastTotal = batchTotal; lastName = name; lastIdx = idx; lastCount = count;
        RxLog.Write("WebShare.Report", $"uid={uid} got={got} sum={sum} total={batchTotal} file={idx}/{count} name={name}");
        prog(new(sum, batchTotal, 0, name, idx, count));
    }

    // What the PC has really received so far (used by the receive screen as a backup poll, so the screen never depends on one event arriving)
    public Prog? Snapshot()
    {
        lock (gate)
        {
            if (curBatch == null || !batches.TryGetValue(curBatch, out var b)) return null;
            long sum = b.Done; foreach (var v in live.Values) sum += v;
            return new Prog(sum, Math.Max(lastTotal, sum), 0, lastName, lastIdx, lastCount);
        }
    }
    long lastTotal; string lastName = ""; int lastIdx, lastCount;

    readonly string code, dest, devName;
    readonly Action<RxEvent> raise; readonly Action<Prog> prog;
    readonly CancellationTokenSource cts = new();
    readonly object gate = new();
    readonly Dictionary<string, (byte[] key, long used)> encKeys = new();   // session id -> phone-to-laptop session key (WebEnc.cs)
    public bool Encrypted { get; private set; }            // true once an upload arrived encrypted
    readonly Dictionary<string, Batch> batches = new();
    readonly HashSet<CancellationTokenSource> uploads = new();
    string? curBatch; bool connected; string peerName = "", peerType = ""; long lastSeen;

    // ---- Android-to-PC migration (companion app protocol, see ANDROID_PROTOCOL.md) ----
    public Action<string>? ScanReceived;      // the companion app posted its scan result (JSON)
    public Func<string>? PlanProvider;        // JSON plan the companion should upload (null = no plan yet)
    public Action<int, string, bool, string>? ScanProgress;   // companion's scan progress: percent, text, is a tablet, stage (perm / scan / choose)
    public bool Cable;                        // the link is a USB cable (tethering), not WiFi: only changes the wording on the phone page
    bool androidBusy;                         // a companion upload is running: a short break in the connection is tolerated
    // Companion\MoveIt-Companion.apk next to MoveIt.exe (built by the android-companion workflow, copied in by the project file / installer)
    public static string? ApkPath()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "Companion", "MoveIt-Companion.apk"); if (File.Exists(p)) return p;
        var d = OnDemandBinaries.ApkPath; return OnDemandBinaries.CanDownloadApk && File.Exists(d) ? d : null;   // the copy fetched on demand (SHA-256 checked when it was fetched and again before every use of TryEnsure)
    }
    public bool Companion { get; private set; }   // true once a MoveItAndroid/ client talked to us (a browser never sets this)
    public string PhoneSpeed = "";   // text from the phone after a migration (shown in the report)
    public string CurCat { get; private set; } = "";
    readonly Dictionary<string, (int Ok, int Failed, long Bytes)> catStats = new();
    public Dictionary<string, (int Ok, int Failed, long Bytes)> CatStats() { lock (gate) return new(catStats); }
    void AddStat(string cat, bool ok, long bytes)
    {
        if (cat == "") return;
        lock (gate) { catStats.TryGetValue(cat, out var v); catStats[cat] = ok ? (v.Ok + 1, v.Failed, v.Bytes + bytes) : (v.Ok, v.Failed + 1, v.Bytes); }
    }
    static readonly Dictionary<string, string> CatDirs = new()
    {
        ["images"] = "Images", ["videos"] = "Videos", ["audio"] = "Audio", ["documents"] = "Documents", ["contacts"] = "Contacts",
        ["calls"] = "Calls", ["messages"] = "Messages", ["settings"] = "Settings", ["homescreen"] = "HomeScreen"
    };
    TcpListener? l;

    public WebShare(string code, string dest, string devName, Action<RxEvent> raise, Action<Prog> prog)
    { this.code = code; this.dest = dest; this.devName = devName; this.raise = raise; this.prog = prog; }

    // set by the main window: shows "Connect a phone? Allow / Deny" on the laptop (used by /pair, no code or QR needed on the same network)
    public Func<string, string, Task<bool>>? AskPair { get; set; }   // (phone name, phone IP)
    public Func<string, int, long, string, Task<bool>>? ApproveUpload { get; set; }   // (sender, file count, total size, first file name): asked once per batch (RECEIVE > Website > From anywhere); null = no question
    public static bool? SenderIsWindows;   // platform of the browser asking to upload, for the popup logo
    int pairBusy;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> allowedIps = new();   // allowed once at /pair: not asked again this session
    long useClock;   // under gate: orders entries for least-recently-used eviction
    static void EvictOldest<T>(Dictionary<string, T> d, int cap, Func<T, long> used) { while (d.Count >= cap) d.Remove(d.MinBy(x => used(x.Value)).Key); }
    bool turboOn;
    // the port of a server that was just closed can take a moment to free up
    public void StartWithRetry()
    {
        for (int i = 0; ; i++)
        {
            try { Start(); return; }
            catch (SocketException x) when (i < 5 && x.SocketErrorCode == SocketError.AddressAlreadyInUse) { Thread.Sleep(300); }
        }
    }

    public static string StartError(Exception ex) => (ex as SocketException)?.SocketErrorCode switch
    {
        SocketError.AddressAlreadyInUse => $"Port {Port} is already used by another program or by another Move It window. Close it and try again.",
        SocketError.AccessDenied => $"Windows has blocked port {Port} (often reserved by Hyper-V or WSL). Restart the laptop, or install Move It again for all users.",
        _ => "Could not start phone sharing: " + ex.Message,
    };

    public void Start() { if (!turboOn) { turboOn = true; Turbo.On(); Nearby.ReceiverOn(); Nearby.SetCode(code); } try { ThreadPool.GetMinThreads(out var mw, out var mi); if (mw < 64) ThreadPool.SetMinThreads(64, Math.Max(mi, 64)); } catch { } l = new TcpListener(IPAddress.Any, Port); try { l.Server.ReceiveBufferSize = 1 << 22; } catch { } try { l.Start(); } catch { if (turboOn) { turboOn = false; Turbo.Off(); Nearby.ReceiverOff(); } try { l.Stop(); } catch { } l = null; throw; } _ = Task.Run(Loop); _ = Task.Run(Watch); }   // big receive window is chosen when the connection starts, so it is set on the listener
    public void Stop() { if (turboOn) { turboOn = false; Turbo.Off(); Nearby.ReceiverOff(); Nearby.SetCode(null); } cts.Cancel(); CancelUploads(); DropParts(""); try { l?.Stop(); } catch { } }

    // PC-side cancel: marks the running batch cancelled; the phone learns about it from its next /status poll.
    public void CancelTransfer()
    {
        bool raiseIt = false;
        lock (gate)
        {
            if (curBatch != null && batches.TryGetValue(curBatch, out var b)) { b.Cancelled = true; raiseIt = !b.CancelRaised; b.CancelRaised = true; }
            androidBusy = false;
        }
        CancelUploads();
        if (raiseIt) raise(new(RxState.Cancelled, "Transfer cancelled", peerName, peerType));
    }

    void CancelUploads()
    {
        CancellationTokenSource[] arr; lock (gate) arr = uploads.ToArray();
        foreach (var u in arr) { try { u.Cancel(); } catch { } }
    }

    async Task Loop()
    {
        while (!cts.IsCancellationRequested)
        {
            try { var c = await l!.AcceptTcpClientAsync(cts.Token); c.NoDelay = true; try { c.ReceiveBufferSize = 1 << 22; c.SendBufferSize = 1 << 21; } catch { } _ = Task.Run(() => Handle(c)); }
            catch { break; }
        }
    }

    // Phone stopped talking to us (closed the tab, left the WiFi, locked the screen for long)
    async Task Watch()
    {
        while (!cts.IsCancellationRequested)
        {
            try { await Task.Delay(2000, cts.Token); } catch { break; }
            bool drop = false;
            lock (gate) { if (connected && Environment.TickCount64 - lastSeen > (androidBusy ? 75000 : 12000)) { connected = false; drop = true; } }
            if (drop) raise(new(RxState.Disconnected, "The phone disconnected", peerName, peerType));
        }
    }

    static (string name, string type) Describe(string ua)
    {
        if (ua.StartsWith("MoveItAndroid/"))
        {
            var cm = Regex.Match(ua, @"\(([^)]*)\)"); var cmodel = cm.Success ? cm.Groups[1].Value.Trim() : "";
            return (cmodel.Length > 1 ? cmodel : "Android device", "Phone");
        }
        if (ua.Contains("iPad")) return ("iPad", "Tablet");
        if (ua.Contains("iPhone")) return ("iPhone", "Phone");
        if (ua.Contains("Android"))
        {
            var m = Regex.Match(ua, @"Android [^;]+; ([^;)]+)");
            var model = m.Success ? Regex.Replace(m.Groups[1].Value, @"\s*Build/.*$", "").Trim() : "";
            if (model.Length <= 1) model = "Android device";
            return (model, ua.Contains("Mobile") ? "Phone" : "Tablet");
        }
        if (ua.Contains("Windows") || ua.Contains("Macintosh") || ua.Contains("X11") || ua.Contains("CrOS")) return ("Computer", "Laptop / PC");
        return ("Device", "Phone / tablet");
    }

    void Touch(string ua)
    {
        bool first;
        lock (gate)
        {
            lastSeen = Environment.TickCount64; first = !connected;
            if (ua.StartsWith("MoveItAndroid/")) Companion = true;
            if (first) { connected = true; (peerName, peerType) = Describe(ua); }
        }
        if (first) raise(new(RxState.Connected, $"Connected to {peerName}", peerName, peerType));
    }

    bool CodeOk(string? given, TcpClient from)
    {
        EndPoint? ep = null; try { ep = from.Client.RemoteEndPoint; } catch { }
        if (PairGuard.Blocked(ep)) return false;
        if (given != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(code))) return true;
        if (!string.IsNullOrEmpty(given)) PairGuard.Failed(ep, given);
        return false;
    }

    Batch GetBatch(string id, bool create = true)
    {
        lock (gate)
        {
            if (!batches.TryGetValue(id, out var b))
            {
                if (!create) return new Batch();
                EvictOldest(batches, 50, v => v.Used);
                b = new Batch(); batches[id] = b;
            }
            b.Used = ++useClock;
            if (create) curBatch = id;
            return b;
        }
    }

    static string Q(string pathAndQuery, string key)
    {
        int i = pathAndQuery.IndexOf('?'); if (i < 0) return "";
        foreach (var kv in pathAndQuery[(i + 1)..].Split('&'))
        {
            int e = kv.IndexOf('=');
            if (e > 0 && kv[..e] == key) return Uri.UnescapeDataString(kv[(e + 1)..]);
        }
        return "";
    }

    static long Num(Dictionary<string, string> h, string k) => h.TryGetValue(k, out var v) && long.TryParse(v, out var n) && n >= 0 ? n : 0;

    const int HeadMax = 16384;
    const int KeepAliveIdleMs = 65000;   // a kept connection that sends no new request for this long is closed (the app stops reusing one after 15 s)

    // One connection may carry many uploads (HTTP keep-alive): no new TCP handshake and no new slow start for every file.
    // Only /up and /pack stay open, only when the client asked for "Connection: keep-alive", and only after a 200 answer with the whole body read.
    // Everything else is answered with "Connection: close" exactly as before.
    async Task Handle(TcpClient c)
    {
        using (c)
        {
            var head = System.Buffers.ArrayPool<byte>.Shared.Rent(HeadMax);   // pooled: not a new 16 KB array for every connection
            try
            {
                var s = c.GetStream();
                int have = 0;   // bytes already in `head` that belong to the next request
                for (bool firstRequest = true; !cts.IsCancellationRequested; firstRequest = false)
                {
                    int end = Find(head, have);
                    using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                    {
                        if (!firstRequest) idle.CancelAfter(KeepAliveIdleMs);
                        while (end < 0 && have < HeadMax)
                        {
                            int n = await s.ReadAsync(head.AsMemory(have, HeadMax - have), idle.Token); if (n == 0) return; have += n;
                            end = Find(head, have);
                        }
                    }
                    if (end < 0) return;
                    var (keep, used) = await Serve(c, s, head, have, end);
                    if (!keep) return;
                    have -= used;
                    if (have > 0) Buffer.BlockCopy(head, used, head, 0, have);
                }
            }
            catch { }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(head); }
        }
    }

    // answers ONE request. keep = the connection can take the next one; used = how many bytes of `buf` this request consumed
    async Task<(bool keep, int used)> Serve(TcpClient c, NetworkStream s, byte[] buf, int len, int end)
    {
        var lines = Encoding.ASCII.GetString(buf, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return default;
        var h = new Dictionary<string, string>();
        foreach (var ln in lines.Skip(1)) { int i = ln.IndexOf(':'); if (i > 0) h[ln[..i].Trim().ToLower()] = ln[(i + 1)..].Trim(); }
        var ua = h.GetValueOrDefault("user-agent", "");
        var route = first[1].Split('?')[0];

        if (first[0] == "GET")
        {
            if (route == "/logo.png")
            {
                var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
                if (File.Exists(lp)) { await Reply(s, 200, "image/png", File.ReadAllBytes(lp)); return default; }
                await Reply(s, 404, "text/plain", "no logo"); return default;
            }
            if (route == "/offer" || route.StartsWith("/get/")) { await ServeOffer(c, s, first[1], h); return default; }
            if (route == "/pair")
            {
                // "Laptops nearby": the phone asks to connect. The person on the laptop taps Allow; only then the pairing code is handed over.
                if (AskPair == null || PairGuard.CoolingDown(c.Client.RemoteEndPoint) || Interlocked.Exchange(ref pairBusy, 1) == 1) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return default; }
                bool okPair = false;
                try
                {
                    var who = Uri.UnescapeDataString(Q(first[1], "n")); if (who.Length == 0 || who.Length > 60) who = "A phone";
                    string whoIp = ""; try { whoIp = (c.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address.MapToIPv4().ToString() ?? ""; } catch { }
                    okPair = await AskPair(who, whoIp).WaitAsync(TimeSpan.FromSeconds(40));
                }
                catch { okPair = false; }
                finally { PairGuard.Asked(c.Client.RemoteEndPoint, okPair); Interlocked.Exchange(ref pairBusy, 0); }
                if (okPair) allowedIps[IpOf(c)] = true;
                if (okPair) await Reply(s, 200, "application/json", "{\"ok\":true,\"code\":" + System.Text.Json.JsonSerializer.Serialize(code, AppJson.Default.String) + "}");
                else await Reply(s, 403, "application/json", "{\"ok\":false}");
                return default;
            }
            if (route == "/hello")
            {
                if (!CodeOk(Q(first[1], "c"), c)) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return default; }
                Touch(ua);
                string encPart = "";
                var phoneKey = Q(first[1], "k");
                if (phoneKey.Length > 0)
                {
                    try
                    {
                        var (srvPub, sid, sessKey) = WebEnc.Accept(Convert.FromBase64String(phoneKey), code);
                        lock (gate) { EvictOldest(encKeys, 200, v => v.used); encKeys[sid] = (sessKey, ++useClock); }
                        encPart = ",\"k\":\"" + Convert.ToBase64String(srvPub) + "\",\"sid\":\"" + sid + "\"";
                    }
                    catch { await Reply(s, 400, "application/json", "{\"ok\":false}"); return default; }   // encryption was asked for: never fall back to plain uploads
                }
                await Reply(s, 200, "application/json", "{\"ok\":true,\"name\":" + System.Text.Json.JsonSerializer.Serialize(devName, AppJson.Default.String) + encPart + "}"); return default;
            }
            if (route == "/status")
            {
                if (!CodeOk(Q(first[1], "c"), c)) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return default; }
                Touch(ua);
                bool cancel = false; long got = -1; var bid = Q(first[1], "b");
                lock (gate)
                {
                    if (bid != "" && batches.TryGetValue(bid, out var b))
                    {
                        cancel = b.Cancelled; got = b.Done;
                        foreach (var v in live.Values) got += v;   // bytes the PC has really received (the phone browser's own counter is only what it handed to its network buffer)
                    }
                }
                await Reply(s, 200, "application/json", "{\"ok\":true,\"cancel\":" + (cancel ? "true" : "false") + ",\"got\":" + got + "}"); return default;
            }
            if (route == "/android/prog")
            {
                if (!CodeOk(Q(first[1], "c"), c)) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return default; }
                Touch(ua);
                int.TryParse(Q(first[1], "p"), out var pp); var pt = Q(first[1], "s"); if (pt.Length > 80) pt = pt[..80];
                ScanProgress?.Invoke(Math.Clamp(pp, 0, 100), pt, Q(first[1], "t") == "1", Q(first[1], "g"));
                await Reply(s, 200, "application/json", "{\"ok\":true}"); return default;
            }
            if (route == "/android/plan")
            {
                if (!CodeOk(Q(first[1], "c"), c)) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return default; }
                Touch(ua);
                await Reply(s, 200, "application/json", PlanProvider?.Invoke() ?? "{\"ready\":false}"); return default;
            }
            if (route == "/moveit.apk")   // the Android companion app, served from this laptop (no internet needed); needs the pairing code
            {
                if (!CodeOk(Q(first[1], "c"), c)) { await Reply(s, 403, "text/plain", "Wrong code"); return default; }
                var ap = ApkPath();
                if (ap == null) { await Reply(s, 404, "text/plain", "The Android app file is not included in this copy of Move It."); return default; }
                await Reply(s, 200, "application/vnd.android.package-archive", File.ReadAllBytes(ap)); return default;
            }
            await Reply(s, 200, "text/html; charset=utf-8", Page.Replace("%%NAME%%", WebUtility.HtmlEncode(devName)).Replace("%%CABLE%%", Cable ? "true" : "false").Replace("%%VER%%", WebUtility.HtmlEncode(AppInfo.Version))); return default;
        }

        if (first[0] != "POST" || !h.TryGetValue("x-code", out var cd) || !CodeOk(cd, c))
        { await Reply(s, 403, "text/plain", "Wrong code"); return default; }
        var batchId = h.GetValueOrDefault("x-batch", "default");

        // The body is read through `req`: first the bytes that came with the header, then the network, never past Content-Length
        // (the bytes after it are the next request). The handlers therefore get no pre-read bytes in `buf` (blen = end + 4).
        long wireLen = Num(h, "content-length");
        int pre = (int)Math.Min(len - (end + 4), wireLen);
        bool wantKeep = (route == "/up" || route == "/pack") && h.GetValueOrDefault("connection", "").Equals("keep-alive", StringComparison.OrdinalIgnoreCase);
        var req = new RequestStream(s, buf, end + 4, pre, wireLen, wantKeep);
        int used = end + 4 + pre;

        // encrypted body (phone app, see WebEnc.cs): from here on the handlers read plain bytes through bs
        Stream bs = req; int blen = end + 4;
        if (h.TryGetValue("x-sid", out var xsid) && (route == "/up" || route == "/pack" || route == "/android/scan"))
        {
            byte[]? sessKey2 = null; lock (gate) if (encKeys.TryGetValue(xsid, out var ek)) { sessKey2 = ek.key; encKeys[xsid] = (ek.key, ++useClock); }
            if (sessKey2 == null || !h.TryGetValue("x-cn", out var xcn) || xcn.Length != 32 || !h.TryGetValue("x-plainlen", out var xpl) || !long.TryParse(xpl, out var plainLen) || plainLen < 0)
            { await Reply(bs, 412, "text/plain", "Encryption key unknown. Connect again."); return default; }
            bs = new WebDecStream(req, buf, end + 4, 0, WebEnc.ConnKey(sessKey2, Convert.FromHexString(xcn)));
            h["content-length"] = plainLen.ToString(); Encrypted = true;
        }

        if (route == "/cancel")
        {
            var b = GetBatch(batchId); bool raiseIt;
            lock (gate) { b.Cancelled = true; raiseIt = !b.CancelRaised; b.CancelRaised = true; androidBusy = false; }
            CancelUploads(); DropParts(batchId + "|");
            if (raiseIt) raise(new(RxState.Cancelled, "Cancelled from the phone", peerName, peerType));
            await Reply(bs, 200, "application/json", "{\"ok\":true}"); return default;
        }
        if (route == "/done")
        {
            var b = GetBatch(batchId, false); List<ReceivedFile> files;
            lock (gate) { files = b.Files.ToList(); androidBusy = false; }
            DropParts(batchId + "|");   // a big file whose parts did not all arrive: remove the half file
            int failed = (int)Num(h, "x-failed");
            var spd = h.GetValueOrDefault("x-speed", "");   // the phone's own speed check lines (link test, storage read vs Wi-Fi send)
            if (spd != "") { try { PhoneSpeed = Uri.UnescapeDataString(spd); } catch { } }
            if (!b.Cancelled && files.Count + failed > 0)
                raise(new(RxState.Complete, failed == 0 ? $"{files.Count} file(s) saved" : $"{files.Count} saved, {failed} failed", peerName, peerType, files.Count, files.Sum(f => f.Size), files));
            await Reply(bs, 200, "application/json", b.Cancelled ? "{\"ok\":true,\"cancel\":true}" : "{\"ok\":true}"); return default;
        }
        if (route == "/android/scan")
        {
            if (!h.TryGetValue("content-length", out var scl) || !int.TryParse(scl, out var sl) || sl < 0 || sl > 8_000_000) { await Reply(bs, 411, "text/plain", "Length required (max 8 MB)"); return default; }
            var body = new byte[sl]; int have = 0;
            while (have < sl) { int n = await bs.ReadAsync(body.AsMemory(have, sl - have), cts.Token); if (n == 0) return default; have += n; }
            Touch(ua); Companion = true;
            ScanReceived?.Invoke(Encoding.UTF8.GetString(body));
            await Reply(bs, 200, "application/json", "{\"ok\":true}"); return default;
        }
        if (route == "/sink" && h.TryGetValue("content-length", out var sinkLen) && long.TryParse(sinkLen, out var sinkTotal) && CodeOk(h.GetValueOrDefault("x-code", ""), c))
        {
            // speed test of the phone: read the bytes and throw them away (no disk, no progress), so only the Wi-Fi / cable speed is measured
            long sgot = 0; var junk = new byte[1 << 18];
            try { while (sgot < sinkTotal) { int sn = await req.ReadAsync(junk.AsMemory(0, (int)Math.Min(junk.Length, sinkTotal - sgot)), cts.Token); if (sn == 0) break; sgot += sn; } } catch { }
            try { await Reply(bs, 200, "application/json", "{\"ok\":true}"); } catch { }
            return default;
        }
        if ((route == "/pack" || route == "/up") && ApproveUpload != null && !allowedIps.ContainsKey(IpOf(c)) && !await UploadApproved(batchId, h, ua))
        { await Reply(bs, 403, "application/json", "{\"ok\":false,\"denied\":true}"); return default; }
        try
        {
            if (route == "/pack") await UploadPack(bs, buf, blen, end, h, batchId, ua);
            else if (route == "/up" && h.TryGetValue("x-name", out var nm)) { if (h.ContainsKey("x-fileid")) await UploadRange(bs, buf, blen, end, h, batchId, nm, ua); else await Upload(bs, buf, blen, end, h, batchId, nm, ua); }
            else await Reply(bs, 404, "text/html; charset=utf-8", BrandPages.NotFound());
        }
        finally { if (!ReferenceEquals(bs, req)) bs.Dispose(); }
        return (req.Kept, used);
    }

    static string IpOf(TcpClient c) => (c.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address.MapToIPv4().ToString() ?? "?";

    async Task<bool> UploadApproved(string batchId, Dictionary<string, string> h, string ua)
    {
        var b = GetBatch(batchId); Task<bool> t;
        lock (gate) { SenderIsWindows = ua.Contains("Windows") ? true : ua.Contains("Android") ? false : null; b.Ask ??= ApproveUpload!(Describe(ua).name, (int)Num(h, "x-count"), Math.Max(0, Num(h, "x-batchtotal")), h.GetValueOrDefault("x-name", "")); t = b.Ask; }   // parallel uploads of one batch share one question
        try { return await t.WaitAsync(TimeSpan.FromSeconds(90)); } catch { return false; }
    }

    // The receive loop of Upload and UploadRange: two pooled blocks, so the network reads the next block while the disk still writes the previous one
    // (a slow laptop disk no longer stops the Wi-Fi). Starts with `got` bytes already stored and returns when `total` is reached.
    // write(block, got before this block, token) stores one block; progress(got) is called after each one; netFail() says the break came from the phone, not the disk.
    async Task<long> ReceiveBlocks(Stream s, long got, long total, int blk, Func<ReadOnlyMemory<byte>, long, CancellationToken, ValueTask> write,
        Action<long> progress, Action netFail, CancellationToken ct)
    {
        var cur = System.Buffers.ArrayPool<byte>.Shared.Rent(blk); var oth = System.Buffers.ArrayPool<byte>.Shared.Rent(blk);
        Task pending = Task.CompletedTask;
        try
        {
            while (got < total)
            {
                // fill the block as far as possible: one 1 MB disk write is much cheaper than hundreds of packet-sized ones
                int n = 0, want = (int)Math.Min(blk, total - got);
                while (n < want)
                {
                    int k;
                    try { k = await s.ReadAsync(cur.AsMemory(n, want - n), ct); }
                    catch (Exception) when (!ct.IsCancellationRequested) { netFail(); throw; }
                    if (k == 0) { netFail(); throw new IOException("Phone disconnected during upload"); }
                    n += k; lastSeen = Environment.TickCount64;
                }
                await pending;   // the previous block is on disk, so the other buffer is free again
                pending = write(cur.AsMemory(0, n), got, ct).AsTask();
                got += n; (cur, oth) = (oth, cur);
                progress(got);
            }
            await pending;
        }
        finally
        {
            try { await pending; } catch { }   // neither the file nor the buffers are released while a write is still running
            System.Buffers.ArrayPool<byte>.Shared.Return(cur); System.Buffers.ArrayPool<byte>.Shared.Return(oth);
        }
        return got;
    }

    async Task Upload(Stream s, byte[] buf, int len, int end, Dictionary<string, string> h, string batchId, string nm, string ua)
    {
        var b = GetBatch(batchId);
        bool already; lock (gate) already = b.Cancelled;
        if (already) { await Reply(s, 409, "application/json", "{\"cancel\":true}"); return; }
        if (!h.TryGetValue("content-length", out var cl) || !long.TryParse(cl, out var total) || total < 0) { await Reply(s, 411, "text/plain", "Length required"); return; }
        long offset = Num(h, "x-offset"), batchTotal = Math.Max(Num(h, "x-batchtotal"), total + offset); int idx = (int)Num(h, "x-index"), count = (int)Num(h, "x-count");
        Touch(ua);
        int uid = Interlocked.Increment(ref uidSeq);

        string name, fin, part;
        // X-Cat (images/videos/audio/documents/...) = Android migration: files go to Android-Migration/<Category>[/X-Rel subfolders]. No X-Cat = old browser flow (FromPhone).
        var catKey = h.GetValueOrDefault("x-cat", "").ToLowerInvariant(); if (!CatDirs.ContainsKey(catKey)) catKey = "";
        try
        {
            name = Net.CleanSegment(Path.GetFileName(Uri.UnescapeDataString(nm)));
            var dir = catKey == "" ? Path.Combine(dest, "FromPhone") : Path.Combine(dest, "Android-Migration", CatDirs[catKey]);
            if (h.TryGetValue("x-rel", out var rel))
                foreach (var seg in Uri.UnescapeDataString(rel).Split('/', '\\')) { if (seg == "" || seg == "." || seg == "..") continue; dir = Path.Combine(dir, Net.CleanSegment(seg)); }
            lock (gate) { CurCat = catKey; if (catKey != "") androidBusy = true; }
            Directory.CreateDirectory(dir);
            fin = Net.UniquePath(Path.Combine(dir, name)); part = fin + ".part";
        }
        catch (Exception e) { await Reply(s, 500, "text/plain", "Cannot save: " + e.Message); raise(new(RxState.Failed, "Cannot save the file: " + e.Message, peerName, peerType)); return; }

        {   // low storage: say so clearly instead of failing half way through the file (64 MB is left free for Windows)
            long free = Net.FreeSpace(fin);
            if (free >= 0 && total > 0 && free < total + (64L << 20))
            {
                await Reply(s, 507, "text/plain", "Not enough free space on the laptop");
                raise(new(RxState.Failed, "Not enough free space on this laptop for " + name, peerName, peerType)); return;
            }
        }
        using var up = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        lock (gate) uploads.Add(up);
        bool ok = false, netFail = false;   // netFail: the phone side broke (not a disk problem)
        try
        {
            await using (var fs = new FileStream(part, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, Options = FileOptions.Asynchronous | FileOptions.SequentialScan }))   // BufferSize 0: blocks of 512 KB are written directly, no extra 256 KB buffer per file
            {
                try { if (total > 0 && total < (1L << 40)) fs.SetLength(total); } catch { }   // reserve the disk space once: faster writes, less fragmentation
                long got = 0, lastRaise = 0; int body = len - (end + 4);
                Report(b, uid, 0, batchTotal, name, idx, count);
                if (body > 0) { int w = (int)Math.Min(body, total); await fs.WriteAsync(buf.AsMemory(end + 4, w), up.Token); got = w; }
                // pooled blocks: 512 KB, 1 MB for big files (no new array for every file)
                got = await ReceiveBlocks(s, got, total, total >= (8L << 20) ? 1 << 20 : 1 << 19, (m, _, t) => fs.WriteAsync(m, t),
                    g => { long now = Environment.TickCount64; lastSeen = now; if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, g, batchTotal, name, idx, count); } },
                    () => netFail = true, up.Token);
            }
            File.Move(part, fin); ok = true;
            lock (gate) { b.Files.Add(new(Path.GetFileName(fin), total)); b.Done += total; live.Remove(uid); }
            AddStat(catKey, true, total);
            Report(b, uid, -1, batchTotal, name, idx, count);
            await Reply(s, 200, "application/json", "{\"ok\":true}");
        }
        catch (Exception e)
        {
            if (ok) return;
            Net.TryDelete(part);
            bool cancelled; lock (gate) cancelled = b.Cancelled;
            // The companion app sends the same file again after a broken connection, so for it a network drop is not a failure (yet).
            bool again = Companion && catKey != "" && netFail && !cancelled;
            if (!cancelled && !cts.IsCancellationRequested && !again) AddStat(catKey, false, 0);
            if (!cancelled && !cts.IsCancellationRequested && !again)
                raise(new(RxState.Failed, e is IOException ? "Connection to the phone was lost. The transfer was interrupted." : "Error: " + e.Message, peerName, peerType));
            try { await Reply(s, 409, "application/json", "{\"cancel\":true}"); } catch { }
        }
        finally { lock (gate) { uploads.Remove(up); live.Remove(uid); } }
    }


    // ---- PACK: many small files in ONE request (one connection, one TCP slow start, no per-file handshake) ----
    // Body = repeated [int32 metaLength][meta UTF-8: index \n name \n rel \n size][size bytes of file data]. Content-Length = whole body. X-Cat is the same for the whole pack.
    // Answer: {"ok":true,"saved":N,"failed":[file indexes that could not be written]}. A pack that is sent again after a broken line skips the files already saved (Batch.PackDone).
    async Task UploadPack(Stream s, byte[] buf, int len, int end, Dictionary<string, string> h, string batchId, string ua)
    {
        var b = GetBatch(batchId);
        bool already; lock (gate) already = b.Cancelled;
        if (already) { await Reply(s, 409, "application/json", "{\"cancel\":true}"); return; }
        if (!h.TryGetValue("content-length", out var cl) || !long.TryParse(cl, out var bodyTotal) || bodyTotal < 0) { await Reply(s, 411, "text/plain", "Length required"); return; }
        var catKey = h.GetValueOrDefault("x-cat", "").ToLowerInvariant(); if (!CatDirs.ContainsKey(catKey)) catKey = "";
        long batchTotal = Math.Max(Num(h, "x-batchtotal"), bodyTotal); int count = (int)Num(h, "x-count");
        Touch(ua);
        int uid = Interlocked.Increment(ref uidSeq);
        lock (gate) { CurCat = catKey; if (catKey != "") androidBusy = true; }
        using var up = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        lock (gate) uploads.Add(up);
        int pre = len - (end + 4), pp = end + 4;   // body bytes that already arrived together with the header
        async Task Fill(byte[] dst, int off, int n)
        {
            while (n > 0)
            {
                int k;
                if (pre > 0) { k = Math.Min(pre, n); Buffer.BlockCopy(buf, pp, dst, off, k); pp += k; pre -= k; }
                else { k = await s.ReadAsync(dst.AsMemory(off, n), up.Token); if (k == 0) throw new IOException("Phone disconnected during upload"); lastSeen = Environment.TickCount64; }
                off += k; n -= k;
            }
        }
        // TWO BUFFERS, OVERLAPPED: the network fills one while a worker writes the other one to disk (also creating, closing and renaming the files).
        // `pending` is the one write that may be running; its state (fs, curPart, fin, broken) is only touched after awaiting it, or inside it.
        const int Blk = 1 << 19;
        var cur = System.Buffers.ArrayPool<byte>.Shared.Rent(Blk); var oth = System.Buffers.ArrayPool<byte>.Shared.Rent(Blk);
        Task pending = Task.CompletedTask;
        var failedIdx = new List<long>(); int saved = 0; FileStream? fs = null; string curPart = "", fin = ""; bool broken = false;

        // runs on a worker thread, one call at a time, in order. Never throws: a file that cannot be written is reported as failed, the pack goes on.
        void Store(byte[] data, int n, bool first, bool last, long fidx, long size, string name, string[] mp)
        {
            try
            {
                if (first)
                {
                    broken = false; fin = ""; curPart = "";
                    var dir = catKey == "" ? Path.Combine(dest, "FromPhone") : Path.Combine(dest, "Android-Migration", CatDirs[catKey]);
                    if (catKey != "" && mp[2].Length > 0)
                        foreach (var seg in Uri.UnescapeDataString(mp[2]).Split('/', '\\')) { if (seg == "" || seg == "." || seg == "..") continue; dir = Path.Combine(dir, Net.CleanSegment(seg)); }
                    Directory.CreateDirectory(dir);
                    fin = Net.UniquePath(Path.Combine(dir, name)); curPart = fin + ".part";
                    fs = new FileStream(curPart, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, Options = FileOptions.SequentialScan });   // BufferSize 0: a small file is one direct write
                    if (size > Blk) { try { fs.SetLength(size); } catch { } }   // bigger than one block: reserve the space once
                }
                if (!broken && n > 0) fs!.Write(data, 0, n);
                if (last && !broken)
                {
                    fs!.Dispose(); fs = null;
                    File.Move(curPart, fin); curPart = "";
                    lock (gate) { b.Files.Add(new(Path.GetFileName(fin), size)); b.Done += size; b.PackDone.Add(fidx); if (live.TryGetValue(uid, out var v)) live[uid] = v - size; }
                    AddStat(catKey, true, size); saved++;
                }
            }
            catch
            {
                broken = true;
                try { fs?.Dispose(); } catch { } fs = null;
                if (curPart != "") Net.TryDelete(curPart);
                curPart = "";
            }
            if (last && broken) { failedIdx.Add(fidx); lock (gate) if (live.TryGetValue(uid, out var v)) live[uid] = v - size; }
        }

        try
        {
            long used = 0; var hd = new byte[4]; var mb = new byte[16384]; long lastRaise = 0;
            lock (gate) live[uid] = 0;   // from here: bytes of this pack that arrived but are not yet counted in b.Done
            int idxNow = 0; string nameNow = "";
            while (used < bodyTotal)
            {
                await Fill(hd, 0, 4); int ml = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(hd); used += 4;
                if (ml <= 0 || ml > 16384 || used + ml > bodyTotal) throw new IOException("Bad pack");
                await Fill(mb, 0, ml); used += ml;
                var mp = Encoding.UTF8.GetString(mb, 0, ml).Split('\n');
                if (mp.Length < 4 || !long.TryParse(mp[0], out var fidx) || !long.TryParse(mp[3], out var size) || size < 0 || used + size > bodyTotal) throw new IOException("Bad pack");
                bool skipDone; lock (gate) skipDone = b.PackDone.Contains(fidx);   // saved by an earlier try of this pack
                string name = ""; if (!skipDone) { try { name = Net.CleanSegment(Path.GetFileName(Uri.UnescapeDataString(mp[1]))); } catch { name = "file"; } }
                idxNow = (int)fidx; nameNow = name;
                long left = size; bool first = true;
                do   // once even for an empty file
                {
                    int k = (int)Math.Min(Blk, left); await Fill(cur, 0, k);   // always read the bytes, even when the file is skipped, so the stream stays in step
                    left -= k; used += k;
                    if (!skipDone)
                    {
                        lock (gate) live[uid] += k;
                        await pending;   // the other buffer is free again
                        var data = cur; bool f = first, l = left == 0; int count2 = k;
                        pending = Task.Run(() => Store(data, count2, f, l, fidx, size, name, mp));
                        (cur, oth) = (oth, cur);
                    }
                    first = false;
                    long now = Environment.TickCount64; if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, -1, batchTotal, nameNow, idxNow, count); }
                } while (left > 0);
                if (skipDone) { saved++; lock (gate) b.Done += size; }
            }
            await pending;
            lock (gate) live.Remove(uid);
            Report(b, uid, -1, batchTotal, nameNow, idxNow, count);
            await Reply(s, 200, "application/json", "{\"ok\":true,\"saved\":" + saved + ",\"failed\":[" + string.Join(",", failedIdx) + "]}");
        }
        catch (Exception)
        {
            try { await pending; } catch { }
            try { fs?.Dispose(); } catch { }
            if (curPart != "") Net.TryDelete(curPart);
            bool cancelled; lock (gate) cancelled = b.Cancelled;
            try { await Reply(s, 409, "application/json", "{\"cancel\":true}"); } catch { }   // the phone sees the broken line / 409 and sends the unsaved files again
            if (cancelled) return;
        }
        finally
        {
            try { await pending; } catch { }   // no buffer goes back to the pool while a write still uses it
            System.Buffers.ArrayPool<byte>.Shared.Return(cur); System.Buffers.ArrayPool<byte>.Shared.Return(oth);
            lock (gate) { uploads.Remove(up); live.Remove(uid); }
        }
    }

    // ---- ONE big file sent as several parts at the same time (parallel TCP connections) ----
    // Headers: X-FileId (same for all parts of the file), X-FileSize (whole file), X-FileOffset (where this part starts); Content-Length = length of this part.
    // All parts are written into ONE pre-sized .part file at their own offsets; when every byte has arrived the file is renamed.
    sealed class PartFile
    {
        public string Part = "", Fin = "", Name = "", CatKey = "";
        public long Size, DoneBytes; public bool Finished;
        public Microsoft.Win32.SafeHandles.SafeFileHandle? Handle;
        public readonly HashSet<long> DoneOffsets = new();
    }
    readonly Dictionary<string, PartFile> partFiles = new();
    readonly object partLock = new();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

    // creates the part file as a SPARSE file of the full size (holes cost nothing and are not zero-filled)
    static void MakeSparseFile(string path, long size)
    {
        using var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        try { DeviceIoControl(f.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); } catch { }
        f.SetLength(size);
    }

    // removes (and deletes the half file of) every unfinished big file whose key starts with prefix ("" = all). Returns true if something was removed.
    bool DropParts(string prefix)
    {
        List<PartFile> gone = new();
        lock (partLock)
        {
            foreach (var k in partFiles.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) { gone.Add(partFiles[k]); partFiles.Remove(k); }
        }
        foreach (var pf in gone) { try { pf.Handle?.Dispose(); } catch { } Net.TryDelete(pf.Part); }
        return gone.Count > 0;
    }

    async Task UploadRange(Stream s, byte[] buf, int len, int end, Dictionary<string, string> h, string batchId, string nm, string ua)
    {
        var b = GetBatch(batchId);
        bool already; lock (gate) already = b.Cancelled;
        if (already) { await Reply(s, 409, "application/json", "{\"cancel\":true}"); return; }
        if (!h.TryGetValue("content-length", out var cl) || !long.TryParse(cl, out var total) || total < 0) { await Reply(s, 411, "text/plain", "Length required"); return; }
        long fileSize = Num(h, "x-filesize"), fileOff = Num(h, "x-fileoffset");
        if (fileSize <= 0 || fileSize >= (1L << 40) || fileOff + total > fileSize) { await Reply(s, 400, "text/plain", "Bad part"); return; }
        string fileId = h.GetValueOrDefault("x-fileid", ""); if (fileId.Length == 0 || fileId.Length > 64) { await Reply(s, 400, "text/plain", "Bad id"); return; }
        string key = batchId + "|" + fileId;
        long batchTotal = Math.Max(Num(h, "x-batchtotal"), total); int idx = (int)Num(h, "x-index"), count = (int)Num(h, "x-count");
        Touch(ua);
        int uid = Interlocked.Increment(ref uidSeq);
        var catKey = h.GetValueOrDefault("x-cat", "").ToLowerInvariant(); if (!CatDirs.ContainsKey(catKey)) catKey = "";

        {   // a big file in a mixed batch comes this way too: say "not enough space" before the first part, not half way through
            bool isNew; lock (partLock) isNew = !partFiles.ContainsKey(key);
            long free = isNew ? Net.FreeSpace(Path.Combine(dest, "x")) : -1;
            if (free >= 0 && free < fileSize + (64L << 20))
            {
                await Reply(s, 507, "text/plain", "Not enough free space on the laptop");
                raise(new(RxState.Failed, "Not enough free space on this laptop for " + Uri.UnescapeDataString(nm), peerName, peerType)); return;
            }
        }

        PartFile pf; string name;
        try
        {
            lock (partLock)
            {
                if (!partFiles.TryGetValue(key, out pf!))
                {
                    var nm2 = Net.CleanSegment(Path.GetFileName(Uri.UnescapeDataString(nm)));
                    var dir = catKey == "" ? Path.Combine(dest, "FromPhone") : Path.Combine(dest, "Android-Migration", CatDirs[catKey]);
                    if (h.TryGetValue("x-rel", out var rel))
                        foreach (var seg in Uri.UnescapeDataString(rel).Split('/', '\\')) { if (seg == "" || seg == "." || seg == "..") continue; dir = Path.Combine(dir, Net.CleanSegment(seg)); }
                    Directory.CreateDirectory(dir);
                    var fin2 = Net.UniquePath(Path.Combine(dir, nm2));
                    pf = new PartFile { Name = nm2, CatKey = catKey, Size = fileSize, Fin = fin2, Part = fin2 + ".part" };
                    MakeSparseFile(pf.Part, fileSize);   // NTFS: without this, a part written far into the file makes Windows write zeros up to that place first, and the whole transfer stalls
                    pf.Handle = File.OpenHandle(pf.Part, FileMode.Open, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
                    partFiles[key] = pf;
                }
                name = pf.Name;
            }
            lock (gate) { CurCat = catKey; if (catKey != "") androidBusy = true; }
        }
        catch (Exception e) { await Reply(s, 500, "text/plain", "Cannot save: " + e.Message); raise(new(RxState.Failed, "Cannot save the file: " + e.Message, peerName, peerType)); return; }

        bool dup; lock (pf) dup = pf.DoneOffsets.Contains(fileOff);
        using var up = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        lock (gate) uploads.Add(up);
        bool ok = false, netFail = false;
        try
        {
            long got = 0, lastRaise = 0; int body = len - (end + 4);
            if (dup)
            {
                // this part arrived before (the phone did not see our answer): read it and throw it away
                var junk = new byte[1 << 16]; got = Math.Max(0, Math.Min(body, total));
                while (got < total) { int n = await s.ReadAsync(junk.AsMemory(0, (int)Math.Min(junk.Length, total - got)), up.Token); if (n == 0) { netFail = true; throw new IOException("Phone disconnected during upload"); } got += n; }
                ok = true; await Reply(s, 200, "application/json", "{\"ok\":true}"); return;
            }
            Report(b, uid, 0, batchTotal, name, idx, count);
            if (body > 0) { int w = (int)Math.Min(body, total); await RandomAccess.WriteAsync(pf.Handle!, buf.AsMemory(end + 4, w), fileOff, up.Token); got = w; }
            // blocks of 1 MB, pooled: a big file in 8 parts no longer allocates 16 MB of large arrays for every part
            got = await ReceiveBlocks(s, got, total, 1 << 20, (m, at, t) => RandomAccess.WriteAsync(pf.Handle!, m, fileOff + at, t),
                g => { long now = Environment.TickCount64; lastSeen = now; if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, g, batchTotal, name, idx, count); } },
                () => netFail = true, up.Token);
            bool added = false, finish = false;
            lock (pf) { if (pf.DoneOffsets.Add(fileOff)) { pf.DoneBytes += total; added = true; } if (pf.DoneBytes >= pf.Size && !pf.Finished) { pf.Finished = true; finish = true; } }
            lock (gate) { if (added) b.Done += total; live.Remove(uid); }
            ok = true;
            if (finish)
            {
                lock (partLock) partFiles.Remove(key);
                try { pf.Handle?.Dispose(); } catch { }
                File.Move(pf.Part, pf.Fin);
                lock (gate) b.Files.Add(new(Path.GetFileName(pf.Fin), pf.Size));
                AddStat(catKey, true, pf.Size);
            }
            Report(b, uid, -1, batchTotal, name, idx, count);
            await Reply(s, 200, "application/json", "{\"ok\":true}");
        }
        catch (Exception e)
        {
            if (ok) return;
            bool cancelled; lock (gate) cancelled = b.Cancelled;
            bool again = Companion && catKey != "" && netFail && !cancelled;   // the app sends this part again: keep the half file
            bool first = false;
            if (!again) first = DropParts(key);
            if (first && !cancelled && !cts.IsCancellationRequested) AddStat(catKey, false, 0);
            if (first && !cancelled && !cts.IsCancellationRequested)
                raise(new(RxState.Failed, e is IOException ? "Connection to the phone was lost. The transfer was interrupted." : "Error: " + e.Message, peerName, peerType));
            try { await Reply(s, 409, "application/json", "{\"cancel\":true}"); } catch { }
        }
        finally { lock (gate) { uploads.Remove(up); live.Remove(uid); } }
    }

    static int Find(byte[] b, int len)
    {
        for (int i = 0; i + 3 < len; i++) if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
        return -1;
    }

    static string Reason(int c) => c switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 409 => "Conflict", 411 => "Length Required", 412 => "Precondition Failed", _ => "Error" };
    static Task Reply(Stream s, int code, string type, string body) => Reply(s, code, type, Encoding.UTF8.GetBytes(body));
    static async Task Reply(Stream s, int code, string type, byte[] b)
    {
        var rs = s as RequestStream ?? (s as WebDecStream)?.Inner as RequestStream;
        bool keep = code == 200 && rs is { CanKeep: true };
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {Reason(code)}\r\nContent-Type: {type}\r\nContent-Length: {b.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\nContent-Security-Policy: frame-ancestors 'none'; base-uri 'none'; form-action 'self'\r\nConnection: {(keep ? "keep-alive" : "close")}\r\n\r\n");   // the page cannot be framed, and a browser never guesses another content type; no script/style limit here: the phone page uses inline script
        // header and a short answer in ONE write: with NoDelay two writes are two packets
        var all = new byte[head.Length + b.Length]; head.CopyTo(all, 0); b.CopyTo(all, head.Length);
        await s.WriteAsync(all); await s.FlushAsync();
        if (keep) rs!.Kept = true;
    }

    const string Page = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="color-scheme" content="dark light"><meta name="theme-color" content="#101114"><title>Move It</title><style>
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
:root{--bg:#101114;--card:#1c1e23;--line:#2a2d34;--field:#23262c;--txt:#f2f4f8;--dim:#9a9ca3;--acc:#3e91ff;--onacc:#0b1220;--ok:#4ade80;--bad:#f87171;--warn:#fbbf24}
@media(prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--field:#f0f2f6;--txt:#1b1b1b;--dim:#626466;--acc:#1a73e8;--onacc:#fff;--ok:#16a34a;--bad:#dc2626;--warn:#b45309}}
html,body{margin:0;min-height:100%}
body{font-family:"Segoe UI Variable","Segoe UI",system-ui,-apple-system,Roboto,sans-serif;color:var(--txt);background:var(--bg);min-height:100dvh;display:flex;justify-content:center;padding:max(16px,env(safe-area-inset-top)) 16px max(24px,env(safe-area-inset-bottom));line-height:1.4}
main{width:100%;max-width:640px;display:flex;flex-direction:column;gap:14px}
header{display:flex;align-items:center;gap:12px;padding:6px 2px}
.logo{width:26px;height:26px}
header h1{margin:0;font-size:15px;font-weight:600;flex:0 1 auto}.ver{padding:1px 7px;border-radius:8px;background:var(--card);font-size:11px;opacity:.8;margin-right:auto}
.chip{display:flex;align-items:center;gap:8px;padding:7px 12px;border-radius:999px;background:var(--card);border:1px solid var(--line);font-size:13px;color:var(--dim);white-space:nowrap}
.chip i{width:8px;height:8px;border-radius:50%;background:var(--dim)}
.chip.on{color:var(--txt)}.chip.on i{background:var(--ok)}
.chip.wait i{background:var(--warn);animation:pulse 1.2s infinite}.chip.err{color:var(--bad)}.chip.err i{background:var(--bad)}
@keyframes pulse{50%{opacity:.35}}
.lead{margin:6px 2px 0;font-size:28px;font-weight:600}
.card{background:var(--card);border:1px solid var(--line);border-radius:24px;padding:22px}
.dev{display:flex;align-items:center;gap:14px}
.dev .ic{width:46px;height:46px;border-radius:12px;background:var(--field);display:flex;align-items:center;justify-content:center;flex:none}
.dev svg,.ico svg,.drop svg{stroke:var(--acc);fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}
.dev .ic svg{width:24px;height:24px}
.dev b{display:block;font-size:16px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.dev small{display:block;color:var(--dim);font-size:12.5px;margin-top:2px}
.dev .lock{color:var(--ok)}
h2{margin:0 0 4px;font-size:20px;font-weight:600}.sub{margin:0;color:var(--dim);font-size:14px}
.drop{display:flex;flex-direction:column;align-items:center;text-align:center;gap:6px;padding:30px 18px;border:1.5px dashed var(--line);background:transparent;transition:border-color .15s,background .15s}
.drop.over{border-color:var(--acc);background:var(--field)}
.drop svg{width:38px;height:38px;margin-bottom:4px}
.drop b{font-size:17px}.drop span{color:var(--dim);font-size:13.5px}
.acts{display:flex;gap:10px;flex-wrap:wrap;justify-content:center;margin-top:14px}
.btn{display:inline-flex;align-items:center;justify-content:center;gap:8px;padding:8px 18px;min-height:40px;border:1px solid var(--line);border-radius:20px;font:inherit;font-size:14px;font-weight:600;color:var(--txt);background:var(--field);cursor:pointer;transition:opacity .15s,transform .1s}
.btn:active{transform:scale(.985)}
.btn.pri{background:var(--acc);border-color:var(--acc);color:var(--onacc);width:100%;padding:8px 24px;min-height:44px;border-radius:22px;font-size:15px}
.btn.ghost{background:transparent;border-color:var(--bad);color:var(--bad);width:100%;margin-top:14px}
.btn[disabled]{opacity:.4;pointer-events:none}
.btn:focus-visible,.link:focus-visible,.drop:focus-visible,input:focus-visible,.rm:focus-visible{outline:2px solid var(--acc);outline-offset:2px}
.link{background:none;border:0;color:var(--acc);font:inherit;font-size:13.5px;cursor:pointer;padding:4px}
input[type=file]{display:none}
input[type=text]{width:100%;padding:15px;border-radius:16px;border:1px solid var(--line);background:var(--field);color:var(--txt);font-size:26px;text-align:center;letter-spacing:6px;margin-top:14px}
.selhead{display:flex;align-items:center;justify-content:space-between;margin-bottom:6px}
.list{max-height:300px;overflow:auto;margin:0 -4px;padding:0 4px}
.f{display:flex;align-items:center;gap:12px;padding:9px 0;border-top:1px solid var(--line)}
.f:first-child{border-top:0}
.th{width:40px;height:40px;border-radius:10px;background:var(--field);flex:none;object-fit:cover;display:flex;align-items:center;justify-content:center;font-size:10px;font-weight:700;color:var(--dim)}
.f .t{flex:1;min-width:0}.f .nm{display:block;font-size:14.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.f small{color:var(--dim);font-size:12px;display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.rm{flex:none;width:32px;height:32px;border-radius:50%;border:0;background:transparent;color:var(--dim);font-size:20px;cursor:pointer}
.rm:hover{background:var(--field);color:var(--txt)}
.more{color:var(--dim);font-size:13px;padding:10px 0 2px;text-align:center}
.note{margin:2px 4px 0;color:var(--dim);font-size:12.5px;text-align:center}
.pr{display:flex;align-items:baseline;justify-content:space-between;gap:10px}
.pr b{font-size:44px;font-weight:700;letter-spacing:-1px;font-variant-numeric:tabular-nums}.pr span{color:var(--dim);font-size:14px}
.track{height:8px;border-radius:4px;background:var(--field);margin:10px 0 16px;overflow:hidden}
.track i{display:block;height:100%;width:0;border-radius:4px;background:var(--acc);transition:width .25s linear}
.cur .n{font-weight:600;font-size:16px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.cur .m{font-size:13px;color:var(--dim);margin-top:2px}
.stats{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;margin-top:16px}
.stats div{background:var(--field);border-radius:16px;padding:12px}
.stats b{display:block;font-size:17px;font-variant-numeric:tabular-nums}.stats span{font-size:12px;color:var(--dim)}
.ico{width:56px;height:56px;border-radius:50%;background:var(--field);display:flex;align-items:center;justify-content:center;margin-bottom:12px}
.ico svg{width:28px;height:28px}.ico.ok svg{stroke:var(--ok)}.ico.bad svg{stroke:var(--bad)}.ico.warn svg{stroke:var(--warn)}
.fails{margin:14px 0 0;padding:0;list-style:none;color:var(--bad);font-size:13px}.fails li{padding:2px 0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
#vDone .btn.pri{margin-top:18px}
.msg{min-height:20px;margin-top:10px;color:var(--dim);font-size:14px}.msg.bad{color:var(--bad)}
.hide{display:none!important}
.sheet{position:fixed;inset:0;z-index:5;background:rgba(0,0,0,.55);display:flex;align-items:flex-end;justify-content:center;padding:16px}
.sheet>div{width:100%;max-width:560px;background:var(--card);border:1px solid var(--line);border-radius:24px;padding:22px}
.sheet h3{margin:0 0 6px;font-size:18px}.sheet p{margin:0;color:var(--dim);font-size:14px}
.row{display:flex;gap:10px;margin-top:16px}.row .btn{flex:1}.btn.red{background:var(--bad);border-color:var(--bad);color:#fff}
@media(min-width:700px){body{align-items:center;padding:32px}main{max-width:720px;gap:18px}.lead{font-size:32px}.card{padding:22px}.stats{grid-template-columns:repeat(4,1fr)}.pr b{font-size:56px}.list{max-height:40vh}}
@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}}
</style></head><body>
<main>
<header><img class="logo" src="/logo.png" alt="" onerror="this.style.display='none'"><h1>Move It</h1><span class="ver">%%VER%%</span><div class="chip wait" id="chip" role="status" aria-live="polite"><i></i><span id="chipT">Connecting…</span></div></header>
<p class="lead">Transfer files between your devices</p>
<section class="card dev" aria-label="Connected device">
<div class="ic"><svg viewBox="0 0 24 24"><rect x="4" y="5" width="16" height="11" rx="1.5"/><path d="M2 19h20"/></svg></div>
<div><small>Sending to</small><b id="pcn">%%NAME%%</b><small class="lock" id="via"></small></div>
</section>
<section class="card view hide" id="vPair"><h2>Enter the pairing code</h2><p class="sub">Type the 6-digit code shown on the PC.</p>
<input id="code" type="text" inputmode="numeric" autocomplete="off" maxlength="7" aria-label="6-digit pairing code" placeholder="000 000"><div class="msg" id="pmsg" role="alert"></div></section>
<section class="card hide" id="fromPc" aria-label="Files from the PC"><h2>Files from the PC</h2><div id="pcFiles"></div></section>
<section class="view hide" id="vSel" style="display:flex;flex-direction:column;gap:14px">
<div class="card drop" id="drop" tabindex="0" role="group" aria-label="Choose files to send">
<svg viewBox="0 0 24 24"><path d="M12 16V4M7 9l5-5 5 5"/><path d="M4 16v3a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-3"/></svg>
<b>Drop files or folders here</b><span>or choose them from this device</span>
<div class="acts"><button class="btn" id="bPick" type="button">Choose files</button><button class="btn" id="bDir" type="button">Choose folder</button></div>
</div>
<input id="pick" type="file" multiple><input id="pickDir" type="file" webkitdirectory multiple>
<div class="card hide" id="selCard"><div class="selhead"><b id="selSum"></b><button class="link" id="clear" type="button">Clear all</button></div><div class="list" id="list"></div></div>
<button class="btn pri" id="send" type="button" disabled>Send</button>
<p class="note">A browser sends the files and folders you choose. Apps, contacts, accounts and messages need the Move It Android app, which can scan the phone itself.</p>
</section>
<section class="card view hide" id="vTx">
<div class="pr"><b id="pct">0%</b><span id="sub">Sending…</span></div>
<div class="track" id="barw" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0"><i id="bar"></i></div>
<div class="cur"><div class="n" id="fn">Preparing…</div><div class="m" id="fm"></div></div>
<div class="stats"><div><b id="sSp">–</b><span>Speed</span></div><div><b id="sEta">–</b><span>Time left</span></div><div><b id="sSent">–</b><span>Sent</span></div><div><b id="sLeft">–</b><span>Files left</span></div></div>
<button class="btn ghost" id="cancel" type="button">Cancel transfer</button>
</section>
<section class="card view hide" id="vDone"><div class="ico" id="dIco"></div><h2 id="dT"></h2><p class="sub" id="dS"></p><div class="stats" id="dStats"></div><ul class="fails" id="dFail"></ul><button class="btn pri" id="more" type="button">Send more files</button></section>
</main>
<div class="sheet hide" id="sheet" role="dialog" aria-modal="true" aria-labelledby="shT"><div><h3 id="shT">Cancel transfer?</h3><p>The file being sent right now will be discarded. Files that already arrived stay on the PC.</p><div class="row"><button class="btn" id="keep" type="button">Keep sending</button><button class="btn red" id="yes" type="button">Cancel transfer</button></div></div></div>
<script>
const $=id=>document.getElementById(id);
const CABLE=%%CABLE%%;
let code='';
try{const q=new URLSearchParams(location.search);code=q.get('c')||sessionStorage.getItem('mi')||'';if(q.get('c'))history.replaceState(null,'',location.pathname)}catch(e){}   // the pairing code is not kept in the address bar
let batch='',xhrs=[],busy=false,connected=false,cancelled=false,remoteCancel=false,lost=false,fails=0,poll=null,sel=[];
const pcName=$('pcn').textContent;
const fmt=n=>{const u=['B','KB','MB','GB','TB'];let i=0;while(n>=1024&&i<4){n/=1024;i++}return n.toFixed(i?1:0)+' '+u[i]};
const fmtT=s=>!isFinite(s)||s<0?'–':s<60?Math.ceil(s)+'s':s<3600?Math.floor(s/60)+'m '+Math.ceil(s%60)+'s':Math.floor(s/3600)+'h '+Math.floor(s%3600/60)+'m';
const ext=n=>{const i=n.lastIndexOf('.');return i>0&&i<n.length-1?n.slice(i+1,i+5).toUpperCase():'FILE'};
const VIEWS=['vPair','vSel','vTx','vDone'];
function show(v){VIEWS.forEach(x=>$(x).classList.toggle('hide',x!=v))}
function chip(t,cls){$('chip').className='chip '+cls;$('chipT').textContent=t}
$('via').textContent=(CABLE?'USB cable':'Same Wi-Fi')+' · direct to your PC, never through the internet'+(location.protocol==='http:'?' · Not encrypted: use a network you trust':'');
// ---------- browser encryption: only in a secure context (HTTPS tunnel). Same record format as WebEnc.cs ----------
// Plain http:// on the LAN has no crypto.subtle: it stays unencrypted and the page says so.
const SEC=!!(window.isSecureContext&&window.crypto&&crypto.subtle);
const REC=16384,PART=4194304;
let enc=null;
const te=t=>new TextEncoder().encode(t);
const join=(...a)=>{const o=new Uint8Array(a.reduce((n,x)=>n+x.length,0));let p=0;for(const x of a){o.set(x,p);p+=x.length}return o};
const b64=u=>btoa(String.fromCharCode(...u)),unb64=t=>Uint8Array.from(atob(t),c=>c.charCodeAt(0));
const sha=async u=>new Uint8Array(await crypto.subtle.digest('SHA-256',u));
async function newKeys(){const k=await crypto.subtle.generateKey({name:'ECDH',namedCurve:'P-256'},false,['deriveBits']);return{priv:k.privateKey,pub:new Uint8Array(await crypto.subtle.exportKey('spki',k.publicKey))}}
async function session(k,pair,j){const srv=unb64(j.k);const peer=await crypto.subtle.importKey('spki',srv,{name:'ECDH',namedCurve:'P-256'},false,[]);
 const secret=new Uint8Array(await crypto.subtle.deriveBits({name:'ECDH',public:peer},k.priv,256));
 return{sid:j.sid,key:await sha(join(te('MOVEIT-WEB s2r'),te(pair),secret,k.pub,srv))}}
async function seal(blob){
 const cn=crypto.getRandomValues(new Uint8Array(16));
 const key=await crypto.subtle.importKey('raw',await sha(join(enc.key,cn)),'AES-GCM',false,['encrypt']);
 const plain=new Uint8Array(await blob.arrayBuffer()),out=[];
 for(let o=0,n=0;o<plain.length;o+=REC,n++){
  const iv=new Uint8Array(12);new DataView(iv.buffer).setUint32(8,n);
  const c=new Uint8Array(await crypto.subtle.encrypt({name:'AES-GCM',iv},key,plain.subarray(o,o+REC)));
  const len=new Uint8Array(4);new DataView(len.buffer).setUint32(0,c.length);out.push(len,c)}
 return{body:new Blob(out),cn:Array.from(cn,x=>x.toString(16).padStart(2,'0')).join(''),plain:plain.length}}
let offerKey='';
async function offers(){
if(!connected||location.protocol!=='http:')return;
try{const r=await fetch('/offer?c='+encodeURIComponent(code),{cache:'no-store'});if(!r.ok)return;const t=await r.text();if(t===offerKey)return;offerKey=t;const a=JSON.parse(t);
$('fromPc').classList.toggle('hide',!a.length);
$('pcFiles').replaceChildren(...a.map((f,i)=>{const l=document.createElement('a');l.href='/get/'+i+'?c='+encodeURIComponent(code);l.download='';l.textContent=f.name+' · '+fmt(f.size);l.style.cssText='display:block;padding:10px 0;color:inherit;overflow-wrap:anywhere';return l}))}catch(e){}}
setInterval(offers,3000);
// ---------- connect ----------
async function hello(){
 try{let url='/hello?c='+encodeURIComponent(code),keys=null;const pair=code;
  if(SEC){keys=await newKeys();url+='&k='+encodeURIComponent(b64(keys.pub))}
  const r=await fetch(url,{cache:'no-store'});
  if(r.status==400)throw new Error('encryption refused');
  if(r.ok){
   // encryption was asked for: an answer without a key is an error, never a plain upload
   if(SEC){const j=await r.json();if(!j.k||!j.sid)throw new Error('no key');enc=await session(keys,pair,j);$('via').textContent='Uploads are encrypted in this browser · direct to your PC'}
   connected=true;fails=0;chip('Connected','on');try{sessionStorage.setItem('mi',code)}catch(e){}if(!busy&&$('vDone').classList.contains('hide'))show('vSel');upd();start();return}
  connected=false;chip('Wrong code','err');$('pmsg').textContent='That pairing code does not match. Check the code shown on the PC.';$('pmsg').className='msg bad';show('vPair');$('code').focus();try{sessionStorage.removeItem('mi')}catch(e){}
 }catch(e){connected=false;chip('Not reachable','err');$('pmsg').textContent=CABLE?'Cannot reach the PC over the cable. Check the cable and that USB tethering is on.':'Cannot reach the PC. Make sure both devices are on the same Wi-Fi.';$('pmsg').className='msg bad';if(!busy)show('vPair');setTimeout(hello,3000)}}
function start(){clearInterval(poll);poll=setInterval(async()=>{
 try{const r=await fetch('/status?c='+encodeURIComponent(code)+'&b='+batch,{cache:'no-store'});const j=await r.json();
  if(!r.ok)throw 0;
  if(fails>=3){chip('Connected','on');connected=true;upd()}fails=0;
  if(typeof j.got=='number'&&j.got>=0&&busy&&window.realHook)window.realHook(j.got);
  if(j.cancel&&busy&&!cancelled){remoteCancel=true;doCancel(true)}
 }catch(e){if(++fails>=3){connected=false;chip('Connection lost','err');upd();if(busy){lost=true;xhrs.forEach(q=>q.abort())}}}},1500)}
$('code').oninput=e=>{const d=e.target.value.replace(/\D/g,'').slice(0,6);e.target.value=d.length>3?d.slice(0,3)+' '+d.slice(3):d;if(d.length==6){code=d;$('pmsg').textContent='';chip('Connecting…','wait');hello()}};
if(code)hello();else{chip('Enter code','wait');show('vPair')}
addEventListener('offline',()=>{chip('Offline','err')});
addEventListener('beforeunload',e=>{if(busy){e.preventDefault();e.returnValue=''}});
// ---------- choosing files ----------
function key(x){return x.rel+'/'+x.f.name+'/'+x.f.size+'/'+x.f.lastModified}
function add(list){const have=new Set(sel.map(key));for(const x of list){if(!have.has(key(x))){have.add(key(x));sel.push(x)}}render()}
function freeUrl(x){if(x.u){URL.revokeObjectURL(x.u);x.u=''}}
function render(){
 const n=sel.length,tot=sel.reduce((a,x)=>a+x.f.size,0);
 $('selCard').classList.toggle('hide',!n);$('selSum').textContent=n+(n==1?' file':' files')+' · '+fmt(tot);
 const L=$('list');L.textContent='';
 sel.slice(0,200).forEach(x=>{
  const d=document.createElement('div');d.className='f';
  let th;if(x.f.type.startsWith('image/')&&x.f.size<25e6){if(!x.u)x.u=URL.createObjectURL(x.f);th=document.createElement('img');th.src=x.u;th.alt='';th.loading='lazy'}else{th=document.createElement('div');th.textContent=ext(x.f.name)}
  th.className='th';d.appendChild(th);
  const t=document.createElement('div');t.className='t';const a=document.createElement('span');a.className='nm';a.textContent=x.f.name;const s=document.createElement('small');s.textContent=(x.rel?x.rel+' · ':'')+fmt(x.f.size);t.append(a,s);d.appendChild(t);
  const b=document.createElement('button');b.className='rm';b.type='button';b.textContent='×';b.setAttribute('aria-label','Remove '+x.f.name);b.onclick=()=>{freeUrl(x);sel.splice(sel.indexOf(x),1);render()};d.appendChild(b);L.appendChild(d)});
 if(n>200){const m=document.createElement('div');m.className='more';m.textContent='and '+(n-200)+' more files';L.appendChild(m)}
 $('send').textContent=n?'Send '+n+(n==1?' file':' files'):'Send';upd()}
function upd(){$('send').disabled=!sel.length||!connected||busy}
$('bPick').onclick=()=>$('pick').click();
if(!('webkitdirectory' in $('pickDir')))$('bDir').classList.add('hide');else $('bDir').onclick=()=>$('pickDir').click();
$('pick').onchange=e=>{add([...e.target.files].map(f=>({f,rel:''})));e.target.value=''};
$('pickDir').onchange=e=>{add([...e.target.files].map(f=>{const p=f.webkitRelativePath||'';const i=p.lastIndexOf('/');return{f,rel:i>0?p.slice(0,i):''}}));e.target.value=''};
$('clear').onclick=()=>{sel.forEach(freeUrl);sel=[];render()};
async function walk(en,base,out){
 if(en.isFile){await new Promise(r=>en.file(f=>{out.push({f,rel:base});r()},()=>r()))}
 else if(en.isDirectory){const rd=en.createReader(),dir=base?base+'/'+en.name:en.name;let b;do{b=await new Promise(r=>rd.readEntries(r,()=>r([])));for(const e of b)await walk(e,dir,out)}while(b.length)}}
const dz=$('drop');
['dragenter','dragover'].forEach(t=>dz.addEventListener(t,e=>{e.preventDefault();dz.classList.add('over')}));
['dragleave','drop'].forEach(t=>dz.addEventListener(t,e=>{e.preventDefault();dz.classList.remove('over')}));
dz.addEventListener('drop',async e=>{const out=[],its=[...(e.dataTransfer.items||[])];
 if(its.length&&its[0].webkitGetAsEntry){const ens=its.map(i=>i.webkitGetAsEntry()).filter(Boolean);for(const en of ens)await walk(en,'',out)}
 else[...e.dataTransfer.files].forEach(f=>out.push({f,rel:''}));
 add(out)});
dz.addEventListener('keydown',e=>{if(e.key=='Enter'||e.key==' '){e.preventDefault();$('pick').click()}});
// ---------- sending (same routes and headers as before; X-Rel keeps folder structure) ----------
async function up(x,i,n,off,tot,onp,part){const f=x.f;let body=part?f.slice(part.o,part.o+part.l):f,box=null;
 if(SEC){if(!enc)return'fail';try{box=await seal(body)}catch(e){return'fail'}body=box.body}
 if(cancelled||lost)return'cancel';
 return new Promise(r=>{const q=new XMLHttpRequest();xhrs.push(q);q.open('POST','/up');
 const hd=[['X-Code',code],['X-Name',encodeURIComponent(f.name)],['X-Batch',batch],['X-Index',i+1],['X-Count',n],['X-Offset',off],['X-BatchTotal',tot]];
 if(x.rel)hd.push(['X-Rel',encodeURIComponent(x.rel)]);
 if(part)hd.push(['X-FileId','f'+(i+1)],['X-FileSize',f.size],['X-FileOffset',part.o]);
 if(box)hd.push(['X-Sid',enc.sid],['X-CN',box.cn],['X-PlainLen',box.plain]);
 hd.forEach(([k,v])=>q.setRequestHeader(k,v));
 q.upload.onprogress=p=>onp(box&&p.total?Math.round(p.loaded*box.plain/p.total):p.loaded);
 q.onload=()=>{if(q.status==412)hello();r(q.status==200?'ok':q.status==409?'cancel':'fail')};q.onerror=()=>r('fail');q.onabort=()=>r('cancel');q.send(body)})}
// one big file (when only 1-2 files are sent) goes as 4 parts at the same time: much faster than one single connection
async function upFile(x,i,n,off,tot,onp){
 const f=x.f,P=(f.size>=8388608&&n<=2)?4:1;
 // encrypted: a big file goes as 4 MB parts, one after another, so only one part is held in memory
 if(SEC&&f.size>PART){for(let o=0;o<f.size;o+=PART){const res=await up(x,i,n,off,tot,l=>onp(o+l),{o,l:Math.min(PART,f.size-o)});if(res!='ok')return res}return'ok'}
 if(P==1)return up(x,i,n,off,tot,onp);
 const ch=Math.ceil(f.size/P),got=new Array(P).fill(0);
 const rs=await Promise.all(got.map((_,k)=>up(x,i,n,off,tot,l=>{got[k]=l;onp(got.reduce((a,b)=>a+b,0))},{o:k*ch,l:Math.min(ch,f.size-k*ch)})));
 return rs.includes('cancel')?'cancel':rs.every(v=>v=='ok')?'ok':'fail'}
async function doCancel(fromPc){
 cancelled=true;xhrs.forEach(q=>q.abort());   // stop the upload FIRST (this also frees the browser's connections), then tell the PC
 if(!fromPc){try{await fetch('/cancel',{method:'POST',headers:{'X-Code':code,'X-Batch':batch}})}catch(e){}}}
$('cancel').onclick=()=>{$('sheet').classList.remove('hide');$('keep').focus()};
$('keep').onclick=()=>$('sheet').classList.add('hide');
$('yes').onclick=()=>{$('sheet').classList.add('hide');if(busy)doCancel(false)};
function setP(p){p=Math.min(100,Math.max(0,p));$('pct').textContent=Math.round(p)+'%';$('bar').style.width=p+'%';$('barw').setAttribute('aria-valuenow',Math.round(p))}
function finish(kind,title,sub,stats,failed){
 const I={ok:'<path d="M5 12.5l4.5 4.5L19 7.5"/>',bad:'<path d="M6 6l12 12M18 6L6 18"/>',warn:'<path d="M12 8v5M12 16.5v.5"/>'};
 $('dIco').className='ico '+kind;$('dIco').innerHTML='<svg viewBox="0 0 24 24">'+I[kind]+'</svg>';$('dT').textContent=title;$('dS').textContent=sub;
 $('dStats').innerHTML='';stats.forEach(([v,l])=>{const d=document.createElement('div'),b=document.createElement('b'),s=document.createElement('span');b.textContent=v;s.textContent=l;d.append(b,s);$('dStats').appendChild(d)});
 $('dFail').innerHTML='';failed.slice(0,8).forEach(n=>{const li=document.createElement('li');li.textContent='✗ '+n;$('dFail').appendChild(li)});
 if(failed.length>8){const li=document.createElement('li');li.textContent='and '+(failed.length-8)+' more';$('dFail').appendChild(li)}
 show('vDone')}
async function send(){
 if(!sel.length||!connected||busy)return;
 const fs=sel.slice();busy=true;cancelled=false;remoteCancel=false;lost=false;
 batch=Date.now().toString(36)+Math.random().toString(36).slice(2,6);upd();
 show('vTx');setP(0);$('sub').textContent='Sending to '+pcName;
 const total=fs.reduce((a,x)=>a+x.f.size,0)||1;let sent=0,okBytes=0,okc=0,bad=0,consec=0,sp=0,lt=Date.now(),ld=0;const t0=Date.now(),failed=[];
 let rl=0,rt=0,rsp=0,real=false,ci=0;
 const stat=(done,v)=>{$('sSp').textContent=v>1?fmt(v)+'/s':'—';$('sEta').textContent=v>1?fmtT((total-done)/v):'—';$('sSent').textContent=fmt(Math.min(done,total))+' of '+fmt(total);$('sLeft').textContent=Math.max(fs.length-ci-1,0)+''};
 // the PC reports the bytes it really received (/status); until that arrives the browser's own upload progress is used
 window.realHook=g=>{real=true;const n=Date.now();if(rt){const inst=(g-rl)/((n-rt)/1000);rsp=rsp?rsp*.6+inst*.4:inst}rt=n;rl=g;setP(100*g/total);stat(g,rsp)};
 const set=(done,i)=>{ci=i;if(!real)setP(100*done/total);const now=Date.now();if(now-lt>400){const inst=(done-ld)/((now-lt)/1000);sp=sp?sp*.7+inst*.3:inst;lt=now;ld=done}
  const x=fs[Math.min(i,fs.length-1)];$('fn').textContent=(x.rel?x.rel+'/':'')+x.f.name;$('fm').textContent='File '+(i+1)+' of '+fs.length+' · '+fmt(x.f.size);
  if(!real)stat(done,sp||done/Math.max((now-t0)/1000,.3))};
 set(0,0);
 for(let i=0;i<fs.length;i++){
  const res=await upFile(fs[i],i,fs.length,sent,total,l=>set(sent+l,i));
  if(res=='cancel'&&!cancelled&&!lost){cancelled=true;remoteCancel=true}
  if(res=='cancel'||cancelled)break;
  if(res=='ok'){okc++;consec=0;okBytes+=fs[i].f.size}
  else{bad++;consec++;failed.push(fs[i].f.name);if(consec>=2&&!connected)break}
  sent+=fs[i].f.size;set(sent,i)}
 xhrs=[];window.realHook=null;
 if(!cancelled&&connected&&!lost){try{const rr=await fetch('/done',{method:'POST',headers:{'X-Code':code,'X-Batch':batch,'X-Failed':bad}});const jj=await rr.json();if(jj.cancel){cancelled=true;remoteCancel=true}}catch(e){}}
 const dur=(Date.now()-t0)/1000;busy=false;
 const S=[[okc+'',okc==1?'File sent':'Files sent'],[fmt(okBytes),'Data sent'],[fmtT(dur),'Duration'],[okBytes>0&&dur>0.5?fmt(okBytes/dur)+'/s':'–','Average speed']];
 if(cancelled){try{navigator.vibrate&&navigator.vibrate([70,50,70])}catch(e){}finish('warn','Transfer cancelled',remoteCancel?'Cancelled by the PC.':(okc?okc+' file(s) arrived before you cancelled.':'Nothing was transferred.'),S,[])}
 else if(!connected||lost){finish('bad','Connection interrupted',okc+' of '+fs.length+' files arrived. Reconnect and send the rest again.',S,failed)}
 else if(bad==0){finish('ok','Transfer complete',fs.length+(fs.length>1?' files':' file')+' sent to '+pcName+'.',S,[]);sel.forEach(freeUrl);sel=[];render()}
 else{finish('bad','Finished with errors',okc+' of '+fs.length+' sent. Try the failed files again.',S,failed)}
 upd()}
$('send').onclick=send;
$('more').onclick=()=>{if(connected)show('vSel');else show('vPair')};
</script>
</body></html>
""";
}

// The body of ONE request on a connection that may stay open: first the bytes that arrived with the header, then the network,
// never more than Content-Length. Writes (the answer) go straight to the network.
sealed class RequestStream : Stream
{
    readonly Stream net; readonly byte[] pre; int preOff, preLen; long left; readonly bool wantKeep;
    public RequestStream(Stream net, byte[] pre, int preOff, int preLen, long length, bool wantKeep)
    { this.net = net; this.pre = pre; this.preOff = preOff; this.preLen = Math.Max(0, preLen); left = length; this.wantKeep = wantKeep; }

    public bool CanKeep => wantKeep && left == 0;   // the whole body was read, so the next bytes on the line are the next request
    public bool Kept;                               // set by Reply when it promised "Connection: keep-alive"

    public override ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct = default)
    {
        if (left <= 0 || dest.Length == 0) return new(0);
        if (dest.Length > left) dest = dest[..(int)left];
        if (preLen > 0)
        {
            int k = Math.Min(preLen, dest.Length); pre.AsMemory(preOff, k).CopyTo(dest); preOff += k; preLen -= k; left -= k; return new(k);
        }
        return FromNet(dest, ct);
    }
    async ValueTask<int> FromNet(Memory<byte> dest, CancellationToken ct) { int n = await net.ReadAsync(dest, ct); left -= n; return n; }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => net.WriteAsync(buffer, offset, count, ct);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> src, CancellationToken ct = default) => net.WriteAsync(src, ct);
    public override Task FlushAsync(CancellationToken ct) => net.FlushAsync(ct);
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
