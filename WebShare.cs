using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MoveIt;

// Small web server so a phone/tablet (Android or iPhone) can scan the QR code and send files.
// Handshake: the page calls /hello with the pairing code; /status doubles as keep-alive + cancel signal;
// /up uploads one file; /cancel and /done close a batch. All endpoints require the pairing code.
public class WebShare
{
    public const int Port = 50507;

    sealed class Batch { public bool Cancelled, CancelRaised; public long Done; public List<ReceivedFile> Files = new(); public HashSet<long> PackDone = new(); }
    int uidSeq; readonly Dictionary<int, long> live = new();   // bytes received so far of every upload running right now (the phone may send several files at once)
    void Report(Batch b, int uid, long got, long batchTotal, string name, int idx, int count)
    {
        long sum; lock (gate) { if (got >= 0) live[uid] = got; sum = b.Done; foreach (var v in live.Values) sum += v; }
        prog(new(sum, batchTotal, 0, name, idx, count));
    }

    readonly string code, dest, devName;
    readonly Action<RxEvent> raise; readonly Action<Prog> prog;
    readonly CancellationTokenSource cts = new();
    readonly object gate = new();
    readonly Dictionary<string, byte[]> encKeys = new();   // session id -> phone-to-laptop session key (WebEnc.cs)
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
    public static string? ApkPath() { var p = Path.Combine(AppContext.BaseDirectory, "Companion", "MoveIt-Companion.apk"); return File.Exists(p) ? p : null; }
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
    public Func<string, Task<bool>>? AskPair { get; set; }
    int pairBusy;
    bool turboOn;
    public void Start() { if (!turboOn) { turboOn = true; Turbo.On(); Nearby.ReceiverOn(); } try { ThreadPool.GetMinThreads(out var mw, out var mi); if (mw < 64) ThreadPool.SetMinThreads(64, Math.Max(mi, 64)); } catch { } l = new TcpListener(IPAddress.Any, Port); try { l.Server.ReceiveBufferSize = 1 << 20; } catch { } l.Start(); _ = Task.Run(Loop); _ = Task.Run(Watch); }   // big receive window is chosen when the connection starts, so it is set on the listener
    public void Stop() { if (turboOn) { turboOn = false; Turbo.Off(); Nearby.ReceiverOff(); } cts.Cancel(); CancelUploads(); DropParts(""); try { l?.Stop(); } catch { } }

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
            try { var c = await l!.AcceptTcpClientAsync(cts.Token); c.NoDelay = true; try { c.ReceiveBufferSize = 1 << 20; } catch { } _ = Task.Run(() => Handle(c)); }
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

