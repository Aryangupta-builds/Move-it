using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MoveIt;

// Progress snapshot. File/Index/Count are optional so older call sites keep working.
// Speed = bytes ON THE WIRE per second. WireBytes / OrigSpeed are filled only while compression is active: WireBytes = bytes that really crossed the wire, OrigSpeed = original-file bytes per second (0 = not measured separately, same as Speed).
public record Prog(long Done, long Total, double Speed, string File = "", int Index = 0, int Count = 0, long FileSize = 0, long WireBytes = 0, double OrigSpeed = 0, string Id = "");

public enum RxState { Listening, Connected, Receiving, Complete, Cancelled, Failed, Disconnected }
public record ReceivedFile(string Name, long Size);
// One event type shared by the laptop receiver and the phone/tablet web receiver, so the UI has a single code path.
public record RxEvent(RxState State, string Message = "", string Device = "", string DeviceType = "", int Count = 0, long Total = 0, IReadOnlyList<ReceivedFile>? Files = null, IReadOnlyList<string>? Problems = null, string Id = "");

public class RemoteCancelledException : Exception { public RemoteCancelledException() : base("Cancelled by the other device") { } }

public static class Net
{
    public static string? BindIp;   // null = Windows chooses; otherwise outgoing transfers use this adapter address
    public static TcpClient NewClient(string? bind = null)   // bind = a route test or a reconnect check that must use one specific adapter address; null = the global choice (BindIp)
    {
        bind ??= BindIp;
        var t = bind == null ? new TcpClient() : new TcpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(bind), 0));
        try { t.NoDelay = true; t.SendBufferSize = 1 << 21; t.ReceiveBufferSize = 1 << 21; } catch { }   // SPEED: a big TCP window keeps a fast Wi-Fi / cable link full
        return t;
    }
    public const int Port = 50505, DiscPort = 50506, Chunk = 1 << 20;

    // Spec 26: encrypted connection when the other laptop supports it. An older MoveIt cannot, so we fall back to plain TCP and the caller is told (secure = false).
    public static bool AllowPlainFallback = false;
    public static Func<string, Task<bool>>? PlainWarning;   // set by the UI: asks the user before an unencrypted connection is used
    static readonly HashSet<string> plainAccepted = new(StringComparer.OrdinalIgnoreCase);
    static bool PlainKnown(string host) { lock (plainAccepted) return plainAccepted.Contains(host); }

    // Spec 22: mid-file resume for big files. Only used when BOTH sides announce it ("rs" in the first reply); older MoveIt versions never see it.
    public const long ResumeMin = 64L << 20;
    public static string PartialRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Partial");   // outside Incoming on purpose: RecoverIncoming must not touch it
    public static string PartialPath(string peer, string rel, long size, long mtime)
        => Path.Combine(PartialRoot, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{peer}|{rel}|{size}|{mtime}")))[..40] + ".part");
    public static async Task HashPrefix(string path, long n, System.Security.Cryptography.IncrementalHash h, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
        var b = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            long left = n;
            while (left > 0)
            {
                int r = await fs.ReadAsync(b.AsMemory(0, (int)Math.Min(1 << 20, left)), ct);
                if (r == 0) throw new IOException("Partial file is shorter than expected");
                h.AppendData(b, 0, r); left -= r;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(b); }
    }
    public static void CleanPartials()   // partial files nobody resumed within 7 days
    {
        try { if (Directory.Exists(PartialRoot)) foreach (var pat in new[] { "*.part", "*.ppart", "*.pmap" }) foreach (var f in Directory.GetFiles(PartialRoot, pat)) if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) TryDelete(f); } catch { }   // .ppart / .pmap = chunked (parallel) transfers
    }
    public static async Task<(TcpClient c, Stream s, bool secure)> OpenAsync(string host, string code, CancellationToken ct, string? bind = null)
    {
        var c = NewClient(bind);
        // "cannot connect" is not "cannot encrypt": a failed connect is reported as it is and never leads to a downgrade.
        // Only the TCP connect is tried again (a short network hiccup); nothing has been sent yet, so a retry cannot repeat any data.
        var (tries, retryDelay) = Adaptive.ConnectPolicy;
        for (int attempt = 1; ; attempt++)
        {
            try { await c.ConnectAsync(host, Port, ct); KeepAlive(c.Client); break; }
            catch (SocketException) when (attempt < tries && !ct.IsCancellationRequested) { c.Dispose(); await Task.Delay(retryDelay, ct); c = NewClient(bind); }
            catch { c.Dispose(); throw; }
        }
        try
        {
            return (c, await SecureStream.Client(c.GetStream(), code, ct), true);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or SocketException)
        {
            c.Dispose();
            if (!AllowPlainFallback) throw new Exception("An encrypted connection could not be set up. Check that both laptops run the latest Move It, or wait a few minutes after many wrong codes.");
            // Never downgrade silently: ask once per laptop and session. Without a way to ask, nothing is sent unencrypted.
            if (!PlainKnown(host))
            {
                if (PlainWarning == null || !await PlainWarning(host)) throw new Exception("Cancelled: the other laptop cannot encrypt, so nothing was sent.");
                lock (plainAccepted) plainAccepted.Add(host);
            }
            var p = NewClient(bind); await p.ConnectAsync(host, Port, ct); KeepAlive(p.Client);
            return (p, p.GetStream(), false);
        }
        catch { c.Dispose(); throw; }
    }

    // First reply on a secure connection: if it cannot be decrypted the pairing code differs (the code is part of the key).
    public static async Task<JsonElement> RecvFirst(Stream s, bool secure, CancellationToken ct)
    {
        try { return await RecvMsg(s, ct); }
        catch (Exception ex) when (secure && ex is IOException) { throw new Exception("Wrong pairing code"); }
    }

    public static async Task SendMsg(Stream s, object o, CancellationToken ct)
    {
        var d = JsonSerializer.SerializeToUtf8Bytes(o);
        int len = 4 + d.Length;
        var m = System.Buffers.ArrayPool<byte>.Shared.Rent(len);
        try
        {
            BinaryPrimitives.WriteInt32BigEndian(m, d.Length); d.CopyTo(m, 4);   // one write = one encrypted record (was two): less overhead for many small files
            await s.WriteAsync(m.AsMemory(0, len), ct); await s.FlushAsync(ct);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(m); }
    }

    public static async Task<JsonElement> RecvMsg(Stream s, CancellationToken ct)
    {
        var h = new byte[4]; await s.ReadExactlyAsync(h, ct);
        int n = BinaryPrimitives.ReadInt32BigEndian(h);
        if (n < 0 || n > (1 << 20)) throw new IOException("Bad message");
        var d = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(n, 1));   // pooled: one control message per file must not mean one new array per file
        try
        {
            await s.ReadExactlyAsync(d.AsMemory(0, n), ct);
            using var doc = JsonDocument.Parse(d.AsMemory(0, n)); return doc.RootElement.Clone();   // Clone, then free the pooled parser memory (matters on weak PCs)
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(d); }
    }

    public static string? ShareIp;   // set by the Wireless / Cable choice: the address shown to the other device
    public static string LocalIp()
    {
        if (ShareIp != null) return ShareIp;
        string? route = null;
        try { using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0); s.Connect("8.8.8.8", 80); route = ((IPEndPoint)s.LocalEndPoint!).Address.ToString(); }
        catch { }   // no internet (for example a phone hotspot or a Wi-Fi without internet): the adapters are looked at below instead of giving 127.0.0.1
        return BestLanIp(route) ?? route ?? "127.0.0.1";
    }

    // the address a phone on the same network can reach: a private IPv4 on a real Wi-Fi / Ethernet adapter that is up (not a VPN, virtual machine, WSL or Bluetooth adapter)
    static string? BestLanIp(string? route)
    {
        try
        {
            string? best = null; int bestScore = int.MinValue;
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                var d = (ni.Description + " " + ni.Name).ToLowerInvariant();
                bool virt = d.Contains("virtual") || d.Contains("vmware") || d.Contains("vbox") || d.Contains("hyper-v") || d.Contains("vethernet") || d.Contains("wsl") || d.Contains("bluetooth") || d.Contains("tap-") || d.Contains("wireguard") || d.Contains("vpn") || d.Contains("pseudo");
                var props = ni.GetIPProperties();
                bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                bool real = ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 or System.Net.NetworkInformation.NetworkInterfaceType.Ethernet;
                foreach (var u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var b = u.Address.GetAddressBytes();
                    if (b[0] == 127 || (b[0] == 169 && b[1] == 254)) continue;
                    bool priv = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                    int score = (priv ? 10 : 0) + (virt ? -20 : 0) + (gw ? 5 : 0) + (real ? 3 : 0) + (u.Address.ToString() == route ? 2 : 0);
                    if (score > bestScore) { bestScore = score; best = u.Address.ToString(); }
                }
            }
            return best;
        }
        catch { return null; }
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    // Windows treats CON, NUL, COM1 ... as devices whatever follows the FIRST dot ("CON.tar.gz" too), also COM¹ ² ³ / LPT¹ ² ³ and CONIN$ / CONOUT$.
    public static bool IsReservedName(string t)
    {
        int dot = t.IndexOf('.'); var b = (dot < 0 ? t : t[..dot]).TrimEnd(' ');
        if (Reserved.Contains(b) || b.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || b.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)) return true;
        return b.Length == 4 && (b.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || b.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && b[3] is '\u00B9' or '\u00B2' or '\u00B3';
    }

    // Makes one path segment safe on Windows: bad chars, reserved names, trailing dots, absurd length.
    public static string CleanSegment(string p)
    {
        var bad = Path.GetInvalidFileNameChars();
        var t = new string(p.Select(ch => bad.Contains(ch) || ch < 32 ? '_' : ch).ToArray()).Trim().TrimEnd('.', ' ');
        if (t.Length == 0) t = "file";
        if (IsReservedName(t)) t = "_" + t;
        if (t.Length > 150)
        {
            var ext = Path.GetExtension(t); if (ext.Length > 20) ext = ext[..20];
            t = t[..(150 - ext.Length)] + ext;
        }
        return t;
    }

    // Duplicate file names become "name (1).ext", "name (2).ext" ... (also avoids clashing with a pending .part file)
    public static string UniquePath(string p)
    {
        var root = Path.Combine(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p)); var ext = Path.GetExtension(p);
        for (int i = 1; File.Exists(p) || File.Exists(p + ".part"); i++) p = $"{root} ({i}){ext}";
        return p;
    }

    // Detects a dead peer (WiFi off, cable out) in ~20 s instead of waiting forever on a silent socket.
    public static void KeepAlive(Socket sock)
    {
        try
        {
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 8);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch { }
    }

    public static long FreeSpace(string path)
    {
        try { var root = Path.GetPathRoot(Path.GetFullPath(path)); return string.IsNullOrEmpty(root) ? -1 : new DriveInfo(root).AvailableFreeSpace; }
        catch { return -1; }   // -1 = unknown
    }

    // PHASE 13: free space of ALL fixed drives together (a new laptop may place a migration on any of them)
    public static long FreeAllFixed()
    {
        long t = 0;
        try { foreach (var d in DriveInfo.GetDrives()) { try { if (d.DriveType == DriveType.Fixed && d.IsReady) t += d.AvailableFreeSpace; } catch { } } } catch { }
        return t;
    }

    public static void TryDelete(string? path) { try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { } }

    // Opens a .part file for writing. We always write blocks of 256 KB to 1 MB ourselves, so FileStream gets NO buffer of its own (one 64 KB array less per file: matters with thousands of small files).
    // Files from 4 MB up reserve their disk space first: a full disk is noticed when the file starts, not after gigabytes, and the file is less fragmented (helps hard disks).
    // The reserved size is only an allocation; the file length still grows with the data. Used with FileMode.Create only (a resumed partial file is opened as it is).
    public const long PreallocMin = 4L << 20;
    // A file up to 256 KB is one block: it is read and written directly on the thread that already works for it (no overlapped I/O, no extra tasks per file). Bigger files are overlapped.
    public const long SmallFile = 256L << 10;
    public static FileStream OpenPart(string path, FileMode mode, long size)
    {
        var o = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, Options = size > SmallFile ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan };
        if (mode == FileMode.Create && size >= PreallocMin) o.PreallocationSize = size;
        return new FileStream(path, o);
    }

    // A short, honest reason for the report ("not enough free space" instead of a bare "could not be written").
    public static string Why(Exception e)
    {
        int code = e.HResult & 0xFFFF;
        if (e is IOException && (code == 0x70 || code == 0x27)) return "not enough free space";   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        if (e is UnauthorizedAccessException) return "no permission to write there";
        if (e is PathTooLongException) return "path too long";
        return Plain.Why(e);
    }

    // Waits for a write that is still running (its result does not matter any more) so that the file is never closed under it.
    public static async Task Settle(Task? t) { if (t == null) return; try { await t; } catch { } }
}

