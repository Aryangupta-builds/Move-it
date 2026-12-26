using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MoveIt;

// ===== ADAPTIVE TRANSFER INTELLIGENCE (ATI) =====
// One central place that decides HOW a transfer runs: chunk size, parallel streams, hashing schedule, compression advice and retry behaviour.
// Every decision comes from real measurements (bytes on the wire per second, time spent waiting for the disk or the network, free RAM, CPU load,
// battery, CPU throttling, TCP round-trip time and retransmissions). No hardware model names are used and no benchmark numbers are invented.
// Changes are slow on purpose: one step at a time, at most every 5 seconds, a rise only after two good windows in a row, a fall after two bad windows
// (memory pressure falls at once), a 30 s pause after every fall, and a rise that did not make the transfer faster is undone and not tried again.

public enum PerfProfile { Adaptive = 0, Efficiency = 1, Balanced = 2, Turbo = 3 }
public enum Bottleneck { Unknown, Network, SourceDisk, DestinationDisk, Cpu, Memory }

/// <summary>UiMs = how often the transfer loops report progress to the window (200 ms normally, 500 ms on a weak or busy PC: fewer updates keep the window responsive and cost less CPU).
/// What the transfer code uses right now. Immutable: a new object is published when something changes.
/// Streams is used by the parallel-chunk transfer (ParallelChunks.cs) for big files. CompressionLevel (0 off, 1 fast, 2 balanced) is the advice for the compression engine (Compression.cs): it is the highest level the measured link speed and the free CPU allow; the final per-file decision (file type, sample ratio, estimated gain) is made by CzPolicy.Decide.</summary>
public sealed record TransferTuning(int Tier, int ChunkBytes, int Streams, int CompressionLevel, bool ParallelHash, int MaxRetries, int RetryDelayMs, int UiMs = 200);

/// <summary>A read-only picture for the UI. Speeds are bytes ON THE WIRE per second (not original-file bytes; with compression the original-data speed is reported separately in Prog.OrigSpeed).</summary>
public sealed record AtiStatus(PerfProfile Selected, PerfProfile Effective, TransferTuning Tuning, Bottleneck Bottleneck, string Explanation,
    double SpeedBps, double AverageBps, double PeakBps, int ActiveStreams, string Technical);

public static class Adaptive
{
    public const int MinChunk = 64 << 10, HardMaxStreams = 8;
    /// <summary>Largest chunk the current wire protocol accepts from this app (the receiver's buffer limit for older peers).</summary>
    public static int ProtocolMaxChunk = Net.Chunk;

    static volatile int selected;
    public static PerfProfile Selected { get => (PerfProfile)selected; set => selected = (int)value; }
    /// <summary>How often a TCP connect is tried and the pause between tries (connect only: no file data is ever sent twice because of this).</summary>
    public static (int Tries, int DelayMs) ConnectPolicy => Selected switch { PerfProfile.Efficiency => (2, 1500), PerfProfile.Turbo => (4, 700), _ => (3, 1000) };
    public static bool Manual => Selected != PerfProfile.Adaptive;

    static volatile AtiStatus? latest;
    public static AtiStatus? Latest => latest;
    internal static void Publish(AtiStatus s) => latest = s;

    static volatile int activeStreams;
    /// <summary>Data streams that really carry the current big file right now (0 when no chunked file is running; then the transfer uses its single connection). Set by the chunked sender every 200 ms from its real, not-dead connections, limited by what the engine allows.</summary>
    public static int ActiveStreams => activeStreams;
    internal static void SetActiveStreams(int n) => activeStreams = Math.Max(0, n);

    static int sessions;
    public static int ActiveSessions => Volatile.Read(ref sessions);

    public static AdaptiveSession Begin(string role, Socket? socket, string? folder, int maxChunk = 0)
    {
        Interlocked.Increment(ref sessions);
        return new AdaptiveSession(role, socket, folder, maxChunk <= 0 ? ProtocolMaxChunk : Math.Min(maxChunk, ProtocolMaxChunk));
    }
    internal static void EndSession() => Interlocked.Decrement(ref sessions);

    // Turbo.On() asks before it raises the process priority and the timer resolution: not on Efficiency mode, on battery saver, on a low battery or while the CPU is throttled.
    public static bool PriorityBoostAllowed()
    {
        if (Selected == PerfProfile.Efficiency) return false;
        var h = Hw.Read();
        return !(h.Throttled || h.Saver || h.LowBattery);
    }

