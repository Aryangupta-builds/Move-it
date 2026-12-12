using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Phase 5: paired clipboard sync. One encrypted "clip" frame type inside the normal authenticated chat session. Both sides must advertise the capability "clip1".
//   {"t":"clip","id":"..","k":"text"|"png"|"jpg","n":chunks,"i":index,"sz":total bytes,"d":base64 of this chunk}
// Text: one frame, UTF-8, at most MaxText bytes. Picture: PNG or JPEG, at most MaxImage bytes, sent in ordered chunks (one frame line is limited to 128 KB), magic bytes checked.
// The receiver answers {"t":"clipok","id"} or {"t":"clipno","id","r":"size|type|order|off"}. Nothing here touches the clipboard: the UI decides (opt-in).
public sealed record ClipItem(string Id, string Peer, string Kind, byte[] Data)
{
    public bool IsText => Kind == "text";
    public string Text => IsText ? Encoding.UTF8.GetString(Data) : "";
}

public static class ClipWire
{
    public const int MaxText = 32 * 1024, MaxImage = 5 * 1024 * 1024, ChunkRaw = 48 * 1024, MaxChunks = (MaxImage + ChunkRaw - 1) / ChunkRaw;
    public const string Cap = "clip1";
    static readonly UTF8Encoding Strict = new(false, true);

