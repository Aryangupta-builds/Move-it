using System.Globalization;
using System.Text;

namespace MoveIt;

// Local Chat servers, FAILOVER RULES (Phase 8C). Same rules, same bytes and same numbers on Android (ChatFailover.kt).
//
// This file holds only the DECISIONS and the signed notes. It opens no connection and changes no message path: a server behaves exactly as in 8B until the engine uses it.
//
// A HOST NOTE is a small signed record: "in group G, device H is the host, number N". It comes in three kinds:
//   lease     the host says it is alive (sent every LeaseEveryMs). Signed by the host.
//   claim     a co-admin takes hosting over after the admin went quiet. Signed by that co-admin, with a higher number than the host it replaces.
//   handover  the CURRENT host gives hosting to another listed device (for example back to the admin). Signed by the current host, names the new one.
// Who may be host is fixed by the admin's signed group state: the admin first, then the co-admins in the order the admin chose (ChatFailover.Order).
// A note from any other device is refused. The admin's state stays the only thing that changes roles or the list; a note only says who runs the server NOW.
//
// Which note wins: the highest number. Same number: the device earlier in the order (admin, co-admin 1, 2, 3), then the smaller device ID. Everybody decides the same way.
// Nobody trusts a clock of another device: a note carries no time. Each device measures with its OWN clock how long ago it last heard the current host.
// A claim is accepted only when this device itself has heard nothing from the current host for LeaseValidMs (a live host cannot be pushed aside),
// except when the host itself hands over, or when this device IS the host (it steps down at once for a higher number).
// Replays: a lease repeats only with a higher Seq than the last one of that host, so an old recorded lease keeps nothing alive.
//
// What is NOT here yet (8C, next step): the engine sending the notes, members dialling a co-admin, the group-member handshake, the standby keys for co-admins, and the screens.

public sealed record HostNote(string Kind, string GroupId, long HostNo, string HostId, string ById, long StateVersion, long Seq, string Signature);

public enum HostOffer { Rejected, Stale, Replay, Held, Refreshed, NewHost }

public static class ChatFailover
{
    public const string Lease = "lease", Claim = "claim", Handover = "handover";
    public const long LeaseEveryMs = 20_000, LeaseValidMs = 60_000, TakeoverAfterMs = 90_000, TakeoverStepMs = 60_000, HeardWindowMs = 60_000;
    public const long MaxHostJump = 16;   // a note may be at most this many numbers ahead of what this device knows: one rogue device cannot push the number out of reach

    static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

    /// the devices that may host, best first: the admin (owner), then the co-admins in the admin's order. Empty when the group is not a server.
    public static List<string> Order(ChatGroup g)
    {
        var res = new List<string>();
        if (g.Server == null) return res;
        res.Add(g.OwnerId);
        res.AddRange(g.Server.CoAdmins);
        return res;
    }

    /// 0 = the admin, 1..3 = co-admin 1..3, -1 = may not host
    public static int Rank(ChatGroup g, string id) => Order(g).IndexOf(id);

    /// how long a co-admin of this rank waits (on its own clock, counted from the last note of the host) before it may claim. -1 = this rank never claims on a timer.
    public static long WaitMs(int rank) => rank < 1 ? -1 : TakeoverAfterMs + (rank - 1) * TakeoverStepMs;

    /// true when the first host beats the second: higher number, then earlier in the order, then smaller ID
    public static bool Better(long noA, int rankA, string idA, long noB, int rankB, string idB)
    {
        if (noA != noB) return noA > noB;
        if (rankA != rankB) return rankA < rankB;
        return string.CompareOrdinal(idA, idB) < 0;
    }

    /// the exact bytes that are signed. Same text on Android.
    public static byte[] Canonical(string kind, string gid, long hostNo, string hostId, string byId, long stateVersion, long seq) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-host-v1", kind, gid, N(hostNo), hostId, byId, N(stateVersion), N(seq)) + "\n");

    /// a signed note made by THIS device. null when this device may not make it (not in the order, wrong kind for the host, or a handover to itself).
    public static HostNote? Make(string kind, ChatGroup g, long hostNo, string hostId, long seq)
    {
        var me = ChatId.DeviceId();
        if (g.Server == null || hostNo < 1 || seq < 0 || Rank(g, me) < 0 || Rank(g, hostId) < 0) return null;
        if (kind == Lease || kind == Claim) { if (hostId != me) return null; }
        else if (kind == Handover) { if (hostId == me) return null; }
        else return null;
        var sig = ChatId.B64(ChatId.Sign(Canonical(kind, g.Id, hostNo, hostId, me, g.Version, seq)));
        return new HostNote(kind, g.Id, hostNo, hostId, me, g.Version, seq, sig);
    }

