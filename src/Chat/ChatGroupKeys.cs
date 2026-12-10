using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, GROUP KEYS (Phase 4, last task). Only standard, reviewed building blocks; nothing is invented here:
//   group key      32 random bytes (RandomNumberGenerator), one per KEY VERSION ("epoch"). Made by the OWNER's device, never derived from anything guessable.
//   hand-out       the owner sends the key to each member over that member's own encrypted, authenticated connection (ChatCrypto.cs: new keys per connection, both
//                  devices proved their identity). The key is never written on a connection that is not encrypted, and never put in a QR code, link or group update.
//   message key    HKDF-SHA256(group key, info = group ID + key version + SENDER ID): every sender has its own key per key version
//   encryption     AES-256-GCM. A fresh random 96-bit nonce per message (with one key per sender and version this is far below the limit NIST SP 800-38D sets for random nonces).
//                  The group, sender, message ID, key version, time and sequence number are authenticated (AAD): a message cannot be moved to another group, sender or version.
//   signature      the sender signs the CIPHERTEXT with its device key (ChatEngine.GBytes): the owner, which forwards messages, cannot change or invent one.
//   storage        keys are kept ONLY in %LocalAppData%\MoveIt\chat\groupkeys\<group id>.json, sealed by ChatVault (DPAPI-wrapped key, AES-GCM). Never in plain text.
// KEY VERSION CHANGES (the owner makes a new key): a device is ADDED (it gets only the keys from its joining version on, so it cannot read older messages), a device is
// REMOVED or the owner ROTATES. A removed device never receives the new key, so it cannot read messages sent after its removal. A device that was offline gets the key
// when it connects. Old keys stay (at most 16 versions) so that late or resent messages of that version can still be read by the devices that were members then.
// What this does NOT do: a removed device keeps everything it already received and every old key it held (nothing can be taken back); the OWNER's device passes the
// messages on and, being a member, can read them; there is no per-message forward secrecy inside a key version (the connections have it, the group key does not);
// a device that is hacked while it is a member can read what that member could read. If this device's key store is locked, group messages are neither sent nor read.
public enum GroupOpen { Ok, NoKey, Bad }

/// what the screen may say about the group key. [Ready] is true only when this device really holds the current key.
public sealed record GroupKeyStatus(bool Ready, int Epoch, int Confirmed, int Others, string Text);

public sealed class KeyRing
{
    public Dictionary<string, string> Keys { get; set; } = new();   // key version -> 32-byte key (base64url)
    public Dictionary<string, int> Since { get; set; } = new();     // owner only: member ID -> first key version it may get
    public Dictionary<string, int> Have { get; set; } = new();      // owner only: member ID -> highest key version it confirmed
}

