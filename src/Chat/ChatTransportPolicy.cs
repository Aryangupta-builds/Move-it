namespace MoveIt;

// Transport policy for Local Chat and Global Chat (pure functions: no sockets, no clock, no files, so every rule can be tested).
// The Android mirror is ChatTransportPolicy.kt: the same numbers and the same wording. If one changes, change the other.
//
// Modes (per conversation, with a global default):
//   Local  = LAN only.
//   Global = the internet path (remote address and/or the relay the person runs). Needs Global to be ARMED.
//   Auto   = Local first; Global only as a fallback WHILE Global is armed. Auto NEVER arms Global by itself:
//            while Global is off, Auto behaves exactly like Local.
// Armed = remote access is on (explicit tap, bounded time, auto-expiry) and this device is on the allowlist and the vault is unlocked.
// Nothing here changes the wire format: the signed handshake, caps list and frames stay as they are.
public enum ChatLinkMode { Local, Global, Auto }
public enum ChatTransportKind { None, Local, Remote, Relay }
// What a connect is FOR. Any = race every allowed path (normal connect). LocalOnly / GlobalOnly = the one-tap swap: only that side is dialled, so a session of the wrong kind can never be created.
public enum ChatConnectGoal { Any, LocalOnly, GlobalOnly }

public readonly record struct ChatModeResolution(bool AllowLocal, bool AllowGlobal, bool GlobalFirst, string Reason);
public readonly record struct ChatAttempt(ChatTransportKind Kind, int StartDelayMs, int TimeoutMs);
public readonly record struct ChatRaceResult(ChatTransportKind Kind, long FinishedAtMs, bool Authenticated);
public readonly record struct ChatArmState(bool Enabled, long UntilMs);

public static class ChatTransportPolicy
{
    // ---- numbers (same on Windows and Android) ----
    public const int LocalConnectMs = 1500;        // one local candidate
    public const int RemoteConnectMs = 4000;       // remote TCP connect (DNS is bounded by the same budget)
    public const int RelayOverallMs = 8000;        // relay, start to authenticated
    public const int ConnectCapMs = 10_000;        // the whole connect
    public const int LocalHeadStartMs = 300;       // local gets this head start over the internet paths
    public const int StaggerMs = 250;              // between the others
    public const int PrewarmParallel = 4;          // sessions opened at once when the page or a conversation opens
    public const int KeepalivePingMs = 12_000;     // ping every ~12 s
    public const int DeadAfterMs = 30_000;         // silent this long = dead
    public const int FlushAfterReadyMs = 300;      // a queued message is sent at most this long after the session is ready
    public const int DefaultArmMinutes = 60;       // unchanged
    public const int ReturnProbeMs = 10_000;       // on a Global transport (mode Auto or Local): look for the Local path again this often, and at once when the network changes
    public const int SwapTargetMs = 2000;          // a Local <-> Global swap should be done within this
    public static readonly int[] OpenPageBackoffMs = { 1000, 2000, 4000, 8000, 15_000, 30_000 };   // page open: fast, capped
    public const int ClosedBackoffFirstMs = 15_000;   // page closed / background: the conservative schedule, as before
    public const int ClosedBackoffCapMs = 300_000;

    // ---- mode resolution ----
    // armed = remote access is on, not expired, this peer allowed. locked = the vault is locked (remote stays off).
    public static ChatModeResolution Resolve(ChatLinkMode mode, bool armed, bool peerAllowed, bool locked)
    {
        var globalOk = armed && peerAllowed && !locked;
        switch (mode)
        {
            case ChatLinkMode.Local:
                return new(true, false, false, "Local only.");
            case ChatLinkMode.Global:
                // Global asked but not armed: no internet attempt of any kind. Local stays allowed so an expiry never leaves the chat dead.
                if (globalOk) return new(true, true, true, "Global.");
                return new(true, false, false, locked ? "Locked: Global stays off." : !armed ? "Global is off." : "This device is not allowed for Global.");
            default:   // Auto
                if (globalOk) return new(true, true, false, "Local first, Global as a fallback.");
                return new(true, false, false, "Local only: Global is off.");
        }
    }

