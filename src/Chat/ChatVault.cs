using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat, protection of SAVED messages (Phase 4B). Only standard building blocks, nothing is invented here:
//   data key     32 random bytes (RandomNumberGenerator), kept ONLY in %LocalAppData%\MoveIt\chat\vault.key, wrapped by Windows DPAPI (CryptProtectData, current user).
//                The key is never written in plain text. Another Windows user, or the same files copied to another PC, cannot unwrap it.
//   per file key HKDF-SHA256(data key, info = kind + id): every conversation file has its own key
//   encryption   AES-256-GCM, a new random 96-bit nonce for every write, the file name context (kind + id) is authenticated:
//                a file copied over another conversation's file fails the check instead of showing wrong messages
//   file format  "MIV1" + nonce (12) + ciphertext + tag (16)
// If vault.key exists but cannot be unwrapped, NOTHING is replaced and nothing is written: a new key would orphan the saved messages. Reading then shows "locked".
// What this does NOT protect: someone who is signed in to this Windows account (DPAPI is tied to the account, not to a password prompt), a running Move It
// (messages are in memory while shown), and copies of old plain-text files that earlier versions left in free disk space or in *.bad files.
public sealed class ChatVaultLockedException : Exception
{
    public ChatVaultLockedException() : base("Saved messages are locked: the key of this Windows account could not be opened. Nothing was changed.") { }
}

public static class ChatVault
{
    static readonly byte[] Magic = { (byte)'M', (byte)'I', (byte)'V', (byte)'1' };
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("moveit-chat-vault-v1");
    static readonly object gate = new();
    static byte[]? dataKey;
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat");
    static string KeyPath => Path.Combine(Dir, "vault.key");

