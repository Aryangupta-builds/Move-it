package com.moveit.companion

import android.content.Context
import org.json.JSONObject

/**
 * Local Chat, optional remote connection (Phase 9B, hardened in 9B+, same rules as ChatRemote.cs). OFF by default, and nothing is ever sent to the internet while it is off: the chat only talks to private addresses.
 * When the person turns it on, a paired device can reach this chat from OUTSIDE the local network, but only a device that was allowed one by one, and only through an address the person typed
 * (a router port-forward or a VPN address): Move It does not search the internet and has no server of its own. Everything stays end-to-end encrypted (the same signed handshake and encrypted
 * channel as on the local network). Turning it off is the revoke: remote chats are closed at once and the remote addresses (and the relay address) are forgotten.
 * A phone on mobile data (no open port, carrier NAT) is reachable only through a relay the person runs (Phase 9C, see ChatEngine.kt and tools/relay) or a VPN.
 *
 * Hardening (9B+):
 *  - Remote access switches itself OFF after a time the person picks (15 minutes ... 24 hours). When it ends by time the allowed devices are kept (turning it on again brings them back),
 *    but nobody can connect remotely until then. Turning it off by hand forgets them.
 *  - Files over remote are a separate switch, OFF every time remote access is turned on (a large file over the internet is slow and uses mobile data).
 *  - A remote connection from a device that is not allowed gets no answer at all, so the open port does not tell a stranger which devices are paired here.
 *  - Remote handshakes have their own few slots and a short time limit; at most MAX_REMOTE_SESSIONS remote chats are open at once.
 *  - An address that fails the handshake 5 times in 10 minutes is blocked for 15 minutes; at most 10 connection tries per minute are taken from one address.
 *
 * One-tap Global (Phase 11, same rules as ChatRemote.cs): goGlobal arms remote access AND allows one device in the same step, with the address or relay that is already known (kept after an expiry, or - only when
 * the person chose "Remember this address" - kept in a sealed copy). It never arms without a usable setup: with nothing known it returns NeedsSetup and the UI shows ONE compact sheet. The duration is bounded,
 * files over remote and UPnP are OFF after every arm, turning Global off is still the revoke. The per-conversation mode, the remembered duration, the optional remembered setup and the last transport that worked
 * are one sealed record (ChatVault), never plain text.
 */
internal object ChatRemote {
    const val DEFAULT_PORT = 50621
    const val DEFAULT_RELAY_PORT = 50622
    const val MAX_REMOTE_SESSIONS = 8
    const val DEFAULT_MINUTES = 60
    val DURATIONS = listOf("15 minutes" to 15, "1 hour" to 60, "8 hours" to 480, "24 hours" to 1440)
    private const val FILE = "moveit_chat_remote"
    @Volatile var onChange: (() -> Unit)? = null
    private val main = android.os.Handler(android.os.Looper.getMainLooper())
    @Volatile private var expiry: Runnable? = null

    private fun prefs(c: Context) = c.getSharedPreferences(FILE, Context.MODE_PRIVATE)
    // Phase 10A+: the allowed devices with their addresses, and the relay address, are sealed by ChatVault (Keystore key): a copied or edited value fails the check and counts as empty.
    // Only turning remote access OFF writes plain empty values, so revoking can never be blocked by a locked key. The on/off switches and the end time stay plain in this app's private storage.
    private fun peers(c: Context): JSONObject = try {
        val raw = prefs(c).getString("peers", null)
        if (raw == null) JSONObject() else {
            val lg = BooleanArray(1)
            val o = JSONObject(ChatVault.openFromText("remote", "peers", raw, lg))
            if (lg[0] && o.length() > 0) { try { putPeers(c, o) } catch (e: Exception) { } }   // plain text from an earlier version: saved again, sealed
            o
        }
    } catch (e: Exception) { JSONObject() }   // locked, changed or damaged: nobody is allowed from outside

    private fun putPeers(c: Context, o: JSONObject) { prefs(c).edit().putString("peers", ChatVault.sealToText("remote", "peers", o.toString())).commit() }