    // ---- connect plan: which transports start when ----
    // lastUsed = the transport that won last time (sealed by the caller); it starts first if it is allowed. hasLocal/hasRemote/hasRelay = known candidates.
    public static List<ChatAttempt> Plan(ChatModeResolution r, bool hasLocal, bool hasRemote, bool hasRelay, ChatTransportKind lastUsed = ChatTransportKind.None)
    {
        var order = new List<(ChatTransportKind K, int T)>();
        if (r.AllowLocal && hasLocal) order.Add((ChatTransportKind.Local, LocalConnectMs));
        if (r.AllowGlobal && hasRemote) order.Add((ChatTransportKind.Remote, RemoteConnectMs));
        if (r.AllowGlobal && hasRelay) order.Add((ChatTransportKind.Relay, RelayOverallMs));
        if (r.GlobalFirst) order = order.OrderBy(x => x.K == ChatTransportKind.Local ? 1 : 0).ToList();   // Global chosen: the internet paths lead, Local is the safety net
        var li = order.FindIndex(x => x.K == lastUsed);
        if (li > 0) { var x = order[li]; order.RemoveAt(li); order.Insert(0, x); }   // the winner of last time first
        return Stagger(order);
    }

    // Plan for a connect with a goal. Any = Plan(). LocalOnly = Local and nothing else. GlobalOnly = Remote and Relay only (never Local), and only if the resolution allows Global; no candidate = empty plan.
    // lastUsed only reorders what the goal already allows: it never pulls a disallowed transport into a forced plan.
    public static List<ChatAttempt> PlanForGoal(ChatConnectGoal goal, ChatModeResolution r, bool hasLocal, bool hasRemote, bool hasRelay, ChatTransportKind lastUsed = ChatTransportKind.None)
    {
        if (goal == ChatConnectGoal.Any) return Plan(r, hasLocal, hasRemote, hasRelay, lastUsed);
        var order = new List<(ChatTransportKind K, int T)>();
        if (goal == ChatConnectGoal.LocalOnly)
        {
            if (r.AllowLocal && hasLocal) order.Add((ChatTransportKind.Local, LocalConnectMs));
            return Stagger(order);
        }
        if (!r.AllowGlobal) return new();
        if (hasRemote) order.Add((ChatTransportKind.Remote, RemoteConnectMs));
        if (hasRelay) order.Add((ChatTransportKind.Relay, RelayOverallMs));
        var li = order.FindIndex(x => x.K == lastUsed);
        if (li > 0) { var x = order[li]; order.RemoveAt(li); order.Insert(0, x); }   // Remote before Relay unless the last winner was the relay
        return Stagger(order);
    }

    static List<ChatAttempt> Stagger(List<(ChatTransportKind K, int T)> order)
    {
        var plan = new List<ChatAttempt>();
        var delay = 0;
        for (var i = 0; i < order.Count; i++)
        {
            if (i > 0) delay += order[i - 1].K == ChatTransportKind.Local ? LocalHeadStartMs : StaggerMs;
            plan.Add(new(order[i].K, delay, Math.Min(order[i].T, ConnectCapMs - delay)));
        }
        return plan;
    }

    // ---- race: the first FULLY AUTHENTICATED session wins; a tie goes to Local, then Remote, then Relay ----
    public static ChatRaceResult? PickWinner(IEnumerable<ChatRaceResult> done)
    {
        ChatRaceResult? best = null;
        foreach (var d in done)
        {
            if (!d.Authenticated || d.Kind == ChatTransportKind.None) continue;
            if (best == null || d.FinishedAtMs < best.Value.FinishedAtMs || (d.FinishedAtMs == best.Value.FinishedAtMs && Rank(d.Kind) < Rank(best.Value.Kind))) best = d;
        }
        return best;
    }
    static int Rank(ChatTransportKind k) => k switch { ChatTransportKind.Local => 0, ChatTransportKind.Remote => 1, ChatTransportKind.Relay => 2, _ => 3 };

    // Local-first: while on a Global transport, is it time to switch back? (Auto, or after a swap to Local)
    public static bool ShouldReturnToLocal(ChatLinkMode mode, ChatTransportKind current, bool localReachable)
        => localReachable && (current == ChatTransportKind.Remote || current == ChatTransportKind.Relay) && mode != ChatLinkMode.Global;

    // ---- reconnect schedule ----
    // fails = failures in a row (1 = first). jitter01 in [0,1): +-10 % so devices do not retry in step. Reset fails to 0 on success.
    public static int ReconnectDelayMs(int fails, bool pageOpen, double jitter01 = 0.5)
    {
        if (fails < 1) fails = 1;
        long baseMs = pageOpen
            ? OpenPageBackoffMs[Math.Min(fails - 1, OpenPageBackoffMs.Length - 1)]
            : Math.Min(ClosedBackoffCapMs, (long)ClosedBackoffFirstMs << Math.Min(fails - 1, 5));
        var j = 0.9 + 0.2 * Math.Clamp(jitter01, 0.0, 1.0);
        return (int)Math.Round(baseMs * j);
    }

