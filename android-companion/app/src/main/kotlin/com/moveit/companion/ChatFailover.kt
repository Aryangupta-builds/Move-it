package com.moveit.companion

/*
 * Local Chat servers, FAILOVER RULES (Phase 8C). Same rules, same bytes and same numbers as the Windows app (ChatFailover.cs). Read the long comment there.
 *
 * This file holds only the DECISIONS and the signed notes. It opens no connection and changes no message path: a server behaves exactly as in 8B until the engine uses it.
 * A host note is signed by a device that may host (the admin first, then the co-admins in the admin's order) and says "in group G, device H is the host, number N":
 *   lease (the host is alive, signed by the host), claim (a co-admin takes over with a higher number, signed by it), handover (the CURRENT host gives hosting to another listed device).
 * Highest number wins; the same number: earlier in the order, then smaller ID. A note has no time: each device measures with its OWN clock how long ago it heard the host.
 * A claim is accepted only when this device has heard nothing from the current host for LEASE_VALID_MS, unless the host itself hands over or this device IS the host.
 * Not here yet (next step of 8C): the engine sending the notes, members dialling a co-admin, the group-member handshake, standby keys for co-admins, and the screens.
 */

data class HostNote(val kind: String, val groupId: String, val hostNo: Long, val hostId: String, val byId: String, val stateVersion: Long, val seq: Long, val signature: String)

enum class HostOffer { REJECTED, STALE, REPLAY, HELD, REFRESHED, NEW_HOST }

object ChatFailover {
    const val LEASE = "lease"
    const val CLAIM = "claim"
    const val HANDOVER = "handover"
    const val LEASE_EVERY_MS = 20_000L
    const val LEASE_VALID_MS = 60_000L
    const val TAKEOVER_AFTER_MS = 90_000L
    const val TAKEOVER_STEP_MS = 60_000L
    const val HEARD_WINDOW_MS = 60_000L
    const val MAX_HOST_JUMP = 16L   // a note may be at most this many numbers ahead of what this device knows

    /** the devices that may host, best first: the admin (owner), then the co-admins in the admin's order. Empty when the group is not a server. */
    fun order(g: ChatGroup): List<String> {
        val s = g.server ?: return emptyList()
        return listOf(g.ownerId) + s.coAdmins
    }

    /** 0 = the admin, 1..3 = co-admin 1..3, -1 = may not host */
    fun rank(g: ChatGroup, id: String): Int = order(g).indexOf(id)

    /** how long a co-admin of this rank waits (on its own clock, counted from the last note of the host) before it may claim. -1 = this rank never claims on a timer. */
    fun waitMs(rank: Int): Long = if (rank < 1) -1L else TAKEOVER_AFTER_MS + (rank - 1) * TAKEOVER_STEP_MS

    /** true when the first host beats the second: higher number, then earlier in the order, then smaller ID */
    fun better(noA: Long, rankA: Int, idA: String, noB: Long, rankB: Int, idB: String): Boolean {
        if (noA != noB) return noA > noB
        if (rankA != rankB) return rankA < rankB
        return idA < idB   // ordinal, like string.CompareOrdinal on Windows
    }

    /** the exact bytes that are signed. Same text on Windows. */
    fun canonical(kind: String, gid: String, hostNo: Long, hostId: String, byId: String, stateVersion: Long, seq: Long): ByteArray =
        (listOf("moveit-host-v1", kind, gid, hostNo.toString(), hostId, byId, stateVersion.toString(), seq.toString()).joinToString("\n") + "\n").toByteArray(Charsets.UTF_8)

    /** a signed note made by THIS device. null when this device may not make it (not in the order, wrong kind for the host, or a handover to itself). */
    fun make(kind: String, g: ChatGroup, hostNo: Long, hostId: String, seq: Long): HostNote? {
        val me = ChatIdentity.deviceId()
        if (g.server == null || hostNo < 1 || seq < 0 || rank(g, me) < 0 || rank(g, hostId) < 0) return null
        when (kind) {
            LEASE, CLAIM -> if (hostId != me) return null
            HANDOVER -> if (hostId == me) return null
            else -> return null
        }
        val sig = ChatIdentity.b64(ChatIdentity.sign(canonical(kind, g.id, hostNo, hostId, me, g.version, seq)))
        return HostNote(kind, g.id, hostNo, hostId, me, g.version, seq, sig)
    }

