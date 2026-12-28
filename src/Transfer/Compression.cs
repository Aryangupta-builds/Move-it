using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MoveIt;

// ===== INTELLIGENT COMPRESSION (Task 5), protocol extension "cz" version 1 =====
// Wire format of a compressed file (only after BOTH sides announced "cz":1): message {t:"zfile", path, size[, mt, rs]}, then frames [4-byte L][payload of L bytes],
// L = -1 sender cancel, L = -2 sender drops this file (same as a normal file), then {t:"sum", sha256 of the ORIGINAL data}.
// payload = [kind 1 byte][raw length 4 bytes big endian][body]. kind 0 = stored (body = raw bytes), kind 1 = Brotli block (independent of every other block).
// Offsets (resume) are counted in ORIGINAL bytes; every block is independent, so a resumed file simply starts a new block at the offset.
// The frame format of "cz":1 never changes. The chunked transfer (ParallelChunks.cs) uses its own per-chunk flag, negotiated separately as "pcz":1.
// Handshake reply of a receiver that was asked for "cz": optional "czl" = the highest compression level (0..3) this receiver wants right now (0 = send nothing compressed). Absent = no limit.

public enum CzMode { Auto = 0, Off = 1, Fast = 2, Balanced = 3, Strong = 4 }

/// <summary>Use = compress this file. Gate != null: the real wire speed is not known yet; the file starts with stored blocks and the gate picks the level (or "none") after a short real measurement.</summary>
public sealed record CzDecision(bool Use, int Level, double Ratio, string Reason, CzGate? Gate = null);

public sealed class CzDataException : Exception { public CzDataException(string m) : base(m) { } }