    // remote access ends when its time is over (the allowed devices are kept); the open remote chats are closed through onChange
    private fun expireIfNeeded(c: Context) {
        val p = prefs(c)
        if (!p.getBoolean("enabled", false)) return
        val until = p.getLong("until", 0L)
        if (until > 0 && System.currentTimeMillis() >= until) {
            p.edit().putBoolean("enabled", false).putBoolean("files", false).putBoolean("upnp", false).putLong("until", 0L).commit()
            onChange?.invoke()
        }
    }

    /** starts (or restarts) the timer that switches remote access off. Called when it is turned on and when the chat starts. */
    fun arm(c: Context) {
        val app = c.applicationContext
        expiry?.let { main.removeCallbacks(it) }
        expiry = null
        val p = prefs(app)
        if (!p.getBoolean("enabled", false)) return
        val until = p.getLong("until", 0L)
        if (until <= 0) return
        val r = Runnable { Thread({ expireIfNeeded(app) }, "moveit-chat-remote-expiry").start() }
        expiry = r
        main.postDelayed(r, maxOf(1000L, until - System.currentTimeMillis() + 500))
    }

    fun enabled(c: Context): Boolean { expireIfNeeded(c); return prefs(c).getBoolean("enabled", false) }

    /** "45 min left" (empty when it is off) */
    fun remainingText(c: Context): String {
        if (!enabled(c)) return ""
        val until = prefs(c).getLong("until", 0L)
        if (until <= 0) return ""
        val m = (until - System.currentTimeMillis() + 59_999) / 60_000
        return if (m <= 0) "" else if (m >= 120) "${m / 60} hours left" else if (m >= 60) "1 hour ${m - 60} min left" else "$m min left"
    }

    /**
     * turning it OFF is the revoke: every allowed device and every remote address is forgotten, and remote chats are closed.
     * Turning it ON starts the timer (it switches itself off after [minutes]) and files over remote start OFF.
     */
    fun setEnabled(c: Context, on: Boolean, minutes: Int = DEFAULT_MINUTES) {
        val e = prefs(c).edit().putBoolean("enabled", on).putBoolean("files", false).putBoolean("upnp", false)   // files over remote and the automatic router port start OFF every time
        if (on) e.putLong("until", System.currentTimeMillis() + minutes.coerceIn(1, 1440) * 60_000L)
        else e.putLong("until", 0L).putString("peers", "{}").putString("relay", "")   // the revoke needs no key; a remembered setup (only if the person chose it) is just a prefill and allows nothing
        e.commit()
        if (on) try { val o = p11(c); o.put("lastMinutes", minutes.coerceIn(1, 1440)); putP11(c, o) } catch (x: Exception) { }   // the duration is remembered: Renew uses it
        arm(c)
        onChange?.invoke()
    }

    /** may files move over remote access? (separate from chat, off by default) */
    fun filesAllowed(c: Context): Boolean = enabled(c) && prefs(c).getBoolean("files", false)

    fun setFiles(c: Context, on: Boolean) {
        check(enabled(c)) { "Turn remote access on first." }
        prefs(c).edit().putBoolean("files", on).commit()
    }

    /** how long remote access still stays on, in milliseconds (0 when it is off) */
    fun remainingMs(c: Context): Long {
        if (!enabled(c)) return 0L
        val until = prefs(c).getLong("until", 0L)
        return if (until <= 0) 0L else maxOf(0L, until - System.currentTimeMillis())
    }

    /** may the router be asked to open the chat port by itself (UPnP, Phase 9D)? Separate switch, OFF every time remote access is turned on. */
    fun upnp(c: Context): Boolean = enabled(c) && prefs(c).getBoolean("upnp", false)

    fun setUpnp(c: Context, on: Boolean) {
        check(enabled(c)) { "Turn remote access on first." }
        prefs(c).edit().putBoolean("upnp", on).commit()
        onChange?.invoke()
    }

    /** may this device connect from outside the local network? (remote is on AND the device was allowed) */
    fun allows(c: Context, peer: String): Boolean = enabled(c) && peers(c).has(peer)

    /** the address typed for this device ("" = allowed to connect to us, but we have no address to reach it), or null when it is not allowed */
    fun endpoint(c: Context, peer: String): String? = peers(c).let { if (it.has(peer)) it.optString(peer, "") else null }

