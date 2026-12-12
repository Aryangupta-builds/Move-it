package com.moveit.companion

import android.content.Context
import android.os.SystemClock
import org.json.JSONArray
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/*
 * Local Chat servers (Phase 8B). The JOIN CODE and how a device joins a Local server. Same rules, same bytes and same messages as the Windows app (ChatServerJoin.cs).
 * The code is a secret of 80 random bits (16 characters, no 0 O 1 I). It never goes over the network: the room ID is a hash of it and both sides send HMAC proofs.
 * Passing the code check does NOT let a device in: the host then opens a normal one-time pairing invitation for the server's group (ChatPairNet, version 2),
 * so the admin still approves and both screens show the same 6 digits.
 * Limits of this step: Local only; the host listens only while joining is switched on (ChatServerJoin.start); no failover and no relay yet (8C, 8D).
 * A "use" is counted when a device passes the code check, whether the admin then accepts it or not.
 */

object ChatJoinCode {
    const val ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"   // 32 characters, 5 bits each
    const val SECRET_BYTES = 10                              // 80 bits = 16 characters

    fun newSecret(): ByteArray = ByteArray(SECRET_BYTES).also { SecureRandom().nextBytes(it) }

    fun format(secret: ByteArray): String {
        val c = StringBuilder(); var acc = 0; var bits = 0
        for (b in secret) {
            acc = (acc shl 8) or (b.toInt() and 255); bits += 8
            while (bits >= 5) { c.append(ALPHABET[(acc shr (bits - 5)) and 31]); bits -= 5 }
            acc = acc and ((1 shl bits) - 1)
        }
        val s = c.toString()
        return s.substring(0, 4) + "-" + s.substring(4, 8) + "-" + s.substring(8, 12) + "-" + s.substring(12, 16)
    }

    /** null when the text is not a code. Spaces and dashes are ignored, lower case is fine. */
    fun parse(text: String?): ByteArray? {
        if (text == null) return null
        val t = text.filter { it != '-' && it != ' ' && it != '\t' }.uppercase()
        if (t.length != 16) return null
        val res = ByteArray(SECRET_BYTES); var acc = 0; var bits = 0; var o = 0
        for (ch in t) {
            val v = ALPHABET.indexOf(ch)
            if (v < 0) return null
            acc = (acc shl 5) or v; bits += 5
            if (bits >= 8) { res[o++] = ((acc shr (bits - 8)) and 255).toByte(); bits -= 8; acc = acc and ((1 shl bits) - 1) }
        }
        return res
    }

    /** the ID of the server's meeting place on the network: a hash of the secret, so nobody on the way learns the code */
    fun room(secret: ByteArray): String =
        ChatIdentity.b64(MessageDigest.getInstance("SHA-256").digest(("moveit-server-room-v1\n" + ChatIdentity.b64(secret)).toByteArray(Charsets.UTF_8)))

    private fun mac(secret: ByteArray, label: String, nj: String, nh: String): String {
        val m = Mac.getInstance("HmacSHA256"); m.init(SecretKeySpec(secret, "HmacSHA256"))
        return ChatIdentity.b64(m.doFinal("$label\n$nj\n$nh".toByteArray(Charsets.UTF_8)))
    }

    fun hostProof(secret: ByteArray, nj: String, nh: String) = mac(secret, "moveit-server-host-v1", nj, nh)
    fun joinProof(secret: ByteArray, nj: String, nh: String) = mac(secret, "moveit-server-join-v1", nj, nh)
    fun equal(a: String, b: String) = MessageDigest.isEqual(a.toByteArray(Charsets.UTF_8), b.toByteArray(Charsets.UTF_8))
}

/** the join code of one server, kept on the admin's device (sealed, like the groups). [secret] is the code as base64. */
data class ServerCode(val groupId: String, val secret: String, val createdAt: Long, val expiresAt: Long, val maxUses: Int, val uses: Int, val generation: Int, val locked: Boolean)

object ServerCodes {
    const val HOUR_MS = 3_600_000L
    const val DAY_MS = 86_400_000L
    val LIFE_OPTIONS_MS = longArrayOf(HOUR_MS, DAY_MS, 7 * DAY_MS, 0)   // 1 hour, 24 hours (default), 7 days, never (the screen warns)
    const val DEFAULT_LIFE_MS = DAY_MS
    private const val FILE = "moveit_chat_servercodes"
    private const val KEY = "list"
    private val gate = Any()
    private fun now() = System.currentTimeMillis()

