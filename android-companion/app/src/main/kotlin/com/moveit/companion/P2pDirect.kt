package com.moveit.companion

import android.annotation.SuppressLint
import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.wifi.WifiNetworkSpecifier
import android.net.wifi.WpsInfo
import android.net.wifi.p2p.WifiP2pConfig
import android.net.wifi.p2p.WifiP2pDevice
import android.net.wifi.p2p.WifiP2pManager
import android.os.Build
import android.os.Handler
import android.os.Looper

/**
 * Wi-Fi Direct for Phone to Phone: no shared Wi-Fi, no router and no hotspot needed.
 * RECEIVER: [host] makes a Wi-Fi Direct group (this phone is the group owner, its address is always 192.168.49.1), and gives the network name + password.
 *           They go into the QR code: moveitp2p://192.168.49.1:50508?ssid=...&pass=...  The normal receiver (P2pReceiver, TCP 50508) listens on every network, so it needs no change.
 * SENDER:   [join] connects to that group with a WifiNetworkSpecifier (Android 10+; the system asks the person once) and binds the app to it, then the normal sender (P2pSender)
 *           sends to 192.168.49.1. [leave] gives the connection back. The transfer itself is the same MIP4 encrypted channel with the same 4-digit code.
 * NOT TESTED on real phones yet: some phones refuse a normal Wi-Fi connection to a Wi-Fi Direct group; the screens then say so and the other ways (same Wi-Fi, hotspot, QR, address) stay.
 */
object P2pDirect {
    const val GO_IP = "192.168.49.1"
    private var mgr: WifiP2pManager? = null
    private var ch: WifiP2pManager.Channel? = null
    private var cb: ConnectivityManager.NetworkCallback? = null
    private val ui = Handler(Looper.getMainLooper())

    fun permission(): String = if (Build.VERSION.SDK_INT >= 33) android.Manifest.permission.NEARBY_WIFI_DEVICES else android.Manifest.permission.ACCESS_FINE_LOCATION

