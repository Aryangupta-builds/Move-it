package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom

/**
 * Local Chat engine (Phase 3 + Phase 4 task 1): messages between paired devices. Same protocol as the Windows app (ChatEngine.cs).
 * Protocol "moveit-chat" v2, one line per frame over TCP port 50621. It is separate from MIP4 and never touches it. Only version 2 exists: anything else is refused,
 * and there is no plain-text mode, so a message is never sent unless the encrypted channel was established first (ChatCrypto.kt explains the cryptography).
 *   client -> {"t":"hello","v":2,"id":C,"nonce":n1,"eph":Ec}                                    Ec, Es: new ephemeral P-256 public keys for this connection
 *   server -> {"t":"hello","v":2,"id":S,"nonce":n2,"eph":Es,"sig":sign("moveit-chat-srv-v2",C,n1,n2,Ec,Es)}   the server proves who it is
 *   client -> {"t":"auth","sig":sign("moveit-chat-cli-v2",S,n1,n2,Ec,Es)}                       the client proves who it is
 *   both     derive the keys (ECDH + HKDF); from here every line is the base64 of an AES-GCM frame
 *   server -> (encrypted) {"t":"ready"}                                                          the client reads it: proof that both sides have the same keys
 *   then      {"t":"msg",...} {"t":"ack"} {"t":"gmsg"} {"t":"gkey"} ... inside encrypted frames
 * Group messages (Phase 4) are encrypted a second time with a GROUP KEY that only the group's devices hold (ChatGroupKeys.kt): {"t":"gmsg","v":2,...,"ep":keyVersion,"ct":ciphertext,"sig":...}.
 * The owner of a group makes the keys and sends them as {"t":"gkey"} over each member's own encrypted connection; the member answers {"t":"gkack"} once it stored the key.
 * Both sides must be devices that are PAIRED and approved here, with the public key from pairing: the signatures are checked against that key.
 * The listener runs only while the chat pages are open or background receiving is on; background lifetime comes in Phase 7.
 */
object ChatEngine {
    const val PORT = 50621
    const val MAX_TEXT = 8000
    private const val MAX_LINE = 131072   // 8000 non-Latin characters are about 24 KB of JSON; base64 adds a third
    private const val MAX_SESSIONS = 20
    private const val SESSION_MAX_MS = 12 * 3600 * 1000L   // a session lives at most this long: then both sides connect again with NEW keys (session expiry)
    private const val GROUP_MSG_VERSION = 2
    /** what this version understands beyond the basics: ov1 = one-view messages between two devices, gov1 = one-view messages in a group, gtl1 = disappearing messages in a group, fov1 = one-view pictures, clip1 = clipboard items (text and small pictures). Sent inside the encrypted channel (a peer without it is never sent one-view frames). */
    private val CAPS = listOf("ov1", "gov1", "gtl1", "fov1", "prof1", "clip1")
    private const val OLD_TIMER_TEXT = "That device runs an older Move It that cannot make group messages disappear (it would keep them). Update Move It on it, then try again. Nothing was sent to it."
    private const val OLD_VERSION_TEXT = "That device runs an older Move It that cannot receive one-view messages (it would never show them). Update Move It on it, then try again. Nothing was sent."
    private const val MAX_CT = 33000   // 8000 characters of up to 3 bytes each, plus nonce and tag, as base64

    private var app: Context? = null
    private var server: ServerSocket? = null
    private val sessions = HashMap<String, Session>()
    private val shake = java.util.concurrent.Semaphore(8)   // at most 8 half-open connections at once
    private val shakeRemote = java.util.concurrent.Semaphore(4)   // outside the private ranges: their own few slots, so a flood from the internet can never use up the slots of local chat (Phase 9B+)
    @Volatile var onChange: ((String) -> Unit)? = null   // device ID whose conversation or connection changed (any thread)
    @Volatile var onPresence: ((String) -> Unit)? = null // device ID that connected or disconnected (any thread)
    @Volatile var visiblePeer: String? = null            // the conversation that is on screen
    @Volatile var onBackground: (() -> Unit)? = null     // background receiving was switched on or off (any thread)
    private val bgLock = Any()
    private var bgUntil = 0L   // 0 = off, Long.MAX_VALUE = until stopped, otherwise the end in milliseconds
    private var bgGen = 0
    @Volatile private var pageOpen = false
    private val flushing = HashSet<String>()
    private val backoff = HashMap<String, Pair<Int, Long>>()

    // ---- background receiving. Without it the listener only runs while the chat pages are open. It is opt-in: the person chooses how long it runs and it ends by
    // itself (a visible notification with a Stop button stays while it runs: ChatService). Only "until I stop it" is remembered for the next start of the app.
    // It does not survive a phone restart, "force stop" or Android's own limits. Messages travel encrypted (ChatCrypto.kt) and are saved sealed (ChatVault.kt).
    val backgroundActive: Boolean get() = synchronized(bgLock) { bgUntil == Long.MAX_VALUE || (bgUntil != 0L && (System.currentTimeMillis() < bgUntil || ChatFileTransfer.busy)) }
    val backgroundUntil: Long get() = synchronized(bgLock) { bgUntil }

    /** minutes: 0 = until the person stops it. null = on, otherwise a readable reason */
    fun startBackground(c: Context, minutes: Int): String? {
        val err = start(c)
        if (err != null) return err
        var gen = 0
        synchronized(bgLock) { bgUntil = if (minutes < 0) 1L else if (minutes == 0) Long.MAX_VALUE else System.currentTimeMillis() + minutes * 60_000L; gen = ++bgGen }
        c.getSharedPreferences("moveit_chat_bg", Context.MODE_PRIVATE).edit().putBoolean("forever", minutes == 0).apply()
        ChatService.start(c)
        val ctx = c.applicationContext
        Thread({ bgWatch(ctx, gen) }, "moveit-chat-bg").start()
        onBackground?.invoke()
        return null
    }

    /** the person sent or accepted a file: the foreground service stays until it is done */
    fun holdForFiles(c: Context) { try { if (!backgroundActive) startBackground(c, -1) } catch (e: Exception) { } }

    /** first Stop during a transfer: no more hosting after it, but no transfer is cut. Stop again to end everything now. */
    fun stopBackground(c: Context) {
        if (ChatFileTransfer.busy && backgroundUntil != 1L) { startBackground(c, -1); return }
        synchronized(bgLock) { bgUntil = 0L; bgGen++ }
        c.getSharedPreferences("moveit_chat_bg", Context.MODE_PRIVATE).edit().putBoolean("forever", false).apply()
        ChatService.stop(c)
        onBackground?.invoke()
        if (!pageOpen) stop()   // nothing else needs the listener
    }

    /** the app was opened: only a choice of "until I stop it" comes back */
    private val sweeping = java.util.concurrent.atomic.AtomicBoolean()

    fun resumeBackground(c: Context) {
        val ctx = c.applicationContext
        if (sweeping.compareAndSet(false, true)) Thread({
            var tick = 0
            while (true) {
                try { if (++tick % 2 == 0) networkChanged()   // every 10 seconds: a second check, in case the phone did not report a network change (some tethering cases)
                    for (p in ChatStore.sweep(ctx)) onChange?.invoke(p); for (k in ChatGroupStore.sweep(ctx)) onChange?.invoke(k); for (p in ChatOneViewFiles.sweep(ChatMode.filesRoot(ctx))) onChange?.invoke(p); Thread.sleep(5_000) } catch (e: Exception) { try { Thread.sleep(5_000) } catch (x: Exception) { } }
            }
        }, "moveit-chat-expiry").apply { isDaemon = true }.start()
        if (c.getSharedPreferences("moveit_chat_bg", Context.MODE_PRIVATE).getBoolean("forever", false) && !backgroundActive) startBackground(c, 0)
    }

    private fun bgWatch(c: Context, gen: Int) {
        var warned = false
        while (true) {
            try { Thread.sleep(10_000) } catch (e: InterruptedException) { return }
            var u = 0L
            synchronized(bgLock) { if (gen != bgGen) return; u = bgUntil }
            if (u == Long.MAX_VALUE) return
            val left = u - System.currentTimeMillis()
            if (left <= 0) {
                if (ChatFileTransfer.busy) continue   // never shut down in the middle of a transfer
                if (u != 1L) ChatService.info(c, "Chat stopped receiving", "The time you chose is over. Open Chat to turn it on again.")
                stopBackground(c); return
            }
            if (left <= 300_000 && !warned) { warned = true; ChatService.info(c, "Chat stops receiving soon", "Receiving in the background ends in about 5 minutes.", true) }   // a warning before the shutdown
        }
    }

    /** everything off at once, also during a transfer (mode change, or an incognito app being closed) */
    fun shutdown(c: Context) {
        synchronized(bgLock) { bgUntil = 0L; bgGen++ }
        c.getSharedPreferences("moveit_chat_bg", Context.MODE_PRIVATE).edit().putBoolean("forever", false).apply()
        ChatService.stop(c)
        pageOpen = false
        stop()
    }

    private val warmCancel = java.util.concurrent.atomic.AtomicReference<java.util.concurrent.atomic.AtomicBoolean?>(null)   // lives while the chat pages are open: ends every prewarm in flight when they close (or the chat is locked / stopped)

    fun enterPage() { pageOpen = true; warmCancel.compareAndSet(null, java.util.concurrent.atomic.AtomicBoolean(false)) }

    val inPages: Boolean get() = pageOpen

    /** the chat pages were closed: the listener stops unless background receiving is on */
    fun leavePage() { pageOpen = false; warmCancel.getAndSet(null)?.set(true); if (!backgroundActive) stop() }   // prewarm stops with the page

    /** sends one file frame over the live encrypted session; false = not connected. Not for the main thread. */
    fun sendFileFrame(peer: String, o: JSONObject): Boolean = try {
        val s = synchronized(sessions) { sessions[peer] }
        if (s == null || s.ch == null) false else { s.write(o); true }
    } catch (e: Exception) { false }

    /** does the device [peer] (connected now) understand [cap]? false when it is not connected. Background thread only (it may wait up to 2 seconds). */
    fun peerHasCap(peer: String, cap: String): Boolean {
        val s = synchronized(sessions) { sessions[peer] } ?: return false
        return peerHas(s, cap)
    }

    /** ends the session with a device (it was removed, or no longer trusted). It can connect again only if it is still paired. */
    fun disconnect(peer: String) { synchronized(sessions) { sessions[peer] }?.close() }

    /** "connected" = a live, authenticated connection exists right now (not only that the device was seen before) */
    fun isOnline(peer: String): Boolean = synchronized(sessions) { sessions.containsKey(peer) }

    /** a file cannot be sent now: the chat with [peer] runs over remote access and files over remote are off (Phase 9B+) */
    fun filesBlocked(c: Context, peer: String): Boolean = synchronized(sessions) { sessions[peer]?.link } == "remote" && !ChatRemote.filesAllowed(c)

    /** the kind of link a live chat with [peer] runs on, in words ("Wi-Fi", "Ethernet (wired)", "USB tethering" ...), or null when it is not connected */
    fun linkOf(peer: String): String? = synchronized(sessions) { sessions[peer] }?.let { if (it.relayed) "Remote (through your relay, end-to-end encrypted)" else ChatNet.label(it.link) }   // a chat through the relay says so (Phase 9C)

    // the networks changed (Wi-Fi switched, a cable was pulled, tethering ended): a chat whose own address is gone cannot work any more, so it is closed now instead of timing out after a minute.
    // The next send connects again over what is there now. A chat on an address that is still there is not touched.
    private fun networkChanged() {
        val list = synchronized(sessions) { sessions.values.toList() }
        for (s in list) if (s.localIp.isNotEmpty() && !s.dead && !ChatNet.isLocalAddress(s.localIp)) s.close()
        warmReset()   // do not wait for the next beat or an old delay: the page connects again over what is there now (Local first; Global only while it is armed)
        netChanged.set(true)   // a chat on a Global link looks for the Local path again at once (probeTick)
    }

    private class Session(val peer: String, val sock: Socket, val inp: InputStream, val relayed: Boolean = false) {
        val started = System.currentTimeMillis()
        @Volatile var lastRx = System.currentTimeMillis()   // when anything was last heard (a ping counts): a connection silent for a minute is dead
        @Volatile var dead = false
        @Volatile var accepted = false                      // true: the other device opened this connection
        @Volatile var ch: ChatCrypto.Channel? = null        // set when the handshake is over: nothing is sent or accepted before
        val clip = ClipWire.Assembler()                     // the clipboard item that is arriving on this session (Phase 5)
        @Volatile var peerCaps: Set<String>? = null         // what the other device told us it understands (null = not known yet; an older version never tells)
        val localIp: String = try { sock.localAddress?.hostAddress ?: "" } catch (e: Exception) { "" }   // the address of THIS phone that the connection uses (Phase 9A)
        /** the kind of network link this chat runs on: ethernet, usb, wifi, wifidirect, other or routed. Worked out once, when the chat starts. */
        val link: String = if (relayed) "remote" else try {   // a chat through the relay always counts as remote (Phase 9C)
            val ia = sock.inetAddress
            if (ia != null && !ia.isSiteLocalAddress && !ia.isLinkLocalAddress) "remote"   // outside the private ranges = reached over the internet (Phase 9B)
            else ChatNet.kindOf(ia?.hostAddress ?: "")
        } catch (e: Exception) { "other" }

