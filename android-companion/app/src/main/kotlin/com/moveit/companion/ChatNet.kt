package com.moveit.companion

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkRequest
import android.os.Handler
import android.os.Looper
import java.net.Inet4Address
import java.net.NetworkInterface

/** one network of this phone: its name, its kind (ethernet, usb, wifi, wifidirect, other, mobile), its address and the length of its network prefix */
internal class ChatLink(val name: String, val kind: String, val ip: String, val prefix: Int)

/**
 * Local Chat, connection paths (Phase 9A, same rules as ChatNet.cs). Local only: nothing here talks to the internet.
 * It finds the networks of this phone and what kind each is (wired, USB tethering, Wi-Fi, Wi-Fi Direct), puts the saved addresses of a device in a sensible order (an address inside one of OUR
 * networks first, wired before wireless), says which kind of link a live chat uses, and tells the chat when the networks changed so a connection whose own address is gone is closed at once.
 * The kind is guessed from the interface name, which Android does not standardise: an unknown name is "other" and is still used. It cannot make two devices reach each other across a network
 * that separates them (a guest Wi-Fi with client isolation, for example).
 */
internal object ChatNet {
    private fun rank(kind: String) = when (kind) { "ethernet" -> 0; "usb" -> 1; "wifi" -> 2; "wifidirect" -> 3; "other" -> 4; else -> 5 }

    fun label(kind: String) = when (kind) {
        "ethernet" -> "Ethernet (wired)"; "usb" -> "USB tethering"; "wifi" -> "Wi-Fi"; "wifidirect" -> "Wi-Fi Direct"; "routed" -> "local network (routed)"; "remote" -> "Remote (internet)"; "mobile" -> "mobile data"; else -> "local network"
    }

    private fun classify(n: String): String {
        val x = n.lowercase(java.util.Locale.ROOT)
        return when {
            x.startsWith("p2p") -> "wifidirect"
            x.startsWith("wlan") || x.startsWith("swlan") || x.startsWith("ap") -> "wifi"          // ap0, swlan0: this phone's own hotspot is a Wi-Fi network too
            x.startsWith("rndis") || x.startsWith("usb") || x.startsWith("ncm") -> "usb"
            x.startsWith("eth") || x.startsWith("en") -> "ethernet"
            x.startsWith("rmnet") || x.startsWith("ccmni") || x.startsWith("pdp") || x.startsWith("v4-rmnet") -> "mobile"
            else -> "other"
        }
    }

    /** what Android itself says each network is (Wi-Fi, wired), by interface name. Authoritative where it knows; empty when the watcher is not running or Android refuses. */
    @Suppress("DEPRECATION")
    private fun transportKinds(): Map<String, String> {
        val m = cm ?: return emptyMap()
        val res = HashMap<String, String>()
        try {
            for (n in m.allNetworks) {
                val name = m.getLinkProperties(n)?.interfaceName ?: continue
                val caps = m.getNetworkCapabilities(n) ?: continue
                val kind = when {
                    caps.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI) -> "wifi"
                    caps.hasTransport(android.net.NetworkCapabilities.TRANSPORT_ETHERNET) -> if (classify(name) == "usb") "usb" else "ethernet"
                    caps.hasTransport(android.net.NetworkCapabilities.TRANSPORT_CELLULAR) -> "mobile"
                    else -> continue
                }
                res[name] = kind
            }
        } catch (e: Exception) { }
        return res
    }

    /** the private IPv4 networks of this phone that are up right now (mobile data and VPN tunnels are not local networks and are left out) */
    fun links(): List<ChatLink> {
        val res = ArrayList<ChatLink>()
        try {
            val all = NetworkInterface.getNetworkInterfaces() ?: return res
            val known = transportKinds()
            for (ni in java.util.Collections.list(all)) {
                if (!ni.isUp || ni.isLoopback) continue
                val kind = known[ni.name] ?: classify(ni.name)   // Android's own answer first, the name only as a guess
                if (kind == "mobile" || ni.name.startsWith("tun") || ni.name.startsWith("ppp") || ni.name.startsWith("dummy")) continue
                for (ia in ni.interfaceAddresses) {
                    val a = ia.address
                    if (a is Inet4Address && (a.isSiteLocalAddress || a.isLinkLocalAddress) && ia.networkPrefixLength.toInt() in 1..32)
                        res.add(ChatLink(ni.name, kind, a.hostAddress ?: continue, ia.networkPrefixLength.toInt()))
                }
            }
        } catch (e: Exception) { }
        return res
    }

    private fun toInt(ip: String): Long? = try {
        val p = ip.split('.'); if (p.size != 4) null else p.fold(0L) { acc, s -> val v = s.toInt(); if (v !in 0..255) throw NumberFormatException(); (acc shl 8) or v.toLong() }
    } catch (e: Exception) { null }

    private fun inside(l: ChatLink, ip: String): Boolean {
        val a = toInt(l.ip) ?: return false
        val b = toInt(ip) ?: return false
        val mask = if (l.prefix >= 32) 0xFFFFFFFFL else (0xFFFFFFFFL shl (32 - l.prefix)) and 0xFFFFFFFFL
        return (a and mask) == (b and mask)
    }

    /** the saved addresses of a device, best first: inside one of our networks (wired before wireless), then the others in their saved order */
    fun order(saved: List<String>): List<String> {
        val ls = links()
        return saved.withIndex().sortedWith(compareBy<IndexedValue<String>>({ v -> ls.filter { inside(it, v.value) }.minOfOrNull { rank(it.kind) } ?: 9 }, { it.index })).map { it.value }
    }

    /** the kind of link that reaches [remote]: ethernet, usb, wifi, wifidirect, other, or "routed" (not inside any network of this phone) */
    fun kindOf(remote: String): String = links().filter { inside(it, remote) }.minByOrNull { rank(it.kind) }?.kind ?: "routed"

    /** is [ip] still an address of this phone on a network that is up? */
    fun isLocalAddress(ip: String): Boolean = links().any { it.ip == ip }

    // ---- network changes ----
    private val main = Handler(Looper.getMainLooper())
    private var cm: ConnectivityManager? = null
    private var callback: ConnectivityManager.NetworkCallback? = null
    @Volatile private var listener: (() -> Unit)? = null
    private val fire = Runnable { try { listener?.invoke() } catch (e: Exception) { } }

    private fun poke() { main.removeCallbacks(fire); main.postDelayed(fire, 2000) }   // raised once, about 2 seconds after the networks stopped changing

    @Synchronized fun watch(c: Context, onChange: () -> Unit) {
        listener = onChange
        if (callback != null) return
        try {
            val m = c.applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            val cb = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) { poke() }
                override fun onLost(network: Network) { poke() }
                override fun onLinkPropertiesChanged(network: Network, lp: android.net.LinkProperties) { poke() }
            }
            m.registerNetworkCallback(NetworkRequest.Builder().build(), cb)
            cm = m; callback = cb
        } catch (e: Exception) { }   // without it the chat still works: a dead connection is found by the one-minute silence check
    }

    @Synchronized fun unwatch() {
        listener = null
        try { callback?.let { cm?.unregisterNetworkCallback(it) } } catch (e: Exception) { }
        callback = null; cm = null
        main.removeCallbacks(fire)
    }
}
