package com.moveit.companion

/**
 * Transport policy for Local Chat and Global Chat (pure functions: no sockets, no clock, no files, so every rule can be tested).
 * The Windows mirror is ChatTransportPolicy.cs: the same numbers and the same wording. If one changes, change the other.
 *
 * Modes (per conversation, with a global default):
 *  Local  = LAN only.
 *  Global = the internet path (remote address and/or the relay the person runs). Needs Global to be ARMED.
 *  Auto   = Local first; Global only as a fallback WHILE Global is armed. Auto NEVER arms Global by itself: while Global is off, Auto behaves like Local.
 * Armed = remote access is on (explicit tap, bounded time, auto-expiry) and this device is on the allowlist and the vault is unlocked.
 * Nothing here changes the wire format: the signed handshake, caps list and frames stay as they are.
 */
enum class ChatLinkMode { Local, Global, Auto }
enum class ChatTransportKind { None, Local, Remote, Relay }
/** What a connect is FOR. Any = race every allowed path (normal connect). LocalOnly / GlobalOnly = the one-tap swap: only that side is dialled, so a session of the wrong kind can never be created. */
enum class ChatConnectGoal { Any, LocalOnly, GlobalOnly }

data class ChatModeResolution(val allowLocal: Boolean, val allowGlobal: Boolean, val globalFirst: Boolean, val reason: String)
data class ChatAttempt(val kind: ChatTransportKind, val startDelayMs: Int, val timeoutMs: Int)
data class ChatRaceResult(val kind: ChatTransportKind, val finishedAtMs: Long, val authenticated: Boolean)
data class ChatArmState(val enabled: Boolean, val untilMs: Long)

object ChatTransportPolicy {
    // ---- numbers (same on Windows and Android) ----
    const val LOCAL_CONNECT_MS = 1500          // one local candidate
    const val REMOTE_CONNECT_MS = 4000         // remote TCP connect (DNS is bounded by the same budget)
    const val RELAY_OVERALL_MS = 8000          // relay, start to authenticated
    const val CONNECT_CAP_MS = 10_000          // the whole connect
    const val LOCAL_HEAD_START_MS = 300        // local gets this head start over the internet paths
    const val STAGGER_MS = 250                 // between the others
    const val PREWARM_PARALLEL = 4             // sessions opened at once when the page or a conversation opens
    const val KEEPALIVE_PING_MS = 12_000       // ping every ~12 s
    const val DEAD_AFTER_MS = 30_000           // silent this long = dead
    const val FLUSH_AFTER_READY_MS = 300       // a queued message is sent at most this long after the session is ready
    const val DEFAULT_ARM_MINUTES = 60         // unchanged
    const val RETURN_PROBE_MS = 10_000         // on a Global transport (mode Auto or Local): look for the Local path again this often, and at once when the network changes
    const val SWAP_TARGET_MS = 2000            // a Local <-> Global swap should be done within this
    val OPEN_PAGE_BACKOFF_MS = intArrayOf(1000, 2000, 4000, 8000, 15_000, 30_000)   // page open: fast, capped
    const val CLOSED_BACKOFF_FIRST_MS = 15_000L   // page closed / background: the conservative schedule, as before
    const val CLOSED_BACKOFF_CAP_MS = 300_000L

    // ---- mode resolution ----
    /** armed = remote access is on and not expired; peerAllowed = this device is on the allowlist; locked = the vault is locked (remote stays off). */
    fun resolve(mode: ChatLinkMode, armed: Boolean, peerAllowed: Boolean, locked: Boolean): ChatModeResolution {
        val globalOk = armed && peerAllowed && !locked
        return when (mode) {
            ChatLinkMode.Local -> ChatModeResolution(true, false, false, "Local only.")
            // Global asked but not armed: no internet attempt of any kind. Local stays allowed so an expiry never leaves the chat dead.
            ChatLinkMode.Global ->
                if (globalOk) ChatModeResolution(true, true, true, "Global.")
                else ChatModeResolution(true, false, false, if (locked) "Locked: Global stays off." else if (!armed) "Global is off." else "This device is not allowed for Global.")
            ChatLinkMode.Auto ->
                if (globalOk) ChatModeResolution(true, true, false, "Local first, Global as a fallback.")
                else ChatModeResolution(true, false, false, "Local only: Global is off.")
        }
    }

