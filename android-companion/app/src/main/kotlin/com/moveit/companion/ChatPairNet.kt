package com.moveit.companion

import org.json.JSONObject
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/**
 * Pairing over the local network: one JSON line each way. It carries public keys, names and signatures only.
 * Three lines in the normal direction: request (joiner), answer (owner, signed), ack (joiner). The owner trusts the joiner only after the ack,
 * and the joiner sends the ack only after it has checked the answer and stored the owner. So a pairing that breaks half way never leaves
 * one side trusting a device that did not finish.
 */
object ChatPairNet {
    private var server: ServerSocket? = null

    internal fun line(i: InputStream, max: Int = 4096): String {
        val out = java.io.ByteArrayOutputStream()
        while (out.size() < max) { val b = i.read(); if (b < 0 || b == '\n'.code) break; out.write(b) }
        return out.toString("UTF-8")
    }

    internal fun send(s: Socket, o: JSONObject) {
        s.getOutputStream().write((o.toString() + "\n").toByteArray(Charsets.UTF_8))
        s.getOutputStream().flush()
    }

    /** v2 also signs the host's platform, so Windows and Android hosts can tell the joiner what they are */
    private fun reply(joinerId: String, challenge: String, name: String, platform: String) =
        "moveit-pair-reply-v2\n$joinerId\n$challenge\n$name\n$platform".toByteArray(Charsets.UTF_8)

    internal fun isPrivateIp(ip: String): Boolean = try {
        Regex("""\d{1,3}(\.\d{1,3}){3}""").matches(ip) && java.net.InetAddress.getByName(ip).let { it.isSiteLocalAddress || it.isLinkLocalAddress }   // a literal address: no DNS lookup
    } catch (e: Exception) { false }

    /**
     * Returns the link for the QR (null: no usable network). [ask] gets the request and must call the answer once.
     * [approved] runs only after the joiner confirmed. [incomplete] runs when the owner approved but the joiner never confirmed.
     * [ended] runs when the invitation is over (used, refused, expired or stopped).
     */
    @Synchronized fun host(
        myName: String, ask: (ChatPairing.Pending, (Boolean) -> Unit) -> Unit, approved: (ChatDevice) -> Unit,
        ended: () -> Unit = {}, incomplete: () -> Unit = {}, groupId: String? = null, ctx: android.content.Context? = null
    ): String? {
        stop()
        val ips = P2p.localIps()
        if (ips.isEmpty()) return null
        val ss = ServerSocket(0).apply { soTimeout = 5 * 60_000 }
        server = ss
        val link = ChatPairing.invite(groupId) + "|" + ips.joinToString(",") + "|" + ss.localPort
        Thread({
            var bad = 0
            while (!ss.isClosed && bad < 10) {   // ten bad tries close the invitation
                val s = try { ss.accept() } catch (e: Exception) { break }
                try {
                    if (!s.inetAddress.isSiteLocalAddress && !s.inetAddress.isLinkLocalAddress) { bad++; continue }
                    s.soTimeout = 10_000
                    val j = JSONObject(line(s.getInputStream()))
                    val p = ChatPairing.receive(ChatPairing.Request(j.getString("key"), j.getString("name"), j.getString("platform"),
                        j.getString("challenge"), j.getString("sig"), j.optString("group", "")))
                    if (p == null) { bad++; continue }
                    val gid = p.request.groupId
                    val wait = CountDownLatch(1); var ok = false
                    // a group invitation is only answered while this phone still owns an intact group that may take one more device
                    if (gid.isNotEmpty() && (ctx == null || !ChatGroups.canInviteTo(ctx, gid))) wait.countDown() else ask(p) { yes -> ok = yes; wait.countDown() }
                    wait.await(60, TimeUnit.SECONDS)
                    val out = JSONObject().put("ok", ok)
                    if (ok && !ss.isClosed) {
                        out.put("key", ChatIdentity.b64(ChatIdentity.publicKey())).put("name", myName)
                            .put("platform", "android").put("sig", ChatIdentity.b64(ChatIdentity.sign(if (gid.isEmpty()) reply(p.deviceId, p.request.challenge, myName, "android") else ChatPairing.replyV3(p.deviceId, p.request.challenge, myName, "android", gid))))
                    }
                    send(s, out)
                    if (out.has("key")) {
                        s.soTimeout = 10_000
                        val confirmed = try { JSONObject(line(s.getInputStream())).optBoolean("ack") } catch (e: Exception) { false }
                        if (confirmed) {
                            val dev = ChatDevice(p.deviceId, p.request.name, "device", p.request.platform, p.request.publicKey, true, System.currentTimeMillis())
                            // the device joins the group HERE, before the screen is told, so the screen always shows the finished state
                            val payload = if (gid.isNotEmpty() && ctx != null) groupPayload(ctx, gid, dev) else null
                            if (ctx != null) ChatPeers.note(ctx, p.deviceId, s.inetAddress.hostAddress ?: "")   // where to reach it for chat
                            approved(dev)
                            if (payload != null) try { send(s, payload) } catch (e: Exception) { }
                        } else try { incomplete() } catch (e: Exception) { }
                    }
                    break   // the invitation is used up
                } catch (e: Exception) { bad++
                } finally { try { s.close() } catch (e: Exception) { } }
            }
            try { ss.close() } catch (e: Exception) { }
            try { ended() } catch (e: Exception) { }
        }, "moveit-chat-pair").start()
        return link
    }

