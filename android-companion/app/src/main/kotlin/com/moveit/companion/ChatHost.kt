package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/*
 * Local Chat servers, WHO HOSTS (Phase 8C, Android). It joins the failover rules (ChatFailover.kt) to the chat engine:
 *   - the host of a server is the device that every member sends group messages to, and that passes them on. Until a host change it is the owner (admin).
 *   - the host in charge can HAND hosting over to another device that may host (the admin or a co-admin). A device that may host can also TAKE OVER when it has not heard the host for a minute.
 *   - a host change is a small signed note (HostNote). It travels over the encrypted sessions. Everybody checks the signature against the owner's signed group state.
 *   - the host sends a "lease" note every 20 seconds over its open connections, so nobody takes over while it is alive.
 * Members do not have to be paired with a co-admin: a device of a server may talk to the admin and the co-admins of that server (ChatHost.serverPeerKey), checked against the owner's signed state.
 * Such a connection only carries group frames and host notes (ChatEngine drops everything else on it).
 * What the owner still does alone: signing the group state, group keys, new members.
 * A co-admin also takes over by itself (autoClaim), while its chat engine runs. A member that never heard of the new host finds out when it connects to the old host or to the new one.
 * Windows does the same (ChatHost.cs). All devices of a server need a version that knows host notes.
 */
object ChatHost {
    private const val FILE = "moveit_chat_host"
    private val gate = Any()
    private val trackers = HashMap<String, HostTracker>()
    private val lastLease = HashMap<String, Long>()
    private val lastTry = HashMap<String, Long>()   // last automatic take-over attempt per server
    private var lastTick = 0L

    private fun now(): Long = android.os.SystemClock.elapsedRealtime()

    private fun tracker(c: Context, g: ChatGroup): HostTracker = synchronized(gate) {
        trackers.getOrPut(g.id) {
            val t = HostTracker(now())   // a device that just started has "heard" the host a moment ago: nobody can push a host aside in the first minute
            val saved = loadNote(c, g.id)
            if (saved != null && ChatFailover.check(g, saved) == null && saved.hostNo > (g.server?.hostNo ?: 1L)) t.made(saved, now())   // the last host change survives a restart
            t
        }
    }

    // ---- who is the host ----

    /** the device that is the hub of this group now. The owner for every group that is not a server, and until a host change. */
    fun hubOf(c: Context, g: ChatGroup): String {
        if (g.server == null) return g.ownerId
        val id = try { tracker(c, g).current(g).second } catch (e: Exception) { g.ownerId }
        return if (ChatFailover.rank(g, id) >= 0) id else g.ownerId   // a device that was removed or is no co-admin any more cannot be the host
    }

    fun isHub(c: Context, g: ChatGroup): Boolean = hubOf(c, g) == ChatIdentity.deviceId()

    /** the name of a device of the group, for the screens */
    fun nameOf(c: Context, g: ChatGroup, id: String): String {
        if (id == ChatIdentity.deviceId()) return "This phone"
        val known = ChatDevices.get(c, id)
        if (known != null && known.nickname.isNotEmpty()) return known.nickname
        return GroupRules.find(g, id)?.name ?: "another device"
    }

    /** the public key of a device that is NOT paired here but belongs to a server together with this device, where one of the two may host (admin or co-admin). null = no such device. */
    fun serverPeerKey(c: Context, id: String): String? {
        val me = ChatIdentity.deviceId()
        if (id.isEmpty() || id == me) return null
        try {
            for (g in ChatGroups.all(c)) {
                if (g.server == null || g.revoked.contains(id) || GroupRules.find(g, me) == null) continue
                val theirs = GroupRules.find(g, id) ?: continue
                if (ChatFailover.rank(g, id) < 0 && ChatFailover.rank(g, me) < 0) continue
                if (!ChatGroups.intact(c, g)) continue
                return theirs.publicKey
            }
        } catch (e: Exception) { }
        return null
    }

