package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.InputType
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONException
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Phase B3: the quiet radar of the device search. Still rings, two soft rings that grow while a search is running, this device in the middle.
 * It draws NO device positions and NO signal strength (the protocols do not give any): found devices are only in the list.
 * Animation stops when the search ends, when the view is not on screen and with "remove animations".
 */
class RadarView(c: Context) : View(c) {
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val reduced = reducedMotion(c)
    private val d = resources.displayMetrics.density
    private val tabletSize = resources.configuration.smallestScreenWidthDp >= 600

    var sweep = false   // Receive screen: the small radar of the Windows app (3 light rings and one slow sweep)
    private var sweepShader: android.graphics.SweepGradient? = null

    var scanning = false
        set(v) { if (field != v) { field = v; invalidate() } }

    override fun onDraw(g: Canvas) {
        val cx = width / 2f; val cy = height / 2f
        val r = minOf(width, height) / 2f - 2f * d
        if (r <= 8f * d) return
        if (sweep) { drawSweep(g, cx, cy, r); return }
        p.style = Paint.Style.STROKE; p.strokeWidth = 1f * d
        for (i in 1..3) { p.color = Theme.line; g.drawCircle(cx, cy, r * i / 3, p) }
        if (scanning && !reduced) {
            val now = SystemClock.uptimeMillis()
            p.strokeWidth = 2f * d
            for (i in 0..1) {
                val k = ((now % 2800L) / 2800f + i * 0.5f) % 1f
                p.color = Theme.acc; p.alpha = ((1f - k) * 110f).toInt()
                g.drawCircle(cx, cy, r * (0.18f + 0.82f * k), p)
            }
        }
        // this device in the middle: accent disc with a small white phone / tablet shape
        p.style = Paint.Style.FILL
        p.color = Theme.acc; g.drawCircle(cx, cy, 24f * d, p)
        p.color = Color.WHITE
        val w = (if (tabletSize) 17f else 11f) * d
        val h = (if (tabletSize) 13f else 18f) * d
        g.drawRoundRect(cx - w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f, 2.5f * d, 2.5f * d, p)
        p.color = Theme.acc
        g.drawRoundRect(cx - w / 2f + 1.6f * d, cy - h / 2f + 2.2f * d, cx + w / 2f - 1.6f * d, cy + h / 2f - 2.2f * d, 1.2f * d, 1.2f * d, p)
        if (scanning && !reduced && isShown) postInvalidateOnAnimation()   // at the display's refresh rate
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) { sweepShader = null }

    private fun drawSweep(g: Canvas, cx: Float, cy: Float, r: Float) {
        val acc = Theme.acc and 0x00FFFFFF
        // no tinted disc behind the rings: the radar stays the same colour as the screen (black in dark mode)
        p.style = Paint.Style.STROKE; p.strokeWidth = 1f * d; p.color = Theme.line
        g.drawCircle(cx, cy, r * 0.43f, p); g.drawCircle(cx, cy, r * 0.71f, p); g.drawCircle(cx, cy, r, p)
        p.style = Paint.Style.FILL
        if (scanning && !reduced) {
            // a 60 degree wedge, faint at its tail and clear at its front; one turn in 4 seconds
            val shader = sweepShader ?: android.graphics.SweepGradient(cx, cy, intArrayOf(acc, acc or 0x66000000, acc), floatArrayOf(0f, 1f / 6f, 1f)).also { sweepShader = it }
            g.save()
            g.rotate((SystemClock.uptimeMillis() % 4000L) * 360f / 4000f - 90f, cx, cy)
            p.color = Color.BLACK; p.shader = shader
            g.drawArc(cx - r, cy - r, cx + r, cy + r, 0f, 60f, true, p)
            p.shader = null
            g.restore()
        }
        // this device in the middle
        val disc = minOf(38f * d, r * 0.28f)
        p.color = Theme.acc; g.drawCircle(cx, cy, disc, p)
        val s = disc / (24f * d)
        val w = (if (tabletSize) 19f else 12f) * d * s
        val h = (if (tabletSize) 14f else 20f) * d * s
        p.color = Color.WHITE; g.drawRoundRect(cx - w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f, 3f * d, 3f * d, p)
        p.color = Theme.acc; g.drawRoundRect(cx - w / 2f + 2f * d, cy - h / 2f + 2.6f * d, cx + w / 2f - 2f * d, cy + h / 2f - 2.6f * d, 1.5f * d, 1.5f * d, p)
        if (scanning && !reduced && isShown) postInvalidateOnAnimation()
    }
}

