package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Local Chat, group messages stored on this phone (Phase 3, part 2B): app-private files chat_groups/<group id>.json. Saved sealed (ChatVault.kt), like the one-to-one history.
 * [sig] is the SENDER's signature over the message (see ChatEngine.gBytes): the owner forwards messages and cannot change or invent one. A message is identified by (from, id).
 * [to] = the devices THIS phone still has to hand the message to (the owner for a member's own message; every other member for the owner's own or a forwarded message),
 * [acked] = the ones that confirmed. They drive "delivered to 2 of 3" and the automatic resend.
 * [rcpt] = signed delivery receipts (member ID -> its signature, see ChatEngine.grBytes): on a message this phone SENT they show which members got it; on a message the owner
 * forwarded they wait to be passed on to the sender. [fwd] = the receipts the owner already passed on.
 * [view] (Phase 8C, one-view message in a group): 0 = a normal message. Received: 1 = not opened yet (the text is still stored), 2 = opened here (text erased), 3 = erased unopened after 7 days.
 * Sent by this phone: 1 = the text is kept only until every device in [to] confirmed it (at most 24 hours), then 2 = erased (only a note stays). Each member opens ITS OWN copy: the sender is not told who opened it.
 * [ttl] / [exp] (Phase 8D, disappearing message in a group): ttl = the timer the SENDER chose, in seconds (0 = none). It is signed and encrypted under the tag "tl<seconds>:" + the ID (frame "gtmsg"),
 * so the owner that forwards a message cannot change it. [exp] = when THIS device erases the text (milliseconds), counted from the time the message arrived here and checked against the group's timer policy
 * HERE (GroupTtl.effective), never decided by the sender. Sent by this phone: the clock starts when everybody it was meant for confirmed it (at most 24 hours after sending). Erased = text and ct are emptied, a note stays.
 * A one-view message is signed and encrypted under the tag "ov:" + its ID (a different frame type, "gvmsg"), so it can never be turned into a normal message. [ct] of one is dropped as soon as nothing has to be passed on.
 */
data class GMsg(val id: String, val from: String, val mine: Boolean, val ts: Long, val at: Long, val seq: Long, val text: String, val sig: String, val to: List<String>, val acked: List<String>,
                val rcpt: Map<String, String> = emptyMap(), val fwd: List<String> = emptyList(),
                val ep: Int = 0, val ct: String = "", val view: Int = 0, val ttl: Long = 0, val exp: Long = 0)   // ep / ct (Phase 4): the key version and the ENCRYPTED text as it travels (nonce + ciphertext + tag, base64url). sig covers ct, not the plain text. ep = 0: saved before group encryption existed, shown but never sent again.

object ChatGroupStore {
    private const val MAX = 2000   // per group; the oldest are dropped (resource limit)
    private val gate = Any()
    private val mem = HashMap<String, List<GMsg>>()   // Incognito: the only copy

    fun forgetMemory() = synchronized(gate) { mem.clear(); lastSweep = 0L; nextDue = Long.MAX_VALUE }

    /** the group conversations that exist in the current mode */
    private fun names(c: Context): List<String> = synchronized(gate) {
        if (ChatMode.incognito(c)) mem.keys.toList()
        else dir(c).listFiles { x -> x.name.endsWith(".json") }?.map { it.name.removeSuffix(".json") } ?: emptyList()
    }

    private fun dir(c: Context) = File(c.filesDir, "chat_groups").also { it.mkdirs() }

    private fun file(c: Context, gid: String): File {
        val safe = gid.filter { (it in 'a'..'z') || (it in 'A'..'Z') || (it in '0'..'9') || it == '-' || it == '_' }   // an ID can never point outside the folder
        require(safe.isNotEmpty() && safe.length <= 64) { "Not a valid group ID." }
        return File(dir(c), "$safe.json")
    }

    private fun strings(a: JSONArray) = List(a.length()) { a.getString(it) }

    private const val ONE_VIEW_MS = 7L * 86_400_000
    private const val RELAY_MS = 86_400_000L

    /** one-view rules (see GMsg). Counted from the time the message ARRIVED here, decided here, never by the sender. A clock set back erases (it never extends). true = something changed. */
    private fun expire(list: MutableList<GMsg>): Boolean {
        val now = System.currentTimeMillis(); var changed = false
        for (i in list.indices) {
            val m = list[i]
            val back = m.at - now > 300_000
            if (m.view == 0) {
                if (m.exp > 0 && (m.text.isNotEmpty() || m.ct.isNotEmpty())) {
                    if (now >= m.exp || back) { list[i] = m.copy(text = "", ct = ""); changed = true }   // a clock set back erases, it never extends
                    else nextDue = minOf(nextDue, m.exp)
                }
                continue
            }
            var n = m
            if (m.mine) {
                if (m.view == 1 && (m.to.all { m.acked.contains(it) } || now - m.at >= RELAY_MS || back)) n = m.copy(text = "", ct = "", view = 2)
            } else {
                if (m.view == 1 && (now - m.at >= ONE_VIEW_MS || back)) n = m.copy(text = "", view = 3)
                val k = n
                if (k.ct.isNotEmpty() && (k.to.all { k.acked.contains(it) } || now - k.at >= RELAY_MS || back)) n = k.copy(ct = "")   // nothing left to pass on
            }
            if (n !== m) { list[i] = n; changed = true }
        }
        return changed
    }

