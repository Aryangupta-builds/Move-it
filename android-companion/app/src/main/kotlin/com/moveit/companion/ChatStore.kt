package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Local Chat, messages kept on this phone (Phase 3): app-private files chat_history/<device id>.json, one per conversation.
 * Saved sealed (ChatVault.kt: AES-256-GCM, key in the Android Keystore). Files from earlier versions are plain text until they are read once, then they are saved sealed.
 * Status of a message this phone sent: sending, sent (written to the connection), delivered (the other device confirmed it), failed. Received: "received".
 */
data class ChatMsg(val id: String, val mine: Boolean, val ts: Long, val seq: Long, val text: String, val status: String, val ttl: Long = 0, val expires: Long = 0, val view: Int = 0)   // ttl: seconds after delivery. Expired: text is emptied, the id stays
// view (Phase 8B, one-view message): 0 = a normal message, 1 = one-view and not opened yet (the text is still stored), 2 = opened (the text is erased on both devices, only a note stays),
// 3 = expired before it was opened (the text is erased). An unopened one-view message lives at most ONE_VIEW_SECONDS on each device (ttl/expires, the same erasing as disappearing messages).
// status "viewed" (received side): opened here, the sender was not told yet. It is told again whenever the device connects, until it confirms.

object ChatStore {
    private const val MAX_PER_CHAT = 2000   // the oldest messages are dropped after that (resource limit)
    private val gate = Any()
    private val mem = HashMap<String, List<ChatMsg>>()   // Incognito: the only copy

    fun forgetMemory() = synchronized(gate) { mem.clear(); nextDue = 0 }

    /** the conversations that exist in the current mode */
    private fun names(c: Context): List<String> = synchronized(gate) {
        if (ChatMode.incognito(c)) mem.keys.toList()
        else File(c.filesDir, "chat_history").listFiles { f -> f.name.endsWith(".json") }?.map { it.name.removeSuffix(".json") } ?: emptyList()
    }

    /** the device is removed: its chat goes in BOTH modes */
    fun removeAll(c: Context, peer: String) { synchronized(gate) { mem.remove(peer); try { file(c, peer).delete() } catch (e: Exception) { } } }

    private fun file(c: Context, peer: String): File {
        val safe = peer.filter { (it in 'a'..'z') || (it in 'A'..'Z') || (it in '0'..'9') || it == '-' || it == '_' }   // an ID can never point outside the folder
        require(safe.isNotEmpty() && safe.length <= 64) { "Not a valid device ID." }
        val d = File(c.filesDir, "chat_history"); d.mkdirs()
        return File(d, "$safe.json")
    }

    const val ONE_VIEW_SECONDS = 7 * 86_400L   // an unopened one-view message is erased after 7 days (counted from delivery / arrival)
    @Volatile private var nextDue = 0L   // 0 = not checked since the start
    private var lastSweep = 0L
    fun timer(c: Context, peer: String) = c.getSharedPreferences("moveit_chat_timer", Context.MODE_PRIVATE).getLong(peer, 0).let { if (it <= 0) 300L else it }
    fun setTimer(c: Context, peer: String, s: Long) = c.getSharedPreferences("moveit_chat_timer", Context.MODE_PRIVATE).edit().putLong(peer, s).apply()

    /** Mute (Phase 5): no notification for new messages of this device. Messages are still received and kept. */
    fun muted(c: Context, peer: String) = c.getSharedPreferences("moveit_chat_mute", Context.MODE_PRIVATE).getBoolean(peer, false)
    fun setMuted(c: Context, peer: String, on: Boolean) = c.getSharedPreferences("moveit_chat_mute", Context.MODE_PRIVATE).edit().apply { if (on) putBoolean(peer, true) else remove(peer) }.apply()