        /** which transport this session runs on (Phase 11): a relay, a direct connection from outside the private ranges, or the local network */
        val kind: ChatTransportKind get() = if (relayed) ChatTransportKind.Relay else if (link == "remote") ChatTransportKind.Remote else ChatTransportKind.Local

        private fun put(line: String) {
            val os = sock.getOutputStream()
            os.write((line + "\n").toByteArray(Charsets.UTF_8))
            os.flush()
        }

        /** only for the handshake (hello and auth carry no secrets: they are signed) */
        fun writePlain(o: JSONObject) = synchronized(this) { put(o.toString()) }

        /** every frame after the handshake: encrypted. There is no way to send plain text through this. */
        fun write(o: JSONObject) = synchronized(this) {
            val c = ch ?: throw IllegalStateException("The secure connection is not ready.")
            put(c.seal(o.toString().toByteArray(Charsets.UTF_8)))   // under the write lock: frames and counters stay in the same order
        }

        fun close() { dead = true; try { sock.close() } catch (e: Exception) { }; try { ch?.wipe() } catch (e: Exception) { } }   // the keys of an ended session are zeroed (Phase 10A+)
    }

    // the version, both IDs, both nonces and both ephemeral keys are all signed: nothing in the handshake can be changed on the way
    private fun srvBytes(clientId: String, n1: String, n2: String, ec: String, es: String) = "moveit-chat-srv-v2\n$clientId\n$n1\n$n2\n$ec\n$es".toByteArray(Charsets.UTF_8)
    private fun cliBytes(serverId: String, n1: String, n2: String, ec: String, es: String) = "moveit-chat-cli-v2\n$serverId\n$n1\n$n2\n$ec\n$es".toByteArray(Charsets.UTF_8)
    private fun nonce() = ChatIdentity.b64(ByteArray(16).also { SecureRandom().nextBytes(it) })

    // one line, or null when the other side closed. A line longer than [max] is an error.
    private fun readLine(i: InputStream, max: Int): String? {
        val out = ByteArrayOutputStream()
        while (true) {
            val b = i.read()
            if (b < 0) return null
            if (b == '\n'.code) return out.toString("UTF-8")
            if (out.size() >= max) throw IOException("line too long")
            out.write(b)
        }
    }

    /** null = listening; otherwise a readable reason */
    @Synchronized fun start(c: Context): String? {
        app = c.applicationContext; ChatProfiles.init(c)
        if (!ChatMode.enabled(c)) return "Local Chat is off. Turn it on in Settings."
        if (server != null) return null
        return try {
            val ss = ServerSocket(); ss.reuseAddress = true; ss.bind(InetSocketAddress(PORT))
            server = ss
            ChatNet.watch(c) { networkChanged(); relayRestart(); ChatUpnp.restart(c, true) }
            ChatRemote.onChange = { remoteChanged(); relayRefresh(); upnpRefresh() }
            ChatRemote.arm(c)   // remote access that is still on switches itself off when its time is over
            relayRefresh()   // remote access that is still on and has a relay: wait there for the allowed devices (Phase 9C)
            upnpRefresh()   // remote access that is still on with the automatic router port: ask the router again (Phase 9D)
            Thread({ acceptLoop(ss) }, "moveit-chat-accept").start()
            Thread({ flushLoop(ss) }, "moveit-chat-flush").start()
            Thread({ ChatVault.cleanTemp(c) }, "moveit-chat-clean").start()   // leftovers of an interrupted save are removed (Phase 10B)
            null
        } catch (e: Exception) { "Chat could not listen on port $PORT. Another program may be using it." }
    }

    @Synchronized fun stop() {
        try { server?.close() } catch (e: Exception) { }
        server = null
        warmCancel.getAndSet(null)?.set(true)   // a stopped chat (also: locked) prewarms nothing
        ChatNet.unwatch()
        ChatRemote.onChange = null
        relayRefresh()   // the chat is not running any more: the waiting connections on the relay end
        upnpRefresh()   // ... and the router port is closed again
        val all = synchronized(sessions) { val l = sessions.values.toList(); sessions.clear(); l }
        synchronized(backoff) { backoff.clear() }
        synchronized(notes) { notes.clear(); lastKind.clear() }   // the local notes about Local / Global changes live only while the chat runs
        all.forEach { it.close() }   // closing the sockets ends every read loop
    }

    private fun acceptLoop(ss: ServerSocket) {
        while (!ss.isClosed) {
            val s = try { ss.accept() } catch (e: Exception) { break }
            val remote = isRemote(s.inetAddress)
            val local: String? = if (remote) null else (s.inetAddress?.hostAddress ?: "")   // one local address cannot use up the shared places, and one that keeps failing is not answered for a while (Phase 10B)
            var ok = sourceAllowed(s.inetAddress)   // private networks only, unless remote access is on (Phase 9B)
            if (ok && local != null && !ChatGuard.enter(local)) ok = false
            if (ok && !(if (remote) shakeRemote else shake).tryAcquire()) { if (local != null) ChatGuard.leave(local); ok = false }
            if (!ok) {
                try { s.close() } catch (e: Exception) { }
                continue
            }
            Thread({ incoming(s, remote) }, "moveit-chat-in").start()
        }
    }

    // remote access (Phase 9B): a connection from outside the private ranges is looked at only when remote access is ON, at most 10 tries per minute from one address,
    // and not at all from an address that failed the handshake too often (Phase 9B+, see ChatRemote)
    private fun isRemote(ia: java.net.InetAddress?): Boolean = ia != null && !ia.isSiteLocalAddress && !ia.isLinkLocalAddress
    private fun sourceAllowed(ia: java.net.InetAddress): Boolean {
        if (!isRemote(ia)) return true
        val c = app ?: return false
        if (!ChatRemote.enabled(c)) return false
        return ChatRemote.sourceOk(ia.hostAddress ?: return false)
    }

    // turning remote access off (or removing a device from it) closes the remote chats that are no longer allowed, at once
    private fun remoteChanged() {
        val c = app ?: return
        val list = synchronized(sessions) { sessions.values.filter { it.link == "remote" } }
        for (s in list) if (!ChatRemote.allows(c, s.peer) && !(s.relayed && serverRelayFor(c, s.peer) != null)) s.close()
        warmReset()   // armed, renewed, expired or revoked: connect again over what is allowed now
    }

    private fun incoming(sock: Socket, remote: Boolean, relayedIn: BufferedInputStream? = null, expect: String? = null) {
        var s: Session? = null
        val spoke = BooleanArray(1)   // the other side sent something (so a failed handshake is a real failure, not a connection that was only opened and closed)
        val addr = sock.inetAddress?.hostAddress
        try { s = handshakeServer(sock, remote, spoke, relayedIn, expect) } catch (e: Exception) { spoke[0] = true } finally { (if (remote) shakeRemote else shake).release(); if (!remote && relayedIn == null) ChatGuard.leave(addr ?: "") }   // any error, a timeout included, counts as a failure
        if (s == null) {
            if (remote && spoke[0] && addr != null && relayedIn == null) ChatRemote.failed(addr)
            else if (!remote && spoke[0] && relayedIn == null) ChatGuard.failed(addr ?: "")
            try { sock.close() } catch (e: Exception) { }; return
        }
        if (!remote && relayedIn == null) ChatGuard.succeeded(addr ?: "")
        val ses: Session = s
        if (remote) {
            val open = synchronized(sessions) { sessions.values.count { it.link == "remote" } }
            val viaServer = relayedIn != null && app?.let { serverRelayFor(it, ses.peer) } != null
            if ((!viaServer && app?.let { ChatRemote.allows(it, ses.peer) } != true) || open >= (if (viaServer) 50 else ChatRemote.MAX_REMOTE_SESSIONS)) { ses.close(); return }   // not allowed remotely (or turned off a moment ago), or too many remote chats are open
        }
        if (!register(ses, true)) { ses.close(); return }
        if (!ses.relayed) app?.let { ChatPeers.note(it, ses.peer, sock.inetAddress.hostAddress ?: "") }
        app?.let { noteKind(it, ses.peer, ses.kind) }
        onChange?.invoke(ses.peer); onPresence?.invoke(ses.peer)
        app?.let { c -> Thread({ ChatHost.sendNotes(c, ses.peer) }, "moveit-chat-host").start() }   // who the host is, when it is not the owner
        app?.let { c -> Thread({ flushPeer(c, ses.peer, true) }, "moveit-chat-flush").start() }   // the device is here: send what was waiting for it
        loop(ses)
    }

    private fun handshakeServer(sock: Socket, remote: Boolean, spoke: BooleanArray, relayedIn: BufferedInputStream? = null, expect: String? = null): Session? {
        sock.soTimeout = if (remote) 5_000 else 10_000   // from outside: a shorter time, so a silent connection holds a slot only briefly
        val inp = relayedIn ?: BufferedInputStream(sock.getInputStream())   // through the relay the same buffered stream is kept: nothing the other side already sent may be lost
        val first = readLine(inp, 1024) ?: return null
        spoke[0] = true
        val h = JSONObject(first)
        if (h.getString("t") != "hello" || h.getInt("v") != ChatCrypto.VERSION) return null   // no other version, no plain-text mode
        val id = h.getString("id"); val n1 = h.getString("nonce"); val ec = h.getString("eph")
        if (id.isEmpty() || n1.isEmpty() || n1.length > 64 || ec.isEmpty() || ec.length > 200) return null
        val c = app ?: return null
        if (expect != null && id != expect) return null   // through a relay only the device of that room may speak
        if (remote && !ChatRemote.allows(c, id) && !(relayedIn != null && serverRelayFor(c, id) != null)) return null   // from outside, only a device allowed for remote access gets any answer: a stranger learns nothing, not even whether a device is paired here
        val dev = ChatDevices.get(c, id)
        val devKey: String = if (dev != null && dev.approved) dev.publicKey else (ChatHost.serverPeerKey(c, id) ?: return null)   // a paired device, or a device of a server that this one is in (it only gets group frames: see SERVER_PEER_FRAMES)
        val me = ChatIdentity.deviceId()
        val n2 = nonce()
        val eph = ChatCrypto.Eph()
        val es = eph.publicText
        val s = Session(id, sock, inp, relayedIn != null)
        s.writePlain(JSONObject().put("t", "hello").put("v", ChatCrypto.VERSION).put("id", me).put("nonce", n2).put("eph", es)
            .put("sig", ChatIdentity.b64(ChatIdentity.sign(srvBytes(id, n1, n2, ec, es)))))
        val a = JSONObject(readLine(inp, 1024) ?: return null)
        if (a.getString("t") != "auth" || !ChatIdentity.verify(ChatIdentity.unb64(devKey), cliBytes(me, n1, n2, ec, es), ChatIdentity.unb64(a.getString("sig")))) return null
        val (c2s, s2c) = ChatCrypto.deriveKeys(eph.agree(ec), id, me, n1, n2, ec, es)
        s.ch = ChatCrypto.Channel(s2c, c2s, client = false)
        try { s.write(JSONObject().put("t", "ready").put("caps", JSONArray(CAPS))) }   // the first encrypted frame: key confirmation (an older version only looks at "t")
        catch (e: Exception) { s.ch?.wipe(); throw e }   // never leave the keys of a session that did not start (Phase 10A+)
        sock.soTimeout = 0
        return s
    }

    // ---- relay (Phase 9C), same rules as ChatEngineRelay.cs. A relay is a server the PERSON runs (tools/relay/moveit-relay.js); it only copies encrypted bytes and keeps nothing. ----
    // ---- Global servers (same as ChatEngineRelay.cs): the admin and each member reach each other through the relay named in the admin's SIGNED server state, only through the relay ----
    private fun serverLinks(c: Context): Map<String, String> {
        val links = LinkedHashMap<String, String>()
        try {
            val me = ChatIdentity.deviceId()
            for (g in ChatGroups.all(c)) {
                val sv = g.server ?: continue
                if (sv.mode != GroupRules.MODE_GLOBAL || ChatRemote.parseRelay(sv.relay) == null) continue
                if (g.members.none { it.id == me } || !ChatGroups.intact(c, g)) continue
                val hub = ChatHost.hubOf(c, g)
                if (hub == me || g.ownerId == me) { for (m in g.members) if (m.id != me && m.id !in links) links[m.id] = sv.relay }   // the host reaches every member, and the owner still hands out the group keys
                if (hub != me && hub !in links) links[hub] = sv.relay   // a member reaches the host
                if (hub != me && g.ownerId != me && g.ownerId !in links) links[g.ownerId] = sv.relay   // ... and the owner (keys)
            }
        } catch (e: Exception) { }
        return links
    }

    private fun serverRelayFor(c: Context, peer: String): String? = serverLinks(c)[peer]

    /** a server was changed, joined or deleted: waiting connections follow, and chats that are no longer allowed are closed */
    fun serverLinksChanged() { Thread { relayRefresh(); remoteChanged() }.start() }