    /** a reason why the host of this server cannot be changed now, or null */
    fun cannotMove(g: ChatGroup): String? {
        if (g.server == null) return "This group is not a server."
        if (ChatFailover.order(g).size < 2) return "Make a member an administrator first. Only the admin and the administrators can host."
        return null
    }

    // ---- notes ----

    private fun noteJson(n: HostNote): JSONObject = JSONObject().put("k", n.kind).put("g", n.groupId).put("no", n.hostNo).put("host", n.hostId)
        .put("by", n.byId).put("ver", n.stateVersion).put("seq", n.seq).put("sig", n.signature)

    private fun noteFrom(o: JSONObject?): HostNote? {
        if (o == null) return null
        val k = o.optString("k"); val g = o.optString("g"); val host = o.optString("host"); val by = o.optString("by"); val sig = o.optString("sig")
        val no = o.optLong("no", -1); val ver = o.optLong("ver", -1); val seq = o.optLong("seq", -1)
        if (k.isEmpty() || k.length > 16 || g.isEmpty() || g.length > 64 || host.isEmpty() || host.length > 64 || by.isEmpty() || by.length > 64 || sig.isEmpty() || sig.length > 200) return null
        if (no < 1 || ver < 0 || seq < 0) return null
        return HostNote(k, g, no, host, by, ver, seq, sig)
    }

    private fun saveNote(c: Context, n: HostNote) {
        try { c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(n.groupId, noteJson(n).toString()).apply() } catch (e: Exception) { }
    }

    private fun loadNote(c: Context, gid: String): HostNote? = try {
        val s = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(gid, null)
        if (s == null) null else noteFrom(JSONObject(s))
    } catch (e: Exception) { null }

    /** the frame that carries a note. "ips": where the NEW host can be reached (this device's knowledge). "roster": for the new host only, where the other members were reached. */
    private fun frame(c: Context, g: ChatGroup, n: HostNote, roster: Boolean): JSONObject {
        val me = ChatIdentity.deviceId()
        val ips = if (n.hostId == me) P2p.localIps() else ChatPeers.ips(c, n.hostId)
        val o = JSONObject().put("t", "hnote").put("n", noteJson(n)).put("ips", JSONArray(ips.take(3)))
        if (roster) {
            val r = JSONObject()
            for (m in g.members) if (m.id != me && m.id != n.hostId) { val l = ChatPeers.ips(c, m.id); if (l.isNotEmpty()) r.put(m.id, JSONArray(l.take(3))) }
            o.put("roster", r)
        }
        return o
    }

    private fun takeIps(c: Context, id: String, a: JSONArray?) {
        if (a == null) return
        for (i in 0 until minOf(a.length(), 3)) { val ip = a.optString(i); if (ip.isNotEmpty() && ip.length <= 64) ChatPeers.note(c, id, ip) }   // a wrong address only fails to connect: the handshake proves the key
    }

    private fun takeRoster(c: Context, g: ChatGroup, ro: JSONObject?) {
        if (ro == null) return
        val me = ChatIdentity.deviceId()
        val keys = ro.keys(); var left = 50
        while (keys.hasNext() && left-- > 0) { val id = keys.next(); if (GroupRules.find(g, id) != null && id != me) takeIps(c, id, ro.optJSONArray(id)) }
    }

    // ---- receiving ----

