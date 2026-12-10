using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, one-view IMAGES (Phase 8D). A picture sent as one-view is never saved as a normal file: it goes into the vault (ChatVault.cs, AES-256-GCM, key wrapped by Windows DPAPI)
// under %LocalAppData%\MoveIt\chat-files\oneview\, and the only way to see it is the viewer inside Move It. Opening it ONCE removes both sealed files (the data first, after it was read) and
// shows the picture from memory only. Nothing is placed in Downloads, in the "received" folder or in a temporary file.
// Only pictures (JPEG, PNG, GIF, BMP, WebP) up to 20 MB are accepted: other kinds of file cannot be shown safely inside the app, so they cannot be one-view. An unopened picture is erased
// after 7 days counted from arrival (a clock set back erases, it never extends). The sender's own original file is never touched.
// What this cannot do: stop a photo or screenshot of the screen (Windows blocks capture of the window where it allows, ChatProtect), stop a copy that was in free disk space or in memory before
// it was erased (the sealed copy is overwritten with zeros before it is deleted, best effort: an SSD may keep old blocks), or erase what the sender already has.
public sealed record OvFileMeta(string Peer, string Id, string Name, long At, long Size);

public static class ChatOneViewFiles
{
    public const long MaxBytes = 20L << 20;
    const long ExpireMs = 7L * 86_400_000;
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static readonly string[] Exts = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat-files", "oneview");
    static long Ms() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static bool IsImageName(string? name) => name != null && Exts.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// the first bytes say it really is a picture of a kind the viewer can show (a renamed program or document is refused)
    public static bool LooksLikeImage(byte[] b)
    {
        if (b.Length < 12) return false;
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;                                           // JPEG
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;                          // PNG
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') return true;      // GIF
        if (b[0] == (byte)'B' && b[1] == (byte)'M') return true;                                                 // BMP
        return b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P';   // WebP
    }

    static string Key(string peer, string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(peer + "|" + id))).ToLowerInvariant().Substring(0, 32);
    static string DataPath(string key) => Path.Combine(Dir, key + ".miv");
    static string MetaPath(string key) => Path.Combine(Dir, key + ".mivm");

    static void WriteSealed(string path, string kind, string key, byte[] plain)
    {
        Directory.CreateDirectory(Dir);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ChatVault.Seal(kind, key, plain));
        File.Move(tmp, path, true);
    }

    /// keeps a received picture sealed. Throws when it cannot be saved (the caller then reports the transfer as failed).
    public static void Save(string peer, string id, string name, byte[] image)
    {
        if (image.Length == 0 || image.Length > MaxBytes || !LooksLikeImage(image)) throw new IOException("That is not a picture Move It can show.");
        var key = Key(peer, id);
        lock (gate)
        {
            var meta = new OvFileMeta(peer, id, ChatFiles.SafeName(name), Ms(), image.Length);
            WriteSealed(DataPath(key), "ovimg", key, image);
            WriteSealed(MetaPath(key), "ovmeta", key, JsonSerializer.SerializeToUtf8Bytes(meta, J));
        }
    }

    static OvFileMeta? ReadMeta(string key)
    {
        try
        {
            var p = MetaPath(key);
            if (!File.Exists(p)) return null;
            return JsonSerializer.Deserialize<OvFileMeta>(ChatVault.Open("ovmeta", key, File.ReadAllBytes(p)), J);
        }
        catch { return null; }
    }

    public static bool Exists(string peer, string id) { lock (gate) { var k = Key(peer, id); return File.Exists(DataPath(k)) && File.Exists(MetaPath(k)); } }

    /// the pictures from [peer] that wait to be opened
    public static List<OvFileMeta> List(string peer)
    {
        var res = new List<OvFileMeta>();
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(Dir)) return res;
                foreach (var f in Directory.GetFiles(Dir, "*.mivm"))
                {
                    var k = Path.GetFileNameWithoutExtension(f);
                    if (ReadMeta(k) is { } m && m.Peer == peer && File.Exists(DataPath(k))) res.Add(m);
                }
            }
            catch { }
        }
        return res.OrderBy(m => m.At).ToList();
    }

    static void WipeDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var len = new FileInfo(path).Length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[64 * 1024];
                for (long done = 0; done < len; done += zeros.Length) fs.Write(zeros, 0, (int)Math.Min(zeros.Length, len - done));
                fs.Flush(true);
            }
        }
        catch { }   // best effort: the delete below still runs
        File.Delete(path);
    }

    /// Opens a picture ONCE. The sealed copy is read, then erased BEFORE the bytes are returned; when it cannot be erased nothing is returned (so it can never be opened twice).
    /// null = it cannot be opened (already opened, expired, damaged, or the copy could not be erased: then try again).
    public static (byte[] Image, string Name)? Take(string peer, string id)
    {
        lock (gate)
        {
            var key = Key(peer, id);
            try
            {
                var meta = ReadMeta(key);
                if (meta == null || meta.Peer != peer || meta.Id != id || !File.Exists(DataPath(key))) return null;
                var now = Ms();
                if (now - meta.At >= ExpireMs || meta.At - now > 300_000) { Erase(key); return null; }
                var image = ChatVault.Open("ovimg", key, File.ReadAllBytes(DataPath(key)));
                if (!LooksLikeImage(image)) { Erase(key); return null; }
                WipeDelete(DataPath(key));
                if (File.Exists(DataPath(key))) { Array.Clear(image); return null; }   // could not be erased: it is not shown
                WipeDelete(MetaPath(key));
                return (image, meta.Name);
            }
            catch { return null; }
        }
    }

    static void Erase(string key) { try { WipeDelete(DataPath(key)); } catch { } try { WipeDelete(MetaPath(key)); } catch { } }

    /// erases the picture without opening it
    public static void Delete(string peer, string id) { lock (gate) Erase(Key(peer, id)); }

    static long lastSweep;

    /// erases pictures that were not opened within 7 days (and any left-over half-written file). About once a minute. Returns the devices that had one erased.
    public static List<string> Sweep()
    {
        var hit = new HashSet<string>();
        var now = Ms();
        if (now >= lastSweep && now - lastSweep < 60_000) return hit.ToList();
        lastSweep = now;
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(Dir)) return hit.ToList();
                foreach (var f in Directory.GetFiles(Dir, "*.tmp")) { try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)) File.Delete(f); } catch { } }
                foreach (var f in Directory.GetFiles(Dir, "*.miv"))   // data without its note, or the other way round, is not usable: erased
                    if (!File.Exists(Path.ChangeExtension(f, ".mivm"))) Erase(Path.GetFileNameWithoutExtension(f));
                foreach (var f in Directory.GetFiles(Dir, "*.mivm"))
                {
                    var k = Path.GetFileNameWithoutExtension(f);
                    var m = ReadMeta(k);
                    if (m == null || !File.Exists(DataPath(k))) { Erase(k); continue; }
                    if (now - m.At >= ExpireMs || m.At - now > 300_000) { Erase(k); hit.Add(m.Peer); }
                }
            }
            catch { }
        }
        return hit.ToList();
    }
}