    private fun relayRoom(a: String, b: String): String {
        val (x, y) = if (a <= b) Pair(a, b) else Pair(b, a)
        val secret = app?.let { ChatRelaySecret.get(it, if (a == ChatIdentity.deviceId()) b else a) } ?: ""
        val text = if (secret.isEmpty()) "moveit-relay-room-v1\n$x\n$y" else "moveit-relay-room-v2\n$x\n$y\n$secret"
        return java.security.MessageDigest.getInstance("SHA-256").digest(text.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }
    }

    /** connects to the relay over TLS, sends the first line and waits for the answer ("ok", "none", "err", or null when it closed). The caller owns the socket. [onSock] gets the socket at once (to be able to close it). */
    private fun relayOpen(host: String, port: Int, room: String, role: String, waitMs: Int, onSock: (Socket) -> Unit): Triple<Socket, BufferedInputStream, String?> {
        val raw = Socket()
        var ssl: javax.net.ssl.SSLSocket? = null
        try {
            raw.connect(InetSocketAddress(host, port), 8000)
            raw.tcpNoDelay = true; raw.keepAlive = true
            ssl = (javax.net.ssl.SSLSocketFactory.getDefault() as javax.net.ssl.SSLSocketFactory).createSocket(raw, host, port, true) as javax.net.ssl.SSLSocket
            onSock(ssl)
            ssl.soTimeout = 8000
            ssl.startHandshake()
            if (!javax.net.ssl.HttpsURLConnection.getDefaultHostnameVerifier().verify(host, ssl.session)) throw javax.net.ssl.SSLPeerUnverifiedException("host name")   // the certificate must be for this name
            val inp = BufferedInputStream(ssl.getInputStream())
            val os = ssl.getOutputStream()
            os.write((JSONObject().put("t", "relay").put("v", 1).put("room", room).put("role", role).toString() + "\n").toByteArray(Charsets.UTF_8)); os.flush()
            ssl.soTimeout = waitMs
            val line = try { readLine(inp, 256) } catch (e: java.net.SocketTimeoutException) { null }
            val word = try { if (line == null) null else JSONObject(line).optString("t") } catch (e: Exception) { null }
            return Triple(ssl, inp, word)
        } catch (e: Exception) { try { (ssl ?: raw).close() } catch (x: Exception) { }; throw e }
    }

    private class Standby(val addr: String) { @Volatile var stop = false; @Volatile var sock: Socket? = null }
    private val relayLock = Any()
    private val standby = HashMap<String, Standby>()

    /** starts or stops the waiting connections to match the settings: needs the chat to be running, remote access ON and a relay address. Called when any of that changes. */
    private fun relayRefresh() {
        val c = app ?: return
        synchronized(relayLock) {
            val want = HashMap<String, String>()
            if (server != null && ChatRemote.enabled(c)) {
                val addr = ChatRemote.relay(c)
                if (ChatRemote.parseRelay(addr) != null) ChatRemote.allowedPeers(c).take(8).forEach { want[it] = addr }
            }
            if (server != null) for ((p, a) in serverLinks(c).entries.take(50)) want[p] = a   // the server's relay wins: both ends must use the same one
            for (k in standby.keys.toList()) {
                val st = standby[k]!!
                if (want[k] != st.addr) { st.stop = true; try { st.sock?.close() } catch (e: Exception) { }; standby.remove(k) }
            }
            for ((peer, addr) in want) {
                if (standby.containsKey(peer)) continue
                val st = Standby(addr); standby[peer] = st
                Thread({ relayStandby(peer, addr, st) }, "moveit-chat-relay").start()
            }
        }
    }

    /** the network changed: a waiting connection may be dead without anybody noticing. Closing it makes its loop connect again. */
    private fun upnpRefresh() { val c = app ?: return; ChatUpnp.refresh(c, server != null) }

    private fun relayRestart() { synchronized(relayLock) { standby.values.forEach { try { it.sock?.close() } catch (e: Exception) { } } } }

    private fun relayStandby(peer: String, addr: String, st: Standby) {
        val rp = ChatRemote.parseRelay(addr) ?: return
        var backoff = 2000L
        while (!st.stop) {
            val t0 = System.currentTimeMillis(); var handed = false; var sock: Socket? = null
            try {
                val o = relayOpen(rp.first, rp.second, relayRoom(ChatIdentity.deviceId(), peer), "listen", 630_000) { st.sock = it }   // the relay lets a waiting device wait for 10 minutes, then it waits again
                sock = o.first
                if (o.third == "ok" && !st.stop && shakeRemote.tryAcquire(5, java.util.concurrent.TimeUnit.SECONDS)) { handed = true; st.sock = null; incoming(o.first, true, o.second, peer) }
            } catch (e: Exception) { }
            finally { if (!handed) try { sock?.close() } catch (e: Exception) { } }
            if (st.stop) break
            backoff = if (System.currentTimeMillis() - t0 > 30_000) 2000L else minOf(backoff * 2, 60_000L)   // a quick failure (relay down, a stranger in the room) waits longer each time
            try { var waited = 0L; while (waited < backoff && !st.stop) { Thread.sleep(500); waited += 500 } } catch (e: InterruptedException) { break }   // in small steps: switching remote access off ends the wait at once
        }
    }

    /** "Test relay": connects over TLS and asks for a room nobody listens in. A working relay answers "none". Nothing about any device is sent. Blocks: call it off the main thread. */
    fun testRelay(address: String): String {
        val p = ChatRemote.parseRelay(address) ?: return "That is not a valid address. Use relay.example.com:${ChatRemote.DEFAULT_RELAY_PORT}."
        return try {
            val room = ByteArray(32).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
            val o = relayOpen(p.first, p.second, room, "dial", 14_000) { }
            try { o.first.close() } catch (e: Exception) { }
            if (o.third == "none") "The relay answered correctly (secure connection ok). Both devices need the same relay address, remote access on, and each other allowed."
            else "Something answered, but it does not look like a Move It relay."
        } catch (e: javax.net.ssl.SSLException) { "The relay's certificate is not trusted, or does not match the name. Use a real certificate (for example from Let's Encrypt) and the name it was issued for."
        } catch (e: java.net.SocketTimeoutException) { "The relay did not answer in time."
        } catch (e: java.io.IOException) { "The relay could not be reached. Check the address, that it is running and that its port is open."
        } catch (e: Exception) { "The relay could not be used." }
    }

    // ---- connect: a RACE between the transports (Phase 11: fast start). The numbers and the order come from ChatTransportPolicy (pure; ChatTransportPolicy.cs is the Windows twin):
    // local addresses start at once, the remote address 300 ms later, the relay 250 ms after that (earlier when everything before it has already failed). The first FULLY AUTHENTICATED
    // session wins (the signed handshake in handshakeClient is unchanged: a socket that connects but cannot prove who it is never wins); the others are cancelled and closed.
    // Remote and relay are in the plan only when remote access is ON and this device is allowed (ChatRemote.allows); with it off there is no internet attempt of any kind.
    private val lastTransport = HashMap<String, ChatTransportKind>()   // which transport won last time, tried first next time. In memory only: nothing is written (a sealed copy comes with the per-conversation mode)

    // the mode of a conversation (Local / Global / Auto, sealed in ChatRemote). A mode is a preference, never a permission: Global and Auto use the internet only while it is armed and the device allowed.
    private fun modeFor(peer: String): ChatLinkMode = app?.let { ChatRemote.modeOf(it, peer) } ?: ChatLinkMode.Auto

    private fun connect(c: Context, peer: String, cancel: java.util.concurrent.atomic.AtomicBoolean? = null, goal: ChatConnectGoal = ChatConnectGoal.Any): Session {
        val dev = ChatDevices.get(c, peer)
        val devKey: String = if (dev != null && dev.approved) dev.publicKey else (ChatHost.serverPeerKey(c, peer) ?: throw IllegalStateException("This device is not paired."))
        val ips = ChatNet.order(ChatPeers.ips(c, peer)).filter { ChatPairNet.isPrivateIp(it) }   // addresses inside one of our networks first, wired before wireless
        val remoteTo = if (ChatRemote.allows(c, peer)) ChatRemote.parse(ChatRemote.endpoint(c, peer)) else null   // only when remote access is on AND this device was allowed
        val serverRelay = serverRelayFor(c, peer)
        val relayTo = if (serverRelay != null) ChatRemote.parseRelay(serverRelay) else if (ChatRemote.allows(c, peer)) ChatRemote.parseRelay(ChatRemote.relay(c)) else null   // the relay the person runs (Phase 9C), only when remote access is on AND this device was allowed
        check(ips.isNotEmpty() || remoteTo != null || relayTo != null) { "No address is known for this device yet. Use \"Set address\", or open Messages on the other device and send from there first." }
        val globalOk = ChatRemote.allows(c, peer) || serverRelay != null   // "armed": remote access on and the device allowed (or a server relay)
        val mode = if (serverRelay != null && !ChatRemote.allows(c, peer)) ChatLinkMode.Auto else when (goal) { ChatConnectGoal.GlobalOnly -> ChatLinkMode.Global; ChatConnectGoal.LocalOnly -> ChatLinkMode.Local; else -> modeFor(peer) }   // a group server's relay keeps its own rules: a Local mode of the direct chat does not switch it off
        val res = ChatTransportPolicy.resolve(mode, globalOk, globalOk, false)
        val last = (synchronized(lastTransport) { lastTransport[peer] } ?: ChatTransportKind.None).let { if (it == ChatTransportKind.None) ChatRemote.lastTransportOf(c, peer) else it }   // the sealed copy: the transport that worked last time starts first
        val plan = ChatTransportPolicy.planForGoal(goal, res, ips.isNotEmpty(), remoteTo != null, relayTo != null, last)
        check(plan.isNotEmpty()) {
            when (goal) {
                ChatConnectGoal.GlobalOnly -> if (!res.allowGlobal) "Global is off for this device. Turn it on first." else "No address or relay is saved for this device."
                ChatConnectGoal.LocalOnly -> "No local address is known for this device yet."
                else -> "Could not reach the device. Chat must be open on it, on the same network."
            }
        }
        val started = System.currentTimeMillis()
        val won = java.util.concurrent.atomic.AtomicBoolean(false)         // the first authenticated session sets it; later ones are closed
        val stopAll = java.util.concurrent.atomic.AtomicBoolean(false)     // the race is over (or the whole connect ran out of time)
        val abandoned = java.util.concurrent.atomic.AtomicBoolean(false)   // nobody waits for a result any more: a session that still arrives is closed at once
        val socks = java.util.concurrent.CopyOnWriteArrayList<Socket>()    // every socket of this race, so a loser can be interrupted
        val done = Array(plan.size) { java.util.concurrent.atomic.AtomicBoolean(false) }
        val results = java.util.concurrent.LinkedBlockingQueue<Pair<Session?, ChatTransportKind>>()
        val relayProblem = java.util.concurrent.atomic.AtomicReference("")
        val why = java.util.concurrent.atomic.AtomicReference<String?>(null)   // the readable reason of a handshake that failed (kept for the message when nothing wins)
        fun cancelled() = stopAll.get() || cancel?.get() == true
        for ((i, a) in plan.withIndex()) Thread({
            var out: Session? = null
            try {
                // the head start: wait for it, but not when everything before this attempt has already failed
                while (!cancelled() && System.currentTimeMillis() - started < a.startDelayMs && (0 until i).any { !done[it].get() }) Thread.sleep(15)
                var sock: Socket? = null; var viaRelay: BufferedInputStream? = null
                if (!cancelled()) when (a.kind) {
                    ChatTransportKind.Local -> {
                        val addrs = ips.mapNotNull { try { java.net.InetAddress.getByName(it) } catch (e: Exception) { null } }
                        val w = connectFirst(addrs, PORT, ChatTransportPolicy.LOCAL_CONNECT_MS, 100, ::cancelled)
                        if (w != null) { sock = w.first; ChatPeers.note(c, peer, w.second.hostAddress ?: "") }   // the address that worked is tried first next time
                    }
                    ChatTransportKind.Remote -> {
                        // the address typed for remote access (the handshake below still proves who it is). DNS and the connect share a 4 s budget.
                        val holder = java.util.concurrent.atomic.AtomicReference<Array<java.net.InetAddress>?>(null)
                        val dns = Thread({ try { holder.set(java.net.InetAddress.getAllByName(remoteTo!!.first)) } catch (e: Exception) { } }, "moveit-chat-dns").apply { isDaemon = true }
                        dns.start(); dns.join(ChatTransportPolicy.REMOTE_CONNECT_MS.toLong())
                        val addrs = holder.get()?.take(4) ?: emptyList()
                        val w = connectFirst(addrs, remoteTo!!.second, ChatTransportPolicy.REMOTE_CONNECT_MS, 250, ::cancelled)
                        if (w != null) sock = w.first
                    }
                    else -> {
                        // no direct way: through the relay. Both devices connect out to it; the handshake below still proves who it is.
                        try {
                            val o = relayOpen(relayTo!!.first, relayTo.second, relayRoom(ChatIdentity.deviceId(), peer), "dial", ChatTransportPolicy.RELAY_OVERALL_MS) { socks.add(it) }
                            if (o.third == "ok") { sock = o.first; viaRelay = o.second } else { try { o.first.close() } catch (x: Exception) { }; relayProblem.set("The device is not waiting on the relay (is chat open on it, with remote access and the same relay address?).") }
                        } catch (e: javax.net.ssl.SSLException) { relayProblem.set("The relay's certificate is not trusted.") } catch (e: Exception) { if (relayProblem.get().isEmpty()) relayProblem.set("The relay could not be reached.") }
                    }
                }
                if (sock != null) {
                    socks.add(sock)
                    if (cancelled()) { try { sock.close() } catch (x: Exception) { } }
                    else out = handshakeClient(peer, devKey, sock, viaRelay)   // a session counts only when it is fully authenticated (the connect time is capped by the caller)
                }
            } catch (e: IllegalStateException) { why.compareAndSet(null, e.message) } catch (e: Exception) { }
            if (out != null && !won.compareAndSet(false, true)) { out.close(); out = null }   // another transport was first: this session is closed, its keys zeroed
            done[i].set(true)
            results.put(Pair(out, a.kind))
            if (out != null && abandoned.get()) out.close()   // nobody is waiting any more
        }, "moveit-chat-dial").apply { isDaemon = true }.start()
        var win: Pair<Session?, ChatTransportKind>? = null
        var got = 0
        val capAt = started + ChatTransportPolicy.CONNECT_CAP_MS   // the whole connect is capped
        while (got < plan.size && win == null) {
            val left = capAt - System.currentTimeMillis()
            if (left <= 0 || cancel?.get() == true) break
            val r = results.poll(minOf(left, 200L), java.util.concurrent.TimeUnit.MILLISECONDS) ?: continue
            got++
            if (r.first != null) win = r
        }
        stopAll.set(true)   // the losers stop
        val winner = win?.first
        if (winner != null) {
            for (x in socks) if (x !== winner.sock) try { x.close() } catch (e: Exception) { }
            synchronized(lastTransport) { lastTransport[peer] = win!!.second }
            return winner
        }
        won.set(true); abandoned.set(true)   // nobody can win any more: a session that arrives late is closed
        for (x in socks) try { x.close() } catch (e: Exception) { }
        while (true) { val r = results.poll() ?: break; r.first?.close() }
        why.get()?.let { throw IllegalStateException(it) }
        if (goal == ChatConnectGoal.GlobalOnly) throw IllegalStateException("Could not reach the device over Global." + (if (relayProblem.get().isNotEmpty()) " ${relayProblem.get()}" else ""))
        if (goal == ChatConnectGoal.LocalOnly) throw IllegalStateException("Could not reach the device on the local network.")
        throw IllegalStateException("Could not reach the device. Chat must be open on it, on the same network" + (if (remoteTo != null && res.allowGlobal) ", or at its remote address" else "") + (if (relayTo != null && res.allowGlobal) ", or through the relay. ${relayProblem.get()}" else "."))
    }