    private fun toJson(c: ServerCode) = JSONObject().put("groupId", c.groupId).put("secret", c.secret).put("createdAt", c.createdAt).put("expiresAt", c.expiresAt)
        .put("maxUses", c.maxUses).put("uses", c.uses).put("generation", c.generation).put("locked", c.locked)

    private fun parse(o: JSONObject) = ServerCode(o.getString("groupId"), o.getString("secret"), o.optLong("createdAt", 0), o.optLong("expiresAt", 0), o.optInt("maxUses", 0), o.optInt("uses", 0), o.optInt("generation", 1), o.optBoolean("locked", false))

    private fun load(c: Context): MutableList<ServerCode> {
        val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(KEY, null) ?: return mutableListOf()
        return try {
            val a = JSONArray(ChatVault.openFromText("servercodes", "list", raw, BooleanArray(1)))
            MutableList(a.length()) { i -> parse(a.getJSONObject(i)) }
        } catch (e: ChatVaultLockedException) { throw IllegalStateException("The key of this phone could not be opened, so the join code cannot be read or changed.")
        } catch (e: Exception) {
            c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY + ".bad", raw).commit()   // kept, never used; the admin makes a new code
            mutableListOf()
        }
    }

    private fun store(c: Context, list: List<ServerCode>) {
        val a = JSONArray(); list.forEach { a.put(toJson(it)) }
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY, ChatVault.sealToText("servercodes", "list", a.toString())).commit()
    }

    fun secretOf(c: ServerCode): ByteArray = ChatIdentity.unb64(c.secret)

    fun get(c: Context, groupId: String): ServerCode? = try { synchronized(gate) { load(c).firstOrNull { it.groupId == groupId } } } catch (e: Exception) { null }

    /** the code whose room is [room] (a joiner knows only the room) */
    fun findByRoom(c: Context, room: String): ServerCode? = try { synchronized(gate) { load(c).firstOrNull { ChatJoinCode.room(secretOf(it)) == room } } } catch (e: Exception) { null }

    private fun fresh(groupId: String, lifeMs: Long, maxUses: Int, generation: Int) =
        ServerCode(groupId, ChatIdentity.b64(ChatJoinCode.newSecret()), now(), if (lifeMs <= 0) 0 else now() + lifeMs, maxOf(0, maxUses), 0, generation, false)

    private fun put(c: Context, code: ServerCode): ServerCode = synchronized(gate) {
        val list = load(c); list.removeAll { it.groupId == code.groupId }; list.add(code); store(c, list); code
    }

    private fun needServerAdmin(c: Context, groupId: String) {
        val g = ChatGroups.get(c, groupId)
        if (g == null || g.server == null || !ChatGroups.ownsIntact(c, groupId)) throw IllegalStateException("Only the admin of an intact server can manage its join code.")
    }

    /** makes the first code of a server, or replaces it (same as reset) */
    fun create(c: Context, groupId: String, lifeMs: Long = DEFAULT_LIFE_MS, maxUses: Int = 0): ServerCode {
        needServerAdmin(c, groupId)
        return put(c, fresh(groupId, lifeMs, maxUses, (get(c, groupId)?.generation ?: 0) + 1))
    }

    /** a new secret: the old code stops working at once, a request that is waiting is cancelled, devices that are already members are not affected */
    fun reset(c: Context, groupId: String): ServerCode {
        needServerAdmin(c, groupId)
        val old = get(c, groupId)
        val life = if (old == null) DEFAULT_LIFE_MS else if (old.expiresAt == 0L) 0L else maxOf(HOUR_MS, old.expiresAt - old.createdAt)
        val code = put(c, fresh(groupId, life, old?.maxUses ?: 0, (old?.generation ?: 0) + 1))
        ChatPairNet.stop()
        return code
    }

    /** new expiry (counted from now) and use limit for the same code */
    fun configure(c: Context, groupId: String, lifeMs: Long, maxUses: Int): ServerCode {
        needServerAdmin(c, groupId)
        val old = get(c, groupId) ?: throw IllegalStateException("Make a join code first.")
        return put(c, old.copy(expiresAt = if (lifeMs <= 0) 0 else now() + lifeMs, maxUses = maxOf(0, maxUses), locked = false))
    }

    /** after too many wrong tries the code is switched off until the admin starts it again (the same code, counters at zero) */
    fun lock(c: Context, groupId: String) { try { val x = get(c, groupId); if (x != null && !x.locked) put(c, x.copy(locked = true)) } catch (e: Exception) { } }

    fun resume(c: Context, groupId: String): ServerCode {
        needServerAdmin(c, groupId)
        val x = get(c, groupId) ?: throw IllegalStateException("Make a join code first.")
        JoinGuard.forgetServer(groupId)
        return put(c, x.copy(locked = false))
    }

    fun remove(c: Context, groupId: String) { synchronized(gate) { val l = load(c); if (l.removeAll { it.groupId == groupId }) store(c, l) } }

    /** null = the code can be used now; otherwise "locked", "expired" or "used" */
    fun unusable(x: ServerCode): String? = when {
        x.locked -> "locked"
        x.expiresAt != 0L && now() >= x.expiresAt -> "expired"
        x.maxUses > 0 && x.uses >= x.maxUses -> "used"
        else -> null
    }

    /** counts one use if the code is still usable (the check and the count happen together) */
    fun tryUse(c: Context, groupId: String): Boolean = synchronized(gate) {
        val list = load(c)
        val i = list.indexOfFirst { it.groupId == groupId }
        if (i < 0 || unusable(list[i]) != null) return@synchronized false
        list[i] = list[i].copy(uses = list[i].uses + 1)
        store(c, list)
        true
    }

    /** the text of the QR and the link to share: moveit://server#1.<code>|<relay>|<addresses of this device> */
    fun link(x: ServerCode, relay: String): String = "moveit://server#1." + ChatJoinCode.format(secretOf(x)) + "|" + relay + "|" + P2p.localIps().take(4).joinToString(",")
}

