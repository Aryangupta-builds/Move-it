using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat, file sharing core (Phase 6A): safe names, a resumable partial file, SHA-256 check, saving without overwrite.
// A file is streamed in blocks and never held whole in memory. Received files are untrusted and are never opened or run here.
public static class ChatFiles
{
    public const int Chunk = 32 * 1024;
    const int MaxNameBytes = 200;

    /// the sender's file name made harmless: no folders, no control or direction-changing characters, no Windows device names
    public static string SafeName(string? name)
    {
        var n = (name ?? "").Replace('\\', '/');
        n = n.Substring(n.LastIndexOf('/') + 1);
        var sb = new StringBuilder();
        foreach (var r in n.EnumerateRunes())
        {
            int v = r.Value;
            if (Rune.IsControl(r) || v is 0x061C or 0x200E or 0x200F || v is >= 0x202A and <= 0x202E || v is >= 0x2066 and <= 0x2069) continue;
            sb.Append(v < 128 && "<>:\"|?*".Contains((char)v) ? "_" : r.ToString());
        }
        n = sb.ToString().Trim().TrimEnd('.', ' ');
        if (n.Length == 0) return "file";
        var stem = n.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]))) n = "_" + n;
        var ext = Path.GetExtension(n);
        if (ext.Length > 20) ext = "";
        var body = n.Substring(0, n.Length - ext.Length);
        while (body.Length > 0 && Encoding.UTF8.GetByteCount(body + ext) > MaxNameBytes)
            body = body.Substring(0, body.Length - (body.Length > 1 && char.IsLowSurrogate(body[^1]) ? 2 : 1));
        return body + ext;
    }

    static string Part(string dir, string id)
    {
        if (id.Length is 0 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new IOException("Bad transfer id.");
        return Path.Combine(dir, id + ".part");
    }

    /// where a transfer resumes: the bytes already saved
    public static long Offset(string dir, string id) { var f = new FileInfo(Part(dir, id)); return f.Exists ? f.Length : 0; }

    /// adds the next block. A block at the wrong place or beyond the announced size is refused.
    public static void Append(string dir, string id, long offset, long size, byte[] block, int count)
    {
        Directory.CreateDirectory(dir);
        using var f = new FileStream(Part(dir, id), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (count < 0 || count > Chunk || offset != f.Length || count > size - offset) throw new IOException("Unexpected file block.");
        f.Position = offset;
        f.Write(block, 0, count);
    }

    public static string Sha256(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// checks size and hash, then moves the file into [folder] under a free name. A damaged file is removed.
    public static string Finish(string dir, string id, long size, string sha256, string? name, string folder)
    {
        var part = Part(dir, id);
        if (Offset(dir, id) != size) throw new IOException("The file is not complete yet.");
        if (!string.Equals(Sha256(part), sha256, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); throw new IOException("The file arrived damaged. Send it again."); }
        Directory.CreateDirectory(folder);
        var safe = SafeName(name);
        var ext = Path.GetExtension(safe);
        var body = safe.Substring(0, safe.Length - ext.Length);
        for (int i = 1; i < 1000; i++)
        {
            var to = Path.Combine(folder, i == 1 ? safe : body + " (" + i + ")" + ext);
            if (File.Exists(to) || Directory.Exists(to)) continue;
            File.Move(part, to);   // never overwrites
            try { File.WriteAllText(to + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); } catch { }   // Windows warns before running it (NTFS only)
            return to;
        }
        throw new IOException("Too many files have this name.");
    }

    /// a one-view picture: the same size and hash check as Finish, but the bytes are returned (at most [max]) and nothing is moved into a folder. The partial copy stays until [DiscardPart].
    public static byte[] ReadChecked(string dir, string id, long size, string sha256, long max)
    {
        var part = Part(dir, id);
        if (size <= 0 || size > max) throw new IOException("The picture is too large.");
        if (Offset(dir, id) != size) throw new IOException("The file is not complete yet.");
        if (!string.Equals(Sha256(part), sha256, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); throw new IOException("The file arrived damaged. Send it again."); }
        return File.ReadAllBytes(part);
    }

    /// overwrites the partial copy with zeros (best effort), then deletes it
    public static void DiscardPart(string dir, string id)
    {
        var part = Part(dir, id);
        try
        {
            if (!File.Exists(part)) return;
            var len = new FileInfo(part).Length;
            using var fs = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.None);
            var zeros = new byte[64 * 1024];
            for (long done = 0; done < len; done += zeros.Length) fs.Write(zeros, 0, (int)Math.Min(zeros.Length, len - done));
            fs.Flush(true);
        }
        catch { }
        try { File.Delete(part); } catch { }
    }

    public static void Cancel(string dir, string id) => File.Delete(Part(dir, id));   // only the partial copy; never the sender's file
}
