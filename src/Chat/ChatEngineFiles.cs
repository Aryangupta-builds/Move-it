using System.Collections.Concurrent;
using System.Text.Json;

namespace MoveIt;

// Local Chat, one-to-one file transfer (Phase 6B) inside the encrypted session. The receiver pulls: nothing is saved until AcceptFile is called.
// foffer (name, size, hash) -> fget (offset) <-> fchunk -> fdone; fcancel stops it. Calling AcceptFile again after a break resumes.
public static partial class ChatEngine
{
    sealed class FileOut { public required string Peer, Path; public long Size, Next, BusyUntil; public bool OneView; }
    sealed class FileIn { public required string Peer, Name, Sha; public long Size, Done; public bool OneView; public volatile bool Accepted, Finishing; }
    static readonly ConcurrentDictionary<string, FileOut> filesOut = new();
    static readonly ConcurrentDictionary<string, FileIn> filesIn = new();   // key: peer/id

    /// device, transfer id, name, bytes done, size, state: offered | receiving | sending | received | sent | cancelled | failed
    public static event Action<string, string, string, long, long, string>? FileChanged;

    static string FileRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat-files");
    static string PartDir => Path.Combine(FileRoot, "parts");
    static string PartKey(string peer, string sha) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(peer + sha))).Substring(0, 32);
    static readonly ConcurrentDictionary<string, byte> ovFiles = new();   // peer/id of a one-view picture (this session): the page draws it differently

    /// is this transfer a one-view picture?
    public static bool IsOneViewFile(string peer, string id) => ovFiles.ContainsKey(peer + "/" + id) || ChatOneViewFiles.Exists(peer, id);

    const string RemoteFilesOff = "Files are not sent over remote access (it is slow and uses internet data). Turn on \"Allow files over remote access\" in Remote access, or use the same local network. Nothing was sent.";

    static Session? Live(string peer) { lock (gate) return sessions.TryGetValue(peer, out var s) ? s : null; }

    const long UntilFilesDone = 1;   // a bgUntil value: stay only while a transfer needs it
    public static bool FilesBusy => filesIn.Values.Any(f => f.Accepted || f.Finishing) || filesOut.Values.Any(o => o.BusyUntil > Environment.TickCount64);

    /// devices with a file moving now, with the part done (0..1)
    public static Dictionary<string, double> TransferProgress()
    {
        var all = filesIn.Values.Where(f => f.Accepted).Select(f => (f.Peer, f.Done, f.Size))
            .Concat(filesOut.Values.Where(o => o.BusyUntil == long.MaxValue).Select(o => (o.Peer, Done: o.Next, o.Size)));
        return all.GroupBy(x => x.Peer).ToDictionary(g => g.Key, g => g.Sum(x => (double)x.Done) / Math.Max(1.0, g.Sum(x => (double)x.Size)));
    }

    /// cancels one device's moving and waiting transfers; other devices continue
    public static async Task CancelPeerFiles(string peer)
    {
        var ids = filesIn.Where(p => p.Value.Peer == peer && p.Value.Accepted && !p.Value.Finishing).Select(p => p.Key.Substring(peer.Length + 1))
            .Concat(filesOut.Where(p => p.Value.Peer == peer && p.Value.BusyUntil > Environment.TickCount64).Select(p => p.Key)).ToList();
        foreach (var id in ids) await CancelFile(peer, id);
    }

    /// the person sent or accepted a file: keep running until it is done, even if the page or window is closed
    static void HoldForFiles() { if (!BackgroundActive) StartBackground(-1, out _); }

    public static string ReceivedDir => Path.Combine(FileRoot, "received");
    public static string? OutPath(string id) => filesOut.TryGetValue(id, out var o) ? o.Path : null;

    public static Task<string?> OfferFile(string peer, string path) => OfferFileCore(peer, path, false);

    /// a picture sent as ONE-VIEW (Phase 8D): the other device keeps it sealed and shows it once inside Move It. Only a picture (JPEG, PNG, GIF, BMP, WebP) up to 20 MB, and only to a device that
    /// understands it (an older version would save it as a normal file, so it is not offered one). The original file on this laptop is never changed or deleted.
    public static async Task<string?> OfferOneViewImage(string peer, string path)
    {
        var s = Live(peer);
        if (s == null || !Paired(peer)) return "The device is not connected. Open the chat on both devices.";
        try
        {
            if (!ChatOneViewFiles.IsImageName(path)) return "Only pictures (JPG, PNG, GIF, BMP, WebP) can be sent as one-view.";
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) return "That file cannot be read.";
            if (info.Length > ChatOneViewFiles.MaxBytes) return "A one-view picture can be at most 20 MB.";
            var head = new byte[16];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { if (fs.Read(head, 0, head.Length) < 12) return "That is not a picture Move It can show."; }
            if (!ChatOneViewFiles.LooksLikeImage(head)) return "That is not a picture Move It can show.";
            if (!await PeerHas(s, "fov1")) return "That device runs an older Move It that cannot keep a picture as one-view (it would save it as a normal file). Update Move It on it, then try again. Nothing was sent.";
        }
        catch (Exception ex) { return Friendly(ex); }
        return await OfferFileCore(peer, path, true);
    }

    static async Task<string?> OfferFileCore(string peer, string path, bool oneView)
    {
        var s = Live(peer);
        if (s == null || !Paired(peer)) return "The device is not connected. Open the chat on both devices.";
        if (s.Link == "remote" && !ChatRemote.FilesAllowed) return RemoteFilesOff;
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var size = new FileInfo(path).Length;
            var sha = await Task.Run(() => ChatFiles.Sha256(path));
            filesOut[id] = new FileOut { Peer = peer, Path = path, Size = size, BusyUntil = Environment.TickCount64 + 600_000, OneView = oneView };   // an unanswered offer holds for 10 minutes
            if (oneView) ovFiles[peer + "/" + id] = 1;
            HoldForFiles();
            FileChanged?.Invoke(peer, id, Path.GetFileName(path), 0, size, "waiting");
            if (oneView) await Send(s, new { t = "foffer", id, name = Path.GetFileName(path), size, sha, ov = 1 });
            else await Send(s, new { t = "foffer", id, name = Path.GetFileName(path), size, sha });
            return null;
        }
        catch (Exception ex) { return Friendly(ex); }
    }

    public static async Task<string?> AcceptFile(string peer, string id)
    {
        var s = Live(peer);
        if (s == null || !filesIn.TryGetValue(peer + "/" + id, out var f)) return "The device is not connected, or the offer is gone.";
        if (f.Finishing) return null;   // the received file is being checked
        try
        {
            var key = PartKey(peer, f.Sha);
            var off = ChatFiles.Offset(PartDir, key);
            Directory.CreateDirectory(PartDir);
            if (new DriveInfo(Path.GetPathRoot(FileRoot)!).AvailableFreeSpace < f.Size - off) return "There is not enough free space.";
            f.Accepted = true;
            HoldForFiles();
            if (off == f.Size && off > 0) { await Finish(s, peer, id, f, key); return null; }
            await Send(s, new { t = "fget", id, off });
            return null;
        }
        catch (Exception ex) { return Friendly(ex); }
    }

    public static async Task CancelFile(string peer, string id)
    {
        if (filesIn.TryRemove(peer + "/" + id, out var f)) ChatFiles.Cancel(PartDir, PartKey(peer, f.Sha));
        if (filesOut.TryGetValue(id, out var o) && o.Peer == peer) filesOut.TryRemove(id, out _);
        FileChanged?.Invoke(peer, id, f?.Name ?? "", 0, 0, "cancelled");
        if (Live(peer) is { } s) try { await Send(s, new { t = "fcancel", id }); } catch { }
    }

    static object Completed(string peer, string id, FileIn f, string key)
    {
        if (f.OneView)
        {
            // a one-view picture goes into the vault, never into a folder; the partial copy is overwritten with zeros afterwards
            var image = ChatFiles.ReadChecked(PartDir, key, f.Size, f.Sha, ChatOneViewFiles.MaxBytes);
            try { ChatOneViewFiles.Save(peer, id, f.Name, image); }
            finally { Array.Clear(image); }
            ChatFiles.DiscardPart(PartDir, key);
        }
        else ChatFiles.Finish(PartDir, key, f.Size, f.Sha, f.Name, Path.Combine(FileRoot, "received"));
        filesIn.TryRemove(peer + "/" + id, out _);
        FileChanged?.Invoke(peer, id, f.Name, f.Size, f.Size, "received");
        return new { t = "fdone", id };
    }

    static async Task Finish(Session s, string peer, string id, FileIn f, string key)
    {
        f.Finishing = true;
        try
        {
            var reply = await Task.Run(() => Completed(peer, id, f, key));
            try { await Send(s, reply); } catch { }   // the file is saved even if the connection is gone
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ChatVaultLockedException or System.Security.Cryptography.CryptographicException) { FileChanged?.Invoke(peer, id, f.Name, 0, f.Size, "failed"); }
        finally { f.Finishing = false; }
    }

    /// the connection ended: moving or waiting transfers become "failed", so Resume / Retry appears. Offers and partial files are kept.
    static void FilesInterrupted(string peer)
    {
        foreach (var (k, f) in filesIn)
            if (f.Peer == peer && f.Accepted && !f.Finishing) { f.Accepted = false; FileChanged?.Invoke(peer, k.Substring(peer.Length + 1), f.Name, 0, f.Size, "failed"); }
        foreach (var (id, o) in filesOut)
            if (o.Peer == peer) { o.BusyUntil = 0; FileChanged?.Invoke(peer, id, Path.GetFileName(o.Path), 0, o.Size, "failed"); }
    }

    /// File = this was a file frame. Free = an expected block, which does not count towards the flood limit.
    static async Task<(bool File, bool Free)> HandleFile(Session s, JsonElement r)
    {
        var t = S(r, "t");
        if (t is not ("foffer" or "fget" or "fchunk" or "fdone" or "fcancel")) return (false, false);
        var id = S(r, "id") ?? "";
        if (id.Length is 0 or > 64) return (true, false);
        var peer = s.Peer; var free = false;
        if (s.Link == "remote" && t is ("foffer" or "fget" or "fchunk") && !ChatRemote.FilesAllowed)   // files over remote are off (or were switched off): refuse, and stop one that was moving
        {
            if (t == "fchunk") await CancelFile(peer, id); else try { await Send(s, new { t = "fcancel", id }); } catch { }
            return (true, false);
        }
        try
        {
            filesIn.TryGetValue(peer + "/" + id, out var f);
            filesOut.TryGetValue(id, out var o);
            if (o != null && o.Peer != peer) o = null;
            if (t == "foffer" && f == null && filesIn.Values.Count(x => x.Peer == peer) < 20)
            {
                var name = S(r, "name") ?? ""; var sha = S(r, "sha") ?? ""; var size = r.GetProperty("size").GetInt64();
                var ov = L(r, "ov") == 1;   // a one-view picture (Phase 8D): only a picture up to 20 MB is taken, otherwise the offer is refused
                if (ov && (size <= 0 || size > ChatOneViewFiles.MaxBytes || !ChatOneViewFiles.IsImageName(name)))
                {
                    try { await Send(s, new { t = "fcancel", id }); } catch { }
                    return (true, false);
                }
                if (size >= 0 && sha.Length == 64 && sha.All(char.IsAsciiHexDigit) && name.Length <= 512)
                {
                    if (ov) ovFiles[peer + "/" + id] = 1;
                    filesIn[peer + "/" + id] = new FileIn { Peer = peer, Name = ChatFiles.SafeName(name), Sha = sha, Size = size, OneView = ov };
                    FileChanged?.Invoke(peer, id, ChatFiles.SafeName(name), 0, size, "offered");
                }
            }
            else if (t == "fget" && o != null)
            {
                var off = r.GetProperty("off").GetInt64();
                if (off < 0 || off > o.Size) return (true, false);
                var buf = new byte[(int)Math.Min(ChatFiles.Chunk, o.Size - off)];
                using (var src = new FileStream(o.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) { src.Position = off; src.ReadExactly(buf); }
                o.BusyUntil = long.MaxValue;
                free = off == o.Next; o.Next = off + buf.Length;
                await Send(s, new { t = "fchunk", id, off, data = Convert.ToBase64String(buf).Replace('+', '-').Replace('/', '_') });
                FileChanged?.Invoke(peer, id, Path.GetFileName(o.Path), o.Next, o.Size, "sending");
            }
            else if (t == "fchunk" && f is { Accepted: true })
            {
                var key = PartKey(peer, f.Sha); var off = r.GetProperty("off").GetInt64();
                if (off != ChatFiles.Offset(PartDir, key)) return (true, false);
                var data = Convert.FromBase64String((S(r, "data") ?? "").Replace('-', '+').Replace('_', '/'));
                if (data.Length == 0 && f.Size > 0) return (true, false);
                ChatFiles.Append(PartDir, key, off, f.Size, data, data.Length);
                free = true; var done = off + data.Length; f.Done = done;
                if (done == f.Size) _ = Finish(s, peer, id, f, key);   // not awaited: hashing a large file must not stop the read loop
                else { FileChanged?.Invoke(peer, id, f.Name, done, f.Size, "receiving"); await Send(s, new { t = "fget", id, off = done }); }
            }
            else if (t == "fdone" && o != null) { filesOut.TryRemove(id, out _); FileChanged?.Invoke(peer, id, Path.GetFileName(o.Path), o.Size, o.Size, "sent"); }
            else if (t == "fcancel") { filesIn.TryRemove(peer + "/" + id, out _); if (o != null) filesOut.TryRemove(id, out _); FileChanged?.Invoke(peer, id, f?.Name ?? "", 0, 0, "cancelled"); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            FileChanged?.Invoke(peer, id, "", 0, 0, "failed");
            if (filesIn.TryGetValue(peer + "/" + id, out var bad)) bad.Accepted = false;
            if (filesOut.TryGetValue(id, out var src2) && src2.Peer == peer) src2.BusyUntil = 0;
            if (t == "fget") try { await Send(s, new { t = "fcancel", id }); } catch { }   // our file cannot be read: do not leave the receiver waiting
        }
        return (true, free);
    }
}
