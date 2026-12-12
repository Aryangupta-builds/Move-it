package com.moveit.companion

import android.content.Context
import org.json.JSONObject

/*
 * Local Chat groups: a changed member list travels by itself over the encrypted sessions ("gstate"), so nobody has to scan a QR again.
 * The state is signed by the owner; ChatGroups.apply checks that, so it does not matter which member passes it on.
 * It only UPDATES a group this phone already has: joining still needs the invitation or the server code.
 */
object ChatGroupPush {
    private val sent = HashMap<String, Long>()     // "group|device" -> version already sent
    private val dialed = HashMap<String, Long>()   // device -> last time the owner tried to connect for this

    private fun targets(g: ChatGroup, me: String): List<String> {
        val ids = g.members.filter { it.id != me }.map { it.id }
        return if (g.ownerId == me) ids + g.revoked else ids   // only the owner tells a removed device
    }

    private fun mine(c: Context, me: String) = ChatGroups.all(c).filter { g -> g.ownerId == me || g.members.any { it.id == me } }.filter { ChatGroups.intact(c, it) }

    private fun frame(g: ChatGroup) = JSONObject().put("t", "gstate").put("group", ChatGroups.toJson(g))

    /** a session with [peer] started: send again what it may have missed */
    fun onSession(c: Context, peer: String) {
        synchronized(sent) { sent.keys.removeAll { it.endsWith("|$peer") } }
        tick(c)
    }

    fun tick(c: Context) {
        try {
            val me = ChatIdentity.deviceId()
            val open = ChatEngine.connectedPeers().toHashSet()
            var frames = 0; var dials = 0
            for (g in mine(c, me)) for (p in targets(g, me)) {
                val k = g.id + "|" + p
                if (synchronized(sent) { sent[k] } == g.version) continue
                if (p in open) {
                    if (frames < 8 && ChatEngine.sendFileFrame(p, frame(g))) { frames++; synchronized(sent) { sent[k] = g.version } }
                } else if (g.ownerId == me && dials < 4) {
                    val t = android.os.SystemClock.elapsedRealtime()
                    val due = synchronized(sent) { val last = dialed[p]; if (last != null && t - last < 60_000L) false else { dialed[p] = t; true } }
                    if (!due) continue
                    dials++
                    // connecting calls onSession for this device, which sends the state
                    Thread({ ChatEngine.sendFrameTo(c, p, frame(g)) }, "moveit-chat-gstate").start()
                }
            }
        } catch (e: Exception) { }
    }

    /** a "gstate" frame from an authenticated session */
    fun receive(c: Context, r: JSONObject) {
        try {
            val g = ChatGroups.fromJson(r.optJSONObject("group") ?: return) ?: return
            if (g.ownerId == ChatIdentity.deviceId() || ChatGroups.get(c, g.id) == null) return
            val res = ChatGroups.apply(c, g).first
            if (res == GroupUpdate.CURRENT) return
            ChatEngine.onChange?.invoke("g:" + g.id)
            ChatEngine.serverLinksChanged()
        } catch (e: Exception) { }
    }
}