    // connects to the first address that answers (the others are cancelled and closed). [staggerMs] between the starts, [timeoutMs] for each. null = none answered (or cancelled).
    private fun connectFirst(addrs: List<java.net.InetAddress>, port: Int, timeoutMs: Int, staggerMs: Int, cancelled: () -> Boolean): Pair<Socket, java.net.InetAddress>? {
        if (addrs.isEmpty()) return null
        val q = java.util.concurrent.LinkedBlockingQueue<Pair<Socket?, java.net.InetAddress>>()
        val won = java.util.concurrent.atomic.AtomicBoolean(false)
        val abandoned = java.util.concurrent.atomic.AtomicBoolean(false)
        val mine = java.util.concurrent.CopyOnWriteArrayList<Socket>()
        addrs.forEachIndexed { i, ia ->
            Thread({
                val s = Socket(); mine.add(s)
                var ok: Socket? = null
                try {
                    if (i > 0) Thread.sleep(i * staggerMs.toLong())
                    if (!won.get() && !cancelled()) { s.connect(InetSocketAddress(ia, port), timeoutMs); if (won.compareAndSet(false, true)) ok = s }
                } catch (e: Exception) { }
                if (ok == null) try { s.close() } catch (e: Exception) { }
                q.put(Pair(ok, ia))
                if (ok != null && abandoned.get()) try { ok.close() } catch (e: Exception) { }
            }, "moveit-chat-dial-ip").apply { isDaemon = true }.start()
        }
        var win: Pair<Socket?, java.net.InetAddress>? = null
        var n = 0
        while (n < addrs.size && win == null && !cancelled()) {
            val r = q.poll(100, java.util.concurrent.TimeUnit.MILLISECONDS) ?: continue
            n++
            if (r.first != null) win = r
        }
        val sock = win?.first
        if (sock == null) {
            won.set(true); abandoned.set(true)
            for (x in mine) try { x.close() } catch (e: Exception) { }
            while (true) { val r = q.poll() ?: break; r.first?.close() }
            return null
        }
        for (x in mine) if (x !== sock) try { x.close() } catch (e: Exception) { }
        return Pair(sock, win!!.second)
    }

    // the client side of the signed handshake (unchanged from before the race): hello, check the proof of the device, auth, keys, the "ready" frame. Throws unless the session is fully authenticated.
    private fun handshakeClient(peer: String, devKey: String, sock: Socket, viaRelay: BufferedInputStream?): Session {
        try {
            sock.soTimeout = 10_000
            val inp = viaRelay ?: BufferedInputStream(sock.getInputStream())
            val s = Session(peer, sock, inp, viaRelay != null)
            val me = ChatIdentity.deviceId()
            val n1 = nonce()
            val eph = ChatCrypto.Eph()
            val ec = eph.publicText
            s.writePlain(JSONObject().put("t", "hello").put("v", ChatCrypto.VERSION).put("id", me).put("nonce", n1).put("eph", ec))
            val r = JSONObject(readLine(inp, 1024) ?: throw IOException("closed"))
            val n2 = r.getString("nonce"); val es = r.getString("eph")
            if (r.getString("t") != "hello" || r.getInt("v") != ChatCrypto.VERSION || r.getString("id") != peer || n2.isEmpty() || n2.length > 64 || es.isEmpty() || es.length > 200 ||
                !ChatIdentity.verify(ChatIdentity.unb64(devKey), srvBytes(me, n1, n2, ec, es), ChatIdentity.unb64(r.getString("sig"))))
                throw IllegalStateException("That device could not prove who it is, or it uses an older chat version. Nothing was sent.")
            s.writePlain(JSONObject().put("t", "auth").put("sig", ChatIdentity.b64(ChatIdentity.sign(cliBytes(peer, n1, n2, ec, es)))))
            val (c2s, s2c) = ChatCrypto.deriveKeys(eph.agree(es), me, peer, n1, n2, ec, es)
            val ch = ChatCrypto.Channel(c2s, s2c, client = true)
            try {
                val ready = readLine(inp, 1024)
                val readyJson = if (ready == null) null else JSONObject(String(ch.open(ready), Charsets.UTF_8))   // fails unless both sides derived the same keys
                if (readyJson == null || readyJson.getString("t") != "ready") throw IllegalStateException("The device did not accept the connection.")
                s.peerCaps = parseCaps(readyJson.optJSONArray("caps"))   // an older device sends none: then it is known to have none
                s.ch = ch
            } catch (e: Exception) { ch.wipe(); throw e }   // the handshake failed after the keys existed: they are zeroed, not left behind (Phase 10A+)
            sock.soTimeout = 0
            return s
        } catch (e: java.security.GeneralSecurityException) { try { sock.close() } catch (x: Exception) { }; throw IllegalStateException("The secure connection could not be set up.")
        } catch (e: Exception) { try { sock.close() } catch (x: Exception) { }; throw e }
    }

    private fun register(s: Session, incoming: Boolean) = synchronized(sessions) { registerLocked(s, incoming) }

    // one session per device. If both devices connect at the same moment, the connection started by the device with the SMALLER ID is kept (both sides decide the same).
    private fun registerLocked(s: Session, incoming: Boolean): Boolean {
        if (sessions.size >= MAX_SESSIONS && !sessions.containsKey(s.peer)) return false
        val old = sessions[s.peer]
        if (old != null) {
            // the same device connects again although we still hold its earlier connection (it restarted or changed network): the new one wins
            val reconnect = old.accepted && System.currentTimeMillis() - old.started > 10_000
            if (!incoming || (!reconnect && s.peer >= ChatIdentity.deviceId())) return false
            old.close(); s.accepted = true; sessions[s.peer] = s; return true
        }
        s.accepted = incoming; sessions[s.peer] = s; return true
    }

    private fun session(c: Context, peer: String, cancel: java.util.concurrent.atomic.AtomicBoolean? = null): Session {
        synchronized(sessions) { sessions[peer]?.let { return it } }
        val announce = firstTry(peer)   // the first try after a drop shows "Connecting..."; the quiet retries after it do not make the label flap
        dial(peer, 1); if (announce) onPresence?.invoke(peer)
        val n = try { connect(c, peer, cancel) } catch (e: Exception) { dial(peer, -1); if (announce) onPresence?.invoke(peer); throw e }
        dial(peer, -1)
        val ok = synchronized(sessions) { registerLocked(n, false) }
        if (!ok) {
            n.close()
            synchronized(sessions) { sessions[peer]?.let { return it } }
            throw IllegalStateException("The connection changed. Try again.")
        }
        try { n.write(JSONObject().put("t", "caps").put("f", JSONArray(CAPS))) } catch (e: Exception) { }   // tells the device that accepted us what this version understands (the first frame we send)
        Thread({ loop(n) }, "moveit-chat-conn").start()
        Thread({ ChatHost.sendNotes(c, peer) }, "moveit-chat-host").start()   // who the host is, when it is not the owner
        noteKind(c, peer, n.kind)   // Local <-> Global: a note in the conversation (local only) and the transport that won is remembered (sealed)
        onChange?.invoke(peer); onPresence?.invoke(peer)
        Thread({ flushPeer(c, peer, true) }, "moveit-chat-flush-now").start()   // the session is ready: what waits for this device goes out NOW, not at the next tick (a flush already running for it makes this one do nothing)
        return n
    }

    private fun parseCaps(a: JSONArray?): Set<String> {
        val out = HashSet<String>()
        if (a != null) for (i in 0 until minOf(a.length(), 16)) { val x = a.optString(i); if (x.isNotEmpty() && x.length <= 16) out.add(x) }
        return out
    }

    /** does the other device understand [cap]? For a connection that WE opened this is known at once; for one the device opened its "caps" frame is its first frame (waits up to 2 seconds). Background thread only. */
    private fun peerHas(s: Session, cap: String): Boolean {
        var i = 0
        while (i < 20 && s.peerCaps == null && !s.dead) { try { Thread.sleep(100) } catch (e: InterruptedException) { break }; i++ }
        return s.peerCaps?.contains(cap) == true
    }

    /** the own profile changed: every connected device that understands it gets it now (the others get it when they connect) */
    fun sendProfileToAll() {
        val c = app ?: return
        val list = synchronized(sessions) { sessions.values.toList() }
        for (x in list) Thread({ try { if (peerHas(x, "prof1")) x.write(ChatProfiles.frame(c)) } catch (e: Exception) { } }, "moveit-chat-prof").start()
    }

    /** the frames a device may send when it is NOT paired here but belongs to the same server (group messages and host notes). Everything else on such a connection is dropped. */
    private val SERVER_PEER_FRAMES = setOf("caps", "ping", "pong", "gmsg", "gvmsg", "gtmsg", "gack", "grcpt", "hnote", "gstate")