    /** Clear chat (Phase 5): every message of this conversation is erased from THIS phone (the other device keeps its own copy). Messages that were not sent yet are erased too. */
    fun clear(c: Context, peer: String) { synchronized(gate) { if (ChatMode.incognito(c)) mem.remove(peer) else try { file(c, peer).delete() } catch (e: Exception) { } } }

    private fun expire(c: Context, peer: String, list: MutableList<ChatMsg>) {
        val now = System.currentTimeMillis(); var changed = false
        for (i in list.indices) {
            val m = list[i]
            if (m.ttl <= 0 || m.text.isEmpty()) continue
            // never delivered: erased after the 24 hour retry window plus its own time
            val due = if (m.expires > 0) m.expires else if (m.mine) m.ts + 86_400_000 + m.ttl * 1000 else 0L
            if (due == 0L) continue
            val clockSetBack = m.expires > 0 && m.expires - now > m.ttl * 1000 + 60_000   // more time left than it ever had
            if (due <= now || clockSetBack) { list[i] = m.copy(text = "", view = if (m.view == 1) 3 else m.view); changed = true } else nextDue = minOf(nextDue, due)
        }
        if (changed) try { store(c, peer, list) } catch (e: Exception) { nextDue = 0 }
    }

    /** erases what is due; returns the devices whose messages changed */
    fun sweep(c: Context): List<String> = synchronized(gate) {
        val now = System.currentTimeMillis()
        if (now < lastSweep - 60_000) nextDue = 0   // the clock was set back: check again
        lastSweep = now
        if (now < nextDue) return@synchronized emptyList<String>()
        nextDue = Long.MAX_VALUE
        names(c).filter { n ->
            if (ChatMode.incognito(c)) { val before = mem[n]; load(c, n); mem[n] !== before }
            else { val f = file(c, n); val before = f.lastModified(); load(c, n); f.lastModified() != before }
        }
    }

    private fun load(c: Context, peer: String): MutableList<ChatMsg> {
        if (ChatMode.incognito(c)) return (mem[peer]?.toMutableList() ?: mutableListOf()).also { expire(c, peer, it) }
        val f = file(c, peer)
        return try {
            val legacy = BooleanArray(1)
            val json = ChatVault.readText(f, "dm", f.name.removeSuffix(".json"), legacy) ?: return mutableListOf()
            val a = JSONArray(json)
            val list = MutableList(a.length()) { i ->
                val o = a.getJSONObject(i)
                ChatMsg(o.getString("id"), o.getBoolean("mine"), o.getLong("ts"), o.getLong("seq"), o.getString("text"), o.getString("status"), o.optLong("ttl"), o.optLong("exp"), o.optInt("view"))
            }
            if (legacy[0]) { try { store(c, peer, list) } catch (x: Exception) { } }   // a plain-text file from an earlier version is saved again, sealed (same messages, nothing dropped)
            expire(c, peer, list)
            list
        } catch (e: ChatVaultLockedException) {
            mutableListOf()   // locked: nothing is shown and nothing is written (store throws), the file stays as it is
        } catch (e: Exception) {
            try { f.renameTo(File(f.path + ".bad")) } catch (x: Exception) { }   // keep an unreadable or changed file, never delete it
            mutableListOf()
        }
    }

    private fun store(c: Context, peer: String, list: List<ChatMsg>) {
        if (ChatMode.incognito(c)) { mem[peer] = ArrayList(list); return }
        val a = JSONArray()
        for (m in list) a.put(JSONObject().put("id", m.id).put("mine", m.mine).put("ts", m.ts).put("seq", m.seq).put("text", m.text).put("status", m.status).put("ttl", m.ttl).put("exp", m.expires).put("view", m.view))
        val f = file(c, peer)
        ChatVault.writeText(f, "dm", f.name.removeSuffix(".json"), a.toString())   // sealed, written through a temporary file
    }

    private fun sorted(l: List<ChatMsg>) = l.sortedWith(compareBy<ChatMsg>({ it.ts }, { it.seq }, { it.id }))

