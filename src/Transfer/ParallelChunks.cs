using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace MoveIt;

// ===== PARALLEL CHUNK TRANSFER, protocol extension "pc" version 1 =====
// Only used when BOTH sides announce "pc":1 in the handshake, for big files, and when the adaptive engine wants 2 or more streams.
// An older MoveIt never sees any of these messages (it never announces "pc"), so it keeps using the normal one-stream transfer.
// This file holds the shared rules, the RECEIVER side (PcSession / PcRx) and the SENDER side (ParallelSend). The hook-ups are in Receiver.Handle and Sender.SendCore (Transfer.cs).
//
// Chunk frame on a data stream: [idx int32][len int32][SHA-256 of the data, 32 bytes][data]. idx = -1 ends the stream.
// A chunk is written to disk only after its SHA-256 matched. The final check is SHA-256 over the ordered chunk hashes (root), compared with the sender's root.
//
// "pcz" version 1 (own capability, negotiated separately; "pc":1 above keeps exactly the meaning it had): only when BOTH sides announced "pcz":1 and the sender marked the file with "z":1 in its "pfile" message,
// every frame of that file uses the longer header [idx int32][len int32 = ORIGINAL length][SHA-256 of the ORIGINAL data, 32 bytes][kind 1 byte][wire length int32][body of wire length bytes].
// kind 0 = stored (wire length = len), kind 1 = Brotli block of exactly one chunk (wire length < len). Chunk hashes, the root, the offsets (idx * chunk size) and the resume map always refer to the ORIGINAL data,
// so a map written with or without compression is the same thing. A chunk that fails to decode or to match its hash is dropped and fetched again; the repair rounds always send stored chunks.
// An older peer never sees "z" or the longer header: it never announces "pcz".

public static class PcPolicy
{
    public const int HeaderBytes = 40, HeaderV2 = 45, MaxChunks = 131072;
    public const long MinFile = 64L << 20;   // smaller files are never chunked: no extra overhead for them
    public static int ChunkCount(long size, int cs) => (int)((size + cs - 1) / cs);
    public static int ChunkLen(long size, int cs, int idx) => (int)Math.Min(cs, size - (long)idx * cs);
    public static bool Fits(long size, int cs) => cs >= Adaptive.MinChunk && size >= MinFile && (size + cs - 1) / cs <= MaxChunks;
    public static string Root(byte[] hashes) => Convert.ToHexString(SHA256.HashData(hashes));
    // own extensions: a partial file of the normal one-stream resume (.part) is never mixed up with a chunked one
    public static string PartPath(string peer, string rel, long size, long mt) => Path.ChangeExtension(Net.PartialPath(peer, "pc:" + rel, size, mt), ".ppart");
    public static string MapPath(string ppart) => Path.ChangeExtension(ppart, ".pmap");
    public static bool[] ParseBitmap(string? b64, int n)
    {
        var r = new bool[n];
        try { var b = Convert.FromBase64String(b64 ?? ""); for (int i = 0; i < n && (i >> 3) < b.Length; i++) r[i] = (b[i >> 3] & (1 << (i & 7))) != 0; } catch { }
        return r;
    }
}

/// <summary>Receiver state of ONE chunked file: which chunk is missing / being received / verified and written, the hash of every finished chunk, and the saved map for resume.</summary>
public sealed class PcSession
{
    public static readonly ConcurrentDictionary<string, PcSession> Active = new();
    const byte Missing = 0, Claimed = 1, Done = 2;

    readonly object gate = new();
    readonly byte[] state, hashes; readonly SemaphoreSlim sig = new(0, int.MaxValue);
    readonly string part, map; readonly SafeFileHandle handle;
    long processed, wire, orig; int doneCount, streams; bool dirty, closed;
    public readonly CancellationTokenSource Cts = new();
    public string Sid { get; } public string Ip { get; } public long Size { get; } public int Cs { get; } public int N { get; } public int MaxStreams { get; }
    public long ResumedBytes { get; private set; }
    public long Wire => Interlocked.Read(ref wire);   // bytes of chunk data that crossed the network (compressed size when "pcz" is on)
    public long Orig => Interlocked.Read(ref orig);   // the same chunks counted in ORIGINAL bytes
    public bool Z { get; }                            // "pcz": frames of this file use the longer header
    public bool AllDone { get { lock (gate) return doneCount == N; } }

    PcSession(string sid, string ip, long size, int cs, int maxStreams, byte[] state, byte[] hashes, string part, string map, SafeFileHandle h, bool z)
    { Z = z; Sid = sid; Ip = ip; Size = size; Cs = cs; N = state.Length; MaxStreams = maxStreams; this.state = state; this.hashes = hashes; this.part = part; this.map = map; handle = h; }