    private var lastSweep = 0L
    private var nextDue = Long.MAX_VALUE   // the earliest time a disappearing message is due

    // the timer chosen for NEW messages in a group (a file next to the history; a number of seconds, 0 = none)
    private fun timerFile(c: Context, gid: String) = File(file(c, gid).path.removeSuffix(".json") + ".timer")
    fun timer(c: Context, gid: String): Long = try { timerFile(c, gid).readText().trim().toLong().let { if (GroupTtl.known(it) && it > 0) it else 300L } } catch (e: Exception) { 300L }
    fun setTimer(c: Context, gid: String, seconds: Long) { timerFile(c, gid).writeText(seconds.toString()) }

    /** erases what is due (about once a minute); returns the conversations ("g:" + group ID) that changed */
    fun sweep(c: Context): List<String> {
        val hit = ArrayList<String>()
        val now = System.currentTimeMillis()
        if (now >= lastSweep && now - lastSweep < 60_000 && now < nextDue) return hit
        lastSweep = now; nextDue = Long.MAX_VALUE
        try {
            for (gid in names(c)) synchronized(gate) {
                if (ChatMode.incognito(c)) {
                    val before = mem[gid]; load(c, gid)
                    if (mem[gid] !== before) hit.add("g:$gid")
                } else {
                    val f = file(c, gid); val before = f.lastModified()
                    try { load(c, gid) } catch (e: Exception) { }
                    if (f.exists() && f.lastModified() != before) hit.add("g:$gid")
                }
            }
        } catch (e: Exception) { }
        return hit
    }

    /**
     * Opens a received one-view message ONCE: the text is erased from the stored conversation (and saved that way) BEFORE it is returned. null = it cannot be opened
     * (not a received one-view message, already opened, erased, or nothing could be saved: then nothing is lost).
     */
    fun consume(c: Context, gid: String, from: String, id: String): String? = synchronized(gate) {
        try {
            val list = load(c, gid)
            val i = list.indexOfFirst { it.from == from && it.id == id && !it.mine && it.view == 1 && it.text.isNotEmpty() }
            if (i < 0) return@synchronized null
            val text = list[i].text
            list[i] = list[i].copy(text = "", view = 2)
            expire(list)   // also drops the cipher text when nothing waits for it
            store(c, gid, list)   // throws when it cannot be saved: the message then stays unopened
            text
        } catch (e: Exception) { null }
    }

    private fun load(c: Context, gid: String): MutableList<GMsg> {
        if (ChatMode.incognito(c)) {
            val list = mem[gid]?.toMutableList() ?: mutableListOf()
            if (expire(list)) store(c, gid, list)
            return list
        }
        val f = file(c, gid)
        return try {
            val legacy = BooleanArray(1)
            val json = ChatVault.readText(f, "group", f.name.removeSuffix(".json"), legacy) ?: return mutableListOf()
            val a = JSONArray(json)
            val list = MutableList(a.length()) { i ->
                val o = a.getJSONObject(i)
                GMsg(o.getString("id"), o.getString("from"), o.getBoolean("mine"), o.getLong("ts"), o.getLong("at"), o.getLong("seq"), o.getString("text"), o.getString("sig"),
                    strings(o.getJSONArray("to")), strings(o.getJSONArray("acked")),
                    o.optJSONObject("rcpt")?.let { j -> j.keys().asSequence().associateWith { k -> j.getString(k) } } ?: emptyMap(), o.optJSONArray("fwd")?.let { strings(it) } ?: emptyList(), o.optInt("ep", 0), o.optString("ct", ""), o.optInt("view", 0), o.optLong("ttl", 0L), o.optLong("exp", 0L))
            }
            if (legacy[0] || expire(list)) { try { store(c, gid, list) } catch (x: Exception) { } }   // plain text from an earlier version: saved again, sealed. Due one-view messages are erased
            list
        } catch (e: ChatVaultLockedException) {
            mutableListOf()   // locked: nothing is shown, nothing is written
        } catch (e: Exception) {
            try { f.renameTo(File(f.path + ".bad")) } catch (x: Exception) { }   // an unreadable or changed file is kept, never deleted
            mutableListOf()
        }
    }

    private fun store(c: Context, gid: String, list: List<GMsg>) {
        if (ChatMode.incognito(c)) { mem[gid] = ArrayList(list); return }
        val a = JSONArray()
        for (m in list) a.put(JSONObject().put("id", m.id).put("from", m.from).put("mine", m.mine).put("ts", m.ts).put("at", m.at).put("seq", m.seq).put("text", m.text).put("sig", m.sig)
            .put("to", JSONArray(m.to)).put("acked", JSONArray(m.acked)).put("rcpt", JSONObject(m.rcpt)).put("fwd", JSONArray(m.fwd)).put("ep", m.ep).put("ct", m.ct).put("view", m.view).put("ttl", m.ttl).put("exp", m.exp))
        val f = file(c, gid)
        ChatVault.writeText(f, "group", f.name.removeSuffix(".json"), a.toString())
    }

