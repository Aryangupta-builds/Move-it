package com.moveit.companion

import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.PopupWindow
import android.widget.TextView
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Phase 7: one device on the radar. [key] must stay the same for the same device (kind + address), so its circle never moves.
 * [detail] is shown in the popup (platform, address, state). [dim] = the device did not answer lately. [ticked] = chosen in "Select several phones".
 */
class RadarDev(val key: String, val name: String, val laptop: Boolean, val detail: String, val dim: Boolean = false, val ticked: Boolean = false)

/**
 * Phase 7: the Android twin of src/Controls/DeviceRadar.cs (Windows, Phase 6).
 *  - The sweeping radar (RadarView, sweep = true) with one circle per device. Laptop = laptop icon on blue, phone / tablet = phone icon on green (the Windows icons).
 *  - Every device has its own fixed slot on two rings (8 + 12 = 20 slots). The slot comes from an FNV-1a hash of the key (the same hash as Windows),
 *    so a device keeps its place and circles never overlap. A device that already has a circle never moves when others come or go.
 *  - More than 20 devices: the extra ones are in a "+N" button at the bottom right. It opens a list; choosing a name is the same as tapping a circle. No device is lost.
 *  - Tap = [onChosen] with the key. Long-press (or keyboard focus on a tablet with a keyboard) = a popup above the circle with the FULL name and details.
 *  - Devices appear (small pop) and disappear (fade) live. With "remove animations" they jump.
 * Names are never drawn on the radar, so 10+ devices stay readable.
 */
class DeviceRadarView(private val a: MainActivity) : FrameLayout(a) {
    private class Bubble(val slot: Int, val view: FrameLayout, val badge: View, var dev: RadarDev, var animating: Boolean)

    val radar = RadarView(a).apply { sweep = true }
    private val reduced = reducedMotion(a)
    private val bubbles = LinkedHashMap<String, Bubble>()
    private val used = BooleanArray(SLOTS)
    private var overflow: List<RadarDev> = emptyList()
    private val moreText = TextView(a)
    private val more = FrameLayout(a)
    private var tip: PopupWindow? = null
    private var tipKey: String? = null
    private val ui = Handler(Looper.getMainLooper())
    private val hideTipRun = Runnable { hideTip() }

    /** called on the main thread with the key of the circle that was tapped */
    var onChosen: ((String) -> Unit)? = null

    /** start of the accessible name of every circle, for example "Send to " */
    var actionVerb = "Connect to "

    /** the radar's own sweep (stops while a search is not running or while a transfer runs) */
    var scanning: Boolean
        get() = radar.scanning
        set(v) { radar.scanning = v }

    /** number of devices that have a circle */
    val count: Int get() = bubbles.size

    /** devices that did not get a circle (more than 20 at once) */
    val hidden: Int get() = overflow.size

