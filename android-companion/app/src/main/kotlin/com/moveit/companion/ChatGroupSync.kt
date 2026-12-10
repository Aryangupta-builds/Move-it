package com.moveit.companion

import android.content.Context
import org.json.JSONObject
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom

/**
 * Local Chat, group update (Phase 2). Same protocol as the Windows app (ChatGroupSync.cs).
 * The owner of a group signs a new state every time something changes (a device is removed, a permission changes, the key version goes up).
 * A group update carries that signed state to another device of the group, without a permanent connection (that comes with the chat engine):
 *   owner: "Send the group update" shows a QR / code. It works for 5 minutes and for any number of devices of that group.
 *   other device: scans or pastes it. It proves who it is (signs a fresh challenge) and gets the CURRENT signed state, only if the group knows it:
 *   as a member, or as a device that was removed (so it learns about the removal and drops its copy).
 * Nobody has to trust the connection: the state is checked with the owner's signature (ChatGroups.apply) and an older state changes nothing.
 */
object ChatGroupSync {
    private var server: ServerSocket? = null

    private fun reqBytes(ownerId: String, challenge: String, groupId: String, nonce: String) =
        "moveit-sync-req-v1\n$ownerId\n$challenge\n$groupId\n$nonce".toByteArray(Charsets.UTF_8)

    /**
     * Returns the code for the QR (null: no usable network). Throws when this phone does not own an intact group with that ID.
     * [served] gets the ID of every device that received the state, [ended] runs when the code is over (called from a background thread).
     */
    @Synchronized fun host(c: Context, groupId: String, served: (String) -> Unit = {}, ended: () -> Unit = {}): String? {
        stop()
        check(ChatGroups.ownsIntact(c, groupId)) { "Only the owner of an intact group can send its update." }
        val ips = P2p.localIps()
        if (ips.isEmpty()) return null
        val ss = ServerSocket(0)
        server = ss
        val challenge = ChatIdentity.b64(ByteArray(24).also { SecureRandom().nextBytes(it) })
        val link = "moveit://sync#1." + ChatIdentity.deviceId() + "." + challenge + "." + groupId + "|" + ips.joinToString(",") + "|" + ss.localPort
        Thread({
            var bad = 0; var total = 0
            val nonces = HashSet<String>()
            val end = System.currentTimeMillis() + 5 * 60_000L   // a fixed end: many connections can never keep it open longer
            while (!ss.isClosed && bad < 10 && total < 100) {   // ten bad tries or 100 connections close it (abuse protection)
                val left = end - System.currentTimeMillis()
                if (left <= 0) break
                try { ss.soTimeout = left.toInt() } catch (e: Exception) { break }
                val s = try { ss.accept() } catch (e: Exception) { break }
                total++
                try {
                    if (!s.inetAddress.isSiteLocalAddress && !s.inetAddress.isLinkLocalAddress) { bad++; continue }
                    s.soTimeout = 10_000
                    val who = handle(c, s, groupId, challenge, nonces)
                    if (who == null) bad++ else try { served(who) } catch (e: Exception) { }
                } catch (e: Exception) { bad++
                } finally { try { s.close() } catch (e: Exception) { } }
            }
            try { ss.close() } catch (e: Exception) { }
            try { ended() } catch (e: Exception) { }
        }, "moveit-chat-sync").start()
        return link
    }

    @Synchronized fun stop() { try { server?.close() } catch (e: Exception) { }; server = null }

    // the ID of the device that got the state, or null
    private fun handle(c: Context, s: Socket, groupId: String, challenge: String, nonces: MutableSet<String>): String? {
        val j = JSONObject(ChatPairNet.line(s.getInputStream()))
        val keyText = j.getString("key"); val nonce = j.getString("nonce"); val sig = j.getString("sig")
        if (nonce.isEmpty() || nonce.length > 64 || !nonces.add(nonce)) return null   // a repeated nonce is a replay
        val key = ChatIdentity.unb64(keyText)
        val me = ChatIdentity.deviceId()
        if (!ChatIdentity.verify(key, reqBytes(me, challenge, groupId, nonce), ChatIdentity.unb64(sig))) return null
        val id = ChatIdentity.idOf(key)
        val g = ChatGroups.get(c, groupId)   // read fresh: the owner may have changed the group while the code was open
        if (g == null || g.ownerId != me || !ChatGroups.intact(c, g) || !(g.members.any { it.id == id } || g.revoked.contains(id))) {
            ChatPairNet.send(s, JSONObject().put("group", JSONObject.NULL))   // strangers learn nothing about the group
            return null
        }
        ChatPairNet.send(s, JSONObject().put("group", ChatGroups.toJson(g)))
        return id
    }

    /** other device: [link] is the owner's code. Call from a background thread. Returns what happened and the group's name. Throws with a readable message. */
    fun fetch(c: Context, link: String): Pair<GroupUpdate, String> {
        val parts = link.trim().split("|")
        val head = if (parts.size == 3 && parts[0].startsWith("moveit://sync#")) parts[0].removePrefix("moveit://sync#").split(".") else emptyList()
        val port = parts.getOrNull(2)?.toIntOrNull()
        require(head.size == 4 && head[0] == "1" && port != null && port in 1..65535 && head[3].length in 1..64) { "This is not a Move It group update code." }
        val ownerId = head[1]; val challenge = head[2]; val gid = head[3]
        val owner = ChatDevices.get(c, ownerId)
        check(owner != null && owner.approved) { "The device that made this code is not paired with this phone." }
        val before = ChatGroups.get(c, gid)
        check(before == null || before.ownerId == ownerId) { "This code is not from the owner of that group." }

        var found: Socket? = null
        for (ip in parts[1].split(",").take(4)) {
            if (!ChatPairNet.isPrivateIp(ip)) continue   // a code can never point this phone at the internet
            val s = Socket()
            try { s.connect(InetSocketAddress(ip, port!!), 3000); found = s; break } catch (e: Exception) { s.close() }
        }
        val sock = found ?: throw IllegalStateException("Could not reach the other device. Use the same Wi-Fi, a cable or USB tethering.")
        return sock.use {
            it.soTimeout = 15_000
            try {
                val nonce = ChatIdentity.b64(ByteArray(16).also { b -> SecureRandom().nextBytes(b) })
                ChatPairNet.send(it, JSONObject().put("key", ChatIdentity.b64(ChatIdentity.publicKey())).put("nonce", nonce)
                    .put("sig", ChatIdentity.b64(ChatIdentity.sign(reqBytes(ownerId, challenge, gid, nonce)))))
                val go = JSONObject(ChatPairNet.line(it.getInputStream(), 32768)).optJSONObject("group")
                    ?: throw IllegalStateException("The owner has no update for this phone in that group.")
                val parsed = ChatGroups.fromJson(go)
                if (parsed == null || parsed.id != gid || parsed.ownerId != ownerId) throw IllegalStateException("The other device sent a different group.")
                val (r, stored) = ChatGroups.apply(c, parsed)
                Pair(r, stored?.name ?: before?.name ?: parsed.name)
            } catch (e: org.json.JSONException) { throw IllegalStateException("The other device sent an unexpected answer.") }
            catch (e: java.net.SocketTimeoutException) { throw IllegalStateException("The other device did not answer in time.") }
        }
    }
}