public class Receiver
{
    public static readonly string InstanceId = Guid.NewGuid().ToString("N");   // random per run, only given to a peer that passed the pairing code
    public string? CheckDir { get; init; }   // the folder files finally land in (the receive screen saves into a staging folder first); the resume check also looks here, after the sender is approved
    readonly string code, dest, deviceName;
    readonly Action<RxEvent> raise; readonly Action<Prog> prog;
    readonly CancellationTokenSource cts = new();
    readonly object gate = new();
    TcpListener? l;
    // Phase 8: several senders at once. Every accepted transfer is one Act with its own id ("s1", "s2", ...); events and progress carry that id.
    sealed class Act { public string Id = ""; public TcpClient C = null!; public Stream S = null!; public CancellationTokenSource Cts = null!; public volatile bool UserCancelled; public long Remaining; }
    readonly Dictionary<string, Act> acts = new();   // guarded by gate
    int sidCounter;
    public const int MaxSessions = 6;
    readonly SemaphoreSlim approveGate = new(1);   // permission questions come one at a time, in the order the senders arrived
    readonly HashSet<string> claimed = new(StringComparer.OrdinalIgnoreCase);   // final names promised to a running transfer (two senders never get the same name)
    /// <summary>Number of transfers running now.</summary>
    public int ActiveCount { get { lock (gate) return acts.Count; } }
    /// <summary>Asks the person on this laptop (name of the sender, file count, total bytes) before a transfer starts. null = no question. Once allowed, the same sender address is not asked again until Stop().</summary>
    public Func<string, int, long, Task<bool>>? Approve;
    readonly HashSet<string> allowedPeers = new();
    // PHASE 13: a full migration announces itself (header field "mig"). The person on this laptop chooses where the data goes BEFORE anything is sent. null = this laptop does not ask (old behaviour).
    public Func<MigrationOffer, string, Task<PlacementPlan?>>? Placement;
    PlacementPlan? plan; readonly object planGate = new(); readonly SemaphoreSlim placeGate = new(1);   // plan: the chosen place; it stays for the whole receive screen, so the final check and a resumed send use the same place
    public PlacementPlan? Plan { get { lock (planGate) return plan; } }
    readonly SemaphoreSlim preAuth = new(6);   // at most 6 connections may be in the handshake / pairing-code stage at once; each one has 15 seconds. Others are closed at once.

    public Receiver(string code, string dest, Action<RxEvent> raise, Action<Prog> prog, string? name = null)
    { this.code = code; this.dest = dest; this.raise = raise; this.prog = prog; deviceName = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name; }

    bool turboOn;
    volatile bool listening;
    /// <summary>True only while the TCP port is really open and accepting connections (not merely "Start() was called").</summary>
    public bool IsListening => listening;
    public void Start() { if (!turboOn) { turboOn = true; Turbo.On(); } _ = Task.Run(Discovery); _ = Task.Run(Serve); }
    public void Stop() { if (turboOn) { turboOn = false; Turbo.Off(); } listening = false; cts.Cancel(); try { l?.Stop(); } catch { } }

    // Receiver-side cancel: tells the sender first (so it shows "Cancelled by receiver"), then aborts and cleans up.
    // id = one device's transfer; null = all of them (window closed, Back, "Cancel all")
    public void CancelTransfer(string? id = null)
    {
        List<Act> list;
        lock (gate) { list = acts.Values.Where(x => id == null || x.Id == id).ToList(); foreach (var x in list) x.UserCancelled = true; }
        foreach (var x in list)
        {
            var a = x;
            _ = Task.Run(async () =>
            {
                try { await Net.SendMsg(a.S ?? a.C.GetStream(), new { t = "cancel" }, CancellationToken.None); await Task.Delay(250); } catch { }
                try { a.Cts.Cancel(); } catch { }
            });
        }
    }

    async Task Discovery()
    {
        try
        {
            using var u = new UdpClient(new IPEndPoint(IPAddress.Any, Net.DiscPort));
            while (!cts.IsCancellationRequested)
            {
                var r = await u.ReceiveAsync(cts.Token);
                if (Encoding.ASCII.GetString(r.Buffer) == "MOVEIT?")
                { var b = Encoding.UTF8.GetBytes(deviceName); await u.SendAsync(b, b.Length, r.RemoteEndPoint); }
            }
        }
        catch (Exception e) when (!cts.IsCancellationRequested) { raise(new(RxState.Listening, "Nearby search is not available: " + e.Message)); }   // the port itself still works; only the automatic search is off
        catch { }
    }

    async Task Serve()
    {
        TcpListener? mine = null;
        try
        {
            var lis = new TcpListener(IPAddress.Any, Net.Port);
            try { lis.Server.ReceiveBufferSize = 1 << 21; } catch { }
            lis.Start();
            mine = lis; l = lis;
            if (cts.IsCancellationRequested) return;   // Stop() came while the port was opening: the finally block below closes it (it used to stay open)
            listening = true;
            while (!cts.IsCancellationRequested) { var c = await lis.AcceptTcpClientAsync(cts.Token); try { c.NoDelay = true; c.SendBufferSize = 1 << 21; c.ReceiveBufferSize = 1 << 21; } catch { } _ = Task.Run(() => Handle(c)); }
        }
        catch (SocketException e) when (!cts.IsCancellationRequested && e.SocketErrorCode == SocketError.AddressAlreadyInUse)
        { raise(new(RxState.Failed, "Cannot listen: port " + Net.Port + " is already used. Another Move It window or program has it. Close it and try again.")); }
        catch (Exception e) when (!cts.IsCancellationRequested) { raise(new(RxState.Failed, "Cannot listen: " + e.Message)); }
        catch { }
        finally { listening = false; try { mine?.Stop(); } catch { } }   // always release the port, whatever ended the loop
    }

    // true only for a path strictly inside root ("C:\x" does not contain "C:\xy"), same rule as FolderSync
    static bool Inside(string root, string p) => Path.GetFullPath(p).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // true when a folder between root and p (or p itself) is a symbolic link or a junction: a file would then land outside the save folder.
    // Only real links count (LinkTarget), not cloud placeholders (OneDrive) which are other kinds of reparse points. Unreadable = refuse.
    static bool CrossesLink(string root, string p)
    {
        try
        {
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            for (var d = Path.GetDirectoryName(Path.GetFullPath(p)); d != null && d.Length > r.Length; d = Path.GetDirectoryName(d))
                if (Directory.Exists(d) && new DirectoryInfo(d).LinkTarget != null) return true;
            return new FileInfo(p).LinkTarget != null;
        }
        catch { return true; }
    }