public static class ChatGroupKeys
{
    public const int MaxEpochs = 16, KeysPerSend = 4;
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static readonly CultureInfo CI = CultureInfo.InvariantCulture;
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "groupkeys");

    static string PathFor(string gid)
    {
        var safe = new string(gid.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').ToArray());   // an ID can never point outside the folder
        if (safe.Length == 0 || safe.Length > 64) throw new InvalidOperationException("Not a valid group ID.");
        return Path.Combine(Dir, safe + ".json");
    }

    static string E(int epoch) => epoch.ToString(CI);

    static KeyRing Load(string gid, out bool locked)
    {
        locked = false;
        var f = PathFor(gid);
        try
        {
            var json = ChatVault.ReadText(f, "gkeys", Path.GetFileNameWithoutExtension(f), out var legacy);
            if (json == null) return new();
            if (legacy) throw new CryptographicException("keys must be sealed");   // a key file that is not sealed is never trusted
            return JsonSerializer.Deserialize<KeyRing>(json, J) ?? new();
        }
        catch (ChatVaultLockedException) { locked = true; return new(); }   // locked: nothing is read, nothing is written
        catch { try { File.Move(f, f + ".bad", true); } catch { } return new(); }   // damaged or changed: kept, never deleted, never used
    }

    static bool Save(string gid, KeyRing r)
    {
        try
        {
            var f = PathFor(gid);
            ChatVault.WriteText(f, "gkeys", Path.GetFileNameWithoutExtension(f), JsonSerializer.Serialize(r, J));
            return true;
        }
        catch { return false; }
    }

    static IEnumerable<int> Epochs(KeyRing r) => r.Keys.Keys.Select(k => int.TryParse(k, NumberStyles.None, CI, out var v) ? v : 0).Where(v => v > 0);
    static int LatestOf(KeyRing r) => Epochs(r).DefaultIfEmpty(0).Max();

    static byte[]? Get(KeyRing r, int epoch)
    {
        if (!r.Keys.TryGetValue(E(epoch), out var s)) return null;
        try { var b = ChatId.Unb64(s); return b.Length == 32 ? b : null; } catch { return null; }
    }

    static void Trim(KeyRing r)
    {
        var all = Epochs(r).OrderBy(x => x).ToList();
        foreach (var e in all.Take(Math.Max(0, all.Count - MaxEpochs))) r.Keys.Remove(E(e));
    }

    static bool NewKey(KeyRing r, int epoch)
    {
        if (Get(r, epoch) != null) return false;
        r.Keys[E(epoch)] = ChatId.B64(RandomNumberGenerator.GetBytes(32));
        return true;
    }

    // ---- owner

    /// owner: makes sure there is a key for the group's current key version and records who joined or left since [before]. Returns false when the key store is locked
    /// or could not be written: the caller must then NOT go on (a removal without a new key would leave the removed device able to read).
    public static bool OwnerSync(ChatGroup after, ChatGroup? before)
    {
        lock (gate)
        {
            var r = Load(after.Id, out var locked);
            if (locked) return false;
            var changed = NewKey(r, after.Epoch);
            if (before != null)
                foreach (var m in after.Members)
                    if (before.Members.All(b => b.Id != m.Id)) { r.Since[m.Id] = after.Epoch; r.Have.Remove(m.Id); changed = true; }   // a new device: only keys from NOW on
            foreach (var k in r.Since.Keys.Where(k => after.Members.All(m => m.Id != k)).ToList()) { r.Since.Remove(k); changed = true; }   // a removed device is forgotten
            foreach (var k in r.Have.Keys.Where(k => after.Members.All(m => m.Id != k)).ToList()) { r.Have.Remove(k); changed = true; }
            if (!changed) return true;
            Trim(r);
            return Save(after.Id, r);
        }
    }

    /// owner: the keys [peer] still has to get, oldest first (at most KeysPerSend). The caller wipes the arrays after use.
    public static List<(int Epoch, byte[] Key)> Pending(ChatGroup g, string peer)
    {
        var res = new List<(int, byte[])>();
        if (g.OwnerId != ChatId.DeviceId() || peer == g.OwnerId || GroupRules.Find(g, peer) == null) return res;
        lock (gate)
        {
            var r = Load(g.Id, out var locked);
            if (locked) return res;
            var since = r.Since.TryGetValue(peer, out var s) ? s : 1;
            var have = r.Have.TryGetValue(peer, out var h) ? h : 0;
            foreach (var e in Epochs(r).Where(e => e >= since && e > have && e <= g.Epoch).OrderBy(e => e).TakeLast(KeysPerSend))
            {
                var k = Get(r, e);
                if (k != null) res.Add((e, k));
            }
        }
        return res;
    }

    /// owner: [peer] confirmed that it stored the key of version [epoch]
    public static void Confirmed(string gid, string peer, int epoch)
    {
        lock (gate)
        {
            var r = Load(gid, out var locked);
            if (locked || Get(r, epoch) == null) return;
            if (r.Have.TryGetValue(peer, out var h) && h >= epoch) return;
            r.Have[peer] = epoch;
            Save(gid, r);
        }
    }

    /// owner: devices that still have to get a key (makes sure the current key exists first)
    public static List<string> PendingPeers()
    {
        var res = new HashSet<string>();
        try
        {
            var me = ChatId.DeviceId();
            foreach (var g in ChatGroups.All().Where(x => x.OwnerId == me))
            {
                if (!ChatGroups.Intact(g) || !OwnerSync(g, null)) continue;
                foreach (var m in g.Members)
                    if (m.Id != me)
                    {
                        var p = Pending(g, m.Id);
                        if (p.Count > 0) res.Add(m.Id);
                        foreach (var x in p) CryptographicOperations.ZeroMemory(x.Key);
                    }
            }
        }
        catch { }
        return res.ToList();
    }

    // ---- member

    /// a key from the owner (the caller checked that it came on the owner's authenticated connection). A key for a version this device already has is replaced: only
    /// the owner can send one, and it is the owner who decides which key is the right one (it may have lost its own key store).
    public static bool Accept(string gid, int epoch, byte[] key)
    {
        if (key.Length != 32 || epoch < 1) return false;
        lock (gate)
        {
            var r = Load(gid, out var locked);
            if (locked) return false;
            r.Keys[E(epoch)] = ChatId.B64(key);
            Trim(r);
            return Save(gid, r);
        }
    }

    /// this device leaves the group, or the group is deleted here: its keys go too
    public static void Delete(string gid)
    {
        try { lock (gate) { var f = PathFor(gid); if (File.Exists(f)) File.Delete(f); } } catch { }
    }

    // ---- messages

    static byte[] MsgKey(byte[] groupKey, string gid, int epoch, string sender) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, groupKey, 32, salt: null, info: Encoding.UTF8.GetBytes("moveit-gmsg-key-v2\n" + gid + "\n" + E(epoch) + "\n" + sender));

    static byte[] Aad(string gid, int epoch, string from, string id, long ts, long seq) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-gmsg-aad-v2", gid, E(epoch), from, id, ts.ToString(CI), seq.ToString(CI)));

    /// null = [ct] holds the encrypted text and [epoch] the key version used; otherwise a readable reason (nothing is sent then).
    /// The owner uses the group's current key version; any other device must hold the current key already (otherwise it would write with a key that a removed device may still have).
    public static string? Encrypt(ChatGroup g, string from, string id, long ts, long seq, string text, out int epoch, out string ct)
    {
        epoch = 0; ct = "";
        if (!SelfTest()) return "The check of the group encryption failed on this laptop, so group messages are switched off. Nothing was sent. Please report this.";
        byte[]? gk;
        lock (gate)
        {
            var r = Load(g.Id, out var locked);
            if (locked) return "The key store of this Windows account is locked, so the group key cannot be opened. Nothing was sent.";
            if (g.OwnerId == ChatId.DeviceId())
            {
                if (NewKey(r, g.Epoch)) { Trim(r); if (!Save(g.Id, r)) return "The group key could not be saved. Nothing was sent."; }
                epoch = g.Epoch;
            }
            else
            {
                var latest = LatestOf(r);
                if (latest < g.Epoch) return "This laptop does not have the current group key yet. The owner's device sends it when the two are connected, then you can send.";
                epoch = latest;
            }
            gk = Get(r, epoch);
        }
        if (gk == null) { epoch = 0; return "The group key is not available. Nothing was sent."; }
        try
        {
            ct = Seal(gk, g.Id, epoch, from, id, ts, seq, text, RandomNumberGenerator.GetBytes(12));
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(gk); }
    }

    static string Seal(byte[] gk, string gid, int epoch, string from, string id, long ts, long seq, string text, byte[] nonce)
    {
        byte[]? key = null, plain = null;
        try
        {
            plain = Encoding.UTF8.GetBytes(text);
            key = MsgKey(gk, gid, epoch, from);
            var o = new byte[12 + plain.Length + 16];
            nonce.CopyTo(o, 0);
            using (var a = new AesGcm(key, 16)) a.Encrypt(nonce, plain, o.AsSpan(12, plain.Length), o.AsSpan(12 + plain.Length, 16), Aad(gid, epoch, from, id, ts, seq));
            return ChatId.B64(o);
        }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// Ok = decrypted and authentic. NoKey = this device does not hold that key version (yet): the message is not acknowledged, so it is sent again later.
    /// Bad = the data was changed or is not valid: dropped.
    public static GroupOpen Open(string gid, int epoch, string from, string id, long ts, long seq, string ct, out string text)
    {
        text = "";
        if (!SelfTest()) return GroupOpen.NoKey;
        byte[]? gk;
        lock (gate)
        {
            var r = Load(gid, out var locked);
            if (locked) return GroupOpen.NoKey;
            gk = Get(r, epoch);
        }
        if (gk == null) return GroupOpen.NoKey;
        try { return OpenWith(gk, gid, epoch, from, id, ts, seq, ct, out text); }
        finally { CryptographicOperations.ZeroMemory(gk); }
    }

    static GroupOpen OpenWith(byte[] gk, string gid, int epoch, string from, string id, long ts, long seq, string ct, out string text)
    {
        text = "";
        byte[]? key = null;
        try
        {
            byte[] all;
            try { all = ChatId.Unb64(ct); } catch { return GroupOpen.Bad; }
            if (all.Length < 12 + 16 + 1) return GroupOpen.Bad;
            key = MsgKey(gk, gid, epoch, from);
            int n = all.Length - 28;
            var plain = new byte[n];
            using (var a = new AesGcm(key, 16)) a.Decrypt(all.AsSpan(0, 12), all.AsSpan(12, n), all.AsSpan(12 + n, 16), plain, Aad(gid, epoch, from, id, ts, seq));
            text = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return GroupOpen.Ok;
        }
        catch (CryptographicException) { return GroupOpen.Bad; }
        finally { if (key != null) CryptographicOperations.ZeroMemory(key); }
    }

    // A fixed test, computed independently of this code with a reviewed library (HKDF-SHA256 + AES-256-GCM) and the SAME on Android. If the encryption of this device
    // does not give exactly this result, or a changed message is not refused, group messages are switched off and the screen says so: it never claims encryption that was not checked.
    const string TestVector = "oKGio6Slpqeoqaqrh_AlP2UfRX899GToMwp9Y_9TExqM64eCDD1DhjfDQIWYY5yFAez5fxG5EC-9";
    static bool? selfTest;

    public static bool SelfTest()
    {
        lock (gate)
        {
            if (selfTest is bool done) return done;
            bool ok;
            try
            {
                var gk = new byte[32]; for (int i = 0; i < gk.Length; i++) gk[i] = (byte)i;
                var nonce = new byte[12]; for (int i = 0; i < nonce.Length; i++) nonce[i] = (byte)(0xA0 + i);
                var text = "Hello \u0928\u092e\u0938\u094d\u0924\u0947 \U0001F600";
                var ct = Seal(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 5, text, nonce);
                ok = ct == TestVector
                    && OpenWith(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 5, ct, out var back) == GroupOpen.Ok && back == text
                    && OpenWith(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 6, ct, out _) == GroupOpen.Bad      // another sequence number: refused
                    && OpenWith(gk, "G1", 3, "dev-B", "msg1", 1700000000000L, 5, ct, out _) == GroupOpen.Bad;     // another sender: refused
            }
            catch { ok = false; }
            selfTest = ok;
            return ok;
        }
    }

    // ---- what the screen says. A sentence is only said when it is true right now.

    public static GroupKeyStatus Status(ChatGroup g)
    {
        var me = ChatId.DeviceId();
        if (!SelfTest()) return new(false, g.Epoch, 0, 0, "The check of the group encryption failed on this laptop, so group messages are switched off. Please report this.");
        lock (gate)
        {
            var r = Load(g.Id, out var locked);
            if (locked) return new(false, g.Epoch, 0, 0, "Group messages cannot be sent or read: the key store of this Windows account is locked.");
            if (g.OwnerId == me)
            {
                var others = g.Members.Where(m => m.Id != me).Select(m => m.Id).ToList();
                if (Get(r, g.Epoch) == null) return new(false, g.Epoch, 0, others.Count, "There is no group key yet. It is made when you send the first message in this group.");
                var conf = others.Count(o => r.Have.TryGetValue(o, out var h) && h >= g.Epoch);
                var t = "Group messages are encrypted with a group key (key version " + g.Epoch + ") that only the devices of this group hold. ";
                t += others.Count == 0 ? "No other device is in this group yet." : conf + " of " + others.Count + " other devices confirmed the current key; the rest get it when they connect, and messages wait for them.";
                return new(true, g.Epoch, conf, others.Count, t);
            }
            var latest = LatestOf(r);
            if (latest >= g.Epoch) return new(true, latest, 0, 0, "Group messages are encrypted with the group key (key version " + latest + ") that the owner's device gave this laptop.");
            return new(false, g.Epoch, 0, 0, "This laptop does not have the current group key yet, so it cannot send or read new group messages. The owner's device sends it when the two are connected.");
        }
    }
}