public static class CzPolicy
{
    /// <summary>User choice. Auto = the engine decides per file from measurements.</summary>
    public static volatile CzMode Mode = CzMode.Auto;
    public const long MinFile = 64L << 10;          // smaller files are never compressed (policy limit, not a benchmark)
    public const long ProbeMinFile = 8L << 20;      // only a file this big is worth a short measurement phase before the decision (policy limit)
    public const double MinSaving = 0.10;           // estimated saving below 10% = not worth the CPU
    public const double MinGain = 1.25;             // the whole pipeline must be estimated at least 25% faster
    const int SamplePiece = 32 << 10;

    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".avif", ".jp2", ".mp4", ".m4v", ".mkv", ".mov", ".webm", ".wmv", ".flv", ".mp3", ".aac", ".m4a", ".ogg", ".opus", ".flac", ".wma",
      ".zip", ".rar", ".7z", ".gz", ".bz2", ".xz", ".zst", ".lz4", ".cab", ".msi", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".epub", ".jar", ".apk", ".aab", ".woff", ".woff2", ".dmg",
      ".pdf", ".jxl", ".mpg", ".mpeg", ".3gp", ".avi", ".ogv", ".m2ts", ".tgz", ".tbz2", ".txz", ".lzma", ".br", ".vsix", ".nupkg", ".whl", ".crx", ".xpi", ".msix", ".appx", ".msixbundle", ".appxbundle", ".ipa" };   // already compressed inside
    static readonly HashSet<string> Likely = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".log", ".html", ".htm", ".css", ".js", ".ts", ".md", ".ini", ".cfg", ".conf", ".yaml", ".yml", ".sql", ".svg", ".rtf", ".srt", ".vtt",
      ".cs", ".cpp", ".c", ".h", ".hpp", ".py", ".java", ".kt", ".xaml", ".resx", ".csproj", ".sln", ".bat", ".ps1", ".reg", ".vcf", ".ics", ".eml", ".bmp", ".wav" };

    public static bool IsSkipExt(string path) => Skip.Contains(Path.GetExtension(path));
    public static bool IsLikelyExt(string path) => Likely.Contains(Path.GetExtension(path));

    /// <summary>Brotli quality for a level: 1 Fast, 2 Balanced, 3 Strong (chosen values, not measured ones).</summary>
    public static int Quality(int level) => level switch { 1 => 1, 2 => 4, _ => 6 };

    /// <summary>Receiver side: the highest compression level this PC wants to be sent right now (0 = none). Decided from what Windows reports at the start of the transfer
    /// (CPU load, battery, battery saver, CPU held back, free RAM, the chosen performance profile); the thresholds are chosen limits, not benchmarks. The sender only sees this number.</summary>
    public static int ReceiverAdvice()
    {
        try
        {
            var hw = Adaptive.Hw.Read();
            if (Adaptive.Selected == PerfProfile.Efficiency || hw.LowBattery || hw.Saver || hw.Throttled || hw.MemPressure || hw.Cpu >= 80) return 0;
            if (hw.Cpu >= 55 || hw.LowRam) return 1;
            return 3;
        }
        catch { return 1; }
    }

    // magic bytes of formats that are already compressed (used for files with an unknown extension)
    static bool LooksCompressed(ReadOnlySpan<byte> h)
    {
        if (h.Length < 4) return false;
        if (h[0] == 0x50 && h[1] == 0x4B) return true;                                 // zip family
        if (h[0] == 0x1F && h[1] == 0x8B) return true;                                 // gzip
        if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return true;                 // jpeg
        if (h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47) return true; // png
        if (h[0] == 0x37 && h[1] == 0x7A && h[2] == 0xBC && h[3] == 0xAF) return true; // 7z
        if (h[0] == 0x52 && h[1] == 0x61 && h[2] == 0x72 && h[3] == 0x21) return true; // rar
        if (h[0] == 0x28 && h[1] == 0xB5 && h[2] == 0x2F && h[3] == 0xFD) return true; // zstd
        if (h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return true; // matroska / webm
        if (h.Length >= 8 && h[4] == 0x66 && h[5] == 0x74 && h[6] == 0x79 && h[7] == 0x70) return true; // mp4 family ("ftyp")
        return false;
    }

    /// <summary>Compresses up to three 32 KB pieces of the file (start, middle, end) and checks that each one decompresses back to the same bytes.
    /// Returns the measured ratio (compressed / original) and the measured compress speed of this PC right now (original bytes per second). Blocking: call it from a worker thread.</summary>
    public static bool Sample(string path, long len, int level, out double ratio, out double encBps, out bool looksCompressed)
    {
        ratio = 1; encBps = 0; looksCompressed = false;
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.RandomAccess);
            int pieces = len < (256 << 10) ? 1 : 3;
            int maxDst = BrotliEncoder.GetMaxCompressedLength(SamplePiece);
            var pool = System.Buffers.ArrayPool<byte>.Shared;
            var src = pool.Rent(SamplePiece); var dst = pool.Rent(maxDst); var back = pool.Rent(SamplePiece);
            try
            {
                long raw = 0, comp = 0, ticks = 0; int q = Quality(level);
                for (int i = 0; i < pieces; i++)
                {
                    long at = pieces == 1 ? 0 : i == 0 ? 0 : i == 1 ? Math.Max(0, (len - SamplePiece) / 2) : Math.Max(0, len - SamplePiece);
                    int want = (int)Math.Min(SamplePiece, len - at), got = 0;
                    while (got < want) { int r = RandomAccess.Read(h, src.AsSpan(got, want - got), at + got); if (r == 0) break; got += r; }
                    if (got != want || got == 0) return false;
                    if (i == 0 && LooksCompressed(src.AsSpan(0, got))) { looksCompressed = true; return true; }
                    long t0 = Stopwatch.GetTimestamp();
                    if (!BrotliEncoder.TryCompress(src.AsSpan(0, got), dst.AsSpan(0, maxDst), out int w, q, 20)) return false;
                    ticks += Stopwatch.GetTimestamp() - t0;
                    if (!BrotliDecoder.TryDecompress(dst.AsSpan(0, w), back.AsSpan(0, SamplePiece), out int bw) || bw != got || !back.AsSpan(0, got).SequenceEqual(src.AsSpan(0, got))) return false;   // decompression validation of the sample
                    raw += got; comp += w;
                }
                if (raw == 0) return false;
                ratio = (double)comp / raw; encBps = raw / Math.Max(ticks / (double)Stopwatch.Frequency, 1e-6);
                return true;
            }
            finally { pool.Return(src); pool.Return(dst); pool.Return(back); }
        }
        catch { return false; }
    }

    // the estimate used by both the immediate decision and the gate: the pipeline is the slower of "compress" and "send the smaller data"
    static bool Pays(double ratio, double enc, double wireBps) => ratio <= 1 - MinSaving && Math.Min(enc, wireBps / Math.Max(ratio, 0.01)) >= wireBps * MinGain;

    /// <summary>The file-level decision (made once per file, never changed in the middle of it, except by the gate described below).
    /// adviceLevel = Adaptive's Tuning.CompressionLevel (0 = the measured link is fast or the CPU is busy). measuredWireBps = real bytes per second on the wire in this transfer, 0 = nothing measured yet.
    /// peerMaxLevel = the receiver's "czl" (3 when it said nothing). No adapter speed and no assumed speed is used: a negotiated link speed is not a measurement.
    /// When nothing is measured (Auto mode): a small file is simply sent as it is; a big file (>= 8 MB) that looks compressible gets a gate: it starts with stored blocks, the real wire speed is measured for a short time
    /// while they go out, and only then does the gate choose a level or "no compression". Blocking (reads the file sample): call it from a worker thread.</summary>
    public static CzDecision Decide(string path, long len, int adviceLevel, double measuredWireBps, bool cpuFree, bool efficiency, bool storageLimits, int peerMaxLevel)
    {
        var mode = Mode;
        if (mode == CzMode.Off) return new(false, 0, 1, "Compression is off");
        if (len < MinFile) return new(false, 0, 1, "File too small");
        if (IsSkipExt(path)) return new(false, 0, 1, "Already compressed format");
        if (peerMaxLevel <= 0) return new(false, 0, 1, "The other laptop asked for no compressed files right now");
        bool manual = mode != CzMode.Auto;
        int level = manual ? (int)mode - 1 : adviceLevel;                 // Fast 1, Balanced 2, Strong 3
        if (!manual)
        {
            if (efficiency) return new(false, 0, 1, "Efficiency mode saves CPU and battery");
            if (!cpuFree) return new(false, 0, 1, "CPU is busy, battery saver, low battery or CPU held back");
            if (storageLimits) return new(false, 0, 1, "Storage is the limit, compression would not help");
            if (measuredWireBps > 0 && level == 0) return new(false, 0, 1, "The link is fast, compression would not help");
        }
        bool unmeasured = !manual && measuredWireBps <= 0;
        if (unmeasured && len < ProbeMinFile) return new(false, 0, 1, "Link speed not measured yet, this file is sent as it is");
        if (!unmeasured)
        {
            level = Math.Min(Math.Max(level, 1), peerMaxLevel);
            if (!Sample(path, len, level, out double ratio, out double enc, out bool packed)) return new(false, 0, 1, "Sample could not be checked");
            if (packed) return new(false, 0, 1, "Content is already compressed");
            if (ratio > 1 - MinSaving) return new(false, 0, ratio, "Sample did not shrink enough");
            if (!manual && !Pays(ratio, enc, measuredWireBps)) return new(false, 0, ratio, "Estimated gain is too small for this CPU and link");
            return new(true, level, ratio, $"Compressing (sample saves about {(1 - ratio) * 100:0}%)");
        }

        // nothing measured yet and the file is big: sample at the two levels the gate may choose from, then let the gate decide from the real wire speed
        double r1 = 1, e1 = 0, r2 = 1, e2 = 0; bool p1 = false, p2 = false;
        if (!Sample(path, len, 1, out r1, out e1, out p1)) return new(false, 0, 1, "Sample could not be checked");
        if (p1) return new(false, 0, 1, "Content is already compressed");
        bool ok1 = true, ok2 = Math.Min(2, peerMaxLevel) >= 2 && Sample(path, len, 2, out r2, out e2, out p2) && !p2;
        double best = ok2 ? Math.Min(r1, r2) : r1;
        if (best > 1 - MinSaving) return new(false, 0, best, "Sample did not shrink enough");
        var gate = new CzGate(bps =>
        {
            if (bps <= 0) return (0, "No wire speed could be measured, sent as it is");
            int want = Math.Min(bps < 5e6 ? 2 : bps < 25e6 ? 1 : 0, peerMaxLevel);
            if (want == 0) return (0, $"The link is fast ({bps / 1e6:0} MB/s measured), compression would not help");
            if (want >= 2 && ok2 && Pays(r2, e2, bps)) return (2, $"Compressing (link measured at {bps / 1e6:0.0} MB/s, sample saves about {(1 - r2) * 100:0}%)");
            if (ok1 && Pays(r1, e1, bps)) return (1, $"Compressing (link measured at {bps / 1e6:0.0} MB/s, sample saves about {(1 - r1) * 100:0}%)");
            return (0, "Estimated gain is too small for this CPU and link");
        });
        return new(true, 0, best, "Measuring the real link speed first (the first blocks are sent as they are)", gate);
    }
}