/**
 * wrong tries, counted in memory. One address: 5 wrong within 10 minutes = 15 minutes without an answer. One server: 30 wrong within an hour (from any address,
 * the relay will show one address for everybody) = the code is switched off until the admin starts it again.
 */
object JoinGuard {
    private const val ADDR_FAILS = 5
    private const val SERVER_FAILS = 30
    private const val ADDR_WINDOW_MS = 10 * 60_000L
    private const val ADDR_BLOCK_MS = 15 * 60_000L
    private const val SERVER_WINDOW_MS = 60 * 60_000L
    private class Addr(val start: Long, val fails: Int, val blockedUntil: Long)
    private class Srv(val start: Long, val fails: Int)
    private val gate = Any()
    private val addr = HashMap<String, Addr>()
    private val server = HashMap<String, Srv>()
    private fun key(a: String) = a.substringBefore('%')

    fun blocked(a: String): Boolean = synchronized(gate) { (addr[key(a)]?.blockedUntil ?: 0L) > SystemClock.elapsedRealtime() }

    fun wrongFromAddress(a: String) {
        val k = key(a); val now = SystemClock.elapsedRealtime()
        synchronized(gate) {
            if (addr.size > 500) addr.entries.removeAll { it.value.blockedUntil <= now && now - it.value.start > ADDR_WINDOW_MS }
            val f = addr[k]; val has = f != null && now - f.start <= ADDR_WINDOW_MS
            val n = (if (has) f!!.fails else 0) + 1
            addr[k] = Addr(if (has) f!!.start else now, n, if (n >= ADDR_FAILS) now + ADDR_BLOCK_MS else 0)
        }
    }

    /** true when this wrong try was the one that switches the code off */
    fun wrongForServer(groupId: String): Boolean {
        val now = SystemClock.elapsedRealtime()
        synchronized(gate) {
            val f = server[groupId]; val has = f != null && now - f.start <= SERVER_WINDOW_MS
            val n = (if (has) f!!.fails else 0) + 1
            server[groupId] = Srv(if (has) f!!.start else now, n)
            return n >= SERVER_FAILS
        }
    }

    fun right(a: String) { synchronized(gate) { addr.remove(key(a)) } }
    fun forgetServer(groupId: String) { synchronized(gate) { server.remove(groupId) } }
}

object ChatServerJoin {
    const val PORT = 50622   // TCP for the join, UDP for "is anybody here with this code?"
    private const val HELLO = "moveit-server-join-v1"
    private const val PROBE = "moveit-server-probe-v1"
    private const val HERE = "moveit-server-here-v1"
    private var tcp: ServerSocket? = null
    private var udp: DatagramSocket? = null
    private var lock: android.net.wifi.WifiManager.MulticastLock? = null