    // ---- connect plan: which transports start when ----
    /** lastUsed = the transport that won last time (sealed by the caller); it starts first if it is allowed. */
    fun plan(r: ChatModeResolution, hasLocal: Boolean, hasRemote: Boolean, hasRelay: Boolean, lastUsed: ChatTransportKind = ChatTransportKind.None): List<ChatAttempt> {
        var order = mutableListOf<Pair<ChatTransportKind, Int>>()
        if (r.allowLocal && hasLocal) order.add(ChatTransportKind.Local to LOCAL_CONNECT_MS)
        if (r.allowGlobal && hasRemote) order.add(ChatTransportKind.Remote to REMOTE_CONNECT_MS)
        if (r.allowGlobal && hasRelay) order.add(ChatTransportKind.Relay to RELAY_OVERALL_MS)
        if (r.globalFirst) order = order.sortedBy { if (it.first == ChatTransportKind.Local) 1 else 0 }.toMutableList()   // stable: the internet paths lead, Local is the safety net
        val li = order.indexOfFirst { it.first == lastUsed }
        if (li > 0) { val x = order.removeAt(li); order.add(0, x) }   // the winner of last time first
        return stagger(order)
    }

    /**
     * Plan for a connect with a goal. Any = plan(). LocalOnly = Local and nothing else. GlobalOnly = Remote and Relay only (never Local), and only if the resolution allows Global; no candidate = empty plan.
     * lastUsed only reorders what the goal already allows: it never pulls a disallowed transport into a forced plan.
     */
    fun planForGoal(goal: ChatConnectGoal, r: ChatModeResolution, hasLocal: Boolean, hasRemote: Boolean, hasRelay: Boolean, lastUsed: ChatTransportKind = ChatTransportKind.None): List<ChatAttempt> {
        if (goal == ChatConnectGoal.Any) return plan(r, hasLocal, hasRemote, hasRelay, lastUsed)
        val order = mutableListOf<Pair<ChatTransportKind, Int>>()
        if (goal == ChatConnectGoal.LocalOnly) {
            if (r.allowLocal && hasLocal) order.add(ChatTransportKind.Local to LOCAL_CONNECT_MS)
            return stagger(order)
        }
        if (!r.allowGlobal) return emptyList()
        if (hasRemote) order.add(ChatTransportKind.Remote to REMOTE_CONNECT_MS)
        if (hasRelay) order.add(ChatTransportKind.Relay to RELAY_OVERALL_MS)
        val li = order.indexOfFirst { it.first == lastUsed }
        if (li > 0) { val x = order.removeAt(li); order.add(0, x) }   // Remote before Relay unless the last winner was the relay
        return stagger(order)
    }

    private fun stagger(order: List<Pair<ChatTransportKind, Int>>): List<ChatAttempt> {
        val plan = ArrayList<ChatAttempt>()
        var delay = 0
        for (i in order.indices) {
            if (i > 0) delay += if (order[i - 1].first == ChatTransportKind.Local) LOCAL_HEAD_START_MS else STAGGER_MS
            plan.add(ChatAttempt(order[i].first, delay, minOf(order[i].second, CONNECT_CAP_MS - delay)))
        }
        return plan
    }

    // ---- race: the first FULLY AUTHENTICATED session wins; a tie goes to Local, then Remote, then Relay ----
    fun pickWinner(done: Iterable<ChatRaceResult>): ChatRaceResult? {
        var best: ChatRaceResult? = null
        for (d in done) {
            if (!d.authenticated || d.kind == ChatTransportKind.None) continue
            val b = best
            if (b == null || d.finishedAtMs < b.finishedAtMs || (d.finishedAtMs == b.finishedAtMs && rank(d.kind) < rank(b.kind))) best = d
        }
        return best
    }
    private fun rank(k: ChatTransportKind) = when (k) { ChatTransportKind.Local -> 0; ChatTransportKind.Remote -> 1; ChatTransportKind.Relay -> 2; else -> 3 }

    /** Local-first: while on a Global transport, is it time to switch back? (Auto, or after a swap to Local) */
    fun shouldReturnToLocal(mode: ChatLinkMode, current: ChatTransportKind, localReachable: Boolean): Boolean =
        localReachable && (current == ChatTransportKind.Remote || current == ChatTransportKind.Relay) && mode != ChatLinkMode.Global

    // ---- reconnect schedule ----
    /** fails = failures in a row (1 = first). jitter01 in [0,1): +-10 % so devices do not retry in step. Reset fails to 0 on success. */
    fun reconnectDelayMs(fails: Int, pageOpen: Boolean, jitter01: Double = 0.5): Int {
        val f = if (fails < 1) 1 else fails
        val base: Long = if (pageOpen) OPEN_PAGE_BACKOFF_MS[minOf(f - 1, OPEN_PAGE_BACKOFF_MS.size - 1)].toLong()
        else minOf(CLOSED_BACKOFF_CAP_MS, CLOSED_BACKOFF_FIRST_MS shl minOf(f - 1, 5))
        val j = 0.9 + 0.2 * jitter01.coerceIn(0.0, 1.0)
        return Math.round(base * j).toInt()
    }