    // ---------------- one memory budget for the whole process (Task 7) ----------------
    // Every running session (a send, a receive, both at once) reserves its share of the chunk buffers here, so two transfers can never each take "their own" budget and together exceed it.
    // The total is a chosen limit from the free RAM Windows reports (48 MB on a low-memory PC, else a tenth of the free RAM between 64 and 384 MB); a session always gets at least 16 MB so a transfer can still run.
    internal static class MemBudget
    {
        static readonly object gate = new(); static long reserved;
        public static long Total(HwState hw) => hw.LowRam ? 48L << 20 : Math.Clamp(hw.AvailRam / 10, 64L << 20, 384L << 20);
        public static long Reserve(long want, HwState hw)
        {
            lock (gate) { long free = Math.Max(Total(hw) - reserved, 16L << 20); long grant = Math.Min(want, free); reserved += grant; return grant; }
        }
        public static void Release(long n) { lock (gate) reserved = Math.Max(0, reserved - n); }
    }

    // ---------------- hardware and system state ----------------
    internal sealed record HwState(int Cores, long TotalRam, long AvailRam, double Cpu, BatteryInfo Bat, bool Saver, bool Throttled)
    {
        public bool LowRam => TotalRam > 0 && TotalRam <= 4500L * 1024 * 1024;
        public bool LowBattery => Bat.HasBattery && !Bat.Charging && Bat.Percent >= 0 && Bat.Percent < 30;
        public bool MemPressure => TotalRam > 0 && AvailRam > 0 && (AvailRam < 400L * 1024 * 1024 || AvailRam * 100 / TotalRam < 8);
    }

    internal static class Hw
    {
        [StructLayout(LayoutKind.Sequential)] struct MemStat { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
        [StructLayout(LayoutKind.Sequential)] struct PowerStat { public byte AC, BatteryFlag, Percent, SystemFlag; public int Life, FullLife; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStat m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStat s);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, ref byte outBuf, uint outLen);

        static readonly object gate = new();
        static HwState? cached; static long cachedAt; static long pIdle, pKernel, pUser; static bool pInit;

        public static HwState Read()
        {
            lock (gate)
            {
                long now = Environment.TickCount64;
                if (cached != null && now - cachedAt < 1500) return cached;
                int cores = Environment.ProcessorCount; long total = 0, avail = 0; double cpu = -1; bool saver = false;
                try { var m = new MemStat { Length = (uint)Marshal.SizeOf<MemStat>() }; if (GlobalMemoryStatusEx(ref m)) { total = (long)m.TotalPhys; avail = (long)m.AvailPhys; } } catch { }
                try
                {
                    if (GetSystemTimes(out var idle, out var kernel, out var user))
                    {
                        if (pInit)
                        {
                            long dIdle = idle - pIdle, dTot = (kernel - pKernel) + (user - pUser);   // kernel time includes idle time
                            if (dTot > 0) cpu = Math.Clamp(100.0 * (dTot - dIdle) / dTot, 0, 100);
                        }
                        pIdle = idle; pKernel = kernel; pUser = user; pInit = true;
                    }
                }
                catch { }
                try { if (GetSystemPowerStatus(out var p)) saver = (p.SystemFlag & 1) != 0; } catch { }
                cached = new HwState(cores, total, avail, cpu, Battery.Read(), saver, CpuThrottled(cores));
                cachedAt = now; return cached;
            }
        }