    // ---- arming: explicit, bounded, expiring ----
    public static ChatArmState Arm(long nowMs, int minutes) => new(true, nowMs + Math.Max(1, minutes) * 60_000L);
    public static ChatArmState Renew(long nowMs, int minutes) => Arm(nowMs, minutes);   // explicit; the same duration as before
    public static bool IsArmed(ChatArmState s, long nowMs) => s.Enabled && s.UntilMs > nowMs;
    // Expired: remote chats close, peers are KEPT (so Renew is one tap). Revoked (turned off): remote chats close AND peers + relay are forgotten (unchanged guarantee).
    public static ChatArmState Expire(ChatArmState s, long nowMs) => IsArmed(s, nowMs) ? s : new(false, 0);
    public static ChatArmState Revoke() => new(false, 0);
    public static bool RevokeForgetsPeers => true;
    public static bool ExpiryForgetsPeers => false;
    public static int MinutesLeft(ChatArmState s, long nowMs) => IsArmed(s, nowMs) ? (int)Math.Max(1, (s.UntilMs - nowMs + 59_999) / 60_000) : 0;

    // ---- mode helpers (pure) ----
    public static ChatLinkMode ParseMode(string? text) => (text ?? "").Trim().ToLowerInvariant() switch { "local" => ChatLinkMode.Local, "global" => ChatLinkMode.Global, _ => ChatLinkMode.Auto };
    public static string ModeName(ChatLinkMode m) => m switch { ChatLinkMode.Local => "local", ChatLinkMode.Global => "global", _ => "auto" };   // what is saved (sealed)
    public static string ModeLabel(ChatLinkMode m) => m switch { ChatLinkMode.Local => "Local", ChatLinkMode.Global => "Global", _ => "Auto" };
    public static bool IsGlobal(ChatTransportKind k) => k is ChatTransportKind.Remote or ChatTransportKind.Relay;

    // the one-tap swap in the conversation header: on a Global link (or in Global mode) it goes to Local, otherwise to Global.
    public static ChatLinkMode SwapTarget(ChatLinkMode mode, ChatTransportKind live) => IsGlobal(live) || (live == ChatTransportKind.None && mode == ChatLinkMode.Global) ? ChatLinkMode.Local : ChatLinkMode.Global;

    // while on a Global transport (and the mode is not Global): is it time to look for the Local path again?
    public static bool ShouldProbeLocal(ChatLinkMode mode, ChatTransportKind current, long sinceLastProbeMs, bool networkJustChanged)
        => mode != ChatLinkMode.Global && IsGlobal(current) && (networkJustChanged || sinceLastProbeMs >= ReturnProbeMs);

    // the local-only note in the conversation when the transport really changes (null = no note: first connect, a drop, or Remote <-> Relay, which are both Global)
    public static string? ChangeNote(ChatTransportKind before, ChatTransportKind now)
    {
        if (before == ChatTransportKind.None || now == ChatTransportKind.None || before == now) return null;
        if (IsGlobal(before) && IsGlobal(now)) return null;
        return SwitchedNote(now);
    }

    // why the conversation is not on Global right now (shown under the pill; plain words)
    public static string QueuedReason(bool armed, bool peerAllowed, bool locked, bool hasAddress)
        => locked ? "Locked: Global stays off." : !armed ? "Global is off. Messages wait." : !peerAllowed ? "This device is not allowed for Global." : !hasAddress ? "No address or relay is saved for this device." : "Waiting for the device.";

    public const string FilesOffNote = "Files over Global are off. Turn them on to send files.";

    // ---- wording (same strings as ChatTransportPolicy.kt) ----
    public static string StatusText(bool connected, bool connecting, ChatTransportKind kind, string link, bool relayed)
    {
        if (connected)
            return kind == ChatTransportKind.Local ? "Local · " + (string.IsNullOrEmpty(link) ? "network" : link)
                 : kind is ChatTransportKind.Remote or ChatTransportKind.Relay ? (relayed || kind == ChatTransportKind.Relay ? "Global · via relay" : "Global · direct")
                 : "Connected";
        return connecting ? "Connecting..." : "Offline";
    }
    public static string CountdownText(ChatArmState s, long nowMs)
    {
        var m = MinutesLeft(s, nowMs);
        return m <= 0 ? "Global off" : "Global on · " + (m >= 120 ? (m / 60) + " h left" : m + " min left");
    }
    public static string SwitchText(ChatTransportKind to) => to == ChatTransportKind.Local ? "Switching to Local..." : "Switching to Global...";
    public static string SwitchedNote(ChatTransportKind to) => to == ChatTransportKind.Local ? "Switched to Local" : "Switched to Global";   // a local-only system note: never sent to the peer
}