    /** host or host:port (a name, an IPv4 address or [IPv6]:port). null = not valid. */
    fun parse(text: String?, defaultPort: Int = DEFAULT_PORT): Pair<String, Int>? {
        val t = (text ?: "").trim()
        if (t.isEmpty() || t.length > 253 || t.any { it.isWhitespace() || it == '/' || it == '\\' || it == '@' || it.isISOControl() }) return null
        var host = t; var port = defaultPort
        if (t.startsWith("[")) {
            val end = t.indexOf(']')
            if (end < 2) return null
            host = t.substring(1, end)
            if (end + 1 < t.length) { if (t[end + 1] != ':') return null; port = t.substring(end + 2).toIntOrNull() ?: return null }
        } else if (t.count { it == ':' } == 1) {
            val i = t.indexOf(':'); host = t.substring(0, i); port = t.substring(i + 1).toIntOrNull() ?: return null
        }
        if (host.isEmpty() || port !in 1..65535) return null
        val literal = Regex("""\d{1,3}(\.\d{1,3}){3}""").matches(host) || host.contains(':')
        if (literal) { if (host == "0.0.0.0" || host.startsWith("127.") || host == "::" || host == "::1") return null }
        else if (!host.all { it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '.' || it == '-' }) return null
        return Pair(host, port)
    }

    // ---- relay (Phase 9C): a server the person runs (tools/relay/moveit-relay.js). Both devices connect OUT to it; it only copies encrypted bytes. Works only while remote access is on. ----

    /** the relay address typed by the person ("" = none, or remote access is off) */
    fun relay(c: Context): String = if (!enabled(c)) "" else relayStored(c)

    /** the relay address as saved, whether remote access is on or not (kept after an expiry) */
    private fun relayStored(c: Context): String {
        val raw = prefs(c).getString("relay", "") ?: ""
        if (raw.isEmpty()) return ""
        return try {
            val lg = BooleanArray(1)
            val t = ChatVault.openFromText("remote", "relay", raw, lg)
            if (lg[0] && t.isNotEmpty()) { try { prefs(c).edit().putString("relay", ChatVault.sealToText("remote", "relay", t)).commit() } catch (e: Exception) { } }   // plain text of an earlier version: saved sealed
            t
        } catch (e: Exception) { "" }   // locked, changed or damaged: no relay
    }

    fun parseRelay(text: String?): Pair<String, Int>? = parse(text, DEFAULT_RELAY_PORT)

    fun setRelay(c: Context, address: String) {
        val a = address.trim()
        require(a.isEmpty() || parseRelay(a) != null) { "Enter an address like relay.example.com:$DEFAULT_RELAY_PORT." }
        check(enabled(c)) { "Turn remote access on first." }
        prefs(c).edit().putString("relay", if (a.isEmpty()) "" else ChatVault.sealToText("remote", "relay", a)).commit()   // clearing it never needs the key
        if (a.isNotEmpty()) try { val o = p11(c); if (o.optBoolean("remember")) { o.put("savedRelay", a); putP11(c, o) } } catch (x: Exception) { }
        onChange?.invoke()
    }

    /** the devices allowed for remote access (they get a place to wait on the relay) */
    fun allowedPeers(c: Context): List<String> = if (!enabled(c)) emptyList() else peers(c).keys().asSequence().toList()

    /** allows [peer] and saves its address (empty = allow it to connect to us without an address for it). Throws when the address is not valid or remote access is off. */
    fun allow(c: Context, peer: String, address: String) {
        val a = address.trim()
        require(a.isEmpty() || parse(a) != null) { "Enter an address like name.example.com:50621 or 203.0.113.5:50621." }
        check(enabled(c)) { "Turn remote access on first." }
        putPeers(c, peers(c).put(peer, a))   // throws (and writes nothing) when the key is locked: a device is not allowed from outside unless that was saved sealed
        if (a.isNotEmpty()) try { val o = p11(c); if (o.optBoolean("remember")) { o.put("saved", (o.optJSONObject("saved") ?: JSONObject()).put(peer, a)); putP11(c, o) } } catch (x: Exception) { }   // only when "Remember this address" is on
        onChange?.invoke()
    }

    fun stop(c: Context, peer: String) {
        val o = peers(c).also { it.remove(peer) }
        try { putPeers(c, o) } catch (e: ChatVaultLockedException) { prefs(c).edit().putString("peers", "{}").commit() }   // locked: nothing could be read, so nothing stays allowed (never fail open)
        try { val q = p11(c); if (q.optJSONObject("saved")?.has(peer) == true) { q.getJSONObject("saved").remove(peer); putP11(c, q) } } catch (x: Exception) { }   // "Stop allowing" also forgets the remembered address of this device
        onChange?.invoke()
    }