    init {
        clipChildren = false
        clipToPadding = false
        addView(radar, LayoutParams(-1, -1))
        more.apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Theme.card); setStroke(a.dp(1), Theme.line) }
            isClickable = true; isFocusable = true; visibility = View.GONE
            contentDescription = "More nearby devices"
            setOnClickListener { showOverflow() }
            addView(moreText.apply { setTextColor(Theme.ink); textSize = 13f; typeface = android.graphics.Typeface.DEFAULT_BOLD; gravity = Gravity.CENTER }, LayoutParams(-1, -1))
        }
        addView(more, LayoutParams(a.dp(40), a.dp(40)))
    }

    fun describe(s: String) { radar.contentDescription = s }

    /** shows the popup with the full name of one circle (the Receive radar uses it for a tap, because a tap cannot start anything there) */
    fun showName(key: String) { bubbles[key]?.let { showTip(it) } }

    // ---------------- size and layout ----------------
    private fun dotPx(s: Int): Int = (s * 0.135f).toInt().coerceIn(a.dp(34), a.dp(44))

    override fun onMeasure(widthSpec: Int, heightSpec: Int) {
        val cap = a.dp(if (a.tablet) 380 else 320)
        val w = MeasureSpec.getSize(widthSpec)
        val s = if (w > 0) minOf(w, cap) else cap
        setMeasuredDimension(s, s)
        val exactS = MeasureSpec.makeMeasureSpec(s, MeasureSpec.EXACTLY)
        radar.measure(exactS, exactS)
        val dot = MeasureSpec.makeMeasureSpec(dotPx(s), MeasureSpec.EXACTLY)
        for (b in bubbles.values) b.view.measure(dot, dot)
        val m = MeasureSpec.makeMeasureSpec(a.dp(40), MeasureSpec.EXACTLY)
        more.measure(m, m)
    }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        val s = r - l
        radar.layout(0, 0, s, s)
        val cx = s / 2f; val cy = s / 2f
        val rad = s / 2f - 2f * a.dp(1)
        val dot = dotPx(s)
        for (bb in bubbles.values) {
            val (x, y) = slotPos(bb.slot, cx, cy, rad)
            bb.view.layout((x - dot / 2f).toInt(), (y - dot / 2f).toInt(), (x + dot / 2f).toInt(), (y + dot / 2f).toInt())
        }
        val ms = a.dp(40)
        more.layout(s - ms, s - ms, s, s)
    }

    private fun slotPos(slot: Int, cx: Float, cy: Float, rad: Float): Pair<Float, Float> {
        return if (slot < RING_A) {
            val ang = Math.toRadians(slot * 360.0 / RING_A + 22.5)
            Pair(cx + rad * 0.547f * Math.cos(ang).toFloat(), cy + rad * 0.547f * Math.sin(ang).toFloat())
        } else {
            val ang = Math.toRadians((slot - RING_A) * 360.0 / RING_B)
            Pair(cx + rad * 0.827f * Math.cos(ang).toFloat(), cy + rad * 0.827f * Math.sin(ang).toFloat())
        }
    }

    // FNV-1a over the UTF-16 characters: the same key gives the same preferred slot in every run (and the same as on Windows)
    private fun pref(key: String): Int {
        var h = 2166136261L
        for (c in key) { h = h xor c.code.toLong(); h = (h * 16777619L) and 0xFFFFFFFFL }
        return (h % SLOTS).toInt()
    }

    // ---------------- devices ----------------
    /** Shows exactly these devices. Existing circles keep their place; new ones pop in; missing ones fade out. Call it on the main thread. */
    fun update(devs: List<RadarDev>) {
        val keys = HashSet<String>(); for (d in devs) keys.add(d.key)
        for (k in bubbles.keys.filter { it !in keys }) {
            val b = bubbles.remove(k) ?: continue
            used[b.slot] = false
            if (tipKey == k) hideTip()
            fadeOut(b.view)
        }
        val extra = ArrayList<RadarDev>()
        var added = false
        for (d in devs) {
            val old = bubbles[d.key]
            if (old != null) { old.dev = d; style(old); continue }
            var slot = -1
            val p = pref(d.key)
            for (i in 0 until SLOTS) { val s = (p + i) % SLOTS; if (!used[s]) { slot = s; break } }
            if (slot < 0) { extra.add(d); continue }
            used[slot] = true
            val b = makeBubble(d, slot)
            bubbles[d.key] = b
            addView(b.view, LayoutParams(a.dp(40), a.dp(40)))
            appear(b)
            added = true
        }
        overflow = extra
        moreText.text = "+" + extra.size
        more.visibility = if (extra.isEmpty()) View.GONE else View.VISIBLE
        more.contentDescription = extra.size.toString() + " more nearby devices. Tap to choose one."
        if (added) { requestLayout() } else invalidate()
    }

    private fun makeBubble(d: RadarDev, slot: Int): Bubble {
        val colour = if (d.laptop) Theme.TILE_BLUE else Theme.TILE_GREEN
        val v = FrameLayout(a)
        v.background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(colour); setStroke(a.dp(2), 0xC8FFFFFF.toInt()) }
        v.addView(GlyphIcon(a, if (d.laptop) "laptop" else "phone").apply { tint = Color.WHITE; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO },
            LayoutParams(a.dp(20), a.dp(20), Gravity.CENTER))
        // the round tick of "Select several phones"
        val badge = FrameLayout(a).apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Theme.acc); setStroke(a.dp(2), Color.WHITE) }
            visibility = View.GONE
            addView(GlyphIcon(a, "check").apply { tint = Color.WHITE; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, LayoutParams(a.dp(10), a.dp(10), Gravity.CENTER))
        }
        v.addView(badge, LayoutParams(a.dp(18), a.dp(18), Gravity.BOTTOM or Gravity.END))
        v.isClickable = true; v.isFocusable = true
        val b = Bubble(slot, v, badge, d, false)
        val key = d.key
        v.setOnClickListener { bubbles[key]?.let { hideTip(); onChosen?.invoke(it.dev.key) } }
        v.setOnLongClickListener { bubbles[key]?.let { showTip(it) }; true }   // returning true keeps the lift of the finger from counting as a tap
        v.setOnFocusChangeListener { _, has -> if (has) bubbles[key]?.let { showTip(it) } else if (tipKey == key) hideTip() }
        style(b)
        return b
    }

    private fun style(b: Bubble) {
        val d = b.dev
        b.badge.visibility = if (d.ticked) View.VISIBLE else View.GONE
        if (!b.animating) b.view.alpha = if (d.dim) 0.55f else 1f
        b.view.contentDescription = actionVerb + d.name + ", " + d.detail.replace("\n", ", ") + if (d.ticked) ", selected" else ""
    }

    private fun appear(b: Bubble) {
        val target = if (b.dev.dim) 0.55f else 1f
        if (reduced) { b.view.alpha = target; return }
        b.animating = true
        b.view.alpha = 0f; b.view.scaleX = 0.2f; b.view.scaleY = 0.2f
        b.view.animate().alpha(target).scaleX(1f).scaleY(1f).setDuration(320).setInterpolator(Motion.settle)
            .withEndAction { b.animating = false; style(b) }.start()
    }

    private fun fadeOut(v: View) {
        v.isClickable = false; v.isFocusable = false
        if (reduced) { removeView(v); return }
        v.animate().alpha(0f).setDuration(250).withEndAction { removeView(v) }.start()
    }

    // ---------------- the "+N" list ----------------
    private fun showOverflow() {
        val list = overflow
        if (list.isEmpty()) return
        val names = list.map { it.name + "  (" + it.detail.substringBefore('\n') + ")" }.toTypedArray()
        android.app.AlertDialog.Builder(a).setTitle("Nearby devices")
            .setItems(names) { _, i -> list.getOrNull(i)?.let { onChosen?.invoke(it.key) } }
            .setNegativeButton("Close", null).show()
    }

    // ---------------- the popup with the full name ----------------
    private fun showTip(b: Bubble) {
        hideTip()
        if (!isAttachedToWindow || !b.view.isShown) return
        val box = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(a.dp(14), a.dp(10), a.dp(14), a.dp(10))
            background = a.box(Theme.card, 14, Theme.line)
        }
        box.addView(a.label(b.dev.name, 15f, Theme.ink, true).apply { maxWidth = a.dp(260) })
        if (b.dev.detail.isNotEmpty()) box.addView(a.label(b.dev.detail, 12f, Theme.grey).apply { maxWidth = a.dp(260) }, a.lp(top = 2))
        box.measure(MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED))
        val w = box.measuredWidth; val h = box.measuredHeight
        val loc = IntArray(2); b.view.getLocationOnScreen(loc)
        val dm = resources.displayMetrics
        var x = loc[0] + b.view.width / 2 - w / 2
        x = x.coerceIn(a.dp(8), maxOf(a.dp(8), dm.widthPixels - w - a.dp(8)))
        var y = loc[1] - h - a.dp(6)                       // above the circle
        if (y < a.dp(8)) y = loc[1] + b.view.height + a.dp(6)   // no room above: below it
        val pw = PopupWindow(box, ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, false)
        pw.setBackgroundDrawable(ColorDrawable(0))
        pw.isOutsideTouchable = true
        pw.elevation = a.dp(8).toFloat()
        try { pw.showAtLocation(this, Gravity.NO_GRAVITY, x, y) } catch (e: Exception) { return }
        tip = pw; tipKey = b.dev.key
        ui.removeCallbacks(hideTipRun); ui.postDelayed(hideTipRun, 4000L)
    }

    fun hideTip() {
        ui.removeCallbacks(hideTipRun)
        try { tip?.dismiss() } catch (e: Exception) { }
        tip = null; tipKey = null
    }

    override fun onDetachedFromWindow() { hideTip(); super.onDetachedFromWindow() }

    companion object {
        private const val RING_A = 8
        private const val RING_B = 12
        private const val SLOTS = RING_A + RING_B
    }
}