    // a one-view note (opened or expired) has no text but stays in the list, so the conversation does not show a hole
    fun history(c: Context, peer: String): List<ChatMsg> = synchronized(gate) { sorted(load(c, peer)).filter { it.text.isNotEmpty() || it.view >= 2 } }
    fun find(c: Context, peer: String, id: String): ChatMsg? = synchronized(gate) { load(c, peer).firstOrNull { it.id == id } }

    /** messages this phone sent that were never confirmed: older than 10 seconds (a normal confirmation takes milliseconds) and younger than 24 hours */
    fun pending(c: Context, peer: String): List<ChatMsg> = synchronized(gate) {
        val now = System.currentTimeMillis()
        sorted(load(c, peer)).filter { it.mine && it.text.isNotEmpty() && it.status != "delivered" && now - it.ts > 10_000 && now - it.ts < 86_400_000 }
    }

    /** Phase 11: what goes out the moment a session is ready. Messages that failed to send (any age under 24 hours) and the IDs in [also] (written to a connection that has since closed and never confirmed) do not wait
     *  until they are 10 seconds old. A message being sent right now ("sending") is not in it, so this path never sends one twice. Oldest first. The same ID makes a repeat harmless. */
    fun pendingNow(c: Context, peer: String, also: Set<String> = emptySet()): List<ChatMsg> = synchronized(gate) {
        val now = System.currentTimeMillis()
        sorted(load(c, peer)).filter { it.mine && it.text.isNotEmpty() && it.status != "delivered" && now - it.ts < 86_400_000 && (now - it.ts > 10_000 || it.status == "failed" || it.id in also) }
    }

    /** one-view messages opened on this phone whose sender was not told yet */
    fun pendingSeen(c: Context, peer: String): List<String> = synchronized(gate) { load(c, peer).filter { !it.mine && it.view == 2 && it.status == "viewed" }.map { it.id } }

    fun peersWithPending(c: Context): List<String> = names(c).filter { pending(c, it).isNotEmpty() || pendingSeen(c, it).isNotEmpty() }

    fun addMine(c: Context, peer: String, text: String): ChatMsg = synchronized(gate) {
        var list: List<ChatMsg> = load(c, peer)
        val idBytes = ByteArray(12).also { java.security.SecureRandom().nextBytes(it) }
        val m = ChatMsg(ChatIdentity.b64(idBytes), true, System.currentTimeMillis(), (list.filter { it.mine }.maxOfOrNull { it.seq } ?: 0L) + 1, text, "sending", timer(c, peer))
        list = list + m
        if (list.size > MAX_PER_CHAT) list = sorted(list).takeLast(MAX_PER_CHAT)
        store(c, peer, list)
        if (m.ttl > 0) nextDue = 0
        m
    }

    /** a one-view message to send: it never uses the disappearing timer, it has its own rule (see ChatMsg) */
    fun addMineOneView(c: Context, peer: String, text: String): ChatMsg = synchronized(gate) {
        var list: List<ChatMsg> = load(c, peer)
        val idBytes = ByteArray(12).also { java.security.SecureRandom().nextBytes(it) }
        val m = ChatMsg(ChatIdentity.b64(idBytes), true, System.currentTimeMillis(), (list.filter { it.mine }.maxOfOrNull { it.seq } ?: 0L) + 1, text, "sending", ONE_VIEW_SECONDS, 0, 1)
        list = list + m
        if (list.size > MAX_PER_CHAT) list = sorted(list).takeLast(MAX_PER_CHAT)
        store(c, peer, list)
        nextDue = 0
        m
    }