    // ---- DPAPI (crypt32.dll), no extra package ----
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int cb; public IntPtr p; }
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptProtectData(ref Blob i, IntPtr desc, ref Blob ent, IntPtr res, IntPtr prompt, int flags, out Blob o);
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob i, IntPtr desc, ref Blob ent, IntPtr res, IntPtr prompt, int flags, out Blob o);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
    const int UiForbidden = 0x1;

    static byte[] Dpapi(byte[] data, bool protect)
    {
        var inp = new Blob { cb = data.Length, p = Marshal.AllocHGlobal(data.Length) };
        var ent = new Blob { cb = Entropy.Length, p = Marshal.AllocHGlobal(Entropy.Length) };
        Blob outp = default;
        try
        {
            Marshal.Copy(data, 0, inp.p, data.Length);
            Marshal.Copy(Entropy, 0, ent.p, Entropy.Length);
            bool ok = protect ? CryptProtectData(ref inp, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outp)
                              : CryptUnprotectData(ref inp, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outp);
            if (!ok) throw new ChatVaultLockedException();
            var r = new byte[outp.cb];
            Marshal.Copy(outp.p, r, 0, outp.cb);
            return r;
        }
        finally
        {
            if (outp.p != IntPtr.Zero) { Marshal.Copy(new byte[outp.cb], 0, outp.p, outp.cb); LocalFree(outp.p); }
            Marshal.Copy(new byte[inp.cb], 0, inp.p, inp.cb); Marshal.FreeHGlobal(inp.p);
            Marshal.FreeHGlobal(ent.p);
        }
    }

    /// the data key. An existing key file is only ever opened; a new key is made only when there is NO file.
    static byte[] Key()
    {
        lock (gate)
        {
            if (dataKey != null) return dataKey;
            if (File.Exists(KeyPath))
            {
                byte[] wrapped;
                try { wrapped = File.ReadAllBytes(KeyPath); } catch { throw new ChatVaultLockedException(); }
                var k = Dpapi(wrapped, protect: false);
                if (k.Length != 32) throw new ChatVaultLockedException();
                return dataKey = k;
            }
            var fresh = RandomNumberGenerator.GetBytes(32);
            Directory.CreateDirectory(Dir);
            var tmp = KeyPath + ".tmp";
            File.WriteAllBytes(tmp, Dpapi(fresh, protect: true));
            try { File.Move(tmp, KeyPath, false); }   // never replaces an existing key file
            catch (IOException) when (File.Exists(KeyPath))
            {
                // another Move It process made the key at the same moment: this one is dropped and the existing key is used (never two different keys for one set of files)
                try { File.Delete(tmp); } catch { }
                CryptographicOperations.ZeroMemory(fresh);
                var other = Dpapi(File.ReadAllBytes(KeyPath), protect: false);
                if (other.Length != 32) throw new ChatVaultLockedException();
                return dataKey = other;
            }
            return dataKey = fresh;
        }
    }

    static byte[] FileKey(string kind, string id) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Key(), 32, salt: null, info: Encoding.UTF8.GetBytes("moveit-vault-v1|" + kind + "|" + id));

    static byte[] Aad(string kind, string id) => Encoding.UTF8.GetBytes("moveit-vault-file-v1|" + kind + "|" + id);

    public static bool IsSealed(byte[] data) => data.Length >= Magic.Length + 12 + 16 && data.AsSpan(0, 4).SequenceEqual(Magic);

    public static byte[] Seal(string kind, string id, byte[] plain)
    {
        var key = FileKey(kind, id);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var o = new byte[4 + 12 + plain.Length + 16];
            Magic.CopyTo(o, 0); nonce.CopyTo(o, 4);
            using var a = new AesGcm(key, 16);
            a.Encrypt(nonce, plain, o.AsSpan(16, plain.Length), o.AsSpan(16 + plain.Length, 16), Aad(kind, id));
            return o;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// throws CryptographicException when the file was changed, damaged or belongs to another conversation
    public static byte[] Open(string kind, string id, byte[] data)
    {
        if (!IsSealed(data)) throw new CryptographicException("not a sealed file");
        var key = FileKey(kind, id);
        try
        {
            int n = data.Length - 4 - 12 - 16;
            var plain = new byte[n];
            using var a = new AesGcm(key, 16);
            a.Decrypt(data.AsSpan(4, 12), data.AsSpan(16, n), data.AsSpan(16 + n, 16), plain, Aad(kind, id));
            return plain;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// the JSON text of a saved conversation, or null when there is no file. [legacy] = it was still plain text from an earlier version (the caller saves it sealed).
    public static string? ReadText(string path, string kind, string id, out bool legacy)
    {
        legacy = false;
        if (!File.Exists(path)) return null;
        var raw = File.ReadAllBytes(path);
        if (IsSealed(raw)) return Encoding.UTF8.GetString(Open(kind, id, raw));
        legacy = true;   // an earlier version wrote plain JSON
        return Encoding.UTF8.GetString(raw);
    }

    /// writes sealed, through a temporary file (a crash cannot leave half a file). A plain-text file of an earlier version is overwritten with zeros
    /// right before it is replaced, so its text does not stay behind in the file's old disk blocks (best effort: an SSD may keep old copies it moved by itself).
    public static void WriteText(string path, string kind, string id, string json)
    {
        var sealedBytes = Seal(kind, id, Encoding.UTF8.GetBytes(json));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, sealedBytes);   // the sealed copy is complete on disk BEFORE anything old is touched
        WipeIfPlain(path);
        try { File.Move(tmp, path, true); }
        catch { File.Move(tmp, path, true); }   // one more try: the new file is already safe in [tmp], so nothing is lost either way
    }

    static void WipeIfPlain(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var head = new byte[4]; int n;
            using (var r = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = r.Read(head, 0, 4);
            if (n == 4 && head.AsSpan().SequenceEqual(Magic)) return;   // already sealed: nothing readable to wipe
            long len = new FileInfo(path).Length;
            using var w = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            var zeros = new byte[65536];
            for (long done = 0; done < len; done += zeros.Length) w.Write(zeros, 0, (int)Math.Min(zeros.Length, len - done));
            w.Flush(true);
        }
        catch { }   // best effort: failing to wipe must never block saving
    }

    /// conversation files that could not be opened (damaged, changed, or their key is gone) and were kept as *.bad. Never deleted: the person is told.
    public static int BadFiles()
    {
        try
        {
            int c = 0;
            foreach (var d in new[] { "history", "groups", "groupkeys" }) { var dir = Path.Combine(Dir, d); if (Directory.Exists(dir)) c += Directory.GetFiles(dir, "*.bad").Length; }
            if (Directory.Exists(Dir)) c += Directory.GetFiles(Dir, "*.json.bad").Length;   // devices.json, remote.json, groups.json, verified.json (Phase 10A+: they are sealed now, a changed one is kept here)
            return c;
        }
        catch { return 0; }
    }

    /// leftovers of an interrupted save (*.tmp) older than one hour are removed (Phase 10B). A leftover is only removed when the real file next to it exists and is sealed, so a
    /// temporary file that still holds the only new copy is never deleted. .bad files and real data are never touched.
    public static void CleanTemp()
    {
        try
        {
            var limit = DateTime.UtcNow.AddHours(-1);
            foreach (var d in new[] { Dir }.Concat(new[] { "history", "groups", "groupkeys" }.Select(x => Path.Combine(Dir, x))))
            {
                if (!Directory.Exists(d)) continue;
                foreach (var tmp in Directory.GetFiles(d, "*.tmp"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(tmp) >= limit) continue;
                        var target = tmp[..^4];
                        if (!File.Exists(target)) continue;
                        var head = new byte[4]; int n;
                        using (var r = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = r.Read(head, 0, 4);
                        if (n == 4 && head.AsSpan().SequenceEqual(Magic)) File.Delete(tmp);
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    /// true when the key can be opened (or made) right now
    public static bool Available { get { try { Key(); return true; } catch { return false; } } }
}