    /// null when the note is well formed and really signed by a device that may sign it in THIS group state; otherwise a short reason. No time and no history is looked at here.
    public static string? Check(ChatGroup g, HostNote n)
    {
        if (g.Server == null) return "This group is not a server.";
        if (n.GroupId != g.Id) return "The note is for another group.";
        if (n.Kind is not (Lease or Claim or Handover)) return "The note has an unknown kind.";
        if (n.HostNo < 1 || n.HostNo > 1_000_000_000_000L || n.Seq < 0 || n.StateVersion < 0) return "The note has a wrong number.";
        if (string.IsNullOrEmpty(n.HostId) || n.HostId.Length > 64 || string.IsNullOrEmpty(n.ById) || n.ById.Length > 64) return "The note has a wrong device.";
        if (Rank(g, n.HostId) < 0 || Rank(g, n.ById) < 0) return "That device may not host this server.";
        if (n.Kind == Handover ? n.ById == n.HostId : n.ById != n.HostId) return "The note is signed by the wrong device.";
        var by = GroupRules.Find(g, n.ById);
        if (by == null || string.IsNullOrEmpty(n.Signature) || n.Signature.Length > 200) return "The note is not signed.";
        try { if (!ChatId.Verify(ChatId.Unb64(by.PublicKey), Canonical(n.Kind, n.GroupId, n.HostNo, n.HostId, n.ById, n.StateVersion, n.Seq), ChatId.Unb64(n.Signature))) return "The signature is wrong."; }
        catch { return "The signature is wrong."; }
        return null;
    }

    /// a fixed test of the pure rules and of the bytes, the same on Android. A false result means the failover rules must stay switched off.
    public static bool SelfTest()
    {
        try
        {
            var bytes = Encoding.UTF8.GetString(Canonical(Lease, "G1", 7, "dev-A", "dev-A", 12, 345));
            if (bytes != "moveit-host-v1\nlease\nG1\n7\ndev-A\ndev-A\n12\n345\n") return false;
            if (WaitMs(0) != -1 || WaitMs(1) != 90_000 || WaitMs(2) != 150_000 || WaitMs(3) != 210_000) return false;
            if (!Better(3, 2, "x", 2, 0, "y") || Better(2, 2, "x", 2, 1, "y") || !Better(2, 1, "b", 2, 1, "c") || Better(2, 1, "c", 2, 1, "b")) return false;
            var t = new HostTracker(0);
            var g = SelfTestGroup();
            if (t.Decide(g, Lease, 1, "A", "A", 1, 1000, "M") != HostOffer.Refreshed) return false;
            if (t.Decide(g, Lease, 1, "A", "A", 1, 2000, "M") != HostOffer.Replay) return false;
            if (t.Decide(g, Claim, 2, "B", "B", 1, 30_000, "M") != HostOffer.Held) return false;
            if (t.Decide(g, Claim, 2, "B", "B", 1, 100_000, "M") != HostOffer.NewHost) return false;
            if (t.Decide(g, Lease, 1, "A", "A", 9, 110_000, "M") != HostOffer.Stale) return false;
            if (t.ClaimNo(g, "C", 100_000 + 149_000, false) != 0 || t.ClaimNo(g, "C", 100_000 + 150_000, false) != 3 || t.ClaimNo(g, "C", 100_000 + 150_000, true) != 0) return false;
            return true;
        }
        catch { return false; }
    }

    // only for SelfTest: a server of three devices, no keys (the structure checks run without the signature check)
    static ChatGroup SelfTestGroup() => new("G1", "t", "A", 1, 1, true,
        new() { new("A", "A", "windows", "", GroupRole.Owner, GroupPerm.All, 0), new("B", "B", "windows", "", GroupRole.Admin, GroupPerm.All, 0), new("C", "C", "android", "", GroupRole.Admin, GroupPerm.All, 0), new("M", "M", "android", "", GroupRole.Member, GroupPerm.MemberDefault, 0) },
        new(), 0, "", 0, new ServerInfo(GroupRules.ModeLocal, 1, "", new() { "B", "C" }));
}

/// what ONE device knows about who hosts ONE server. Lives in memory only (after a restart it starts from the admin's signed state and waits LeaseValidMs before it accepts a claim).
/// Time is always passed in as [nowMs] from a monotonic clock of THIS device (Environment.TickCount64): the clocks of two devices are never compared.
public sealed class HostTracker
{
    readonly object gate = new();
    HostNote? cur;       // the last note that made a device the host (null: the host is whoever the signed state says)
    long curAt;          // this device's clock when it last heard that host
    long lastSeq = -1;   // highest Seq seen from the current host

    public HostTracker(long nowMs) { curAt = nowMs; }

