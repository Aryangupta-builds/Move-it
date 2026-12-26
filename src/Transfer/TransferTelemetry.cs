using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// ===================================================================================================================
//  TEMPORARY TRANSFER DIAGNOSTICS  (remove after the transfer speed has been tuned)
// ===================================================================================================================
//  What it does: every transfer (send, receive, phone send) writes ONE very detailed text report that an AI (or a human) can read to find out
//  why the transfer took as long as it did and what to change to make it faster: speed second by second, what limited it (network, disk,
//  CPU, memory), every decision of the adaptive engine, every file (name, size, mode, time, speed), size classes, stalls, TCP facts
//  and a list of findings with an estimated number of seconds that could be saved.
//
//  Where the report goes:  Documents\MoveIt-TEMP-Transfer-Diagnostics\TEMP-transfer-<send|receive>-<date>-<time>.txt
//                          (and index.csv in the same folder: one line per transfer, to compare runs before / after a change)
//
//  HOW TO REMOVE IT COMPLETELY (nothing else depends on it):
//    1. delete this file (src/Transfer/TransferTelemetry.cs)
//    2. delete every line that contains  "tel"  or  "Telemetry"  in src/Transfer/Adaptive.cs (AdaptiveSession), and the lines
//       "ati.FileBegin(" / "ati.Note(" in Transfer.cs, PhoneSend.cs and ParallelChunks.cs.
//    (or just set Enabled to false below: nothing is measured or written then)
//
//  It only READS numbers that the transfer already measures. It never changes how a file is sent, and every call is wrapped in try/catch,
//  so a failure in here can never break or slow down a transfer (one cheap sample per second, one file write at the end).
// ===================================================================================================================
internal sealed class TransferTelemetry
{
    public static readonly bool Enabled = true;

    sealed record Smp(double T, long Wire, double Bps, double Cpu, long FreeMb, int Tier, int TunedStreams, int Streams, int Chunk, long DiskTk, long NetTk, double Rtt, double MinRtt, double ResentPct);
    sealed record Dec(double T, string Why, int Tier, Bottleneck Bn, string Tech, double DiskFrac, double NetFrac, double MedBps, bool Congested, int Streams, int Chunk, int Comp);
    sealed class Fil { public string Name = ""; public long Size; public string Mode = ""; public double Start, End; public bool Done; }
    sealed record Evt(double T, string Text);

    readonly object gate = new();
    readonly string role; readonly Socket? sock; readonly string? folder;
    readonly DateTime startLocal = DateTime.Now; readonly long ts0 = Stopwatch.GetTimestamp();
    readonly List<Smp> smp = new(); readonly List<Dec> dec = new(); readonly List<Fil> fil = new(); readonly List<Evt> evt = new();
    Fil? cur; string setup = ""; bool finished; double adapterMbit; string linkLine = "unknown"; long totalRamBytes;
    int cfgLo, cfgHi, cfgStart, cfgCap; long cfgGranted; bool cfgSsd, cfgSsdKnown;

    TransferTelemetry(string role, Socket? sock, string? folder) { this.role = role; this.sock = sock; this.folder = folder; }

    double T() => (Stopwatch.GetTimestamp() - ts0) / (double)Stopwatch.Frequency;

    internal static TransferTelemetry? Create(string role, Socket? sock, string? folder)
    {
        if (!Enabled) return null;
        try { return new TransferTelemetry(role, sock, folder); } catch { return null; }
    }

    // ---------------------------------------------------------------- inputs (called from AdaptiveSession and the transfer loops)

    internal void Setup(Adaptive.HwState hw, int lo, int hi, int startTier, int capacity, long granted, int protoMax, TransferTuning t0)
    {
        try
        {
            cfgLo = lo; cfgHi = hi; cfgStart = startTier; cfgCap = capacity; cfgGranted = granted; totalRamBytes = hw.TotalRam;
            bool? ssd = Adaptive.IsSolidState(folder); cfgSsdKnown = ssd.HasValue; cfgSsd = ssd == true;
            linkLine = LinkInfo();
            var sb = new StringBuilder();
            void L(string k, string v) => sb.Append("  ").Append(k.PadRight(36)).Append(v).Append('\n');
            L("Move It version", typeof(TransferTelemetry).Assembly.GetName().Version?.ToString() ?? "?");
            L("Role of this report", role == "receive" ? "RECEIVER (this PC writes the files)" : "SENDER (this PC reads the files)");
            L("Windows", Environment.OSVersion.VersionString + ", " + RuntimeInformation.OSArchitecture);
            L("CPU", (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "?").Trim() + ", " + hw.Cores + " logical cores" + (hw.Throttled ? ", HELD BACK by Windows (throttled)" : ""));
            L("RAM", (hw.TotalRam >> 20) + " MB total, " + (hw.AvailRam >> 20) + " MB free at start" + (hw.LowRam ? "  [low-RAM mode: tier limited to 1]" : ""));
            L("Battery / power", hw.Bat.HasBattery ? hw.Bat.Percent + "% " + (hw.Bat.Charging ? "charging" : "on battery") + (hw.Saver ? ", battery saver ON" : "") : "no battery (desktop or always plugged in)" + (hw.Saver ? ", saver ON" : ""));
            L("Disk of the files", folder == null ? "unknown (phone send)" : (cfgSsdKnown ? (cfgSsd ? "SSD (no seek penalty)" : "HARD DISK (spinning): engine limits streams to 2") : "unknown type") + "  folder: " + folder);
            L("Link", linkLine);
            L("Performance profile selected", Adaptive.Selected + (Adaptive.Manual ? " (chosen by hand: the engine keeps inside its tier range)" : " (automatic)"));
            L("Engine tier range / start tier", $"{lo}..{hi} / {startTier}   (tiers 0-4: chunk {string.Join("/", new[] { 128, 256, 512, 1024, 1024 })} KB, streams 1/1/2/4/6)");
            L("Buffer capacity per chunk", (capacity >> 10) + " KB  (protocol limit " + (protoMax >> 10) + " KB)");
            L("Memory budget granted to this session", (granted >> 20) + " MB");
            L("First tuning", $"tier {t0.Tier}, chunk {t0.ChunkBytes >> 10} KB, streams {t0.Streams}, compression advice {t0.CompressionLevel}, parallel hash {t0.ParallelHash}, UI every {t0.UiMs} ms");
            L("Policy limits in the code", $"parallel chunks only for files >= {PcPolicy.MinFile >> 20} MB; small-file path <= {Net.SmallFile >> 10} KB; compression only for files >= {CzPolicy.MinFile >> 10} KB; resume for files >= {Net.ResumeMin >> 20} MB");
            lock (gate) setup = sb.ToString();
        }
        catch { }
    }