/// <summary>Measures the real wire speed of THIS file's own first blocks (they are sent stored while it measures) and then picks the compression level once: the decision of a file never changes after that.
/// Feed() gets the total number of frame bytes that were completely written so far. The first `Warm` bytes are ignored (they only fill the TCP send buffers); the speed is the rate of the following
/// half second. A very slow link (less than `Warm` bytes in 3 s) uses the whole phase, which can only OVERSTATE the speed, so the decision then leans towards "do not compress".</summary>
public sealed class CzGate
{
    readonly Func<double, (int Level, string Reason)> resolve; readonly object gate = new();
    long t0, tA, bA; volatile int level; volatile bool decided;
    public long Warm { get; set; } = 4L << 20;
    public int Level => level;
    public bool Decided => decided;
    public double MeasuredBps { get; private set; }
    public string Reason { get; private set; } = "";
    public CzGate(Func<double, (int Level, string Reason)> resolve) { this.resolve = resolve; }

    /// <summary>true = the decision was made by this call.</summary>
    public bool Feed(long wireBytes)
    {
        lock (gate)
        {
            if (decided) return false;
            long now = Stopwatch.GetTimestamp(); if (t0 == 0) t0 = now;
            if (tA == 0 && wireBytes >= Warm) { tA = now; bA = wireBytes; return false; }
            if (tA != 0)
            {
                double w = (now - tA) / (double)Stopwatch.Frequency;
                if (w >= 0.5 && wireBytes - bA >= (256 << 10)) return Finish((wireBytes - bA) / w);
            }
            double since = (now - t0) / (double)Stopwatch.Frequency;
            if (since >= 3.0 && wireBytes > 0) return Finish(wireBytes / since);
            return false;
        }
    }