    private fun loop(s: Session) {
        val c = app
        val full = c != null && paired(c, s.peer)   // false: a device of a server that is not paired here
        var count = 0; var clipCount = 0; var window = System.currentTimeMillis()
        Thread({ keepalive(s) }, "moveit-chat-ping").start()
        Thread({ try { if (c != null) ChatRelaySecret.toSend(c, s.peer)?.let { s.write(JSONObject().put("t", "rkey").put("k", it)) } } catch (e: Exception) { } }, "moveit-chat-room").start()
        Thread({ try { if (c != null && peerHas(s, "prof1")) s.write(ChatProfiles.frame(c)) } catch (e: Exception) { } }, "moveit-chat-prof").start()   // who we are: name, photo and kind (Phase 6b), only to a device that understands it
        try {
            while (c != null) {
                val raw = readLine(s.inp, MAX_LINE) ?: break
                val line = String(s.ch!!.open(raw), Charsets.UTF_8)   // a frame that is not authentic or not the next one throws: the session ends
                val now = System.currentTimeMillis()
                s.lastRx = now
                if (now - window > 10_000) { window = now; count = 0; clipCount = 0 }
                val r = JSONObject(line)
                val t0 = r.optString("t")
                if (!full && t0 !in SERVER_PEER_FRAMES) continue
                if (t0 == "clip" || t0 == "clipok" || t0 == "clipno") { if (++clipCount > 160) break; handleClip(c!!, s, r); continue }   // a picture is up to 107 frames: its own limit, so it never trips the normal flood limit
                ChatFilePanel.listen()
                val file = ChatFileTransfer.handle(s.peer, r, ChatMode.filesRoot(c!!), s.link == "remote" && !ChatRemote.filesAllowed(c))
                if (file?.free != true && ++count > 40) break   // flooding closes the session
                if (file != null) {
                    file.reply?.let { s.write(it) }
                    file.finish?.let { done -> Thread({ try { s.write(done()) } catch (e: Exception) { } }, "moveit-chat-verify").start() }
                    continue
                }
                val t = r.optString("t")
                if (t == "msg" || t == "tmsg") {
                    val id = r.optString("id"); val text = r.optString("text")
                    if (id.isNotEmpty() && id.length <= 64 && text.isNotBlank() && text.length <= MAX_TEXT) {   // invalid: ignored
                        val isNew = ChatStore.addIncoming(c, s.peer, ChatMsg(id, false, r.optLong("ts"), r.optLong("seq"), text, "received", r.optLong("ttl").coerceIn(0, 604_800)))
                        s.write(JSONObject().put("t", "ack").put("id", id))   // the ack is sent again for a repeat, so the sender can stop retrying
                        if (isNew) { onChange?.invoke(s.peer); ChatService.messageNote(c, s.peer) }
                    }
                } else if (t == "rkey") {
                    ChatRelaySecret.accept(c, s.peer, r.optString("k"))?.let { (proof, changed) ->
                        s.write(JSONObject().put("t", "rkok").put("h", proof))
                        if (changed) relayRestart()   // wait in the new room
                    }
                } else if (t == "rkok") {
                    if (ChatRelaySecret.confirm(c, s.peer, r.optString("h"))) relayRestart()
                } else if (t == "prof") {
                    // the other device's name, photo and kind (Phase 6b). It comes over this authenticated connection, so it is that device and nobody else. ChatProfiles checks and limits everything.
                    if (ChatProfiles.acceptPeer(c!!, s.peer, r.optString("name"), r.optString("kind"), r.optString("photo"), r.optLong("ver", -1))) onChange?.invoke(s.peer)
                } else if (t == "caps") {
                    if (s.peerCaps == null) s.peerCaps = parseCaps(r.optJSONArray("f"))   // only the first one counts
                } else if (t == "vmsg") {
                    // one-view message (Phase 8B): stored like a message but the text is shown only when the person opens it, once (ChatStore.consume). An older version ignores this frame: it is never shown as a normal message.
                    val id = r.optString("id"); val text = r.optString("text")
                    if (r.optLong("ts", -1) >= 0 && r.optLong("seq", -1) >= 0 && id.isNotEmpty() && id.length <= 64 && text.isNotBlank() && text.length <= MAX_TEXT) {
                        val isNew = ChatStore.addIncoming(c, s.peer, ChatMsg(id, false, r.optLong("ts"), r.optLong("seq"), text, "received", 0, 0, 1))
                        s.write(JSONObject().put("t", "ack").put("id", id))
                        if (isNew) { onChange?.invoke(s.peer); ChatService.messageNote(c, s.peer) }   // the notification never holds the text
                    }
                } else if (t == "vseen") {
                    // the other device opened a one-view message of ours. It comes over this authenticated connection, so it is that device and nobody else.
                    val id = r.optString("id")
                    if (id.isNotEmpty() && id.length <= 64) {
                        if (ChatStore.openedBySender(c, s.peer, id)) onChange?.invoke(s.peer)
                        s.write(JSONObject().put("t", "vack").put("id", id))   // also for a repeat, so the other device can stop telling us
                    }
                } else if (t == "vack") {
                    val id = r.optString("id")
                    if (id.isNotEmpty() && id.length <= 64) ChatStore.seenConfirmed(c, s.peer, id)
                } else if (t == "gmsg") {
                    onGroupMsg(c, s, r, false)
                } else if (t == "gvmsg") {
                    onGroupMsg(c, s, r, true)   // a one-view message in a group (Phase 8C)
                } else if (t == "gtmsg") {
                    onGroupMsg(c, s, r, false, true)   // a disappearing message in a group (Phase 8D)
                } else if (t == "gkey") {
                    onGroupKey(c, s, r)
                } else if (t == "gkack") {
                    onGroupKeyAck(c, s, r)
                } else if (t == "grcpt") {
                    onGroupReceipt(c, s, r)
                } else if (t == "gack") {
                    onGroupAck(c, s, r)
                } else if (t == "gstate") {
                    ChatGroupPush.receive(c!!, r)
                } else if (t == "hnote") {
                    ChatHost.receive(c!!, s.peer, r)
                } else if (t == "ping") {
                    s.write(JSONObject().put("t", "pong"))
                } else if (t == "ack") {
                    val id = r.optString("id")
                    if (id.isNotEmpty()) { untrack(id); ChatStore.setStatus(c, s.peer, id, "delivered"); onChange?.invoke(s.peer) }
                }
            }
        } catch (e: Exception) {
        } finally {
            orphan(s)   // what was written to this session and never confirmed is sent again at once on the next one
            synchronized(sessions) { if (sessions[s.peer] === s) sessions.remove(s.peer) }
            s.close()
            if (synchronized(sessions) { !sessions.containsKey(s.peer) }) ChatFileTransfer.interrupted(s.peer)
            onChange?.invoke(s.peer); onPresence?.invoke(s.peer)
        }
    }

    // ---- clipboard items (Phase 5). Only from an authenticated, paired device that said clip1; every frame goes through the session channel (never plain).
    private const val OLD_CLIP_TEXT = "That device runs an older Move It that cannot receive clipboard items. Update Move It on it, then try again. Nothing was sent."
    private val clipWait = java.util.concurrent.ConcurrentHashMap<String, java.util.concurrent.LinkedBlockingQueue<String>>()

    private fun clipReason(code: String) = when (code) {
        "size" -> "The other device refused it: too big."
        "type" -> "The other device refused it: not a valid text or picture."
        "order" -> "The transfer got out of order. Try again."
        "off" -> "The other device does not accept clipboard items right now."
        else -> "The other device refused it."
    }

    private fun handleClip(c: Context, s: Session, r: JSONObject) {
        val id = r.optString("id")
        if (id.isEmpty() || id.length > 64) return
        if (ChatDevices.get(c, s.peer)?.approved != true || s.peerCaps?.contains(ClipWire.CAP) != true) return   // never from a peer that did not say clip1: ignored, not answered
        when (r.optString("t")) {
            "clipok" -> { clipWait[s.peer + "/" + id]?.offer(""); return }
            "clipno" -> { clipWait[s.peer + "/" + id]?.offer(r.optString("r", "x").ifEmpty { "x" }); return }
        }
        val k = r.optString("k")
        if ((k == "png" || k == "jpg") && s.link == "remote" && !ChatRemote.filesAllowed(c)) { s.write(JSONObject().put("t", "clipno").put("id", id).put("r", "off")); return }
        val (why, done) = s.clip.accept(s.peer, r)
        if (why != null) { s.write(JSONObject().put("t", "clipno").put("id", id).put("r", why)); return }
        if (done == null) return
        s.write(JSONObject().put("t", "clipok").put("id", id))
        try { ClipInbox.arrived(c, done) } catch (e: Exception) { }
    }

    /** paired devices connected right now that understand clip1: (id, name) */
    fun clipTargets(c: Context): List<Pair<String, String>> {
        val live = synchronized(sessions) { sessions.values.toList() }
        return live.filter { !it.dead && it.peerCaps?.contains(ClipWire.CAP) == true }.mapNotNull { x -> ChatDevices.get(c, x.peer)?.takeIf { it.approved }?.let { Pair(x.peer, ChatProfiles.nameOf(it)) } }
    }

    /** Call from a background thread. null = the other device confirmed it, otherwise a readable reason. Never sent to a device that did not say clip1. */
    fun sendClip(c: Context, peer: String, kind: String, data: ByteArray): String? {
        app = c.applicationContext
        val dev = ChatDevices.get(c, peer)
        if (dev == null || !dev.approved) return "This device is not paired."
        val id = java.util.UUID.randomUUID().toString().replace("-", "")
        val (frames, why) = ClipWire.frames(id, kind, data)
        if (frames == null) return why
        val key = "$peer/$id"; val q = java.util.concurrent.LinkedBlockingQueue<String>(1)
        clipWait[key] = q
        return try {
            val s = session(c, peer)
            if (!peerHas(s, ClipWire.CAP)) return OLD_CLIP_TEXT
            if (kind != "text" && s.link == "remote" && !ChatRemote.filesAllowed(c)) return "Pictures are not sent over remote access. Turn on files over remote access, or use the same network. Nothing was sent."
            for (f in frames) s.write(f)
            val res = q.poll(15, java.util.concurrent.TimeUnit.SECONDS) ?: return "The device did not confirm in time."
            if (res.isEmpty()) null else clipReason(res)
        } catch (e: Exception) {
            if (e is IllegalStateException) e.message ?: "Could not send." else if (e is java.net.SocketTimeoutException) "The device did not answer in time." else "The connection broke. Try again."
        } finally { clipWait.remove(key) }
    }

    // ---- group messages (Phase 3, part 2B). Topology: every member is paired with the OWNER only (that is how it joined), so a member sends to the owner and the owner
    // forwards to the other members. Each message carries the SENDER's signature (made with its device key) over the group, the message and its time: the owner can
    // delay or drop a message, but it cannot change it or write one in somebody else's name. A receiver accepts a message only if: the group is intact and it is a member,
    // the sender is a member who may send messages (the owner's signed state it holds), the signature matches the sender's key from that state, and the connection
    // it came on is the sender itself or (for a member) the group owner. A removed member's later messages fail the member check as soon as the new state arrives.
    // Phase 4: the text of a group message is encrypted with the group key (ChatGroupKeys.kt) and the sender signs the ciphertext, on top of the encrypted connection. The OWNER's
    // device hands messages on and, being a member of the group, holds the key and can read them; a device outside the group cannot. "Delivered" only means the next device confirmed it.
    // The sender signs the CIPHERTEXT (and the key version), so the owner, which forwards messages, can neither change nor invent one. The tag differs from the old plain-text format.
    private fun gBytes(g: String, from: String, id: String, ts: Long, seq: Long, ep: Int, ct: String) =
        "moveit-gmsg-v2\n$g\n$from\n$id\n$ts\n$seq\n$ep\n$ct".toByteArray(Charsets.UTF_8)

    private fun paired(c: Context, id: String): Boolean = ChatDevices.get(c, id)?.approved == true

    /** a device group messages can go to: a paired one, or one of the same server that may host together with this device (ChatHost.serverPeerKey) */
    private fun reachable(c: Context, id: String): Boolean = paired(c, id) || ChatHost.serverPeerKey(c, id) != null

    /** sends one frame to [peer], connecting first when needed. false = it could not be sent. Not for the main thread. */
    fun sendFrameTo(c: Context, peer: String, o: JSONObject): Boolean = try {
        app = c.applicationContext
        session(c, peer).write(o); true
    } catch (e: Exception) { false }

    /** the devices that have a live, authenticated connection to this one right now */
    fun connectedPeers(): List<String> = synchronized(sessions) { sessions.keys.toList() }

    private fun friendly(e: Exception): String =
        if (e is IllegalStateException) e.message ?: "Could not send." else if (e is java.net.SocketTimeoutException) "The device did not answer in time." else "The connection broke. Try again."

    /** Call from a background thread. null = handed on (or nothing was needed), otherwise the first readable reason; what failed is sent again by itself. */
    fun sendGroupText(c: Context, gid: String, text: String): String? = sendGroupMessage(c, gid, text).error

    /**
     * Call from a background thread. A normal group message, with the timer chosen for the group (ChatGroupStore.timer, kept inside the group's policy). stored = false: nothing was stored or sent
     * (the person keeps the text). With a timer the first device it goes to must be connected and understand it; the owner checks that again for every member (an older version is never sent a message it would keep).
     */
    fun sendGroupMessage(c: Context, gid: String, text: String): OneViewSend {
        app = c.applicationContext
        val t = text.trim()
        if (t.isEmpty()) return OneViewSend(false, "Write a message first.")
        if (t.length > MAX_TEXT) return OneViewSend(false, "That message is too long (limit $MAX_TEXT characters).")
        val g = ChatGroups.get(c, gid); val me = ChatIdentity.deviceId()
        if (g == null || !ChatGroups.intact(c, g) || GroupRules.find(g, me) == null) return OneViewSend(false, "This group is missing or locked.")
        if (!GroupRules.can(g, me, GroupAction.SEND_MESSAGE)) return OneViewSend(false, "You are not allowed to send messages in this group.")
        val hub = ChatHost.hubOf(c, g)
        val to = if (me == hub) g.members.filter { it.id != me && reachable(c, it.id) }.map { it.id } else if (reachable(c, hub)) listOf(hub) else emptyList()
        if (to.isEmpty()) return OneViewSend(false, if (me == hub) "No other device of this group is paired here yet." else "This phone is not paired with the host of the group.")
        val ttl = GroupTtl.effective(g.ttlMask, ChatGroupStore.timer(c, gid))   // a timer the group no longer allows is replaced by the nearest allowed one
        if (ttl > 0 && me != hub) {
            try {
                if (!peerHas(session(c, hub), "gtl1")) return OneViewSend(false, OLD_TIMER_TEXT)
            } catch (e: Exception) {
                return OneViewSend(false, friendly(e) + " A message that disappears needs a live connection, so nothing was stored or sent.")
            }
        }
        val now = System.currentTimeMillis()
        val idBytes = ByteArray(12).also { SecureRandom().nextBytes(it) }
        val id = ChatIdentity.b64(idBytes); val seq = ChatGroupStore.nextSeq(c, gid, me)
        val cid = if (ttl > 0) "tl$ttl:$id" else id   // the timer is part of what is signed and encrypted
        val enc = ChatGroupKeys.encrypt(c, g, me, cid, now, seq, t)
        if (enc.error != null) return OneViewSend(false, enc.error)   // without the group key nothing is saved and nothing is sent: there is no plain-text group message
        val m = GMsg(id, me, true, now, now, seq, t, ChatIdentity.b64(ChatIdentity.sign(gBytes(gid, me, cid, now, seq, enc.epoch, enc.ct))), to, emptyList(), ep = enc.epoch, ct = enc.ct,
            ttl = ttl, exp = if (ttl > 0) now + 86_400_000 + ttl * 1000 else 0L)   // exp: the latest it can last; it moves up when everybody has it
        ChatGroupStore.add(c, gid, m)
        onChange?.invoke("g:$gid")
        return OneViewSend(true, deliverAll(c, gid, m))
    }