    string LinkInfo()
    {
        try
        {
            if (sock?.LocalEndPoint is not IPEndPoint le) return "unknown";
            string peer = sock.RemoteEndPoint is IPEndPoint re ? re.Address.ToString() : "?";
            string kind = "other / public address";
            if (sock.RemoteEndPoint is IPEndPoint re2 && re2.Address.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = re2.Address.GetAddressBytes();
                if (b[0] == 192 && b[1] == 168 && b[2] == 137) kind = "Windows Mobile Hotspot network (192.168.137.x)";
                else if (b[0] == 192 && b[1] == 168 || b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31) kind = "private network (router, Wi-Fi or cable)";
                else if (b[0] == 169 && b[1] == 254) kind = "link-local (direct cable between the two PCs, no router)";
                else if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) kind = "carrier-grade NAT / VPN range";
            }
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.Equals(le.Address))
                    {
                        adapterMbit = ni.Speed / 1e6;
                        return $"{ni.Name} [{ni.NetworkInterfaceType}], adapter speed {adapterMbit:0} Mbit/s, local {le.Address}, peer {peer} = {kind}";
                    }
            return $"local {le.Address}, peer {peer} = {kind}";
        }
        catch { return "unknown"; }
    }

    /// <summary>Once per measured second (from AdaptiveSession.Observe).</summary>
    internal void Sample(double bps, long wireTotal, long diskTk, long netTk, TransferTuning t)
    {
        try
        {
            var hw = Adaptive.Hw.Read(); var tcp = Adaptive.ReadTcp(sock);
            double rtt = tcp?.RttMs ?? -1, min = tcp?.MinRttMs ?? -1;
            double resent = tcp is { } x && x.BytesOut > 0 ? x.Retrans * 1460.0 / x.BytesOut * 100 : -1;
            int st = Adaptive.ActiveStreams; if (st <= 0) st = 1;
            lock (gate) { if (finished || smp.Count > 40_000) return; smp.Add(new Smp(T(), wireTotal, bps, hw.Cpu, hw.AvailRam >> 20, t.Tier, t.Streams, st, t.ChunkBytes, diskTk, netTk, rtt, min, resent)); }
        }
        catch { }
    }

    /// <summary>Every engine evaluation (about every 5 s): what it measured and what it decided.</summary>
    internal void Decision(string why, Bottleneck bn, string tech, double diskFrac, double netFrac, double med, bool congested, TransferTuning t)
    {
        try { lock (gate) { if (!finished && dec.Count < 5000) dec.Add(new Dec(T(), why, t.Tier, bn, tech, diskFrac, netFrac, med, congested, t.Streams, t.ChunkBytes, t.CompressionLevel)); } }
        catch { }
    }

    /// <summary>A file starts. mode: how it is sent (single-stream, parallel-chunks xN, compressed, phone-stream ...).</summary>
    internal void FileBegin(string name, long size, string mode)
    {
        try
        {
            lock (gate)
            {
                if (finished) return;
                if (cur != null) CloseCur(false);   // started but never finished: skipped, failed, already there, or handed over to another path
                cur = new Fil { Name = name, Size = size, Mode = mode, Start = T() };
            }
        }
        catch { }
    }

    internal void FileDone()
    {
        try
        {
            lock (gate)
            {
                if (finished) return;
                if (cur != null) { CloseCur(true); return; }
                fil.Add(new Fil { Name = "(file was not announced)", Mode = "unknown", Start = fil.Count > 0 ? fil[^1].End : 0, End = T(), Done = true });
            }
        }
        catch { }
    }

    internal void Note(string text)
    {
        try { lock (gate) { if (!finished && evt.Count < 2000) evt.Add(new Evt(T(), text)); } }
        catch { }
    }

    void CloseCur(bool done) { if (cur == null) return; cur.End = T(); cur.Done = done; fil.Add(cur); cur = null; }

    // ---------------------------------------------------------------- the report

    internal void Finish(long wireBytes, long diskTk, long netTk, double peakBps)
    {
        try
        {
            List<Smp> S; List<Dec> D; List<Fil> F; List<Evt> E; string su; double wall;
            lock (gate)
            {
                if (finished) return;
                finished = true;
                if (cur != null) CloseCur(false);
                S = smp.ToList(); D = dec.ToList(); F = fil.ToList(); E = evt.ToList(); su = setup; wall = T();
            }
            if (F.Count == 0 && wireBytes <= 0) return;   // connection that never carried anything: no report
            var res = Build(S, D, F, E, su, wall, wireBytes, diskTk, netTk, peakBps);
            Save(res.Text, res.CsvLine);
        }
        catch { }
    }

    static string Fx(double v, string f = "0.0") => v.ToString(f, CultureInfo.InvariantCulture);
    static string Mb(double bps) => Fx(bps / 1e6, "0.00");
    static string Mbit(double bps) => Fx(bps * 8 / 1e6, "0");
    static string Sz(long b) => b >= 1L << 30 ? Fx(b / (double)(1L << 30), "0.00") + " GB" : b >= 1L << 20 ? Fx(b / 1048576.0) + " MB" : b >= 1024 ? Fx(b / 1024.0) + " KB" : b + " B";
    static string Tm(double s) => s >= 3600 ? $"{(int)(s / 3600)}h {(int)(s % 3600 / 60):00}m {(int)(s % 60):00}s" : s >= 60 ? $"{(int)(s / 60)}m {(int)(s % 60):00}s" : Fx(s) + " s";
    static string Pc(double part, double whole) => whole > 0 ? Fx(100 * part / whole, "0") + "%" : "-";
    static double Pct(List<double> v, double p)
    {
        if (v.Count == 0) return 0;
        var a = v.OrderBy(x => x).ToList(); double i = (a.Count - 1) * p; int lo = (int)Math.Floor(i), hi = (int)Math.Ceiling(i);
        return a[lo] + (a[hi] - a[lo]) * (i - lo);
    }

    sealed record Built(string Text, string CsvLine);

    Built Build(List<Smp> S, List<Dec> D, List<Fil> F, List<Evt> E, string su, double wall, long wire, long diskTk, long netTk, double peakBps)
    {
        double freq = Stopwatch.Frequency;
        var bps = S.Select(x => x.Bps).ToList();
        double med = Pct(bps, .5), p90 = Pct(bps, .9), p10 = Pct(bps, .1), avg = wall > 0 ? wire / wall : 0;
        var done = F.Where(f => f.Done).ToList();
        long origBytes = done.Sum(f => f.Size);
        double sumDur = done.Sum(f => f.End - f.Start);
        double firstStart = F.Count > 0 ? F.Min(f => f.Start) : 0, lastEnd = F.Count > 0 ? F.Max(f => f.End) : 0;
        double ideal = p90 > 0 ? wire / p90 : 0, potential = Math.Max(0, wall - ideal);

        // ---- who limited the speed, second by second
        double secDisk = 0, secNet = 0, secCpu = 0, secMem = 0, secOther = 0, secAll = 0, secLowCpuMargin = 0;
        var tierSec = new double[5];
        for (int i = 1; i < S.Count; i++)
        {
            double dt = S[i].T - S[i - 1].T; if (dt <= 0) continue; secAll += dt;
            double df = (S[i].DiskTk - S[i - 1].DiskTk) / freq / dt, nf = (S[i].NetTk - S[i - 1].NetTk) / freq / dt;
            if (S[i].FreeMb > 0 && totalRamBytes > 0 && (S[i].FreeMb < 400 || S[i].FreeMb * 1048576.0 * 100 / totalRamBytes < 8)) secMem += dt;
            else if (S[i].Cpu > 85) secCpu += dt;
            else if (df > 0.4 && df > nf) secDisk += dt;
            else if (nf > 0.4) secNet += dt;
            else secOther += dt;
            if (S[i].Cpu >= 0 && S[i].Cpu < 65) secLowCpuMargin += dt;
            tierSec[Math.Clamp(S[i].Tier, 0, 4)] += dt;
        }
        double diskS = diskTk / freq, netS = netTk / freq;

        // ---- stalls and ramp-up
        double stallThr = med * 0.25; double stallSec = 0; var stallRuns = new List<string>(); int run = 0; double runStart = 0;
        for (int i = 0; i < S.Count; i++)
        {
            bool low = med > 0 && S[i].Bps < stallThr;
            if (low) { if (run == 0) runStart = S[i].T; run++; stallSec += 1; }
            if ((!low || i == S.Count - 1) && run > 0) { if (run >= 2) stallRuns.Add($"{Fx(runStart, "0")}s..{Fx(S[i].T, "0")}s ({run} s)"); run = 0; }
        }
        double ramp = -1; if (p90 > 0) { var first = S.FirstOrDefault(x => x.Bps >= 0.8 * p90); if (first != null) ramp = first.T; }

        // ---- size classes
        (string Name, long Lo, long Hi)[] classes = { ("tiny    (< 64 KB)", 0, 64L << 10), ("small   (64 KB - 1 MB)", 64L << 10, 1L << 20), ("medium  (1 - 64 MB)", 1L << 20, 64L << 20), ("large   (>= 64 MB)", 64L << 20, long.MaxValue) };
        var cls = classes.Select(c => { var l = done.Where(f => f.Size >= c.Lo && f.Size < c.Hi).ToList(); return (c.Name, Count: l.Count, Bytes: l.Sum(f => f.Size), Dur: l.Sum(f => f.End - f.Start)); }).ToList();

        // ---- TCP
        var rtts = S.Where(x => x.Rtt > 0).Select(x => x.Rtt).ToList();
        double rttMed = Pct(rtts, .5), rttP95 = Pct(rtts, .95), rttMin = S.Where(x => x.MinRtt > 0).Select(x => x.MinRtt).DefaultIfEmpty(-1).Min();
        double resentEnd = S.Count > 0 ? S[^1].ResentPct : -1;

        // ---- decisions summary
        int tierDown = D.Count(d => d.Why.StartsWith("Reducing") || d.Why.Contains("busy") || d.Why.Contains("congestion") || d.Why.Contains("Unstable"));
        int undone = D.Count(d => d.Why.Contains("did not make it faster"));
        int tierUp = D.Count(d => d.Why.StartsWith("Optimizing"));

        // =============================================================== findings (each with estimated seconds that could be saved)
        var find = new List<(double Save, string Text)>();
        if (firstStart > 2) find.Add((firstStart - 1, $"START-UP LATENCY: the first file only began after {Tm(firstStart)} (connect, handshake, file listing, folder / drive probing). Evidence: first file start = {Fx(firstStart)} s. Check: Transfer.cs connect + 'hello' phase, Adaptive.ProbeWrite (receiver writes a probe file), the size scan of the source folders, SHA / enumeration before the first byte. Idea: start sending while the list is still being built."));
        double tail = wall - lastEnd; if (F.Count > 0 && tail > 3) find.Add((tail - 1, $"TAIL LATENCY: {Tm(tail)} passed between the last file and the end of the session (final confirm, SHA-256 summary, 60 s ack wait, cleanup). Idea: confirm in parallel with the last file; do not wait for a full re-read."));
        var tiny = cls[0]; var small = cls[1];
        double smallTime = tiny.Dur + small.Dur; long smallBytes = tiny.Bytes + small.Bytes; int smallCount = tiny.Count + small.Count;
        if (smallCount >= 20 && sumDur > 0 && smallTime / sumDur > 0.2 && p90 > 0)
        {
            double idealSmall = smallBytes / p90; double save = Math.Max(0, smallTime - idealSmall);
            find.Add((save, $"MANY SMALL FILES ARE THE COST: {smallCount} files under 1 MB carry only {Sz(smallBytes)} but took {Tm(smallTime)} ({Pc(smallTime, sumDur)} of all file time), about {Fx(smallTime * 1000 / smallCount, "0.0")} ms per file, i.e. the speed is limited by per-file round trips (header message, open, hash, 'sum' message, close, rename), not by bandwidth. At the observed fast speed they would need {Tm(idealSmall)}. Idea: pack many small files into one stream / one big chunk with one header and one checksum (needs a protocol flag; keep the old path for older peers), pipeline the next file's header before the previous 'sum' is answered, avoid one fsync / rename per file, raise the small-file threshold. Estimated saving ~{Tm(save)}."));
        }
        var big = done.Where(f => f.Size >= 64L << 20).ToList();
        foreach (var f in big.OrderByDescending(z => z.Size).Take(5))
        {
            double d = f.End - f.Start, sp = d > 0 ? f.Size / d : 0;
            if (p90 > 0 && sp < 0.6 * p90 && !f.Mode.StartsWith("parallel"))
                find.Add((Math.Max(0, d - f.Size / p90), $"BIG FILE ON ONE STREAM: '{f.Name}' ({Sz(f.Size)}) ran at {Mb(sp)} MB/s in mode '{f.Mode}' while the link reached {Mb(p90)} MB/s elsewhere. Parallel chunks need >= 2 tuned streams (tier >= 2) and a peer that announced 'pc'. Check why PcPolicy / ati.Tuning.Streams did not allow it (tier was {S.OrderBy(x => Math.Abs(x.T - f.Start)).FirstOrDefault()?.Tier.ToString() ?? "?"}), or a start tier that is too low."));
        }
        if (secAll > 0 && secNet / secAll > 0.5 && avg >= 0.7 * p90) find.Add((0, $"NETWORK-BOUND: {Pc(secNet, secAll)} of the measured seconds waited mostly on the network and the average ({Mb(avg)} MB/s) is close to the best seconds ({Mb(p90)} MB/s). The software is near what this link gives; more streams or bigger chunks will not help. Link: {linkLine}. Real Wi-Fi gives roughly half of the adapter's rated speed. Ideas for the USER: cable, 5 GHz / 6 GHz Wi-Fi, same room. Compression only helps on text-like data when the link is under ~25 MB/s."));
        if (rttMed > 0 && (rttP95 > 4 * Math.Max(rttMin, 1) || resentEnd > 1))
            find.Add((0, $"UNSTABLE LINK: RTT median {Fx(rttMed)} ms, 95th percentile {Fx(rttP95)} ms, best {Fx(rttMin)} ms, resent bytes {Fx(resentEnd, "0.00")}%. Large RTT swings or resends mean queueing or radio loss (typical for Wi-Fi). The engine reacts by lowering the tier for 30 s: check in the DECISIONS section whether those falls were correct or too nervous (EvalMs 5000 / CooldownMs 30000 in AdaptiveSession)."));
        if (secAll > 0 && secDisk / secAll > 0.35) find.Add((secDisk * 0.3, $"DISK-BOUND: {Pc(secDisk, secAll)} of the seconds waited mostly on the {(role == "receive" ? "DESTINATION (writing)" : "SOURCE (reading)")} disk. Total time inside disk waits: {Tm(diskS)}. Ideas: bigger sequential writes / reads, pre-allocate the file (SetLength) before writing, FileOptions.WriteThrough off, read-ahead of 2+ chunks, do hashing on another thread (ParallelHash only from tier 3), write .part files on the same volume to avoid copies, check Windows Defender real-time scanning of the destination folder (add a test exclusion and compare)."));
        if (secAll > 0 && secCpu / secAll > 0.2) find.Add((secCpu * 0.3, $"CPU-BOUND: the whole-PC CPU was above 85% for {Pc(secCpu, secAll)} of the seconds. On a weak CPU the SHA-256 hash, AES encryption and compression compete with the UI and the network loop. Ideas: hash on a separate thread, use hardware SHA / AES (System.Security.Cryptography uses it automatically; check no managed fallback), skip compression below a measured gain, increase UiMs further, avoid per-chunk allocations."));
        if (secMem > 0) find.Add((secMem * 0.3, $"MEMORY PRESSURE for {Tm(secMem)}: free RAM fell under the engine's limit (400 MB or 8%), which forces tier reductions. If this is a 2-4 GB PC it is expected; otherwise look for other apps or for the buffers (MemBudget granted {cfgGranted >> 20} MB)."));
        if (ramp > 12 && p90 > 0) find.Add((Math.Max(0, ramp - 4), $"SLOW RAMP-UP: it took {Tm(ramp)} to reach 80% of the best speed. The engine starts at tier {cfgStart} and rises one tier at most every 5 s after TWO good windows (>= 10 s per step) and a 30 s pause after every fall. Idea: start higher when the link and the disk are known to be good (cache the last good tier per peer), or allow a two-step rise while the speed is clearly growing."));
        if (undone > 0) find.Add((0, $"{undone} tier rise(s) were undone because speed did not grow by 8%: that tier is closed for the rest of the session. If the speeds before and after look the same in the TIMELINE, the rule is right; if the speed was growing slowly (TCP window opening), the 8% test may be judged too early."));
        if (S.Count > 10 && p90 > 0 && avg < 0.5 * p90 && secNet / Math.Max(1, secAll) < 0.3 && secDisk / Math.Max(1, secAll) < 0.3)
            find.Add((wall - ideal, $"TIME GOES INTO NEITHER DISK NOR NETWORK: the average ({Mb(avg)} MB/s) is far below the best seconds ({Mb(p90)} MB/s) although disk wait ({Pc(diskS, wall)} of the time) and network wait ({Pc(netS, wall)}) are both small. The remaining time is CPU work, protocol round trips, per-file work, or idle gaps between files. Compare the FILES table (gaps between files) and the START-UP / TAIL numbers."));
        if (stallSec > 0 && stallSec / Math.Max(1, wall) > 0.05) find.Add((stallSec * 0.5, $"STALLS: {Tm(stallSec)} ({Pc(stallSec, wall)} of the time) ran below 25% of the median speed. Runs: {string.Join(", ", stallRuns.Take(8))}. Look in the TIMELINE and in DECISIONS / EVENTS at those times: a tier fall, a dead data stream, a retry round, a slow file open, or an antivirus scan."));
        if (find.Count == 0) find.Add((0, "No clear problem was found by the rules: the transfer ran close to the best speed that the link showed. Compare with the other side's report (the SENDER and the RECEIVER each write one) and with a run on a cable."));
        find = find.OrderByDescending(x => x.Save).ToList();

        // =============================================================== text
        var sb = new StringBuilder();
        void H(string t) { sb.Append('\n').Append(new string('=', 110)).Append('\n').Append(t).Append('\n').Append(new string('=', 110)).Append('\n'); }
        sb.Append("MOVE IT  -  TEMPORARY DETAILED TRANSFER REPORT  (delete this feature after tuning)\n");
        sb.Append($"Written: {DateTime.Now:yyyy-MM-dd HH:mm:ss}   Transfer started: {startLocal:yyyy-MM-dd HH:mm:ss}   Role: {role.ToUpperInvariant()}\n");

        H("0. HOW TO READ THIS REPORT (for the AI that analyses it)");
        sb.Append(
@"Goal: find what to change in Move It so that file transfers become faster, using only the facts below. Every number was measured by the app; nothing is invented.
Units: MB/s = megabytes per second (1 MB = 1,000,000 bytes). Mbit/s = MB/s x 8. 'wire' = bytes that crossed the network (smaller than the file size when compressed).
Terms:
  tier 0-4      the adaptive engine's step. It sets chunk size (128 KB .. 1 MB) and parallel streams (1,1,2,4,6). Higher tier = more speed and more CPU / RAM.
  disk wait     time the transfer loop was blocked reading (sender) or writing (receiver) the disk.   net wait = blocked on the socket.
  limiting factor of a second:  MEM (free RAM low) > CPU (>85%) > DISK (disk wait >40% and above net wait) > NET (net wait >40%) > OTHER (none of them clearly).
  p90 speed     the speed reached in the best 10% of the seconds = what this link / disks can really do. 'Ideal time' = wire bytes / p90.
  mode          single-stream = one TCP connection; parallel-chunks xN = big file (>= 64 MB) split into verified chunks on N connections; compressed = per-file compression; phone-stream = send to the Android app.
Code map: src/Transfer/Adaptive.cs (tiers, rise / fall rules, EvalMs, CooldownMs, ChunkByTier, StreamsByTier, memory budget), Transfer.cs (sender / receiver loops, per-file protocol),
          ParallelChunks.cs (big files on several streams), Compression.cs (CzPolicy.Decide), PhoneSend.cs (send to phone).
What to answer: (1) the 3 biggest reasons for lost time with the evidence line numbers of this report, (2) for each: the concrete code change, the file, and the expected seconds saved,
          (3) what to measure next. Prefer changes that keep the wire protocol compatible with older Move It versions.
");

        H("1. VERDICT");
        sb.Append($"Moved {Sz(origBytes)} of file data in {done.Count} files ({F.Count - done.Count} files started but not completed: skipped, already there, failed or re-sent by another path) in {Tm(wall)}.\n");
        sb.Append($"Wire bytes {Sz(wire)}{(origBytes > 0 && wire > 0 ? $" ({Fx(100.0 * wire / origBytes, "0")}% of the file bytes)" : "")}.   Average {Mb(avg)} MB/s ({Mbit(avg)} Mbit/s).   Median second {Mb(med)}.   Best 10% {Mb(p90)}.   Slowest 10% {Mb(p10)}.   Peak {Mb(peakBps)} MB/s.\n");
        sb.Append($"Ideal time at the best-10% speed: {Tm(ideal)}.   Time that was NOT spent moving bytes at that speed: {Tm(potential)} ({Pc(potential, wall)} of the transfer).\n");
        if (adapterMbit > 0) sb.Append($"Adapter rated speed {Fx(adapterMbit, "0")} Mbit/s; best 10% reached {Mbit(p90)} Mbit/s = {Pc(p90 * 8 / 1e6, adapterMbit)} of the rating.\n");
        sb.Append("Top findings, biggest estimated saving first:\n");
        int n = 1; foreach (var f in find.Take(3)) sb.Append($"  {n++}. (~{Tm(f.Save)}) {f.Text}\n");

        H("2. MACHINE AND SETTINGS"); sb.Append(su);

        H("3. WHERE THE TIME WENT");
        sb.Append($"  Whole session                        {Tm(wall)}\n");
        sb.Append($"  Before the first file started        {Tm(firstStart)}\n");
        sb.Append($"  Inside files (sum of file times)     {Tm(sumDur)}   ({Pc(sumDur, wall)})\n");
        sb.Append($"  After the last file ended            {Tm(Math.Max(0, wall - lastEnd))}\n");
        sb.Append($"  Waiting for the disk (sum)           {Tm(diskS)}   ({Pc(diskS, wall)} of the time; parallel streams are averaged)\n");
        sb.Append($"  Waiting for the network (sum)        {Tm(netS)}   ({Pc(netS, wall)})\n");
        sb.Append($"  Neither (CPU, hashing, protocol, UI) {Tm(Math.Max(0, wall - diskS - netS))}   ({Pc(Math.Max(0, wall - diskS - netS), wall)})\n");
        sb.Append($"  Limiting factor, seconds:  NET {Tm(secNet)} ({Pc(secNet, secAll)})   DISK {Tm(secDisk)} ({Pc(secDisk, secAll)})   CPU {Tm(secCpu)} ({Pc(secCpu, secAll)})   MEM {Tm(secMem)} ({Pc(secMem, secAll)})   OTHER {Tm(secOther)} ({Pc(secOther, secAll)})\n");
        sb.Append($"  Seconds spent at tier 0..4:          {string.Join("   ", tierSec.Select((v, i) => $"T{i}={Tm(v)}"))}\n");
        sb.Append($"  Time to reach 80% of the best speed  {(ramp >= 0 ? Tm(ramp) : "never / unknown")}\n");
        sb.Append($"  Stalls (< 25% of the median speed)   {Tm(stallSec)}   {(stallRuns.Count > 0 ? string.Join(", ", stallRuns.Take(10)) : "")}\n");
        sb.Append($"  TCP round trip: median {Fx(rttMed)} ms, 95th {Fx(rttP95)} ms, best {Fx(rttMin)} ms; resent bytes at the end {(resentEnd >= 0 ? Fx(resentEnd, "0.00") + "%" : "n/a")}\n");
        double cpuMed = Pct(S.Where(x => x.Cpu >= 0).Select(x => x.Cpu).ToList(), .5), cpuMax = S.Where(x => x.Cpu >= 0).Select(x => x.Cpu).DefaultIfEmpty(-1).Max();
        double ramMin = S.Where(x => x.FreeMb > 0).Select(x => (double)x.FreeMb).DefaultIfEmpty(-1).Min();
        sb.Append($"  Whole-PC CPU: median {Fx(cpuMed, "0")}%, max {Fx(cpuMax, "0")}%;  free RAM minimum {Fx(ramMin, "0")} MB;  seconds with CPU under 65% (spare capacity): {Tm(secLowCpuMargin)}\n");

        H("4. FILE SIZE CLASSES (completed files)");
        sb.Append("  class                      files        bytes     file time   avg per file   MB/s inside files   share of file time\n");
        foreach (var c in cls) sb.Append($"  {c.Name,-25}{c.Count,6}  {Sz(c.Bytes),11}  {Tm(c.Dur),12}  {(c.Count > 0 ? Fx(c.Dur * 1000 / c.Count, "0.0") + " ms" : "-"),12}  {(c.Dur > 0 ? Mb(c.Bytes / c.Dur) : "-"),17}   {Pc(c.Dur, sumDur),6}\n");
        if (done.Any(f => f.Size == 0 && f.Name.StartsWith("(file"))) sb.Append("  (some completed files were not announced to the report, their size is unknown and they are in no class)\n");

        H("5. DECISIONS OF THE ADAPTIVE ENGINE (about every 5 s)  rises: " + tierUp + ", falls: " + tierDown + ", rises undone: " + undone);
        sb.Append("   time  tier streams chunk comp   median  disk%  net%  congested  limiting      engine's reason / measurements\n");
        foreach (var d in D.Take(400)) sb.Append($"  {Fx(d.T, "0.0"),6}  {d.Tier,3}  {d.Streams,5}  {d.Chunk >> 10,4}K  {d.Comp,3}  {Mb(d.MedBps),7}  {Fx(d.DiskFrac * 100, "0"),4}  {Fx(d.NetFrac * 100, "0"),4}  {(d.Congested ? "yes" : "no"),9}  {d.Bn,-12}  {d.Why}  |  {d.Tech}\n");
        if (D.Count > 400) sb.Append($"  ... {D.Count - 400} more decisions not printed\n");
        if (D.Count == 0) sb.Append("  (the transfer was too short for the engine to evaluate: it needs 5 measured seconds)\n");

        H("6. TIMELINE: speed second by second (MB/s on the wire)");
        sb.Append("   time     MB/s  bar                    CPU%  freeMB  tier tuned-st live-st chunk   disk%  net%  RTTms  resent%\n");
        int group = Math.Max(1, (int)Math.Ceiling(S.Count / 150.0));
        for (int i = 0; i < S.Count; i += group)
        {
            var g = S.Skip(i).Take(group).ToList(); var last = g[^1]; var prev = i > 0 ? S[i - 1] : null;
            double gb = g.Average(x => x.Bps), cpu = g.Average(x => x.Cpu);
            double dt = prev != null ? last.T - prev.T : last.T, df = prev != null && dt > 0 ? (last.DiskTk - prev.DiskTk) / freq / dt : 0, nf = prev != null && dt > 0 ? (last.NetTk - prev.NetTk) / freq / dt : 0;
            int bar = p90 > 0 ? (int)Math.Clamp(Math.Round(gb / p90 * 20), 0, 24) : 0;
            sb.Append($"  {Fx(last.T, "0.0"),6}  {Mb(gb),7}  {new string('#', bar),-24}{Fx(cpu, "0"),4}  {last.FreeMb,6}  {last.Tier,4}  {last.TunedStreams,8} {last.Streams,7}  {last.Chunk >> 10,4}K  {Fx(df * 100, "0"),5}  {Fx(nf * 100, "0"),4}  {(last.Rtt > 0 ? Fx(last.Rtt, "0.0") : "-"),5}  {(last.ResentPct >= 0 ? Fx(last.ResentPct, "0.00") : "-"),7}\n");
        }
        if (group > 1) sb.Append($"  (each row averages {group} seconds)\n");

        H("7. FILES (in the order they were sent; times in seconds from the start of the session)");
        sb.Append("  #     start    end      sec   size        MB/s     gap-before  mode                         name\n");
        var list = F.OrderBy(f => f.Start).ToList();
        bool shortList = list.Count <= 250; double prevEnd = 0; int idx = 0;
        foreach (var f in list)
        {
            idx++; double d = f.End - f.Start; double gap = Math.Max(0, f.Start - prevEnd); prevEnd = Math.Max(prevEnd, f.End);
            if (!shortList && idx > 60 && idx <= list.Count - 40) { if (idx == 61) sb.Append($"  ... {list.Count - 100} files in the middle not printed (see size classes above and the slowest files below)\n"); continue; }
            sb.Append($"  {idx,-5}{Fx(f.Start, "0.00"),8} {Fx(f.End, "0.00"),8} {Fx(d, "0.00"),7}   {Sz(f.Size),-11}{(d > 0 && f.Size > 0 ? Mb(f.Size / d) : "-"),7}  {Fx(gap * 1000, "0"),8} ms  {f.Mode,-27}  {(f.Done ? "" : "[NOT COMPLETED] ")}{f.Name}\n");
        }
        sb.Append("\n  Slowest files of 1 MB or more (MB/s inside the file):\n");
        foreach (var f in done.Where(z => z.Size >= 1L << 20 && z.End > z.Start).OrderBy(z => z.Size / (z.End - z.Start)).Take(10)) sb.Append($"    {Mb(f.Size / (f.End - f.Start)),7} MB/s  {Sz(f.Size),-10} {Tm(f.End - f.Start),-9} {f.Mode,-24} {f.Name}\n");
        sb.Append("  Longest files by time:\n");
        foreach (var f in done.OrderByDescending(z => z.End - z.Start).Take(10)) sb.Append($"    {Tm(f.End - f.Start),-10} {Sz(f.Size),-10} {(f.End > f.Start && f.Size > 0 ? Mb(f.Size / (f.End - f.Start)) : "-"),7} MB/s  {f.Mode,-24} {f.Name}\n");
        var gaps = new List<double>(); double pe = 0; foreach (var f in list) { gaps.Add(Math.Max(0, f.Start - pe)); pe = Math.Max(pe, f.End); }
        if (gaps.Count > 1) sb.Append($"  Gaps between files (time outside any file): total {Tm(gaps.Skip(1).Sum())}, median {Fx(Pct(gaps.Skip(1).ToList(), .5) * 1000, "0.0")} ms, 95th percentile {Fx(Pct(gaps.Skip(1).ToList(), .95) * 1000, "0.0")} ms, largest {Fx(gaps.Skip(1).Max() * 1000, "0")} ms\n");

        H("8. EVENTS (stream deaths, retries and other notes from the transfer code)");
        foreach (var e in E.Take(300)) sb.Append($"  {Fx(e.T, "0.00"),8} s  {e.Text}\n");
        if (E.Count == 0) sb.Append("  none\n");

        H("9. ALL FINDINGS WITH ESTIMATED SAVING");
        n = 1; foreach (var f in find) sb.Append($"  {n++}. [~{Tm(f.Save)}] {f.Text}\n\n");

        H("10. MACHINE-READABLE SUMMARY (JSON)");
        using (var ms = new MemoryStream())
        {
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))   // written by hand: no reflection, the project uses source-generated JSON
            {
                double R(double v, int d = 2) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : Math.Round(v, d);
                w.WriteStartObject();
                w.WriteString("role", role); w.WriteString("startedLocal", startLocal.ToString("s")); w.WriteNumber("wallSec", R(wall));
                w.WriteNumber("fileBytes", origBytes); w.WriteNumber("wireBytes", wire); w.WriteNumber("filesDone", done.Count); w.WriteNumber("filesNotCompleted", F.Count - done.Count);
                w.WriteNumber("avgMBps", R(avg / 1e6, 3)); w.WriteNumber("medianMBps", R(med / 1e6, 3)); w.WriteNumber("p90MBps", R(p90 / 1e6, 3)); w.WriteNumber("peakMBps", R(peakBps / 1e6, 3));
                w.WriteNumber("idealSec", R(ideal, 1)); w.WriteNumber("notMovingBytesSec", R(potential, 1));
                w.WriteStartObject("limitingSeconds"); w.WriteNumber("net", R(secNet, 1)); w.WriteNumber("disk", R(secDisk, 1)); w.WriteNumber("cpu", R(secCpu, 1)); w.WriteNumber("mem", R(secMem, 1)); w.WriteNumber("other", R(secOther, 1)); w.WriteEndObject();
                w.WriteNumber("diskWaitSec", R(diskS, 1)); w.WriteNumber("netWaitSec", R(netS, 1)); w.WriteNumber("firstFileStartSec", R(firstStart)); w.WriteNumber("tailSec", R(Math.Max(0, wall - lastEnd)));
                w.WriteNumber("rampTo80PctSec", R(ramp, 1)); w.WriteNumber("stallSec", R(stallSec, 1));
                w.WriteStartArray("tierSeconds"); foreach (var v in tierSec) w.WriteNumberValue(R(v, 1)); w.WriteEndArray();
                w.WriteNumber("tierRises", tierUp); w.WriteNumber("tierFalls", tierDown); w.WriteNumber("risesUndone", undone);
                w.WriteNumber("rttMedianMs", R(rttMed)); w.WriteNumber("rttP95Ms", R(rttP95)); w.WriteNumber("resentPct", R(resentEnd, 3));
                w.WriteStartArray("sizeClasses");
                foreach (var c in cls) { w.WriteStartObject(); w.WriteString("name", c.Name.Trim()); w.WriteNumber("files", c.Count); w.WriteNumber("bytes", c.Bytes); w.WriteNumber("durSec", R(c.Dur)); w.WriteEndObject(); }
                w.WriteEndArray();
                w.WriteStartArray("findings");
                foreach (var fd in find) { w.WriteStartObject(); w.WriteNumber("saveSec", R(fd.Save, 1)); w.WriteString("text", fd.Text); w.WriteEndObject(); }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            sb.Append(Encoding.UTF8.GetString(ms.ToArray())).Append('\n');
        }

        string csv = string.Join(",", DateTime.Now.ToString("s"), role, Adaptive.Selected, origBytes, wire, done.Count, Fx(wall, "0.0"), Fx(avg / 1e6, "0.00"), Fx(med / 1e6, "0.00"), Fx(p90 / 1e6, "0.00"), Fx(peakBps / 1e6, "0.00"), Fx(secNet, "0"), Fx(secDisk, "0"), Fx(secCpu, "0"), Fx(secOther, "0"), Fx(firstStart, "0.0"), Fx(ideal, "0.0"));
        return new Built(sb.ToString(), csv);
    }

    // ---------------------------------------------------------------- saving

    static string Dir()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string root = string.IsNullOrEmpty(docs) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Reports") : docs;
        string d = Path.Combine(root, "MoveIt-TEMP-Transfer-Diagnostics");
        Directory.CreateDirectory(d); return d;
    }

    void Save(string text, string csv)
    {
        string dir;
        try { dir = Dir(); }
        catch { dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Reports", "TEMP-diagnostics"); Directory.CreateDirectory(dir); }
        string file = Path.Combine(dir, $"TEMP-transfer-{role}-{startLocal:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, text, new UTF8Encoding(true));
        string idx = Path.Combine(dir, "index.csv");
        if (!File.Exists(idx)) File.WriteAllText(idx, "time,role,profile,file_bytes,wire_bytes,files,wall_s,avg_MBps,median_MBps,p90_MBps,peak_MBps,net_limited_s,disk_limited_s,cpu_limited_s,other_s,first_file_start_s,ideal_s,report\n", new UTF8Encoding(true));
        File.AppendAllText(idx, csv + "," + Path.GetFileName(file) + "\n", new UTF8Encoding(false));
        LastReportPath = file;
    }

    /// <summary>The newest report file written in this run of the app (null before the first transfer ends).</summary>
    public static volatile string? LastReportPath;
}