    string Safe(string rel, bool exact = false, string? root = null, List<string>? claims = null)
    {
        bool placed = false; var pl = Plan;
        if (pl != null && pl.TryMap(rel, out var proot, out var psub)) { root = proot; rel = psub; placed = true; }   // PHASE 13: the data of a migration goes where the person chose, still only inside that folder
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..").Select(Net.CleanSegment).ToArray();
        if (parts.Length == 0) parts = new[] { "file" };
        var b = Path.GetFullPath(root ?? dest);
        var p = Path.GetFullPath(Path.Combine(new[] { b }.Concat(parts).ToArray()));
        if (!Inside(b, p) || CrossesLink(b, p) || (placed && OsGuard.WhyProtected(p) != null)) throw new InvalidOperationException("Bad path");   // a chosen place can never be Windows itself; a link inside the save folder is never followed
        if (exact) return p;
        lock (claimed)   // two senders with the same file name: each gets its own name ("a.txt", "a (1).txt"), nothing is overwritten
        {
            var u = Net.UniquePath(p);
            var root2 = Path.Combine(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p)); var ext = Path.GetExtension(p);
            for (int i = 1; claimed.Contains(u); i++) { u = $"{root2} (c{i}){ext}"; if (File.Exists(u) || File.Exists(u + ".part")) u = Net.UniquePath(u); }
            claimed.Add(u); claims?.Add(u);
            return u;
        }
    }

    string SafeDir(string rel, string? root = null)
    {
        bool placed = false; var pl = Plan;
        if (pl != null && pl.TryMap(rel, out var proot, out var psub)) { root = proot; rel = psub; placed = true; }
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..").Select(Net.CleanSegment).ToArray();
        if (parts.Length == 0) throw new InvalidOperationException("Bad path");
        var b = Path.GetFullPath(root ?? dest);
        var p = Path.GetFullPath(Path.Combine(new[] { b }.Concat(parts).ToArray()));
        if (!Inside(b, p) || CrossesLink(b, p) || (placed && OsGuard.WhyProtected(p) != null)) throw new InvalidOperationException("Bad path");
        return p;
    }

    // Probe connection: gives the sender this laptop's battery / free space / OS, and answers ping + speed-test messages.
    // It never starts a transfer and never writes to the save folder.
    async Task Probe(Stream s, JsonElement h)
    {
        var ct = cts.Token; bool busy; lock (gate) busy = acts.Count >= MaxSessions;
        var b = Battery.Read();
        var pinfo = new Dictionary<string, object> { ["ok"] = true, ["v"] = 2, ["name"] = deviceName, ["os"] = Environment.OSVersion.VersionString, ["bat"] = b.Percent, ["charging"] = b.Charging, ["hasBattery"] = b.HasBattery, ["free"] = Net.FreeSpace(dest), ["busy"] = busy, ["pl"] = 1, ["freeAll"] = Net.FreeAllFixed() };   // "pl" 1 + "freeAll": this laptop asks where a migration goes (Phase 13), so the sender must not compare the size with the system drive alone
        try   // capabilities for MoveItBrain (extra fields: an older Move It on the other side simply ignores them)
        {
            var caps = await DeviceCapabilities.CachedAsync();
            pinfo["bt"] = (int)caps.Bluetooth; pinfo["build"] = caps.OsBuild; pinfo["arch"] = caps.Arch; pinfo["mon"] = caps.Monitors; pinfo["dpi"] = caps.Dpi; pinfo["drives"] = string.Join(",", caps.FreeByDrive.Select(k => k.Key + ":" + k.Value));
        }
        catch { }
        if (h.TryGetProperty("net", out var netv) && netv.ValueKind == JsonValueKind.Number && netv.GetInt32() == 1) pinfo["inst"] = InstanceId;   // answered only when the asker announced "net" 1: a random id of this running Move It, so a route switch can check it reaches the same laptop
        await Net.SendMsg(s, pinfo, ct);
        var buf = new byte[Net.Chunk];
        while (!ct.IsCancellationRequested)
        {
            var m = await Net.RecvMsg(s, ct); var t = m.GetProperty("t").GetString();
            if (t == "bye") return;
            if (t == "ping") { await Net.SendMsg(s, new { t = "pong" }, ct); continue; }
            if (busy) { await Net.SendMsg(s, new { ok = false, reason = "busy" }, ct); continue; }
            long n = Math.Clamp(m.GetProperty("bytes").GetInt64(), 0, 64L << 20);   // test payload is capped at 64 MB
            if (t == "up")
            {
                for (long left = n; left > 0;) { int r = (int)Math.Min(buf.Length, left); await s.ReadExactlyAsync(buf.AsMemory(0, r), ct); left -= r; }
                await Net.SendMsg(s, new { ok = true }, ct);
            }
            else if (t == "down")
            {
                for (long left = n; left > 0;) { int r = (int)Math.Min(buf.Length, left); await s.WriteAsync(buf.AsMemory(0, r), ct); left -= r; }
                await s.FlushAsync(ct);
            }
        }
    }

    // Resume support (spec 22): the sender lists files it wants to skip; for each one that already exists here with the same size we return its SHA-256.
    // Read-only: nothing is written or deleted. The sender compares the hash with its own copy before skipping anything.
    async Task Have(Stream s)
    {
        var ct = cts.Token;
        await Net.SendMsg(s, new { ok = true, v = 2 }, ct);
        while (!ct.IsCancellationRequested)
        {
            var m = await Net.RecvMsg(s, ct);
            if (m.GetProperty("t").GetString() != "have") return;
            var have = new List<object>();
            foreach (var e in m.GetProperty("files").EnumerateArray())
            {
                string rel = e.GetProperty("path").GetString() ?? ""; long size = e.GetProperty("size").GetInt64();
                try
                {
                    var p = Safe(rel, true); var fi = new FileInfo(p);
                    if ((!fi.Exists || fi.Length != size) && CheckDir != null)
                    {
                        var b2 = Path.GetFullPath(CheckDir); var p2 = Path.GetFullPath(Path.Combine(b2, Path.GetRelativePath(Path.GetFullPath(dest), p)));
                        if (Inside(b2, p2)) { p = p2; fi = new FileInfo(p); }   // same relative path under the final folder
                    }
                    if (!fi.Exists || fi.Length != size) continue;
                    await using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
                    have.Add(new { path = rel, sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)) });
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            await Net.SendMsg(s, new { ok = true, have }, ct);
        }
    }

    // The .part file is still open when a transfer aborts: close it first, otherwise Windows refuses to delete it.
    // The block is written and hashed AT THE SAME TIME on two threads (both only read it) while the next block is still arriving from the network.
    // The caller waits for this task before the next block is written, so the hash always sees the blocks in file order and never from two threads at once.
    // parallel = false (low-end PC, few cores, busy CPU: decided by the adaptive engine): the checksum is calculated right here while the disk write is already running, without a thread-pool hop.
    static async Task WriteBlock(FileStream fs, byte[] b, int n, IncrementalHash h, bool parallel, CancellationToken ct)
    {
        var w = fs.WriteAsync(b.AsMemory(0, n), ct).AsTask();
        if (parallel)
        {
            var hh = Task.Run(() => h.AppendData(b, 0, n));
            await Task.WhenAll(w, hh);
        }
        else
        {
            try { h.AppendData(b, 0, n); }
            catch { try { await w; } catch { } throw; }   // the buffer must not be reused while the write is still running
            await w;
        }
    }
    static void CloseAndDelete(FileStream? f, string? part) { try { f?.Dispose(); } catch { } Net.TryDelete(part); }

    async Task Handle(TcpClient c)
    {
        bool mine = false, resumable = false; string? part = null; FileStream? f = null; var files = new List<ReceivedFile>();
        string peer = "Laptop"; int skipped = 0, failed = 0, dirsMade = 0; var problems = new List<string>();
        bool preHeld = false; Task? wt = null; string? madeDir = null; AdaptiveSession? ati = null;   // ati: this transfer's adaptive session (created after the code and the approval, disposed in finally)   // wt: the block that is being written to disk (outside the file loop so the error paths can wait for it); madeDir: the folder created last
        string sid = ""; Act? me = null; var myClaims = new List<string>(); string sdest = dest;   // sdest: with a staging folder every transfer gets its own sub folder, so two senders never meet
        void P(Prog p) { var a = me; if (a != null) a.Remaining = Math.Max(0, p.Total - p.Done); prog(p with { Id = sid }); }
        void R(RxEvent e) => raise(e with { Id = sid });
        bool UC() => me?.UserCancelled ?? false;
        using (c)
        {
            try
            {
                var from = c.Client.RemoteEndPoint;
                if (PairGuard.Blocked(from)) return;   // too many wrong codes from this address
                if (!await preAuth.WaitAsync(0)) return;   // too many half-open connections: nothing is allocated for this one
                preHeld = true;
                using var hs = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); hs.CancelAfter(TimeSpan.FromSeconds(15));   // a silent or very slow connection cannot hold its place
                var (s, secure) = await SecureStream.Accept(c.GetStream(), code, hs.Token);
                if (!secure && !Net.AllowPlainFallback) { raise(new(RxState.Listening, "Rejected an unencrypted connection (turned off in Settings)")); return; }
                JsonElement h;
                try { h = await Net.RecvMsg(s, hs.Token); }
                catch (IOException) when (secure) { PairGuard.Failed(from); raise(new(RxState.Listening, "Rejected a connection: wrong pairing code")); return; }
                var given = Encoding.UTF8.GetBytes(h.GetProperty("code").GetString() ?? "");
                if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(code)))
                { PairGuard.Failed(from); await Net.SendMsg(s, new { ok = false, reason = "code" }, cts.Token); raise(new(RxState.Listening, "Rejected a connection: wrong pairing code")); return; }
                if (preHeld) { preHeld = false; preAuth.Release(); }   // the code is right: the handshake stage is over
                string? mode = h.TryGetProperty("mode", out var md) && md.ValueKind == JsonValueKind.String ? md.GetString() : null;
                if (mode == "pstream") { await PcRx.Stream(h, s, c.Client.RemoteEndPoint, null, cts.Token); return; }   // a data connection of a chunked file (no adaptive session here: it belongs to the control connection)
                if (mode == "probe") { await Probe(s, h); return; }
                if (mode == "sync") { await SyncHost.Serve(s, deviceName, (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "Laptop", cts.Token); return; }
                if (Approve != null)
                {
                    string ip0 = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
                    bool known, busyNow; lock (gate) { known = allowedPeers.Contains(ip0); busyNow = acts.Count >= MaxSessions; }
                    if (busyNow) { await Net.SendMsg(s, new { ok = false, reason = "busy" }, cts.Token); return; }
                    if (!known)
                    {
                        string who0 = h.TryGetProperty("name", out var nm0) && !string.IsNullOrWhiteSpace(nm0.GetString()) ? nm0.GetString()! : (ip0.Length > 0 ? ip0 : "Another laptop");
                        int cnt0 = h.TryGetProperty("count", out var cn0) && cn0.ValueKind == JsonValueKind.Number ? cn0.GetInt32() : 0;
                        long tot0 = h.TryGetProperty("total", out var to0) && to0.ValueKind == JsonValueKind.Number ? to0.GetInt64() : 0;
                        bool allowed = false;
                        await approveGate.WaitAsync(cts.Token);   // one question at a time; the others wait here in the order they came
                        try
                        {
                            lock (gate) known = allowedPeers.Contains(ip0);   // the same device may have been allowed while this one waited
                            if (known) allowed = true;
                            else
                            {
                                try { allowed = await Approve(who0, cnt0, tot0).WaitAsync(TimeSpan.FromSeconds(60), cts.Token); }
                                catch (OperationCanceledException) { throw; }
                                catch { allowed = false; }
                                if (allowed) lock (gate) allowedPeers.Add(ip0);   // one Allow covers everything this device sends until the receive screen is closed
                            }
                        }
                        finally { approveGate.Release(); }
                        if (!allowed)
                        { await Net.SendMsg(s, new { ok = false, reason = "denied" }, cts.Token); R(new(RxState.Listening, "Not allowed: " + who0 + " wanted to send files")); return; }
                    }
                }
                if (mode == "have") { await Have(s); return; }
                // PHASE 13: a full migration: where does the data go? Asked here, before a single byte is sent (the sender waits for the answer).
                PlacementPlan? myPlan = null;
                if (Placement != null && h.TryGetProperty("mig", out var migEl) && migEl.ValueKind == JsonValueKind.Object && PlacementWire.Parse(migEl) is { } offer)
                {
                    string ipm = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
                    PlacementPlan? curPlan; lock (planGate) curPlan = plan;
                    if (curPlan != null && curPlan.SenderIp == ipm && curPlan.Matches(offer)) myPlan = curPlan;   // the same laptop again (resume): the same place, no second question
                    else
                    {
                        await placeGate.WaitAsync(cts.Token);
                        try { myPlan = await Placement(offer, ipm).WaitAsync(TimeSpan.FromMinutes(30), cts.Token); }
                        catch (OperationCanceledException) { throw; }
                        catch { myPlan = null; }
                        finally { placeGate.Release(); }
                        if (myPlan == null)
                        { await Net.SendMsg(s, new { ok = false, reason = "denied" }, cts.Token); R(new(RxState.Listening, "Not started: no place was chosen for the data of " + offer.FromName)); return; }
                        myPlan.SenderIp = ipm; lock (planGate) plan = myPlan;
                    }
                }
   // answers with SHA-256 of files in the receive folder, so (like a transfer) only a sender this laptop has allowed may ask
                long announced = h.TryGetProperty("total", out var annv) && annv.ValueKind == JsonValueKind.Number ? Math.Max(0, annv.GetInt64()) : 0;
                bool noSpace = false;
                long staged = Math.Max(0, announced - (myPlan?.PlacedBytes ?? 0));   // data that goes to a chosen place is not written to the staging drive
                if (myPlan != null && !myPlan.SpaceOk(out _)) noSpace = true;   // the chosen drives, checked again now
                lock (gate)
                {
                    if (acts.Count < MaxSessions)
                    {
                        long freeNow = Net.FreeSpace(dest), others = acts.Values.Sum(x => x.Remaining);   // what the running transfers still have to write
                        if (freeNow >= 0 && others + staged > freeNow) noSpace = true;
                        else
                        {
                            sid = "s" + (++sidCounter);
                            me = new Act { Id = sid, C = c, S = s, Remaining = staged, Cts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token) };
                            acts[sid] = me; mine = true;
                        }
                    }
                }
                if (noSpace) { await Net.SendMsg(s, new { ok = false, reason = "space" }, cts.Token); R(new(RxState.Listening, "Not enough free space for the files of " + (h.TryGetProperty("name", out var nsn) ? nsn.GetString() : "another device"))); return; }
                if (!mine) { await Net.SendMsg(s, new { ok = false, reason = "busy" }, cts.Token); return; }
                if (CheckDir != null) sdest = Path.Combine(dest, sid);
                bool v2 = h.TryGetProperty("v", out var vv) && vv.ValueKind == JsonValueKind.Number && vv.GetInt32() >= 2;   // v2 peers: per-file SHA-256, empty folders, failure reports
                // "ch" = the largest chunk a new sender will use. Only then are the receive buffers sized to it; without "ch" (older sender) the buffers stay at 1 MB so nothing breaks.
                int peerCh = h.TryGetProperty("ch", out var chv) && chv.ValueKind == JsonValueKind.Number ? chv.GetInt32() : 0;
                ati = Adaptive.Begin("receive", c.Client, dest, peerCh >= Adaptive.MinChunk ? peerCh : 0);
                int rxChunk = peerCh >= Adaptive.MinChunk ? ati.Capacity : Net.Chunk;   // Capacity is never above what the sender announced
                bool peerPc = h.TryGetProperty("pc", out var pcv) && pcv.ValueKind == JsonValueKind.Number && pcv.GetInt32() == 1;   // the sender speaks the chunked protocol extension "pc" 1
                bool peerCz = v2 && h.TryGetProperty("cz", out var czv) && czv.ValueKind == JsonValueKind.Number && czv.GetInt32() == 1;   // the sender can send compressed files ("cz" 1)
                int czAdv = peerCz ? CzPolicy.ReceiverAdvice() : 3;   // this PC's wish for the highest compression level right now (0 = none); only ever sent to a sender that announced "cz"
                bool peerPcz = peerPc && peerCz && h.TryGetProperty("pcz", out var pzv) && pzv.ValueKind == JsonValueKind.Number && pzv.GetInt32() == 1;   // the sender can also compress the chunks of a chunked file ("pcz" 1)
                var hello = new Dictionary<string, object> { ["ok"] = true, ["v"] = 2, ["rs"] = 1, ["bat"] = Battery.Read().Percent, ["free"] = Net.FreeSpace(dest) };
                if (peerCh >= Adaptive.MinChunk) hello["ch"] = rxChunk;   // the sender never sends a chunk above this
                if (peerCz) { hello["cz"] = 1; hello["czl"] = czAdv; }   // answered only when the sender asked: an older sender never sees the keys
                if (peerPcz) hello["pcz"] = 1;   // same rule
                bool rxAbt = v2 && h.TryGetProperty("abt", out var abv) && abv.ValueKind == JsonValueKind.Number && abv.GetInt32() == 1;   // the sender can say "this file changed while I sent it" ("abt" 1)
                if (rxAbt) hello["abt"] = 1;   // same rule
                if (peerPc) hello["pc"] = 1;   // answered only when the sender asked: an older sender never sees the key
                await Net.SendMsg(s, hello, cts.Token);
                var ct = me!.Cts.Token;

                if (h.TryGetProperty("name", out var nm) && !string.IsNullOrWhiteSpace(nm.GetString())) peer = nm.GetString()!;
                else peer = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "Laptop";
                long total = h.GetProperty("total").GetInt64(), done = 0, last = 0, credited = 0; int count = h.GetProperty("count").GetInt32(), idx = 0;
                R(new(RxState.Connected, $"Connected to {peer}", peer, "Laptop", count, total));
                long czSaved = 0; byte[]? czIn = null;   // czSaved: original bytes minus wire bytes of compressed files; czIn: the compressed frame buffer, allocated only when a compressed file arrives
                var sw = Stopwatch.StartNew(); var buf = new byte[rxChunk]; var buf2 = new byte[rxChunk]; var fh = new byte[4];   // allocated only now: after the code was checked and the person said yes
                while (true)
                {
                    var m = await Net.RecvMsg(s, ct);
                    var t = m.GetProperty("t").GetString();
                    if (t == "end") break;
                    if (t == "cancel") throw new RemoteCancelledException();
                    if (t == "dir")   // empty folder (only sent when the user chose to include empty folders)
                    {
                        try { Directory.CreateDirectory(SafeDir(m.GetProperty("path").GetString() ?? "", sdest)); dirsMade++; } catch { }
                        continue;
                    }
                    if (t == "pfile" && peerPc)   // one big file as parallel chunks (only after the sender announced "pc")
                    {
                        string prel = m.GetProperty("path").GetString() ?? "file", pfin; long psize = m.GetProperty("size").GetInt64(); idx++;
                        f = null; part = null; resumable = false;
                        var pshown = Path.GetFileName(prel); ati.FileBegin(prel, psize, "parallel-chunks (receiving, " + ati.Tuning.Streams + " streams allowed)");   // TEMP diagnostics
                        try
                        {
                            pfin = Safe(prel, false, sdest, myClaims);
                            var pdn = Path.GetDirectoryName(pfin)!;
                            if (!string.Equals(pdn, madeDir, StringComparison.OrdinalIgnoreCase)) { Directory.CreateDirectory(pdn); madeDir = pdn; }
                        }
                        catch (Exception exp) when (exp is not OperationCanceledException)
                        {
                            string pwhy = Net.Why(exp);
                            await Net.SendMsg(s, new { pc = 1, ok = false, why = pwhy }, ct);   // the sender waits for an answer
                            skipped++; problems.Add(pshown + ": could not be written (" + pwhy + ")"); continue;
                        }
                        long doneBefore = done, creditedBefore = credited, pwire = 0, pOrigLast = 0;
                        var pres = await PcRx.ReceiveFile(m, s, peer, prel, pfin, psize, c.Client.RemoteEndPoint, rxChunk, ati.Tuning.Streams, peerPcz && czAdv != 0, (pRes, pOrig, pWr) =>
                        {
                            pwire = pWr; pOrigLast = pOrig;   // pOrig = original bytes received, pWr = bytes that crossed the wire (smaller when the chunks were compressed)
                            done = doneBefore + pRes + pOrig; credited = creditedBefore + pRes + (pOrig - pWr);   // done - credited = bytes on the wire
                            ati.Observe(done - credited);
                            long pSaved = czSaved + (pOrig - pWr);
                            P(new(done, total, (done - credited) / Math.Max(sw.Elapsed.TotalSeconds, .1), pshown, idx, count, psize, pSaved != 0 ? done - credited : 0, pSaved != 0 ? (done - credited + pSaved) / Math.Max(sw.Elapsed.TotalSeconds, .1) : 0));
                        }, () => !UC(), ct);
                        if (pres.Outcome == PcRxOutcome.Fallback) { done = doneBefore; credited = creditedBefore; idx--; continue; }   // the sender now sends this file the normal way
                        if (pres.Outcome == PcRxOutcome.Saved) { files.Add(new(Path.GetFileName(pfin), psize)); ati.FileDone(); }
                        else if (pres.Outcome == PcRxOutcome.Rejected) { skipped++; problems.Add(pshown + ": could not be written" + (pres.Reason != null ? " (" + pres.Reason + ")" : "")); }
                        else if (pres.Outcome == PcRxOutcome.Failed) { failed++; problems.Add(pshown + ": " + (pres.Reason ?? "failed")); }
                        else problems.Add(pshown + ": changed while sending (not copied)");   // SenderChanged: the sender counts it itself
                        done = doneBefore + psize; credited = creditedBefore + psize - Math.Min(pwire, psize);
                        if (pres.Z) czSaved += pOrigLast - pwire;   // the saving of a compressed chunked file (original bytes minus wire bytes)
                        continue;
                    }
                    if (t == "zfile" && !peerCz) throw new IOException("Bad data from the other laptop");   // compressed files only exist when both sides announced "cz"
                    bool czFile = t == "zfile";
                    string rel = m.GetProperty("path").GetString() ?? "file", fin = "";
                    long left = m.GetProperty("size").GetInt64(), size = left; idx++;
                    f = null; bool skip = false, abandoned = false; string? why = null;
                    ati.FileBegin(rel, size, (czFile ? "compressed" : "plain") + ", single-stream (receiving), chunk " + (rxChunk >> 10) + "K");   // TEMP diagnostics
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long offset = 0; resumable = false;
                    bool wantRs = size >= Net.ResumeMin && m.TryGetProperty("rs", out var rsv) && rsv.ValueKind == JsonValueKind.Number && rsv.GetInt32() == 1;
                    try
                    {
                        fin = Safe(rel, false, sdest, myClaims);
                        var dn = Path.GetDirectoryName(fin)!;
                        if (!string.Equals(dn, madeDir, StringComparison.OrdinalIgnoreCase)) { Directory.CreateDirectory(dn); madeDir = dn; }   // thousands of files in one folder: one check, not one per file
                        if (wantRs)
                        {
                            long mt = m.TryGetProperty("mt", out var mtv) && mtv.ValueKind == JsonValueKind.Number ? mtv.GetInt64() : 0;
                            part = Net.PartialPath(peer, rel, size, mt); Directory.CreateDirectory(Net.PartialRoot);
                            resumable = true;
                            if (File.Exists(part))
                            {
                                long have = new FileInfo(part).Length;
                                if (have > 0 && have < size) { await Net.HashPrefix(part, have, hash, ct); offset = have; }
                                else Net.TryDelete(part);
                            }
                            f = Net.OpenPart(part, offset > 0 ? FileMode.Open : FileMode.Create, size);
                            if (offset > 0) f.Seek(0, SeekOrigin.End);
                        }
                        else
                        {
                            part = fin + ".part";
                            f = Net.OpenPart(part, FileMode.Create, size);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex0) { why = Net.Why(ex0); try { f?.Dispose(); } catch { } f = null; skip = true; part = null; offset = 0; resumable = false; hash.GetHashAndReset(); }
                    if (wantRs) await Net.SendMsg(s, new { off = offset }, ct);   // the sender waits for this answer
                    left -= offset; done += offset; credited += offset;
                    var shown = Path.GetFileName(rel);
                    // SPEED: two receive buffers. The disk writes (and hashes) chunk N while chunk N+1 is still arriving from the network.
                    wt = null; var cur = buf; var oth = buf2;
                    while (left > 0)
                    {
                        // file data arrives as chunks: [4-byte length][bytes]. Length -1 means "sender cancelled".
                        long tk0 = Stopwatch.GetTimestamp();   // time spent waiting for the sender / the network (reported to the adaptive engine)
                        await s.ReadExactlyAsync(fh, ct);
                        ati.NetWait(Stopwatch.GetTimestamp() - tk0);
                        int r = BinaryPrimitives.ReadInt32BigEndian(fh);
                        if (r == -1) throw new RemoteCancelledException();
                        if (r == -2) { abandoned = true; done += left; credited += left; left = 0; break; }   // sender could not finish this file (changed or unreadable): drop it, keep going
                        int czw = 0;   // wire bytes of this frame when the file is compressed
                        if (czFile)
                        {
                            if (r < CzFrame.Overhead || r > buf.Length) throw new IOException("Bad data from the other laptop");
                            czIn ??= new byte[buf.Length];
                            tk0 = Stopwatch.GetTimestamp();
                            await s.ReadExactlyAsync(czIn.AsMemory(0, r), ct);
                            ati.NetWait(Stopwatch.GetTimestamp() - tk0);
                            czw = 4 + r;
                            r = CzFrame.Decode(czIn.AsSpan(0, r), cur, left);   // throws CzDataException for every damaged frame; cur is free (the pending write uses the other buffer)
                        }
                        else
                        {
                            if (r <= 0 || r > buf.Length || r > left) throw new IOException("Bad data from the other laptop");
                            tk0 = Stopwatch.GetTimestamp();
                            await s.ReadExactlyAsync(cur.AsMemory(0, r), ct);
                            ati.NetWait(Stopwatch.GetTimestamp() - tk0);
                        }
                        if (wt != null)   // the previous chunk must be on disk before the next write starts (keeps the file in order)
                        {
                            long tkw = Stopwatch.GetTimestamp();   // time spent waiting for the disk
                            try { await wt; }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex1) { why = Net.Why(ex1); skip = true; try { if (f != null) await f.DisposeAsync(); } catch { } f = null; Net.TryDelete(part); part = null; } // disk full etc: keep protocol in sync, skip file
                            ati.DiskWait(Stopwatch.GetTimestamp() - tkw);
                            wt = null;
                        }
                        if (!skip && f != null)
                        {
                            if (!f.IsAsync)   // small file: one direct write and the checksum, no tasks
                            {
                                try { long tkp = Stopwatch.GetTimestamp(); f.Write(cur, 0, r); ati.DiskWait(Stopwatch.GetTimestamp() - tkp); hash.AppendData(cur, 0, r); }
                                catch (Exception exS) { why = Net.Why(exS); skip = true; try { f.Dispose(); } catch { } f = null; Net.TryDelete(part); part = null; }
                            }
                            else
                            {
                                wt = WriteBlock(f, cur, r, hash, ati.Tuning.ParallelHash, ct);
                                (cur, oth) = (oth, cur);
                            }
                        }
                        left -= r; done += r;
                        if (czFile) { credited += r - czw; czSaved += r - czw; }   // done - credited stays "bytes on the wire"
                        if (sw.ElapsedMilliseconds - last > ati.Tuning.UiMs)
                        { last = sw.ElapsedMilliseconds; ati.Observe(done - credited); P(new(done, total, (done - credited) / Math.Max(sw.Elapsed.TotalSeconds, .1), shown, idx, count, size, czSaved != 0 ? done - credited : 0, czSaved != 0 ? (done - credited + czSaved) / Math.Max(sw.Elapsed.TotalSeconds, .1) : 0)); }   // done - credited = bytes that really crossed the wire
                    }
                    if (wt != null)   // last chunk: wait until it is on disk
                    {
                        long tkw2 = Stopwatch.GetTimestamp();
                        try { await wt; }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex2) { why = Net.Why(ex2); skip = true; try { if (f != null) await f.DisposeAsync(); } catch { } f = null; Net.TryDelete(part); part = null; }
                        ati.DiskWait(Stopwatch.GetTimestamp() - tkw2);
                        wt = null;
                    }
                    string? sum = null; bool srcGone = false;
                    if (v2 && !abandoned) { var sm = await Net.RecvMsg(s, ct); if (sm.TryGetProperty("sha256", out var shv)) sum = shv.GetString(); srcGone = rxAbt && sm.TryGetProperty("src", out var srv) && srv.GetString() == "changed"; }
                    if (abandoned) { CloseAndDelete(f, part); f = null; part = null; failed++; problems.Add(shown + ": sender could not finish it"); }
                    else if (f != null && srcGone) { await f.DisposeAsync(); Net.TryDelete(part); part = null; problems.Add(shown + ": changed on the other laptop while it was being sent, not saved"); }   // not a damaged transfer: not counted as failed
                    else if (f != null)
                    {
                        await f.DisposeAsync();
                        if (v2 && sum != null && !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sum, StringComparison.OrdinalIgnoreCase))
                        { Net.TryDelete(part); part = null; failed++; problems.Add(shown + ": checksum mismatch"); }   // checksum mismatch: never keep a damaged file
                        else
                        {
                            try { File.Move(part!, fin); }
                            catch (IOException) when (File.Exists(fin)) { fin = Net.UniquePath(fin); File.Move(part!, fin); }   // a file with that name appeared meanwhile: never overwrite it, use the next free name
                            files.Add(new(Path.GetFileName(fin), size)); part = null; ati.FileDone();
                        }
                    }
                    else { skipped++; problems.Add(shown + ": could not be written" + (why != null ? " (" + why + ")" : "")); }
                }
                await Net.SendMsg(s, new { ok = true, saved = files.Count, skipped, failed, dirs = dirsMade }, ct);
                P(new(total, total, 0, "", count, count));
                int bad = skipped + failed;
                R(new(RxState.Complete, (bad == 0 ? $"{files.Count} file(s) saved" : $"{files.Count} saved, {bad} could not be saved") + (secure ? " (encrypted)" : " (NOT encrypted)"), peer, "Laptop", files.Count, total, files, problems));
            }
            catch (RemoteCancelledException) { await Net.Settle(wt); CloseAndDelete(f, part); R(new(RxState.Cancelled, "Cancelled by the sender", peer)); }   // a deliberate cancel throws the partial file away
            catch (CzDataException ez) { await Net.Settle(wt); CloseAndDelete(f, part); if (mine) R(new(RxState.Failed, "The compressed data from the other laptop was damaged. Nothing was kept (" + ez.Message + ").", peer)); }   // not an IOException on purpose: a damaged stream never keeps a partial file
            catch (OperationCanceledException)
            {
                await Net.Settle(wt);   // never close the file while a block is still being written into it
                if (resumable && !UC()) { try { f?.Dispose(); } catch { } }   // interrupted, not cancelled: keep the partial big file so it can continue
                else CloseAndDelete(f, part);
                if (UC()) R(new(RxState.Cancelled, "Transfer cancelled", peer));
            }
            catch (Exception e)
            {
                await Net.Settle(wt);
                if (resumable && e is IOException) { try { f?.Dispose(); } catch { } }   // connection lost: keep the partial big file for a resume
                else CloseAndDelete(f, part);
                if (mine) R(new(RxState.Failed, e is IOException ? "Connection lost. The transfer was interrupted." : "Error: " + e.Message, peer));
            }
            finally
            {
                if (preHeld) { preHeld = false; try { preAuth.Release(); } catch { } }
                try { ati?.Dispose(); } catch { } ati = null;   // ends the adaptive session (also on every error and cancel path)
                if (me != null) { lock (gate) acts.Remove(sid); try { me.Cts.Dispose(); } catch { } }
                if (myClaims.Count > 0) lock (claimed) foreach (var cl in myClaims) claimed.Remove(cl);
            }
        }
    }
}

