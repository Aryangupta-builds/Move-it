package com.moveit.companion

import java.security.MessageDigest
import java.security.SecureRandom

/**
 * Local Chat, pairing rules, independent of the network (same rules and byte formats as the Windows app).
 * The invitation (QR or link) holds the host ID and a one-time challenge: no key, no secret. It lives in memory only and lasts 5 minutes.
 * A valid request only becomes PENDING: nothing is authorised until the owner approves it.
 * Phase 2: a version 2 invitation also names ONE group of the host (moveit://pair#2.<host>.<challenge>.<group>). The joiner signs the group too, and the
 * host signs it back, so nobody can add or remove a group on the way (no downgrade to version 1, no swapping the group).
 */
object ChatPairing {
    private const val LIFE_MS = 5 * 60_000L
    private val open = HashMap<String, Long>()   // challenge -> expiry on the monotonic clock (changing the phone clock does not extend it)
    private val groupOf = HashMap<String, String>()   // challenge -> group it was made for (version 2 only)

    class Request(val publicKey: String, val name: String, val platform: String, val challenge: String, val signature: String, val groupId: String = "")
    class Pending(val request: Request, val deviceId: String, val checkCode: String)

    private fun now() = android.os.SystemClock.elapsedRealtime()

    @Synchronized fun invite(groupId: String? = null): String {
        val t = now()
        val dead = open.entries.filter { it.value <= t }.map { it.key }
        for (k in dead) { open.remove(k); groupOf.remove(k) }
        val challenge = ChatIdentity.b64(ByteArray(24).also { SecureRandom().nextBytes(it) })
        open[challenge] = t + LIFE_MS
        if (groupId.isNullOrEmpty()) return "moveit://pair#1." + ChatIdentity.deviceId() + "." + challenge
        groupOf[challenge] = groupId
        return "moveit://pair#2." + ChatIdentity.deviceId() + "." + challenge + "." + groupId
    }

    @Synchronized fun revokeInvites() { open.clear(); groupOf.clear() }

    private fun signedV2(hostId: String, challenge: String, publicKey: String, name: String, platform: String, groupId: String) =
        listOf("moveit-pair-v2", hostId, challenge, publicKey, platform, name, groupId).joinToString("\n").toByteArray(Charsets.UTF_8)

    /** bytes the host signs in its answer when the invitation named a group (includes the group) */
    fun replyV3(joinerId: String, challenge: String, name: String, platform: String, groupId: String) =
        listOf("moveit-pair-reply-v3", joinerId, challenge, name, platform, groupId).joinToString("\n").toByteArray(Charsets.UTF_8)

    private fun signed(hostId: String, challenge: String, publicKey: String, name: String, platform: String) =
        listOf("moveit-pair-v1", hostId, challenge, publicKey, platform, name).joinToString("\n").toByteArray(Charsets.UTF_8)

    /** joining side: (host ID, request), or null when the text is not a version 1 invitation */
    fun join(link: String, name: String): Pair<String, Request>? {
        var raw = link.trim()
        val prefix = "moveit://pair#"
        if (raw.startsWith(prefix)) raw = raw.substring(prefix.length)
        val p = raw.split(".")
        val key = ChatIdentity.b64(ChatIdentity.publicKey())
        val n = clean(name)
        if (p.size == 3 && p[0] == "1") return Pair(p[1], Request(key, n, "android", p[2], ChatIdentity.b64(ChatIdentity.sign(signed(p[1], p[2], key, n, "android")))))
        if (p.size == 4 && p[0] == "2" && p[3].length in 1..64) return Pair(p[1], Request(key, n, "android", p[2], ChatIdentity.b64(ChatIdentity.sign(signedV2(p[1], p[2], key, n, "android", p[3]))), p[3]))
        return null
    }

    /** host side: a good request uses up the challenge (a replay is refused) and waits for the owner's decision */
    @Synchronized fun receive(r: Request): Pending? {
        val until = open[r.challenge] ?: return null
        if (until <= now()) { open.remove(r.challenge); groupOf.remove(r.challenge); return null }
        if (r.name != clean(r.name) || (r.platform != "android" && r.platform != "windows")) return null
        // the group of the request must be exactly the group this invitation was made for (none for a version 1 invitation)
        if ((groupOf[r.challenge] ?: "") != r.groupId) return null
        return try {
            val key = ChatIdentity.unb64(r.publicKey)
            val hostId = ChatIdentity.deviceId()
            val bytes = if (r.groupId.isEmpty()) signed(hostId, r.challenge, r.publicKey, r.name, r.platform) else signedV2(hostId, r.challenge, r.publicKey, r.name, r.platform, r.groupId)
            if (!ChatIdentity.verify(key, bytes, ChatIdentity.unb64(r.signature))) return null
            open.remove(r.challenge); groupOf.remove(r.challenge)
            val id = ChatIdentity.idOf(key)
            Pending(r, id, checkCode(hostId, id, r.challenge))
        } catch (e: Exception) { null }
    }

    /** the same 6 digits on both screens; the owner compares them before approving */
    fun checkCode(hostId: String, joinerId: String, challenge: String): String {
        val h = MessageDigest.getInstance("SHA-256").digest("$hostId\n$joinerId\n$challenge".toByteArray(Charsets.UTF_8))
        val n = ((h[0].toInt() and 0x7F) shl 24) or ((h[1].toInt() and 0xFF) shl 16) or ((h[2].toInt() and 0xFF) shl 8) or (h[3].toInt() and 0xFF)
        return (n % 1_000_000).toString().padStart(6, '0')
    }

    fun clean(name: String): String = name.filter { !it.isISOControl() }.trim().take(40)
}