    // ---- Phase 11: one-tap Global, modes, the optional remembered setup (the same rules and words as ChatRemote.cs) ----

    // one sealed record: {defaultMode, modes{peer}, lastMinutes, remember, saved{peer}, savedRelay, last{peer}}. Locked, changed or damaged: it counts as empty and nothing is written over it.
    private fun p11(c: Context): JSONObject = try {
        val raw = prefs(c).getString("p11", null)
        if (raw == null) JSONObject() else JSONObject(ChatVault.openFromText("remote", "p11", raw, BooleanArray(1)))
    } catch (e: Exception) { JSONObject() }

    private fun putP11(c: Context, o: JSONObject) { prefs(c).edit().putString("p11", ChatVault.sealToText("remote", "p11", o.toString())).commit() }

    private val modeMem = java.util.concurrent.ConcurrentHashMap<String, ChatLinkMode>()   // the modes in use (a preference, kept in memory too, so a locked key never loses a tap)
    private val lastMem = java.util.concurrent.ConcurrentHashMap<String, ChatTransportKind>()

    enum class GoGlobalResult { Armed, NeedsSetup }

    /** the duration of the next arm: what the person picked last, 60 minutes until they pick another (the button says it) */
    fun armMinutes(c: Context): Int = p11(c).optInt("lastMinutes", 0).let { if (it > 0) it else DEFAULT_MINUTES }

    /** the duration of the next arm, picked by the person (it does not turn anything on) */
    fun setArmMinutes(c: Context, minutes: Int) { val o = p11(c); o.put("lastMinutes", minutes.coerceIn(1, 1440)); putP11(c, o) }

    fun durationLabel(minutes: Int): String = DURATIONS.firstOrNull { it.second == minutes }?.first ?: (if (minutes % 60 == 0) (minutes / 60).toString() + (if (minutes == 60) " hour" else " hours") else "$minutes minutes")

    /** "Global on · 58 min left" or "Global off" */
    fun countdownText(c: Context): String = ChatTransportPolicy.countdownText(ChatArmState(enabled(c), prefs(c).getLong("until", 0L)), System.currentTimeMillis())

    /** the address (or relay) that would be used for [peer] if Global were armed now; "" + "" = nothing is known */
    fun knownSetup(c: Context, peer: String): Pair<String, String> {
        val o = p11(c); val remember = o.optBoolean("remember")
        val ep = endpoint(c, peer) ?: ""
        val addr = if (ep.isNotEmpty()) ep else if (remember) (o.optJSONObject("saved")?.optString(peer, "") ?: "") else ""
        val rel = relayStored(c).ifEmpty { if (remember) o.optString("savedRelay", "") else "" }
        return Pair(addr, rel)
    }

    /** ONE tap: arm (when off) for [minutes] (0 = the remembered duration) and allow [peer] with what is already known. Nothing is armed unless a usable setup exists (NeedsSetup = show the compact sheet). A failure after arming turns it off again. */
    fun goGlobal(c: Context, peer: String, minutes: Int = 0): GoGlobalResult {
        val (addr, rel) = knownSetup(c, peer)
        if (addr.isEmpty() && rel.isEmpty()) return GoGlobalResult.NeedsSetup
        val m = if (minutes > 0) minutes else armMinutes(c)
        var armedHere = false
        try {
            if (!enabled(c)) { setEnabled(c, true, m); armedHere = true }
            val ep = endpoint(c, peer)
            if (ep == null || (ep.isEmpty() && addr.isNotEmpty())) allow(c, peer, addr)   // a kept or remembered address; with only a relay the device is allowed without one
            if (relay(c).isEmpty() && rel.isNotEmpty()) setRelay(c, rel)
        } catch (e: Exception) { if (armedHere) try { setEnabled(c, false) } catch (x: Exception) { }; throw e }
        return GoGlobalResult.Armed
    }