        // PROCESSOR_POWER_INFORMATION per core: Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState. A limit well below the maximum means Windows is holding the CPU back (heat, power plan, battery saver).
        static bool CpuThrottled(int cores)
        {
            try
            {
                int n = Math.Clamp(cores, 1, 256);
                Span<byte> buf = n <= 64 ? stackalloc byte[n * 24] : new byte[n * 24];   // stack for a normal PC: nothing is allocated every 1.5 s
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, ref MemoryMarshal.GetReference(buf), (uint)(n * 24)) != 0) return false;
                for (int i = 0; i < n; i++)
                {
                    uint max = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(i * 24 + 4)), limit = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(i * 24 + 12));
                    if (max > 0 && limit > 0 && limit < max * 0.8) return true;
                }
                return false;
            }
            catch { return false; }
        }
    }

    // ---------------- storage ----------------
    [StructLayout(LayoutKind.Sequential)] struct StorageQuery { public int PropertyId, QueryType; public byte Extra; }
    [StructLayout(LayoutKind.Sequential)] struct SeekPenalty { public int Version, Size; public byte Incurs; }
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref StorageQuery inBuf, int inSize, out SeekPenalty outBuf, int outSize, out int returned, IntPtr overlapped);

    static readonly Dictionary<char, bool?> ssdCache = new();

    /// <summary>true = no seek penalty (SSD / NVMe), false = a spinning disk, null = Windows does not say (network drive, some USB bridges).</summary>
    public static bool? IsSolidState(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return null;
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || !char.IsLetter(root[0])) return null;
            char letter = char.ToUpperInvariant(root[0]);
            lock (ssdCache) if (ssdCache.TryGetValue(letter, out var known)) return known;
            bool? result = null;
            using (var h = CreateFileW(@"\\.\" + letter + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (!h.IsInvalid)
                {
                    var q = new StorageQuery { PropertyId = 7, QueryType = 0 };   // StorageDeviceSeekPenaltyProperty, PropertyStandardQuery
                    if (DeviceIoControl(h, 0x002D1400, ref q, Marshal.SizeOf<StorageQuery>(), out var sp, Marshal.SizeOf<SeekPenalty>(), out int got, IntPtr.Zero) && got >= 9)
                        result = sp.Incurs == 0;
                }
            }
            lock (ssdCache) ssdCache[letter] = result;
            return result;
        }
        catch { return null; }
    }

    // Measured write speed of the receiving folder: 8 MB written with WriteThrough (so the number is the disk, not the cache), then deleted. Cached for 10 minutes per drive.
    // Never run on Efficiency mode, battery saver, a low battery or with little free space. Reading speed is not benchmarked (the system cache would make such a number untrue): it is measured while files are really read.
    static readonly Dictionary<char, (long At, double Bps)> writeCache = new();
    static readonly HashSet<char> probing = new();
    public static double DestWriteBps(string? folder)
    {
        try
        {
            var root = string.IsNullOrEmpty(folder) ? null : Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || !char.IsLetter(root[0])) return -1;
            lock (writeCache) return writeCache.TryGetValue(char.ToUpperInvariant(root[0]), out var v) ? v.Bps : -1;
        }
        catch { return -1; }
    }

    internal static void ProbeWrite(string? folder, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || Selected == PerfProfile.Efficiency) return;
            var h = Hw.Read(); if (h.Saver || h.LowBattery || h.MemPressure) return;
            var full = Path.GetFullPath(folder); var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || !char.IsLetter(root[0])) return;
            char letter = char.ToUpperInvariant(root[0]);
            lock (writeCache) { if (writeCache.TryGetValue(letter, out var c) && Environment.TickCount64 - c.At < 600_000) return; if (!probing.Add(letter)) return; }
            _ = Task.Run(() =>
            {
                string? file = null;
                try
                {
                    if (Net.FreeSpace(full) is >= 0 and < 256L << 20) return;
                    Directory.CreateDirectory(full);
                    file = Path.Combine(full, ".moveit-speed-" + Guid.NewGuid().ToString("N") + ".tmp");
                    var block = new byte[1 << 20]; Random.Shared.NextBytes(block);
                    var sw = Stopwatch.StartNew();
                    using (var fs = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, Options = FileOptions.WriteThrough | FileOptions.SequentialScan }))
                        for (int i = 0; i < 8; i++) { ct.ThrowIfCancellationRequested(); fs.Write(block, 0, block.Length); }
                    sw.Stop();
                    double bps = 8.0 * (1 << 20) / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                    lock (writeCache) writeCache[letter] = (Environment.TickCount64, bps);
                }
                catch { }
                finally { Net.TryDelete(file); lock (writeCache) probing.Remove(letter); }
            });
        }
        catch { }
    }

    // ---------------- TCP facts from Windows (SIO_TCP_INFO, Windows 10 1703 and later) ----------------
    internal readonly record struct TcpFacts(double RttMs, double MinRttMs, ulong BytesOut, uint Retrans);

    internal static TcpFacts? ReadTcp(Socket? s)
    {
        try
        {
            if (s == null) return null;
            var o = new byte[96];
            int got = s.IOControl(unchecked((int)0xD8000027), new byte[4], o);   // SIO_TCP_INFO, version 0
            if (got < 88) return null;
            uint rtt = BinaryPrimitives.ReadUInt32LittleEndian(o.AsSpan(20)), min = BinaryPrimitives.ReadUInt32LittleEndian(o.AsSpan(24));
            ulong outB = BinaryPrimitives.ReadUInt64LittleEndian(o.AsSpan(48)); uint re = BinaryPrimitives.ReadUInt32LittleEndian(o.AsSpan(68));
            if (rtt == 0 || rtt > 10_000_000 || min > rtt + 1000) return null;   // not plausible: ignore rather than guess
            return new TcpFacts(rtt / 1000.0, min / 1000.0, outB, re);
        }
        catch { return null; }
    }
}