    /**
     * Call from a background thread. A one-view message to a group (Phase 8C). stored = false: nothing was stored or sent (the person keeps the text). The first device it goes to must be
     * connected and must understand it; the owner checks that again for every member it passes the message to (an older version is never sent it). The sender is not told who opened it.
     */
    fun sendGroupOneView(c: Context, gid: String, text: String): OneViewSend {
        app = c.applicationContext
        val t = text.trim()
        if (t.isEmpty()) return OneViewSend(false, "Write a message first.")
        if (t.length > MAX_TEXT) return OneViewSend(false, "That message is too long (limit $MAX_TEXT characters).")
        val g = ChatGroups.get(c, gid); val me = ChatIdentity.deviceId()
        if (g == null || !ChatGroups.intact(c, g) || GroupRules.find(g, me) == null) return OneViewSend(false, "This group is missing or locked.")
        if (!GroupRules.can(g, me, GroupAction.SEND_MESSAGE)) return OneViewSend(false, "You are not allowed to send messages in this group.")
        val hub = ChatHost.hubOf(c, g)
        val to = if (me == hub) g.members.filter { it.id != me && reachable(c, it.id) }.map { it.id } else if (reachable(c, hub)) listOf(hub) else emptyList()
        if (to.isEmpty()) return OneViewSend(false, if (me == hub) "No other device of this group is paired here yet." else "This phone is not paired with the host of the group.")
        if (me != hub) {
            try {
                if (!peerHas(session(c, hub), "gov1")) return OneViewSend(false, OLD_VERSION_TEXT)
            } catch (e: Exception) {
                return OneViewSend(false, friendly(e) + " A one-view message needs a live connection, so nothing was stored or sent.")
            }
        }
        val now = System.currentTimeMillis()
        val idBytes = ByteArray(12).also { SecureRandom().nextBytes(it) }
        val id = ChatIdentity.b64(idBytes); val seq = ChatGroupStore.nextSeq(c, gid, me)
        val cid = "ov:$id"
        val enc = ChatGroupKeys.encrypt(c, g, me, cid, now, seq, t)
        if (enc.error != null) return OneViewSend(false, enc.error)
        val m = GMsg(id, me, true, now, now, seq, t, ChatIdentity.b64(ChatIdentity.sign(gBytes(gid, me, cid, now, seq, enc.epoch, enc.ct))), to, emptyList(), ep = enc.epoch, ct = enc.ct, view = 1)
        ChatGroupStore.add(c, gid, m)
        onChange?.invoke("g:$gid")
        return OneViewSend(true, deliverAll(c, gid, m))
    }

    /** Call from a background thread. Hands a message to every device in [to] that has not confirmed it: the same message ID, so a repeat is harmless. */
    fun retryGroup(c: Context, gid: String, id: String): String? {
        app = c.applicationContext
        val m = ChatGroupStore.find(c, gid, ChatIdentity.deviceId(), id) ?: return null
        return deliverAll(c, gid, m)
    }

    private fun deliverAll(c: Context, gid: String, m: GMsg): String? {
        var first: String? = null
        for (r in m.to.filter { !m.acked.contains(it) }) { val e = deliverGroup(c, gid, m, r); if (first == null) first = e }
        return first
    }

    private fun deliverGroup(c: Context, gid: String, m: GMsg, peer: String): String? {
        return try {
            if (m.ep < 1 || m.ct.isEmpty()) return null   // saved before group encryption existed: it is never sent in plain text
            val s = session(c, peer)
            if (m.view != 0 && !peerHas(s, "gov1")) return OLD_VERSION_TEXT   // an older version would never show it: it is not sent
            if (m.view == 0 && m.ttl > 0 && !peerHas(s, "gtl1")) return OLD_TIMER_TEXT   // an older version would keep it: it is not sent
            if (m.view == 0 && m.ttl > 0) {
                s.write(JSONObject().put("t", "gtmsg").put("v", GROUP_MSG_VERSION).put("g", gid).put("from", m.from).put("id", m.id).put("seq", m.seq).put("ts", m.ts).put("ep", m.ep).put("ct", m.ct).put("sig", m.sig).put("ttl", m.ttl))
                return null
            }
            s.write(JSONObject().put("t", if (m.view != 0) "gvmsg" else "gmsg").put("v", GROUP_MSG_VERSION).put("g", gid).put("from", m.from).put("id", m.id).put("seq", m.seq).put("ts", m.ts).put("ep", m.ep).put("ct", m.ct).put("sig", m.sig))
            null
        } catch (e: Exception) { friendly(e) }
    }

    private fun onGroupMsg(c: Context, s: Session, r: JSONObject, isOv: Boolean, isTl: Boolean = false) {
        val ttl = if (isTl) r.optLong("ttl", -1) else 0L
        if (isTl && (ttl <= 0 || !GroupTtl.known(ttl))) return
        // group message format 2: the text is ENCRYPTED with the group key ("ct") and the sender signs the ciphertext. A frame without "ct" (the older plain-text
        // format) or with another version is refused: there is no downgrade and no plain-text group message.
        val gid = r.optString("g"); val from = r.optString("from"); val id = r.optString("id"); val ct = r.optString("ct"); val sig = r.optString("sig")
        val ts = r.optLong("ts", -1); val seq = r.optLong("seq", -1); val ep = r.optLong("ep", -1)
        if (r.optInt("v", -1) != GROUP_MSG_VERSION || ep < 1 || ep > 1_000_000 || ts < 0 || seq < 0
            || gid.isEmpty() || gid.length > 64 || from.isEmpty() || from.length > 64 || id.isEmpty() || id.length > 64 || ct.isEmpty() || ct.length > MAX_CT || sig.isEmpty() || sig.length > 200) return
        val g = ChatGroups.get(c, gid) ?: return
        val me = ChatIdentity.deviceId()
        if (!ChatGroups.intact(c, g) || from == me || GroupRules.find(g, me) == null) return
        val sm = GroupRules.find(g, from) ?: return
        if (!GroupRules.can(g, from, GroupAction.SEND_MESSAGE)) return
        val hub = ChatHost.hubOf(c, g)
        if (!(s.peer == from || (hub != me && s.peer == hub) || ChatFailover.rank(g, s.peer) >= 0)) return   // only the sender itself, or the host forwarding to a member (or the admin / an administrator passing it on to the host)
        val cid = if (isOv) "ov:$id" else if (isTl) "tl$ttl:$id" else id   // a one-view message is signed and encrypted under its own tag: it can never become a normal message (or the other way round)
        if (!ChatIdentity.verify(ChatIdentity.unb64(sm.publicKey), gBytes(gid, from, cid, ts, seq, ep.toInt(), ct), ChatIdentity.unb64(sig))) return
        if (isOv && System.currentTimeMillis() - ts > 8L * 86_400_000) return   // older than the longest life of a one-view message: never stored again
        val known = ChatGroupStore.find(c, gid, from, id)
        val text: String
        if (known != null) text = known.text   // a repeat: acknowledged again, not decrypted again
        else {
            // no key for that key version here (yet): NOT acknowledged, so the next device hands it over again later. Not authentic: dropped.
            val (res, t) = ChatGroupKeys.open(c, gid, ep.toInt(), from, cid, ts, seq, ct)
            if (res != GroupOpen.OK || t.isBlank() || t.length > MAX_TEXT) return
            text = t
        }
        val to = if (me == hub) g.members.filter { it.id != me && it.id != from && reachable(c, it.id) }.map { it.id }
            else if (s.peer == from && hub != from && ChatFailover.rank(g, me) >= 0 && reachable(c, hub)) listOf(hub)   // a device that still sends to the old host: it is passed on to the real one
            else emptyList()
        val arrived = System.currentTimeMillis()
        val eff = if (isOv) 0L else GroupTtl.effective(g.ttlMask, ttl)   // the group's policy is applied HERE: a sender cannot keep a message longer than the group allows
        val isNew = ChatGroupStore.add(c, gid, GMsg(id, from, false, ts, arrived, seq, text, sig, to, emptyList(), ep = ep.toInt(), ct = ct, view = if (isOv) 1 else 0, ttl = ttl, exp = if (eff > 0) arrived + eff * 1000 else 0L))
        s.write(JSONObject().put("t", "gack").put("g", gid).put("from", from).put("id", id))   // sent again for a repeat, so the sender can stop resending
        if (hub != me && s.peer == hub && from != hub)   // a member got a forwarded message: a signed receipt for its sender, through the host
            s.write(JSONObject().put("t", "grcpt").put("g", gid).put("from", from).put("id", id).put("by", me).put("sig", ChatIdentity.b64(ChatIdentity.sign(grBytes(gid, from, id, me)))))
        if (isNew) {
            onChange?.invoke("g:$gid"); ChatService.messageNote(c, "g:$gid")
            if (to.isNotEmpty()) Thread({ ChatGroupStore.find(c, gid, from, id)?.let { deliverAll(c, gid, it) } }, "moveit-chat-relay").start()   // the owner passes it on (never back to the sender)
        }
    }

    // a group key from the OWNER of the group, on the owner's own authenticated, encrypted connection. Nothing else can set a key.
    private fun onGroupKey(c: Context, s: Session, r: JSONObject) {
        val gid = r.optString("g"); val key = r.optString("key"); val ep = r.optLong("ep", -1)
        if (gid.isEmpty() || gid.length > 64 || key.isEmpty() || key.length > 100 || ep < 1 || ep > 1_000_000) return
        val g = ChatGroups.get(c, gid) ?: return
        val me = ChatIdentity.deviceId()
        if (!ChatGroups.intact(c, g) || g.ownerId == me || s.peer != g.ownerId || GroupRules.find(g, me) == null) return
        val kb = try { ChatIdentity.unb64(key) } catch (e: IllegalArgumentException) { return }
        try {
            if (kb.size == 32 && ChatGroupKeys.accept(c, gid, ep.toInt(), kb)) s.write(JSONObject().put("t", "gkack").put("g", gid).put("ep", ep))   // acknowledged only after it is stored
        } finally { kb.fill(0) }
        onChange?.invoke("g:$gid")
    }

    private fun onGroupKeyAck(c: Context, s: Session, r: JSONObject) {
        val gid = r.optString("g"); val ep = r.optLong("ep", -1)
        if (gid.isEmpty() || gid.length > 64 || ep < 1 || ep > 1_000_000) return
        val g = ChatGroups.get(c, gid) ?: return
        if (g.ownerId != ChatIdentity.deviceId() || GroupRules.find(g, s.peer) == null) return   // only a member of a group this phone owns
        ChatGroupKeys.confirmed(c, gid, s.peer, ep.toInt())
        onChange?.invoke("g:$gid")
    }

    // the owner hands the group keys that [peer] still lacks to it, over that device's own encrypted connection (never over anything else). false = it could not be sent (it is tried again).
    private fun sendKeys(c: Context, peer: String): Boolean = try {
        val me = ChatIdentity.deviceId()
        for (g in ChatGroups.all(c).filter { it.ownerId == me && GroupRules.find(it, peer) != null }) {
            if (!ChatGroups.intact(c, g) || !ChatGroupKeys.ownerSync(c, g, null)) continue
            val p = ChatGroupKeys.pending(c, g, peer)
            try {
                for ((ep, key) in p) session(c, peer).write(JSONObject().put("t", "gkey").put("g", g.id).put("ep", ep).put("key", ChatIdentity.b64(key)))
            } finally { p.forEach { it.second.fill(0) } }
        }
        true
    } catch (e: Exception) { false }

    private fun onGroupAck(c: Context, s: Session, r: JSONObject) {
        val gid = r.optString("g"); val from = r.optString("from"); val id = r.optString("id")
        if (gid.isEmpty() || gid.length > 64 || from.isEmpty() || id.isEmpty()) return
        ChatGroupStore.ack(c, gid, from, id, s.peer); onChange?.invoke("g:$gid")
    }

