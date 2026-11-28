package com.moveit.companion

import android.Manifest
import android.accounts.AccountManager
import android.app.Activity
import android.app.AlertDialog
import android.content.ContentUris
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.res.Configuration
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Typeface
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.ContactsContract
import android.provider.MediaStore
import android.provider.Settings
import android.text.InputType
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.widget.Button
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import com.google.zxing.integration.android.IntentIntegrator
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InterfaceAddress
import java.net.NetworkInterface
import java.net.URL
import java.net.URLEncoder
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger

/**
 * MOVE IT Android Companion (protocol: ANDROID_PROTOCOL.md). Written WITHOUT a compiler: build it with the
 * android-companion GitHub workflow and fix whatever the build reports.
 *
 * What it does: pair with the PC (QR / link / typed address), scan THIS phone (counts only, nothing is sent yet),
 * tell the laptop the scan progress and the choice made here, wait until the user presses Start on the PC,
 * then upload exactly what the PC's plan lists (a file is sent again if the connection breaks in the middle).
 * What it never does: send passwords, tokens, cookies, Wi-Fi passwords or APKs; read SMS / call history.
 */
class MainActivity : Activity() {
    private val BLUE = 0xFF5AA2FF.toInt()
    private val GREY = 0xFFB4B4BA.toInt()
    private val GREEN = 0xFF34D399.toInt()
    private val RED = 0xFFF87171.toInt()
    private val AMBER = 0xFFFBBF24.toInt()
    private val CARD = 0xFF141416.toInt()
    private val CARD2 = 0xFF232327.toInt()
    private val ui = Handler(Looper.getMainLooper())
    private val io = Executors.newSingleThreadExecutor()
    private val side = Executors.newSingleThreadExecutor()   // small messages to the laptop (scan progress) while io is busy
    private val pending = AtomicInteger(0)
    private var lastPct = -1
    private var lastAt = 0L
    private var lastStage = ""
    private val tablet by lazy { resources.configuration.smallestScreenWidthDp >= 600 }
    private lateinit var status: TextView
    private lateinit var hostEdit: EditText
    private lateinit var portEdit: EditText
    private lateinit var codeEdit: EditText
    private lateinit var scanBtn: Button
    private lateinit var wifiBtn: Button
    private lateinit var cableBtn: Button
    private lateinit var tetherBtn: Button
    private lateinit var linkHint: TextView
    private lateinit var colView: LinearLayout
    private lateinit var cardsHost: LinearLayout
    private lateinit var c1v: View
    private lateinit var c2v: View
    private var cable = false   // false = Wireless (Wi-Fi), true = Cable (USB tethering)
    private var connected = false
    @Volatile private var cancelled = false
    @Volatile private var running = false
    private var batch = ""
    private lateinit var overlay: ScrollView
    private lateinit var panel: LinearLayout
    @Volatile private var choosing = false
    private var choiceGen = 0
    private var onPerms = false                  // the permission screen is showing
    private var phase = 0                        // 0 none, 1 waiting for the laptop, 2 sending, 3 finished screen
    private var asked = 0
    private val blocked = HashSet<String>()      // refused so that Android no longer shows its question
    private var preset = 0                       // 0 everything, 1 accounts + contacts, 2 custom
    private var custom = setOf<String>()
    @Volatile private var chosen = setOf<String>()
    private val found = HashMap<String, List<Media>>()
    private val scanned = HashMap<String, JSONObject>()
    private var apps = JSONArray()
    private var accounts = JSONArray()
    private val ids = listOf("images", "videos", "audio", "contacts", "apps", "accounts")
    private val names = listOf("Photos", "Videos", "Audio", "Contacts", "App list", "Accounts")
    // views of the waiting / sending screens
    private var wSub: TextView? = null
    private var tRing: RingView? = null
    private var tFile: TextView? = null
    private var tCount: TextView? = null
    private var tBytes: TextView? = null
    private var tSpeed: TextView? = null
    private var tNote: TextView? = null

    private companion object {
        const val R_OK = 0; const val R_NET = 1; const val R_FAIL = 2; const val R_CANCEL = 3   // result of sending one file
        const val K_OK = 1; const val K_PROBLEM = 2; const val K_CANCEL = 3                    // kind of finished screen
    }

    private val host get() = hostEdit.text.toString().trim()
    private val port get() = portEdit.text.toString().trim().ifEmpty { "50507" }
    private val code get() = codeEdit.text.toString().trim()
    private val ua get() = "MoveItAndroid/1.4.0 (${Build.MANUFACTURER} ${Build.MODEL})"
    private fun ts(v: Float) = if (tablet) v * 1.15f else v

