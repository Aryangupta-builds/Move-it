package com.moveit.companion

import android.content.Context
import java.io.ByteArrayOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket

/**
 * Local Chat, optional automatic router port (Phase 9D, same rules as ChatUpnp.cs). OFF by default and only possible while remote access is ON: it is a separate switch in the remote access dialog.
 * It asks the home router (UPnP, the standard "Internet Gateway Device" protocol) to forward ONE port (the chat port) to this phone, so a paired device outside the home can connect directly
 * without a relay or a manual port-forward. It never talks to anything outside the local network (only to the router, found on a private address), it uses no server of its own, and it asks for a
 * short lease (at most 10 minutes, renewed while remote access is on), so a crash cannot leave the port open for long. The mapping is removed when remote access ends or is turned off, when this
 * switch is turned off, or when chat stops. Routers that only offer permanent mappings are NOT used. The answers of the router are untrusted: only a private router address that matches the one
 * that answered is contacted, replies are size limited, and the XML is read with a pull parser (no entities or DTDs are followed).
 * Honest limits: many routers have UPnP off, and some providers give several customers one shared address (CGNAT); a phone on mobile data has no router at all. The status says so.
 */
internal object ChatUpnp {
    /** what is going on, in words for the person (empty = not used) */
    @Volatile var status: String = ""
        private set
    @Volatile var onStatus: (() -> Unit)? = null
    private fun setStatus(s: String) { if (status == s) return; status = s; try { onStatus?.invoke() } catch (e: Exception) { } }

    private class Run { @Volatile var stop = false; @Volatile var thread: Thread? = null }
    private class Gw(val host: String, val port: Int, val path: String, val service: String, val local: String)
    private val gate = Any()
    private var run: Run? = null

    /** starts or stops the mapping to match the settings: [chatRunning] and remote access ON and this switch ON. Called whenever any of that changes. */
    fun refresh(c: Context, chatRunning: Boolean) {
        val app = c.applicationContext
        val want = chatRunning && ChatRemote.upnp(app)
        synchronized(gate) {
            if (want && run != null) return
            if (!want) {
                val old = run
                if (old != null) { run = null; old.stop = true; old.thread?.interrupt() } else setStatus("")   // the loop removes the mapping
                return
            }
            val r = Run(); run = r
            val t = Thread({ loop(app, r) }, "moveit-chat-upnp"); r.thread = t; t.start()
        }
    }

    /** the network changed: the router or this phone's address may be different now, so the mapping is made again */
    fun restart(c: Context, chatRunning: Boolean) {
        synchronized(gate) { val old = run; if (old != null) { run = null; old.stop = true; old.thread?.interrupt() } }
        refresh(c, chatRunning)
    }

    private fun leaseSeconds(c: Context): Long {
        val left = ChatRemote.remainingMs(c) / 1000
        return if (left <= 0) 0 else minOf(600L, left + 30)   // never longer than remote access itself lasts, and never more than 10 minutes
    }

    private fun nap(r: Run, ms: Long) { var w = 0L; while (w < ms && !r.stop) { Thread.sleep(500); w += 500 } }

    private fun loop(c: Context, r: Run) {
        var gw: Gw? = null; var added = false; var backoff = 5000L; val port = ChatRemote.DEFAULT_PORT
        try {
            while (!r.stop) {
                try {
                    if (gw == null) { setStatus("Looking for the router..."); gw = discover(c, r) }
                    val g = gw
                    if (g == null) {
                        setStatus(if (localAddresses().isEmpty()) "This phone has no Wi-Fi or cable connection (mobile data has no router), so there is nothing to ask." else "No router with UPnP was found. Turn UPnP on in the router, or open the port by hand (port $port).")
                        nap(r, backoff); backoff = minOf(backoff * 2, 120_000L); continue
                    }
                    val secs = leaseSeconds(c)
                    if (secs <= 0) break   // remote access is over
                    val args = "<NewRemoteHost></NewRemoteHost><NewExternalPort>$port</NewExternalPort><NewProtocol>TCP</NewProtocol><NewInternalPort>$port</NewInternalPort><NewInternalClient>${g.local}</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>Move It chat</NewPortMappingDescription><NewLeaseDuration>$secs</NewLeaseDuration>"
                    val (err, _) = call(g, "AddPortMapping", args)
                    if (err != 0) {
                        setStatus(explain(err)); if (err < 0 || err == 725) gw = null   // not reachable now, or only permanent mappings: look again later, never use a permanent one
                        nap(r, backoff); backoff = minOf(backoff * 2, 120_000L); continue
                    }
                    added = true; backoff = 5000L
                    val ext = try { val (e2, body) = call(g, "GetExternalIPAddress", ""); if (e2 == 0) tagText(body, "NewExternalIPAddress") else null } catch (e: Exception) { null }
                    setStatus(describe(ext, port))
                    nap(r, maxOf(30L, secs / 2) * 1000L)   // renewed halfway through the lease
                } catch (e: InterruptedException) { break
                } catch (e: Exception) {
                    gw = null; setStatus("The router did not answer.")
                    try { nap(r, backoff) } catch (x: InterruptedException) { break }
                    backoff = minOf(backoff * 2, 120_000L)
                }
            }
        } finally {
            val last = synchronized(gate) { val l = run == null || run === r; if (run === r) run = null; l }   // a newer run (network change) makes its own mapping
            val g = gw
            if (added && g != null && last) {
                try { call(g, "DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>$port</NewExternalPort><NewProtocol>TCP</NewProtocol>") } catch (e: Exception) { }
            }
            if (last) setStatus("")
        }
    }