    // A signed receipt: "[by] received message [id] of [from] in group [g]". A member sends it to the owner, the owner passes it on to the sender, who checks the signature with
    // the member's key from the group state: the owner cannot say that a member got a message when it did not. Without receipts a member would only know the owner got it.
    private fun grBytes(g: String, from: String, id: String, by: String) = "moveit-grcpt-v1\n$g\n$from\n$id\n$by".toByteArray(Charsets.UTF_8)

    private fun sendReceipt(c: Context, to: String, gid: String, from: String, id: String, by: String, sig: String): Boolean = try {
        session(c, to).write(JSONObject().put("t", "grcpt").put("g", gid).put("from", from).put("id", id).put("by", by).put("sig", sig))
        ChatGroupStore.markForwarded(c, gid, from, id, by)
        true
    } catch (e: Exception) { false }

    private fun forwardReceipts(c: Context, gid: String, from: String, id: String) {
        val m = ChatGroupStore.find(c, gid, from, id) ?: return
        for ((by, sig) in m.rcpt) if (!m.fwd.contains(by)) sendReceipt(c, from, gid, from, id, by, sig)
    }

    private fun onGroupReceipt(c: Context, s: Session, r: JSONObject) {
        val gid = r.optString("g"); val from = r.optString("from"); val id = r.optString("id"); val by = r.optString("by"); val sig = r.optString("sig")
        if (gid.isEmpty() || gid.length > 64 || from.isEmpty() || id.isEmpty() || id.length > 64 || by.isEmpty() || by == from || sig.isEmpty() || sig.length > 200) return
        val g = ChatGroups.get(c, gid) ?: return
        val me = ChatIdentity.deviceId()
        if (!ChatGroups.intact(c, g) || GroupRules.find(g, me) == null) return
        val bm = GroupRules.find(g, by) ?: return
        if (!ChatIdentity.verify(ChatIdentity.unb64(bm.publicKey), grBytes(gid, from, id, by), ChatIdentity.unb64(sig))) return   // only the member itself can make its receipt
        val hub = ChatHost.hubOf(c, g)
        if (me == hub) {
            if (s.peer != by || from == me) return   // the host hears it from the member itself
            if (ChatGroupStore.addReceipt(c, gid, from, id, by, sig)) Thread({ forwardReceipts(c, gid, from, id) }, "moveit-chat-rcpt").start()
        } else if (from == me) {
            if (s.peer != hub) return   // the sender hears it from the host
            if (ChatGroupStore.addReceipt(c, gid, me, id, by, sig)) onChange?.invoke("g:$gid")
        }
    }

    // after a failed connect: wait before the next try. Page open: 1, 2, 4, 8, 15, 30 s (capped, +-10 % jitter); page closed or in the background: 15 s growing to 5 minutes, as before.
    // The numbers live in ChatTransportPolicy.reconnectDelayMs (pure, tested on Windows). A success removes the entry (the next failure starts at 1 again).
    private fun backoffFail(peer: String) {
        val open = pageOpen
        synchronized(backoff) {
            val f = (backoff[peer]?.first ?: 0) + 1
            backoff[peer] = Pair(f, System.currentTimeMillis() + ChatTransportPolicy.reconnectDelayMs(f, open, Math.random()))
        }
    }

    private fun keepalive(s: Session) {
        while (!s.dead) {
            try { Thread.sleep(ChatTransportPolicy.KEEPALIVE_PING_MS.toLong()) } catch (e: InterruptedException) { break }   // ping about every 12 s (no wire change: ping and pong frames already exist)
            if (s.dead) break
            if (System.currentTimeMillis() - s.started > SESSION_MAX_MS) { s.close(); break }   // session expiry: the next message connects again with new keys
            if (System.currentTimeMillis() - s.lastRx > ChatTransportPolicy.DEAD_AFTER_MS) { s.close(); break }   // silent for 30 s: the network changed or the device sleeps. The loop ends, the device shows as not connected.
            try { s.write(JSONObject().put("t", "ping")) } catch (e: Exception) { s.close(); break }
        }
    }

    private fun dueBackoffPeers(): List<String> {
        val now = System.currentTimeMillis()
        return synchronized(backoff) { backoff.filter { now >= it.value.second && !flushing.contains(it.key) }.keys.toList() }
    }

    // ---- Prewarm (Fast Start). While the chat pages are open, an authenticated session to every approved device is opened BEFORE anyone sends, devices seen most recently first,
    // at most ChatTransportPolicy.PREWARM_PARALLEL at a time. It is the same connect as a send (the same race, the same handshake, the same rules): remote and relay only while Global is armed and
    // the device allowed, so with remote access off it never touches the internet. A device that does not answer is tried again on the page-open schedule (1 s ... 30 s, jitter), never in a tight loop.
    // It stops with the pages (leavePage / stop cancel it) and nothing is prewarmed while they are closed or in the background (the conservative schedule stays).
    private val warm = HashMap<String, Pair<Int, Long>>()
    private val warming = HashSet<String>()
    @Volatile private var warmCandidates: List<String> = emptyList()

    private fun warmReset() { synchronized(warm) { warm.clear() }; synchronized(backoff) { backoff.clear() } }   // the network or the remote setup changed: try again now instead of waiting out an old delay

    /** a conversation was opened: connect to that device first (the page-wide prewarm picks up the rest on the next beat) */
    fun prewarm(c: Context, peer: String) {
        val cancel = warmCancel.get() ?: return
        if (!pageOpen) return
        synchronized(warm) { if (!warming.add(peer)) return; warm.remove(peer) }
        val ctx = c.applicationContext
        Thread({ warmOne(ctx, peer, cancel) }, "moveit-chat-warm").apply { isDaemon = true }.start()
    }

    private fun prewarmTick(c: Context, tick: Int) {
        val cancel = warmCancel.get() ?: return
        if (!pageOpen || cancel.get()) return
        if (tick % 5 == 1 || warmCandidates.isEmpty()) warmCandidates = ChatDevices.all(c).filter { it.approved }.sortedByDescending { it.lastSeen }.map { it.id }
        val now = System.currentTimeMillis()
        for (peer in warmCandidates) {
            if (synchronized(sessions) { sessions.containsKey(peer) }) continue
            synchronized(warm) {
                if (warming.size >= ChatTransportPolicy.PREWARM_PARALLEL) return
                val w = warm[peer]
                if (warming.contains(peer) || (w != null && now < w.second)) return@synchronized
                warming.add(peer)
                Thread({ warmOne(c.applicationContext, peer, cancel) }, "moveit-chat-warm").apply { isDaemon = true }.start()
            }
        }
    }

    private fun warmOne(c: Context, peer: String, cancel: java.util.concurrent.atomic.AtomicBoolean) {
        try { session(c, peer, cancel); synchronized(warm) { warm.remove(peer) } }
        catch (e: Exception) { synchronized(warm) { val f = (warm[peer]?.first ?: 0) + 1; warm[peer] = Pair(f, System.currentTimeMillis() + ChatTransportPolicy.reconnectDelayMs(f, true, Math.random())) } }
        finally { synchronized(warm) { warming.remove(peer) } }
    }

    // Offline queue: a message that could not be delivered (or was never confirmed) is sent again by itself while the chat pages are open: when the device connects,
    // and otherwise on the backoff schedule (page open: 1 s growing to 30 s; page closed: 15 s growing to 5 minutes). Only messages younger than 24 hours; older ones wait for the Retry button. The same ID makes a repeat harmless.
    private fun flushLoop(ss: ServerSocket) {
        var tick = 0
        while (!ss.isClosed) {
            try { Thread.sleep(1000) } catch (e: InterruptedException) { break }   // a one-second beat: the fast reconnect steps (1 s, 2 s ...) need it. The costly work below still runs every 5 s as before.
            tick++
            val c = app ?: continue
            try { prewarmTick(c, tick) } catch (e: Exception) { }   // page open: connect to the approved devices before anyone sends (Fast Start)
            try { probeTick(c) } catch (e: Exception) { }   // page open, on a Global link: is the Local path back? (Local first)
            if (tick % 5 == 0) {
                ChatHost.tick(c)   // the host says it is alive (a lease), only over connections that are open
                ChatGroupPush.tick(c)   // a changed member list is passed on by itself
            }
            for (peer in (if (tick % 5 == 0) ChatStore.peersWithPending(c) + ChatGroupStore.pendingPeers(c) + ChatGroupKeys.pendingPeers(c) else dueBackoffPeers())) {   // also devices that still wait for a group key. Between the full looks only the devices whose wait is over (memory only, cheap)
                if (ss.isClosed) break
                val dev = ChatDevices.get(c, peer)
                if ((dev != null && dev.approved) || ChatHost.serverPeerKey(c, peer) != null) flushPeer(c, peer, false)
            }
        }
    }

    private fun flushPeer(c: Context, peer: String, now: Boolean) {
        synchronized(backoff) {
            val b = backoff[peer]
            if (!now && b != null && System.currentTimeMillis() < b.second) return
            if (!flushing.add(peer)) return   // one flush per device at a time
        }
        try {
            if (!sendKeys(c, peer)) { backoffFail(peer); return }   // group keys first: the messages that follow need them
            val again = if (now) takeResend(peer) else emptySet()   // a session is ready: what failed or was left on a closed one goes out NOW (same IDs: a repeat is ignored by the other device)
            for (m in (if (now) ChatStore.pendingNow(c, peer, again) else ChatStore.pending(c, peer))) {   // oldest first: the order stays
                val err = retry(c, peer, m.id)
                if (err != null) {
                    backoffFail(peer)
                    return
                }
            }
            for (id in ChatStore.pendingSeen(c, peer)) {   // one-view messages opened here: the sender is told again
                if (!notifyViewed(c, peer, id)) { backoffFail(peer); return }
            }
            for ((gid, gm) in ChatGroupStore.pending(c, peer)) {   // group messages that still wait for this device
                if (deliverGroup(c, gid, gm, peer) != null) { backoffFail(peer); return }
            }
            for ((gid, gm, by) in ChatGroupStore.pendingReceipts(c, peer)) {   // receipts that still wait to be passed on to this device
                val rs = gm.rcpt[by] ?: continue
                if (!sendReceipt(c, peer, gid, gm.from, gm.id, by, rs)) { backoffFail(peer); return }
            }
            synchronized(backoff) { backoff.remove(peer) }
        } finally { synchronized(backoff) { flushing.remove(peer) } }
    }

    /** Call from a background thread. null = written to the connection (the status becomes "delivered" when the other device confirms), otherwise a readable reason. */
    fun sendText(c: Context, peer: String, text: String): String? {
        app = c.applicationContext
        val t = text.trim()
        if (t.isEmpty()) return "Write a message first."
        if (t.length > MAX_TEXT) return "That message is too long (limit $MAX_TEXT characters)."
        val dev = ChatDevices.get(c, peer)
        if (dev == null || !dev.approved) return "This device is not paired."
        val m = ChatStore.addMine(c, peer, t)
        onChange?.invoke(peer)
        return deliver(c, peer, m)
    }

    /** Call from a background thread. A one-view message (Phase 8B). null = written to the connection, otherwise a readable reason (the message stays, marked failed). */
    fun sendOneView(c: Context, peer: String, text: String): OneViewSend {
        app = c.applicationContext
        val t = text.trim()
        if (t.isEmpty()) return OneViewSend(false, "Write a message first.")
        if (t.length > MAX_TEXT) return OneViewSend(false, "That message is too long (limit $MAX_TEXT characters).")
        val dev = ChatDevices.get(c, peer)
        if (dev == null || !dev.approved) return OneViewSend(false, "This device is not paired.")
        try {
            if (!peerHas(session(c, peer), "ov1")) return OneViewSend(false, OLD_VERSION_TEXT)
        } catch (e: Exception) {
            return OneViewSend(false, (if (e is IllegalStateException) e.message ?: "Could not connect." else if (e is java.net.SocketTimeoutException) "The device did not answer in time." else "The connection broke.") + " A one-view message needs a live connection, so nothing was stored or sent.")
        }
        val m = ChatStore.addMineOneView(c, peer, t)
        onChange?.invoke(peer)
        return OneViewSend(true, deliver(c, peer, m))
    }

    /** stored = false: nothing was stored or sent (the person keeps the text). A one-view message is never put in a waiting queue for a device that might show it as an ordinary message or never show it. */
    class OneViewSend(val stored: Boolean, val error: String?)

    /** Call from a background thread. Tells the sender that a one-view message was opened here (the text is already erased here). false = not told yet: it is tried again when the device connects. */
    fun notifyViewed(c: Context, peer: String, id: String): Boolean {
        app = c.applicationContext
        return try { session(c, peer).write(JSONObject().put("t", "vseen").put("id", id)); true } catch (e: Exception) { false }
    }

    /** Call from a background thread. Sends a failed message again with the SAME ID: the other device ignores it if it had arrived after all. */
    fun retry(c: Context, peer: String, id: String): String? {
        app = c.applicationContext
        val m = ChatStore.find(c, peer, id)
        if (m == null || !m.mine || m.status == "delivered") return null
        ChatStore.setStatus(c, peer, id, "sending"); onChange?.invoke(peer)
        return deliver(c, peer, m)
    }