    // the owner adds the new device to the group (a device that is already a member just gets the current state) and returns the signed state
    private fun groupPayload(c: android.content.Context, gid: String, dev: ChatDevice): JSONObject = try {
        var g = ChatGroups.get(c, gid)
        if (g != null && g.members.none { it.id == dev.id }) g = ChatGroups.addMember(c, gid, dev)
        JSONObject().put("group", if (g == null) JSONObject.NULL else ChatGroups.toJson(g))
    } catch (e: Exception) { JSONObject().put("group", JSONObject.NULL) }

    /**
     * Windows cannot scan a QR, so it SHOWS one (moveit://join#1.<id>.<token>|ips|port) and this phone scans it. This phone is then the owner:
     * it checks that the answer really comes from the device named in the code, then hands over its own one-time invitation [invite]
     * (made with [host]). The normal pairing follows: the owner approves and both screens show the same 6 digits. Call from a background thread.
     */
    /** HMAC-SHA256 with the QR's token as key over the fresh nonce and the invitation: only the device that scanned the QR can make it (same as ChatOffer.cs) */
    private fun offerMac(token: String, nonce: String, invite: String): String {
        val m = javax.crypto.Mac.getInstance("HmacSHA256"); m.init(javax.crypto.spec.SecretKeySpec(token.toByteArray(Charsets.UTF_8), "HmacSHA256"))
        return ChatIdentity.b64(m.doFinal("moveit-offer-invite-v1\n$nonce\n$invite".toByteArray(Charsets.UTF_8)))
    }

    fun pushInvite(offer: String, invite: String) {
        val parts = offer.trim().split("|")
        val head = parts[0].removePrefix("moveit://join#").split(".")
        val port = parts.getOrNull(2)?.toIntOrNull()
        require(parts.size == 3 && parts[0].startsWith("moveit://join#") && head.size == 3 && head[0] == "1" && port != null && port in 1..65535) { "This is not a Move It chat code." }
        var found: Socket? = null
        for (ip in parts[1].split(",").take(4)) {
            if (!isPrivateIp(ip)) continue
            val s = Socket()
            try { s.connect(InetSocketAddress(ip, port!!), 3000); found = s; break } catch (e: Exception) { s.close() }
        }
        val s = found ?: throw IllegalStateException("Could not reach the other device. Use the same Wi-Fi, a cable or USB tethering.")
        s.use {
            it.soTimeout = 10_000
            try {
                val nonce = ChatIdentity.b64(ByteArray(16).also { b -> java.security.SecureRandom().nextBytes(b) })
                send(it, JSONObject().put("hello", "moveit-offer-v1").put("nonce", nonce))
                val j = JSONObject(line(it.getInputStream()))
                val key = ChatIdentity.unb64(j.getString("key"))
                check(ChatIdentity.idOf(key) == head[1] &&
                    ChatIdentity.verify(key, "moveit-offer-proof-v1\n${head[2]}\n$nonce".toByteArray(Charsets.UTF_8), ChatIdentity.unb64(j.getString("sig")))) { "That code did not come from a Move It device." }
                send(it, JSONObject().put("invite", invite).put("mac", offerMac(head[2], nonce, invite)))   // proves that this phone scanned the QR (Phase 10A)
            } catch (e: org.json.JSONException) { throw IllegalStateException("The other device sent an unexpected answer.") }
            catch (e: java.net.SocketTimeoutException) { throw IllegalStateException("The other device did not answer in time.") }
        }
    }