    private fun describe(ext: String?, port: Int): String {
        val p = ext?.split(".")?.mapNotNull { it.toIntOrNull() }
        if (p == null || p.size != 4) return "Router port $port is open (the router did not tell its public address)."
        val shared = p[0] == 10 || (p[0] == 172 && p[1] in 16..31) || (p[0] == 192 && p[1] == 168) || (p[0] == 100 && p[1] in 64..127)
        return if (shared) "The router opened port $port, but its address ($ext) is not a public one: your internet provider shares one address between customers, so nobody outside can reach it. Use a relay or a VPN."
        else "Router port $port is open. From outside, this phone is $ext:$port. It closes when remote access ends."
    }

    private fun explain(err: Int): String = when (err) {
        -1 -> "The router did not answer."
        718 -> "That port is already used by another device on the network."
        725 -> "The router only allows permanent port mappings. Move It does not use those."
        606, 729 -> "The router does not allow this (UPnP control is probably disabled)."
        else -> "The router refused the request (code $err)."
    }

    // ---- finding the router ----

    private fun localAddresses(): List<String> {
        val out = ArrayList<String>()
        try {
            for (n in NetworkInterface.getNetworkInterfaces()) {
                if (!n.isUp || n.isLoopback || n.isVirtual || n.isPointToPoint) continue   // Wi-Fi or a cable only: mobile data and VPNs have no router to ask
                for (a in n.inetAddresses) if (a is Inet4Address && a.isSiteLocalAddress) out.add(a.hostAddress ?: continue)
            }
        } catch (e: Exception) { }
        return out.take(4)
    }

    private fun discover(c: Context, r: Run): Gw? {
        for (local in localAddresses()) {
            if (r.stop) return null
            try { val g = discoverOn(c, local, r); if (g != null) return g } catch (e: Exception) { }
        }
        return null
    }

    /** Wi-Fi drops multicast answers on many phones unless a multicast lock is held: it is held only while looking for the router */
    private fun discoverOn(c: Context, local: String, r: Run): Gw? {
        val lock = try { (c.applicationContext.getSystemService(Context.WIFI_SERVICE) as android.net.wifi.WifiManager).createMulticastLock("moveit-upnp").apply { setReferenceCounted(false); acquire() } } catch (e: Exception) { null }
        try { return discoverSocket(local, r) } finally { try { lock?.release() } catch (e: Exception) { } }
    }

    private fun discoverSocket(local: String, r: Run): Gw? {
        DatagramSocket(0, InetAddress.getByName(local)).use { s ->
            for (version in listOf("1", "2")) {
                val msg = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:$version\r\n\r\n".toByteArray(Charsets.US_ASCII)
                s.send(DatagramPacket(msg, msg.size, InetAddress.getByName("239.255.255.250"), 1900))
            }
            val end = System.currentTimeMillis() + 3000; var tried = 0
            val buf = ByteArray(2048)
            while (!r.stop && System.currentTimeMillis() < end && tried < 4) {
                s.soTimeout = maxOf(100L, end - System.currentTimeMillis()).toInt()
                val p = DatagramPacket(buf, buf.size)
                try { s.receive(p) } catch (e: java.net.SocketTimeoutException) { break }
                val from = p.address?.hostAddress ?: continue
                if (!ChatPairNet.isPrivateIp(from)) continue   // only a device on a private network is ever asked
                val text = String(p.data, 0, p.length, Charsets.US_ASCII)
                val loc = header(text, "LOCATION") ?: continue
                val u = try { java.net.URI(loc) } catch (e: Exception) { continue }
                if (u.scheme != "http" || u.host != from) continue   // the description must come from the very device that answered
                tried++
                val g = describeGateway(u, from, local)
                if (g != null) return g
            }
        }
        return null
    }

    private fun header(text: String, name: String): String? {
        for (l in text.split('\n')) {
            val i = l.indexOf(':')
            if (i > 0 && l.substring(0, i).trim().equals(name, ignoreCase = true)) return l.substring(i + 1).trim()
        }
        return null
    }

    private fun pathOf(u: java.net.URI): String = (u.rawPath?.ifEmpty { "/" } ?: "/") + (if (u.rawQuery != null) "?" + u.rawQuery else "")