    /**
     * the compact sheet's Save, ALL OR NOTHING: arm (when off), allow [peer] with [address], set [relay] and apply [remember] in one step. Either may be empty, not both. Throws a readable reason.
     * Everything is sealed first and written in ONE commit; on ANY failure (a bad value, a locked key, a write error) the whole state goes back to exactly what it was before the call,
     * so Cancel afterwards can never leave Global armed or the device allowed.
     */
    fun armWithSetup(c: Context, peer: String, address: String, relay: String, remember: Boolean, minutes: Int = 0) {
        val a = address.trim(); val r = relay.trim()
        check(a.isNotEmpty() || r.isNotEmpty()) { "Type an address or a relay first." }
        require(a.isEmpty() || parse(a) != null) { "Enter an address like name.example.com:50621 or 203.0.113.5:50621." }
        require(r.isEmpty() || parseRelay(r) != null) { "Enter a relay like relay.example.com:$DEFAULT_RELAY_PORT." }
        val m = (if (minutes > 0) minutes else armMinutes(c)).coerceIn(1, 1440)
        val wasOn = enabled(c)
        val p = prefs(c)
        val sEnabled = p.getBoolean("enabled", false); val sFiles = p.getBoolean("files", false); val sUpnp = p.getBoolean("upnp", false); val sUntil = p.getLong("until", 0L)
        val sPeers = p.getString("peers", null); val sRelay = p.getString("relay", null); val sP11 = p.getString("p11", null)   // the snapshot: what is stored right now
        try {
            val pe = peers(c).put(peer, a)
            val o = p11(c)
            if (!wasOn) o.put("lastMinutes", m)
            o.put("remember", remember)
            if (remember) {
                val saved = JSONObject()
                for (k in pe.keys()) { val v = pe.optString(k, ""); if (v.isNotEmpty()) saved.put(k, v) }
                o.put("saved", saved); o.put("savedRelay", r.ifEmpty { relayStored(c) })
            } else { o.remove("saved"); o.remove("savedRelay") }   // Forget: nothing of the setup stays on this phone
            val e = p.edit()
            if (!wasOn) e.putBoolean("enabled", true).putBoolean("files", false).putBoolean("upnp", false).putLong("until", System.currentTimeMillis() + m * 60_000L)   // files over Global and UPnP start OFF after every arm
            e.putString("peers", ChatVault.sealToText("remote", "peers", pe.toString()))   // sealing throws (and nothing was written) when the key is locked
            if (r.isNotEmpty()) e.putString("relay", ChatVault.sealToText("remote", "relay", r))
            e.putString("p11", ChatVault.sealToText("remote", "p11", o.toString()))
            check(e.commit()) { "Not saved." }
        } catch (x: Exception) {
            val e = p.edit().putBoolean("enabled", sEnabled).putBoolean("files", sFiles).putBoolean("upnp", sUpnp).putLong("until", sUntil)
            if (sPeers != null) e.putString("peers", sPeers) else e.remove("peers")
            if (sRelay != null) e.putString("relay", sRelay) else e.remove("relay")
            if (sP11 != null) e.putString("p11", sP11) else e.remove("p11")
            if (!e.commit()) p.edit().putBoolean("enabled", false).putBoolean("files", false).putBoolean("upnp", false).putLong("until", 0L).apply()   // never fail open
            arm(c)
            throw x
        }
        arm(c); onChange?.invoke()
    }

    /** after an expiry: arm again for the same duration (peers and the relay were kept). Explicit, one tap; files over remote and UPnP start OFF again. */
    fun renew(c: Context) = setEnabled(c, true, armMinutes(c))

    fun modeOf(c: Context, peer: String): ChatLinkMode {
        modeMem[peer]?.let { return it }
        val o = p11(c)
        val m = ChatTransportPolicy.parseMode(o.optJSONObject("modes")?.optString(peer, "").orEmpty().ifEmpty { o.optString("defaultMode", "auto") })
        modeMem[peer] = m
        return m
    }

    /** a mode is a preference, not a permission: it never arms anything. It stays in memory even when it could not be saved (a locked key). */
    fun setMode(c: Context, peer: String, mode: ChatLinkMode) {
        modeMem[peer] = mode
        try { val o = p11(c); o.put("modes", (o.optJSONObject("modes") ?: JSONObject()).put(peer, ChatTransportPolicy.modeName(mode))); putP11(c, o) } catch (e: Exception) { }
        onChange?.invoke()
    }