/**
 * Phase 7 (limits fixed): for the Receive radar. It reports who is nearby as radar circles ([onList] runs on the main thread):
 *  - Phones with Move It open: every 2.5 s it asks "MOVEIT-HERE?" (the presence question the Send search uses). Key "a" + address.
 *  - Windows laptops that are searching for a receiver: it listens to their announcement "MOVEIT-SENDER1:<32 hex id>:<name>" on UDP 50512
 *    (the same message the Windows Receive radar reads, src/Network/SenderBeacon.cs). Key "w" + address. Only the name is in it.
 * A device that has not answered for 9 s is dropped. Only what really answers is shown. Nothing here touches a transfer.
 * [markAsked] shows "Asked" on a phone's circle for 60 s (after the person tapped it: see P2pPresence.ask).
 */
class NearbyPhones(private val onList: (List<RadarDev>) -> Unit) {
    private val ui = Handler(Looper.getMainLooper())
    private var stop = AtomicBoolean(true)
    private class Seen(var name: String, var at: Long, val laptop: Boolean)
    private val seen = java.util.concurrent.ConcurrentHashMap<String, Seen>()
    private val asked = java.util.concurrent.ConcurrentHashMap<String, Long>()

    fun start() {
        if (!stop.get()) return
        val st = AtomicBoolean(false); stop = st   // a new flag for every start: an old thread that is still ending never runs beside the new one
        Thread { phoneLoop(st) }.also { it.isDaemon = true }.start()
        Thread { laptopLoop(st) }.also { it.isDaemon = true }.start()
    }