/// <summary>A one-to-many "something changed" signal. Wait gives a task that completes at the next Pulse(); take it BEFORE checking the condition and no change is ever missed.</summary>
public sealed class WakeSignal
{
    TaskCompletionSource tcs = New();
    static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Wait => Volatile.Read(ref tcs).Task;
    public void Pulse() => Interlocked.Exchange(ref tcs, New()).TrySetResult();
}

/// <summary>One running transfer. The transfer loop calls Observe() with the bytes that really crossed the wire and reports how long it waited for the disk and for the network.
/// Tuning is read at the start of every file / chunk batch; it never changes in the middle of a chunk.</summary>
public sealed class AdaptiveSession : IDisposable
{
    static readonly int[] ChunkByTier = { 128 << 10, 256 << 10, 512 << 10, 1 << 20, 1 << 20 };
    static readonly int[] StreamsByTier = { 1, 1, 2, 4, 6 };
    const int Window = 8, EvalMs = 5000, CooldownMs = 30_000;

    readonly string role; readonly Socket? sock; readonly string? folder; readonly int protoMax; readonly bool receiving;
    readonly object gate = new();
    readonly double[] buckets = new double[Window]; int nb; double peak;
    long lastMs, lastBytes, startMs, wireBytes, lastEval, prevDisk, prevNet, prevEvalMs, cooldownUntil;
    long diskTicks, netTicks;
    int tier, ceiling, floor, badRuns, goodRuns, files; double speedBeforeRise = -1; bool rising;
    Adaptive.TcpFacts? prevTcp; Bottleneck bn = Bottleneck.Unknown; string why = "Starting"; bool disposed;
    volatile TransferTuning tuning; volatile int netCap = 4; readonly long granted;
    readonly CancellationTokenSource probeCts = new();
    readonly TransferTelemetry? tel;   // TEMPORARY diagnostics (TransferTelemetry.cs): remove together with every other "tel" line

    /// <summary>Largest chunk this session may ever use: allocate buffers of this size once, then use Tuning.ChunkBytes per chunk.</summary>
    public int Capacity { get; }
    public TransferTuning Tuning => tuning;
    /// <summary>Pulsed whenever Tuning changes (and by the chunked sender when a data stream dies). Parked workers wait on it instead of polling.</summary>
    public WakeSignal StreamsChanged { get; } = new();
    /// <summary>Highest tier the network monitor allows (0..4). It only lowers the limit of Adaptive mode, exactly like the other conservative limits in Bounds(); a profile chosen by hand ignores it.</summary>
    public void SetNetworkCap(int maxTier) => netCap = Math.Clamp(maxTier, 0, 4);
    /// <summary>Median wire speed (bytes per second) of the last measured seconds of this session; 0 until two seconds were measured.</summary>
    public double MeasuredWireBps { get { lock (gate) return nb >= 2 ? Median(Window) : 0; } }

    internal AdaptiveSession(string role, Socket? sock, string? folder, int protoMax)
    {
        this.role = role; this.sock = sock; this.folder = folder; this.protoMax = Math.Max(Adaptive.MinChunk, protoMax); receiving = role == "receive";
        var hw = Adaptive.Hw.Read();
        if (receiving) Adaptive.ProbeWrite(folder, probeCts.Token);
        granted = Adaptive.MemBudget.Reserve(hw.LowRam ? 24L << 20 : Math.Clamp(hw.AvailRam / 20, 32L << 20, 192L << 20), hw);
        var (lo, hi) = Bounds(hw);
        floor = lo; ceiling = hi;
        tier = Math.Clamp(StartTier(hw), lo, hi);
        Capacity = Math.Clamp(ChunkByTier[hi], Adaptive.MinChunk, this.protoMax);
        tuning = Build(hw, -1);
        tel = TransferTelemetry.Create(role, sock, folder); tel?.Setup(hw, lo, hi, tier, Capacity, granted, this.protoMax, tuning);   // TEMP
        startMs = Environment.TickCount64;
        PublishStatus(hw, 0);
    }