    /** "Remember this address": a sealed copy of the allowed addresses and the relay, so Go Global is one tap even after Global was turned off. OFF by default; false = Forget. */
    fun rememberSetup(c: Context): Boolean = p11(c).optBoolean("remember")

    fun setRemember(c: Context, on: Boolean) {
        val o = p11(c)
        o.put("remember", on)
        if (on) {
            val saved = JSONObject(); val pe = peers(c)
            for (k in pe.keys()) { val v = pe.optString(k, ""); if (v.isNotEmpty()) saved.put(k, v) }
            o.put("saved", saved); o.put("savedRelay", relayStored(c))
        } else { o.remove("saved"); o.remove("savedRelay") }   // Forget: nothing of the setup stays on this phone
        putP11(c, o)   // throws (nothing changes) when the key is locked
    }

    /** the transport that won last time for [peer] (None = unknown). Sealed with the rest. */
    fun lastTransportOf(c: Context, peer: String): ChatTransportKind {
        lastMem[peer]?.let { return it }
        val k = when (p11(c).optJSONObject("last")?.optString(peer, "")) { "local" -> ChatTransportKind.Local; "remote" -> ChatTransportKind.Remote; "relay" -> ChatTransportKind.Relay; else -> ChatTransportKind.None }
        if (k != ChatTransportKind.None) lastMem[peer] = k
        return k
    }

    fun noteTransport(c: Context, peer: String, kind: ChatTransportKind) {
        val name = when (kind) { ChatTransportKind.Local -> "local"; ChatTransportKind.Remote -> "remote"; ChatTransportKind.Relay -> "relay"; else -> return }
        if (lastMem.put(peer, kind) == kind) return   // only a change is written
        try { val o = p11(c); o.put("last", (o.optJSONObject("last") ?: JSONObject()).put(peer, name)); putP11(c, o) } catch (e: Exception) { }   // locked: nothing is written
    }

    // ---- who may even start a handshake from outside the private ranges ----
    private val net = Any()
    private val tries = HashMap<String, Pair<Long, Int>>()
    private class Fail(val start: Long, val n: Int, val bannedUntil: Long)
    private val fails = HashMap<String, Fail>()

    /** false when this address is blocked or has made more than 10 tries in the last minute */
    fun sourceOk(key: String): Boolean {
        val now = System.currentTimeMillis()
        synchronized(net) {
            val f = fails[key]
            if (f != null && f.bannedUntil > now) return false
            if (tries.size > 500) tries.entries.removeAll { now - it.value.first > 60_000 }
            if (fails.size > 500) fails.entries.removeAll { it.value.bannedUntil <= now && now - it.value.start > 600_000 }
            if (tries.size > 2000) return false
            val old = tries[key]
            val (start, count) = if (old != null && now - old.first <= 60_000) old else Pair(now, 0)
            tries[key] = Pair(start, count + 1)
            return count < 10
        }
    }

    /** a handshake from this address failed (it spoke, but was not an allowed device or was not authentic): 5 times in 10 minutes blocks it for 15 minutes */
    fun failed(key: String) {
        val now = System.currentTimeMillis()
        synchronized(net) {
            val f = fails[key]
            val has = f != null && now - f.start <= 600_000
            val n = (if (has) f!!.n else 0) + 1
            fails[key] = Fail(if (has) f!!.start else now, n, if (n >= 5) now + 900_000 else 0L)
        }
    }

    /** "Test address": only opens a connection and closes it again. Nothing is sent. Blocks: call it off the main thread. */
    fun test(address: String): String {
        val p = parse(address) ?: return "That is not a valid address. Use name.example.com:50621 or 203.0.113.5:50621."
        val addrs = try { java.net.InetAddress.getAllByName(p.first).toList() } catch (e: Exception) { emptyList() }
        if (addrs.isEmpty()) return "The name could not be found. Check the spelling and the internet connection of this device."
        var refused = false
        for (ia in addrs.take(4)) {
            val s = java.net.Socket()
            try {
                s.connect(java.net.InetSocketAddress(ia, p.second), 5000)
                return "Reached ${ia.hostAddress} on port ${p.second}. The address and the port-forward work. This only checks that something answers: the device itself is checked when chat connects."
            } catch (e: java.net.ConnectException) { if ((e.message ?: "").contains("refused", true) || (e.message ?: "").contains("ECONNREFUSED")) refused = true
            } catch (e: Exception) {
            } finally { try { s.close() } catch (e: Exception) { } }
        }
        return if (refused) "The address was found but refused the connection. Is Move It chat open on that device, and is its remote access on?"
            else "No answer within 5 seconds. The router port-forward (to port ${p.second}) or a firewall may be blocking it, the device may be off or offline, or the address may have changed."
    }
}