    /** false when this message ID was stored before (a repeat is never shown twice, and a message that was opened or erased never comes back) */
    fun addIncoming(c: Context, peer: String, m0: ChatMsg): Boolean = synchronized(gate) {
        val cur = load(c, peer)
        if (cur.any { it.id == m0.id }) return@synchronized false
        val m = if (m0.view != 0) m0.copy(view = 1, ttl = ONE_VIEW_SECONDS) else if (m0.ttl <= 0) m0.copy(ttl = 300) else m0   // the lifetime of an unopened one-view message is decided HERE, never by the sender
        var list: List<ChatMsg> = cur + m.copy(mine = false, ts = minOf(m.ts, System.currentTimeMillis() + 300_000), status = "received", expires = if (m.ttl > 0) System.currentTimeMillis() + m.ttl * 1000 else 0)   // a time far in the future cannot pin a message to the end
        if (list.size > MAX_PER_CHAT) list = sorted(list).takeLast(MAX_PER_CHAT)
        store(c, peer, list)
        if (m.ttl > 0) nextDue = 0
        true
    }

    /**
     * Opens a one-view message ONCE: the text is erased from the stored conversation (and saved that way) BEFORE it is returned. null = it cannot be opened
     * (not a received one-view message, already opened, expired, or the history is locked and nothing could be saved: then nothing is lost).
     */
    fun consume(c: Context, peer: String, id: String): String? = synchronized(gate) {
        try {
            val list = load(c, peer)
            val i = list.indexOfFirst { it.id == id && !it.mine && it.view == 1 && it.text.isNotEmpty() }
            if (i < 0) return@synchronized null
            val text = list[i].text
            list[i] = list[i].copy(text = "", view = 2, status = "viewed", ttl = 0, expires = 0)
            store(c, peer, list)   // throws when it cannot be saved: the message then stays unopened
            text
        } catch (e: Exception) { null }
    }

    /** the other device opened a one-view message that this phone sent: the stored copy is erased here too */
    fun openedBySender(c: Context, peer: String, id: String): Boolean = synchronized(gate) {
        val list = load(c, peer)
        val i = list.indexOfFirst { it.id == id && it.mine && it.view == 1 }
        if (i < 0) return@synchronized false
        list[i] = list[i].copy(text = "", view = 2, ttl = 0, expires = 0, status = "delivered")
        store(c, peer, list)
        true
    }

    /** the sender confirmed that it knows the message was opened */
    fun seenConfirmed(c: Context, peer: String, id: String) = synchronized(gate) {
        val list = load(c, peer)
        val i = list.indexOfFirst { it.id == id && !it.mine && it.view == 2 && it.status == "viewed" }
        if (i >= 0) { list[i] = list[i].copy(status = "received"); store(c, peer, list) }
    }

    /** only messages that this phone sent; "delivered" is never taken back */
    fun setStatus(c: Context, peer: String, id: String, status: String) = synchronized(gate) {
        val list = load(c, peer)
        val i = list.indexOfFirst { it.id == id && it.mine }
        if (i >= 0 && list[i].status != "delivered" && list[i].status != status) {
            val m = list[i]
            val exp = if (status == "delivered" && m.ttl > 0) System.currentTimeMillis() + m.ttl * 1000 else m.expires
            list[i] = m.copy(status = status, expires = exp); store(c, peer, list)
            if (exp > 0) nextDue = 0
        }
    }
}

/** Where a paired device was last reached (private addresses only), newest first, at most 3. Learned when pairing finishes and when the device connects. */
object ChatPeers {
    private const val FILE = "moveit_chat_peers"

    fun ips(c: Context, id: String): List<String> =
        (c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(id, "") ?: "").split(",").filter { it.isNotEmpty() }

    fun note(c: Context, id: String, ip: String) {
        if (!ChatPairNet.isPrivateIp(ip)) return
        val l = (listOf(ip) + ips(c, id).filter { it != ip }).take(3)
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(id, l.joinToString(",")).apply()
    }

    /** typed by the person (when the device was never reached yet or its address changed) */
    fun set(c: Context, id: String, text: String) {
        require(ChatPairNet.isPrivateIp(text.trim())) { "Enter a private address, for example 192.168.1.20." }
        note(c, id, text.trim())
    }
}