    // ---- inputs from the transfer loop (all cheap, no allocation) ----
    public void DiskWait(long ticks) { if (ticks > 0) Interlocked.Add(ref diskTicks, ticks); }
    public void NetWait(long ticks) { if (ticks > 0) Interlocked.Add(ref netTicks, ticks); }
    public void FileDone() { Interlocked.Increment(ref files); tel?.FileDone(); }   // tel = TEMP diagnostics
    /// <summary>TEMPORARY diagnostics: a file starts (name, size, how it is sent). No effect on the transfer.</summary>
    public void FileBegin(string name, long size, string mode) => tel?.FileBegin(name, size, mode);
    /// <summary>TEMPORARY diagnostics: a free-text event (a data stream died, a retry round ...).</summary>
    public void Note(string text) => tel?.Note(text);

    /// <summary>Total bytes that crossed the wire so far (skipped or already-present bytes must NOT be included).</summary>
    public void Observe(long wireTotal)
    {
        long now = Environment.TickCount64;
        lock (gate)
        {
            if (disposed) return;
            if (lastMs == 0) { lastMs = now; lastBytes = wireTotal; startMs = now; lastEval = now; prevEvalMs = now; return; }
            long dt = now - lastMs; if (dt < 1000) return;
            double bps = Math.Max(0, wireTotal - lastBytes) * 1000.0 / dt;
            lastMs = now; lastBytes = wireTotal; wireBytes = wireTotal;
            buckets[nb % Window] = bps; nb++; if (bps > peak) peak = bps;
            tel?.Sample(bps, wireTotal, Interlocked.Read(ref diskTicks), Interlocked.Read(ref netTicks), tuning);   // TEMP
            if (nb >= 5 && now - lastEval >= EvalMs) Evaluate(now);
        }
    }

    double Median(int take)
    {
        int n = Math.Min(Math.Min(nb, take), Window); if (n == 0) return 0;
        Span<double> a = stackalloc double[Window]; a = a.Slice(0, n);   // at most 8 values: on the stack, no allocation per evaluation
        for (int i = 0; i < n; i++) a[i] = buckets[(nb - 1 - i) % Window];
        a.Sort(); return n % 2 == 1 ? a[n / 2] : (a[n / 2 - 1] + a[n / 2]) / 2;
    }

    double Cv()
    {
        int n = Math.Min(nb, Window); if (n < 4) return 0;
        double mean = 0; for (int i = 0; i < n; i++) mean += buckets[i]; mean /= n;
        if (mean < 1) return 0;
        double v = 0; for (int i = 0; i < n; i++) v += (buckets[i] - mean) * (buckets[i] - mean);
        return Math.Sqrt(v / n) / mean;
    }

    (int lo, int hi) Bounds(Adaptive.HwState hw)
    {
        var p = Adaptive.Selected; int lo, hi;
        switch (p) { case PerfProfile.Efficiency: lo = 0; hi = 1; break; case PerfProfile.Balanced: lo = 1; hi = 2; break; case PerfProfile.Turbo: lo = 2; hi = 4; break; default: lo = 0; hi = 4; break; }
        if (hw.Throttled) hi = Math.Min(hi, 2);   // a CPU Windows is holding back is never pushed further, whatever the profile says
        if (!Adaptive.Manual)
        {
            bool? ssd = Adaptive.IsSolidState(folder);   // the receiving folder, or the drive of the first file when sending
            if (hw.LowRam || hw.Cores <= 2) hi = Math.Min(hi, 1);
            if (ssd == false) hi = Math.Min(hi, 2);
            if (hw.LowBattery || hw.Saver) hi = Math.Min(hi, 1);
            if (Adaptive.ActiveSessions > 1) hi = Math.Min(hi, 2);
            double w = Adaptive.DestWriteBps(folder); if (receiving && w > 0 && w < 40e6) hi = Math.Min(hi, 2);
            hi = Math.Min(hi, netCap);   // route speed and link stability (NetMonitor): more streams cannot help a slow or unstable link
        }
        return (Math.Min(lo, hi), hi);
    }