    val running: Boolean get() = synchronized(this) { tcp?.isClosed == false }

    private fun isLan(a: InetAddress?) = a != null && (a.isSiteLocalAddress || a.isLinkLocalAddress)

    // ================= host side (the admin's device) =================

    /**
     * starts answering joins for every server this phone is the admin of. [ask], [approved], [ended], [incomplete] are the callbacks of ChatPairNet.host (the admin sees the
     * request with its 6 digits and decides). Throws when the port is taken. Joining stays on until stop or the end of the app (8C will start it with the host service).
     * Note: Android may stop a phone that hosts in the background; this is only reliable while the app is open.
     */
    @Synchronized fun start(
        ctx: Context, myName: String, ask: (ChatPairing.Pending, (Boolean) -> Unit) -> Unit, approved: (ChatDevice) -> Unit,
        ended: () -> Unit = {}, incomplete: () -> Unit = {}
    ) {
        if (tcp?.isClosed == false) return
        val app = ctx.applicationContext
        val ss = try { ServerSocket().apply { reuseAddress = true; bind(InetSocketAddress(PORT)) } }
        catch (e: Exception) { throw IllegalStateException("Port $PORT is used by another program, so joining cannot be switched on.") }
        tcp = ss
        try {   // many phones drop broadcast packets unless a multicast lock is held
            val wm = app.getSystemService(Context.WIFI_SERVICE) as android.net.wifi.WifiManager
            lock = wm.createMulticastLock("moveit-server-join").apply { setReferenceCounted(false); acquire() }
        } catch (e: Exception) { lock = null }
        val us = try { DatagramSocket(null).apply { reuseAddress = true; bind(InetSocketAddress(PORT)) } } catch (e: Exception) { null }   // without it only the QR or the link finds this phone
        udp = us
        Thread({
            while (!ss.isClosed) {
                val s = try { ss.accept() } catch (e: Exception) { break }
                Thread({ handle(app, s, myName, ask, approved, ended, incomplete) }, "moveit-server-join").start()
            }
        }, "moveit-server-join-accept").start()
        if (us != null) Thread({ serveUdp(app, us) }, "moveit-server-probe").start()
    }

    @Synchronized fun stop() {
        try { tcp?.close() } catch (e: Exception) { }
        try { udp?.close() } catch (e: Exception) { }
        try { lock?.release() } catch (e: Exception) { }
        tcp = null; udp = null; lock = null
    }