    bool Finish(double bps)
    {
        MeasuredBps = bps; var (l, r) = resolve(bps); Reason = r; level = l; decided = true; return true;
    }
}

/// <summary>Sender-side sampling check of the compressor: decompresses a compressed block again and compares it with the original bytes. The first compressed block is always checked, then every 16th
/// (every 64th when the CPU is busy or in Efficiency mode), and never more than about 6% (3% in light mode) of the elapsed time is spent on it. One verifier per worker; not thread safe.</summary>
public sealed class CzVerifier
{
    readonly int every; readonly int pct; readonly byte[] scratch; readonly long t0 = Stopwatch.GetTimestamp(); int n; long ticks;
    public bool Failed { get; private set; }
    public int Checks { get; private set; }
    public double CpuSeconds => ticks / (double)Stopwatch.Frequency;
    public CzVerifier(int cap, bool light) { every = light ? 64 : 16; pct = light ? 3 : 6; scratch = new byte[Math.Max(cap, 1)]; }

    /// <summary>true = fine (or not sampled), false = the compressed body did not decompress to the same bytes: the caller must send this block stored and everything after it too.</summary>
    public bool Check(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> body)
    {
        if (Failed) return false;
        bool first = Checks == 0;
        if (!first)
        {
            if (n++ % every != 0) return true;
            if (ticks * 100 > (Stopwatch.GetTimestamp() - t0) * pct) return true;   // over the CPU budget: skip this sample
        }
        long t = Stopwatch.GetTimestamp();
        bool ok = raw.Length <= scratch.Length && BrotliDecoder.TryDecompress(body, scratch.AsSpan(0, raw.Length), out int got) && got == raw.Length && scratch.AsSpan(0, raw.Length).SequenceEqual(raw);
        ticks += Stopwatch.GetTimestamp() - t; Checks++;
        if (!ok) Failed = true;
        return ok;
    }
}