    /** null when the note is well formed and really signed by a device that may sign it in THIS group state; otherwise a short reason. No time and no history is looked at here. */
    fun check(g: ChatGroup, n: HostNote): String? {
        if (g.server == null) return "This group is not a server."
        if (n.groupId != g.id) return "The note is for another group."
        if (n.kind != LEASE && n.kind != CLAIM && n.kind != HANDOVER) return "The note has an unknown kind."
        if (n.hostNo < 1 || n.hostNo > 1_000_000_000_000L || n.seq < 0 || n.stateVersion < 0) return "The note has a wrong number."
        if (n.hostId.isEmpty() || n.hostId.length > 64 || n.byId.isEmpty() || n.byId.length > 64) return "The note has a wrong device."
        if (rank(g, n.hostId) < 0 || rank(g, n.byId) < 0) return "That device may not host this server."
        if (if (n.kind == HANDOVER) n.byId == n.hostId else n.byId != n.hostId) return "The note is signed by the wrong device."
        val by = GroupRules.find(g, n.byId)
        if (by == null || n.signature.isEmpty() || n.signature.length > 200) return "The note is not signed."
        val ok = try { ChatIdentity.verify(ChatIdentity.unb64(by.publicKey), canonical(n.kind, n.groupId, n.hostNo, n.hostId, n.byId, n.stateVersion, n.seq), ChatIdentity.unb64(n.signature)) } catch (e: Exception) { false }
        return if (ok) null else "The signature is wrong."
    }

    /** a fixed test of the pure rules and of the bytes, the same as on Windows. false = the failover rules must stay switched off. */
    fun selfTest(): Boolean = try {
        val bytes = String(canonical(LEASE, "G1", 7, "dev-A", "dev-A", 12, 345), Charsets.UTF_8)
        if (bytes != "moveit-host-v1\nlease\nG1\n7\ndev-A\ndev-A\n12\n345\n") false
        else if (waitMs(0) != -1L || waitMs(1) != 90_000L || waitMs(2) != 150_000L || waitMs(3) != 210_000L) false
        else if (!better(3, 2, "x", 2, 0, "y") || better(2, 2, "x", 2, 1, "y") || !better(2, 1, "b", 2, 1, "c") || better(2, 1, "c", 2, 1, "b")) false
        else {
            val t = HostTracker(0)
            val g = selfTestGroup()
            !(t.decide(g, LEASE, 1, "A", "A", 1, 1000, "M") != HostOffer.REFRESHED ||
                t.decide(g, LEASE, 1, "A", "A", 1, 2000, "M") != HostOffer.REPLAY ||
                t.decide(g, CLAIM, 2, "B", "B", 1, 30_000, "M") != HostOffer.HELD ||
                t.decide(g, CLAIM, 2, "B", "B", 1, 100_000, "M") != HostOffer.NEW_HOST ||
                t.decide(g, LEASE, 1, "A", "A", 9, 110_000, "M") != HostOffer.STALE ||
                t.claimNo(g, "C", 100_000L + 149_000L, false) != 0L || t.claimNo(g, "C", 100_000L + 150_000L, false) != 3L || t.claimNo(g, "C", 100_000L + 150_000L, true) != 0L)
        }
    } catch (e: Exception) { false }

    // only for selfTest: a server of three devices and a member, no keys (the structure checks run without the signature check)
    private fun selfTestGroup() = ChatGroup(
        "G1", "t", "A", 1L, 1, true,
        listOf(
            GroupMember("A", "A", "windows", "", GroupRole.OWNER, GroupPerm.ALL, 0L),
            GroupMember("B", "B", "windows", "", GroupRole.ADMIN, GroupPerm.ALL, 0L),
            GroupMember("C", "C", "android", "", GroupRole.ADMIN, GroupPerm.ALL, 0L),
            GroupMember("M", "M", "android", "", GroupRole.MEMBER, GroupPerm.MEMBER_DEFAULT, 0L)
        ),
        emptyList(), 0L, "", 0, ServerInfo(GroupRules.MODE_LOCAL, 1L, "", listOf("B", "C"))
    )
}

/**
 * what ONE device knows about who hosts ONE server. Lives in memory only (after a restart it starts from the admin's signed state and waits LEASE_VALID_MS before it accepts a claim).
 * Time is always passed in as [nowMs] from a monotonic clock of THIS device (SystemClock.elapsedRealtime()): the clocks of two devices are never compared.
 */
class HostTracker(nowMs: Long) {
    private val lock = Any()
    private var cur: HostNote? = null   // the last note that made a device the host (null: the host is whoever the signed state says)
    private var curAt: Long = nowMs     // this device's clock when it last heard that host
    private var lastSeq: Long = -1L     // highest seq seen from the current host

    /** the host as this device sees it: a note with a number above the signed state's, otherwise the admin at the number in the signed state */
    fun current(g: ChatGroup): Pair<Long, String> = synchronized(lock) { currentLocked(g) }