    // ---- arming: explicit, bounded, expiring ----
    fun arm(nowMs: Long, minutes: Int) = ChatArmState(true, nowMs + maxOf(1, minutes) * 60_000L)
    fun renew(nowMs: Long, minutes: Int) = arm(nowMs, minutes)   // explicit; the same duration as before
    fun isArmed(s: ChatArmState, nowMs: Long) = s.enabled && s.untilMs > nowMs
    /** Expired: remote chats close, peers are KEPT (so Renew is one tap). Revoked (turned off): remote chats close AND peers + relay are forgotten (unchanged guarantee). */
    fun expire(s: ChatArmState, nowMs: Long) = if (isArmed(s, nowMs)) s else ChatArmState(false, 0)
    fun revoke() = ChatArmState(false, 0)
    const val REVOKE_FORGETS_PEERS = true
    const val EXPIRY_FORGETS_PEERS = false
    fun minutesLeft(s: ChatArmState, nowMs: Long): Int = if (isArmed(s, nowMs)) maxOf(1L, (s.untilMs - nowMs + 59_999) / 60_000).toInt() else 0

    // ---- mode helpers (pure) ----
    fun parseMode(text: String?): ChatLinkMode = when ((text ?: "").trim().lowercase()) { "local" -> ChatLinkMode.Local; "global" -> ChatLinkMode.Global; else -> ChatLinkMode.Auto }
    fun modeName(m: ChatLinkMode): String = when (m) { ChatLinkMode.Local -> "local"; ChatLinkMode.Global -> "global"; ChatLinkMode.Auto -> "auto" }   // what is saved (sealed)
    fun modeLabel(m: ChatLinkMode): String = when (m) { ChatLinkMode.Local -> "Local"; ChatLinkMode.Global -> "Global"; ChatLinkMode.Auto -> "Auto" }
    fun isGlobal(k: ChatTransportKind): Boolean = k == ChatTransportKind.Remote || k == ChatTransportKind.Relay

    /** the one-tap swap in the conversation header: on a Global link (or in Global mode) it goes to Local, otherwise to Global. */
    fun swapTarget(mode: ChatLinkMode, live: ChatTransportKind): ChatLinkMode =
        if (isGlobal(live) || (live == ChatTransportKind.None && mode == ChatLinkMode.Global)) ChatLinkMode.Local else ChatLinkMode.Global

    /** while on a Global transport (and the mode is not Global): is it time to look for the Local path again? */
    fun shouldProbeLocal(mode: ChatLinkMode, current: ChatTransportKind, sinceLastProbeMs: Long, networkJustChanged: Boolean): Boolean =
        mode != ChatLinkMode.Global && isGlobal(current) && (networkJustChanged || sinceLastProbeMs >= RETURN_PROBE_MS)

    /** the local-only note in the conversation when the transport really changes (null = no note: first connect, a drop, or Remote <-> Relay, which are both Global) */
    fun changeNote(before: ChatTransportKind, now: ChatTransportKind): String? {
        if (before == ChatTransportKind.None || now == ChatTransportKind.None || before == now) return null
        if (isGlobal(before) && isGlobal(now)) return null
        return switchedNote(now)
    }

    /** why the conversation is not on Global right now (shown under the pill; plain words) */
    fun queuedReason(armed: Boolean, peerAllowed: Boolean, locked: Boolean, hasAddress: Boolean): String =
        if (locked) "Locked: Global stays off." else if (!armed) "Global is off. Messages wait." else if (!peerAllowed) "This device is not allowed for Global."
        else if (!hasAddress) "No address or relay is saved for this device." else "Waiting for the device."

    const val FILES_OFF_NOTE = "Files over Global are off. Turn them on to send files."

    // ---- wording (same strings as ChatTransportPolicy.cs) ----
    fun statusText(connected: Boolean, connecting: Boolean, kind: ChatTransportKind, link: String, relayed: Boolean): String {
        if (connected) return when (kind) {
            ChatTransportKind.Local -> "Local · " + (if (link.isEmpty()) "network" else link)
            ChatTransportKind.Remote, ChatTransportKind.Relay -> if (relayed || kind == ChatTransportKind.Relay) "Global · via relay" else "Global · direct"
            else -> "Connected"
        }
        return if (connecting) "Connecting..." else "Offline"
    }
    fun countdownText(s: ChatArmState, nowMs: Long): String {
        val m = minutesLeft(s, nowMs)
        return if (m <= 0) "Global off" else "Global on · " + (if (m >= 120) "${m / 60} h left" else "$m min left")
    }
    fun switchText(to: ChatTransportKind) = if (to == ChatTransportKind.Local) "Switching to Local..." else "Switching to Global..."
    fun switchedNote(to: ChatTransportKind) = if (to == ChatTransportKind.Local) "Switched to Local" else "Switched to Global"   // a local-only system note: never sent to the peer
}