/**
 * Phase B3: SEND > device discovery. Opens after "Continue" on the file screen and starts looking at once:
 *  - Windows laptops: UDP "MOVEIT-NEARBY?" to port 50509 (the same question the first screen asks), the laptop answers with its name, port and whether its Receive page is open ("ready").
 *  - Android phones: the existing P2pDiscovery.find ("MOVEIT-P2P?"), only phones that are on their Receive page answer.
 * Only what these answers say is shown. Nothing is invented: no signal, no distance, no fake devices.
 * The search stops by itself (25 s, or 6 s after the first device) and when the screen is left; "Retry scan" starts it again.
 * Pairing, Allow / Deny, the 4-digit code and every transfer step are the existing ones (Phase B4 improves them).
 * Fallbacks: scan a QR code (laptop pairing QR or Move It phone QR), type an address / the laptop code, Wi-Fi Direct, USB cable, share with a link.
 */
class SendDiscoverUi(private val a: MainActivity, private val host: LinearLayout,
                     private val onBack: () -> Unit, private val onCancel: () -> Unit, private val onLink: () -> Unit) {

    private class Dev(val ip: String, val windows: Boolean, var name: String, var port: Int, var ready: Boolean, var seen: Long)

    private val ui = Handler(Looper.getMainLooper())
    private val devs = LinkedHashMap<String, Dev>()   // main thread only; key = "w" / "a" + address
    private var root: LinearLayout? = null
    private var moreBox: LinearLayout? = null
    private var manualBox: LinearLayout? = null
    private var statusV: TextView? = null
    private var noteV: TextView? = null
    private var radar: DeviceRadarView? = null   // Phase 7: the radar with one circle per device (replaces the old list)
    private var retryBtn: Button? = null
    private var moreToggle: Button? = null
    private var multiMode = false                 // Phase 9: "Select several phones": a tap ticks a phone instead of sending at once
    private val picks = LinkedHashSet<String>()   // keys of the ticked phones
    private var multiBtn: Button? = null
    private var multiSend: Button? = null

    private var gen = 0                       // grows with every search and when one ends: late answers of an old search are dropped
    private var stop = AtomicBoolean(true)
    private var scanning = false
    private var scanned = false               // at least one search has ended
    private var paused = false
    private var scanStart = 0L
    private var stoppedAt = 0L
    private var deadline = 0L
    private var foundFirst = false
    private var connectingKey: String? = null
    private var extra = ""                    // a line that explains the last problem
    private var manualOpen = false
    private var moreForce: Boolean? = null    // null = automatic (open when nothing was found)

    private fun plural(n: Int) = if (n == 1) "1 device found" else "$n devices found"
    private fun keyOf(d: Dev) = (if (d.windows) "w" else "a") + d.ip

    fun build() {
        current?.let { if (it !== this) it.endScan(false) }
        current = this
        val r = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        host.addView(r, LinearLayout.LayoutParams(-1, -2))
        root = r

        val n = SendSelection.items.size
        r.addView(a.label("Choose a device", 28f, Theme.ink, true).apply { gravity = Gravity.CENTER }, a.lp(top = 8))
        r.addView(a.label("Open MOVE IT on the other device, on the same Wi-Fi.", 14f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 4, bottom = 12))
        // what goes along: count and total size of the chosen files (the same numbers as the file screen)
        val chip = LinearLayout(a).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            setPadding(a.dp(14), a.dp(8), a.dp(16), a.dp(8))
            background = GradientDrawable().apply { cornerRadius = a.dp(20).toFloat(); setColor(Theme.field) }
            contentDescription = "Sending " + (if (n == 1) "1 file" else "$n files") + ", " + a.fmtBytes(SendSelection.totalBytes())
        }
        chip.addView(GlyphIcon(a, "file").apply { tint = Theme.acc }, LinearLayout.LayoutParams(a.dp(18), a.dp(18)).also { it.marginEnd = a.dp(8) })
        chip.addView(a.label("Sending " + (if (n == 1) "1 file" else "$n files") + "  \u2022  " + a.fmtBytes(SendSelection.totalBytes()), 13f, Theme.ink, true))
        r.addView(chip, a.lp(w = -2, bottom = 20).also { it.gravity = Gravity.CENTER_HORIZONTAL })

        r.addView(buildRadarCard(), a.lp(bottom = 8))
        r.addView(buildListColumn(), a.lp(bottom = 4))

        
        start()
    }

    // left: the radar, what is happening, Retry scan, QR, manual connection
    private fun buildRadarCard(): View {
        val card = a.section()
        val rd = DeviceRadarView(a).apply { actionVerb = "Send to "; onChosen = { k -> onCircle(k) } }
        radar = rd
        card.addView(rd, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        val sv = a.label("", 17f, Theme.ink, true).apply { gravity = Gravity.CENTER }
        statusV = sv
        card.addView(sv, a.lp(top = 8))
        val nv = a.label("", 13f, Theme.grey).apply { gravity = Gravity.CENTER }
        noteV = nv
        card.addView(nv, a.lp(top = 4, bottom = 4))
        val retry = a.primaryButton("Retry scan") { if (!scanning && connectingKey == null) start() }
        retryBtn = retry
        card.addView(retry)
        card.addView(a.ghostButton("Scan QR code") { endScan(true); a.scanSendQr() })
        card.addView(a.ghostButton("Connect manually") { manualOpen = !manualOpen; drawManual() })
        val mb = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        manualBox = mb
        card.addView(mb)
        return card
    }

    // right: the devices that answered, then the less common ways to connect
    private fun buildListColumn(): View {
        val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        val list = a.section()
        list.addView(a.label("Send to several phones", 15f, Theme.ink, true))
        list.addView(a.label("Tap a circle on the radar to send to one device. Long-press a circle to see its full name.", 12f, Theme.grey), a.lp(top = 2))
        val sel = a.ghostButton("Select several phones") { multiMode = !multiMode; picks.clear(); extra = ""; drawList(); updateStatus(); drawMulti() }
        multiBtn = sel
        list.addView(sel)
        val ms = a.primaryButton("Tick the phones to send to") { sendPicked() }
        ms.visibility = View.GONE
        multiSend = ms
        list.addView(ms)
        col.addView(list, a.lp(bottom = 4))
        val toggle = a.ghostButton("More ways to connect") {
            val shown = moreShown()
            moreForce = !shown
            drawMore()
        }
        moreToggle = toggle
        col.addView(toggle)
        val mb = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        moreBox = mb
        col.addView(mb)
        return col
    }

    // ---------------- search ----------------
    fun start() {
        if (connectingKey != null) return
        stop.set(true)
        val g = ++gen
        val st = AtomicBoolean(false); stop = st
        val now = SystemClock.elapsedRealtime()
        scanning = true; scanned = false; scanStart = now; deadline = now + SCAN_MS; foundFirst = false; extra = ""; moreForce = null
        radar?.scanning = true
        drawList(); updateStatus(); drawMore()
        Thread { windowsLoop(g, st) }.also { it.isDaemon = true }.start()
        Thread { androidLoop(g, st) }.also { it.isDaemon = true }.start()
        tick(g, "")
    }

    /** the screen is not in front any more (home button, another app): stop looking */
    fun pause() { if (scanning) { paused = true; endScan(false) } }

    /** the app is back: look again, but only when this screen is still the one in front */
    fun resume() { if (paused) { paused = false; if (alive() && connectingKey == null) start() } }

    private fun alive(): Boolean {
        val r = root ?: return false
        return current === this && r.isAttachedToWindow && r.isShown
    }

    private fun endScan(redraw: Boolean) {
        stop.set(true)
        gen++
        if (scanning) { scanning = false; stoppedAt = SystemClock.elapsedRealtime(); scanned = true }
        radar?.scanning = false
        if (redraw) { drawList(); updateStatus(); drawMore() }
    }

    private fun tick(g: Int, sig: String) {
        ui.postDelayed({
            if (g != gen || !scanning) return@postDelayed
            if (!alive()) { endScan(false); return@postDelayed }
            val now = SystemClock.elapsedRealtime()
            if (now >= deadline) { endScan(true); return@postDelayed }
            val s2 = devs.values.joinToString(",") { keyOf(it) + state(it, now) }
            if (s2 != sig) { drawList(); updateStatus() }
            tick(g, s2)
        }, 500L)
    }

    // Windows laptops: same question and port as the first screen
    private fun windowsLoop(g: Int, st: AtomicBoolean) {
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(null as java.net.SocketAddress?)
            s.reuseAddress = true; s.bind(InetSocketAddress(0)); s.broadcast = true; s.soTimeout = 500
            val q = "MOVEIT-NEARBY?".toByteArray(Charsets.US_ASCII); val buf = ByteArray(1024)
            val targets = P2p.broadcasts()
            var lastSend = 0L
            while (!st.get()) {
                val now = SystemClock.elapsedRealtime()
                if (now - lastSend >= 2000L) {
                    lastSend = now
                    for (t in targets) { try { s.send(DatagramPacket(q, q.size, t, 50509)) } catch (e: Exception) { } }
                }
                try {
                    val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                    val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                    val ip = pk.address.hostAddress
                    if (j.optString("app") == "moveit" && ip != null) {
                        val name = j.optString("name", "Windows laptop").take(60)
                        val port = j.optInt("port", 50507); val ready = j.optBoolean("ready")
                        ui.post { if (g == gen) seen(true, ip, name, port, ready) }
                    }
                } catch (e: SocketTimeoutException) { } catch (e: JSONException) { }
            }
        } catch (e: Exception) { } finally { try { s?.close() } catch (e: Exception) { } }
    }

    // Android phones: the existing phone-to-phone search, round after round until the search ends
    private fun androidLoop(g: Int, st: AtomicBoolean) {
        val mine = P2p.localIps()
        while (!st.get()) {
            idlePhones(g, mine)
            val t0 = SystemClock.elapsedRealtime()
            P2pDiscovery.find(2500, { f -> if (f.ip !in mine) ui.post { if (g == gen) seen(false, f.ip, f.name, f.port, true) } }, st)
            if (!st.get() && SystemClock.elapsedRealtime() - t0 < 1000L) { try { Thread.sleep(1000L) } catch (e: InterruptedException) { return } }   // the network was not usable: do not spin
        }
    }

    // phones that have MOVE IT open but are not on the Receive page
    private fun idlePhones(g: Int, mine: Collection<String>) {
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(); s.broadcast = true; s.soTimeout = 600
            val q = "MOVEIT-HERE?".toByteArray(Charsets.UTF_8)
            for (t in P2p.broadcasts()) try { s.send(DatagramPacket(q, q.size, t, P2pPresence.PORT)) } catch (x: Exception) { }
            val buf = ByteArray(512)
            val end = SystemClock.elapsedRealtime() + 600
            while (SystemClock.elapsedRealtime() < end) {
                val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                val ip = pk.address.hostAddress
                if (j.optString("app") == "moveit-here" && ip != null && ip !in mine) ui.post {
                    val old = devs["a$ip"]
                    val receiving = old != null && old.ready && SystemClock.elapsedRealtime() - old.seen < STALE_MS
                    if (g == gen && !receiving) seen(false, ip, j.optString("name", "Android phone").take(60), P2p.TCP_PORT, false)
                }
            }
        } catch (e: Exception) { } finally { s?.close() }
    }

    private fun seen(windows: Boolean, ip: String, name: String, port: Int, ready: Boolean) {
        val k = (if (windows) "w" else "a") + ip
        val now = SystemClock.elapsedRealtime()
        val d = devs[k]
        var changed = false
        if (d == null) {
            devs[k] = Dev(ip, windows, name, port, ready, now); changed = true
        } else {
            if (state(d, now) != 0 || d.name != name || d.ready != ready || d.port != port) changed = true
            d.name = name; d.port = port; d.ready = ready; d.seen = now
        }
        if (!foundFirst) { foundFirst = true; deadline = minOf(deadline, now + SETTLE_MS) }   // one device is enough to stop soon, a few seconds are kept for others
        if (changed) { drawList(); updateStatus(); drawMore() }
    }

    /** 0 = answered in this search, 1 = answered in an earlier search and is being checked again, 2 = does not answer any more */
    private fun state(d: Dev, now: Long): Int {
        val ref = if (scanning) now else stoppedAt
        if (d.seen >= scanStart && ref - d.seen < STALE_MS) return 0
        return if (scanning && d.seen < scanStart) 1 else 2
    }

    private fun liveCount(): Int { val now = SystemClock.elapsedRealtime(); return devs.values.count { state(it, now) == 0 } }

    // ---------------- drawing ----------------
    private fun updateStatus() {
        val sv = statusV ?: return; val nv = noteV ?: return
        val n = liveCount()
        val ck = connectingKey?.let { devs[it] }
        val (s, note) = when {
            ck != null -> "Connecting to " + ck.name to "Allow it on the other device if it asks."
            scanning && n == 0 -> "Scanning for nearby devices…" to "Open MOVE IT on the other device. Both need the same Wi-Fi."
            scanning -> plural(n) to "Looking for more…"
            n == 0 -> "No nearby MOVE IT device found" to "Retry the scan, scan a QR code, or connect manually."
            else -> plural(n) to (if (multiMode) "Tick the phones, then tap Send." else "Tap a device to send.")
        }
        sv.text = s
        nv.text = if (extra.isNotEmpty()) extra else note
        nv.setTextColor(if (extra.isNotEmpty()) Theme.warn else Theme.grey)
        radar?.describe(s)
        retryBtn?.let { it.visibility = if (scanning) View.GONE else View.VISIBLE }
    }

    /** Phase 7: the devices are the circles of the radar. Same states and texts as the old list rows. */
    private fun drawList() {
        val rd = radar ?: return
        val now = SystemClock.elapsedRealtime()
        val rows = devs.values.sortedWith(compareBy<Dev>({ state(it, now) }, { if (it.ready) 0 else 1 }, { it.name.lowercase() }))
        rd.update(rows.map { radarDev(it, state(it, now)) })
    }

    private fun radarDev(d: Dev, st: Int): RadarDev {
        val key = keyOf(d)
        val connecting = connectingKey == key
        val stateText = when {
            connecting -> "Waiting for the other device to allow…"
            st == 1 -> "Checking…"
            st == 2 -> "No longer answering"
            d.ready -> "Ready to receive"
            !d.windows -> "Open Receive on that phone"
            else -> "MOVE IT is open. Tap to start receiving."
        }
        val platform = if (d.windows) "Windows laptop" else "Android phone"
        return RadarDev(key, d.name, d.windows, platform + "  •  " + d.ip + "\n" + stateText,
            dim = st != 0 && !connecting, ticked = multiMode && !d.windows && picks.contains(key))
    }

    /** a tap on a circle: the same step as a tap on a list row used to be */
    private fun onCircle(key: String) {
        val d = devs[key] ?: return
        val st = state(d, SystemClock.elapsedRealtime())
        if (multiMode) toggle(d, st) else pick(d, st)
    }

    private fun drawMulti() {
        multiBtn?.text = if (multiMode) "Stop selecting" else "Select several phones"
        val n = picks.size
        multiSend?.let {
            it.visibility = if (multiMode) View.VISIBLE else View.GONE
            it.text = if (n == 0) "Tick the phones to send to" else if (n == 1) "Send to 1 phone" else "Send to $n phones"
            it.alpha = if (n == 0) 0.4f else 1f
        }
    }

    /** a tap in "Select several phones": ticks or unticks a phone that is ready to receive */
    private fun toggle(d: Dev, st: Int) {
        if (d.windows) { extra = "A laptop is sent to on its own. Tap \"Stop selecting\", then tap the laptop."; updateStatus(); return }
        if (st != 0) { extra = "That device is not answering. Retry the scan."; updateStatus(); return }
        if (!d.ready) { extra = "Open Receive on " + d.name + " first, then tick it."; updateStatus(); return }
        extra = ""
        val k = keyOf(d)
        if (!picks.remove(k)) picks.add(k)
        drawList(); updateStatus(); drawMulti()
    }

    /** sends to every ticked phone that is still answering; one phone = the normal single send */
    private fun sendPicked() {
        if (connectingKey != null) return
        val now = SystemClock.elapsedRealtime()
        val chosen = picks.mapNotNull { devs[it] }.filter { !it.windows && it.ready && state(it, now) == 0 }
        if (chosen.isEmpty()) { extra = "Tick at least one phone that is ready to receive."; updateStatus(); return }
        endScan(false)
        a.sendToAndroidMany(chosen.map { P2pFound(it.name, it.ip, it.port) })
    }

    private fun moreShown(): Boolean = moreForce ?: (!scanning && scanned && liveCount() == 0)

    // the less common ways; they open by themselves when nothing was found
    private fun drawMore() {
        val mb = moreBox ?: return
        mb.removeAllViews()
        val show = moreShown()
        moreToggle?.text = if (show) "Fewer options" else "More ways to connect"
        if (!show) { mb.visibility = View.GONE; return }
        mb.visibility = View.VISIBLE
        val card = a.section()
        card.addView(a.label("Other ways to connect", 15f, Theme.ink, true))
        card.addView(a.label("Wi-Fi Direct works without a shared Wi-Fi. A USB cable works between two Android phones.", 12f, Theme.grey), a.lp(top = 4))
        card.addView(a.ghostButton("Wi-Fi Direct to an Android phone") { endScan(false); a.sendToAndroidDirect() })
        card.addView(a.ghostButton("USB cable to an Android phone") { endScan(false); a.sendToAndroidUsb() })
        card.addView(a.ghostButton("Share with a link instead") { endScan(false); onLink() })
        mb.addView(card, a.lp(top = 12))
    }

    // typed connection: the laptop's own pairing page, or the address of an Android phone
    private fun drawManual() {
        val m = manualBox ?: return
        m.removeAllViews()
        if (!manualOpen) { m.visibility = View.GONE; return }
        m.visibility = View.VISIBLE
        m.addView(a.label("6-digit code", 14f, Theme.ink, true), a.lp(top = 16))
        m.addView(a.label("Shown on the Receive page of the phone or laptop.", 12f, Theme.grey), a.lp(top = 2))
        val e = a.field(m, "000000", InputType.TYPE_CLASS_NUMBER)
        m.addView(a.primaryButton("Connect") {
            val code = e.text.toString().filter { it.isDigit() }
            if (code.length != 6) { extra = "Type all 6 digits."; updateStatus() }
            else connectByCode(code)
        })
    }

    private var codeSearch = false

    // one code for both: asks Android phones and Windows laptops at the same time
    private fun connectByCode(code: String) {
        if (codeSearch) return
        codeSearch = true
        endScan(false)
        extra = "Looking for code $code…"; updateStatus()
        val g = gen
        val done = AtomicBoolean(false)
        val mine = P2p.localIps()
        val phones = Thread {
            P2pDiscovery.find(5000, { f ->
                if (f.ip !in mine && done.compareAndSet(false, true)) ui.post { if (g == gen) a.sendToAndroidAddress(f.ip) }
            }, done, code)
        }
        val laptops = Thread {
            var s: DatagramSocket? = null
            try {
                s = DatagramSocket(); s.broadcast = true; s.soTimeout = 500
                val q = "MOVEIT-CODE:$code".toByteArray(Charsets.UTF_8)
                val targets = P2p.broadcasts()
                val buf = ByteArray(512)
                for (round in 0 until 10) {
                    if (done.get()) break
                    if (round % 3 == 0) for (t in targets) try { s.send(DatagramPacket(q, q.size, t, 50509)) } catch (x: Exception) { }
                    try {
                        val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                        val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                        val ip = pk.address.hostAddress
                        if (j.optString("app") == "moveit-code" && ip != null && done.compareAndSet(false, true))
                            ui.post { if (g == gen) a.sendToLaptopCode(ip, j.optInt("port", 50507), code) }
                    } catch (x: SocketTimeoutException) { } catch (x: JSONException) { }
                }
            } catch (x: Exception) { } finally { s?.close() }
        }
        phones.start(); laptops.start()
        Thread {
            phones.join(); laptops.join()
            ui.post {
                codeSearch = false
                if (g == gen && !done.get()) { extra = "No device found with this code. Check the code and that both are on the same Wi-Fi."; updateStatus() }
            }
        }.start()
    }

    // ---------------- choosing a device ----------------
    private fun pick(d: Dev, st: Int) {
        if (connectingKey != null) return
        if (st != 0) { extra = "That device is not answering. Retry the scan."; updateStatus(); return }
        if (!d.windows && !d.ready) { extra = "Open Receive on " + d.name + ", then tap it again."; updateStatus(); return }
        extra = ""
        if (d.windows) {
            val k = keyOf(d)
            endScan(false)
            connectingKey = k
            drawList(); updateStatus(); drawMore()
            if (!a.sendToLaptop(d.ip, d.name, d.port, d.ready)) {
                connectingKey = null; extra = "Could not start. Try again."
                drawList(); updateStatus(); drawMore()
                return
            }
            // the existing steps (wake, Allow / Deny, code) take over the screen by themselves; if nothing happens for a long time this screen becomes usable again
            ui.postDelayed({
                if (connectingKey == k && alive()) {
                    connectingKey = null; extra = "No answer from " + d.name + ". Check the other device, then try again."
                    drawList(); updateStatus(); drawMore()
                }
            }, 50000L)
        } else {
            endScan(false)
            a.sendToAndroid(P2pFound(d.name, d.ip, d.port))
        }
    }

    companion object {
        private const val SCAN_MS = 25000L     // a search ends after this long
        private const val SETTLE_MS = 6000L    // ... or this long after the first device, to catch others
        private const val STALE_MS = 9000L     // a device that has not answered for this long is shown as "No longer answering"
        /** the screen on show right now (null when none). MainActivity pauses / resumes it with the app and clears it in onDestroy. */
        @Volatile var current: SendDiscoverUi? = null
    }
}
