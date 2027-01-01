using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MoveIt;

// Spec 20: a "side" of a Folder Sync pair. It is either a folder this PC can reach (LocalSide) or a folder on the other laptop reached
// over the MoveIt connection (RemoteSide, same pairing code and encryption as a normal transfer). The planner and the applier only
// talk to this interface, so the safety rules (no silent deletes, no overwrite without a plan) are the same for both.
/// An old partial copy did not match the file and was deleted. The source stream had already been read past its start, so the caller opens the source again and copies from scratch.
public sealed class PartialDiscardedException : IOException
{
    public PartialDiscardedException() : base("An old partial copy did not match the file. It was discarded; the file is copied again at the next sync.") { }
}

public sealed class SyncRead : IDisposable
{
    public Stream Stream = Stream.Null; public long Size; public long MTimeTicks;
    public Func<Task<string?>> Sha = () => Task.FromResult<string?>(null);   // SHA-256 of the bytes the source sent; valid only after the stream was read to the end
    public Action? Release;
    public void Dispose() { try { Stream.Dispose(); } catch { } var r = Release; Release = null; r?.Invoke(); }
}

public interface ISyncSide : IDisposable
{
    string Label { get; }
    bool Reachable();
    long FreeSpace();   // -1 = unknown
    Task<Dictionary<string, FileSig>> Snapshot(CancellationToken ct);
    Task<string?> Hash(string rel, CancellationToken ct);
    Task<FileSig?> Stat(string rel, CancellationToken ct);
    Task<SyncRead> OpenRead(string rel, CancellationToken ct);
    // Writes to a temporary name, verifies against the source checksum, then puts it in place safely. Nothing is left half-written.
    // The WriteIntent says what may happen to an existing file: nothing (MustBeNew), or the verified atomic replace. There is no plain overwrite.
    Task Write(string rel, Stream src, long size, long mtimeTicks, Func<Task<string?>> sourceSha, Action<long>? onBytes, WriteIntent intent, CancellationToken ct);
    Task<bool> Rename(string from, string to, CancellationToken ct);   // false = not possible (missing source or the target exists)
    Task Archive(string rel, string stamp, CancellationToken ct);      // copy the current file into .moveit-sync-trash (keeps the old version before it is replaced)
    Task Trash(string rel, string stamp, CancellationToken ct);        // move into .moveit-sync-trash, never erase
}

// Hashes everything that is read through it.
public sealed class HashingStream : Stream
{
    readonly Stream inner; readonly IncrementalHash h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); string? final;
    public HashingStream(Stream s) { inner = s; }
    public string Result() => final ??= Convert.ToHexString(h.GetHashAndReset());
    public override int Read(byte[] b, int o, int c) { int r = inner.Read(b, o, c); if (r > 0) h.AppendData(b, o, r); return r; }
    public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) { int r = await inner.ReadAsync(m, ct); if (r > 0) h.AppendData(m.Span[..r]); return r; }
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    protected override void Dispose(bool d) { if (d) { inner.Dispose(); h.Dispose(); } base.Dispose(d); }
}

// Reads exactly `left` bytes of a connection and then reports end-of-stream; the connection itself stays open for the next message.
sealed class LimitedReadStream : Stream
{
    readonly Stream inner; long left;
    public LimitedReadStream(Stream s, long n) { inner = s; left = n; }
    public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default)
    {
        if (left <= 0) return 0;
        int r = await inner.ReadAsync(m[..(int)Math.Min(m.Length, left)], ct);
        if (r == 0) throw new IOException("Connection lost"); left -= r; return r;
    }
    public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    protected override void Dispose(bool d) { base.Dispose(d); }   // never closes the connection
}

// What a folder looks like for sync. Shared by the local side and by the server that answers the other laptop, so both apply the same filters.
public static class SyncScan
{
    public const string Trash = ".moveit-sync-trash";