public static class Sender
{
    public static IEnumerable<(string, string)> Walk(string folder, string prefix) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
            .Select(f => (f, prefix + "/" + Path.GetRelativePath(folder, f).Replace('\\', '/')));

    // locals = this laptop's adapter addresses to search on (each one separately); null or empty = Windows chooses
    public static async Task<List<(string Ip, string Name)>> Scan(IReadOnlyList<string>? locals = null)
    {
        if (locals == null || locals.Count == 0) return await ScanOn(null);
        var all = await Task.WhenAll(locals.Select(async ip =>
        {
            try { return await ScanOn(ip); }
            catch { return new List<(string Ip, string Name)>(); }   // one adapter failing must not hide the others
        }));
        return all.SelectMany(x => x).GroupBy(x => x.Ip).Select(g => g.First()).ToList();
    }

    static async Task<List<(string Ip, string Name)>> ScanOn(string? local)
    {
        var found = new List<(string Ip, string Name)>();
        using var u = local == null ? new UdpClient() : new UdpClient(new IPEndPoint(IPAddress.Parse(local), 0));
        u.EnableBroadcast = true;
        var q = Encoding.ASCII.GetBytes("MOVEIT?");
        await u.SendAsync(q, q.Length, new IPEndPoint(IPAddress.Broadcast, Net.DiscPort));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            while (true)
            {
                var r = await u.ReceiveAsync(cts.Token);
                var ip = r.RemoteEndPoint.Address.ToString();
                if (!found.Any(f => f.Ip == ip)) found.Add((ip, Encoding.UTF8.GetString(r.Buffer)));
            }
        }
        catch { }
        return found;
    }

    public static async Task<List<string>> ExportApps()
    {
        var tmp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MoveIt_" + Guid.NewGuid().ToString("N"))).FullName;
        var res = new List<string>();
        var rows = AppInventory.Read(includeSystemComponents: true).Select(AppInventory.Line).ToList();
        var txt = Path.Combine(tmp, "installed_apps.txt"); File.WriteAllLines(txt, rows); res.Add(txt);
        var js = Path.Combine(tmp, "apps.json");
        if (StoreEdition.MayRunWinget) try   // only reads the app list. Store edition: winget only after the person agreed (asked in Send_Click); without it the plain text list is still sent
        {
            var psi = new ProcessStartInfo("winget", $"export -o \"{js}\" --include-versions --accept-source-agreements") { CreateNoWindow = true, UseShellExecute = false };
            using var pr = Process.Start(psi)!;
            await pr.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromMinutes(3)).Token);
        }
        catch { }
        if (File.Exists(js)) res.Add(js);
        // no restore_apps.bat in any edition: a script that accepts package terms by itself would bypass the consent. The new laptop reinstalls through "Install and restore apps" (asks first).
        return res;
    }

    // Reads the next block of a file into b (after a 4-byte gap for the length). A read error is not thrown: it counts as "the file ended" (0), and the caller then drops this one file and carries on.
    static Task<int> ReadBlk(FileStream fs, byte[] b, int want, CancellationToken t)
    {
        if (!fs.IsAsync) { try { return Task.FromResult(fs.Read(b, 4, want)); } catch (IOException) { return Task.FromResult(0); } }   // small file: read on this thread
        return ReadBlkAsync(fs, b, want, t);
    }
    static async Task<int> ReadBlkAsync(FileStream fs, byte[] b, int want, CancellationToken t)
    { try { return await fs.ReadAsync(b.AsMemory(4, want), t); } catch (IOException) { return 0; } }

    // Throws OperationCanceledException (local cancel), RemoteCancelledException (receiver cancelled) or IOException/Exception (errors).
    // Returns an honest report: files that were unreadable, changed while sending, or rejected by the receiver are NOT counted as sent.
    public static async Task<SendReport> Send(string host, string code, string deviceName, List<(string p, string rel)> files, IProgress<Prog> prog, CancellationToken ct, IReadOnlyList<string>? emptyDirs = null, bool migration = false)
    {
        Turbo.On();
        try { return await SendCore(host, code, deviceName, files, prog, ct, emptyDirs, migration); }
        finally { Turbo.Off(); }
    }
    static async Task<SendReport> SendCore(string host, string code, string deviceName, List<(string p, string rel)> files, IProgress<Prog> prog, CancellationToken ct, IReadOnlyList<string>? emptyDirs = null, bool migration = false)
    {
        var problems = new List<string>(); var badPaths = new List<string>(); int unreadable = 0, changed = 0, forcedBad = 0;   // forcedBad: files this sender itself made the receiver discard (source changed while it was sent)
        var sized = new List<(string p, string rel, long len)>();
        // thousands of files: the sizes are read on a worker thread, never on the window's thread
        await Task.Run(() => { foreach (var (p, rel) in files) { try { sized.Add((p, rel, new FileInfo(p).Length)); } catch (Exception ex) { unreadable++; badPaths.Add(p); problems.Add("Cannot read: " + Path.GetFileName(p) + " (" + Net.Why(ex) + ")"); } } }, ct);
        long total = sized.Sum(x => x.len), done = 0, last = 0, credited = 0;
        var (c, s0, secure) = await Net.OpenAsync(host, code, ct); using var cDispose = c;
        using var ati = Adaptive.Begin("send", c.Client, sized.Count > 0 ? sized[0].p : null);   // the drive of the first file tells the engine whether the source is a spinning disk   // adaptive session of this send: reads real speed, disk and network waits
        using var netMon = NetMonitor.Start(c.Client, ati);   // link stability (round trip, resent data, adapter state); it only limits the stream count, and stops when this send ends
        var co = new CoalescingStream(s0); Stream s = co;   // Hold stays false until the handshake is answered
        bool czAsked = CzPolicy.Mode != CzMode.Off;   // "cz" is only announced when compression is not switched off
        var czHello = new Dictionary<string, object> { ["code"] = code, ["total"] = total, ["count"] = sized.Count, ["name"] = deviceName, ["v"] = 2, ["ch"] = ati.Capacity, ["pc"] = 1 };
        czHello["abt"] = 1;
        if (migration && PlacementWire.Make(deviceName, sized.Select(x => (x.rel, x.len))) is { } migHdr) czHello["mig"] = migHdr;   // PHASE 13: tells the new laptop which drives / user folders the data comes from, so its owner can choose where it goes (an older receiver ignores the field)
        if (czAsked) { czHello["cz"] = 1; czHello["pcz"] = 1; }   // "pcz": compressed chunks of a chunked file (only used when the receiver answers it too)
        await Net.SendMsg(s, czHello, ct);   // "ch": the largest chunk this sender will use (older receivers ignore it)
        var reply = await Net.RecvFirst(s, secure, ct);
        if (!reply.GetProperty("ok").GetBoolean())
        {
            string why = reply.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String ? rs.GetString() ?? "" : "";
            throw new Exception(why == "busy" ? "The receiver is busy with other transfers" : why == "space" ? "The other laptop does not have enough free space" : why == "denied" ? "The other laptop did not allow this transfer" : "Wrong pairing code");
        }
        bool v2 = reply.TryGetProperty("v", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.GetInt32() >= 2;
        int peerBat = reply.TryGetProperty("bat", out var pb) && pb.ValueKind == JsonValueKind.Number ? pb.GetInt32() : -1;
        long peerFree = reply.TryGetProperty("free", out var pf) && pf.ValueKind == JsonValueKind.Number ? pf.GetInt64() : -1;
        bool rsOk = reply.TryGetProperty("rs", out var rsx) && rsx.ValueKind == JsonValueKind.Number && rsx.GetInt32() == 1;   // receiver can continue a big file from a partial copy
        // a new receiver answers with the chunk size its buffers have; an older one says nothing and has 1 MB buffers (this sender never goes above its own Capacity, at most 1 MB)
        bool pcOk = reply.TryGetProperty("pc", out var pcx) && pcx.ValueKind == JsonValueKind.Number && pcx.GetInt32() == 1 && v2 && rsOk;   // chunked transfer only when the receiver answered "pc" 1
        bool czOk = czAsked && v2 && reply.TryGetProperty("cz", out var czx) && czx.ValueKind == JsonValueKind.Number && czx.GetInt32() == 1;   // compressed files only when the receiver answered "cz" 1
        bool abtOk = reply.TryGetProperty("abt", out var abx) && abx.ValueKind == JsonValueKind.Number && abx.GetInt32() == 1;   // the receiver understands "changed while sending"
        int czPeerMax = reply.TryGetProperty("czl", out var clx) && clx.ValueKind == JsonValueKind.Number ? Math.Clamp(clx.GetInt32(), 0, 3) : 3;   // the receiver's wish for the highest level; no answer = no limit
        if (czPeerMax == 0) czOk = false;   // the receiver asked for no compressed files right now
        bool pczOk = czOk && pcOk && reply.TryGetProperty("pcz", out var pzx) && pzx.ValueKind == JsonValueKind.Number && pzx.GetInt32() == 1;   // compressed chunks only when the receiver answered "pcz" 1
        int cap = ati.Capacity;
        if (reply.TryGetProperty("ch", out var rch) && rch.ValueKind == JsonValueKind.Number && rch.GetInt32() >= Adaptive.MinChunk) cap = Math.Min(cap, rch.GetInt32());
        TaskCompletionSource<long>? offWait = null;
        co.Hold = true;   // from here on, small writes are packed into 64 KB records (flushed before every wait for the receiver)

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ack = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool remoteCancel = false, inBody = false; var fh = new byte[4]; var pcc = new PcControl();
        // One background reader owns all incoming messages: a "cancel" from the receiver, or the final summary.
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var m = await Net.RecvMsg(s, linked.Token);
                    if (m.TryGetProperty("t", out var t) && t.GetString() == "cancel") { remoteCancel = true; linked.Cancel(); return; }
                    if (m.TryGetProperty("off", out var o) && o.ValueKind == JsonValueKind.Number) { offWait?.TrySetResult(o.GetInt64()); continue; }   // answer to a big-file header
                    if (m.TryGetProperty("pc", out var pcn) && pcn.ValueKind == JsonValueKind.Number) { pcc.Tcs?.TrySetResult(m); continue; }   // answer of the chunked transfer
                    ack.TrySetResult(m); return;
                }
            }
            catch { ack.TrySetResult(null); offWait?.TrySetException(new IOException("Connection lost")); pcc.Tcs?.TrySetException(new IOException("Connection lost")); if (!linked.IsCancellationRequested) try { linked.Cancel(); } catch { } }
        });

        try
        {
            int dirs = 0;
            if (emptyDirs != null && emptyDirs.Count > 0)
            {
                if (v2) foreach (var d in emptyDirs) { await Net.SendMsg(s, new { t = "dir", path = d }, linked.Token); dirs++; }
                else problems.Add("The other laptop runs an older Move It: empty folders were not sent");
            }
            long czSavedAll = 0;   // original bytes minus wire bytes of all compressed files so far (for the separate original-data speed)
            double czProbeBps = 0; long czProbeAt = 0;   // the real wire speed that the gate of an earlier file measured (used for at most a minute, only while the session has no median of its own yet)
            var sw = Stopwatch.StartNew(); var buf = new byte[cap]; var wbuf = new byte[cap + 4]; var wbuf2 = new byte[cap + 4]; int idx = 0;   // buffers are sized once to the agreed maximum, the chunk in use (ChunkNow) is chosen by the adaptive engine
            int ChunkNow() => Math.Clamp(ati.Tuning.ChunkBytes, Adaptive.MinChunk, cap);   // read before every chunk; never changes in the middle of one
            foreach (var (p, rel, len) in sized)
            {
                linked.Token.ThrowIfCancellationRequested(); idx++;
                CzDecision? czDec = null; bool czLight = false;   // the compression decision of THIS file, made once (a gate may pick the level after a short real measurement, and then it never changes); czLight = fewer self-checks
                if (czOk && len >= CzPolicy.MinFile && !CzPolicy.IsSkipExt(p))
                {
                    var czTun = ati.Tuning; var czHw = Adaptive.Hw.Read(); var czLat = Adaptive.Latest;
                    bool czCpu = (czHw.Cpu < 0 || czHw.Cpu < 50) && !czHw.LowBattery && !czHw.Saver && !czHw.Throttled;
                    bool czSt = czLat != null && (czLat.Bottleneck is Bottleneck.SourceDisk or Bottleneck.DestinationDisk);
                    double czWireNow = ati.MeasuredWireBps; bool czEff = Adaptive.Selected == PerfProfile.Efficiency;
                    if (czWireNow <= 0 && czProbeBps > 0 && Environment.TickCount64 - czProbeAt < 60_000) czWireNow = czProbeBps;
                    czLight = czEff || !czCpu;
                    var czTry = await Task.Run(() => CzPolicy.Decide(p, len, czTun.CompressionLevel, czWireNow, czCpu, czEff, czSt, czPeerMax), linked.Token);   // reads a small sample of the file: never on the window's thread
                    if (czTry.Use) czDec = czTry;
                }
                ati.FileBegin(rel, len, (czDec != null ? "compressed (level " + czDec.Level + ")" : "plain") + (pcOk && ati.Tuning.Streams >= 2 && PcPolicy.Fits(len, ChunkNow()) ? ", parallel-chunks x" + ati.Tuning.Streams : ", single-stream") + ", chunk " + (ChunkNow() >> 10) + "K");   // TEMP diagnostics
                bool pcWant = pcOk && ati.Tuning.Streams >= 2 && PcPolicy.Fits(len, ChunkNow()) && (czDec == null || pczOk);   // big file: verified chunks over several streams (a compressed file only when the receiver answered "pcz")
                if (pcWant)
                {
                    long doneBefore = done, creditedBefore = credited, pOrigEnd = 0; var pshown = Path.GetFileName(rel); int pidx = idx, pcStreams = ati.Tuning.Streams;
                    if (czDec?.Gate is { Decided: false } pg) pg.Warm = 2L * Math.Max(c.Client.SendBufferSize, 1 << 20) * pcStreams;   // the first bytes only fill the TCP send buffers of every data connection
                    var pres = await ParallelSend.SendFile(host, code, p, rel, len, ChunkNow(), cap, pcStreams, s, co, pcc, ati, czDec, czLight, (pRes, pOrig, pWr) =>
                    {
                        pOrigEnd = pOrig;   // original bytes sent; pWr = bytes on the wire
                        done = doneBefore + pRes + pOrig; credited = creditedBefore + pRes + (pOrig - pWr);   // done - credited = bytes on the wire
                        ati.Observe(done - credited);
                        long pSv = czSavedAll + (pOrig - pWr);
                        prog.Report(new(done, total, (done - credited) / Math.Max(sw.Elapsed.TotalSeconds, .1), pshown, pidx, sized.Count, len, done - credited, pSv != 0 ? (done - credited + pSv) / Math.Max(sw.Elapsed.TotalSeconds, .1) : 0));
                    }, linked.Token);
                    if (czDec?.Gate is { Decided: true, MeasuredBps: > 0.0 } pg2) { czProbeBps = pg2.MeasuredBps; czProbeAt = Environment.TickCount64; }
                    if (pres.Warning != null) problems.Add("Warning: " + Path.GetFileName(rel) + ": " + pres.Warning);
                    if (pres.Outcome == PcTxOutcome.Fallback) { done = doneBefore; credited = creditedBefore; }   // the normal code below sends it
                    else
                    {
                        done = doneBefore + len; credited = creditedBefore + len - Math.Min(pres.Wire, len);
                        if (czDec != null) czSavedAll += Math.Max(0, pOrigEnd - pres.Wire);
                        if (pres.Outcome == PcTxOutcome.Sent) ati.FileDone();
                        else if (pres.Outcome == PcTxOutcome.Changed) { changed++; badPaths.Add(p); problems.Add("Changed while sending (not copied): " + Path.GetFileName(rel)); }
                        continue;   // Failed: the receiver counts it and reports it in its summary
                    }
                }
                FileStream? f;
                try { f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, len > Net.SmallFile ? FileOptions.SequentialScan | FileOptions.Asynchronous : FileOptions.SequentialScan); }   // we read 1 MB at a time ourselves, so no extra buffer; a small file is read directly
                catch (Exception exo) { unreadable++; badPaths.Add(p); problems.Add("Cannot read: " + Path.GetFileName(p) + " (" + Net.Why(exo) + ")"); done += len; credited += len; continue; }
                bool rsFile = rsOk && len >= Net.ResumeMin; long off = 0;
                if (rsFile)
                {
                    long mt = 0; try { mt = File.GetLastWriteTimeUtc(p).Ticks; } catch { }
                    offWait = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await Net.SendMsg(s, new { t = czDec != null ? "zfile" : "file", path = rel, size = len, mt, rs = 1 }, CancellationToken.None);
                    await co.FlushNow(linked.Token);
                    off = await offWait.Task.WaitAsync(TimeSpan.FromMinutes(10), linked.Token);
                    if (off < 0 || off >= len) throw new IOException("Bad resume offset from the other laptop");
                }
                else await Net.SendMsg(s, new { t = czDec != null ? "zfile" : "file", path = rel, size = len }, CancellationToken.None);
                bool abandoned = false, srcChanged = false; DateTime? srcMt = null;
                try { srcMt = File.GetLastWriteTimeUtc(p); } catch { }
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (f)
                {
                    long sent = 0; inBody = true;
                    if (off > 0)   // the receiver already holds the first `off` bytes: hash them here too so the final checksum covers the whole file
                    {
                        long pl = off; bool tooShort = false;
                        while (pl > 0)
                        {
                            int rr = await f.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, pl)), linked.Token);
                            if (rr == 0) { tooShort = true; break; }
                            hash.AppendData(buf, 0, rr); pl -= rr;
                        }
                        if (tooShort)
                        {
                            BinaryPrimitives.WriteInt32BigEndian(fh, -2); await s.WriteAsync(fh, CancellationToken.None);
                            done += len; credited += len; abandoned = true; changed++; badPaths.Add(p); problems.Add("Changed while sending (not copied): " + Path.GetFileName(rel));
                        }
                        else { sent = off; done += off; credited += off; }
                    }
                    if (czDec != null && !abandoned)   // compressed body: own pipeline (CzTx), the normal loop below is not used for this file
                    {
                        long czBase = done, czCredBase = credited, czPrev = czSavedAll; var czName = Path.GetFileName(rel); int czIdx = idx;
                        if (czDec.Gate is { Decided: false } cg) cg.Warm = 2L * Math.Max(c.Client.SendBufferSize, 1 << 20);   // the first bytes only fill the TCP send buffer
                        var czRes = await CzTx.SendBody(s, f, len, off, hash, czDec, ChunkNow, cap, ati, czLight, (czO, czW) =>
                        {
                            done = czBase + czO; credited = czCredBase + (czO - czW); ati.Observe(done - credited);   // done - credited = bytes on the wire
                            if (sw.ElapsedMilliseconds - last > ati.Tuning.UiMs) { last = sw.ElapsedMilliseconds; prog.Report(new(done, total, (done - credited) / Math.Max(sw.Elapsed.TotalSeconds, .1), czName, czIdx, sized.Count, len, done - credited, (done - credited + czPrev + (czO - czW)) / Math.Max(sw.Elapsed.TotalSeconds, .1))); }
                        }, linked.Token);
                        done = czBase + (len - off); credited = czCredBase + (len - off) - czRes.Wire; czSavedAll = czPrev + ((len - off) - czRes.Wire);
                        if (czRes.Abandoned) { abandoned = true; changed++; badPaths.Add(p); problems.Add("Changed while sending (not copied): " + Path.GetFileName(rel)); }
                        if (czRes.VerifyFailed) problems.Add("Warning: " + czName + ": the compression self-check failed, so the rest of this file was sent without compression");
                        if (czDec.Gate is { Decided: true, MeasuredBps: > 0.0 } cg2) { czProbeBps = cg2.MeasuredBps; czProbeAt = Environment.TickCount64; }
                    }
                    else
                    {
                    // SPEED: two send buffers. While chunk N is hashed, encrypted and sent, chunk N+1 is already being read from the disk.
                    var cb = wbuf; var ob = wbuf2;
                    Task<int> rd = (sent < len && !abandoned) ? ReadBlk(f, cb, (int)Math.Min(ChunkNow(), len - sent), linked.Token) : Task.FromResult(0);
                    try
                    {
                    while (sent < len && !abandoned)
                    {
                        linked.Token.ThrowIfCancellationRequested();   // cancel is only checked between chunks, so a chunk is never half-written
                        long tkd = Stopwatch.GetTimestamp();
                        int r = await rd;   // data goes after a 4-byte gap so header + data leave in ONE write
                        ati.DiskWait(Stopwatch.GetTimestamp() - tkd);   // time spent waiting for the source disk
                        if (r == 0)   // file shrank while sending
                        {
                            if (!v2) throw new IOException("A file changed while it was being sent: " + Path.GetFileName(rel));
                            BinaryPrimitives.WriteInt32BigEndian(fh, -2);   // tell the receiver to drop this file, then carry on with the next one
                            await s.WriteAsync(fh, CancellationToken.None);
                            done += len - sent; credited += len - sent; abandoned = true; changed++; badPaths.Add(p); problems.Add("Changed while sending (not copied): " + Path.GetFileName(rel));
                            break;
                        }
                        long after = sent + r;
                        rd = after < len ? ReadBlk(f, ob, (int)Math.Min(ChunkNow(), len - after), linked.Token) : Task.FromResult(0);   // start reading the NEXT chunk now
                        BinaryPrimitives.WriteInt32BigEndian(cb, r);
                        var wr = s.WriteAsync(cb.AsMemory(0, 4 + r), CancellationToken.None);   // the block is encrypted and sent ...
                        hash.AppendData(cb, 4, r);   // ... while its checksum is calculated (both only read the buffer); meanwhile the next block is read from disk
                        long tkn = Stopwatch.GetTimestamp();
                        await wr;
                        ati.NetWait(Stopwatch.GetTimestamp() - tkn);   // time spent waiting for the network
                        (cb, ob) = (ob, cb);
                        sent += r; done += r;
                        if (sw.ElapsedMilliseconds - last > ati.Tuning.UiMs) { last = sw.ElapsedMilliseconds; ati.Observe(done - credited); prog.Report(new(done, total, (done - credited) / Math.Max(sw.Elapsed.TotalSeconds, .1), Path.GetFileName(rel), idx, sized.Count, len, done - credited)); }
                    }
                    }
                    finally { try { await rd; } catch { } }   // a read that was started ahead must end before the file is closed, also when an error ends the loop
                    }
                    inBody = false;
                }
                if (v2 && !abandoned && srcMt != null)   // the source may have been edited while it was being sent (a torn copy): compare size and time again
                { try { var fiEnd = new FileInfo(p); srcChanged = fiEnd.Length != len || fiEnd.LastWriteTimeUtc != srcMt; } catch { srcChanged = true; } }
                if (srcChanged)   // the receiver gets a checksum that cannot match, so it discards the file (the protocol has no other way to take data back); counted once, as "changed"
                {
                    hash.GetHashAndReset(); forcedBad++; changed++; badPaths.Add(p); problems.Add("Changed while sending (not copied): " + Path.GetFileName(rel));
                    await Net.SendMsg(s, new Dictionary<string, object>(abtOk ? new[] { new KeyValuePair<string, object>("src", "changed") } : Array.Empty<KeyValuePair<string, object>>()) { ["t"] = "sum", ["sha256"] = new string('0', 64) }   /* "src" only for a receiver that announced "abt" */, CancellationToken.None);
                }
                else if (v2 && !abandoned) await Net.SendMsg(s, new { t = "sum", sha256 = Convert.ToHexString(hash.GetHashAndReset()) }, CancellationToken.None);
                if (!abandoned && !srcChanged) ati.FileDone();
            }
            co.Hold = false;
            await Net.SendMsg(s, new { t = "end" }, linked.Token);
            var a = await ack.Task.WaitAsync(TimeSpan.FromSeconds(60), linked.Token);
            if (a == null) throw new IOException("The receiver did not confirm");
            int rSkip = 0, rFail = 0;
            if (a.Value.TryGetProperty("skipped", out var k1) && k1.ValueKind == JsonValueKind.Number) rSkip = k1.GetInt32();
            if (a.Value.TryGetProperty("failed", out var k2) && k2.ValueKind == JsonValueKind.Number) rFail = k2.GetInt32();
            if (!abtOk) rFail = Math.Max(0, rFail - forcedBad);   // those discards were caused by this sender and are already counted in `changed`
            if (rSkip > 0) problems.Add($"{rSkip} file(s) could not be saved on the other laptop (disk full or no permission)");
            if (rFail > 0) problems.Add($"{rFail} file(s) failed the integrity check and were discarded");
            prog.Report(new(total, total, 0, "", sized.Count, sized.Count));
            return new SendReport(sized.Count - changed - rSkip - rFail, unreadable, changed, rSkip, rFail, dirs, v2, peerBat, peerFree, problems) { Encrypted = secure, BadPaths = badPaths };
        }
        catch (Exception) when (remoteCancel) { throw new RemoteCancelledException(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            {
                co.Hold = false;   // send everything buffered, then the cancel marker
                if (inBody) { BinaryPrimitives.WriteInt32BigEndian(fh, -1); await s.WriteAsync(fh, CancellationToken.None); }   // inside file data: chunk length -1
                else await Net.SendMsg(s, new { t = "cancel" }, CancellationToken.None);
            }
            catch { }
            throw;
        }
        catch (OperationCanceledException) { throw new IOException("Connection to the receiver was lost"); }
    }

    // Spec 22: which of these files already exist on the other laptop with identical content (SHA-256 on both sides). Used to resume after an interruption.
    public static async Task<HashSet<string>> FindVerified(string host, string code, List<(string p, string rel)> files, CancellationToken ct)
    {
        var ok = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (c, s, secure) = await Net.OpenAsync(host, code, ct); using var cDispose = c;
        await Net.SendMsg(s, new { code, mode = "have", v = 2, name = Environment.MachineName }, ct);
        var r = await Net.RecvFirst(s, secure, ct);
        if (!r.GetProperty("ok").GetBoolean()) throw new Exception("Wrong pairing code");
        for (int i = 0; i < files.Count; i += 500)
        {
            var batch = files.Skip(i).Take(500).ToList(); var ask = new List<object>(); var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (p, rel) in batch) { try { ask.Add(new { path = rel, size = new FileInfo(p).Length }); local[rel] = p; } catch { } }
            await Net.SendMsg(s, new { t = "have", files = ask }, ct);
            var reply = await Net.RecvMsg(s, ct);
            if (!reply.TryGetProperty("have", out var arr)) throw new Exception("The other laptop does not support resume (older MoveIt).");
            foreach (var e in arr.EnumerateArray())
            {
                var rel = e.GetProperty("path").GetString() ?? ""; var sha = e.GetProperty("sha").GetString() ?? "";
                if (!local.TryGetValue(rel, out var lp)) continue;
                try
                {
                    await using var fs = new FileStream(lp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, true);
                    if (string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)), sha, StringComparison.OrdinalIgnoreCase)) ok.Add(rel);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }
        try { await Net.SendMsg(s, new { t = "bye" }, CancellationToken.None); } catch { }
        return ok;
    }

    // ---- Probe: battery / free space / OS of the other laptop, latency and a real speed test (no files are written) ----
    public static async Task<PeerInfo> Probe(string host, string code, CancellationToken ct, string? bind = null)
    {
        var (c, s, secure) = await Net.OpenAsync(host, code, ct, bind); using var cDispose = c;
        await Net.SendMsg(s, new { code, mode = "probe", v = 2, net = 1 }, ct);
        var r = await Net.RecvFirst(s, secure, ct);
        if (!r.GetProperty("ok").GetBoolean()) throw new Exception("Wrong pairing code");
        int Int(string n, int d) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : d;
        long Lng(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : -1;
        bool Bool(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.True;
        try { await Net.SendMsg(s, new { t = "bye" }, CancellationToken.None); } catch { }
        return new PeerInfo(r.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "", r.TryGetProperty("os", out var os) ? os.GetString() ?? "" : "",
            Int("bat", -1), Bool("charging"), !r.TryGetProperty("hasBattery", out _) || Bool("hasBattery"), Lng("free"), Bool("busy")) { Inst = r.TryGetProperty("inst", out var ins) && ins.ValueKind == JsonValueKind.String ? ins.GetString() : null, Placement = Int("pl", 0) == 1, FreeAll = Lng("freeAll"), Bt = Int("bt", 0), Build = Int("build", 0), Arch = r.TryGetProperty("arch", out var ar) && ar.ValueKind == JsonValueKind.String ? ar.GetString() ?? "" : "", Monitors = Int("mon", 0), Dpi = Int("dpi", 0), Drives = r.TryGetProperty("drives", out var dr) && dr.ValueKind == JsonValueKind.String ? dr.GetString() ?? "" : "" };
    }

    // Measured, not theoretical: 5 pings, then up to `mb` MB each way. Receiver caps the payload at 64 MB. Nothing is stored on disk.
    public static async Task<SpeedResult> SpeedTest(string host, string code, int mb, CancellationToken ct, string? bind = null)
    {
        var started = Stopwatch.StartNew();
        var (c, s, secure) = await Net.OpenAsync(host, code, ct, bind); using var cDispose = c; c.NoDelay = true;
        await Net.SendMsg(s, new { code, mode = "probe", v = 2, net = 1 }, ct);
        var hello = await Net.RecvFirst(s, secure, ct);
        if (!hello.GetProperty("ok").GetBoolean()) throw new Exception("Wrong pairing code");
        string? tInst = hello.TryGetProperty("inst", out var tiv) && tiv.ValueKind == JsonValueKind.String ? tiv.GetString() : null, tName = hello.TryGetProperty("name", out var tnv) && tnv.ValueKind == JsonValueKind.String ? tnv.GetString() : null;
        if (hello.TryGetProperty("busy", out var bz) && bz.ValueKind == JsonValueKind.True) throw new Exception("The other laptop is busy with a transfer");
        var lat = new List<double>(); int lost = 0;
        for (int i = 0; i < 5; i++)
        {
            var t0 = Stopwatch.GetTimestamp();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(2000);
            try { await Net.SendMsg(s, new { t = "ping" }, to.Token); await Net.RecvMsg(s, to.Token); lat.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)   // a timed-out ping leaves the stream out of step: stop and report what was measured
            {
                lost++;
                return new SpeedResult(lat.Count == 0 ? -1 : lat.Average(), lat.Count < 2 ? 0 : lat.Max() - lat.Min(), lost, 0, 0, started.Elapsed) { PeerInst = tInst, PeerName = tName };
            }
        }
        long n = Math.Clamp(mb, 1, 64) * 1024L * 1024; var buf = new byte[Net.Chunk];
        double up = 0, down = 0;
        var w = Stopwatch.StartNew();
        await Net.SendMsg(s, new { t = "up", bytes = n }, ct);
        for (long left = n; left > 0;) { int r = (int)Math.Min(buf.Length, left); await s.WriteAsync(buf.AsMemory(0, r), ct); left -= r; }
        await s.FlushAsync(ct); await Net.RecvMsg(s, ct); w.Stop();
        up = n / Math.Max(w.Elapsed.TotalSeconds, 0.001);
        w.Restart();
        await Net.SendMsg(s, new { t = "down", bytes = n }, ct);
        for (long left = n; left > 0;) { int r = (int)Math.Min(buf.Length, left); await s.ReadExactlyAsync(buf.AsMemory(0, r), ct); left -= r; }
        w.Stop(); down = n / Math.Max(w.Elapsed.TotalSeconds, 0.001);
        try { await Net.SendMsg(s, new { t = "bye" }, CancellationToken.None); } catch { }
        return new SpeedResult(lat.Count == 0 ? -1 : lat.Average(), lat.Count == 0 ? -1 : lat.Max() - lat.Min(), lost, up, down, started.Elapsed) { PeerInst = tInst, PeerName = tName };
    }
}

public record SendReport(int Sent, int Unreadable, int Changed, int PeerSkipped, int PeerFailed, int EmptyFolders, bool Checked, int PeerBattery, long PeerFree, List<string> Problems)
{
    public bool Encrypted { get; init; }
    public IReadOnlyList<string> BadPaths { get; init; } = Array.Empty<string>();   // files this laptop knows were not sent
    public int NotSent => Unreadable + Changed + PeerSkipped + PeerFailed;
    public bool Clean => NotSent == 0;
}
public record PeerInfo(string Name, string Os, int Battery, bool Charging, bool HasBattery, long FreeBytes, bool Busy) { public string? Inst { get; init; } public bool Placement { get; init; } public long FreeAll { get; init; } = -1; public int Bt { get; init; } public int Build { get; init; } public string Arch { get; init; } = ""; public int Monitors { get; init; } public int Dpi { get; init; } public string Drives { get; init; } = ""; }   // Inst = random id of the other Move It run ("net" 1), null for an older version
// Latency/jitter in ms (-1 = not available), speeds in bytes per second. LostPings is the number of pings that timed out (not a true packet-loss figure).
public record SpeedResult(double LatencyMs, double JitterMs, int LostPings, double UploadBps, double DownloadBps, TimeSpan Duration) { public string? PeerInst { get; init; } public string? PeerName { get; init; } }