    private fun currentLocked(g: ChatGroup): Pair<Long, String> {
        val baseNo = g.server?.hostNo ?: 1L
        val c = cur
        return if (c != null && c.hostNo > baseNo) Pair(c.hostNo, c.hostId) else Pair(baseNo, g.ownerId)
    }

    /** the signed check (signature and who may sign), then the decision. A note that makes its sender the host is remembered (to pass on to others). */
    fun offer(g: ChatGroup, n: HostNote, nowMs: Long, me: String): HostOffer {
        if (ChatFailover.check(g, n) != null) return HostOffer.REJECTED
        return synchronized(lock) { decideLocked(g, n.kind, n.hostNo, n.hostId, n.byId, n.seq, nowMs, me, n) }
    }

    /** the decision alone, without the signature (the caller already checked it). Used by the self-test. */
    fun decide(g: ChatGroup, kind: String, hostNo: Long, hostId: String, byId: String, seq: Long, nowMs: Long, me: String): HostOffer =
        synchronized(lock) { decideLocked(g, kind, hostNo, hostId, byId, seq, nowMs, me, null) }

    private fun decideLocked(g: ChatGroup, kind: String, hostNo: Long, hostId: String, byId: String, seq: Long, nowMs: Long, me: String, note: HostNote?): HostOffer {
        if (g.server == null || ChatFailover.rank(g, hostId) < 0 || ChatFailover.rank(g, byId) < 0 || hostNo < 1 || seq < 0) return HostOffer.REJECTED
        if (if (kind == ChatFailover.HANDOVER) byId == hostId else byId != hostId) return HostOffer.REJECTED
        val keep = note ?: HostNote(kind, g.id, hostNo, hostId, byId, g.version, seq, "")
        val (curNo, curId) = currentLocked(g)
        if (hostNo < curNo) return HostOffer.STALE
        if (hostNo > curNo + ChatFailover.MAX_HOST_JUMP) return HostOffer.REJECTED
        if (hostNo == curNo) {
            if (hostId == curId) {
                if (seq <= lastSeq) return HostOffer.REPLAY
                lastSeq = seq; curAt = nowMs
                val c = cur
                if (c == null || c.hostNo != hostNo) cur = keep
                return HostOffer.REFRESHED
            }
            if (!ChatFailover.better(hostNo, ChatFailover.rank(g, hostId), hostId, curNo, ChatFailover.rank(g, curId), curId)) return HostOffer.STALE
        } else if (hostId != curId) {
            if (kind == ChatFailover.HANDOVER) { if (byId != curId) return HostOffer.STALE }   // only the host that is in charge can hand over
            else if (!(curId == me || nowMs - curAt >= ChatFailover.LEASE_VALID_MS)) return HostOffer.HELD   // the host is alive for this device: a claim waits
        }
        cur = keep; curAt = nowMs; lastSeq = seq
        return HostOffer.NEW_HOST
    }

    /** this device made a note itself (a claim or a handover it accepted): it is the host now */
    fun made(n: HostNote, nowMs: Long) { synchronized(lock) { cur = n; curAt = nowMs; lastSeq = n.seq } }

    /** the number this device should claim now, or 0 when it should not. [anyoneHeardHost]: a reachable member said it heard the host within HEARD_WINDOW_MS. */
    fun claimNo(g: ChatGroup, me: String, nowMs: Long, anyoneHeardHost: Boolean): Long = synchronized(lock) {
        val rank = ChatFailover.rank(g, me)
        if (rank < 1) return@synchronized 0L   // only co-admins claim on a timer; the admin takes hosting back through a handover
        val (curNo, curId) = currentLocked(g)
        if (curId == me || anyoneHeardHost) return@synchronized 0L
        if (nowMs - curAt < ChatFailover.waitMs(rank)) return@synchronized 0L
        curNo + 1
    }

    /** does this device, by its own clock, hear the current host? (the answer to "did you hear the host in the last minute?") */
    fun heard(nowMs: Long): Boolean = synchronized(lock) { nowMs - curAt <= ChatFailover.HEARD_WINDOW_MS }

    /** this device was asleep, or just reached the host: start counting its silence again */
    fun grace(nowMs: Long) { synchronized(lock) { curAt = nowMs } }

    /** the seq for the next lease this device sends as host: always above the last one, and above the wall clock so that it also grows across a restart */
    fun nextSeq(wallMs: Long): Long = synchronized(lock) { maxOf(lastSeq + 1, wallMs) }

    companion object {
        /** is it time for this host to send its next lease? [lastSentMs] is the monotonic time of the last one it sent. */
        fun leaseDue(lastSentMs: Long, nowMs: Long): Boolean = nowMs - lastSentMs >= ChatFailover.LEASE_EVERY_MS
    }
}