    /** a "hnote" frame arrived on the authenticated session of [from]. Runs on the session thread. */
    fun receive(c: Context, from: String, r: JSONObject) {
        val n = noteFrom(r.optJSONObject("n")) ?: return
        val g = ChatGroups.get(c, n.groupId) ?: return
        val me = ChatIdentity.deviceId()
        if (g.server == null || !ChatGroups.intact(c, g) || GroupRules.find(g, me) == null || GroupRules.find(g, from) == null) return
        val res = try { tracker(c, g).offer(g, n, now(), me) } catch (e: Exception) { return }
        if (res != HostOffer.NEW_HOST && res != HostOffer.REFRESHED) return
        takeIps(c, n.hostId, r.optJSONArray("ips"))
        // an administrator also learns from the host where the members are: it needs that to take over by itself
        if (from == n.hostId && ChatFailover.rank(g, me) >= 0) takeRoster(c, g, r.optJSONObject("roster"))
        if (res == HostOffer.REFRESHED) return
        saveNote(c, n)
        if (n.hostId == me) {   // this device is the host now: it must stay reachable (a notification with a Stop button shows), and it learns where the members were reached
            try { if (!ChatEngine.backgroundActive) ChatEngine.startBackground(c, 0) } catch (e: Exception) { }
            takeRoster(c, g, r.optJSONObject("roster"))
        }
        ChatEngine.onChange?.invoke("g:" + g.id)
        val out = frame(c, g, n, false)
        Thread({
            try {
                if (n.hostId == me) {   // tell every member itself (they may not have been connected to the old host): that is how a member finds the new host
                    for (m in g.members) if (m.id != me && m.id != from) ChatEngine.sendFrameTo(c, m.id, out)
                } else {
                    for (p in ChatEngine.connectedPeers()) if (p != from && p != me && GroupRules.find(g, p) != null) ChatEngine.sendFileFrame(p, out)   // pass it on to whoever is connected
                }
            } catch (e: Exception) { }
        }, "moveit-chat-host").start()
    }

    /** a session with [peer] started: tell it who the host is, when that is not the owner (it may have been away during the change) */
    fun sendNotes(c: Context, peer: String) {
        ChatGroupPush.onSession(c, peer)   // the member list first: the note is checked against it
        try {
            val me = ChatIdentity.deviceId()
            for (g in ChatGroups.all(c)) {
                if (g.server == null || GroupRules.find(g, me) == null || GroupRules.find(g, peer) == null || !ChatGroups.intact(c, g)) continue
                val n = loadNote(c, g.id) ?: continue
                val hub = hubOf(c, g)
                if (n.hostId != hub || n.hostNo < (g.server?.hostNo ?: 1L) || ChatFailover.check(g, n) != null) continue
                ChatEngine.sendFileFrame(peer, frame(c, g, n, false))
            }
        } catch (e: Exception) { }
    }

    // ---- lease: the host says it is alive ----

    /** called every few seconds by the chat engine while it runs */
    fun tick(c: Context) {
        try {
            val me = ChatIdentity.deviceId()
            val at = now()
            val slept = synchronized(gate) { val gap = lastTick != 0L && at - lastTick > 45_000L; lastTick = at; gap }
            if (slept) synchronized(gate) { trackers.values.forEach { it.grace(at) } }   // after sleep or a restart of the engine, silence proves nothing
            for (g in ChatGroups.all(c)) {
                if (g.server == null || ChatFailover.rank(g, me) < 0 || !ChatGroups.intact(c, g)) continue
                if (hubOf(c, g) != me) { autoClaim(c, g, me); continue }
                val t = now()
                val last = synchronized(gate) { lastLease[g.id] ?: 0L }
                if (!HostTracker.leaseDue(last, t)) continue
                synchronized(gate) { lastLease[g.id] = t }
                val tr = tracker(c, g)
                val n = ChatFailover.make(ChatFailover.LEASE, g, tr.current(g).first, me, tr.nextSeq(System.currentTimeMillis())) ?: continue
                tr.made(n, t)
                val fr = frame(c, g, n, false)
                val withRoster = frame(c, g, n, true)
                for (m in g.members) if (m.id != me) ChatEngine.sendFileFrame(m.id, if (ChatFailover.rank(g, m.id) >= 0) withRoster else fr)   // only over connections that are open: a lease never dials
            }
        } catch (e: Exception) { }
    }

    // ---- an administrator takes over by itself ----