    // Opens (or resumes) the partial file. A saved map is trusted only after every finished chunk was read back from the disk and matched its stored SHA-256.
    public static async Task<PcSession> Open(string sid, string ip, string peer, string rel, long size, long mt, int csWanted, int maxCs, int maxStreams, bool z, CancellationToken ct)
    {
        var part = PcPolicy.PartPath(peer, rel, size, mt); var map = PcPolicy.MapPath(part);
        Directory.CreateDirectory(Net.PartialRoot);
        int cs = csWanted; byte[]? state = null, hashes = null;
        if (File.Exists(part) && File.Exists(map) && TryLoad(map, size, maxCs, out int mcs, out var st, out var hs)) { cs = mcs; state = st; hashes = hs; }
        else { Net.TryDelete(part); Net.TryDelete(map); }
        SafeFileHandle? h = null;
        try
        {
            if (state != null)
            {
                h = File.OpenHandle(part, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.RandomAccess);
                if (RandomAccess.GetLength(h) != size) { h.Dispose(); h = null; Net.TryDelete(part); Net.TryDelete(map); state = null; hashes = null; cs = csWanted; }
            }
            if (state == null)
            {
                int n0 = PcPolicy.ChunkCount(size, cs);
                h = File.OpenHandle(part, FileMode.Create, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.RandomAccess, size);   // the space is reserved now: a full disk is noticed before the first chunk
                state = new byte[n0]; hashes = new byte[n0 * 32];
            }
            else
            {
                var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(cs); var calc = new byte[32];   // pooled read-back buffer, always returned below
                try
                {
                    for (int i = 0; i < state.Length; i++)
                    {
                        if (state[i] != Done) continue;
                        ct.ThrowIfCancellationRequested();   // closing the transfer stops the verification at the next chunk
                        int len = PcPolicy.ChunkLen(size, cs, i), got = 0;
                        while (got < len) { int r = await RandomAccess.ReadAsync(h!, buf.AsMemory(got, len - got), (long)i * cs + got, ct); if (r == 0) break; got += r; }
                        SHA256.HashData(buf.AsSpan(0, len), calc);
                        if (got != len || !calc.AsSpan().SequenceEqual(hashes.AsSpan(i * 32, 32))) state[i] = Missing;   // damaged or short: fetched again
                    }
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
            }
            var ps = new PcSession(sid, ip, size, cs, maxStreams, state, hashes!, part, map, h!, z);
            for (int i = 0; i < ps.N; i++) if (state[i] == Done) { ps.doneCount++; ps.ResumedBytes += PcPolicy.ChunkLen(size, cs, i); }
            ps.dirty = true;
            return ps;
        }
        catch { try { h?.Dispose(); } catch { } throw; }
    }

    static bool TryLoad(string map, long size, int maxCs, out int cs, out byte[] state, out byte[] hashes)
    {
        cs = 0; state = Array.Empty<byte>(); hashes = Array.Empty<byte>();
        try
        {
            var d = File.ReadAllBytes(map);
            if (d.Length < 20 || d[0] != (byte)'M' || d[1] != (byte)'P' || d[2] != (byte)'M' || d[3] != (byte)'1') return false;
            cs = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(4)); int n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(8)); long sz = BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(12));
            if (sz != size || cs < Adaptive.MinChunk || cs > maxCs || n <= 0 || n > PcPolicy.MaxChunks || n != PcPolicy.ChunkCount(size, cs) || d.Length != 20L + n + (long)n * 32) return false;
            state = d.AsSpan(20, n).ToArray(); for (int i = 0; i < n; i++) if (state[i] != Done) state[i] = Missing;
            hashes = d.AsSpan(20 + n, n * 32).ToArray();
            return true;
        }
        catch { return false; }
    }

    // map file: "MPM1", chunk size, chunk count, file size, one state byte per chunk, 32 hash bytes per chunk. Written to a temp file and renamed, so a crash never leaves half a map.
    // The image of the map is built in ONE buffer that lives as long as the session (up to 4 MB for a huge file), so a save every 3 seconds allocates nothing; only the bytes that changed are refreshed.
    readonly object saveLock = new(); byte[]? mapBuf;
    void Save()
    {
        lock (saveLock)   // the timer and Close() never write the map at the same time (they would share the buffer and the temp file)
        {
            int total = 20 + N + N * 32;
            lock (gate)
            {
                if (!dirty) return; dirty = false;
                if (mapBuf == null)
                {
                    mapBuf = new byte[total];
                    mapBuf[0] = (byte)'M'; mapBuf[1] = (byte)'P'; mapBuf[2] = (byte)'M'; mapBuf[3] = (byte)'1';
                    BinaryPrimitives.WriteInt32BigEndian(mapBuf.AsSpan(4), Cs); BinaryPrimitives.WriteInt32BigEndian(mapBuf.AsSpan(8), N); BinaryPrimitives.WriteInt64BigEndian(mapBuf.AsSpan(12), Size);
                }
                for (int i = 0; i < N; i++) mapBuf[20 + i] = state[i] == Done ? Done : Missing;
                hashes.CopyTo(mapBuf.AsSpan(20 + N));
            }
            try { var tmp = map + ".tmp"; File.WriteAllBytes(tmp, mapBuf); File.Move(tmp, map, true); }   // temp file + rename: a crash never leaves half a map
            catch { lock (gate) dirty = true; }
        }
    }
    void DropMapBuf() { lock (saveLock) mapBuf = null; }

    public bool Register() => Active.TryAdd(Sid, this);

    // saves the map every 3 seconds while chunks are arriving (only when something changed)
    public void StartPersist()
    {
        _ = Task.Run(async () =>
        {
            try { using var t = new PeriodicTimer(TimeSpan.FromSeconds(3)); while (await t.WaitForNextTickAsync(Cts.Token)) Save(); }
            catch { }
        });
    }

    public bool TryAttach() { lock (gate) { if (closed || streams >= MaxStreams) return false; streams++; return true; } }
    public void Detach() { lock (gate) if (streams > 0) streams--; }
    /// <summary>Data connections attached right now (real count, for the screen).</summary>
    public int Streams { get { lock (gate) return streams; } }

    // a chunk can be claimed once: a duplicate or overlapping write is impossible
    bool TryClaim(int idx) { lock (gate) { if (state[idx] != Missing) return false; state[idx] = Claimed; return true; } }
    void Release(int idx) { lock (gate) if (state[idx] == Claimed) state[idx] = Missing; }
    void Complete(int idx, byte[] hash) { lock (gate) { Buffer.BlockCopy(hash, 0, hashes, idx * 32, 32); state[idx] = Done; doneCount++; dirty = true; } }
    void Processed() { Interlocked.Increment(ref processed); sig.Release(); }

    public string BitmapB64()
    {
        lock (gate) { var b = new byte[(N + 7) / 8]; for (int i = 0; i < N; i++) if (state[i] == Done) b[i >> 3] |= (byte)(1 << (i & 7)); return Convert.ToBase64String(b); }
    }

    public string Root() { lock (gate) return PcPolicy.Root(hashes); }

    // The sender says how many chunk frames it has fully written. Wait until that many were handled here, or until nothing happened for idleMs (a stream died: the repair round fetches the rest).
    public async Task WaitProcessed(long sent, int idleMs, CancellationToken ct)
    {
        while (Interlocked.Read(ref processed) < sent)
        {
            long seen = Interlocked.Read(ref processed);
            if (!await sig.WaitAsync(idleMs, ct) && Interlocked.Read(ref processed) == seen) return;
        }
    }

    /// <summary>One data connection. Ends when the sender sends idx -1, closes the connection, or the session is cancelled. A bad chunk is dropped (it is fetched again in the repair round); a protocol violation ends only this stream.</summary>
    public async Task RunStream(Stream s, AdaptiveSession? ati, CancellationToken outer)
    {
        using var lk = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token, outer); var ct = lk.Token;
        int hb = Z ? PcPolicy.HeaderV2 : PcPolicy.HeaderBytes;
        // pooled buffers (returned in the finally below): no 1 MB allocation per data stream. A pooled array can be longer than asked, so every read/write below uses an explicit length.
        var pool = System.Buffers.ArrayPool<byte>.Shared;
        var buf = pool.Rent(Cs); var hdr = pool.Rent(hb); var calc = new byte[32]; var zin = Z ? pool.Rent(Cs) : null;   // zin: the compressed body, only for a "pcz" file
        try
        {
            while (true)
            {
                long t0 = Stopwatch.GetTimestamp();
                await s.ReadExactlyAsync(hdr.AsMemory(0, hb), ct);
                ati?.NetWait((Stopwatch.GetTimestamp() - t0) / Math.Max(1, MaxStreams));
                int idx = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(0)), len = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(4));
                if (idx == -1) return;
                if (idx < 0 || idx >= N || len != PcPolicy.ChunkLen(Size, Cs, idx)) throw new IOException("Bad chunk header");
                int zkind = 0, wlen = len;   // "pcz": kind of the body and its length on the wire
                if (Z)
                {
                    zkind = hdr[PcPolicy.HeaderBytes]; wlen = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(PcPolicy.HeaderBytes + 1));
                    if (!((zkind == 0 && wlen == len) || (zkind == 1 && wlen > 0 && wlen < len))) throw new IOException("Bad chunk header");
                }
                if (!TryClaim(idx)) throw new IOException("Duplicate chunk");
                bool ok = false;
                try
                {
                    t0 = Stopwatch.GetTimestamp();
                    await s.ReadExactlyAsync(zkind == 1 ? zin!.AsMemory(0, wlen) : buf.AsMemory(0, len), ct);
                    ati?.NetWait((Stopwatch.GetTimestamp() - t0) / Math.Max(1, MaxStreams));
                    Interlocked.Add(ref wire, wlen); Interlocked.Add(ref orig, len);
                    bool decoded = true;
                    if (zkind == 1) decoded = BrotliDecoder.TryDecompress(zin!.AsSpan(0, wlen), buf.AsSpan(0, len), out int zgot) && zgot == len;   // a body that does not give exactly `len` bytes is a bad chunk (fetched again)
                    if (decoded) SHA256.HashData(buf.AsSpan(0, len), calc);
                    if (decoded && CryptographicOperations.FixedTimeEquals(calc, hdr.AsSpan(8, 32)))   // verified BEFORE it is accepted (the hash is always the one of the ORIGINAL data)
                    {
                        t0 = Stopwatch.GetTimestamp();
                        await RandomAccess.WriteAsync(handle, buf.AsMemory(0, len), (long)idx * Cs, ct);
                        ati?.DiskWait((Stopwatch.GetTimestamp() - t0) / Math.Max(1, MaxStreams));
                        Complete(idx, calc); ok = true;
                    }
                }
                finally { if (!ok) Release(idx); Processed(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally { pool.Return(buf); pool.Return(hdr); if (zin != null) pool.Return(zin); }
    }

    /// <summary>keep = true: save the map and leave the partial file for a later resume. keep = false: delete both.</summary>
    public void Close(bool keep)
    {
        lock (gate) { if (closed) return; closed = true; }
        try { Cts.Cancel(); } catch { }
        Active.TryRemove(Sid, out _);
        if (keep) Save();
        DropMapBuf();
        try { handle.Dispose(); } catch { }
        if (!keep) { Net.TryDelete(part); Net.TryDelete(map); Net.TryDelete(map + ".tmp"); }
    }

    /// <summary>All chunks are verified and the root matched: the file gets its real name.</summary>
    public void Finish(string fin)
    {
        lock (gate) { if (closed) return; closed = true; }
        try { Cts.Cancel(); } catch { }
        Active.TryRemove(Sid, out _);
        DropMapBuf();
        try { handle.Dispose(); } catch { }
        File.Move(part, fin);
        Net.TryDelete(map); Net.TryDelete(map + ".tmp");
    }
}