    // ---------------- screen ----------------
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        window.setBackgroundDrawable(ColorDrawable(Color.BLACK))
        window.statusBarColor = Color.BLACK
        window.navigationBarColor = Color.BLACK
        val col = MaxWidthLinear(this, dp(if (tablet) 980 else 520)).also { colView = it }.apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(28), dp(20), dp(28)) }
        val head = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
        head.addView(logoMark(if (tablet) 96 else 80), LinearLayout.LayoutParams(dp(if (tablet) 96 else 80), dp(if (tablet) 96 else 80)).also { it.bottomMargin = dp(14) })
        head.addView(TextView(this).apply { text = "MOVE IT"; textSize = ts(28f); setTypeface(null, Typeface.BOLD); setTextColor(Color.WHITE); gravity = Gravity.CENTER })
        head.addView(TextView(this).apply { text = "Move everything to your new Windows laptop"; textSize = ts(14f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(4), 0, 0) })
        col.addView(head)
        status = TextView(this).apply { text = "Not connected."; textSize = ts(15f); setTextColor(Color.WHITE); setPadding(dp(16), dp(14), dp(16), dp(14)); background = rounded(0x44F59E0B, 18) }
        col.addView(status, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })

        // card 1: how the phone and the laptop are connected
        val c1 = card()
        c1.addView(stepTitle(1, "How do you want to connect?"))
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        wifiBtn = button("Wireless", CARD2) { chooseMode(false) }
        cableBtn = button("Cable (USB)", CARD2) { chooseMode(true) }
        listOf(wifiBtn to false, cableBtn to true).forEach { (btn, usb) ->
            btn.setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(usb), null, null)
            btn.compoundDrawablePadding = dp(6)
        }
        row.addView(wifiBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(8); it.marginEnd = dp(5) })
        row.addView(cableBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(8); it.marginStart = dp(5) })
        c1.addView(row)
        linkHint = TextView(this).apply { textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(10), 0, 0) }
        c1.addView(linkHint)
        tetherBtn = button("Open USB tethering settings", CARD2) { openTetherSettings() }; c1.addView(tetherBtn)
        c1v = c1

        // card 2: pairing with the laptop
        val c2 = card()
        c2.addView(stepTitle(2, "Pair with the laptop"))
        c2.addView(button("Scan QR from the laptop", 0xFF8B5CF6.toInt()) { IntentIntegrator(this).setDesiredBarcodeFormats(IntentIntegrator.QR_CODE).setPrompt("Point at the QR code on the laptop").setBeepEnabled(false).initiateScan() })
        c2.addView(TextView(this).apply { text = "Or type what the laptop shows:"; textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(14), 0, 0) })
        hostEdit = field("Laptop address, e.g. 192.168.1.5", InputType.TYPE_CLASS_TEXT); c2.addView(hostEdit)
        portEdit = field("Port (default 50507)", InputType.TYPE_CLASS_NUMBER); c2.addView(portEdit)
        codeEdit = field("6-digit pairing code", InputType.TYPE_CLASS_NUMBER); c2.addView(codeEdit)
        c2.addView(button("Connect", 0xFF0EA5A4.toInt()) { connect() })
        c2v = c2
        cardsHost = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        cardsHost.addView(c1); cardsHost.addView(c2)
        col.addView(cardsHost, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(14) })

        scanBtn = button("Scan this phone", BLUE) { askPermissions() }.also { it.on(false) }; col.addView(scanBtn)
        col.addView(TextView(this).apply {
            text = "Nothing leaves this phone until you press Start migration on the laptop. Passwords, app data, SMS and call history are never read or sent."
            textSize = ts(12f); setTextColor(GREY); setPadding(0, dp(16), 0, 0)
        })
        val main = ScrollView(this).apply { setBackgroundColor(Color.BLACK); isFillViewport = true; addView(col, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        panel = MaxWidthLinear(this, dp(if (tablet) 560 else 480)).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(dp(24), dp(32), dp(24), dp(32)) }
        overlay = ScrollView(this).apply { isFillViewport = true; isClickable = true; setBackgroundColor(Color.BLACK); visibility = View.GONE; addView(panel, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        setContentView(FrameLayout(this).apply { setBackgroundColor(Color.BLACK); addView(main); addView(overlay) })
        setMode(false)
        applyWide()
        handleIntent(intent)
    }

    // Tablet turned sideways (wide screen): the two cards sit side by side. Otherwise one column.
    private fun applyWide() {
        val wide = resources.configuration.screenWidthDp >= 840
        cardsHost.orientation = if (wide) LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
        val a = if (wide) LinearLayout.LayoutParams(0, -2, 1f) else LinearLayout.LayoutParams(-1, -2)
        val b = if (wide) LinearLayout.LayoutParams(0, -2, 1f) else LinearLayout.LayoutParams(-1, -2)
        if (wide) { a.marginEnd = dp(8); b.marginStart = dp(8) } else { b.topMargin = dp(14) }
        c1v.layoutParams = a; c2v.layoutParams = b
        val side = if (tablet && !wide) 72 else 20
        colView.setPadding(dp(side), dp(28), dp(side), dp(28))
    }

    override fun onConfigurationChanged(n: Configuration) { super.onConfigurationChanged(n); applyWide() }

    // ---------------- wireless or cable ----------------
    private fun setMode(c: Boolean) {
        cable = c
        styleMode(wifiBtn, !c); styleMode(cableBtn, c)
        tetherBtn.visibility = if (c) View.VISIBLE else View.GONE
        linkHint.text = if (c) "1. Connect this phone to the laptop with a USB data cable.\n2. Turn on USB tethering.\n3. On the laptop choose Cable, then scan its QR code."
            else "The phone and the laptop must be on the same Wi-Fi. On the laptop choose Wireless, then scan its QR code."
    }

    private fun styleMode(btn: Button, selected: Boolean) {
        btn.isSelected = selected
        btn.alpha = if (selected) 1f else 0.6f
        btn.background = rounded(CARD2, 16).apply { if (selected) setStroke(dp(2), BLUE) }
    }

    private fun chooseMode(c: Boolean) {
        if (running) { say("A migration is running. Cancel it before changing the connection."); return }
        if (c == cable) return
        setMode(c)
        connected = false; scanBtn.on(false)
        say("Connection type changed. Scan the QR code on the laptop again.")
    }

    // Wi-Fi logo / USB cable logo, drawn on a 24 x 24 grid (no extra image files needed)
    private fun linkIcon(usb: Boolean): BitmapDrawable {
        val size = dp(32)
        val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        val g = Canvas(bmp); g.scale(size / 24f, size / 24f)
        val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.WHITE; style = Paint.Style.STROKE; strokeWidth = 2.2f; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
        val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.WHITE; style = Paint.Style.FILL }
        if (usb) {
            g.drawPath(Path().apply { moveTo(8.5f, 8f); lineTo(8.5f, 2f); lineTo(15.5f, 2f); lineTo(15.5f, 8f) }, line)
            g.drawRect(10f, 4f, 11.4f, 5.8f, fill); g.drawRect(12.6f, 4f, 14f, 5.8f, fill)
            g.drawRoundRect(6f, 8f, 18f, 16f, 2.5f, 2.5f, fill)
            g.drawPath(Path().apply { moveTo(12f, 16f); lineTo(12f, 18f); cubicTo(12f, 22.5f, 19f, 22.5f, 21f, 20f) }, line)
        } else {
            for (r in listOf(4.5f, 9f, 13.5f)) g.drawArc(12f - r, 19.5f - r, 12f + r, 19.5f + r, 225f, 90f, false, line)
            g.drawCircle(12f, 19.5f, 1.8f, fill)
        }
        return BitmapDrawable(resources, bmp)
    }

    private fun openTetherSettings() {
        try { startActivity(Intent().setClassName("com.android.settings", "com.android.settings.TetherSettings")) }
        catch (e: Exception) {
            try { startActivity(Intent(Settings.ACTION_WIRELESS_SETTINGS)) }
            catch (x: Exception) { say("Open the phone's Settings and turn on USB tethering.") }
        }
    }

    // IPv4 addresses of the USB tethering interface (usual names: rndis0, usb0, ncm0)
    private fun usbLinks(): List<InterfaceAddress> = try {
        NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
            .filter { n -> n.isUp && listOf("rndis", "usb", "ncm").any { n.name.startsWith(it) } }
            .flatMap { it.interfaceAddresses }
            .filter { it.address is Inet4Address }
    } catch (e: Exception) { emptyList<InterfaceAddress>() }

    private fun overUsb(h: String): Boolean {
        val parts = h.split('.').mapNotNull { it.toIntOrNull() }
        if (parts.size != 4) return false
        val target = parts.fold(0) { acc, v -> (acc shl 8) or (v and 255) }
        return usbLinks().any { a ->
            val local = a.address.address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 255) }
            val len = a.networkPrefixLength.toInt()
            len in 1..32 && (target and (-1 shl (32 - len))) == (local and (-1 shl (32 - len)))
        }
    }

    private fun connectHelp(onUsb: Boolean): String = when {
        !cable -> "Both devices need the same Wi-Fi and the right code."
        onUsb -> "Keep the laptop on the QR screen and allow MOVE IT in Windows Firewall."
        usbLinks().isEmpty() -> "USB tethering seems to be off. Turn it on, then scan the QR code again."
        else -> "This address may not be on the USB cable. On the laptop choose Cable and scan the new QR code."
    }

    override fun onNewIntent(i: Intent) { super.onNewIntent(i); handleIntent(i) }

    private fun handleIntent(i: Intent?) {
        val d = i?.data ?: return
        if (d.scheme == "moveit" && d.host == "pair") fill(d.getQueryParameter("host"), d.getQueryParameter("port"), d.getQueryParameter("c"), true)
    }

    private fun fill(h: String?, p: String?, c: String?, go: Boolean) {
        if (!h.isNullOrBlank()) hostEdit.setText(h)
        if (!p.isNullOrBlank()) portEdit.setText(p)
        if (!c.isNullOrBlank()) codeEdit.setText(c)
        if (go && host.isNotEmpty() && code.isNotEmpty()) connect()
    }

    @Deprecated("ZXing legacy result callback")
    override fun onActivityResult(rq: Int, rs: Int, data: Intent?) {
        val r = IntentIntegrator.parseActivityResult(rq, rs, data)
        val text = r?.contents
        if (text == null) { super.onActivityResult(rq, rs, data); return }
        val u = Uri.parse(text)   // http://<pc-ip>:50507/?c=123456
        if (u.host.isNullOrBlank()) { say("That QR code is not from MOVE IT."); return }
        fill(u.host, if (u.port > 0) u.port.toString() else "50507", u.getQueryParameter("c"), true)
    }

    // ---------------- small helpers ----------------
    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun field(hint: String, type: Int) = EditText(this).apply { this.hint = hint; inputType = type; textSize = ts(16f); setTextColor(Color.WHITE); setHintTextColor(0xFF8E8E93.toInt()); setPadding(dp(14), dp(12), dp(14), dp(12)); background = rounded(CARD2, 14); layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) } }
    private fun rounded(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }
    private fun Button.on(v: Boolean) { isEnabled = v; alpha = if (v) 1f else 0.4f }
    private fun button(t: String, color: Int, click: () -> Unit) = Button(this).apply {
        text = t; setTextColor(Color.WHITE); background = rounded(color, 28); isAllCaps = false; textSize = ts(16f); setTypeface(null, Typeface.BOLD); setPadding(dp(20), dp(16), dp(20), dp(16))
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) }; gravity = Gravity.CENTER; setOnClickListener { click() }
    }
    private fun card() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(18), dp(16), dp(18), dp(18)); background = rounded(CARD, 24) }
    // the MOVE IT logo (same picture as the app icon)
    private fun logoMark(sizeDp: Int) = ImageView(this).apply { setImageResource(R.drawable.ic_launcher); scaleType = ImageView.ScaleType.FIT_CENTER; adjustViewBounds = true }
    private fun overlayLogo() { panel.addView(logoMark(56), LinearLayout.LayoutParams(dp(56), dp(56)).also { it.bottomMargin = dp(10); it.gravity = Gravity.CENTER_HORIZONTAL }) }
    private fun stepTitle(n: Int, t: String) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
        addView(TextView(this@MainActivity).apply { text = n.toString(); textSize = ts(13f); setTextColor(Color.BLACK); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; background = rounded(BLUE, 14) }, LinearLayout.LayoutParams(dp(28), dp(28)).also { it.marginEnd = dp(12) })
        addView(TextView(this@MainActivity).apply { text = t; textSize = ts(17f); setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD) })
    }
    private fun cardTitle(t: String) = TextView(this).apply { text = t; textSize = ts(16f); setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD) }
    private fun say(t: String, color: Int = 0x44F59E0B) = ui.post { status.text = t; status.background = rounded(color, 18) }   // amber = working / not connected, green = connected / done, red = problem

    private fun fmtBytes(n: Long): String = when {
        n >= 1L shl 30 -> "%.2f GB".format(n / 1073741824.0)
        n >= 1L shl 20 -> "%.1f MB".format(n / 1048576.0)
        else -> "%d KB".format(n / 1024)
    }
    private fun fmtTime(s: Long): String = if (s < 60) "${maxOf(1L, s)} s" else if (s < 3600) "${s / 60} min" else "${s / 3600} h ${(s % 3600) / 60} min"

    // ---------------- network helpers (plain HTTP + code, same as the browser page) ----------------
    private fun url(path: String, q: String = "") = URL("http://$host:$port$path?c=${URLEncoder.encode(code, "UTF-8")}$q")
    private fun get(path: String, q: String = ""): String {
        val c = url(path, q).openConnection() as HttpURLConnection
        c.connectTimeout = 6000; c.readTimeout = 8000; c.setRequestProperty("User-Agent", ua)
        try { if (c.responseCode != 200) throw RuntimeException("HTTP ${c.responseCode}"); return c.inputStream.bufferedReader().readText() } finally { c.disconnect() }
    }
    private fun post(path: String, body: ByteArray?, vararg h: Pair<String, String>): String {
        val c = URL("http://$host:$port$path").openConnection() as HttpURLConnection
        c.requestMethod = "POST"; c.connectTimeout = 6000; c.readTimeout = 30000; c.doOutput = true
        c.setRequestProperty("User-Agent", ua); c.setRequestProperty("X-Code", code); c.setRequestProperty("X-Batch", batch)
        h.forEach { c.setRequestProperty(it.first, it.second) }
        c.setFixedLengthStreamingMode(body?.size ?: 0)
        try { c.outputStream.use { o -> body?.let { o.write(it) } }; return (if (c.responseCode == 200) c.inputStream else c.errorStream)?.bufferedReader()?.readText() ?: "" } finally { c.disconnect() }
    }

    // tells the laptop how far the scan is (it shows the same phone / tablet animation and percent). Never blocks the scan.
    private fun report(pct: Int, text: String, stage: String = "scan") {
        val now = SystemClock.uptimeMillis()
        val changed = stage != lastStage
        if (!changed && (now - lastAt < 300 || (pct == lastPct && now - lastAt < 2000) || pending.get() > 0)) return
        lastPct = pct; lastAt = now; lastStage = stage
        pending.incrementAndGet()
        side.execute {
            try { get("/android/prog", "&p=$pct&g=$stage&t=${if (tablet) 1 else 0}&s=" + URLEncoder.encode(text, "UTF-8").replace("+", "%20")) }
            catch (ignored: Exception) { }
            finally { pending.decrementAndGet() }
        }
    }

    // ---------------- 1) connect ----------------
    private fun connect() {
        if (host.isEmpty() || code.isEmpty()) { say("Enter the laptop address and code, or scan the QR code."); return }
        val onUsb = overUsb(host)
        if (onUsb) setMode(true)   // the QR code / address points at the cable
        say(if (cable) "Connecting over the cable…" else "Connecting…")
        io.execute {
            try {
                val name = JSONObject(get("/hello")).optString("name", "your laptop")
                val via = if (!cable) "" else if (onUsb) " over the USB cable" else ".\nCould not confirm that this goes over the USB cable"
                connected = true; say("✓ Connected to $name$via.\nTap Scan this phone.", 0x5522C55E); ui.post { scanBtn.on(true); if (!running) askPermissions() }   // scanning starts as soon as the laptop answers
            } catch (e: Exception) { connected = false; say("Could not connect: ${e.message}.\n${connectHelp(onUsb)}", 0x55EF4444) }
        }
    }

    // ---------------- 2) permissions + scan ----------------
    private class Perm(val title: String, val why: String, val list: List<String>)

    private fun permGroups(): List<Perm> {
        val l = ArrayList<Perm>()
        if (Build.VERSION.SDK_INT >= 33) {
            val visual = mutableListOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
            if (Build.VERSION.SDK_INT >= 34) visual.add(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
            l += Perm("Photos and videos", "To copy your pictures and videos.", visual)
            l += Perm("Music and audio", "To copy songs and recordings.", listOf(Manifest.permission.READ_MEDIA_AUDIO))
        } else l += Perm("Photos, videos and audio", "To copy your media files.", listOf(Manifest.permission.READ_EXTERNAL_STORAGE))
        l += Perm("Contacts and accounts", "Contacts are sent as one file. Account addresses are masked. No passwords.", listOf(Manifest.permission.READ_CONTACTS, Manifest.permission.GET_ACCOUNTS))
        return l
    }

    // Android 14+: the user allowed only some photos and videos
    private fun partialMedia() = Build.VERSION.SDK_INT >= 34 && has(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) && !has(Manifest.permission.READ_MEDIA_IMAGES)
    private fun granted(p: Perm) = p.list.filter { !it.endsWith("VISUAL_USER_SELECTED") }.all { has(it) }

    private fun askPermissions() {
        if (running) return
        if (permGroups().all { granted(it) }) io.execute { scanAndWait() } else showPermissions()
    }

    private fun showPermissions() {
        openOverlay(); onPerms = true; keepAlive()
        report(0, "Waiting for permissions", "perm")
        overlayLogo()
        panel.addView(label("Allow access", 28f, Color.WHITE))
        panel.addView(label("Each one is optional. Anything you do not allow is skipped.", 14f, GREY))
        for ((i, p) in permGroups().withIndex()) {
            val ok = granted(p)
            val some = !ok && p.title == "Photos and videos" && partialMedia()
            val stop = !ok && !some && p.title in blocked
            val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(16), dp(20), dp(16)); background = rounded(CARD, 20) }
            box.addView(TextView(this).apply { text = p.title; textSize = ts(17f); setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD) })
            box.addView(TextView(this).apply { text = p.why; textSize = ts(13f); setTextColor(GREY) })
            box.addView(TextView(this).apply {
                text = if (ok) "✓ Allowed" else if (some) "Only selected photos and videos" else "Not allowed"
                textSize = ts(13f); setPadding(0, dp(6), 0, 0)
                setTextColor(if (ok) GREEN else AMBER)
            })
            if (!ok) box.addView(button(if (stop) "Open settings" else if (some) "Change selection" else "Allow", CARD2) {
                if (stop) startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null)))
                else { asked = i; requestPermissions(p.list.toTypedArray(), 7) }
            })
            panel.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
        }
        panel.addView(button("Scan this phone", BLUE) { onPerms = false; choosing = false; io.execute { scanAndWait() } })
    }

    override fun onResume() { super.onResume(); if (onPerms) showPermissions() }   // back from Settings

    @Deprecated("legacy permission callback")
    override fun onRequestPermissionsResult(rq: Int, perms: Array<out String>, res: IntArray) {
        if (rq != 7 || res.isEmpty()) return
        val p = permGroups().getOrNull(asked) ?: return
        if (!granted(p) && p.list.none { shouldShowRequestPermissionRationale(it) }) blocked.add(p.title)
        if (onPerms) showPermissions()
    }

    private fun has(p: String) = checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED
    private fun mediaOk(kind: String) = if (Build.VERSION.SDK_INT < 33) has(Manifest.permission.READ_EXTERNAL_STORAGE) else when (kind) {
        "images" -> has(Manifest.permission.READ_MEDIA_IMAGES) || partialMedia()
        "videos" -> has(Manifest.permission.READ_MEDIA_VIDEO) || partialMedia()
        else -> has(Manifest.permission.READ_MEDIA_AUDIO)
    }

    private class Media(val id: Long, val name: String, val size: Long, val uri: Uri, val rel: String)

    private fun mediaUri(kind: String): Uri = when (kind) { "images" -> MediaStore.Images.Media.EXTERNAL_CONTENT_URI; "videos" -> MediaStore.Video.Media.EXTERNAL_CONTENT_URI; else -> MediaStore.Audio.Media.EXTERNAL_CONTENT_URI }

    private fun listMedia(kind: String, tick: (Float) -> Unit = {}): List<Media> {
        val out = ArrayList<Media>(); val base = mediaUri(kind)
        val cols = ArrayList<String>().apply { add(MediaStore.MediaColumns._ID); add(MediaStore.MediaColumns.DISPLAY_NAME); add(MediaStore.MediaColumns.SIZE); if (Build.VERSION.SDK_INT >= 29) add(MediaStore.MediaColumns.RELATIVE_PATH) }
        contentResolver.query(base, cols.toTypedArray(), null, null, null)?.use { c ->
            while (c.moveToNext()) {
                if (c.position % 40 == 0) tick(c.position.toFloat() / maxOf(c.count, 1))
                val id = c.getLong(0); val size = c.getLong(2); if (size <= 0) continue
                val rel = if (Build.VERSION.SDK_INT >= 29) (c.getString(3) ?: "").trim('/') else ""
                out += Media(id, c.getString(1) ?: "file_$id", size, ContentUris.withAppendedId(base, id), rel)
            }
        }
        return out
    }

    private fun scanAndWait() {
        if (running) return
        running = true; cancelled = false; choosing = false
        var step: TextView? = null; var pct: TextView? = null
        ui.post {
            openOverlay()
            panel.addView(label("Scanning this device", 26f, Color.WHITE))
            step = label("Getting ready…", 14f, GREY).also { panel.addView(it) }
            panel.addView(ScanView(this), LinearLayout.LayoutParams(-1, dp(if (tablet) 380 else 320)))
            pct = label("0%", 34f, BLUE).also { panel.addView(it) }
        }
        fun progress(i: Int, part: Float, text: String) {
            val p = ((i + part) * 100 / 6).toInt()
            ui.post { pct?.text = "$p%"; step?.text = text }
            report(p, text, "scan")   // the laptop shows the same percent
        }
        try {
            found.clear(); scanned.clear()
            for ((i, kind) in listOf("images", "videos", "audio").withIndex()) {
                val text = "Looking for ${names[i].lowercase()}…"
                progress(i, 0f, text)
                if (!mediaOk(kind)) { scanned[kind] = cat(kind, "denied", 0, 0, "Permission was not given."); continue }
                val l = listMedia(kind) { progress(i, it, text) }
                found[kind] = l
                val o = cat(kind, if (l.isEmpty()) "empty" else "ok", l.size, l.sumOf { it.size }, "")
                if (l.isNotEmpty() && l.size <= 300) o.put("items", JSONArray().also { a -> l.forEach { m -> a.put(JSONObject().put("i", m.id.toString()).put("n", m.name).put("s", m.size)) } })
                scanned[kind] = o
            }
            progress(3, 0f, "Looking for contacts…")
            if (!has(Manifest.permission.READ_CONTACTS)) scanned["contacts"] = cat("contacts", "denied", 0, 0, "Permission was not given.")
            else { val n = contactCount(); scanned["contacts"] = cat("contacts", if (n == 0) "empty" else "ok", n, n * 200L, "Sent as one .vcf file (names, phones, emails).") }
            progress(4, 0f, "Listing apps…"); apps = appList()
            progress(5, 0f, "Checking accounts…"); accounts = accountList()
            progress(6, 0f, "Scan complete")
            report(100, "Scan complete", "choose")   // the laptop now waits for the choice made on this phone
            Thread.sleep(600)
            ui.post { showChoice() }
        } catch (e: Exception) { ui.post { closeOverlay() }; say("Scan failed: ${e.message}", 0x55EF4444) } finally { running = false }
    }

    // ---------------- overlay screens ----------------
    private fun openOverlay() { onPerms = false; wSub = null; tRing = null; tFile = null; tCount = null; tBytes = null; tSpeed = null; tNote = null; panel.removeAllViews(); overlay.visibility = View.VISIBLE; window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
    private fun closeOverlay() { onPerms = false; choosing = false; phase = 0; overlay.visibility = View.GONE; panel.removeAllViews(); window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
    private fun label(t: String, size: Float, color: Int) = TextView(this).apply { text = t; textSize = ts(size); setTextColor(color); gravity = Gravity.CENTER; setPadding(0, dp(6), 0, dp(6)) }
    private fun ring(m: Int): RingView = RingView(this).apply { mode = m }
    private fun ringSize() = dp(if (tablet) 230 else 180)

    private fun setFor(p: Int) = when (p) { 0 -> ids.toSet(); 1 -> setOf("contacts", "accounts"); else -> custom }
    private fun summary(set: Set<String>): String {
        val bytes = set.sumOf { scanned[it]?.optLong("bytes") ?: 0L }
        val size = if (bytes >= 1L shl 30) "%.2f GB".format(bytes / 1073741824.0) else "%.1f MB".format(bytes / 1048576.0)
        val minutes = maxOf(1L, bytes / (if (cable) 25_000_000L else 8_000_000L) / 60)   // rough estimate
        return "$size, About $minutes min"
    }

    // keeps the laptop connection alive while the user decides
    private fun keepAlive() {
        if (choosing) return
        choosing = true; val gen = ++choiceGen
        Thread { while (choosing && gen == choiceGen && !isDestroyed) { try { get("/status") } catch (ignored: Exception) { }; Thread.sleep(4000) } }.start()
    }

    // ---------------- choose what to move ----------------
    private fun showChoice() {
        openOverlay()
        keepAlive()
        overlayLogo()
        panel.addView(label("Select data to transfer", 28f, Color.WHITE))
        panel.addView(label("Choose what to move to your laptop.", 14f, GREY))
        option(0, "Everything", summary(setFor(0)))
        option(1, "Just accounts, calls, contacts, and messages", summary(setFor(1)) + "\nCalls and messages cannot be moved.")
        option(2, "Custom", if (custom.isEmpty()) "Choose items yourself" else summary(custom))
        panel.addView(label("See what can't be transferred", 14f, GREY).apply {
            paintFlags = paintFlags or Paint.UNDERLINE_TEXT_FLAG; setPadding(0, dp(18), 0, dp(8))
            setOnClickListener { AlertDialog.Builder(this@MainActivity).setTitle("Cannot be transferred")
                .setMessage("Passwords and sign-ins, SMS and call history, app data and app files, phone settings, home screen layout. Documents are not supported yet.")
                .setPositiveButton("OK", null).show() }
        })
        panel.addView(button("Next", BLUE) { sendChoice() })
    }

    private fun option(p: Int, title: String, sub: String) {
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(20), dp(16), dp(20), dp(16))
            background = rounded(CARD, 24).apply { if (preset == p) setStroke(dp(2), BLUE) }
            isSelected = preset == p
            setOnClickListener { preset = p; if (p == 2) pickCustom() else showChoice() }
        }
        val texts = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        texts.addView(TextView(this).apply { text = title; textSize = ts(17f); setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD) })
        texts.addView(TextView(this).apply { text = sub; textSize = ts(13f); setTextColor(GREY) })
        box.addView(texts, LinearLayout.LayoutParams(0, -2, 1f))
        box.addView(TextView(this).apply { text = if (preset == p) "●" else "○"; textSize = ts(22f); setTextColor(if (preset == p) BLUE else GREY); setPadding(dp(12), 0, 0, 0) })
        panel.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
    }

    private fun pickCustom() {
        val ticks = BooleanArray(ids.size) { ids[it] in custom }
        val rows = Array<CharSequence>(ids.size) { i -> names[i] + if (scanned[ids[i]]?.optString("state") == "denied") " (not allowed)" else "" }
        AlertDialog.Builder(this).setTitle("Custom").setMultiChoiceItems(rows, ticks) { _, i, on -> ticks[i] = on }
            .setPositiveButton("Done") { _, _ -> custom = ids.filterIndexed { i, _ -> ticks[i] }.toSet(); showChoice() }
            .setOnCancelListener { showChoice() }.show()
    }

    private fun sendChoice() {
        val set = setFor(preset)
        if (set.isEmpty()) { pickCustom(); return }
        chosen = set; choosing = false; showWaiting("Sending your choice to the laptop…")
        say("Sending your choice to the laptop…")
        io.execute {
            running = true; cancelled = false; batch = System.currentTimeMillis().toString(36)
            try {
                val cats = JSONArray()
                for (id in listOf("images", "videos", "audio", "contacts")) {
                    val o = scanned[id] ?: continue
                    cats.put(if (id in set) o else cat(id, "unavailable", 0, 0, "Not chosen on the phone."))
                }
                cats.put(cat("documents", "unavailable", 0, 0, "Android only lets an app read documents in folders you pick. Not in this version."))
                cats.put(cat("messages", "unavailable", 0, 0, "SMS and call history are restricted by Android. This app does not read them."))
                cats.put(cat("settings", "unavailable", 0, 0, "Phone settings cannot be read by an ordinary app."))
                cats.put(cat("homescreen", "unavailable", 0, 0, "Home screen layout cannot be read by an ordinary app."))
                val body = JSONObject().put("v", 1)
                    .put("device", JSONObject().put("name", Build.MODEL).put("model", "${Build.MANUFACTURER} ${Build.MODEL}").put("android", Build.VERSION.RELEASE).put("tablet", tablet))
                    .put("choice", listOf("everything", "essential", "custom")[preset]).put("chosen", JSONArray(set.toList()))   // the laptop does not ask this again
                    .put("categories", cats).put("apps", if ("apps" in set) apps else JSONArray()).put("accounts", if ("accounts" in set) accounts else JSONArray())
                post("/android/scan", body.toString().toByteArray(Charsets.UTF_8))
                ui.post { wSub?.text = "Your choice was sent. On the laptop check the list, then press Start migration." }
                say("Sent. On the laptop check the list, then press Start migration.")
                waitForPlan()
            } catch (e: Exception) {
                say("Could not send: ${e.message}", 0x55EF4444)
                end(K_PROBLEM, "Could not send your choice", listOf("${e.message}", "Check the connection and the pairing code, then try again."))
            } finally {
                running = false; ui.post { window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
            }
        }
    }

    // waiting screen: the choice is on the laptop, nothing is sent yet
    private fun showWaiting(sub: String) {
        phase = 1; openOverlay()
        overlayLogo()
        panel.addView(ring(RingView.SPIN), LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(18) })
        panel.addView(label("Waiting for the laptop", 26f, Color.WHITE))
        wSub = label(sub, 14f, GREY).also { panel.addView(it) }
        panel.addView(button("Cancel", CARD2) { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(24) })
    }

    // sending screen: ring with percent, file name, counts, speed
    private fun showTransfer() {
        phase = 2; openOverlay()
        tRing = ring(RingView.PROGRESS).also { panel.addView(it, LinearLayout.LayoutParams(ringSize(), ringSize()).also { lp -> lp.bottomMargin = dp(14) }) }
        panel.addView(label("Sending to the laptop", 24f, Color.WHITE))
        tFile = label("Starting…", 15f, Color.WHITE).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE }.also { panel.addView(it) }
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(14), dp(20), dp(14)); background = rounded(CARD, 20) }
        tCount = label("", 14f, Color.WHITE).also { box.addView(it) }
        tBytes = label("", 14f, GREY).also { box.addView(it) }
        tSpeed = label("", 14f, GREY).also { box.addView(it) }
        panel.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        tNote = label("", 14f, AMBER).also { panel.addView(it) }
        panel.addView(button("Cancel migration", 0xFF7F1D1D.toInt()) { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(16) })
    }

    // finished screen: tick (all good) or cross (problems / cancelled)
    private fun showDone(kind: Int, title: String, lines: List<String>) {
        phase = 3; openOverlay()
        panel.addView(ring(if (kind == K_OK) RingView.DONE else RingView.ERROR), LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(18) })
        panel.addView(label(title, 26f, if (kind == K_OK) GREEN else if (kind == K_CANCEL) AMBER else RED))
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(14), dp(20), dp(14)); background = rounded(CARD, 20) }
        for (t in lines) box.addView(label(t, 14f, if (t == lines.first()) Color.WHITE else GREY))
        panel.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        panel.addView(button("Done", BLUE) { closeOverlay() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    }

    private fun end(kind: Int, title: String, lines: List<String>) { ui.post { showDone(kind, title, lines) } }

    private fun confirmCancel() {
        AlertDialog.Builder(this).setTitle("Cancel the migration?")
            .setMessage("Files that already arrived stay on the laptop. Nothing on this phone is changed.")
            .setPositiveButton("Cancel migration") { _, _ -> cancelAll() }
            .setNegativeButton("Keep going", null).show()
    }

    @Deprecated("legacy back handling")
    override fun onBackPressed() {
        if (overlay.visibility != View.VISIBLE) { super.onBackPressed(); return }
        when {
            phase == 1 || phase == 2 -> confirmCancel()
            phase == 3 -> closeOverlay()
            choosing || onPerms -> { closeOverlay(); say("Selection closed. Tap Scan this phone to start again.") }
        }
    }

    private fun cat(id: String, state: String, count: Int, bytes: Long, note: String) = JSONObject().put("id", id).put("state", state).put("count", count).put("bytes", bytes).put("note", note)

    private fun contactCount(): Int = try { contentResolver.query(ContactsContract.Contacts.CONTENT_URI, arrayOf(ContactsContract.Contacts._ID), null, null, null)?.use { it.count } ?: 0 } catch (e: Exception) { 0 }

    private fun appList(): JSONArray {
        val a = JSONArray()
        try {
            for (p in packageManager.getInstalledPackages(0)) {
                val ai = p.applicationInfo ?: continue
                if ((ai.flags and ApplicationInfo.FLAG_SYSTEM) != 0 && (ai.flags and ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) == 0) continue
                a.put(JSONObject().put("name", ai.loadLabel(packageManager).toString()).put("package", p.packageName).put("version", p.versionName ?: "").put("publisher", ""))
                if (a.length() >= 1000) break
            }
        } catch (e: Exception) { }
        return a
    }

    private fun accountList(): JSONArray {   // addresses are masked here; the PC never sees the full address
        val a = JSONArray()
        try {
            for (ac in AccountManager.get(this).accounts) {
                val prov = when { ac.type.contains("google") -> "google"; ac.type.contains("microsoft") || ac.type.contains("outlook") -> "microsoft"; ac.type.contains("samsung") || ac.type.contains("osp") -> "samsung"; else -> "other" }
                val at = ac.name.indexOf('@'); val masked = if (at > 0) ac.name.take(1) + "***" + ac.name.substring(at) else "***"
                a.put(JSONObject().put("provider", prov).put("id", masked))
            }
        } catch (e: Exception) { }
        return a
    }

    // ---------------- 3) wait for the PC plan, then upload ----------------
    private fun waitForPlan() {
        var fails = 0
        while (!cancelled) {
            try {
                val j = JSONObject(get("/android/plan", "&b=$batch"))
                if (j.optBoolean("ready")) { upload(j); return }
                if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) {
                    say("Cancelled from the laptop.")
                    end(K_CANCEL, "Cancelled", listOf("The migration was cancelled on the laptop.", "Nothing was sent."))
                    return
                }
                if (fails > 0) { say("Connected again. On the laptop check the list, then press Start migration."); ui.post { tNote?.text = ""; wSub?.text = "Connected again. Waiting for Start migration on the laptop." } }
                fails = 0
            } catch (e: Exception) {
                if (++fails >= 10) {
                    say("Lost the connection to the laptop.", 0x55EF4444)
                    end(K_PROBLEM, "Connection lost", listOf("The laptop stopped answering.", "Keep both devices connected, then scan the QR code again."))
                    return
                }
                say("Connection interrupted. Trying again…")
                ui.post { wSub?.text = "Connection interrupted. Trying again…" }
            }
            Thread.sleep(1500)
        }
        say("Cancelled.")
        end(K_CANCEL, "Cancelled", listOf("The migration was cancelled.", "Nothing was sent."))
    }

    private class Job(val cat: String, val name: String, val rel: String, val size: Long, val uri: Uri?, val bytes: ByteArray?)

    // after a broken connection: wait (about a minute) until the laptop answers again
    private fun waitForLaptop(): Boolean {
        for (i in 0 until 20) {
            if (cancelled) return false
            try { get("/status", "&b=$batch"); return true } catch (ignored: Exception) { }
            Thread.sleep(2000)
        }
        return false
    }

    // sends ONE file. R_NET = the connection broke (worth sending again), R_FAIL = refused / unreadable (sending again will not help)
    private fun sendOne(j: Job, n: Int, count: Int, sent: Long, total: Long, onBytes: (Long) -> Unit): Int {
        var c: HttpURLConnection? = null
        try {
            c = URL("http://$host:$port/up").openConnection() as HttpURLConnection
            c.requestMethod = "POST"; c.doOutput = true; c.connectTimeout = 6000; c.readTimeout = 60000; c.setFixedLengthStreamingMode(j.size)
            c.setRequestProperty("User-Agent", ua); c.setRequestProperty("X-Code", code); c.setRequestProperty("X-Batch", batch)
            c.setRequestProperty("X-Name", URLEncoder.encode(j.name, "UTF-8").replace("+", "%20")); c.setRequestProperty("X-Index", n.toString()); c.setRequestProperty("X-Count", count.toString())
            c.setRequestProperty("X-Offset", sent.toString()); c.setRequestProperty("X-BatchTotal", total.toString()); c.setRequestProperty("X-Cat", j.cat)
            if (j.rel.isNotEmpty()) c.setRequestProperty("X-Rel", URLEncoder.encode(j.rel, "UTF-8").replace("+", "%20").replace("%2F", "/"))
            var wrote = 0L
            c.outputStream.use { o ->
                if (j.bytes != null) { o.write(j.bytes); wrote = j.bytes.size.toLong(); onBytes(wrote) }
                else contentResolver.openInputStream(j.uri!!)?.use { ins ->
                    val buf = ByteArray(256 * 1024)
                    while (wrote < j.size && !cancelled) { val r = ins.read(buf, 0, minOf(buf.size.toLong(), j.size - wrote).toInt()); if (r < 0) break; o.write(buf, 0, r); wrote += r; onBytes(wrote) }
                }
            }
            val rc = c.responseCode
            if (rc == 409) { cancelled = true; return R_CANCEL }
            return if (rc == 200 && wrote == j.size) R_OK else R_FAIL
        } catch (e: Exception) {
            return if (cancelled) R_CANCEL else R_NET
        } finally { try { c?.disconnect() } catch (ignored: Exception) { } }
    }

    private fun upload(plan: JSONObject) {
        val jobs = ArrayList<Job>(); val cs = plan.optJSONArray("categories") ?: JSONArray()
        for (i in 0 until cs.length()) {
            val c = cs.getJSONObject(i); val id = c.optString("id"); val excl = HashSet<String>()
            c.optJSONArray("excluded")?.let { for (k in 0 until it.length()) excl += it.getString(k) }
            when (id) {
                "images", "videos", "audio" -> if (id in chosen) found[id].orEmpty().filter { it.id.toString() !in excl }.forEach { jobs += Job(id, it.name, it.rel, it.size, it.uri, null) }
                "contacts" -> if (id in chosen && has(Manifest.permission.READ_CONTACTS)) { val v = buildVcf(); if (v.isNotEmpty()) jobs += Job("contacts", "contacts.vcf", "", v.size.toLong(), null, v) }
            }
        }
        val total = jobs.sumOf { it.size }
        if (jobs.isEmpty()) {
            try { post("/done", null, "X-Failed" to "0") } catch (ignored: Exception) { }
            say("✓ Nothing to send.", 0x5522C55E)
            end(K_OK, "Nothing to send", listOf("The laptop plan had no files.")); return
        }
        ui.post { showTransfer() }
        val t0 = SystemClock.uptimeMillis()
        var lastUi = 0L
        val sentAll = java.util.concurrent.atomic.AtomicLong(0)   // bytes counted so far: finished files + the part of files being sent right now
        val doneFiles = AtomicInteger(0)
        val okA = AtomicInteger(0); val failedA = AtomicInteger(0)
        val lostA = java.util.concurrent.atomic.AtomicBoolean(false)
        fun tick(name: String, force: Boolean) {
            val now = SystemClock.uptimeMillis()
            if (!force && now - lastUi < 200) return
            lastUi = now
            val done = sentAll.get()
            val n = minOf(doneFiles.get() + 1, jobs.size)
            val secs = maxOf((now - t0) / 1000.0, 0.5); val speed = done / secs
            val left = if (speed > 1) ((total - done) / speed).toLong() else 0L
            ui.post {
                tRing?.setProgress(if (total > 0) done.toFloat() / total else 1f)
                tFile?.text = name
                tCount?.text = "File $n of ${jobs.size}"
                tBytes?.text = "${fmtBytes(done)} of ${fmtBytes(total)}"
                tSpeed?.text = "${fmtBytes(speed.toLong())}/s  •  about ${fmtTime(left)} left"
            }
        }
        val watcher = Thread { while (running && !cancelled) { try { if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) cancelled = true } catch (ignored: Exception) { }; Thread.sleep(1500) } }.also { it.isDaemon = true; it.start() }
        say("Sending ${jobs.size} file(s)…")
        // several files at once (3 connections): much faster for many photos than one file after the other
        val queue = java.util.concurrent.ConcurrentLinkedQueue(jobs.withIndex().toList())
        val workers = ArrayList<Thread>()
        for (w in 0 until minOf(3, jobs.size)) {
            val t = Thread {
                while (!cancelled && !lostA.get()) {
                    val iv = queue.poll() ?: break
                    val j = iv.value; val n = iv.index + 1
                    var counted = 0L; var tries = 0; var res = R_OK
                    while (true) {
                        res = sendOne(j, n, jobs.size, sentAll.get() - counted, total) { w2 -> val d = w2 - counted; counted = w2; sentAll.addAndGet(d); tick(j.name, false) }
                        if (res != R_NET || cancelled) break
                        if (++tries > 3) break
                        // the connection broke in the middle of this file: wait for the laptop, then send the whole file again
                        sentAll.addAndGet(-counted); counted = 0L
                        say("Connection interrupted. Trying again…")
                        ui.post { tNote?.text = "Connection interrupted. Trying again…" }
                        if (!waitForLaptop()) { lostA.set(true); break }
                        ui.post { tNote?.text = "" }
                    }
                    if (res == R_CANCEL || cancelled || lostA.get()) break
                    if (res == R_OK) okA.incrementAndGet() else failedA.incrementAndGet()
                    sentAll.addAndGet(j.size - counted)
                    doneFiles.incrementAndGet()
                    tick(j.name, true)
                }
            }
            t.start(); workers.add(t)
        }
        for (t in workers) { try { t.join() } catch (ignored: InterruptedException) { } }
        val failed = failedA.get(); val okCount = okA.get(); val lost = lostA.get()
        watcher.interrupt()
        if (!lost) try { post("/done", null, "X-Failed" to failed.toString()) } catch (ignored: Exception) { }
        val secs = maxOf((SystemClock.uptimeMillis() - t0) / 1000, 1L)
        when {
            cancelled -> {
                say("Cancelled. Files that already arrived stay on the laptop.", 0x55EF4444)
                end(K_CANCEL, "Migration cancelled", listOf("$okCount of ${jobs.size} files arrived before cancelling.", "Files that already arrived stay on the laptop."))
            }
            lost -> {
                say("Lost the connection to the laptop.", 0x55EF4444)
                end(K_PROBLEM, "Connection lost", listOf("$okCount of ${jobs.size} files arrived.", "Keep the phone and the laptop connected, then scan the QR code and start again."))
            }
            failed == 0 -> {
                say("✓ Done. ${jobs.size} file(s) sent.", 0x5522C55E)
                end(K_OK, "Transfer complete", listOf("${jobs.size} file(s) sent", "${fmtBytes(total)} in ${fmtTime(secs)}", "They are on the laptop in the Android-Migration folder."))
            }
            else -> {
                say("Finished: ${jobs.size - failed} sent, $failed failed.", 0x55EF4444)
                end(K_PROBLEM, "Finished with problems", listOf("${jobs.size - failed} of ${jobs.size} files arrived.", "$failed file(s) failed. Start again to send them."))
            }
        }
    }

    private fun buildVcf(): ByteArray {
        class P { var name = ""; val tel = ArrayList<String>(); val mail = ArrayList<String>() }
        val m = LinkedHashMap<Long, P>()
        fun q(uri: Uri, idCol: String, nameCol: String, valCol: String, add: (P, String) -> Unit) {
            contentResolver.query(uri, arrayOf(idCol, nameCol, valCol), null, null, null)?.use { c ->
                while (c.moveToNext()) { val p = m.getOrPut(c.getLong(0)) { P() }; p.name = c.getString(1) ?: p.name; c.getString(2)?.let { add(p, it) } }
            }
        }
        try {
            q(ContactsContract.CommonDataKinds.Phone.CONTENT_URI, ContactsContract.CommonDataKinds.Phone.CONTACT_ID, ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME, ContactsContract.CommonDataKinds.Phone.NUMBER) { p, v -> p.tel += v }
            q(ContactsContract.CommonDataKinds.Email.CONTENT_URI, ContactsContract.CommonDataKinds.Email.CONTACT_ID, ContactsContract.CommonDataKinds.Email.DISPLAY_NAME, ContactsContract.CommonDataKinds.Email.ADDRESS) { p, v -> p.mail += v }
        } catch (e: Exception) { return ByteArray(0) }
        fun esc(s: String) = s.replace("\\", "\\\\").replace(",", "\\,").replace(";", "\\;").replace("\n", "\\n")
        val sb = StringBuilder()
        for (p in m.values) {
            if (p.name.isBlank() && p.tel.isEmpty() && p.mail.isEmpty()) continue
            sb.append("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:").append(esc(p.name.ifBlank { "No name" })).append("\r\n")
            p.tel.distinct().forEach { sb.append("TEL:").append(esc(it)).append("\r\n") }
            p.mail.distinct().forEach { sb.append("EMAIL:").append(esc(it)).append("\r\n") }
            sb.append("END:VCARD\r\n")
        }
        return sb.toString().toByteArray(Charsets.UTF_8)
    }

    private fun cancelAll() {
        cancelled = true
        Thread { try { post("/cancel", null) } catch (ignored: Exception) { } }.start()   // not on io: it is busy with the transfer
        say("Cancelling…")
    }
}