    /// the host as this device sees it: a note with a number above the signed state's, otherwise the admin at the number in the signed state
    public (long No, string Id) Current(ChatGroup g)
    {
        lock (gate) return CurrentLocked(g);
    }

    (long No, string Id) CurrentLocked(ChatGroup g)
    {
        var baseNo = g.Server?.HostNo ?? 1;
        return cur != null && cur.HostNo > baseNo ? (cur.HostNo, cur.HostId) : (baseNo, g.OwnerId);
    }

    /// the signed check (signature and who may sign), then the decision. A note that makes its sender the host is remembered (to pass on to others).
    public HostOffer Offer(ChatGroup g, HostNote n, long nowMs, string me)
    {
        if (ChatFailover.Check(g, n) != null) return HostOffer.Rejected;
        lock (gate) return DecideLocked(g, n.Kind, n.HostNo, n.HostId, n.ById, n.Seq, nowMs, me, n);
    }

    /// the decision alone, without the signature (the caller already checked it). Used by the self-test.
    public HostOffer Decide(ChatGroup g, string kind, long hostNo, string hostId, string byId, long seq, long nowMs, string me)
    {
        lock (gate) return DecideLocked(g, kind, hostNo, hostId, byId, seq, nowMs, me, null);
    }

    HostOffer DecideLocked(ChatGroup g, string kind, long hostNo, string hostId, string byId, long seq, long nowMs, string me, HostNote? note)
    {
        if (g.Server == null || ChatFailover.Rank(g, hostId) < 0 || ChatFailover.Rank(g, byId) < 0 || hostNo < 1 || seq < 0) return HostOffer.Rejected;
        if (kind == ChatFailover.Handover ? byId == hostId : byId != hostId) return HostOffer.Rejected;
        var keep = note ?? new HostNote(kind, g.Id, hostNo, hostId, byId, g.Version, seq, "");
        var (curNo, curId) = CurrentLocked(g);
        if (hostNo < curNo) return HostOffer.Stale;
        if (hostNo > curNo + ChatFailover.MaxHostJump) return HostOffer.Rejected;
        if (hostNo == curNo)
        {
            if (hostId == curId)
            {
                if (seq <= lastSeq) return HostOffer.Replay;
                lastSeq = seq; curAt = nowMs;
                if (cur == null || cur.HostNo != hostNo) cur = keep;
                return HostOffer.Refreshed;
            }
            if (!ChatFailover.Better(hostNo, ChatFailover.Rank(g, hostId), hostId, curNo, ChatFailover.Rank(g, curId), curId)) return HostOffer.Stale;
        }
        else if (hostId != curId)
        {
            if (kind == ChatFailover.Handover) { if (byId != curId) return HostOffer.Stale; }   // only the host that is in charge can hand over
            else if (!(curId == me || nowMs - curAt >= ChatFailover.LeaseValidMs)) return HostOffer.Held;   // the host is alive for this device: a claim waits
        }
        cur = keep; curAt = nowMs; lastSeq = seq;
        return HostOffer.NewHost;
    }

    /// this device made a note itself (a claim or a handover it accepted): it is the host now
    public void Made(HostNote n, long nowMs) { lock (gate) { cur = n; curAt = nowMs; lastSeq = n.Seq; } }

    /// the number this device should claim now, or 0 when it should not. [anyoneHeardHost]: a reachable member said it heard the host within HeardWindowMs.
    public long ClaimNo(ChatGroup g, string me, long nowMs, bool anyoneHeardHost)
    {
        lock (gate)
        {
            var rank = ChatFailover.Rank(g, me);
            if (rank < 1) return 0;   // only co-admins claim on a timer; the admin takes hosting back through a handover
            var (curNo, curId) = CurrentLocked(g);
            if (curId == me || anyoneHeardHost) return 0;
            if (nowMs - curAt < ChatFailover.WaitMs(rank)) return 0;
            return curNo + 1;
        }
    }

    /// does this device, by its own clock, hear the current host? (the answer to "did you hear the host in the last minute?")
    public bool Heard(long nowMs) { lock (gate) return nowMs - curAt <= ChatFailover.HeardWindowMs; }

    /// this device was asleep, or just reached the host: start counting its silence again
    public void Grace(long nowMs) { lock (gate) curAt = nowMs; }

    /// the Seq for the next lease this device sends as host: always above the last one, and above the wall clock so that it also grows across a restart
    public long NextSeq(long wallMs) { lock (gate) return Math.Max(lastSeq + 1, wallMs); }

    /// is it time for this host to send its next lease? [lastSentMs] is the monotonic time of the last one it sent.
    public static bool LeaseDue(long lastSentMs, long nowMs) => nowMs - lastSentMs >= ChatFailover.LeaseEveryMs;
}