    bool CodeOk(string? c) => c != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(c), Encoding.UTF8.GetBytes(code));

    Batch GetBatch(string id, bool create = true)
    {
        lock (gate)
        {
            if (!batches.TryGetValue(id, out var b))
            {
                if (!create) return new Batch();
                if (batches.Count > 50) batches.Clear();
                b = new Batch(); batches[id] = b;
            }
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

    async Task Handle(TcpClient c)
    {
        using (c)
        {
            try
            {
                var s = c.GetStream();
                var buf = new byte[16384]; int len = 0, end = -1;
                while (end < 0 && len < buf.Length)
                {
                    int n = await s.ReadAsync(buf.AsMemory(len), cts.Token); if (n == 0) return; len += n;
                    end = Find(buf, len);
                }
                if (end < 0) return;
                var lines = Encoding.ASCII.GetString(buf, 0, end).Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 2) return;
                var h = new Dictionary<string, string>();
                foreach (var ln in lines.Skip(1)) { int i = ln.IndexOf(':'); if (i > 0) h[ln[..i].Trim().ToLower()] = ln[(i + 1)..].Trim(); }
                var ua = h.GetValueOrDefault("user-agent", "");
                var route = first[1].Split('?')[0];

                if (first[0] == "GET")
                {
                    if (route == "/logo.png")
                    {
                        var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
                        if (File.Exists(lp)) { await Reply(s, 200, "image/png", File.ReadAllBytes(lp)); return; }
                        await Reply(s, 404, "text/plain", "no logo"); return;
                    }
                    if (route == "/pair")
                    {
                        // "Laptops nearby": the phone asks to connect. The person on the laptop taps Allow; only then the pairing code is handed over.
                        if (AskPair == null || Interlocked.Exchange(ref pairBusy, 1) == 1) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return; }
                        bool okPair = false;
                        try
                        {
                            var who = Uri.UnescapeDataString(Q(first[1], "n")); if (who.Length == 0 || who.Length > 60) who = "A phone";
                            okPair = await AskPair(who).WaitAsync(TimeSpan.FromSeconds(40));
                        }
                        catch { okPair = false; }
                        finally { Interlocked.Exchange(ref pairBusy, 0); }
                        if (okPair) await Reply(s, 200, "application/json", "{\"ok\":true,\"code\":" + System.Text.Json.JsonSerializer.Serialize(code) + "}");
                        else await Reply(s, 403, "application/json", "{\"ok\":false}");
                        return;
                    }
                    if (route == "/hello")
                    {
                        if (!CodeOk(Q(first[1], "c"))) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return; }
                        Touch(ua);
                        string encPart = "";
                        var phoneKey = Q(first[1], "k");
                        if (phoneKey.Length > 0)
                        {
                            try
                            {
                                var (srvPub, sid, sessKey) = WebEnc.Accept(Convert.FromBase64String(phoneKey), code);
                                lock (gate) { if (encKeys.Count > 200) encKeys.Clear(); encKeys[sid] = sessKey; }
                                encPart = ",\"k\":\"" + Convert.ToBase64String(srvPub) + "\",\"sid\":\"" + sid + "\"";
                            }
                            catch { encPart = ""; }   // a bad key: the phone falls back to plain HTTP
                        }
                        await Reply(s, 200, "application/json", "{\"ok\":true,\"name\":" + System.Text.Json.JsonSerializer.Serialize(devName) + encPart + "}"); return;
                    }
                    if (route == "/status")
                    {
                        if (!CodeOk(Q(first[1], "c"))) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return; }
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
                        await Reply(s, 200, "application/json", "{\"ok\":true,\"cancel\":" + (cancel ? "true" : "false") + ",\"got\":" + got + "}"); return;
                    }
                    if (route == "/android/prog")
                    {
                        if (!CodeOk(Q(first[1], "c"))) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return; }
                        Touch(ua);
                        int.TryParse(Q(first[1], "p"), out var pp); var pt = Q(first[1], "s"); if (pt.Length > 80) pt = pt[..80];
                        ScanProgress?.Invoke(Math.Clamp(pp, 0, 100), pt, Q(first[1], "t") == "1", Q(first[1], "g"));
                        await Reply(s, 200, "application/json", "{\"ok\":true}"); return;
                    }
                    if (route == "/android/plan")
                    {
                        if (!CodeOk(Q(first[1], "c"))) { await Reply(s, 403, "application/json", "{\"ok\":false}"); return; }
                        Touch(ua);
                        await Reply(s, 200, "application/json", PlanProvider?.Invoke() ?? "{\"ready\":false}"); return;
                    }
                    if (route == "/moveit.apk")   // the Android companion app, served from this laptop (no internet needed); needs the pairing code
                    {
                        if (!CodeOk(Q(first[1], "c"))) { await Reply(s, 403, "text/plain", "Wrong code"); return; }
                        var ap = ApkPath();
                        if (ap == null) { await Reply(s, 404, "text/plain", "The Android app file is not included in this copy of MOVE IT."); return; }
                        await Reply(s, 200, "application/vnd.android.package-archive", File.ReadAllBytes(ap)); return;
                    }
                    await Reply(s, 200, "text/html; charset=utf-8", Page.Replace("%%NAME%%", WebUtility.HtmlEncode(devName)).Replace("%%CABLE%%", Cable ? "true" : "false")); return;
                }

                if (first[0] != "POST" || !h.TryGetValue("x-code", out var cd) || !CodeOk(cd))
                { await Reply(s, 403, "text/plain", "Wrong code"); return; }
                var batchId = h.GetValueOrDefault("x-batch", "default");

                // encrypted body (phone app, see WebEnc.cs): from here on the handlers read plain bytes through bs
                Stream bs = s; int blen = len;
                if (h.TryGetValue("x-sid", out var xsid) && (route == "/up" || route == "/pack" || route == "/android/scan"))
                {
                    byte[]? sessKey2 = null; lock (gate) encKeys.TryGetValue(xsid, out sessKey2);
                    if (sessKey2 == null || !h.TryGetValue("x-cn", out var xcn) || xcn.Length != 32 || !h.TryGetValue("x-plainlen", out var xpl) || !long.TryParse(xpl, out var plainLen) || plainLen < 0)
                    { await Reply(s, 412, "text/plain", "Encryption key unknown. Connect again."); return; }
                    bs = new WebDecStream(s, buf, end + 4, len - (end + 4), WebEnc.ConnKey(sessKey2, Convert.FromHexString(xcn)));
                    blen = end + 4; h["content-length"] = plainLen.ToString(); Encrypted = true;
                }

                if (route == "/cancel")
                {
                    var b = GetBatch(batchId); bool raiseIt;
                    lock (gate) { b.Cancelled = true; raiseIt = !b.CancelRaised; b.CancelRaised = true; androidBusy = false; }
                    CancelUploads(); DropParts(batchId + "|");
                    if (raiseIt) raise(new(RxState.Cancelled, "Cancelled from the phone", peerName, peerType));
                    await Reply(s, 200, "application/json", "{\"ok\":true}"); return;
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
                    await Reply(s, 200, "application/json", b.Cancelled ? "{\"ok\":true,\"cancel\":true}" : "{\"ok\":true}"); return;
                }
                if (route == "/android/scan")
                {
                    if (!h.TryGetValue("content-length", out var scl) || !int.TryParse(scl, out var sl) || sl < 0 || sl > 8_000_000) { await Reply(s, 411, "text/plain", "Length required (max 8 MB)"); return; }
                    var body = new byte[sl]; int have = Math.Max(0, Math.Min(blen - (end + 4), sl)); if (have > 0) Buffer.BlockCopy(buf, end + 4, body, 0, have);
                    while (have < sl) { int n = await bs.ReadAsync(body.AsMemory(have, sl - have), cts.Token); if (n == 0) return; have += n; }
                    Touch(ua); Companion = true;
                    ScanReceived?.Invoke(Encoding.UTF8.GetString(body));
                    await Reply(s, 200, "application/json", "{\"ok\":true}"); return;
                }
                if (route == "/sink" && h.TryGetValue("content-length", out var sinkLen) && long.TryParse(sinkLen, out var sinkTotal) && CodeOk(h.GetValueOrDefault("x-code", "")))
                {
                    // speed test of the phone: read the bytes and throw them away (no disk, no progress), so only the Wi-Fi / cable speed is measured
                    long sgot = Math.Max(0, len - (end + 4)); var junk = new byte[1 << 18];
                    try { while (sgot < sinkTotal) { int sn = await s.ReadAsync(junk.AsMemory(0, (int)Math.Min(junk.Length, sinkTotal - sgot)), cts.Token); if (sn == 0) break; sgot += sn; } } catch { }
                    try { await Reply(s, 200, "application/json", "{\"ok\":true}"); } catch { }
                    return;
                }
                if (route == "/pack") { await UploadPack(bs, buf, blen, end, h, batchId, ua); return; }
                if (route == "/up" && h.TryGetValue("x-name", out var nm)) { if (h.ContainsKey("x-fileid")) await UploadRange(bs, buf, blen, end, h, batchId, nm, ua); else await Upload(bs, buf, blen, end, h, batchId, nm, ua); return; }
                await Reply(s, 404, "text/plain", "Not found");
            }
            catch { }
        }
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
            if (catKey != "" && h.TryGetValue("x-rel", out var rel))
                foreach (var seg in Uri.UnescapeDataString(rel).Split('/', '\\')) { if (seg == "" || seg == "." || seg == "..") continue; dir = Path.Combine(dir, Net.CleanSegment(seg)); }
            lock (gate) { CurCat = catKey; if (catKey != "") androidBusy = true; }
            Directory.CreateDirectory(dir);
            fin = Net.UniquePath(Path.Combine(dir, name)); part = fin + ".part";
        }
        catch (Exception e) { await Reply(s, 500, "text/plain", "Cannot save: " + e.Message); raise(new(RxState.Failed, "Cannot save the file: " + e.Message, peerName, peerType)); return; }

        using var up = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        lock (gate) uploads.Add(up);
        bool ok = false, netFail = false;   // netFail: the phone side broke (not a disk problem)
        try
        {
            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 18, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                try { if (total > 0 && total < (1L << 40)) fs.SetLength(total); } catch { }   // reserve the disk space once: faster writes, less fragmentation
                long got = 0, lastRaise = 0; int body = len - (end + 4);
                Report(b, uid, 0, batchTotal, name, idx, count);
                if (body > 0) { int w = (int)Math.Min(body, total); await fs.WriteAsync(buf.AsMemory(end + 4, w), up.Token); got = w; }
                var b2 = new byte[1 << 19];
                while (got < total)
                {
                    int n;
                    try { n = await s.ReadAsync(b2.AsMemory(0, (int)Math.Min(b2.Length, total - got)), up.Token); }
                    catch (Exception) when (!up.IsCancellationRequested) { netFail = true; throw; }
                    if (n == 0) { netFail = true; throw new IOException("Phone disconnected during upload"); }
                    await fs.WriteAsync(b2.AsMemory(0, n), up.Token); got += n;
                    long now = Environment.TickCount64; lastSeen = now;
                    if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, got, batchTotal, name, idx, count); }
                }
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
                else { k = await s.ReadAsync(dst.AsMemory(off, n), up.Token); if (k == 0) throw new IOException("Phone disconnected during upload"); }
                off += k; n -= k;
            }
        }
        var failedIdx = new List<long>(); int saved = 0; string curPart = ""; FileStream? fs = null;
        try
        {
            long used = 0; var hd = new byte[4]; var tmp = new byte[1 << 18]; long lastRaise = 0;
            while (used < bodyTotal)
            {
                await Fill(hd, 0, 4); int ml = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(hd); used += 4;
                if (ml <= 0 || ml > 16384 || used + ml > bodyTotal) throw new IOException("Bad pack");
                var mb = new byte[ml]; await Fill(mb, 0, ml); used += ml;
                var mp = Encoding.UTF8.GetString(mb).Split('\n');
                if (mp.Length < 4 || !long.TryParse(mp[0], out var fidx) || !long.TryParse(mp[3], out var size) || size < 0 || used + size > bodyTotal) throw new IOException("Bad pack");
                bool skipDone; lock (gate) skipDone = b.PackDone.Contains(fidx);   // saved by an earlier try of this pack
                string name = "", fin = ""; curPart = ""; fs = null;
                if (!skipDone)
                {
                    try
                    {
                        name = Net.CleanSegment(Path.GetFileName(Uri.UnescapeDataString(mp[1])));
                        var dir = catKey == "" ? Path.Combine(dest, "FromPhone") : Path.Combine(dest, "Android-Migration", CatDirs[catKey]);
                        if (catKey != "" && mp[2].Length > 0)
                            foreach (var seg in Uri.UnescapeDataString(mp[2]).Split('/', '\\')) { if (seg == "" || seg == "." || seg == "..") continue; dir = Path.Combine(dir, Net.CleanSegment(seg)); }
                        Directory.CreateDirectory(dir);
                        fin = Net.UniquePath(Path.Combine(dir, name)); curPart = fin + ".part";
                        fs = new FileStream(curPart, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
                    }
                    catch { fs = null; if (curPart != "") Net.TryDelete(curPart); curPart = ""; }
                }
                Report(b, uid, 0, batchTotal, name, (int)fidx, count);
                long left = size, got = 0;
                while (left > 0)
                {
                    int k = (int)Math.Min(tmp.Length, left); await Fill(tmp, 0, k);   // always read the bytes, even when the file is skipped, so the stream stays in step
                    if (fs != null)
                    {
                        try { await fs.WriteAsync(tmp.AsMemory(0, k), up.Token); }
                        catch (OperationCanceledException) { throw; }
                        catch { try { await fs.DisposeAsync(); } catch { } fs = null; Net.TryDelete(curPart); curPart = ""; }
                    }
                    left -= k; got += k; used += k; lastSeen = Environment.TickCount64;
                    long now = Environment.TickCount64; if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, got, batchTotal, name, (int)fidx, count); }
                }
                if (skipDone) { saved++; lock (gate) { b.Done += size; live[uid] = 0; } continue; }
                if (fs == null) { failedIdx.Add(fidx); continue; }
                await fs.DisposeAsync(); fs = null;
                File.Move(curPart, fin); curPart = "";
                lock (gate) { b.Files.Add(new(Path.GetFileName(fin), size)); b.Done += size; b.PackDone.Add(fidx); live[uid] = 0; }
                AddStat(catKey, true, size); saved++;
                Report(b, uid, 0, batchTotal, name, (int)fidx, count);
            }
            lock (gate) live.Remove(uid);
            await Reply(s, 200, "application/json", "{\"ok\":true,\"saved\":" + saved + ",\"failed\":[" + string.Join(",", failedIdx) + "]}");
        }
        catch (Exception)
        {
            try { if (fs != null) await fs.DisposeAsync(); } catch { }
            if (curPart != "") Net.TryDelete(curPart);
            bool cancelled; lock (gate) cancelled = b.Cancelled;
            try { await Reply(s, 409, "application/json", "{\"cancel\":true}"); } catch { }   // the phone sees the broken line / 409 and sends the unsaved files again
            if (cancelled) return;
        }
        finally { lock (gate) { uploads.Remove(up); live.Remove(uid); } }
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

        PartFile pf; string name;
        try
        {
            lock (partLock)
            {
                if (!partFiles.TryGetValue(key, out pf!))
                {
                    var nm2 = Net.CleanSegment(Path.GetFileName(Uri.UnescapeDataString(nm)));
                    var dir = catKey == "" ? Path.Combine(dest, "FromPhone") : Path.Combine(dest, "Android-Migration", CatDirs[catKey]);
                    if (catKey != "" && h.TryGetValue("x-rel", out var rel))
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
            // two buffers: the network reads the next block while the disk still writes the previous one (a slow laptop disk no longer stops the Wi-Fi)
            byte[] cur = new byte[1 << 20], other = new byte[1 << 20];
            Task pending = Task.CompletedTask;
            while (got < total)
            {
                int n;
                try { n = await s.ReadAsync(cur.AsMemory(0, (int)Math.Min(cur.Length, total - got)), up.Token); }
                catch (Exception) when (!up.IsCancellationRequested) { netFail = true; throw; }
                if (n == 0) { netFail = true; throw new IOException("Phone disconnected during upload"); }
                await pending;   // the previous block is on disk, so the other buffer is free again
                pending = RandomAccess.WriteAsync(pf.Handle!, cur.AsMemory(0, n), fileOff + got, up.Token).AsTask();
                got += n; var swap = cur; cur = other; other = swap;
                long now = Environment.TickCount64; lastSeen = now;
                if (now - lastRaise > 150) { lastRaise = now; Report(b, uid, got, batchTotal, name, idx, count); }
            }
            await pending;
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
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {Reason(code)}\r\nContent-Type: {type}\r\nContent-Length: {b.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head); await s.WriteAsync(b); await s.FlushAsync();
    }

    const string Page = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#0b0f2e"><title>MoveIt</title><style>
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
:root{--bg:#0b0f2e;--card:rgba(255,255,255,.07);--line:rgba(167,139,250,.28);--txt:#f5f7ff;--dim:rgba(226,232,255,.72);--acc:#22d3ee;--acc2:#8b5cf6;--pink:#f472b6;--ok:#34d399;--bad:#f87171}
html,body{margin:0;min-height:100%}
body{font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif;color:var(--txt);background:radial-gradient(120% 80% at 10% 0%,#2a1670 0%,transparent 55%),radial-gradient(110% 70% at 100% 100%,#06485e 0%,transparent 55%),var(--bg);min-height:100dvh;display:flex;justify-content:center;padding:max(16px,env(safe-area-inset-top)) 16px max(16px,env(safe-area-inset-bottom))}
.bg{position:fixed;inset:0;z-index:0;overflow:hidden;pointer-events:none}
.bg i{position:absolute;border-radius:50%;filter:blur(90px);opacity:.5;transition:background 1s}
.bg .glow{left:50%;top:-34vh;width:150vw;height:70vh;transform:translateX(-50%);background:radial-gradient(closest-side,var(--g1),var(--g2) 55%,transparent 100%);filter:blur(24px);opacity:.55;transition:opacity .6s}
body{--g1:rgba(139,92,246,.75);--g2:rgba(34,211,238,.4)}
body.st-ok{--g1:rgba(52,211,153,.62);--g2:rgba(45,212,191,.3)}
.chip.on{background:rgba(52,211,153,.16);border-color:rgba(52,211,153,.55);color:#a7f3d0}
.card{background:linear-gradient(160deg,rgba(139,92,246,.22),rgba(34,211,238,.08) 60%,rgba(255,255,255,.04));box-shadow:0 12px 40px rgba(10,6,50,.55),inset 0 1px 0 rgba(255,255,255,.14)}
@keyframes breathe{50%{opacity:.95;transform:translateX(-50%) scale(1.07)}}
body.st-busy .glow{animation:breathe 2.4s ease-in-out infinite}
body.st-done{--g1:rgba(52,211,153,.7);--g2:rgba(16,185,129,.28)}
body.st-done .b1{background:#059669}body.st-done .b2{background:#14b8a6}
body.st-bad{--g1:rgba(248,113,113,.8);--g2:rgba(220,38,38,.38)}
body.st-bad .b1{background:#dc2626}body.st-bad .b2{background:#f97316}
body.st-bad .card{border-color:rgba(248,113,113,.45);box-shadow:0 0 70px rgba(220,38,38,.2)}
.card{transition:border-color .5s,box-shadow .5s}
.b1{width:340px;height:340px;background:#8b5cf6;top:-120px;left:-100px}.b2{width:300px;height:300px;background:#06b6d4;bottom:-100px;right:-100px}
main{position:relative;z-index:1;width:100%;max-width:520px;display:flex;flex-direction:column;gap:14px}
header{display:flex;align-items:center;gap:12px;padding:4px 2px}
.logo{width:40px;height:40px;border-radius:12px}
header h1{margin:0;font-size:20px;font-weight:650;letter-spacing:.2px;flex:1}
.chip{display:flex;align-items:center;gap:7px;padding:7px 12px;border-radius:999px;background:var(--card);border:1px solid var(--line);font-size:13px;color:var(--dim);white-space:nowrap}
.chip i{width:8px;height:8px;border-radius:50%;background:#94a3b8}
.chip.on{color:#d1fae5}.chip.on i{background:var(--ok);box-shadow:0 0 0 0 rgba(52,211,153,.7);animation:ring 1.8s infinite}@keyframes ring{70%{box-shadow:0 0 0 8px rgba(52,211,153,0)}100%{box-shadow:0 0 0 0 rgba(52,211,153,0)}}
.conn{display:flex;align-items:center;gap:12px;padding:12px 14px;border-radius:18px;background:linear-gradient(135deg,rgba(16,185,129,.28),rgba(34,211,238,.16));border:1px solid rgba(52,211,153,.5);margin-bottom:6px}
.conn .ck{width:34px;height:34px;border-radius:50%;background:linear-gradient(135deg,#10b981,#34d399);display:flex;align-items:center;justify-content:center;box-shadow:0 0 18px rgba(52,211,153,.6);flex:none}
.conn .ck svg{width:18px;height:18px;stroke:#fff;fill:none;stroke-width:3;stroke-linecap:round;stroke-linejoin:round}
.conn b{display:block;font-size:15px}.conn span{font-size:12px;color:#a7f3d0}
body.st-ok .dial:before{content:"";position:absolute;inset:-8px;border-radius:50%;border:2px solid rgba(52,211,153,.45);animation:halo 2.2s ease-out infinite}@keyframes halo{0%{transform:scale(.92);opacity:.9}100%{transform:scale(1.12);opacity:0}}
.chip.err i{background:var(--bad)}.chip.wait i{background:#fbbf24;animation:pulse 1.2s infinite}.chip.wait{color:#fde68a;border-color:rgba(251,191,36,.45)}.chip.err{color:#fecaca;border-color:rgba(248,113,113,.5)}
@keyframes pulse{50%{opacity:.35}}
a.btn{display:block;text-align:center;text-decoration:none}
#fx{position:fixed;inset:0;width:100%;height:100%;pointer-events:none;z-index:0}header,.card,.list{position:relative;z-index:1}
.card{border-radius:24px;background:var(--card);border:1px solid var(--line);padding:20px;backdrop-filter:blur(20px);-webkit-backdrop-filter:blur(20px)}
.to{font-size:14px;color:var(--dim);text-align:center}.to b{color:#c4b5fd}
.dial{position:relative;width:176px;height:176px;margin:14px auto 10px;display:flex;align-items:center;justify-content:center}
.dial svg{position:absolute;inset:0;width:100%;height:100%;transform:rotate(-90deg)}
.trk{fill:none;stroke:rgba(167,139,250,.22);stroke-width:7}.arc{fill:none;stroke:url(#g);stroke-width:7;stroke-linecap:round;stroke-dasharray:326.7;stroke-dashoffset:326.7;transition:stroke-dashoffset .3s linear}
.core{width:124px;height:124px;border-radius:50%;display:flex;align-items:center;justify-content:center;flex-direction:column;background:linear-gradient(135deg,var(--pink),var(--acc2) 50%,var(--acc));box-shadow:0 10px 34px rgba(139,92,246,.55);transition:background .3s}
.core svg{position:static;width:44px;height:44px;transform:none;stroke:#fff;fill:none;stroke-width:2.4;stroke-linecap:round;stroke-linejoin:round}
.core .pct{font-size:30px;font-weight:700;display:none}
.busy .core{background:rgba(6,10,24,.7);box-shadow:none}.busy .core svg{display:none}.busy .core .pct{display:block}
.done .core{background:linear-gradient(135deg,#059669,var(--ok))}.bad .core{background:linear-gradient(135deg,#b91c1c,var(--bad))}
.file{text-align:center;min-height:50px}.file .n{font-weight:600;font-size:16px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.file .m{font-size:13px;color:var(--dim);margin-top:3px}
.badge{display:inline-block;padding:1px 7px;border-radius:6px;background:rgba(244,114,182,.2);color:#fbcfe8;font-size:11px;font-weight:700;margin-right:6px;vertical-align:1px}
.stats{display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin-top:12px}
.stats div{background:rgba(139,92,246,.16);border:1px solid rgba(167,139,250,.2);border-radius:14px;padding:9px 6px;text-align:center}
.stats b{display:block;font-size:15px}.stats span{font-size:11px;color:var(--dim)}
.msg{text-align:center;font-size:14px;color:var(--dim);margin-top:12px;min-height:20px;line-height:1.4}.msg.ok{color:var(--ok)}.msg.bad{color:var(--bad)}
.btn{display:block;width:100%;padding:16px;border:0;border-radius:18px;font-size:16px;font-weight:650;color:#fff;background:linear-gradient(135deg,#a855f7,#6366f1 50%,#06b6d4);box-shadow:0 8px 26px rgba(99,102,241,.5);cursor:pointer;text-align:center;transition:transform .12s,opacity .2s;margin-top:14px}
.btn:active{transform:scale(.98)}.btn[disabled],.btn.off{opacity:.4;pointer-events:none}
.btn.ghost{background:transparent;border:1px solid rgba(248,113,113,.55);color:var(--bad);box-shadow:none}
input[type=file]{display:none}
input[type=text]{width:100%;padding:14px;border-radius:16px;border:1px solid rgba(167,139,250,.5);background:rgba(139,92,246,.14);color:#fff;font-size:22px;text-align:center;letter-spacing:8px;margin-top:12px}
.list{max-height:220px;overflow:auto}.f{padding:10px 12px;border-radius:14px;background:rgba(139,92,246,.14);border:1px solid rgba(167,139,250,.16);margin-top:8px;font-size:14px}
.f span{display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.f small{color:var(--dim)}
.bar{height:4px;border-radius:2px;background:rgba(255,255,255,.12);margin-top:7px}.bar i{display:block;height:100%;width:0;border-radius:2px;background:linear-gradient(90deg,var(--pink),var(--acc2),var(--acc));transition:width .2s}
.hide{display:none!important}
.sheet{position:fixed;inset:0;z-index:5;background:rgba(0,0,0,.55);display:flex;align-items:flex-end;justify-content:center;padding:16px}
.sheet>div{width:100%;max-width:520px;background:#151a45;border:1px solid var(--line);border-radius:24px;padding:22px}
.sheet h3{margin:0 0 6px;font-size:18px}.sheet p{margin:0;color:var(--dim);font-size:14px;line-height:1.45}
.row{display:flex;gap:10px}.row .btn{margin-top:16px;padding:14px}.btn.dim{background:rgba(255,255,255,.1);box-shadow:none}.btn.red{background:#dc2626;box-shadow:none}
@media(min-width:700px){body{align-items:center;padding:32px}main{max-width:720px;gap:20px}.logo{width:56px;height:56px;border-radius:16px}header h1{font-size:28px}.chip{font-size:15px;padding:9px 16px}.card{padding:32px;border-radius:30px}.to{font-size:17px}.dial{width:240px;height:240px;margin:22px auto 16px}.core{width:168px;height:168px}.core svg{width:60px;height:60px}.core .pct{font-size:42px}.file .n{font-size:20px}.file .m{font-size:15px}.stats{gap:14px;margin-top:20px}.stats div{padding:16px 8px;border-radius:18px}.stats b{font-size:20px}.stats span{font-size:13px}.msg{font-size:16px}.btn{padding:20px;font-size:19px;border-radius:22px;margin-top:6px}input[type=text]{font-size:28px;padding:18px}.f{font-size:16px;padding:14px 16px}.list{max-height:40vh}.sheet>div{max-width:620px;padding:30px}.sheet h3{font-size:22px}.sheet p{font-size:16px}}
@media(min-width:1000px){main{max-width:820px}.dial{width:270px;height:270px}.core{width:190px;height:190px}}
@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}}
</style></head><body>
<div class="bg"><i class="glow"></i><i class="b1"></i><i class="b2"></i></div>
<main>
<canvas id="fx" aria-hidden="true"></canvas>
<header><img class="logo" src="/logo.png" alt="" onerror="this.style.display='none'"><h1>MoveIt</h1><div class="chip wait" id="chip"><i></i><span id="chipT">Connecting…</span></div></header>
<section class="card" id="card">
<div class="conn hide" id="conn"><div class="ck"><svg viewBox="0 0 24 24"><path d="M5 12.5l4.5 4.5L19 7.5"/></svg></div><div><b>Connected</b><span id="connT">Ready to send to this PC</span></div></div>
<div class="to">Send to <b id="pcn">%%NAME%%</b></div>
<div class="dial" id="dial">
<svg viewBox="0 0 120 120"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#f472b6"/><stop offset=".5" stop-color="#8b5cf6"/><stop offset="1" stop-color="#22d3ee"/></linearGradient></defs><circle class="trk" cx="60" cy="60" r="52"/><circle id="arc" class="arc" cx="60" cy="60" r="52"/></svg>
<div class="core"><svg id="ic" viewBox="0 0 24 24"><path d="M12 19V5M5 12l7-7 7 7"/></svg><span class="pct" id="pct">0%</span></div>
</div>
<div class="file"><div class="n" id="fn">Ready to send</div><div class="m" id="fm">Choose one or many files</div></div>
<div class="stats hide" id="stats"><div><b id="sSp">–</b><span>Speed</span></div><div><b id="sEta">–</b><span>Time left</span></div><div><b id="sCnt">–</b><span>Files</span></div></div>
<div class="msg" id="msg"></div>
<input id="code" type="text" inputmode="numeric" maxlength="6" placeholder="Pairing code" class="hide">
<label class="btn off" for="pick" id="btn">Choose files</label><input id="pick" type="file" multiple>
<button class="btn ghost hide" id="cancel">Cancel transfer</button>
</section>
<section class="list" id="list"></section>
</main>
<div class="sheet hide" id="sheet"><div><h3>Cancel transfer?</h3><p>The file being sent right now will be discarded. Files that already arrived stay on the PC.</p><div class="row"><button class="btn dim" id="keep">Keep sending</button><button class="btn red" id="yes">Cancel transfer</button></div></div></div>
<script>
const $=id=>document.getElementById(id);
const q=new URLSearchParams(location.search);let code=q.get('c')||'';
const C=326.7;let batch='',xhrs=[],busy=false,connected=false,cancelled=false,remoteCancel=false,lost=false,fails=0,poll=null,pcName=document.getElementById('pcn').textContent;
const fmt=n=>{const u=['B','KB','MB','GB','TB'];let i=0;while(n>=1024&&i<4){n/=1024;i++}return n.toFixed(i?1:0)+' '+u[i]};
const fmtT=s=>!isFinite(s)||s<0?'–':s<60?Math.ceil(s)+'s':s<3600?Math.floor(s/60)+'m '+Math.ceil(s%60)+'s':Math.floor(s/3600)+'h '+Math.floor(s%3600/60)+'m';
const ext=n=>{const i=n.lastIndexOf('.');return i>0&&i<n.length-1?n.slice(i+1,i+6).toUpperCase():'FILE'};
// Particles: leave the dial only while bytes really move (spawn needs a progress event in the last 1.5 s). Cancel = burst that falls away. Off if the device asks for reduced motion.
const FX=(()=>{const c=$('fx'),g=c.getContext('2d'),red=matchMedia('(prefers-reduced-motion: reduce)').matches;let P=[],raf=0,lastB=0,last=0,acc=0;
function size(){const d=devicePixelRatio||1;c.width=innerWidth*d;c.height=innerHeight*d;g.setTransform(d,0,0,d,0,0)}addEventListener('resize',size);size();
function org(){const r=$('dial').getBoundingClientRect();return[r.left+r.width/2,r.top+r.height/2]}
function add(a,sp,life,fall){if(P.length>90)return;const[x,y]=org();P.push({x,y,vx:Math.cos(a)*sp,vy:Math.sin(a)*sp,age:0,life,sz:2+Math.random()*3.5,h:150+Math.random()*150,fall})}
function loop(t){const dt=Math.min((t-last)/1000||0,.05);last=t;g.clearRect(0,0,innerWidth,innerHeight);
 if(busy&&!cancelled&&Date.now()-lastB<1500){acc+=dt;while(acc>.045){acc-=.045;add(-Math.PI/2+(Math.random()-.5)*2.4,110+Math.random()*150,1.4+Math.random(),false)}}
 P=P.filter(p=>(p.age+=dt)<p.life);
 for(const p of P){if(p.fall)p.vy+=520*dt;else{p.vx*=1-.8*dt;p.vy*=1-.8*dt}p.x+=p.vx*dt;p.y+=p.vy*dt;const k=1-p.age/p.life;g.globalAlpha=Math.max(0,k)*.85;g.fillStyle='hsl('+(p.fall?0:p.h)+',85%,'+(p.fall?62:68)+'%)';g.beginPath();g.arc(p.x,p.y,p.sz*(p.fall?1:.5+.5*k),0,6.283);g.fill()}
 g.globalAlpha=1;
 if(P.length||(busy&&!cancelled))raf=requestAnimationFrame(loop);else{raf=0;g.clearRect(0,0,innerWidth,innerHeight)}}
function run(){if(!raf&&!red){last=performance.now();raf=requestAnimationFrame(loop)}}
return{feed(){if(red)return;lastB=Date.now();run()},
 cancel(){if(red)return;for(let i=0;i<46;i++)add(Math.random()*6.283,90+Math.random()*230,1+Math.random()*.9,true);run()},
 stop(){lastB=0}}})();
const CABLE=%%CABLE%%;
function chip(t,cls){$('conn').classList.toggle('hide',cls!='on');if(cls=='on')$('connT').textContent=(CABLE?'USB cable':'Same WiFi')+' · ready to send to '+pcName;if(cls=='on'&&!busy)document.body.classList.add('st-ok');else if(cls!='on')document.body.classList.remove('st-ok');$('chip').className='chip '+cls;$('chipT').textContent=t}
function msg(t,cls){$('msg').textContent=t;$('msg').className='msg '+(cls||'')}
function dial(cls){if(cls=='bad')FX.cancel();else if(cls!='busy')FX.stop();$('dial').className='dial '+(cls||'');document.body.className=cls?'st-'+cls:'';
 $('ic').innerHTML=cls=='bad'?'<path d="M6 6l12 12M18 6L6 18"/>':cls=='done'?'<path d="M5 12.5l4.5 4.5L19 7.5"/>':'<path d="M12 19V5M5 12l7-7 7 7"/>'}
function ring(p){$('arc').style.strokeDashoffset=C*(1-Math.min(100,p)/100);$('pct').textContent=Math.round(p)+'%'}
function idle(){busy=false;$('cancel').classList.add('hide');$('btn').classList.toggle('off',!connected);$('btn').classList.remove('hide')}
async function hello(){
 try{const r=await fetch('/hello?c='+encodeURIComponent(code),{cache:'no-store'});
  if(r.ok){connected=true;fails=0;chip('Connected to '+pcName,'on');msg('');idle();$('code').classList.add('hide');start();return}
  connected=false;chip('Wrong code','err');msg('That pairing code does not match. Check the code shown on the PC.','bad');$('code').classList.remove('hide');
 }catch(e){connected=false;chip('Not reachable','err');msg(CABLE?'Cannot reach the PC over the cable. Check the cable and that USB tethering is on.':'Cannot reach the PC. Make sure both devices are on the same WiFi.','bad');setTimeout(hello,3000)}}
function start(){clearInterval(poll);poll=setInterval(async()=>{
 try{const r=await fetch('/status?c='+encodeURIComponent(code)+'&b='+batch,{cache:'no-store'});const j=await r.json();
  if(!r.ok){throw 0}
  if(fails>=3){chip('Connected to '+pcName,'on');connected=true;if(!busy)idle()}fails=0;
  if(typeof j.got=='number'&&j.got>=0&&busy&&window.realHook)window.realHook(j.got);
  if(j.cancel&&busy&&!cancelled){remoteCancel=true;doCancel(true)}
 }catch(e){if(++fails>=3){connected=false;chip('Connection lost','err');if(busy){lost=true;xhrs.forEach(q=>q.abort());msg('Connection lost. The transfer was interrupted.','bad')}else{$('btn').classList.add('off')}}}},1500)}
if(!code){$('code').classList.remove('hide');chip('Enter code','wait');msg('Enter the 6-digit pairing code shown on the PC.');$('code').oninput=e=>{code=e.target.value.trim();if(code.length==6)hello()}}else hello();
function up(f,i,n,off,tot,onp,part){return new Promise(r=>{const x=new XMLHttpRequest();xhrs.push(x);x.open('POST','/up');
 const hd=[['X-Code',code],['X-Name',encodeURIComponent(f.name)],['X-Batch',batch],['X-Index',i+1],['X-Count',n],['X-Offset',off],['X-BatchTotal',tot]];
 if(part)hd.push(['X-FileId','f'+(i+1)],['X-FileSize',f.size],['X-FileOffset',part.o]);
 hd.forEach(([k,v])=>x.setRequestHeader(k,v));
 x.upload.onprogress=p=>onp(p.loaded);
 x.onload=()=>r(x.status==200?'ok':x.status==409?'cancel':'fail');x.onerror=()=>r('fail');x.onabort=()=>r('cancel');x.send(part?f.slice(part.o,part.o+part.l):f)})}
// one big file (when only 1-2 files are sent) goes as 4 parts at the same time: much faster than one single connection
async function upFile(f,i,n,off,tot,row,onp){
 const P=(f.size>=8388608&&n<=2)?4:1,bar=l=>{row.querySelector('i').style.width=(100*l/Math.max(f.size,1))+'%';onp(l)};
 if(P==1)return up(f,i,n,off,tot,bar);
 const ch=Math.ceil(f.size/P),got=new Array(P).fill(0);
 const rs=await Promise.all(got.map((_,k)=>up(f,i,n,off,tot,l=>{got[k]=l;bar(got.reduce((a,b)=>a+b,0))},{o:k*ch,l:Math.min(ch,f.size-k*ch)})));
 return rs.includes('cancel')?'cancel':rs.every(x=>x=='ok')?'ok':'fail'}
async function doCancel(fromPc){
 cancelled=true;xhrs.forEach(q=>q.abort());   // stop the upload FIRST (this also frees the browser's connections), then tell the PC
 if(!fromPc){try{await fetch('/cancel',{method:'POST',headers:{'X-Code':code,'X-Batch':batch}})}catch(e){}}}
$('cancel').onclick=()=>$('sheet').classList.remove('hide');
$('keep').onclick=()=>$('sheet').classList.add('hide');
$('yes').onclick=()=>{$('sheet').classList.add('hide');if(busy)doCancel(false)};
$('pick').onchange=async e=>{const fs=[...e.target.files];e.target.value='';if(!fs.length||!connected||busy)return;
 busy=true;cancelled=false;remoteCancel=false;lost=false;batch=Date.now().toString(36)+Math.random().toString(36).slice(2,6);
 $('btn').classList.add('hide');$('cancel').classList.remove('hide');$('stats').classList.remove('hide');$('list').innerHTML='';dial('busy');ring(0);msg('Sending…');
 const total=fs.reduce((a,f)=>a+f.size,0)||1;let sent=0,okc=0,bad=0,consec=0,sp=0,lt=Date.now(),ld=0;const t0=Date.now();
 const rows=fs.map(f=>{const d=document.createElement('div');d.className='f';d.innerHTML='<span></span><small></small><div class="bar"><i></i></div>';d.firstChild.textContent=f.name;d.querySelector('small').textContent=ext(f.name)+' • '+fmt(f.size);$('list').appendChild(d);return d});
 let rl=0,rt=0,rsp=0,real=false;window.realHook=g=>{real=true;const n=Date.now();if(rt){const inst=(g-rl)/((n-rt)/1000);rsp=rsp?rsp*.6+inst*.4:inst}rt=n;rl=g;ring(100*g/total);$('sSp').textContent=rsp>1?fmt(rsp)+'/s':'—';$('sEta').textContent=rsp>1?fmtT((total-g)/rsp):'—'};
 const set=(done,i)=>{const p=100*done/total;if(!real)ring(p);if(done>0)FX.feed();const now=Date.now();if(now-lt>400){const inst=(done-ld)/((now-lt)/1000);sp=sp?sp*.7+inst*.3:inst;lt=now;ld=done}
  const f=fs[Math.min(i,fs.length-1)];$('fn').textContent=f.name;$('fm').innerHTML='<span class="badge">'+ext(f.name)+'</span>'+fmt(f.size);
  if(!real){$('sSp').textContent=fmt(sp||done/Math.max((now-t0)/1000,.3))+'/s';$('sEta').textContent=fmtT((total-done)/(sp||done/Math.max((now-t0)/1000,.3)))}$('sCnt').textContent=(i+1)+' / '+fs.length};
 set(0,0);
 for(let i=0;i<fs.length;i++){
  const res=await upFile(fs[i],i,fs.length,sent,total,rows[i],l=>set(sent+l,i));
  if(res=='cancel'&&!cancelled&&!lost){cancelled=true;remoteCancel=true}
  if(res=='cancel'||cancelled){rows[i].querySelector('span').textContent='✗ '+fs[i].name;break}
  if(res=='ok'){okc++;consec=0;rows[i].querySelector('span').textContent='✓ '+fs[i].name;rows[i].querySelector('i').style.width='100%'}
  else{bad++;consec++;rows[i].querySelector('span').textContent='✗ '+fs[i].name;if(consec>=2&&!connected)break}
  sent+=fs[i].size;set(sent,i)}
 xhrs=[];$('stats').classList.add('hide');
 if(!cancelled&&connected&&!lost){try{const rr=await fetch('/done',{method:'POST',headers:{'X-Code':code,'X-Batch':batch,'X-Failed':bad}});const jj=await rr.json();if(jj.cancel){cancelled=true;remoteCancel=true}}catch(e){}}
 if(cancelled){try{navigator.vibrate&&navigator.vibrate([70,50,70])}catch(e){}dial('bad');ring(0);$('fn').textContent='Cancelled';$('fm').textContent=okc?okc+' file(s) arrived before cancelling':'Nothing was transferred';msg(remoteCancel?'Cancelled by the PC':'Transfer cancelled','bad')}
 else if(!connected){dial('bad');$('fn').textContent='Interrupted';$('fm').textContent=okc+' of '+fs.length+' files arrived';msg('Connection lost. Reconnect and send again.','bad')}
 else{
  if(bad==0){dial('done');ring(100);$('fn').textContent='Transfer complete';$('fm').textContent=fs.length+(fs.length>1?' files':' file')+' • '+fmt(total);msg('Sent to '+pcName,'ok')}
  else{dial('bad');$('fn').textContent='Finished with errors';$('fm').textContent=okc+' of '+fs.length+' sent';msg(bad+' file(s) failed. Please try those again.','bad')}}
 $('btn').textContent='Send more files';idle()};
</script>
</body></html>
""";
}