    public static Dictionary<string, FileSig> Snapshot(string root, CancellationToken ct)
    {
        var d = new Dictionary<string, FileSig>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return d;
        foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith(Trash, StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".moveit-tmp", StringComparison.OrdinalIgnoreCase) || rel.Contains(".moveit-part-", StringComparison.OrdinalIgnoreCase) || Sensitive.IsBlockedFile(f) || rel.Split('/').Any(x => Sensitive.IsBlockedDir(x))) continue;
            try { var fi = new FileInfo(f); d[rel] = new FileSig(fi.Length, fi.LastWriteTimeUtc.Ticks); } catch { }
        }
        return d;
    }

    // Only real links count (symbolic links and junctions), not cloud placeholders (OneDrive), which are other kinds of reparse points.
    public static bool IsLink(string dir)
    {
        try { return new DirectoryInfo(dir).LinkTarget != null; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    /// null = fine. The folder itself and every folder above it (except the drive) must not be a link: a link would send the sync somewhere else.
    public static string? LinkProblem(string path)
    {
        try
        {
            var cur = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var top = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(cur) ?? "");
            while (cur.Length > top.Length)
            {
                if (Directory.Exists(cur) && IsLink(cur)) return "Not allowed: " + cur + " is a link to another place. Choose the real folder instead.";
                var up = Path.GetDirectoryName(cur); if (string.IsNullOrEmpty(up)) break; cur = up;
            }
            return null;
        }
        catch { return "This folder could not be checked: " + path; }
    }

    // The file itself must not be a link either (another program could swap a normal file for a link that points outside the folder).
    public static void EnsureLeafNotLink(string path)
    {
        try { if (new FileInfo(path).LinkTarget != null) throw new IOException("This file is a link to another place, so it was not touched: " + Path.GetFileName(path)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
    }

    // A leftover temp file is only reused or removed if it is an ordinary file. A link (or a folder) at that name stops the copy.
    public static void PrepareTemp(string tmp, bool keepExisting)
    {
        EnsureLeafNotLink(tmp);
        if (Directory.Exists(tmp)) throw new IOException("A folder has the name of the temporary file, so nothing was copied: " + Path.GetFileName(tmp));
        if (!keepExisting && File.Exists(tmp)) File.Delete(tmp);   // an ordinary old partial copy; the new one is then created with CreateNew, which never follows or replaces anything
    }

    // Before anything is read or written below root: the root and every existing folder between it and the file must be real folders, not links.
    public static void EnsureNoLinks(string root, string full)
    {
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (IsLink(b)) throw new IOException("The synced folder is a link to another place, so nothing was changed.");
        var dir = Path.GetDirectoryName(full); if (string.IsNullOrEmpty(dir)) return;
        var rest = Path.GetRelativePath(b, dir); if (rest == "." || rest.StartsWith("..")) return;
        var cur = b;
        foreach (var seg in rest.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, seg);
            if (!Directory.Exists(cur)) return;
            if (IsLink(cur)) throw new IOException("A folder on the way is a link to another place, so nothing was changed: " + seg);
        }
    }

    // Maps a relative path from the other side to a full path inside root. Anything that could leave the folder or hit a sensitive file is refused.
    public static string Resolve(string root, string rel, bool allowTrash = false)
    {
        if (string.IsNullOrWhiteSpace(rel) || rel.Contains(':') || rel.StartsWith('/') || rel.StartsWith('\\')) throw new InvalidOperationException("Bad path");
        var parts = rel.Replace('\\', '/').Split('/');
        foreach (var p in parts)
            if (p.Length == 0 || p == "." || p == ".." || Net.CleanSegment(p) != p || (!allowTrash && p.Equals(Trash, StringComparison.OrdinalIgnoreCase)) || Sensitive.IsBlockedDir(p)) throw new InvalidOperationException("Bad path");
        if (Sensitive.IsBlockedFile(rel)) throw new InvalidOperationException("Not allowed: sensitive file");
        var b = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        var full = Path.GetFullPath(Path.Combine(b, string.Join('\\', parts)));
        if (!full.StartsWith(b, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Bad path");
        return full;
    }
}

public sealed class LocalSide : ISyncSide
{
    readonly string root; public LocalSide(string root) { this.root = root; }
    public string Label => root;
    internal string Root => root;
    internal string FullPath(string rel) => P(rel);   // Resolve + link checks, for the receiver
    public bool Reachable() => Directory.Exists(root);
    public long FreeSpace() => Net.FreeSpace(root);
    public Task<Dictionary<string, FileSig>> Snapshot(CancellationToken ct) => Task.Run(() => SyncScan.Snapshot(root, ct), ct);
    string P(string rel) { var full = SyncScan.Resolve(root, rel); SyncScan.EnsureNoLinks(root, full); SyncScan.EnsureLeafNotLink(full); return full; }

    public Task<string?> Hash(string rel, CancellationToken ct) => Task.Run(() => Duplicates.Hash(P(rel)), ct);
    // "Not there" (null) is only ever the answer to a genuine not-found. A file that cannot be inspected (access denied, a bad path, a link on the way, a disk error) throws,
    // so it is never mistaken for a file that is gone. FileInfo.Exists would hide those errors, which is why the attributes are asked for instead.
    static bool Present(string p)
    {
        try
        {
            if ((File.GetAttributes(p) & FileAttributes.Directory) != 0) throw new IOException("A folder has the name of a file here, so the file was not touched: " + Path.GetFileName(p));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
    public Task<FileSig?> Stat(string rel, CancellationToken ct)
    {
        var p = P(rel);
        try { if (!Present(p)) return Task.FromResult<FileSig?>(null); var fi = new FileInfo(p); return Task.FromResult<FileSig?>(new FileSig(fi.Length, fi.LastWriteTimeUtc.Ticks)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Task.FromResult<FileSig?>(null); }
    }

    public Task<SyncRead> OpenRead(string rel, CancellationToken ct)
    {
        var full = P(rel);
        var fs = SafeFs.OpenRead(full);   // checked on the open handle: a link swapped in at the last moment is refused
        var hs = new HashingStream(fs);
        return Task.FromResult(new SyncRead { Stream = hs, Size = fs.Length, MTimeTicks = File.GetLastWriteTimeUtc(full).Ticks, Sha = () => Task.FromResult<string?>(hs.Result()) });
    }

    // Used by every route that is not the group engine (older two-folder pairs, laptop-to-laptop, conflict resolution): the same rules as WriteResumable,
    // without continuing from a partial copy. A file is written where nothing exists, or swapped in by the verified atomic replace. Nothing else.
    public Task Write(string rel, Stream src, long size, long mtimeTicks, Func<Task<string?>> sourceSha, Action<long>? onBytes, WriteIntent intent, CancellationToken ct)
        => WriteResumable(rel, src, size, mtimeTicks, sourceSha, ct, intent.MustBeNew, intent.Replaces, intent.ArchiveStamp, intent.ExpectHash, onBytes, false);

    // Like Write, but (allowResume) a big file that was interrupted (stopped, power cut, locked by another program) keeps its partial ".moveit-tmp" and the next
    // run continues from there. The partial is only trusted after it was compared byte for byte with the start of the CURRENT source file; if they differ the
    // copy starts over. The final checksum covers the whole file.
    // mustBeNew: the target did not exist when the plan was made; a file that appeared since is never replaced (File.Move without overwrite is checked by Windows itself).
    // replaces + archiveStamp + expectHash: the target is swapped in ONE atomic step (File.Replace) that moves the old file into the sync trash. Those bytes are then hashed;
    // if they are not the version the plan inspected, the swap is undone, so a change made by another program at any moment before the swap is never lost (see Commit).
    // The temporary file is created with CreateNew, or an existing partial is opened exclusively, and is checked on the open handle (SafeFs): there is no path check followed by a separate open.
    public async Task WriteResumable(string rel, Stream src, long size, long mtimeTicks, Func<Task<string?>> sourceSha, CancellationToken ct, bool mustBeNew = false, FileSig? replaces = null, string? archiveStamp = null, string? expectHash = null, Action<long>? onBytes = null, bool allowResume = true)
    {
        // Rule: a file is only ever written where nothing exists (mustBeNew), or by the verified atomic swap. There is no other way to replace a file.
        var intent = new WriteIntent(mustBeNew, replaces, archiveStamp, expectHash);
        if (!intent.Valid) throw new InvalidOperationException("Replacing a file needs the inspected version, its content hash and an archive name.");
        var dst = P(rel); var tmp = dst + ".moveit-tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        bool discard = !allowResume || size < Net.ResumeMin;   // small files (and every non-resumable write) are simply copied again
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20); var cmp = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long got = 0;
            long have = 0;
            async Task<int> ReadFull(Stream st, byte[] b, int n)
            {
                int t = 0; while (t < n) { int r = await st.ReadAsync(b.AsMemory(t, n - t), ct); if (r == 0) break; t += r; }
                return t;
            }
            FileStream? o = null;
            try
            {
                if (!discard) { try { o = SafeFs.OpenPartial(tmp); } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { o = null; } }
                if (o != null) { have = o.Length; if (have == 0 || have >= size) { o.SetLength(0); have = 0; } }   // an old partial that cannot be continued is emptied through its own handle
                else { SyncScan.PrepareTemp(tmp, false); o = SafeFs.CreateTemp(tmp); }   // an ordinary stale file is removed first; a link or a folder there stops the copy; CreateNew never follows or replaces
                if (have > 0)
                {
                    bool same = true;
                    while (got < have)
                    {
                        int n = (int)Math.Min(buf.Length, have - got);
                        int a = await ReadFull(src, buf, n), b = await ReadFull(o, cmp, n);
                        if (a != n || b != n || !buf.AsSpan(0, n).SequenceEqual(cmp.AsSpan(0, n))) { same = false; break; }
                        h.AppendData(buf, 0, n); got += n;
                    }
                    if (!same)   // the partial copy is not the start of this file any more: start over
                    {
                        if (!src.CanSeek) { discard = true; throw new PartialDiscardedException(); }   // the source cannot rewind: the partial is deleted and the caller opens the source again
                        src.Seek(0, SeekOrigin.Begin); o.SetLength(0); o.Seek(0, SeekOrigin.Begin); h.GetHashAndReset(); got = 0;
                    }
                    else o.Seek(have, SeekOrigin.Begin);
                }
                int r;
                while ((r = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0) { await o.WriteAsync(buf.AsMemory(0, r), ct); h.AppendData(buf, 0, r); got += r; onBytes?.Invoke(r); }
                await o.FlushAsync(ct);
                if (got != size) { discard = true; throw new IOException("The file changed while it was being copied. It will be tried again at the next sync."); }
                var expected = await sourceSha();
                if (expected != null && !string.Equals(expected, Convert.ToHexString(h.GetHashAndReset()), StringComparison.OrdinalIgnoreCase)) { discard = true; throw new IOException("Checksum mismatch: the copy was discarded."); }
                SafeFs.SetWriteTime(o, tmp, mtimeTicks);   // through the handle that wrote the file
            }
            finally { if (o != null) await o.DisposeAsync(); }
            try { Commit(rel, tmp, intent); }
            catch (IOException) { discard = true; throw; }   // the new copy is thrown away; the folder is exactly as it was
        }
        catch (Exception ex) when (discard || ex is not (OperationCanceledException or IOException)) { Net.TryDelete(tmp); throw; }   // an interruption keeps the partial file for the next run
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); System.Buffers.ArrayPool<byte>.Shared.Return(cmp); }
    }

    // THE one place where a finished temporary file becomes the real file. Used by the local engines and by the receiver that answers the other laptop.
    internal void Commit(string rel, string tmp, WriteIntent intent)
    {
        var dst = P(rel);
        SyncScan.EnsureLeafNotLink(tmp);   // the temporary file is closed now; it must still be the ordinary file that was written
        if (intent.MustBeNew)
        {
            try { File.Move(tmp, dst, false); }
            catch (IOException) when (File.Exists(dst) || Directory.Exists(dst)) { throw new SyncChangedException("exists", "A file with this name appeared in the folder while syncing, so it was not replaced. It will be looked at again at the next sync."); }
            if (SafeFs.IsLinkAt(dst)) { try { File.Delete(dst); } catch { } throw new IOException("A link was put in place of the new file while syncing, so it was removed and nothing was written."); }
            return;
        }
        // The ONLY way an existing file is replaced: one atomic swap that moves the old file into the sync trash. If that is not possible, nothing is changed.
        var arch = TrashPath(rel, intent.ArchiveStamp!);
        if (File.Exists(arch) || Directory.Exists(arch)) throw new SyncChangedException("exists", "An archived version with this name already exists, so nothing was replaced.");
        Directory.CreateDirectory(Path.GetDirectoryName(arch)!);
        var fi = new FileInfo(dst); FileSig? now = fi.Exists ? new FileSig(fi.Length, fi.LastWriteTimeUtc.Ticks) : null;
        if (now == null || !FolderSync.SameSig(now, intent.Replaces!)) throw new SyncChangedException("changed", "This file changed in the folder while syncing, so it was not replaced. It will be looked at again at the next sync.");   // quick check only; the hash below is the proof
        File.Replace(tmp, dst, arch, true);   // no try/catch and no fallback: a failure leaves the file as it was
        // Windows moved the old file into the sync trash in the same step: these are exactly the bytes that were replaced.
        string? got2 = null; try { got2 = Duplicates.Hash(arch); } catch { }
        bool linked = SafeFs.IsLinkAt(dst);   // a link swapped in for the temporary file just before the swap
        if (linked || !string.Equals(got2, intent.ExpectHash, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Replace(arch, dst, null, true); }   // put the older file back; the new copy is simply tried again at the next sync
            catch { throw new IOException("This file changed while syncing and could not be put back automatically. The version that was replaced is saved in the sync trash: " + arch); }
            throw new SyncChangedException("changed", linked ? "A link was put in place of the new file while syncing, so the change was undone and nothing was lost." : "This file changed in the folder while syncing, so the change was undone and nothing was lost. It will be looked at again at the next sync.");
        }
    }

    public Task<bool> Rename(string from, string to, CancellationToken ct)
    {
        try
        {
            var a = P(from); var b = P(to);
            if (!File.Exists(a) || File.Exists(b)) return Task.FromResult(false);
            Directory.CreateDirectory(Path.GetDirectoryName(b)!); File.Move(a, b); return Task.FromResult(true);
        }
        catch { return Task.FromResult(false); }
    }

    string TrashPath(string rel, string stamp)
    {
        var t = Path.Combine(root, SyncScan.Trash, stamp, rel.Replace('/', Path.DirectorySeparatorChar));
        SyncScan.EnsureNoLinks(root, t);   // the sync trash gets the same link check as every other place
        SyncScan.EnsureLeafNotLink(t);
        return t;
    }
    public Task Archive(string rel, string stamp, CancellationToken ct)
    {
        var p = P(rel); if (!Present(p)) return Task.CompletedTask;
        var t = TrashPath(rel, stamp); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(p, t, false); return Task.CompletedTask;   // never over an older archived version
    }
    public Task Trash(string rel, string stamp, CancellationToken ct)
    {
        var p = P(rel); if (!Present(p)) return Task.CompletedTask;
        var t = TrashPath(rel, stamp); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Move(p, t, false); return Task.CompletedTask;   // never over an older archived version
    }
    public void Dispose() { }
}

// A folder on the other laptop. One connection, one request at a time. The other laptop must be on its Receive screen with the same code
// AND must have allowed Folder Sync for one chosen folder (Settings > "Allow Folder Sync on this laptop").
public sealed class RemoteSide : ISyncSide
{
    readonly TcpClient c; readonly Stream s; readonly SemaphoreSlim gate = new(1, 1);
    public string PeerName { get; private set; } = ""; public string RootName { get; private set; } = ""; public bool Encrypted { get; private set; }
    long free = -1; bool broken;
    // Only a receiver that applies the same safe-write rules (protected temp file, verified replace, unique archive, link checks) may be written to.
    // An older Move It answers without "safe": it is still read from, but nothing is ever sent to it.
    bool safeReceiver;
    const int SafeLevel = 2;
    static IOException OlderPeer() => new IOException("The other laptop runs an older Move It that cannot replace files safely. Update Move It there, then sync again. Nothing was changed.");
    void RequireSafe() { if (!safeReceiver) throw OlderPeer(); }
    static string Explain(string why) => why switch
    {
        "space" => "Not enough space on the other laptop",
        "checksum" => "Checksum mismatch: the other laptop discarded the copy.",
        "exists" => "A file with this name appeared on the other laptop while syncing, so it was not replaced. It will be looked at again at the next sync.",
        "changed" => "This file changed on the other laptop while syncing, so it was not replaced. It will be looked at again at the next sync.",
        _ => why
    };

    RemoteSide(TcpClient c, Stream s) { this.c = c; this.s = s; }
    public string Label => $"{PeerName}: {RootName}";
    public bool Reachable() => !broken && c.Connected;
    public long FreeSpace() => free;

    public static async Task<RemoteSide> Connect(string host, string code, CancellationToken ct)
    {
        var (c, s, secure) = await Net.OpenAsync(host, code, ct);
        try
        {
            await Net.SendMsg(s, new { code, mode = "sync", v = 2, name = Environment.MachineName }, ct);
            var r = await Net.RecvFirst(s, secure, ct);
            if (!r.GetProperty("ok").GetBoolean())
            {
                var why = r.TryGetProperty("reason", out var w) ? w.GetString() : "";
                throw new Exception(why == "sync-off" ? "The other laptop has not allowed Folder Sync. There, open Settings > \"Allow Folder Sync on this laptop\" first."
                    : why == "busy" ? "The other laptop is already syncing." : why == "code" ? "Wrong pairing code" : "The other laptop refused Folder Sync (older Move It?).");
            }
            var side = new RemoteSide(c, s) { Encrypted = secure };
            side.PeerName = r.TryGetProperty("name", out var n) ? n.GetString() ?? "Laptop" : "Laptop";
            side.RootName = r.TryGetProperty("root", out var rn) ? rn.GetString() ?? "folder" : "folder";
            side.free = r.TryGetProperty("free", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt64() : -1;
            side.safeReceiver = r.TryGetProperty("safe", out var sf) && sf.ValueKind == JsonValueKind.Number && sf.GetInt32() >= SafeLevel;
            return side;
        }
        catch { c.Dispose(); throw; }
    }

    async Task<JsonElement> Call(object msg, CancellationToken ct)
    {
        try { await Net.SendMsg(s, msg, ct); var r = await Net.RecvMsg(s, ct); return r; }
        catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException) { broken = true; throw new IOException("Connection to the other laptop was lost."); }
    }
    static string Err(JsonElement r) => r.TryGetProperty("reason", out var w) ? w.GetString() ?? "failed" : "failed";

    public async Task<Dictionary<string, FileSig>> Snapshot(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var d = new Dictionary<string, FileSig>(StringComparer.OrdinalIgnoreCase); int skip = 0;
            while (true)
            {
                var r = await Call(new { t = "list", skip, take = 2000 }, ct);
                if (!r.GetProperty("ok").GetBoolean()) throw new IOException(Err(r));
                foreach (var e in r.GetProperty("files").EnumerateArray()) { d[e.GetProperty("p").GetString()!] = new FileSig(e.GetProperty("s").GetInt64(), e.GetProperty("m").GetInt64()); skip++; }
                if (!r.GetProperty("more").GetBoolean()) break;
            }
            return d;
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Hash(string rel, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { var r = await Call(new { t = "hash", path = rel }, ct); return r.GetProperty("ok").GetBoolean() ? r.GetProperty("sha").GetString() : null; }
        finally { gate.Release(); }
    }

    public async Task<FileSig?> Stat(string rel, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { var r = await Call(new { t = "stat", path = rel }, ct); return r.GetProperty("ok").GetBoolean() ? new FileSig(r.GetProperty("s").GetInt64(), r.GetProperty("m").GetInt64()) : null; }
        finally { gate.Release(); }
    }

    // The request stays locked until the caller disposes the SyncRead (the bytes and the checksum trailer are part of the same exchange).
    public async Task<SyncRead> OpenRead(string rel, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var r = await Call(new { t = "get", path = rel }, ct);
            if (!r.GetProperty("ok").GetBoolean()) throw new IOException(Err(r));
            long size = r.GetProperty("s").GetInt64(), m = r.GetProperty("m").GetInt64();
            var lim = new LimitedReadStream(s, size); string? trailer = null; bool read = false;
            return new SyncRead
            {
                Stream = lim, Size = size, MTimeTicks = m,
                Sha = async () => { if (!read) { read = true; try { var t = await Net.RecvMsg(s, ct); trailer = t.TryGetProperty("sha", out var x) ? x.GetString() : null; } catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException) { broken = true; throw; } } return trailer; },
                Release = () => { if (!read) broken = true; gate.Release(); }   // stopped before the trailer: the connection is out of step and must not be reused
            };
        }
        catch { gate.Release(); throw; }
    }

    public async Task Write(string rel, Stream src, long size, long mtimeTicks, Func<Task<string?>> sourceSha, Action<long>? onBytes, WriteIntent intent, CancellationToken ct)
    {
        RequireSafe();
        if (!intent.Valid) throw new InvalidOperationException("Replacing a file needs the inspected version, its content hash and an archive name.");
        await gate.WaitAsync(ct);
        try
        {
            bool wantRs = size >= Net.ResumeMin;   // big files may continue from a partial copy on the other laptop (it answers \"off\")
            int rsFlag = wantRs ? 1 : 0;
            // The other laptop is told what may happen to an existing file: nothing (new), or the verified replace of exactly the version that was inspected.
            object put = intent.MustBeNew
                ? new { t = "put", path = rel, s = size, m = mtimeTicks, rs = rsFlag, mode = "new" }
                : new { t = "put", path = rel, s = size, m = mtimeTicks, rs = rsFlag, mode = "replace", rsz = intent.Replaces!.Size, rmt = intent.Replaces.MTimeTicks, stamp = intent.ArchiveStamp, xh = intent.ExpectHash };
            var ready = await Call(put, ct);
            if (!ready.GetProperty("ok").GetBoolean()) throw new IOException(Explain(Err(ready)));   // refused before any byte was sent: the exchange is still in step
            long off = wantRs && ready.TryGetProperty("off", out var ov) && ov.ValueKind == JsonValueKind.Number ? Math.Clamp(ov.GetInt64(), 0, size) : 0;
            JsonElement done;
            try
            {
                var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20); long sent = 0;
                try
                {
                    while (sent < off)   // bytes the other laptop already holds: read through the (hashing) stream, do not send again
                    {
                        int r0 = await src.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, off - sent)), ct);
                        if (r0 == 0) throw new IOException("The file changed while it was being copied. It will be tried again at the next sync.");
                        sent += r0;
                    }
                    if (off > 0) onBytes?.Invoke(off);
                    while (sent < size)
                    {
                        int r = await src.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, size - sent)), ct);
                        if (r == 0) throw new IOException("The file changed while it was being copied. It will be tried again at the next sync.");
                        await s.WriteAsync(buf.AsMemory(0, r), ct); sent += r; onBytes?.Invoke(r);
                    }
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
                await s.FlushAsync(ct);
                var sha = await sourceSha();
                done = await Call(new { t = "end", sha }, ct);
            }
            catch { broken = true; throw; }   // bytes were already on the wire: if anything fails before the answer arrives, the exchange is out of step and this connection is finished
            // The answer arrived, so the exchange is in step: a refusal ("the file changed", "a file appeared") fails this one file and the sync continues with the next.
            if (!done.GetProperty("ok").GetBoolean()) throw new IOException(Explain(Err(done)));
        }
        finally { gate.Release(); }
    }

    async Task<bool> Simple(object msg, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { var r = await Call(msg, ct); return r.GetProperty("ok").GetBoolean(); }
        finally { gate.Release(); }
    }
    public Task<bool> Rename(string from, string to, CancellationToken ct) { RequireSafe(); return Simple(new { t = "rename", from, to }, ct); }
    public async Task Archive(string rel, string stamp, CancellationToken ct) { RequireSafe(); if (!await Simple(new { t = "archive", path = rel, stamp }, ct)) throw new IOException("Could not keep the old version on the other laptop"); }
    public async Task Trash(string rel, string stamp, CancellationToken ct) { RequireSafe(); if (!await Simple(new { t = "trash", path = rel, stamp }, ct)) throw new IOException("Could not move the file to the sync trash on the other laptop"); }

    public void Dispose()
    {
        try { if (!broken) Net.SendMsg(s, new { t = "bye" }, CancellationToken.None).Wait(500); } catch { }
        try { c.Dispose(); } catch { }
    }
}