    /**
     * After 90 seconds of silence (150 and 210 for the second and third administrator) this device first tries to reach the host.
     * It claims only when the host cannot be reached AND at least one other member can: a phone that lost its own Wi-Fi must not claim.
     */
    private fun autoClaim(c: Context, g: ChatGroup, me: String) {
        if (ChatFailover.rank(g, me) < 1 || cannotMove(g) != null) return
        val tr = tracker(c, g)
        val t = now()
        if (tr.claimNo(g, me, t, false) == 0L) return
        synchronized(gate) {
            if (t - (lastTry[g.id] ?: 0L) < 30_000L) return
            lastTry[g.id] = t
        }
        val host = tr.current(g).second
        Thread({
            try {
                val ping = JSONObject().put("t", "ping")
                if (ChatEngine.sendFrameTo(c, host, ping)) { tr.grace(now()); return@Thread }
                if (g.members.none { it.id != me && it.id != host && ChatEngine.sendFrameTo(c, it.id, ping) }) return@Thread
                if (tr.current(g).second != host || tr.claimNo(g, me, now(), false) == 0L) return@Thread   // a note arrived meanwhile
                takeOver(c, g.id)
            } catch (e: Exception) { }
        }, "moveit-chat-claim").start()
    }

    // ---- changing host (called from the screens, off the main thread for the dialling part) ----

    /** the host in charge hands hosting to [toId]. null = done (members are told in the background), otherwise a readable reason. */
    fun handover(c: Context, gid: String, toId: String): String? {
        val g = ChatGroups.get(c, gid) ?: return "The server is not on this phone any more."
        val me = ChatIdentity.deviceId()
        cannotMove(g)?.let { return it }
        if (!ChatGroups.intact(c, g)) return "The group is locked."
        val tr = tracker(c, g)
        val (no, host) = tr.current(g)
        if (host != me) return "Only the device that hosts the server now can hand hosting over."
        if (toId == me || ChatFailover.rank(g, toId) < 0) return "That device may not host this server."
        val n = ChatFailover.make(ChatFailover.HANDOVER, g, no + 1, toId, tr.nextSeq(System.currentTimeMillis())) ?: return "The hand-over could not be signed."
        tr.made(n, now())
        saveNote(c, n)
        ChatEngine.onChange?.invoke("g:" + g.id)
        announce(c, g, n)
        return null
    }

    /** this device takes hosting over because it has not heard the host for a minute. null = done, otherwise a readable reason. */
    fun takeOver(c: Context, gid: String): String? {
        val g = ChatGroups.get(c, gid) ?: return "The server is not on this phone any more."
        val me = ChatIdentity.deviceId()
        cannotMove(g)?.let { return it }
        if (!ChatGroups.intact(c, g)) return "The group is locked."
        if (ChatFailover.rank(g, me) < 0) return "Only the admin and the administrators can host this server."
        val tr = tracker(c, g)
        val (no, host) = tr.current(g)
        if (host == me) return "This phone already hosts the server."
        if (tr.heard(now())) return "The host answered a moment ago. Ask it to hand hosting over, or try again in a minute if it is really gone."
        val n = ChatFailover.make(ChatFailover.CLAIM, g, no + 1, me, tr.nextSeq(System.currentTimeMillis())) ?: return "The take-over could not be signed."
        tr.made(n, now())
        saveNote(c, n)
        ChatEngine.onChange?.invoke("g:" + g.id)
        announce(c, g, n)
        return null
    }

    /** the note goes to the new host first (with the addresses of the members) and then to every other member, in the background */
    private fun announce(c: Context, g: ChatGroup, n: HostNote) {
        val me = ChatIdentity.deviceId()
        Thread({
            try {
                if (n.hostId != me) ChatEngine.sendFrameTo(c, n.hostId, frame(c, g, n, true))
                val plain = frame(c, g, n, false)
                for (m in g.members) if (m.id != me && m.id != n.hostId) Thread({ ChatEngine.sendFrameTo(c, m.id, plain) }, "moveit-chat-host").start()
            } catch (e: Exception) { }
        }, "moveit-chat-host").start()
    }
}