public enum PcRxOutcome { Saved, Fallback, Rejected, Failed, SenderChanged }
public sealed record PcRxResult(PcRxOutcome Outcome, string? Reason = null, bool Z = false);   // Z = the file was received with "pcz" frames

public static class PcRx
{
    /// <summary>A data connection (handshake "mode":"pstream"). The pairing code was already checked by the caller. The stream joins the running chunked file with the same session id, from the same address as the control connection.</summary>
    public static async Task Stream(JsonElement h, Stream s, EndPoint? remote, AdaptiveSession? ati, CancellationToken ct)
    {
        string sid = h.TryGetProperty("sid", out var sv) && sv.ValueKind == JsonValueKind.String ? sv.GetString() ?? "" : "";
        string ip = (remote as IPEndPoint)?.Address.ToString() ?? "";
        if (sid.Length != 32 || !PcSession.Active.TryGetValue(sid, out var ps) || ps.Ip != ip || !ps.TryAttach())
        { await Net.SendMsg(s, new { ok = false, reason = "sid" }, ct); return; }
        try { await Net.SendMsg(s, new { ok = true }, ct); await ps.RunStream(s, ati, ct); }
        finally { ps.Detach(); }
    }

    /// <summary>The control side of one chunked file ("pfile" message m already read by the caller). progress(resumedBytes, originalBytesReceived, wireBytes) is called every 200 ms. zAllowed = both sides announced "pcz":1.
    /// keepOnInterrupt: true when an interruption (not a deliberate cancel) should keep the partial file for a resume.</summary>
    public static async Task<PcRxResult> ReceiveFile(JsonElement m, Stream s, string peer, string rel, string fin, long size, EndPoint? remote, int maxCs, int allowedStreams, bool zAllowed,
        Action<long, long, long> progress, Func<bool> keepOnInterrupt, CancellationToken ct)
    {
        long mt = m.TryGetProperty("mt", out var mv) && mv.ValueKind == JsonValueKind.Number ? mv.GetInt64() : 0;
        int csReq = m.TryGetProperty("cs", out var cv) && cv.ValueKind == JsonValueKind.Number ? cv.GetInt32() : 0;
        int nsReq = m.TryGetProperty("ns", out var nv) && nv.ValueKind == JsonValueKind.Number ? nv.GetInt32() : 0;
        int mx = m.TryGetProperty("mx", out var xv) && xv.ValueKind == JsonValueKind.Number ? xv.GetInt32() : 0;
        string sid = m.TryGetProperty("sid", out var sv) && sv.ValueKind == JsonValueKind.String ? sv.GetString() ?? "" : "";
        bool zOn = zAllowed && m.TryGetProperty("z", out var zv) && zv.ValueKind == JsonValueKind.Number && zv.GetInt32() == 1;   // the sender wants "pcz" frames for this file
        int ns = Math.Min(Math.Min(nsReq, allowedStreams), Adaptive.HardMaxStreams);
        int cap = Math.Min(mx, maxCs);
        int cs = cap >= Adaptive.MinChunk ? Math.Clamp(csReq, Adaptive.MinChunk, cap) : 0;
        if (ns < 2 || sid.Length != 32 || cs == 0 || !PcPolicy.Fits(size, cs))
        { await Net.SendMsg(s, new { pc = 1, ok = false, fb = true }, ct); return new(PcRxOutcome.Fallback); }   // "send it the normal way"

        PcSession ps;
        try { ps = await PcSession.Open(sid, (remote as IPEndPoint)?.Address.ToString() ?? "", peer, rel, size, mt, cs, cap, ns, zOn, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        { string why = Net.Why(ex); await Net.SendMsg(s, new { pc = 1, ok = false, why }, ct); return new(PcRxOutcome.Rejected, why); }
        if (!ps.Register()) { ps.Close(false); await Net.SendMsg(s, new { pc = 1, ok = false, fb = true }, ct); return new(PcRxOutcome.Fallback); }

        bool finished = false; using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            ps.StartPersist();
            _ = Task.Run(async () =>
            {
                try { using var t = new PeriodicTimer(TimeSpan.FromMilliseconds(200)); while (await t.WaitForNextTickAsync(tick.Token)) { Adaptive.SetActiveStreams(ps.Streams); progress(ps.ResumedBytes, ps.Orig, ps.Wire); } }
                catch { }
                finally { Adaptive.SetActiveStreams(0); }
            });
            var okReply = new Dictionary<string, object> { ["pc"] = 1, ["ok"] = true, ["cs"] = ps.Cs, ["ns"] = ns, ["done"] = ps.BitmapB64() };
            if (zOn) okReply["z"] = 1;   // answered only when the sender asked for it
            await Net.SendMsg(s, okReply, ct);
            while (true)
            {
                var mm = await Net.RecvMsg(s, ct);
                string t = mm.TryGetProperty("t", out var tv) ? tv.GetString() ?? "" : "";
                if (t == "cancel") throw new RemoteCancelledException();
                if (t == "pfail")
                {
                    bool fb = mm.TryGetProperty("fb", out var fv) && fv.ValueKind == JsonValueKind.True, changed = mm.TryGetProperty("changed", out var chv) && chv.ValueKind == JsonValueKind.True;
                    ps.Close(!fb && !changed); finished = true;   // the sender gave up: the partial file stays for a resume; a changed source or a fallback removes it
                    return fb ? new(PcRxOutcome.Fallback) : changed ? new(PcRxOutcome.SenderChanged, "changed while sending") : new(PcRxOutcome.Failed, "the sender could not finish it");
                }
                if (t != "pend") throw new IOException("Unexpected message during a chunked file");
                long sent = mm.TryGetProperty("sent", out var sev) && sev.ValueKind == JsonValueKind.Number ? sev.GetInt64() : 0;
                string root = mm.TryGetProperty("root", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString() ?? "" : "";
                await ps.WaitProcessed(sent, 5000, ct);
                progress(ps.ResumedBytes, ps.Orig, ps.Wire);
                if (!ps.AllDone) { await Net.SendMsg(s, new { pc = 1, st = "miss", done = ps.BitmapB64() }, ct); continue; }   // the sender sends only these again
                if (!string.Equals(ps.Root(), root, StringComparison.OrdinalIgnoreCase))
                { ps.Close(false); finished = true; await Net.SendMsg(s, new { pc = 1, st = "bad" }, ct); return new(PcRxOutcome.Failed, "checksum mismatch", zOn); }   // never keep a damaged file
                try { ps.Finish(fin); finished = true; }
                catch (Exception ex) { ps.Close(false); finished = true; await Net.SendMsg(s, new { pc = 1, st = "bad" }, ct); return new(PcRxOutcome.Rejected, Net.Why(ex)); }
                await Net.SendMsg(s, new { pc = 1, st = "ok" }, ct);
                return new(PcRxOutcome.Saved, null, zOn);
            }
        }
        catch (RemoteCancelledException) { ps.Close(false); finished = true; throw; }   // a deliberate cancel throws the partial file away
        catch (OperationCanceledException) { ps.Close(keepOnInterrupt()); finished = true; throw; }
        catch (IOException) { ps.Close(true); finished = true; throw; }   // connection lost: keep it for a resume
        finally { try { tick.Cancel(); } catch { } if (!finished) ps.Close(false); }
    }
}

// ===== SENDER SIDE of the chunked file transfer =====
public enum PcTxOutcome { Sent, Fallback, Changed, Failed }
/// <summary>Wire = file bytes that really crossed the network for this file (resumed chunks are not in it; with "pcz" it is the compressed size). Warning = something the report should say (for example a failed compression self-check).</summary>
public sealed record PcTxResult(PcTxOutcome Outcome, long Wire = 0, string? Reason = null, string? Warning = null);

/// <summary>Hands the receiver's "pc" replies from the one background reader of the control connection to the code that waits for them.</summary>
public sealed class PcControl
{
    public volatile TaskCompletionSource<JsonElement>? Tcs;
    public Task<JsonElement> Expect()
    {
        var t = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        Tcs = t; return t.Task;
    }
}

sealed class PcConn : IDisposable
{
    public readonly TcpClient C; public readonly Stream S; public volatile bool Dead;
    public PcConn(TcpClient c, Stream s) { C = c; S = s; }
    public void Dispose() { Dead = true; try { S.Dispose(); } catch { } try { C.Dispose(); } catch { } }
}

public static class ParallelSend
{
    /// <summary>Sends ONE big file as verified chunks over several encrypted data connections. The control connection (s / co) is the main one of the transfer.
    /// cz != null (only when both sides announced "pcz":1): the chunks are compressed one by one, see the header of this file. progress(resumedBytes, originalBytesSent, wireBytes) is called every 200 ms. Every exception except cancellation is turned into an outcome; cancellation and a lost control connection are thrown.</summary>
    public static async Task<PcTxResult> SendFile(string host, string code, string path, string rel, long len, int csWanted, int cap, int wantStreams,
        Stream s, CoalescingStream co, PcControl pc, AdaptiveSession ati, CzDecision? cz, bool czLight, Action<long, long, long> progress, CancellationToken ct)
    {
        long mt = 0; try { mt = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        string sid = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();   // 32 characters: the receiver checks the length
        var wait = pc.Expect();
        var pfileMsg = new Dictionary<string, object> { ["t"] = "pfile", ["path"] = rel, ["size"] = len, ["mt"] = mt, ["cs"] = csWanted, ["sid"] = sid, ["ns"] = wantStreams, ["mx"] = cap };
        if (cz != null) pfileMsg["z"] = 1;   // only sent after both sides announced "pcz":1
        await Net.SendMsg(s, pfileMsg, CancellationToken.None);
        await co.FlushNow(ct);
        var r = await wait.WaitAsync(TimeSpan.FromMinutes(10), ct);   // the receiver may first check a partial file chunk by chunk

        if (!(r.TryGetProperty("ok", out var okv) && okv.ValueKind == JsonValueKind.True))
        {
            if (r.TryGetProperty("fb", out var fbv) && fbv.ValueKind == JsonValueKind.True) return new(PcTxOutcome.Fallback);
            string why = r.TryGetProperty("why", out var wv) && wv.ValueKind == JsonValueKind.String ? wv.GetString() ?? "" : "";
            return new(PcTxOutcome.Failed, 0, why.Length > 0 ? why : "the receiver refused the chunked transfer");   // no retry; the receiver already counted it
        }
        int cs = r.TryGetProperty("cs", out var csv) && csv.ValueKind == JsonValueKind.Number ? csv.GetInt32() : 0;
        int ns = r.TryGetProperty("ns", out var nsv) && nsv.ValueKind == JsonValueKind.Number ? nsv.GetInt32() : 0;
        if (cs < Adaptive.MinChunk || cs > cap || ns < 1 || ns > Adaptive.HardMaxStreams || !PcPolicy.Fits(len, cs))
        { await SendFail(s, co, true, false); return new(PcTxOutcome.Fallback); }   // not what we asked for: the normal transfer is safer
        bool zOn = cz != null && r.TryGetProperty("z", out var zrv) && zrv.ValueKind == JsonValueKind.Number && zrv.GetInt32() == 1;
        if (cz != null && !zOn) { await SendFail(s, co, true, false); return new(PcTxOutcome.Fallback); }   // the receiver did not confirm the compressed frames: the normal transfer is safer
        int n = PcPolicy.ChunkCount(len, cs);
        var recvDone = PcPolicy.ParseBitmap(r.TryGetProperty("done", out var dv) && dv.ValueKind == JsonValueKind.String ? dv.GetString() : null, n);

        Microsoft.Win32.SafeHandles.SafeFileHandle? fh = null;
        try
        {
            fh = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.Asynchronous | FileOptions.RandomAccess);
            if (RandomAccess.GetLength(fh) != len) { fh.Dispose(); await SendFail(s, co, false, true); return new(PcTxOutcome.Changed); }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        { try { fh?.Dispose(); } catch { } await SendFail(s, co, true, false); return new(PcTxOutcome.Fallback); }   // unreadable: the normal path reports it as "cannot read"

        using var run = new PcSendRun(host, code, path, sid, len, cs, n, ati, fh!, recvDone, zOn ? cz : null, czLight);
        return await run.Execute(s, co, pc, progress, ns, mt, ct);
    }

    internal static async Task SendFail(Stream s, CoalescingStream co, bool fb, bool changed)
    {
        try
        {
            if (fb) await Net.SendMsg(s, new { t = "pfail", fb = true }, CancellationToken.None);
            else if (changed) await Net.SendMsg(s, new { t = "pfail", changed = true }, CancellationToken.None);
            else await Net.SendMsg(s, new { t = "pfail" }, CancellationToken.None);
            await co.FlushNow(CancellationToken.None);
        }
        catch { }
    }
}

sealed class PcSendRun : IDisposable
{
    readonly record struct Item(int Idx, int Len, byte[] Buf, bool Send);
    const int OpenBatch = 5;   // the receiver allows 6 connections in the handshake stage at once

    readonly string host, code, path, sid; readonly long len; readonly int cs, n;
    readonly AdaptiveSession ati; readonly Microsoft.Win32.SafeHandles.SafeFileHandle h;
    readonly byte[] hashes; readonly bool[] hashed; bool[] recvDone;
    readonly List<PcConn> live = new(); byte[][] pool = Array.Empty<byte[]>();
    long wire, orig, sentFrames; int changedFlag, czBad, aliveStreams;   // aliveStreams: data connections of the running round that have not died (real count, shown on the screen)
    readonly CzDecision? cz; readonly bool czLight; readonly int hb;   // cz != null = "pcz" frames; hb = header length of a frame (the chunk data follows it)

    public PcSendRun(string host, string code, string path, string sid, long len, int cs, int n, AdaptiveSession ati, Microsoft.Win32.SafeHandles.SafeFileHandle h, bool[] recvDone, CzDecision? cz, bool czLight)
    { this.cz = cz; this.czLight = czLight; hb = cz != null ? PcPolicy.HeaderV2 : PcPolicy.HeaderBytes; this.host = host; this.code = code; this.path = path; this.sid = sid; this.len = len; this.cs = cs; this.n = n; this.ati = ati; this.h = h; this.recvDone = recvDone; hashes = new byte[n * 32]; hashed = new bool[n]; }

    public void Dispose()
    {
        foreach (var c in live) c.Dispose();
        live.Clear();
        foreach (var b in pool) System.Buffers.ArrayPool<byte>.Shared.Return(b);
        pool = Array.Empty<byte[]>();
        try { h.Dispose(); } catch { }
    }

    bool Needs(int i) => !hashed[i] || !recvDone[i];   // read it when its hash is not known yet or the receiver does not have it
    void EnsurePool(int count)
    {
        if (pool.Length >= count) return;
        var np = new byte[count][];
        for (int i = 0; i < count; i++) np[i] = i < pool.Length ? pool[i] : System.Buffers.ArrayPool<byte>.Shared.Rent(cs + hb);
        pool = np;
    }

    void Note(int i, byte[] h32)
    {
        var span = hashes.AsSpan(i * 32, 32);
        if (hashed[i]) { if (!span.SequenceEqual(h32)) Volatile.Write(ref changedFlag, 1); }   // read twice with a different result: the source changed
        else { h32.CopyTo(span); hashed[i] = true; }
    }

    async Task<bool> ReadChunk(byte[] b, int off, int i, int clen, CancellationToken t)
    {
        long t0 = Stopwatch.GetTimestamp(); int got = 0;
        try { while (got < clen) { int rd = await RandomAccess.ReadAsync(h, b.AsMemory(off + got, clen - got), (long)i * cs + got, t); if (rd == 0) break; got += rd; } }
        catch (IOException) { return false; }
        finally { ati.DiskWait(Stopwatch.GetTimestamp() - t0); }
        return got == clen;   // a short read = the file got smaller
    }

    async Task<PcConn?> OpenOne(CancellationToken ct)
    {
        TcpClient? c = null;
        try
        {
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(10));
            var (cc, ss, secure) = await Net.OpenAsync(host, code, to.Token); c = cc;
            if (!secure) { cc.Dispose(); return null; }   // data is never sent unencrypted, the main connection was encrypted
            await Net.SendMsg(ss, new { code, mode = "pstream", sid, v = 2 }, to.Token);
            var rep = await Net.RecvFirst(ss, true, to.Token);
            if (!(rep.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)) { try { ss.Dispose(); } catch { } cc.Dispose(); return null; }
            return new PcConn(cc, ss);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { c?.Dispose(); throw; }
        catch { c?.Dispose(); return null; }
    }

    async Task OpenMissing(int want, CancellationToken ct)
    {
        for (int i = live.Count - 1; i >= 0; i--) if (live[i].Dead) { live[i].Dispose(); live.RemoveAt(i); }
        int need = want - live.Count;
        while (need > 0)
        {
            int b = Math.Min(OpenBatch, need);
            var res = await Task.WhenAll(Enumerable.Range(0, b).Select(_ => OpenOne(ct)));
            bool any = false; foreach (var c in res) if (c != null) { live.Add(c); any = true; }
            need -= b;
            if (!any) break;
        }
    }

    bool SourceChanged(long mt)
    {
        try { var fi = new FileInfo(path); return !fi.Exists || fi.Length != len || (mt != 0 && fi.LastWriteTimeUtc.Ticks != mt); }
        catch { return true; }
    }

    // One pass: the producer reads the chunks in file order (as many as there are free buffers = backpressure), one worker per data stream hashes and sends them.
    // compression level of the next chunk: stored in repair rounds and after a failed self-check; while the gate has not decided yet (real speed still being measured) chunks go out stored
    int ZLevel(int round)
    {
        if (cz == null || round > 0 || Volatile.Read(ref czBad) != 0) return 0;
        return cz.Gate != null ? (cz.Gate.Decided ? cz.Gate.Level : 0) : cz.Level;
    }

    async Task RoundAsync(int round, CancellationToken ct)
    {
        var conns = live.Where(c => !c.Dead).ToList(); int nw = conns.Count;
        bool any = false; for (int i = 0; i < n && !any; i++) any = Needs(i);
        if (nw == 0 || !any) return;
        int active = Math.Min(nw, Math.Max(1, ati.Tuning.Streams));
        EnsurePool(2 * active);
        // both channels hold at most as many items as there are buffers (2 per active stream): the reader can never run ahead of the senders, memory stays at pool size
        int slots = 2 * active;
        var free = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(slots) { SingleReader = true }); for (int i = 0; i < slots; i++) free.Writer.TryWrite(pool[i]);
        var work = Channel.CreateBounded<Item>(new BoundedChannelOptions(slots) { SingleWriter = true });
        using var pipe = CancellationTokenSource.CreateLinkedTokenSource(ct); var pt = pipe.Token;
        int alive = nw; var dead = new bool[nw]; Volatile.Write(ref aliveStreams, nw);

        int Rank(int wi) { int k = 0; for (int j = 0; j < wi; j++) if (!Volatile.Read(ref dead[j])) k++; return k; }

        async Task Producer()
        {
            try
            {
                for (int i = 0; i < n; i++)
                {
                    if (!Needs(i)) continue;
                    var b = await free.Reader.ReadAsync(pt);
                    int clen = PcPolicy.ChunkLen(len, cs, i);
                    if (!await ReadChunk(b, hb, i, clen, pt)) { Volatile.Write(ref changedFlag, 1); free.Writer.TryWrite(b); break; }
                    await work.Writer.WriteAsync(new Item(i, clen, b, !recvDone[i]), pt);
                }
            }
            catch (OperationCanceledException) { }
            finally { work.Writer.TryComplete(); }
        }

        async Task Worker(int wi)
        {
            var cn = conns[wi]; var h32 = new byte[32];
            byte[]? zb = null; CzVerifier? vf = null;   // "pcz": this worker's buffer for the compressed chunk and its self-check
            try
            {
                if (cz != null) { zb = System.Buffers.ArrayPool<byte>.Shared.Rent(hb + cs); vf = new CzVerifier(cs, czLight); }
                while (true)
                {
                    if (!await work.Reader.WaitToReadAsync(pt)) break;
                    var wakeUp = ati.StreamsChanged.Wait;   // taken BEFORE the check, so a change right after it is never missed
                    if (wi > 0 && Rank(wi) >= Math.Max(1, ati.Tuning.Streams)) { await Task.WhenAny(wakeUp, work.Reader.Completion).WaitAsync(pt); continue; }   // parked: the adaptive engine wants fewer streams now; wakes at once when it raises them, when a stream dies, or when the work is over
                    if (!work.Reader.TryRead(out var it)) continue;
                    try
                    {
                        SHA256.HashData(it.Buf.AsSpan(hb, it.Len), h32);   // always the hash of the ORIGINAL data
                        Note(it.Idx, h32);
                        if (!it.Send) continue;
                        var ob = it.Buf; int olen = hb + it.Len, wlen = it.Len; byte zkind = 0;
                        if (cz != null)
                        {
                            int lvl = ZLevel(round), limit = it.Len - it.Len / 16;
                            if (lvl > 0 && limit > 0 && BrotliEncoder.TryCompress(it.Buf.AsSpan(hb, it.Len), zb!.AsSpan(hb, limit), out int cw, CzPolicy.Quality(lvl), 20) && cw < limit)
                            {
                                if (vf!.Check(it.Buf.AsSpan(hb, it.Len), zb.AsSpan(hb, cw))) { zkind = 1; wlen = cw; ob = zb!; olen = hb + cw; }
                                else { Volatile.Write(ref czBad, 1); }   // the compressor did not give the same bytes back: this and all later chunks go out stored
                            }
                        }
                        BinaryPrimitives.WriteInt32BigEndian(ob, it.Idx); BinaryPrimitives.WriteInt32BigEndian(ob.AsSpan(4), it.Len); h32.CopyTo(ob.AsSpan(8));
                        if (cz != null) { ob[PcPolicy.HeaderBytes] = zkind; BinaryPrimitives.WriteInt32BigEndian(ob.AsSpan(PcPolicy.HeaderBytes + 1), wlen); }
                        long t0 = Stopwatch.GetTimestamp();
                        await cn.S.WriteAsync(ob.AsMemory(0, olen), pt);
                        ati.NetWait((Stopwatch.GetTimestamp() - t0) / Math.Max(1, nw));
                        Interlocked.Add(ref wire, wlen); Interlocked.Add(ref orig, it.Len); Interlocked.Increment(ref sentFrames);   // counted only after the whole frame was written
                    }
                    finally { free.Writer.TryWrite(it.Buf); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception exT) { ati.Note("data stream " + wi + " died: " + exT.GetType().Name + ": " + exT.Message); Volatile.Write(ref dead[wi], true); cn.Dispose(); ati.StreamsChanged.Pulse(); }   // a parked worker may now take its place   // this stream died: the others go on, the repair round sends what is missing
            finally
            {
                if (zb != null) System.Buffers.ArrayPool<byte>.Shared.Return(zb);
                Interlocked.Decrement(ref aliveStreams);
                if (Interlocked.Decrement(ref alive) == 0) { try { pipe.Cancel(); } catch { } }   // all streams gone: nobody is left to free the buffers
            }
        }

        var tasks = new List<Task> { Producer() };
        for (int wi = 0; wi < nw; wi++) tasks.Add(Worker(wi));
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
    }

    // chunks whose hash is still unknown (a stream died before they were hashed) are hashed here, so the root is always complete
    async Task HashRestAsync(CancellationToken ct)
    {
        var b = System.Buffers.ArrayPool<byte>.Shared.Rent(cs); var h32 = new byte[32];
        try
        {
            for (int i = 0; i < n; i++)
            {
                if (hashed[i]) continue; ct.ThrowIfCancellationRequested();
                int clen = PcPolicy.ChunkLen(len, cs, i);
                if (!await ReadChunk(b, 0, i, clen, ct)) { Volatile.Write(ref changedFlag, 1); return; }
                SHA256.HashData(b.AsSpan(0, clen), h32); Note(i, h32);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(b); }
    }

    public async Task<PcTxResult> Execute(Stream s, CoalescingStream co, PcControl pc, Action<long, long, long> progress, int ns, long mt, CancellationToken ct)
    {
        long resumed = 0; for (int i = 0; i < n; i++) if (recvDone[i]) resumed += PcPolicy.ChunkLen(len, cs, i);
        using var tick = new CancellationTokenSource(); Task? tickTask = null;
        try
        {
            await OpenMissing(ns, ct);
            if (live.Count == 0) { await ParallelSend.SendFail(s, co, true, false); return new(PcTxOutcome.Fallback); }   // no data connection: the normal transfer
            tickTask = Task.Run(async () =>
            {
                long lastUi = 0;   // the window is updated every Tuning.UiMs (200 ms, 500 ms on a weak or busy PC); the 200 ms tick itself keeps feeding the speed gate
                try { using var t = new PeriodicTimer(TimeSpan.FromMilliseconds(200)); while (await t.WaitForNextTickAsync(tick.Token)) { Adaptive.SetActiveStreams(Math.Min(Math.Max(0, Volatile.Read(ref aliveStreams)), Math.Max(1, ati.Tuning.Streams))); cz?.Gate?.Feed(Interlocked.Read(ref wire)); long nowMs = Environment.TickCount64; if (nowMs - lastUi >= ati.Tuning.UiMs - 25) { lastUi = nowMs; progress(resumed, Interlocked.Read(ref orig), Interlocked.Read(ref wire)); } } }   // the gate (real speed measurement) is fed from here
                catch { }
                finally { Adaptive.SetActiveStreams(0); }
            });
            for (int round = 0; ; round++)
            {
                if (round > 0) await OpenMissing(ns, ct);
                if (live.Count == 0) { await ParallelSend.SendFail(s, co, false, false); return new(PcTxOutcome.Failed, Interlocked.Read(ref wire), "all data connections were lost"); }
                await RoundAsync(round, ct);
                await HashRestAsync(ct);
                if (Volatile.Read(ref changedFlag) != 0 || SourceChanged(mt)) { await ParallelSend.SendFail(s, co, false, true); return new(PcTxOutcome.Changed, Interlocked.Read(ref wire)); }

                var wait = pc.Expect();
                await Net.SendMsg(s, new { t = "pend", root = PcPolicy.Root(hashes), sent = Interlocked.Read(ref sentFrames) }, CancellationToken.None);   // sent = frames written so far, all rounds together
                await co.FlushNow(ct);
                var a = await wait.WaitAsync(TimeSpan.FromMinutes(2), ct);
                string st = a.TryGetProperty("st", out var sv) && sv.ValueKind == JsonValueKind.String ? sv.GetString() ?? "" : "";
                long w = Interlocked.Read(ref wire);
                if (st == "ok") return new(PcTxOutcome.Sent, w, null, czBad != 0 ? "Compression self-check failed: the remaining chunks of this file were sent without compression" : null);
                if (st == "bad") return new(PcTxOutcome.Failed, w, "checksum mismatch");
                ati.Note("repair round " + round + ": the receiver answered '" + st + "'");   // TEMP diagnostics
                if (st != "miss" || round >= ati.Tuning.MaxRetries)
                { await ParallelSend.SendFail(s, co, false, false); return new(PcTxOutcome.Failed, w, "some chunks could not be delivered"); }
                recvDone = PcPolicy.ParseBitmap(a.TryGetProperty("done", out var dv) && dv.ValueKind == JsonValueKind.String ? dv.GetString() : null, n);   // only these are sent again
            }
        }
        finally
        {
            try { tick.Cancel(); } catch { }
            if (tickTask != null) { try { await tickTask; } catch { } }
        }
    }
}