    int StartTier(Adaptive.HwState hw)
    {
        switch (Adaptive.Selected)
        {
            case PerfProfile.Efficiency: return 0;
            case PerfProfile.Balanced: return 2;
            case PerfProfile.Turbo: return 3;
        }
        if (hw.LowRam || hw.Cores <= 2) return 0;
        bool? ssd = Adaptive.IsSolidState(folder);
        if (ssd == false || hw.LowBattery) return 1;
        if (hw.Cores >= 8 && hw.TotalRam >= 12L << 30 && ssd == true) return 3;
        return 2;
    }

    TransferTuning Build(Adaptive.HwState hw, double medianBps)
    {
        int chunk = Math.Min(ChunkByTier[tier], Capacity);
        // strict memory budget: every stream holds two chunks (one being filled, one being used)
        long budget = granted;   // this session's share of the process-wide memory budget
        int streams = Math.Min(StreamsByTier[tier], Math.Min(Math.Max(1, hw.Cores), Adaptive.HardMaxStreams));
        if (Adaptive.Selected != PerfProfile.Turbo && Adaptive.IsSolidState(folder) == false) streams = Math.Min(streams, 2);   // many writers (or many readers of different offsets) on a spinning disk only add head movement
        while (streams > 1 && streams * 2L * chunk > budget) streams--;
        while (chunk > Adaptive.MinChunk && streams * 2L * chunk > budget) chunk >>= 1;
        bool parHash = tier >= 3 && hw.Cores >= 4 && (hw.Cpu < 0 || hw.Cpu < 70);
        // compression advice: only when the link is slow enough that spare CPU can pay for it; never on Efficiency mode (it saves CPU and battery)
        int comp = 0;
        bool cpuFree = hw.Cpu >= 0 && hw.Cpu < 50 && !hw.LowBattery && !hw.Saver && !hw.Throttled;
        if (medianBps > 0 && cpuFree && Adaptive.Selected != PerfProfile.Efficiency) comp = medianBps < 5e6 ? 2 : medianBps < 25e6 ? 1 : 0;
        int retries = Adaptive.Selected switch { PerfProfile.Efficiency => 2, PerfProfile.Turbo => 4, _ => 3 };
        int delay = Adaptive.Selected switch { PerfProfile.Efficiency => 1500, PerfProfile.Turbo => 700, _ => 1000 };
        int ui = hw.LowRam || hw.Cores <= 2 || hw.Cpu >= 80 || tier <= 1 ? 500 : 200;   // fewer window updates on a weak or busy PC
        return new TransferTuning(tier, chunk, Math.Max(1, streams), comp, parHash, retries, delay, ui);
    }