    private fun handle(
        ctx: Context, s: Socket, myName: String, ask: (ChatPairing.Pending, (Boolean) -> Unit) -> Unit, approved: (ChatDevice) -> Unit, ended: () -> Unit, incomplete: () -> Unit
    ) {
        val inet = s.inetAddress
        val a = inet?.hostAddress ?: ""
        if (!isLan(inet) || JoinGuard.blocked(a) || !ChatGuard.enter(a)) { try { s.close() } catch (e: Exception) { }; return }
        var good = false
        try {
            s.soTimeout = 15_000
            val h = JSONObject(ChatPairNet.line(s.getInputStream()))
            if (h.optString("hello") != HELLO) return
            val room = h.optString("room"); val nj = h.optString("nonce")
            if (room.isEmpty() || room.length > 64 || nj.isEmpty() || nj.length > 64) return
            val rec = ServerCodes.findByRoom(ctx, room)
            if (rec == null) { JoinGuard.wrongFromAddress(a); return }   // no such code here: no answer at all
            val why = ServerCodes.unusable(rec)
            if (why != null) { ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", why)); return }
            val secret = ServerCodes.secretOf(rec)
            val nh = ChatIdentity.b64(ByteArray(16).also { SecureRandom().nextBytes(it) })
            ChatPairNet.send(s, JSONObject().put("nonce", nh).put("hp", ChatJoinCode.hostProof(secret, nj, nh)))   // the host proves it knows the code first
            val jp = JSONObject(ChatPairNet.line(s.getInputStream())).optString("jp")
            if (!ChatJoinCode.equal(jp, ChatJoinCode.joinProof(secret, nj, nh))) {
                JoinGuard.wrongFromAddress(a)
                if (JoinGuard.wrongForServer(rec.groupId)) ServerCodes.lock(ctx, rec.groupId)
                ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", "wrong")); return
            }
            if (!ChatGroups.canInviteTo(ctx, rec.groupId)) { ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", "closed")); return }
            if (ChatPairNet.hosting) { ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", "busy")); return }
            if (!ServerCodes.tryUse(ctx, rec.groupId)) { ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", "used")); return }
            // the normal one-time invitation of this server's group: the admin still has to approve
            val link = ChatPairNet.host(myName, ask, approved, ended, incomplete, rec.groupId, ctx)
            if (link == null) { ChatPairNet.send(s, JSONObject().put("ok", false).put("reason", "network")); return }
            good = true
            ChatPairNet.send(s, JSONObject().put("ok", true).put("invite", link))
        } catch (e: Exception) {
        } finally {
            try { s.close() } catch (e: Exception) { }
            ChatGuard.leave(a)
            if (good) JoinGuard.right(a)
        }
    }

    private fun serveUdp(ctx: Context, u: DatagramSocket) {
        val buf = ByteArray(256)
        try {
            while (!u.isClosed) {
                val p = DatagramPacket(buf, buf.size)
                u.receive(p)
                if (p.length > 200 || !isLan(p.address) || JoinGuard.blocked(p.address.hostAddress ?: "")) continue
                val parts = String(p.data, 0, p.length, Charsets.UTF_8).split(" ")
                if (parts.size != 2 || parts[0] != PROBE) continue
                val rec = ServerCodes.findByRoom(ctx, parts[1])
                if (rec == null || ServerCodes.unusable(rec) != null) continue   // silent: the answer only goes to somebody who knows the code
                val out = "$HERE ${parts[1]}".toByteArray(Charsets.UTF_8)
                u.send(DatagramPacket(out, out.size, p.address, p.port))
            }
        } catch (e: Exception) { }
    }

    // ================= joining side =================

    class Parsed(val secret: ByteArray, val relay: String, val ips: List<String>)

    /** a typed code (no address) or the text of a QR / link. Only private addresses are kept. */
    fun parseInput(text: String?): Parsed? {
        if (text.isNullOrBlank()) return null
        val t = text.trim()
        val prefix = "moveit://server#1."
        if (!t.startsWith(prefix, ignoreCase = true)) { val s = ChatJoinCode.parse(t) ?: return null; return Parsed(s, "", emptyList()) }
        val parts = t.substring(prefix.length).split("|")
        if (parts.size != 3) return null
        val sec = ChatJoinCode.parse(parts[0]) ?: return null
        val relay = parts[1].trim()
        if (relay.length > GroupRules.MAX_RELAY_LENGTH) return null
        return Parsed(sec, relay, parts[2].split(",").map { it.trim() }.filter { it.isNotEmpty() && ChatPairNet.isPrivateIp(it) }.take(4))
    }

    private fun broadcasts(): List<InetAddress> {
        val list = ArrayList<InetAddress>()
        try { list.add(InetAddress.getByName("255.255.255.255")) } catch (e: Exception) { }
        try {
            for (ni in java.net.NetworkInterface.getNetworkInterfaces()) {
                if (!ni.isUp || ni.isLoopback) continue
                for (ia in ni.interfaceAddresses) { val b = ia.broadcast; if (b != null && isLan(ia.address) && !list.contains(b)) list.add(b) }
            }
        } catch (e: Exception) { }
        return list.take(6)
    }

    /** typed code only: asks the local network "is a server with this room here?" and returns the addresses that answered (about 2.5 seconds) */
    private fun probeLan(ctx: Context, room: String): List<String> {
        val found = ArrayList<String>()
        var ml: android.net.wifi.WifiManager.MulticastLock? = null
        try {
            try { ml = (ctx.applicationContext.getSystemService(Context.WIFI_SERVICE) as android.net.wifi.WifiManager).createMulticastLock("moveit-server-probe").apply { setReferenceCounted(false); acquire() } } catch (e: Exception) { }
            DatagramSocket().use { u ->
                u.broadcast = true; u.soTimeout = 500
                val msg = "$PROBE $room".toByteArray(Charsets.UTF_8)
                val targets = broadcasts()
                val until = SystemClock.elapsedRealtime() + 2500
                var sent = 0; var lastSend = 0L
                while (SystemClock.elapsedRealtime() < until) {
                    val now = SystemClock.elapsedRealtime()
                    if (sent < 3 && now - lastSend >= 400) { for (t in targets) try { u.send(DatagramPacket(msg, msg.size, t, PORT)) } catch (e: Exception) { }; sent++; lastSend = now }
                    try {
                        val p = DatagramPacket(ByteArray(256), 256); u.receive(p)
                        val ip = p.address.hostAddress ?: continue
                        if (isLan(p.address) && String(p.data, 0, p.length, Charsets.UTF_8) == "$HERE $room" && ip !in found) found.add(ip)
                    } catch (e: java.net.SocketTimeoutException) { }
                }
            }
        } catch (e: Exception) { }
        try { ml?.release() } catch (e: Exception) { }
        return found
    }

    private fun why(r: String?): String = when (r) {
        "expired" -> "This join code has expired. Ask the admin for a new one."
        "locked" -> "This join code was switched off after too many wrong tries. Ask the admin to start it again."
        "used" -> "This join code has reached its limit. Ask the admin for a new one."
        "wrong" -> "That is not the right join code."
        "closed" -> "This server cannot take another device right now."
        "busy" -> "The admin is looking at another request. Try again in a minute."
        "network" -> "The admin's device has no usable network."
        else -> "The server did not accept the join."
    }

    /**
     * call from a background thread. [input] is a typed code or the text of a QR / link. [code] gets the 6 digits to compare, [commit] stores the admin as a paired device,
     * [onGroup] gets the server (null if it did not arrive). Throws with a readable message. The same callbacks as ChatPairNet.join, which this finishes with.
     */
    fun join(ctx: Context, input: String, myName: String, code: (String) -> Unit, commit: (ChatDevice) -> Unit, onGroup: ((ChatGroup?) -> Unit)? = null): ChatDevice {
        val p = parseInput(input) ?: throw IllegalArgumentException("This is not a Move It server code. It looks like XXXX-XXXX-XXXX-XXXX.")
        val room = ChatJoinCode.room(p.secret)
        val ips = if (p.ips.isEmpty()) probeLan(ctx, room) else p.ips
        if (ips.isEmpty()) throw IllegalStateException(
            if (p.relay.isNotEmpty()) "This server is reached over the internet, which comes in a later update. Join from the same network, or scan the QR code there."
            else "No server with this code was found on this network. Check the code, use the same Wi-Fi as the admin, or scan the QR code.")
        var found: Socket? = null
        for (ip in ips.take(4)) {
            if (!ChatPairNet.isPrivateIp(ip)) continue   // never the internet
            val s = Socket()
            try { s.connect(InetSocketAddress(ip, PORT), 3000); found = s; break } catch (e: Exception) { s.close() }
        }
        val sock = found ?: throw IllegalStateException("Could not reach the server. Use the same Wi-Fi as the admin, and check that joining is switched on there.")
        val invite: String = sock.use {
            it.soTimeout = 20_000
            try {
                val nj = ChatIdentity.b64(ByteArray(16).also { b -> SecureRandom().nextBytes(b) })
                ChatPairNet.send(it, JSONObject().put("hello", HELLO).put("room", room).put("nonce", nj))
                val r = JSONObject(ChatPairNet.line(it.getInputStream()))
                if (r.has("ok") && !r.optBoolean("ok", true)) throw IllegalStateException(why(r.optString("reason")))
                val nh = r.getString("nonce")
                check(nh.isNotEmpty() && nh.length <= 64 && ChatJoinCode.equal(r.getString("hp"), ChatJoinCode.hostProof(p.secret, nj, nh))) { "The device that answered does not know this join code, so it was not trusted." }
                ChatPairNet.send(it, JSONObject().put("jp", ChatJoinCode.joinProof(p.secret, nj, nh)))
                val a = JSONObject(ChatPairNet.line(it.getInputStream()))
                if (!a.optBoolean("ok", false)) throw IllegalStateException(why(a.optString("reason")))
                a.getString("invite")
            } catch (e: IllegalStateException) { throw e
            } catch (e: org.json.JSONException) { throw IllegalStateException("The server sent an unexpected answer.")
            } catch (e: java.net.SocketTimeoutException) { throw IllegalStateException("The server did not answer in time.") }
        }
        check(invite.isNotEmpty() && invite.length <= 1000 && invite.startsWith("moveit://pair#2.")) { "The server sent an invitation that is not supported." }
        // the rest is the normal pairing: the admin approves, both screens show the same 6 digits, the signed group state arrives and is checked
        return ChatPairNet.join(invite, myName, code, commit, ctx, onGroup)
    }
}