    public static bool IsPng(ReadOnlySpan<byte> b) => b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A;
    public static bool IsJpeg(ReadOnlySpan<byte> b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    /// "text", "png", "jpg" or null (neither a picture we accept)
    public static string? ImageKind(ReadOnlySpan<byte> b) => IsPng(b) ? "png" : IsJpeg(b) ? "jpg" : null;

    /// the frames for one clipboard item, or a readable reason why it cannot be sent
    public static string? Frames(string id, string kind, byte[] data, out List<object> frames)
    {
        frames = new List<object>();
        if (data.Length == 0) return "The clipboard is empty.";
        if (kind == "text")
        {
            if (data.Length > MaxText) return "That text is too big (limit 32 KB).";
            try { Strict.GetString(data); } catch (Exception) { return "That text is not valid."; }
            frames.Add(new { t = "clip", id, k = "text", n = 1, i = 0, sz = data.Length, d = Convert.ToBase64String(data) });
            return null;
        }
        if (kind != "png" && kind != "jpg") return "Only PNG and JPEG pictures can be sent.";
        if (data.Length > MaxImage) return "That picture is too big (limit 5 MB).";
        if (ImageKind(data) != kind) return "That is not a valid " + (kind == "png" ? "PNG" : "JPEG") + " picture.";
        int n = (data.Length + ChunkRaw - 1) / ChunkRaw;
        for (int i = 0; i < n; i++)
        {
            int off = i * ChunkRaw, len = Math.Min(ChunkRaw, data.Length - off);
            frames.Add(new { t = "clip", id, k = kind, n, i, sz = data.Length, d = Convert.ToBase64String(data, off, len) });
        }
        return null;
    }

    /// reassembles the frames of ONE session. One item at a time; a frame that does not fit the rules is refused with a reason code, nothing is kept.
    public sealed class Assembler
    {
        string? id, kind; int n, next, sz; MemoryStream? buf;

        public void Reset() { id = null; kind = null; buf?.Dispose(); buf = null; next = 0; }

        /// null reason + done == null: chunk stored, wait for more. null reason + done != null: complete. reason != null: refused (and the partial item is dropped).
        public string? Accept(string peer, JsonElement r, out ClipItem? done)
        {
            done = null;
            string? k = Str(r, "k"), nid = Str(r, "id"), d = Str(r, "d");
            long ln = Num(r, "n"), li = Num(r, "i"), lsz = Num(r, "sz");
            if (string.IsNullOrEmpty(nid) || nid.Length > 64 || d == null) { Reset(); return "type"; }
            if (k is not ("text" or "png" or "jpg")) { Reset(); return "type"; }
            bool text = k == "text";
            long limit = text ? MaxText : MaxImage;
            if (lsz < 1 || lsz > limit) { Reset(); return "size"; }
            if (ln < 1 || ln > (text ? 1 : MaxChunks) || li < 0 || li >= ln) { Reset(); return "order"; }
            if (d.Length > (ChunkRaw / 3 + 1) * 4 + 8 && !text) { Reset(); return "size"; }
            if (text && d.Length > (MaxText / 3 + 1) * 4 + 8) { Reset(); return "size"; }
            byte[] part;
            try { part = Convert.FromBase64String(d); } catch (FormatException) { Reset(); return "type"; }
            if (part.Length == 0 || part.Length > (text ? MaxText : ChunkRaw)) { Reset(); return "size"; }

            if (li == 0) { Reset(); id = nid; kind = k; n = (int)ln; sz = (int)lsz; buf = new MemoryStream(); }
            else if (id != nid || kind != k || n != ln || sz != lsz || li != next || buf == null) { Reset(); return "order"; }
            if (buf!.Length + part.Length > sz) { Reset(); return "size"; }
            buf.Write(part, 0, part.Length); next++;
            if (next < n) return null;

            var all = buf.ToArray(); var fid = id!; var fk = kind!;
            Reset();
            if (all.Length != lsz) return "size";
            if (text) { try { Strict.GetString(all); } catch (Exception) { return "type"; } }
            else if (ImageKind(all) != fk) return "type";
            done = new ClipItem(fid, peer, fk, all);
            return null;
        }
    }

    static string? Str(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static long Num(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : -1;
}

public static partial class ChatEngine
{
    const string OldClipText = "That device runs an older Move It that cannot receive clipboard items. Update Move It on it, then try again. Nothing was sent.";
    static readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> clipWait = new();   // peer/id -> null (accepted) or a reason code

    /// an item arrived from a paired device (any thread). Nothing was copied: the UI asks, or copies only if the person turned that on.
    public static event Action<ClipItem>? ClipArrived;

    static bool IsClipFrame(JsonElement r) => S(r, "t") is "clip" or "clipok" or "clipno";

    static string ClipReason(string? code) => code switch
    {
        "size" => "The other device refused it: too big.",
        "type" => "The other device refused it: not a valid text or picture.",
        "order" => "The transfer got out of order. Try again.",
        "off" => "The other device does not accept clipboard items right now.",
        _ => "The other device refused it."
    };

    // frames that arrive on a session: only from an authenticated, paired device that told us it understands clip1
    static async Task HandleClip(Session s, JsonElement r)
    {
        var t = S(r, "t");
        var id = S(r, "id") ?? "";
        if (id.Length is 0 or > 64) return;
        if (!Paired(s.Peer) || s.PeerCaps == null || !s.PeerCaps.Contains(ClipWire.Cap)) return;   // never from a peer that did not say clip1: ignored, not answered
        if (t == "clipok") { if (clipWait.TryGetValue(s.Peer + "/" + id, out var w)) w.TrySetResult(null); return; }
        if (t == "clipno") { if (clipWait.TryGetValue(s.Peer + "/" + id, out var w)) w.TrySetResult(S(r, "r") ?? "x"); return; }
        if (S(r, "k") is "png" or "jpg" && s.Link == "remote" && !ChatRemote.FilesAllowed) { await Send(s, new { t = "clipno", id, r = "off" }); return; }   // a picture is a file: the remote-files switch applies
        var why = s.Clip.Accept(s.Peer, r, out var done);
        if (why != null) { await Send(s, new { t = "clipno", id, r = why }); return; }
        if (done == null) return;
        await Send(s, new { t = "clipok", id });
        try { ClipArrived?.Invoke(done); } catch { }
    }

    /// null = the other device confirmed it, otherwise a readable reason. Never sent to a device that did not say clip1; never sent unencrypted (every frame goes through the session channel).
    public static async Task<string?> SendClip(string peer, string kind, byte[] data)
    {
        var dev = ChatDevices.Get(peer);
        if (dev == null || !dev.Approved) return "This device is not paired.";
        var id = Guid.NewGuid().ToString("N");
        var why = ClipWire.Frames(id, kind, data, out var frames);
        if (why != null) return why;
        var key = peer + "/" + id;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipWait[key] = tcs;
        try
        {
            var s = await GetSession(peer);
            if (!await PeerHas(s, ClipWire.Cap)) return OldClipText;
            if (kind != "text" && s.Link == "remote" && !ChatRemote.FilesAllowed) return RemoteFilesOff;
            foreach (var f in frames) await Send(s, f);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(15_000));
            if (done != tcs.Task) return "The device did not confirm in time.";
            var res = await tcs.Task;
            return res == null ? null : ClipReason(res);
        }
        catch (Exception ex) { return Friendly(ex); }
        finally { clipWait.TryRemove(key, out _); }
    }

    public static Task<string?> SendClipText(string peer, string text) => SendClip(peer, "text", Encoding.UTF8.GetBytes(text));

    /// paired devices that are connected right now AND understand clip1 (does not wait: a session that has not told us yet is not listed)
    public static List<ChatDevice> ClipTargets()
    {
        List<Session> live; lock (gate) live = sessions.Values.ToList();
        var ok = live.Where(x => !x.Dead && x.PeerCaps != null && x.PeerCaps.Contains(ClipWire.Cap)).Select(x => x.Peer).ToHashSet();
        return ChatDevices.All().Where(d => d.Approved && ok.Contains(d.Id)).ToList();
    }
}