/** the "Remote access" dialogs of a conversation (Phase 9B, 9B+) */
internal object ChatRemoteUi {
    fun show(a: MainActivity, deviceId: String) {
        val on = ChatRemote.enabled(a)
        val allowed = if (on) ChatRemote.endpoint(a, deviceId) else null
        var msg = if (on) "Remote access is ON (${ChatRemote.remainingText(a)}; then it switches itself off). A device you allow can reach this phone from outside your home or office network. Everything stays end-to-end encrypted, and only paired devices are accepted."
            else "Remote access is OFF. Chat only works inside your local network, and nothing is sent to the internet."
        if (on) msg += if (allowed == null) "\n\nThis device is not allowed remotely." else if (allowed.isEmpty()) "\n\nThis device may connect to this phone remotely. No address is saved for it." else "\n\nThis device is allowed remotely. Saved address: $allowed"
        msg += "\n\nMove It uses no server of its own: to be reachable from outside, the other device needs an address you type (a router port-forward to port ${ChatRemote.DEFAULT_PORT}, or a VPN address). A phone on mobile data usually cannot be reached this way. Turning remote access off closes remote chats and forgets all remote addresses."
        if (!on) msg += "\n\nOpening a port on your router makes it visible on the internet. Only paired and allowed devices get any answer, but open it only when you need it. Remote access switches itself off after the time you pick, and files over remote stay off until you allow them."
        val b = ChatSheet.Builder(a).setTitle("Remote access").setMessage(msg)
            .setDanger(on).setPositiveButton(if (on) "Turn off (revoke)" else "Turn on...") { _, _ -> if (on) ChatRemote.setEnabled(a, false) else pickDuration(a) }
            .setNegativeButton("Close", null)
        if (on) {
            b.setNeutralButton("This device...") { _, _ -> device(a, deviceId, allowed) }
            val box = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; setPadding(a.dp(20), a.dp(4), a.dp(20), 0) }
            box.addView(android.widget.CheckBox(a).apply {
                text = "Allow files over remote access (slow, and uses internet data)"
                isChecked = ChatRemote.filesAllowed(a)
                setOnCheckedChangeListener { _, v -> try { ChatRemote.setFiles(a, v) } catch (e: Exception) { } }
            })
            // automatic router port (Phase 9D): the router is asked to forward the chat port while remote access is on
            val upnpTv = android.widget.TextView(a).apply { text = if (ChatUpnp.status.isNotEmpty()) ChatUpnp.status else "Asks your router to forward port ${ChatRemote.DEFAULT_PORT} to this phone only while remote access is on (a short lease, renewed, removed when it ends). Many routers have UPnP off, a phone on mobile data has no router, and some providers share one address between customers: then it cannot work. Off by default." }
            box.addView(android.widget.CheckBox(a).apply {
                text = "Open the router port automatically (UPnP)"
                isChecked = ChatRemote.upnp(a)
                setOnCheckedChangeListener { _, v -> try { ChatRemote.setUpnp(a, v) } catch (e: Exception) { } }
            })
            box.addView(upnpTv)
            ChatUpnp.onStatus = { a.runOnUiThread { if (ChatUpnp.status.isNotEmpty()) upnpTv.text = ChatUpnp.status } }
            // relay (Phase 9C): a server you run yourself, for devices that cannot reach each other directly
            box.addView(android.widget.TextView(a).apply { text = "Relay server (optional): for devices that cannot connect directly. You run it yourself (tools/relay). It only passes encrypted data and cannot read anything. Both devices need the same address."; setPadding(0, a.dp(12), 0, 0) })
            val relayBox = android.widget.EditText(a).apply { setText(ChatRemote.relay(a)); hint = "relay.example.com:${ChatRemote.DEFAULT_RELAY_PORT} (empty = no relay)"; filters = arrayOf(android.text.InputFilter.LengthFilter(253)) }
            val relayRes = android.widget.TextView(a)
            val save = android.widget.Button(a).apply {
                text = "Save relay"
                setOnClickListener {
                    try { ChatRemote.setRelay(a, relayBox.text.toString()); relayRes.text = if (relayBox.text.toString().isBlank()) "Relay removed." else "Saved. Allowed devices now wait for calls on the relay." }
                    catch (x: Exception) { relayRes.text = x.message ?: "Not saved." }
                }
            }
            val test = android.widget.Button(a).apply {
                text = "Test relay"
                setOnClickListener {
                    isEnabled = false; relayRes.text = "Testing..."
                    val addr = relayBox.text.toString()
                    Thread {
                        val m = try { ChatEngine.testRelay(addr) } catch (x: Exception) { "The test could not run." }
                        a.runOnUiThread { relayRes.text = m; isEnabled = true }
                    }.start()
                }
            }
            val row = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL }
            row.addView(save); row.addView(test)
            box.addView(relayBox); box.addView(row); box.addView(relayRes)
            val scroll = android.widget.ScrollView(a); scroll.addView(box)
            b.setView(scroll)
            b.setOnDismissListener { ChatUpnp.onStatus = null }
        }
        b.show()
    }

    internal fun pickDuration(a: MainActivity, done: () -> Unit = {}) {
        var sel = ChatRemote.DURATIONS.indexOfFirst { it.second == ChatRemote.DEFAULT_MINUTES }.coerceAtLeast(0)
        ChatSheet.Builder(a).setTitle("Turn on remote access for how long?")
            .setSingleChoiceItems(ChatRemote.DURATIONS.map { it.first }.toTypedArray(), sel) { _, i -> sel = i }
            .setPositiveButton("Turn on") { _, _ -> ChatRemote.setEnabled(a, true, ChatRemote.DURATIONS[sel].second); done() }
            .setNegativeButton("Cancel", null).show()
    }

    /** only chooses the duration that the next "Turn on" uses (it turns nothing on) */
    internal fun pickMinutes(a: MainActivity, done: () -> Unit = {}) {
        var sel = ChatRemote.DURATIONS.indexOfFirst { it.second == ChatRemote.armMinutes(a) }.coerceAtLeast(0)
        ChatSheet.Builder(a).setTitle("How long should Global Chat stay on?")
            .setSingleChoiceItems(ChatRemote.DURATIONS.map { it.first }.toTypedArray(), sel) { _, i -> sel = i }
            .setPositiveButton("Save") { _, _ -> try { ChatRemote.setArmMinutes(a, ChatRemote.DURATIONS[sel].second) } catch (e: Exception) { }; done() }
            .setNegativeButton("Cancel", null).show()
    }

    private fun device(a: MainActivity, deviceId: String, allowed: String?) {
        val e = android.widget.EditText(a).apply { setText(allowed ?: ""); hint = "name.example.com:50621 (empty = no address)"; filters = arrayOf(android.text.InputFilter.LengthFilter(253)) }
        val res = android.widget.TextView(a)
        val test = android.widget.Button(a).apply {
            text = "Test address"
            setOnClickListener {
                isEnabled = false; res.text = "Testing..."
                val addr = e.text.toString()
                Thread {
                    val m = try { ChatRemote.test(addr) } catch (x: Exception) { "The test could not run." }
                    a.runOnUiThread { res.text = m; isEnabled = true }
                }.start()
            }
        }
        val box = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; setPadding(a.dp(20), a.dp(4), a.dp(20), 0) }
        box.addView(e); box.addView(test); box.addView(res)
        val b = ChatSheet.Builder(a).setTitle("Allow this device remotely")
            .setMessage("Address to reach this device from outside. Leave it empty to only let it connect to this phone.").setView(box)
            .setPositiveButton("Save") { _, _ ->
                try { ChatRemote.allow(a, deviceId, e.text.toString()) } catch (x: Exception) { android.widget.Toast.makeText(a, x.message ?: "Not saved.", android.widget.Toast.LENGTH_LONG).show() }
            }.setNegativeButton("Cancel", null)
        if (allowed != null) b.setNeutralButton("Stop allowing") { _, _ -> ChatRemote.stop(a, deviceId) }
        b.show()
    }
}