/// <summary>One compressed block frame: [4-byte L][kind][raw length][body]. Compression happens on plaintext, before SecureStream encrypts the record.</summary>
public static class CzFrame
{
    public const int Overhead = 5;            // kind + raw length (inside L)
    public const int Head = 4 + Overhead;     // bytes before the body in a frame buffer
    public const byte Stored = 0, Brotli = 1;

    /// <summary>frame[Head..] must be able to hold raw.Length bytes. Writes the complete frame (with its 4-byte length) and returns its size. A block that does not shrink by at least 1/16 is sent stored.</summary>
    public static int Encode(ReadOnlySpan<byte> raw, byte[] frame, int level)
    {
        int limit = raw.Length - raw.Length / 16, w = 0; byte kind = Stored;
        if (level > 0 && limit > 0 && BrotliEncoder.TryCompress(raw, frame.AsSpan(Head, limit), out w, CzPolicy.Quality(level), 20) && w < limit) kind = Brotli;
        if (kind == Stored) { raw.CopyTo(frame.AsSpan(Head)); w = raw.Length; }
        BinaryPrimitives.WriteInt32BigEndian(frame, Overhead + w); frame[4] = kind; BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(5), raw.Length);
        return Head + w;
    }

    /// <summary>Receiver: checks and decodes one payload (without the 4-byte length) into dst. Returns the raw length. Every damaged, short, oversized or inconsistent frame throws CzDataException:
    /// the output can never be longer than dst or than the bytes still expected (left), so a bad stream cannot grow a file.</summary>
    public static int Decode(ReadOnlySpan<byte> payload, byte[] dst, long left)
    {
        if (payload.Length < Overhead) throw new CzDataException("A compressed block was too short");
        byte kind = payload[0]; int rawLen = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(1, 4)); var body = payload[Overhead..];
        if (rawLen <= 0 || rawLen > dst.Length || rawLen > left) throw new CzDataException("A compressed block announced a wrong size");
        if (kind == Stored) { if (body.Length != rawLen) throw new CzDataException("A stored block had the wrong length"); body.CopyTo(dst); return rawLen; }
        if (kind != Brotli) throw new CzDataException("An unknown compression type was used");
        if (!BrotliDecoder.TryDecompress(body, dst.AsSpan(0, rawLen), out int got) || got != rawLen) throw new CzDataException("A compressed block could not be decompressed");
        return rawLen;
    }
}

/// <summary>Sent = original bytes sent since the offset, Wire = frame bytes written. Verified = how many compressed blocks were decompressed again and compared; VerifyFailed = one did not match (the rest of the file went out stored);
/// VerifySeconds = CPU time of those checks.</summary>
public sealed record CzBodyResult(bool Abandoned, long Sent, long Wire, int Verified = 0, bool VerifyFailed = false, double VerifySeconds = 0);