    /** [result] is called on the main thread: (network name, password, "") or (null, null, reason) */
    @SuppressLint("MissingPermission")
    fun host(ctx: Context, result: (String?, String?, String) -> Unit) {
        val app = ctx.applicationContext
        if (!P2pData.has(app, permission())) { result(null, null, "Allow \"Nearby devices\" first."); return }
        try {
            val m = app.getSystemService(Context.WIFI_P2P_SERVICE) as? WifiP2pManager
            if (m == null) { result(null, null, "This phone has no Wi-Fi Direct."); return }
            val c = m.initialize(app, Looper.getMainLooper(), null)
            mgr = m; ch = c
            fun read() {
                try {
                    m.requestGroupInfo(c) { g ->
                        val name = g?.networkName; val pass = g?.passphrase
                        if (name != null && pass != null) result(name, pass, "") else result(null, null, "Could not read the Wi-Fi Direct group. Turn Wi-Fi on and try again.")
                    }
                } catch (e: Exception) { result(null, null, "Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
            }
            fun create() {
                try {
                    m.createGroup(c, object : WifiP2pManager.ActionListener {
                        override fun onSuccess() { ui.postDelayed({ read() }, 800L) }
                        override fun onFailure(reason: Int) { result(null, null, "Wi-Fi Direct could not start (code $reason). Turn Wi-Fi on, then try again.") }
                    })
                } catch (e: Exception) { result(null, null, "Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
            }
            // an old group of ours would block a new one: remove it first (success or failure, then create)
            m.removeGroup(c, object : WifiP2pManager.ActionListener {
                override fun onSuccess() { create() }
                override fun onFailure(reason: Int) { create() }
            })
        } catch (e: Exception) { result(null, null, "Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
    }

    @SuppressLint("MissingPermission")
    fun stopHost() {
        val m = mgr; val c = ch
        mgr = null; ch = null
        if (m != null && c != null) { try { m.removeGroup(c, null) } catch (e: Exception) { } }
    }

    /** connects this phone to the receiver's group. [done] runs on the main thread: (true, "") when the link is ready, else (false, reason). */
    @SuppressLint("NewApi")
    fun join(ctx: Context, ssid: String, pass: String, done: (Boolean, String) -> Unit) {
        if (Build.VERSION.SDK_INT < 29) { done(false, "Wi-Fi Direct sending needs Android 10 or newer. Use the same Wi-Fi or a hotspot instead."); return }
        leave(ctx)
        try {
            val cm = ctx.applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            val spec = WifiNetworkSpecifier.Builder().setSsid(ssid).setWpa2Passphrase(pass).build()
            val req = NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET).setNetworkSpecifier(spec).build()
            val callback = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) { try { cm.bindProcessToNetwork(network) } catch (e: Exception) { }; ui.post { done(true, "") } }
                override fun onUnavailable() { ui.post { done(false, "The other phone could not be reached. Keep both phones close, and check that the other phone still shows its QR code.") } }
            }
            cb = callback
            cm.requestNetwork(req, callback, 30000)
        } catch (e: Exception) { done(false, "Could not join the other phone: " + (e.message ?: "unknown error")) }
    }

    fun leave(ctx: Context) {
        val callback = cb ?: return
        cb = null
        try {
            val cm = ctx.applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            cm.bindProcessToNetwork(null)
            cm.unregisterNetworkCallback(callback)
        } catch (e: Exception) { }
    }

    // ---- sender without a QR code: look for phones that started "Wi-Fi Direct" (they are group owners), ask to connect, wait for the link ----
    @Volatile private var searchGen = 0

    /** looks for nearby Wi-Fi Direct devices for about 14 seconds; [onList] (main thread) gets the whole current list again and again; [onEnd] runs at the end or on a problem (text = reason or ""). */
    @SuppressLint("MissingPermission")
    fun findPeers(ctx: Context, onList: (List<WifiP2pDevice>) -> Unit, onEnd: (String) -> Unit) {
        val app = ctx.applicationContext
        if (!P2pData.has(app, permission())) { onEnd("Allow \"Nearby devices\" first."); return }
        val my = ++searchGen
        try {
            val m = app.getSystemService(Context.WIFI_P2P_SERVICE) as? WifiP2pManager
            if (m == null) { onEnd("This phone has no Wi-Fi Direct."); return }
            val c = ch ?: m.initialize(app, Looper.getMainLooper(), null)
            mgr = m; ch = c
            m.discoverPeers(c, object : WifiP2pManager.ActionListener {
                override fun onSuccess() {
                    var round = 0
                    val poll = object : Runnable {
                        override fun run() {
                            if (my != searchGen) return
                            try { m.requestPeers(c) { list -> if (my == searchGen) onList(list.deviceList.toList()) } } catch (e: Exception) { }
                            round++
                            if (round < 7) ui.postDelayed(this, 2000L) else if (my == searchGen) onEnd("")
                        }
                    }
                    ui.postDelayed(poll, 1500L)
                }
                override fun onFailure(reason: Int) { if (my == searchGen) onEnd("Wi-Fi Direct search failed (code $reason). Turn Wi-Fi on and try again.") }
            })
        } catch (e: Exception) { onEnd("Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
    }

    fun stopFind() { searchGen++ }

    /** asks [dev] to connect (the other phone shows a system question). [done] (main thread): (address of the group owner, "") or (null, reason). */
    @SuppressLint("MissingPermission")
    fun connectTo(ctx: Context, dev: WifiP2pDevice, done: (String?, String) -> Unit) {
        val m = mgr; val c = ch
        if (m == null || c == null) { done(null, "Search for the phone first."); return }
        val my = ++searchGen
        try {
            val cfg = WifiP2pConfig()
            cfg.deviceAddress = dev.deviceAddress
            cfg.wps.setup = WpsInfo.PBC
            m.connect(c, cfg, object : WifiP2pManager.ActionListener {
                override fun onSuccess() {
                    var tries = 0
                    val wait = object : Runnable {
                        override fun run() {
                            if (my != searchGen) return
                            try {
                                m.requestConnectionInfo(c) { info ->
                                    if (my != searchGen) return@requestConnectionInfo
                                    val ip = info?.groupOwnerAddress?.hostAddress
                                    if (info != null && info.groupFormed && ip != null) { searchGen++; done(ip, "") }
                                    else { tries++; if (tries < 30) ui.postDelayed(this, 1000L) else done(null, "The other phone did not accept in time. Keep both phones close and try again.") }
                                }
                            } catch (e: Exception) { done(null, "Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
                        }
                    }
                    ui.postDelayed(wait, 1000L)
                }
                override fun onFailure(reason: Int) { done(null, "Could not connect (code $reason). Ask the other phone to tap Start Wi-Fi Direct again.") }
            })
        } catch (e: Exception) { done(null, "Wi-Fi Direct is not available: " + (e.message ?: "unknown error")) }
    }

    @SuppressLint("MissingPermission")
    fun disconnect() {
        searchGen++
        val m = mgr; val c = ch
        if (m != null && c != null) { try { m.removeGroup(c, null) } catch (e: Exception) { } }
    }
}