// Receiver side of Folder Sync: answers the other laptop, but ONLY inside the one folder the user allowed on this laptop.
// Nothing is deleted (trash only), nothing outside the folder is touched, sensitive files are refused.
// Phase 7.4: every file operation below goes through a LocalSide, the same code as local sync (protected temporary file, verified atomic replace that
// archives the old version under a unique name, no overwriting move or copy, links refused). The receiver has no filesystem logic of its own.
public static class SyncHost
{
    public static string? Root;   // set only while the user has allowed Folder Sync on this laptop (Settings); null = refuse everything
    static int busy;
    public static event Action<string>? Activity;   // short text for the UI ("Folder Sync: 12 files received")

    // Answers a request that only touches the filesystem. A refusal is an ordinary answer; the answer is sent by the caller, outside this guard,
    // so a broken connection is never mistaken for a refused file.
    static async Task<object> Guard(Func<Task<object>> op)
    {
        try { return await op(); }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException or NotSupportedException)
        { return new { ok = false, reason = ex is SyncChangedException sc ? sc.Reason : "refused" }; }
    }

    public static async Task Serve(Stream s, string deviceName, string peer, CancellationToken ct)
    {
        var root = Root;
        if (root == null || !Directory.Exists(root)) { await Net.SendMsg(s, new { ok = false, reason = "sync-off" }, ct); return; }
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) { await Net.SendMsg(s, new { ok = false, reason = "busy" }, ct); return; }
        try
        {
            using var side = new LocalSide(root);
            // safe = 2: this receiver applies the Phase 7.4 write rules. A sender that does not see it (an older Move It) does not send files here.
            await Net.SendMsg(s, new { ok = true, v = 2, sync = 1, safe = 2, name = deviceName, root = Path.GetFileName(root.TrimEnd('\\')) is { Length: > 0 } n ? n : root, free = Net.FreeSpace(root) }, ct);
            Activity?.Invoke($"Folder Sync with {peer}: connected");
            List<(string p, FileSig sig)>? snap = null; int copied = 0;
            while (!ct.IsCancellationRequested)
            {
                if (Root == null) { await Net.SendMsg(s, new { ok = false, reason = "sync-off" }, ct); return; }   // the user switched it off meanwhile
                var m = await Net.RecvMsg(s, ct); var t = m.GetProperty("t").GetString();
                string Path_() => m.GetProperty("path").GetString() ?? "";
                try
                {
                    switch (t)
                    {
                        case "bye": Activity?.Invoke($"Folder Sync with {peer}: finished ({copied} file(s) received)"); return;
                        case "list":
                            {
                                int skip = m.GetProperty("skip").GetInt32(), take = Math.Clamp(m.GetProperty("take").GetInt32(), 1, 2000);
                                if (skip == 0 || snap == null) snap = await Task.Run(() => SyncScan.Snapshot(root, ct).Select(kv => (kv.Key, kv.Value)).ToList(), ct);
                                var page = snap.Skip(skip).Take(take).Select(x => new { p = x.p, s = x.sig.Size, m = x.sig.MTimeTicks }).ToList();
                                await Net.SendMsg(s, new { ok = true, files = page, more = skip + page.Count < snap.Count }, ct); break;
                            }
                        case "stat":
                            {
                                var r = await Guard(async () => { var sg = await side.Stat(Path_(), ct); return sg != null ? (object)new { ok = true, s = sg.Size, m = sg.MTimeTicks } : new { ok = false, s = 0L, m = 0L }; });
                                await Net.SendMsg(s, r, ct); break;
                            }
                        case "hash":
                            {
                                var r = await Guard(async () => { var h = await side.Hash(Path_(), ct); return h != null ? (object)new { ok = true, sha = h } : new { ok = false, sha = "" }; });
                                await Net.SendMsg(s, r, ct); break;
                            }
                        case "get":
                            {
                                SyncRead? rd = null;
                                try { rd = await side.OpenRead(Path_(), ct); }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { rd = null; }
                                if (rd == null) { await Net.SendMsg(s, new { ok = false, reason = "unreadable", s = 0L, m = 0L }, ct); break; }
                                using (rd) await Get(s, rd, ct);
                                break;
                            }
                        case "put":
                            if (await Put(s, side, Path_(), m, ct)) copied++;
                            break;
                        case "rename":
                            {
                                var r = await Guard(async () => new { ok = await side.Rename(m.GetProperty("from").GetString() ?? "", m.GetProperty("to").GetString() ?? "", ct) });
                                await Net.SendMsg(s, r, ct); break;
                            }
                        case "archive":
                        case "trash":
                            {
                                var stamp = SafeFs.CleanStamp(m.GetProperty("stamp").GetString());   // full-length stamps are kept whole
                                var r = await Guard(async () => { if (t == "archive") await side.Archive(Path_(), stamp, ct); else await side.Trash(Path_(), stamp, ct); return new { ok = true }; });   // never over an older archived version
                                await Net.SendMsg(s, r, ct); break;
                            }
                        default: await Net.SendMsg(s, new { ok = false, reason = "unknown" }, ct); break;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or DirectoryNotFoundException or FileNotFoundException)
                { await Net.SendMsg(s, new { ok = false, reason = "refused" }, ct); }
            }
        }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    // The file was opened by LocalSide.OpenRead (links refused on the open handle); the checksum is taken from the same bytes that are sent.
    static async Task Get(Stream s, SyncRead rd, CancellationToken ct)
    {
        long size = rd.Size; await Net.SendMsg(s, new { ok = true, s = size, m = rd.MTimeTicks }, ct);
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            long sent = 0;
            while (sent < size)
            {
                int r = await rd.Stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, size - sent)), ct);
                if (r == 0) throw new IOException("File shrank while sending");   // the stream is now out of step: dropping the connection is the only safe answer
                await s.WriteAsync(buf.AsMemory(0, r), ct); sent += r;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
        await s.FlushAsync(ct);
        await Net.SendMsg(s, new { sha = await rd.Sha() }, ct);
    }

    static WriteIntent? ReadIntent(JsonElement m)
    {
        string mode = m.TryGetProperty("mode", out var mo) && mo.ValueKind == JsonValueKind.String ? mo.GetString() ?? "" : "";
        if (mode == "new") return WriteIntent.New;
        if (mode != "replace") return null;   // no mode (an older sender) = no write: a plain overwrite is never done here
        if (!m.TryGetProperty("rsz", out var z) || z.ValueKind != JsonValueKind.Number || !m.TryGetProperty("rmt", out var t) || t.ValueKind != JsonValueKind.Number) return null;
        var stamp = m.TryGetProperty("stamp", out var st) && st.ValueKind == JsonValueKind.String ? SafeFs.CleanStamp(st.GetString()) : null;
        var xh = m.TryGetProperty("xh", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
        var intent = new WriteIntent(false, new FileSig(z.GetInt64(), t.GetInt64()), stamp, xh);
        return intent.Valid ? intent : null;
    }

    static async Task<bool> Put(Stream s, LocalSide side, string rel, JsonElement m, CancellationToken ct)
    {
        long size = m.GetProperty("s").GetInt64(), mtimeTicks = m.GetProperty("m").GetInt64();
        bool wantRs = m.TryGetProperty("rs", out var rsx) && rsx.ValueKind == JsonValueKind.Number && rsx.GetInt32() == 1;
        var intent = ReadIntent(m);
        if (intent == null) { await Net.SendMsg(s, new { ok = false, reason = "refused" }, ct); return false; }
        long free = Net.FreeSpace(side.Root);
        if (size < 0 || (free >= 0 && size + (64L << 20) > free)) { await Net.SendMsg(s, new { ok = false, reason = "space" }, ct); return false; }

        // Look at the target now, before a single byte is sent: a file that appeared, or changed, is refused up front.
        string? refuse = null; string path = "";
        try
        {
            path = side.FullPath(rel);   // path rules + no link on the way + the file itself is not a link
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var cur = await side.Stat(rel, ct);
            if (intent.MustBeNew && cur != null) refuse = "exists";
            else if (!intent.MustBeNew && (cur == null || !FolderSync.SameSig(cur, intent.Replaces!))) refuse = "changed";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { refuse = "refused"; }
        if (refuse != null) { await Net.SendMsg(s, new { ok = false, reason = refuse }, ct); return false; }

        bool resumable = wantRs && size >= Net.ResumeMin;
        // A partial copy is named after the exact source version (mtime + size): if the file changed on the other side, the old partial is never reused.
        var tmp = resumable ? $"{path}.moveit-part-{mtimeTicks}-{size}" : path + ".moveit-tmp";
        long off = 0; bool ok = false, keep = false;
        FileStream? o = null;
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            // The temporary file is opened BEFORE the sender is told how much is already there, and stays open (exclusive) until the copy is finished:
            // created with CreateNew, or an existing partial opened and checked on its handle. No path check is followed by a separate open.
            try
            {
                if (resumable)
                {
                    var dir = Path.GetDirectoryName(path)!; var name = Path.GetFileName(path);
                    foreach (var old in Directory.EnumerateFiles(dir, name + ".moveit-part-*"))   // partials of other versions of this file are obsolete
                        if (!string.Equals(old, tmp, StringComparison.OrdinalIgnoreCase)) Net.TryDelete(old);
                    try { o = SafeFs.OpenPartial(tmp); } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { o = null; }
                    if (o != null)
                    {
                        long have = o.Length;
                        if (have > 0 && have <= size)
                        {
                            // the final checksum must cover the whole file, not only the new part
                            var buf0 = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20); long read = 0;
                            try { while (read < have) { int r = await o.ReadAsync(buf0.AsMemory(0, (int)Math.Min(buf0.Length, have - read)), ct); if (r == 0) break; h.AppendData(buf0, 0, r); read += r; } }
                            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf0); }
                            if (read == have) { off = have; o.Seek(have, SeekOrigin.Begin); }
                            else { h.GetHashAndReset(); o.SetLength(0); o.Seek(0, SeekOrigin.Begin); }
                        }
                        else { o.SetLength(0); }
                    }
                }
                if (o == null) { SyncScan.PrepareTemp(tmp, false); o = SafeFs.CreateTemp(tmp); }   // a link or a folder at that name stops here
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (o != null) { await o.DisposeAsync(); o = null; }
                await Net.SendMsg(s, new { ok = false, reason = "refused" }, ct); return false;
            }

            await Net.SendMsg(s, resumable ? (object)new { ok = true, off } : new { ok = true }, ct);
            var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                long left = size - off;
                while (left > 0) { int r = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), ct); if (r == 0) throw new IOException("Connection lost"); await o.WriteAsync(buf.AsMemory(0, r), ct); h.AppendData(buf, 0, r); left -= r; }
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
            await o.FlushAsync(ct);
            var trailer = await Net.RecvMsg(s, ct);
            var want = trailer.TryGetProperty("sha", out var x) ? x.GetString() : null;
            if (want != null && !string.Equals(want, Convert.ToHexString(h.GetHashAndReset()), StringComparison.OrdinalIgnoreCase)) { await o.DisposeAsync(); o = null; await Net.SendMsg(s, new { ok = false, reason = "checksum" }, ct); return false; }   // bad partial: discarded, next try starts from 0
            SafeFs.SetWriteTime(o, tmp, mtimeTicks);   // through the handle that wrote the file
            await o.DisposeAsync(); o = null;
            try { side.Commit(rel, tmp, intent); }   // the same verified replace as local sync: unique archive, hash check of the replaced bytes, undone on mismatch
            catch (SyncChangedException sce) { await Net.SendMsg(s, new { ok = false, reason = sce.Reason }, ct); return false; }   // the new copy is discarded, the folder is as it was
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { await Net.SendMsg(s, new { ok = false, reason = "failed" }, ct); return false; }
            ok = true;
            await Net.SendMsg(s, new { ok = true }, ct);
            return true;
        }
        catch (IOException) { keep = resumable; throw; }   // connection dropped: keep the partial so the next sync continues
        finally { if (o != null) await o.DisposeAsync(); if (!ok && !keep) Net.TryDelete(tmp); }
    }
}