/// <summary>Sender side of one compressed file body. The caller already sent {t:"zfile"...}, got the receiver's offset and hashed the first `off` bytes; f is positioned at `off`.
/// Pipeline: while block N-1 is on its way to the network, block N is compressed (and, sampled, checked) and block N+1 is read from the disk; the hash of the ORIGINAL block runs while its frame is being written.
/// Every buffer is allocated once (two raw, two frame buffers of at most `cap` bytes). progress(originalBytesSentSinceOff, wireBytesSentSinceOff).
/// dec.Gate != null: the blocks go out stored until the gate has measured the real wire speed and chose a level.</summary>
public static class CzTx
{
    public static async Task<CzBodyResult> SendBody(Stream s, FileStream f, long len, long off, IncrementalHash hash, CzDecision dec, Func<int> chunkNow, int cap,
        AdaptiveSession ati, bool lightVerify, Action<long, long> progress, CancellationToken ct)
    {
        var raw = new[] { new byte[cap], new byte[cap] }; var frm = new[] { new byte[CzFrame.Head + cap], new byte[CzFrame.Head + cap] };
        int Blk() => Math.Max(1, Math.Min(chunkNow(), cap) - CzFrame.Overhead);   // a frame (kind + length + body) never exceeds the agreed chunk size
        var gate = dec.Gate; int lvl = gate == null ? dec.Level : gate.Decided ? gate.Level : 0;
        var ver = new CzVerifier(cap, lightVerify);
        long sent = 0, wire = 0, pos = off; int cur = 0, storedRun = 0, tick = 0, pendingLen = 0;
        Task<int> rd = pos < len ? ReadAt(f, raw[0], (int)Math.Min(Blk(), len - pos), ct) : Task.FromResult(0);
        Task pw = Task.CompletedTask;
        try
        {
            while (pos < len)
            {
                ct.ThrowIfCancellationRequested();   // only between blocks; the write of the previous block is awaited in the finally below
                long t0 = Stopwatch.GetTimestamp(); int r = await rd; ati.DiskWait(Stopwatch.GetTimestamp() - t0);
                if (r == 0)   // the file got shorter while sending: the receiver drops it (same -2 marker as a normal file)
                {
                    await pw; wire += pendingLen; pendingLen = 0;
                    var m = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(m, -2); await s.WriteAsync(m, CancellationToken.None);
                    return new(true, sent, wire, ver.Checks, ver.Failed, ver.CpuSeconds);
                }
                bool tryIt = lvl > 0 && (storedRun < 4 || ++tick % 8 == 0);   // after 4 stored blocks in a row only every 8th block is tried again
                int fl = CzFrame.Encode(raw[cur].AsSpan(0, r), frm[cur], tryIt ? lvl : 0);
                if (frm[cur][4] == CzFrame.Brotli && !ver.Check(raw[cur].AsSpan(0, r), frm[cur].AsSpan(CzFrame.Head, fl - CzFrame.Head)))
                {
                    lvl = 0; fl = CzFrame.Encode(raw[cur].AsSpan(0, r), frm[cur], 0);   // the compressor did not give the same bytes back: this block and all later ones go out stored
                }
                if (frm[cur][4] == CzFrame.Stored) storedRun++; else { storedRun = 0; tick = 0; }
                t0 = Stopwatch.GetTimestamp(); await pw; ati.NetWait(Stopwatch.GetTimestamp() - t0);   // the previous frame is on its way before this one starts
                wire += pendingLen; pendingLen = 0;
                if (gate != null && !gate.Decided && gate.Feed(wire) && !ver.Failed) lvl = gate.Level;   // the real wire speed was measured: from the next block on the chosen level is used
                pos += r;
                if (pos < len) rd = ReadAt(f, raw[cur ^ 1], (int)Math.Min(Blk(), len - pos), ct); else rd = Task.FromResult(0);
                pw = s.WriteAsync(frm[cur].AsMemory(0, fl), CancellationToken.None).AsTask(); pendingLen = fl;
                hash.AppendData(raw[cur], 0, r);   // checksum of the ORIGINAL bytes, while the frame is sent
                sent += r; cur ^= 1;
                progress(sent, wire);
            }
            await pw; wire += pendingLen; pendingLen = 0;
            progress(sent, wire);
            return new(false, sent, wire, ver.Checks, ver.Failed, ver.CpuSeconds);
        }
        finally { try { await rd; } catch { } try { await pw; } catch { } }   // nothing may still use a buffer or the stream when the caller carries on (also after a cancel or an error)
    }

    // a read error counts as "the file ended" (0), exactly like the normal sender: the caller then drops this one file
    static Task<int> ReadAt(FileStream f, byte[] b, int want, CancellationToken ct)
    {
        if (!f.IsAsync) { try { return Task.FromResult(f.Read(b, 0, want)); } catch (IOException) { return Task.FromResult(0); } }
        return ReadAsync(f, b, want, ct);
    }
    static async Task<int> ReadAsync(FileStream f, byte[] b, int want, CancellationToken ct) { try { return await f.ReadAsync(b.AsMemory(0, want), ct); } catch (IOException) { return 0; } }
}