    private fun describeGateway(u: java.net.URI, router: String, local: String): Gw? {
        val port = if (u.port > 0) u.port else 80
        val (code, body) = http(router, port, "GET ${pathOf(u)} HTTP/1.0\r\nHost: $router:$port\r\nConnection: close\r\n\r\n") ?: return null
        if (code !in 200..299) return null
        val tags = parseTags(body) ?: return null
        val baseText = tags.firstOrNull { it.first == "URLBase" }?.second
        val base = try { val b = java.net.URI(baseText ?: ""); if (b.scheme == "http" && b.host != null) b else u } catch (e: Exception) { u }
        var i = 0
        while (i < tags.size) {
            if (tags[i].first == "<service") {
                var type = ""; var ctl = ""
                var j = i + 1
                while (j < tags.size && tags[j].first != "<service") {
                    if (tags[j].first == "serviceType" && type.isEmpty()) type = tags[j].second
                    if (tags[j].first == "controlURL" && ctl.isEmpty()) ctl = tags[j].second
                    j++
                }
                if (type == "urn:schemas-upnp-org:service:WANIPConnection:1" || type == "urn:schemas-upnp-org:service:WANIPConnection:2" || type == "urn:schemas-upnp-org:service:WANPPPConnection:1") {
                    val cu = try { base.resolve(ctl) } catch (e: Exception) { null }
                    if (cu != null && ctl.isNotEmpty() && cu.scheme == "http" && cu.host == router) return Gw(router, if (cu.port > 0) cu.port else 80, pathOf(cu), type, local)   // the control address must be the router itself
                }
            }
            i++
        }
        return null
    }

    /** the text of every element in document order, with ("<service", "") at the start of each service element. null when it is not valid XML. */
    private fun parseTags(xml: String): List<Pair<String, String>>? {
        try {
            val p = android.util.Xml.newPullParser()
            p.setInput(java.io.StringReader(xml))
            val out = ArrayList<Pair<String, String>>(); var name = ""; var n = 0
            var ev = p.eventType
            while (ev != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) {
                if (++n > 5000) return null
                when (ev) {
                    org.xmlpull.v1.XmlPullParser.START_TAG -> { name = (p.name ?: "").substringAfter(':'); if (name == "service") out.add(Pair("<service", "")) }
                    org.xmlpull.v1.XmlPullParser.TEXT -> { val t = (p.text ?: "").trim(); if (t.isNotEmpty() && name.isNotEmpty()) out.add(Pair(name, t)) }
                    org.xmlpull.v1.XmlPullParser.END_TAG -> name = ""
                }
                ev = p.next()
            }
            return out
        } catch (e: Exception) { return null }
    }

    private fun tagText(xml: String, name: String): String? = parseTags(xml)?.firstOrNull { it.first == name }?.second

    /** one SOAP action. First = 0 when done, -1 when there is no (usable) answer, otherwise the UPnP error code of the router. */
    private fun call(g: Gw, action: String, args: String): Pair<Int, String> {
        val body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:$action xmlns:u=\"${g.service}\">$args</u:$action></s:Body></s:Envelope>"
        val req = "POST ${g.path} HTTP/1.0\r\nHost: ${g.host}:${g.port}\r\nContent-Type: text/xml; charset=\"utf-8\"\r\nSOAPAction: \"${g.service}#$action\"\r\nContent-Length: ${body.toByteArray(Charsets.UTF_8).size}\r\nConnection: close\r\n\r\n$body"
        val (code, resp) = http(g.host, g.port, req) ?: return Pair(-1, "")
        if (code in 200..299) return Pair(0, resp)
        val ec = tagText(resp, "errorCode")?.toIntOrNull()
        return Pair(if (ec != null && ec > 0) ec else -1, resp)
    }

    /** a very small HTTP/1.0 client over a plain socket to a private address (no redirects, answers over 256 KB are dropped). null = no usable answer. */
    private fun http(host: String, port: Int, req: String): Pair<Int, String>? {
        var result: Pair<Int, String>? = null
        try {
            Socket().use { s ->
                s.soTimeout = 5000
                s.connect(InetSocketAddress(host, port), 4000)
                val os = s.getOutputStream(); os.write(req.toByteArray(Charsets.UTF_8)); os.flush()
                val inp = s.getInputStream(); val out = ByteArrayOutputStream(); val buf = ByteArray(4096)
                var headEnd = -1; var want = -1
                while (true) {
                    val n = inp.read(buf); if (n < 0) break
                    out.write(buf, 0, n)
                    if (out.size() > 262144) return@use
                    if (headEnd < 0) {
                        val t = out.toString("ISO-8859-1"); val i = t.indexOf("\r\n\r\n")
                        if (i >= 0) { headEnd = i + 4; want = Regex("(?i)content-length:\\s*(\\d+)").find(t.substring(0, i))?.groupValues?.get(1)?.toIntOrNull() ?: -1 }
                    }
                    if (headEnd >= 0 && want >= 0 && out.size() - headEnd >= want) break
                }
                if (headEnd < 0) return@use
                val bytes = out.toByteArray()
                val head = String(bytes, 0, headEnd, Charsets.ISO_8859_1)
                val code = head.substringBefore("\r\n").split(" ").getOrNull(1)?.toIntOrNull() ?: return@use
                result = Pair(code, String(bytes, headEnd, bytes.size - headEnd, Charsets.UTF_8))
            }
        } catch (e: Exception) { }
        return result
    }
}