    void Evaluate(long now)
    {
        var hw = Adaptive.Hw.Read();
        double elapsedMs = Math.Max(1, now - prevEvalMs);
        long d = Interlocked.Read(ref diskTicks), n = Interlocked.Read(ref netTicks);
        double diskFrac = (d - prevDisk) * 1000.0 / Stopwatch.Frequency / elapsedMs, netFrac = (n - prevNet) * 1000.0 / Stopwatch.Frequency / elapsedMs;
        prevDisk = d; prevNet = n; prevEvalMs = now; lastEval = now;
        double med = Median(Window), cv = Cv();

        // network facts from Windows: queueing delay (RTT far above its minimum) and retransmitted share of the bytes sent
        bool congested = false; string tech = "";
        var t = Adaptive.ReadTcp(sock);
        if (t is { } cur)
        {
            double ratio = 0;
            if (prevTcp is { } p0 && cur.BytesOut > p0.BytesOut) ratio = (double)(cur.Retrans - Math.Min(cur.Retrans, p0.Retrans)) * 1460 / (cur.BytesOut - p0.BytesOut);
            congested = ratio > 0.02 || (cur.RttMs > 20 && cur.MinRttMs > 0 && cur.RttMs > 3 * cur.MinRttMs);
            tech = $"RTT {cur.RttMs:0.#} ms (best {cur.MinRttMs:0.#} ms), resent {ratio * 100:0.0}%";
            prevTcp = cur;
        }

        // 1) was the last rise worth it? A rise that gave less than 8% more speed is undone and that tier is closed for this session.
        if (rising)
        {
            rising = false;
            if (speedBeforeRise > 0 && med < speedBeforeRise * 1.08 && tier > floor) { ceiling = Math.Min(ceiling, tier - 1); tier--; why = "Higher settings did not make it faster, going back"; goodRuns = 0; Apply(hw, med, tech, diskFrac, netFrac, congested); return; }
        }

        // 2) bottleneck, only when the evidence is clear
        Bottleneck b = Bottleneck.Unknown;
        if (hw.MemPressure) b = Bottleneck.Memory;
        else if (hw.Cpu > 85) b = Bottleneck.Cpu;
        else if (diskFrac > 0.4 && diskFrac > netFrac) b = receiving ? Bottleneck.DestinationDisk : Bottleneck.SourceDisk;
        else if (congested || netFrac > 0.4) b = Bottleneck.Network;
        bn = b;

        // 3) fall fast, rise slowly
        bool immediate = hw.MemPressure;
        bool bad = immediate || hw.Cpu > 88 || congested || cv > 0.6 || hw.Throttled && tier > 2;
        var (lo, hi) = Bounds(hw); floor = lo; ceiling = Math.Min(ceiling, hi);
        if (tier > hi) { tier = hi; why = "Conservative settings for this PC right now"; Apply(hw, med, tech, diskFrac, netFrac, congested); return; }
        if (bad)
        {
            goodRuns = 0; badRuns++;
            if ((immediate || badRuns >= 2) && tier > floor)
            {
                tier--; badRuns = 0; cooldownUntil = now + CooldownMs;
                why = immediate ? "Reducing memory consumption" : hw.Cpu > 88 ? "The CPU is busy, using lighter settings" : congested ? "Network congestion detected" : "Unstable speed, using steadier settings";
            }
        }
        else
        {
            badRuns = 0;
            bool headroom = (hw.Cpu < 0 || hw.Cpu < 65) && diskFrac < 0.25 && netFrac > 0.4 && now >= cooldownUntil && tier < Math.Min(hi, ceiling);
            if (headroom && ++goodRuns >= 2)
            {
                goodRuns = 0; speedBeforeRise = med; rising = true; tier++;
                why = "Optimizing network usage";
            }
            else if (!headroom) { goodRuns = 0; if (b == Bottleneck.DestinationDisk || b == Bottleneck.SourceDisk) why = "Storage is limiting transfer speed"; else if (b == Bottleneck.Network) why = "Network is the limit, settings are already suitable"; else why = tier <= 1 ? "Using low-memory settings" : "Balanced settings for this PC"; }
        }
        Apply(hw, med, tech, diskFrac, netFrac, congested);
    }

    void Apply(Adaptive.HwState hw, double med, string tech, double diskFrac, double netFrac, bool congested)
    {
        tuning = Build(hw, med);
        tel?.Decision(why, bn, tech, diskFrac, netFrac, med, congested, tuning);   // TEMP
        StreamsChanged.Pulse();   // parked sender workers wake at once instead of polling
        string cpu = hw.Cpu >= 0 ? $"CPU {hw.Cpu:0}%" : "CPU n/a";
        string t2 = $"{cpu}, free RAM {hw.AvailRam >> 20} MB, waiting on disk {diskFrac * 100:0}% / on network {netFrac * 100:0}%" + (tech.Length > 0 ? ", " + tech : "") + (hw.Throttled ? ", CPU held back by Windows" : "") + (hw.Saver ? ", battery saver on" : "");
        PublishStatus(hw, med, t2);
    }

    void PublishStatus(Adaptive.HwState hw, double med, string? tech = null)
    {
        double avg = lastMs > startMs ? wireBytes * 1000.0 / Math.Max(1, lastMs - startMs) : 0;
        var eff = Adaptive.Selected != PerfProfile.Adaptive ? Adaptive.Selected : tier <= 1 ? PerfProfile.Efficiency : tier == 2 ? PerfProfile.Balanced : PerfProfile.Turbo;
        Adaptive.Publish(new AtiStatus(Adaptive.Selected, eff, tuning, bn, why, med, avg, peak, tuning.Streams, tech ?? ""));
    }

    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        try { probeCts.Cancel(); probeCts.Dispose(); } catch { }
        tel?.Finish(wireBytes, Interlocked.Read(ref diskTicks), Interlocked.Read(ref netTicks), peak);   // TEMP: writes the detailed report
        Adaptive.MemBudget.Release(granted);
        Adaptive.EndSession();
    }
}