    /** a pairing invitation is open right now (Phase 8B: a server join waits until it is over) */
    val hosting: Boolean get() = synchronized(this) { server?.isClosed == false }

    @Synchronized fun stop() { try { server?.close() } catch (e: Exception) { }; server = null; ChatPairing.revokeInvites() }

    /**
     * call from a background thread. [code] gets the 6 digits to compare. [commit] stores the owner on this phone; it runs after the answer
     * was checked and BEFORE the ack is sent. Throws with a readable message.
     */
    fun join(link: String, myName: String, code: (String) -> Unit, commit: (ChatDevice) -> Unit, ctx: android.content.Context? = null, onGroup: ((ChatGroup?) -> Unit)? = null): ChatDevice {
        val parts = link.trim().split("|")
        require(parts.size == 3) { "This is not a Move It chat invitation." }
        val (hostId, req) = ChatPairing.join(parts[0], myName) ?: throw IllegalArgumentException("This invitation is not supported.")
        val port = parts[2].toIntOrNull()
        require(port != null && port in 1..65535) { "This is not a Move It chat invitation." }
        var found: Socket? = null
        for (ip in parts[1].split(",").take(4)) {
            if (!isPrivateIp(ip)) continue   // an invitation can never point this phone at the internet
            val s = Socket()
            try { s.connect(InetSocketAddress(ip, port!!), 3000); found = s; break } catch (e: Exception) { s.close() }
        }
        val s = found ?: throw IllegalStateException("Could not reach the other device. Use the same Wi-Fi, a cable or USB tethering.")
        return s.use {
            it.soTimeout = 70_000
            try {
                code(ChatPairing.checkCode(hostId, ChatIdentity.deviceId(), req.challenge))
                send(it, JSONObject().put("key", req.publicKey).put("name", req.name).put("platform", req.platform)
                    .put("challenge", req.challenge).put("sig", req.signature).put("group", req.groupId))
                val j = JSONObject(line(it.getInputStream()))
                check(j.getBoolean("ok")) { "The other device did not approve." }
                val key = ChatIdentity.unb64(j.getString("key"))
                val name = j.getString("name")
                val platform = j.getString("platform")
                check(platform in listOf("android", "windows") && ChatIdentity.idOf(key) == hostId &&
                    ChatIdentity.verify(key, if (req.groupId.isEmpty()) reply(ChatIdentity.deviceId(), req.challenge, name, platform) else ChatPairing.replyV3(ChatIdentity.deviceId(), req.challenge, name, platform, req.groupId), ChatIdentity.unb64(j.getString("sig")))) {
                    "The answer did not come from the invited device."
                }
                val d = ChatDevice(hostId, ChatPairing.clean(name), "device", platform, j.getString("key"), true, System.currentTimeMillis())
                commit(d)                                     // stored here first ...
                if (ctx != null) ChatPeers.note(ctx, hostId, it.inetAddress.hostAddress ?: "")   // where to reach it for chat
                send(it, JSONObject().put("ack", true))      // ... then the owner is told it may trust this device
                if (req.groupId.isNotEmpty() && ctx != null) {
                    // the owner now sends the signed state of the group. It is kept only if the owner's signature and the whole group check out.
                    var got: ChatGroup? = null
                    try {
                        it.soTimeout = 15_000
                        val go = JSONObject(line(it.getInputStream(), 32768)).optJSONObject("group")
                        val parsed = if (go == null) null else ChatGroups.fromJson(go)
                        if (parsed != null && parsed.id == req.groupId && parsed.ownerId == hostId) got = ChatGroups.accept(ctx, parsed)
                    } catch (e: Exception) { }
                    try { onGroup?.invoke(got) } catch (e: Exception) { }
                }
                d
            } catch (e: org.json.JSONException) { throw IllegalStateException("The other device sent an unexpected answer.") }
            catch (e: java.net.SocketTimeoutException) { throw IllegalStateException("The other device did not answer in time.") }
        }
    }
}