    // a time in the future cannot pin a message to the end: the order uses the earlier of the sender's time and the time it arrived here
    private fun sorted(l: List<GMsg>) = l.sortedWith(compareBy<GMsg>({ minOf(it.ts, it.at) }, { it.seq }, { it.id }))

    fun history(c: Context, gid: String): List<GMsg> = synchronized(gate) { sorted(load(c, gid)) }
    fun find(c: Context, gid: String, from: String, id: String): GMsg? = synchronized(gate) { load(c, gid).firstOrNull { it.from == from && it.id == id } }
    fun nextSeq(c: Context, gid: String, me: String): Long = synchronized(gate) { (load(c, gid).filter { it.from == me }.maxOfOrNull { it.seq } ?: 0L) + 1 }

    /** false when (from, id) was stored before: a repeat is never shown twice */
    fun add(c: Context, gid: String, m: GMsg): Boolean = synchronized(gate) {
        val cur = load(c, gid)
        if (cur.any { it.from == m.from && it.id == m.id }) return@synchronized false
        var list: List<GMsg> = cur + m
        if (m.exp > 0) nextDue = minOf(nextDue, m.exp)
        if (list.size > MAX) list = sorted(list).takeLast(MAX)
        store(c, gid, list)
        true
    }

    fun ack(c: Context, gid: String, from: String, id: String, peer: String) = synchronized(gate) {
        val list = load(c, gid)
        val i = list.indexOfFirst { it.from == from && it.id == id }
        if (i >= 0 && list[i].to.contains(peer) && !list[i].acked.contains(peer)) {   // only a device that was meant to get it
            list[i] = list[i].copy(acked = list[i].acked + peer)
            val a = list[i]
            if (a.mine && a.view == 0 && a.ttl > 0 && a.exp > 0 && a.to.all { a.acked.contains(it) }) list[i] = a.copy(exp = minOf(a.exp, System.currentTimeMillis() + a.ttl * 1000))   // everybody has it: the timer starts now
            expire(list)   // a one-view message of ours is erased here as soon as everybody it was meant for has it
            store(c, gid, list)
        }
    }

    /** a member's signed receipt (already checked by the caller). false when there was one already. */
    fun addReceipt(c: Context, gid: String, from: String, id: String, by: String, sig: String): Boolean = synchronized(gate) {
        val list = load(c, gid)
        val i = list.indexOfFirst { it.from == from && it.id == id }
        if (i < 0 || list[i].rcpt.containsKey(by)) return@synchronized false
        list[i] = list[i].copy(rcpt = list[i].rcpt + (by to sig))
        store(c, gid, list)
        true
    }

    fun markForwarded(c: Context, gid: String, from: String, id: String, by: String) = synchronized(gate) {
        val list = load(c, gid)
        val i = list.indexOfFirst { it.from == from && it.id == id }
        if (i >= 0 && !list[i].fwd.contains(by)) { list[i] = list[i].copy(fwd = list[i].fwd + by); store(c, gid, list) }
    }

    private fun unforwarded(m: GMsg, now: Long): List<String> = if (!m.mine && now - m.at < 86_400_000) m.rcpt.keys.filter { !m.fwd.contains(it) } else emptyList()

    /** receipts this phone (the owner) still has to pass on to [sender]: group, message, member */
    fun pendingReceipts(c: Context, sender: String): List<Triple<String, GMsg, String>> {
        val now = System.currentTimeMillis()
        val res = ArrayList<Triple<String, GMsg, String>>()
        for (gid in names(c)) {
            synchronized(gate) { for (m in load(c, gid)) if (m.from == sender) for (by in unforwarded(m, now)) res.add(Triple(gid, m, by)) }
        }
        return res
    }

    private fun waiting(m: GMsg, peer: String, now: Long) = m.ep > 0 && m.ct.isNotEmpty() && m.to.contains(peer) && !m.acked.contains(peer) && now - m.at > 10_000 && now - m.at < 86_400_000

    /** messages this phone still has to hand to [peer]: older than 10 seconds and younger than 24 hours */
    fun pending(c: Context, peer: String): List<Pair<String, GMsg>> {
        val now = System.currentTimeMillis()
        val res = ArrayList<Pair<String, GMsg>>()
        for (gid in names(c)) {
            synchronized(gate) { for (m in sorted(load(c, gid))) if (waiting(m, peer, now)) res.add(Pair(gid, m)) }
        }
        return res
    }

    fun pendingPeers(c: Context): Set<String> {
        val now = System.currentTimeMillis()
        val res = HashSet<String>()
        for (gid in names(c))
            synchronized(gate) {
                for (m in load(c, gid)) {
                    for (p in m.to) if (waiting(m, p, now)) res.add(p)
                    if (unforwarded(m, now).isNotEmpty()) res.add(m.from)   // the sender still waits for receipts
                }
            }
        return res
    }
}