    fun stop() { stop.set(true) }

    /** the person tapped this phone's circle and the request was sent */
    fun markAsked(ip: String) { asked["a$ip"] = SystemClock.elapsedRealtime() }

    private fun phoneLoop(st: AtomicBoolean) {
        val mine = P2p.localIps()
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(); s.broadcast = true; s.soTimeout = 400
            val q = "MOVEIT-HERE?".toByteArray(Charsets.UTF_8)
            val buf = ByteArray(512)
            var last = 0L
            var sig = ""
            while (!st.get()) {
                val now = SystemClock.elapsedRealtime()
                if (now - last >= 2500L) {
                    last = now
                    for (t in P2p.broadcasts()) try { s.send(DatagramPacket(q, q.size, t, P2pPresence.PORT)) } catch (x: Exception) { }
                }
                try {
                    val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                    val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                    val ip = pk.address.hostAddress
                    if (j.optString("app") == "moveit-here" && ip != null && ip !in mine) {
                        val nm = j.optString("name", "Android phone").take(60)
                        val e = seen["a$ip"]
                        if (e == null) seen["a$ip"] = Seen(nm, SystemClock.elapsedRealtime(), false) else { e.name = nm; e.at = SystemClock.elapsedRealtime() }
                    }
                } catch (x: java.net.SocketTimeoutException) { } catch (x: org.json.JSONException) { }
                val t2 = SystemClock.elapsedRealtime()
                seen.entries.removeAll { t2 - it.value.at > 9000L }
                asked.entries.removeAll { t2 - it.value > 60000L }
                val list = seen.entries.sortedBy { it.key }.map { en ->
                    val ip = en.key.substring(1); val v = en.value
                    if (v.laptop) RadarDev(en.key, v.name, true, "Windows laptop  •  $ip\nIt is searching for a receiver. It finds this phone by itself.")
                    else RadarDev(en.key, v.name, false, "Android phone or tablet  •  $ip\n" +
                        (if (asked.containsKey(en.key)) "Asked. Choose files on that phone." else "Move It is open on it. Tap to ask it to send."))
                }
                val sig2 = list.joinToString("|") { it.key + it.name + it.detail }
                if (sig2 != sig) { sig = sig2; if (!st.get()) ui.post { if (!st.get()) onList(list) } }
            }
        } catch (e: Exception) { } finally { try { s?.close() } catch (e: Exception) { } }
    }

    // laptops on their device-search page announce themselves on UDP 50512 every 2 s: "MOVEIT-SENDER1:" + 32 hex characters + ":" + name
    private fun laptopLoop(st: AtomicBoolean) {
        val mine = P2p.localIps()
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(null as java.net.SocketAddress?)
            s.reuseAddress = true; s.bind(java.net.InetSocketAddress(50512)); s.soTimeout = 500
            val buf = ByteArray(256)
            while (!st.get()) {
                try {
                    val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                    val ip = pk.address.hostAddress ?: continue
                    if (ip in mine) continue
                    val text = String(pk.data, 0, pk.length, Charsets.UTF_8)
                    val prefix = "MOVEIT-SENDER1:"
                    if (!text.startsWith(prefix) || pk.length > 160) continue
                    val rest = text.substring(prefix.length)
                    if (rest.length < 33 || rest[32] != ':' || !rest.substring(0, 32).all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) continue
                    val nm = rest.substring(33).filter { !it.isISOControl() }.trim().take(40).ifEmpty { "Windows laptop" }
                    val e = seen["w$ip"]
                    if (e == null) seen["w$ip"] = Seen(nm, SystemClock.elapsedRealtime(), true) else { e.name = nm; e.at = SystemClock.elapsedRealtime() }
                } catch (x: java.net.SocketTimeoutException) { }
            }
        } catch (e: Exception) { } finally { try { s?.close() } catch (e: Exception) { } }
    }
}