    private fun deliver(c: Context, peer: String, m: ChatMsg): String? {
        return try {
            val s = session(c, peer)
            if (m.view == 1 && !peerHas(s, "ov1")) { ChatStore.setStatus(c, peer, m.id, "failed"); onChange?.invoke(peer); return OLD_VERSION_TEXT }   // never sent to a version that does not know it
            if (m.view == 1) s.write(JSONObject().put("t", "vmsg").put("id", m.id).put("seq", m.seq).put("ts", m.ts).put("text", m.text))   // never sent as a normal message
            else s.write(JSONObject().put("t", if (m.ttl > 0) "tmsg" else "msg").put("ttl", m.ttl).put("id", m.id).put("seq", m.seq).put("ts", m.ts).put("text", m.text))
            track(m.id, peer, s)   // written to this session: if it ends before the confirmation comes, the message goes out again at once on the next one
            ChatStore.setStatus(c, peer, m.id, "sent")
            onChange?.invoke(peer)
            null
        } catch (e: Exception) {
            ChatStore.setStatus(c, peer, m.id, "failed")
            onChange?.invoke(peer)
            if (e is IllegalStateException) e.message ?: "Could not send." else if (e is java.net.SocketTimeoutException) "The device did not answer in time." else "The connection broke. Try again."
        }
    }

    // ---- Phase 11: the live link of a conversation, the one-tap swap between Local and Global, the return to Local, and the local notes about a change ----
    // Policy and numbers: ChatTransportPolicy. The Windows twin is ChatEngineLink.cs. Nothing here changes the wire format: a swap is a second normal session (the same signed handshake, new keys) that takes over from the first.
    //  - Global is used only while remote access is ON and the device is allowed (ChatRemote.allows). The mode (Local / Global / Auto) is a preference: it never arms anything.
    //  - "Connected" is shown only when an authenticated session exists. During a swap the old session keeps carrying messages until the new one is ready (make before break).
    //  - A message written to a session that ends before its confirmation is sent again at once on the next one, in the same order, with the same ID: the other device ignores a repeat.
    //  - The notes ("Switched to Global") are kept in memory for this run only and are never sent to the other device.
    private val switching = HashMap<String, ChatTransportKind>()     // a swap is in progress (peer -> where it is going)
    private val dialing = HashMap<String, Int>()                     // a connect is in progress (peer -> how many)
    private val lastKind = HashMap<String, ChatTransportKind>()      // the transport of the previous session of a device (for the note)
    private val notes = HashMap<String, MutableList<Pair<Long, String>>>()
    private val inflight = HashMap<String, Pair<String, Session>>()  // message ID -> the session it was written to, until its confirmation arrives
    private val resend = HashMap<String, MutableSet<String>>()       // peer -> IDs that were left on a closed session
    private val probing = HashSet<String>()
    private val probeAt = HashMap<String, Long>()
    private val netChanged = java.util.concurrent.atomic.AtomicBoolean(false)

    /** which transport the live chat with [peer] runs on (None = not connected) */
    fun transportOf(peer: String): ChatTransportKind = synchronized(sessions) { sessions[peer] }?.let { if (it.dead) ChatTransportKind.None else it.kind } ?: ChatTransportKind.None

    /** a connect to [peer] is running right now (shows "Connecting...") */
    fun isConnecting(peer: String): Boolean = synchronized(dialing) { dialing.containsKey(peer) }

    /** None, or where a swap for [peer] is going */
    fun switchingTo(peer: String): ChatTransportKind = synchronized(switching) { switching[peer] } ?: ChatTransportKind.None

    /** the text of the mode chip: "Local · Wi-Fi", "Global · via relay", "Connecting...", "Offline", "Switching to Global...". Never "connected" without an authenticated session. */
    fun linkText(peer: String): String {
        val sw = switchingTo(peer)
        if (sw != ChatTransportKind.None) return ChatTransportPolicy.switchText(sw)
        val s = synchronized(sessions) { sessions[peer] }
        if (s == null || s.dead) return ChatTransportPolicy.statusText(false, isConnecting(peer), ChatTransportKind.None, "", false)
        return ChatTransportPolicy.statusText(true, false, s.kind, ChatNet.label(s.link), s.relayed)
    }

    /** why the chat with [peer] is not on Global right now, in plain words */
    fun queuedReason(c: Context, peer: String): String {
        val addr = ChatRemote.endpoint(c, peer) ?: ""
        return ChatTransportPolicy.queuedReason(ChatRemote.enabled(c), ChatRemote.allows(c, peer), false, addr.isNotEmpty() || ChatRemote.relay(c).isNotEmpty())
    }

    /** the local notes of one conversation ("Switched to Global"), oldest first. Never sent to the other device. */
    fun transportNotes(peer: String): List<Pair<Long, String>> = synchronized(notes) { notes[peer]?.toList() ?: emptyList() }

    private fun dial(peer: String, d: Int) { synchronized(dialing) { val n = (dialing[peer] ?: 0) + d; if (n <= 0) dialing.remove(peer) else dialing[peer] = n } }

    private fun firstTry(peer: String): Boolean = !synchronized(warm) { warm.containsKey(peer) } && !synchronized(backoff) { backoff.containsKey(peer) }

    // a new session: when its transport differs from the one before (Local <-> Global) a note is added to the conversation, and the transport that won is remembered (sealed, by ChatRemote)
    private fun noteKind(c: Context, peer: String, now: ChatTransportKind) {
        val before = synchronized(notes) { val b = lastKind[peer] ?: ChatTransportKind.None; lastKind[peer] = now; b }
        synchronized(lastTransport) { lastTransport[peer] = now }
        try { ChatRemote.noteTransport(c, peer, now) } catch (e: Exception) { }
        val text = ChatTransportPolicy.changeNote(before, now) ?: return
        synchronized(notes) { val l = notes.getOrPut(peer) { ArrayList() }; l.add(Pair(System.currentTimeMillis(), text)); if (l.size > 30) l.removeAt(0) }
        onChange?.invoke(peer)
    }

    private fun track(id: String, peer: String, s: Session) { synchronized(inflight) { if (inflight.size > 500) inflight.clear(); inflight[id] = Pair(peer, s) } }
    private fun untrack(id: String) { synchronized(inflight) { inflight.remove(id) } }

    // a session ended: what was written to it and never confirmed goes into the "send again at once" set of its device
    private fun orphan(s: Session) {
        val mine = synchronized(inflight) {
            val l = inflight.filter { it.value.second === s }.map { Pair(it.key, it.value.first) }
            for (x in l) inflight.remove(x.first)
            l
        }
        synchronized(resend) { for ((id, peer) in mine) resend.getOrPut(peer) { HashSet() }.add(id) }
    }

    private fun takeResend(peer: String): Set<String> = synchronized(resend) { resend.remove(peer) } ?: emptySet()

    /**
     * ONE-TAP SWAP, Local <-> Global for one conversation. Call from a background thread. null = done, otherwise a readable reason (the chat stays on what it had and the mode goes back).
     * Global must be armed and the device allowed first (ChatRemote.goGlobal): a swap never arms anything. Auto only sets the preference.
     * Make before break: the new session is opened first and takes over; messages written to the old one that were not confirmed go out again on the new one at once.
     */
    fun swapTo(c: Context, peer: String, to: ChatLinkMode): String? {
        app = c.applicationContext
        if (to == ChatLinkMode.Auto) { ChatRemote.setMode(c, peer, ChatLinkMode.Auto); warmReset(); prewarm(c, peer); return null }
        val want = if (to == ChatLinkMode.Local) ChatTransportKind.Local else ChatTransportKind.Remote
        synchronized(switching) { if (switching.containsKey(peer)) return null; switching[peer] = want }
        onPresence?.invoke(peer)
        val before = ChatRemote.modeOf(c, peer)
        try {
            if (to == ChatLinkMode.Global && !ChatRemote.allows(c, peer)) return "Global is off for this device. Turn it on first."
            ChatRemote.setMode(c, peer, to)
            val live = transportOf(peer)
            if (if (to == ChatLinkMode.Local) live == ChatTransportKind.Local else ChatTransportPolicy.isGlobal(live)) return null   // already there
            // The goal makes connect dial ONLY the requested side: GlobalOnly never dials Local (even if Local won last time), LocalOnly never dials Remote or Relay.
            // So a session of the wrong kind cannot be created, and closing a "wrong" session (which the peer may already have adopted as its live one) never happens.
            val n = try { connect(c, peer, null, if (to == ChatLinkMode.Local) ChatConnectGoal.LocalOnly else ChatConnectGoal.GlobalOnly) } catch (e: Exception) { ChatRemote.setMode(c, peer, before); return friendly(e) + (if (to == ChatLinkMode.Local) " Staying on Global." else " Staying on Local.") }
            val got = n.kind
            if (if (to == ChatLinkMode.Local) got != ChatTransportKind.Local else !ChatTransportPolicy.isGlobal(got)) {   // cannot happen with a forced plan; kept as a guard
                n.close(); ChatRemote.setMode(c, peer, before)
                return if (to == ChatLinkMode.Local) "Could not reach the device on the local network. Staying on Global." else "Could not reach the device over Global. Staying on Local."
            }
            if (!replaceSession(c, peer, n)) { n.close(); ChatRemote.setMode(c, peer, before); return "The connection changed. Try again." }   // the old session is closed (and a file interrupted) only inside replaceSession, after this one is authenticated
            return null
        } finally { synchronized(switching) { switching.remove(peer) }; onPresence?.invoke(peer); onChange?.invoke(peer) }
    }

    // the new session takes over from the old one: registered and started first, the old one closed after
    private fun replaceSession(c: Context, peer: String, n: Session): Boolean {
        var old: Session? = null
        synchronized(sessions) {
            if (server == null) return false   // the chat was stopped meanwhile
            old = sessions[peer]
            if (old == null && sessions.size >= MAX_SESSIONS) return false
            sessions[peer] = n
        }
        try { n.write(JSONObject().put("t", "caps").put("f", JSONArray(CAPS))) } catch (e: Exception) { }   // the first frame we send, as in session()
        Thread({ loop(n) }, "moveit-chat-conn").start()
        Thread({ ChatHost.sendNotes(c, peer) }, "moveit-chat-host").start()
        val o = old
        if (o != null) { orphan(o); o.close(); ChatFileTransfer.interrupted(peer) }   // a file in flight on the old session is interrupted, as after any reconnect
        noteKind(c, peer, n.kind)
        onChange?.invoke(peer); onPresence?.invoke(peer)
        Thread({ flushPeer(c, peer, true) }, "moveit-chat-flush-now").start()
        return true
    }

    // ---- Local first: while on a Global link, look for the Local path again ----
    // page open only (nothing is probed in the background): every RETURN_PROBE_MS and at once after a network change. Only mode Auto or Local goes back; Global stays Global.
    private fun probeTick(c: Context) {
        val just = netChanged.getAndSet(false)
        val cancel = warmCancel.get() ?: return
        if (!pageOpen || cancel.get()) return
        val list = synchronized(sessions) { sessions.values.filter { !it.dead && ChatTransportPolicy.isGlobal(it.kind) }.map { Pair(it.peer, it.kind) } }
        val now = System.currentTimeMillis()
        for ((peer, kind) in list) {
            if (switchingTo(peer) != ChatTransportKind.None) continue
            val last = synchronized(probing) { probeAt[peer] } ?: 0L
            if (!ChatTransportPolicy.shouldProbeLocal(ChatRemote.modeOf(c, peer), kind, now - last, just)) continue
            val go = synchronized(probing) { if (probing.add(peer)) { probeAt[peer] = now; true } else false }
            if (!go) continue
            val ctx = c.applicationContext
            Thread({ probeLocal(ctx, peer, cancel) }, "moveit-chat-probe").apply { isDaemon = true }.start()
        }
    }

    private fun probeLocal(c: Context, peer: String, cancel: java.util.concurrent.atomic.AtomicBoolean) {
        try {
            val dev = ChatDevices.get(c, peer)
            val devKey = if (dev != null && dev.approved) dev.publicKey else return
            val addrs = ChatNet.order(ChatPeers.ips(c, peer)).filter { ChatPairNet.isPrivateIp(it) }.mapNotNull { try { java.net.InetAddress.getByName(it) } catch (e: Exception) { null } }
            if (addrs.isEmpty()) return
            val w = connectFirst(addrs, PORT, ChatTransportPolicy.LOCAL_CONNECT_MS, 100) { cancel.get() } ?: return
            val s = try { handshakeClient(peer, devKey, w.first, null) } catch (e: Exception) { return }   // fully authenticated, or it throws
            val still = ChatTransportPolicy.isGlobal(transportOf(peer)) && switchingTo(peer) == ChatTransportKind.None && ChatRemote.modeOf(c, peer) != ChatLinkMode.Global
            if (still && replaceSession(c, peer, s)) return
            s.close()
        } catch (e: Exception) {
        } finally { synchronized(probing) { probing.remove(peer) } }
    }
}
