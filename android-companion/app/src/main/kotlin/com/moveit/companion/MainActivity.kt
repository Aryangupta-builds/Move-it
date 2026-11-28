package com.moveit.companion

import android.Manifest
import android.accounts.AccountManager
import android.app.Activity
import android.app.AlertDialog
import android.content.ContentUris
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.pm.ApplicationInfo
import android.content.res.ColorStateList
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
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.LayerDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.net.wifi.WifiManager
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
import java.net.InetSocketAddress
import java.net.InterfaceAddress
import java.net.NetworkInterface
import java.net.Socket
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
    private val ACC = 0xFF2DD4BF.toInt()       // teal (same accent as the laptop app)
    private val VIOLET = 0xFF8B5CF6.toInt()
    private val WHITE = 0xFFF5F7FF.toInt()
    private val GREY = 0xFF9AA0C0.toInt()
    private val GREEN = 0xFF34D399.toInt()
    private val RED = 0xFFF87171.toInt()
    private val AMBER = 0xFFFBBF24.toInt()
    private val LINE = 0x26FFFFFF              // hairline
    private val ui = Handler(Looper.getMainLooper())
    private val io = Executors.newSingleThreadExecutor()
    private val side = Executors.newSingleThreadExecutor()   // small messages to the laptop (scan progress) while io is busy
    private val pending = AtomicInteger(0)
    private var lastPct = -1
    private var lastAt = 0L
    private var lastStage = ""
    private val tablet by lazy { resources.configuration.smallestScreenWidthDp >= 600 }
    private lateinit var status: TextView
    private lateinit var statusDot: View
    private lateinit var aurora: AuroraView
    private lateinit var mainView: ScrollView
    private lateinit var hostEdit: EditText
    private lateinit var portEdit: EditText
    private lateinit var codeEdit: EditText
    private lateinit var scanBtn: Button
    private lateinit var wifiBtn: TextView
    private lateinit var cableBtn: TextView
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
    private lateinit var overlayScreen: ScrollView
    private lateinit var panel: LinearLayout
    @Volatile private var choosing = false
    private var choiceGen = 0
    private var phase = 0                        // 0 none / scanning, 1 waiting for the laptop, 2 sending, 3 finished screen
    private var askedPerms = false               // Android's access questions were already shown once in this run
    private var preset = 0                       // 0 everything, 1 accounts + contacts, 2 custom
    private var custom = setOf<String>()
    @Volatile private var chosen = setOf<String>()
    private val found = HashMap<String, List<Media>>()
    private val scanned = HashMap<String, JSONObject>()
    private var apps = JSONArray()
    private var accounts = JSONArray()
    private val ids = listOf("images", "videos", "audio", "contacts", "apps", "accounts")
    private val names = listOf("Photos", "Videos", "Audio", "Contacts", "App list", "Accounts")
    private var wifiLock: WifiManager.WifiLock? = null
    private val rdNs = java.util.concurrent.atomic.AtomicLong(0); private val wrNs = java.util.concurrent.atomic.AtomicLong(0); private val rdBytes = java.util.concurrent.atomic.AtomicLong(0)   // speed check: time spent reading the phone storage vs. pushing into Wi-Fi
    // views of the scanning / waiting / sending screens
    private var scanShown = false
    private var sStep: TextView? = null
    private var sPct: TextView? = null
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
        const val BIG_FILE = 8L * 1024 * 1024; const val RANGES = 4   // a file this big is sent as RANGES parts at the same time (when only 1-2 files are sent)
        const val PARALLEL = 4                                                                 // files sent at the same time
    }

    private val host get() = hostEdit.text.toString().trim()
    private val port get() = portEdit.text.toString().trim().ifEmpty { "50507" }
    private val code get() = codeEdit.text.toString().trim()
    private val ua get() = "MoveItAndroid/1.4.0 (${Build.MANUFACTURER} ${Build.MODEL})"
    private fun ts(v: Float) = if (tablet) v * 1.15f else v

    // ---------------- screen ----------------
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        if (!tablet) requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT   // phones stay upright, tablets may turn
        window.setBackgroundDrawable(ColorDrawable(Color.BLACK))
        window.statusBarColor = Color.BLACK
        window.navigationBarColor = Color.BLACK
        aurora = AuroraView(this)
        val col = MaxWidthLinear(this, dp(if (tablet) 980 else 520)).also { colView = it }.apply { orientation = LinearLayout.VERTICAL; setPadding(dp(24), dp(36), dp(24), dp(32)) }
        val head = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
        head.addView(logoMark(if (tablet) 96 else 80), LinearLayout.LayoutParams(dp(if (tablet) 96 else 80), dp(if (tablet) 96 else 80)).also { it.bottomMargin = dp(12) })
        head.addView(TextView(this).apply { text = "MOVE IT"; textSize = ts(26f); letterSpacing = 0.14f; setTypeface(null, Typeface.BOLD); setTextColor(WHITE); gravity = Gravity.CENTER })
        head.addView(TextView(this).apply { text = "Move everything to your new Windows laptop"; textSize = ts(14f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(6), 0, 0) })
        col.addView(head)
        val st = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER }
        statusDot = View(this).apply { background = dot(AMBER) }
        st.addView(statusDot, LinearLayout.LayoutParams(dp(8), dp(8)).also { it.marginEnd = dp(10) })
        status = TextView(this).apply { text = "Not connected."; textSize = ts(14f); setTextColor(WHITE); gravity = Gravity.CENTER }
        st.addView(status, LinearLayout.LayoutParams(-2, -2))
        col.addView(st, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(24) })

        // 1) how the phone and the laptop are connected (no box: just a title and two outlined choices)
        val c1 = section()
        c1.addView(stepTitle(1, "Connection"))
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        wifiBtn = modeButton("Wireless", false); cableBtn = modeButton("Cable (USB)", true)
        row.addView(wifiBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(14); it.marginEnd = dp(6) })
        row.addView(cableBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(14); it.marginStart = dp(6) })
        c1.addView(row)
        linkHint = TextView(this).apply { textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(12), dp(4), 0) }
        c1.addView(linkHint)
        tetherBtn = ghostButton("Open USB tethering settings") { openTetherSettings() }; c1.addView(tetherBtn)
        c1v = c1

        // 2) pairing with the laptop
        val c2 = section()
        c2.addView(stepTitle(2, "Pair with the laptop"))
        c2.addView(primaryButton("Scan QR from the laptop") { IntentIntegrator(this).setDesiredBarcodeFormats(IntentIntegrator.QR_CODE).setPrompt("Point at the QR code on the laptop").setBeepEnabled(false).initiateScan() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(14) })
        c2.addView(TextView(this).apply { text = "or type what the laptop shows"; textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(18), 0, 0) })
        hostEdit = field(c2, "Laptop address, e.g. 192.168.1.5", InputType.TYPE_CLASS_TEXT)
        portEdit = field(c2, "Port (default 50507)", InputType.TYPE_CLASS_NUMBER)
        codeEdit = field(c2, "6-digit pairing code", InputType.TYPE_CLASS_NUMBER)
        c2.addView(ghostButton("Connect") { connect() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        c2v = c2
        cardsHost = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        cardsHost.addView(c1); cardsHost.addView(c2)
        col.addView(cardsHost, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })

        scanBtn = primaryButton("Scan this phone again") { beginScan() }.also { it.visibility = View.GONE }; col.addView(scanBtn, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        col.addView(TextView(this).apply {
            text = "Nothing leaves this phone until you press Start migration on the laptop. Passwords, app data, SMS and call history are never read or sent."
            textSize = ts(12f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(24), 0, 0)
        })
        mainView = ScrollView(this).apply { setBackgroundColor(Color.TRANSPARENT); isFillViewport = true; isVerticalScrollBarEnabled = false; addView(col, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        panel = MaxWidthLinear(this, dp(if (tablet) 560 else 480)).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(dp(28), dp(36), dp(28), dp(36)) }
        overlayScreen = ScrollView(this).apply { isFillViewport = true; isClickable = true; isVerticalScrollBarEnabled = false; setBackgroundColor(Color.TRANSPARENT); visibility = View.GONE; addView(panel, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        setContentView(FrameLayout(this).apply { setBackgroundColor(Color.BLACK); addView(aurora, FrameLayout.LayoutParams(-1, -1)); addView(mainView); addView(overlayScreen) })
        setMode(false)
        applyWide()
        handleIntent(intent)
    }

    // Tablet turned sideways (wide screen): the two sections sit side by side. Otherwise one column.
    private fun applyWide() {
        val wide = resources.configuration.screenWidthDp >= 840
        cardsHost.orientation = if (wide) LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
        val a = if (wide) LinearLayout.LayoutParams(0, -2, 1f) else LinearLayout.LayoutParams(-1, -2)
        val b = if (wide) LinearLayout.LayoutParams(0, -2, 1f) else LinearLayout.LayoutParams(-1, -2)
        if (wide) { a.marginEnd = dp(24); b.marginStart = dp(24) } else { b.topMargin = dp(30) }
        c1v.layoutParams = a; c2v.layoutParams = b
        val pad = if (tablet && !wide) 72 else 24
        colView.setPadding(dp(pad), dp(36), dp(pad), dp(32))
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

    private fun modeButton(t: String, usb: Boolean) = TextView(this).apply {
        text = t; textSize = ts(15f); setTextColor(WHITE); gravity = Gravity.CENTER; setPadding(dp(12), dp(18), dp(12), dp(16))
        setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(usb), null, null); compoundDrawablePadding = dp(8)
        isClickable = true; setOnClickListener { chooseMode(usb) }
    }

    private fun styleMode(btn: TextView, selected: Boolean) {
        btn.alpha = if (selected) 1f else 0.55f
        btn.background = ripple(GradientDrawable().apply { cornerRadius = dp(24).toFloat(); setColor(if (selected) 0x1A2DD4BF else 0x00000000); setStroke(dp(if (selected) 2 else 1), if (selected) ACC else LINE) })
    }

    private fun chooseMode(c: Boolean) {
        if (running) { say("A migration is running. Cancel it before changing the connection."); return }
        if (c == cable) return
        setMode(c)
        connected = false; showScan(false)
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
    private fun rounded(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }
    private fun dot(color: Int) = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(color) }
    private fun ripple(d: Drawable): Drawable = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), d, null)
    private fun showScan(v: Boolean) { scanBtn.visibility = if (v) View.VISIBLE else View.GONE }
    private fun fx(m: Int, flow: Boolean) { aurora.mode = m; aurora.flow = flow }

    // a section is just a column with a title: no background, no border (seamless on the black screen)
    private fun section() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

    // text field with a thin line under it instead of a filled box; the line turns teal while you type
    private fun field(parent: LinearLayout, hint: String, type: Int): EditText {
        val e = EditText(this).apply {
            this.hint = hint; inputType = type; textSize = ts(16f); setTextColor(WHITE); setHintTextColor(0x66FFFFFF)
            setBackgroundColor(Color.TRANSPARENT); setPadding(dp(4), dp(14), dp(4), dp(10)); maxLines = 1
        }
        val line = View(this).apply { setBackgroundColor(LINE) }
        e.setOnFocusChangeListener { _, focus -> line.setBackgroundColor(if (focus) ACC else LINE) }
        parent.addView(e, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(4) })
        parent.addView(line, LinearLayout.LayoutParams(-1, dp(1)))
        return e
    }

    private fun Button.on(v: Boolean) { isEnabled = v; alpha = if (v) 1f else 0.4f }
    private fun baseButton(t: String, click: () -> Unit) = Button(this).apply {
        text = t; setTextColor(WHITE); isAllCaps = false; textSize = ts(16f); setTypeface(null, Typeface.BOLD); setPadding(dp(20), dp(15), dp(20), dp(15))
        stateListAnimator = null; elevation = 0f; minHeight = 0; minimumHeight = 0
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) }; gravity = Gravity.CENTER; setOnClickListener { click() }
    }
    // filled pill: violet to teal (the laptop app's colours)
    private fun primaryButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        background = ripple(GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, intArrayOf(VIOLET, ACC)).apply { cornerRadius = dp(30).toFloat() })
    }
    // outlined pill
    private fun ghostButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        background = ripple(GradientDrawable().apply { cornerRadius = dp(30).toFloat(); setColor(0x00000000); setStroke(dp(1), 0x55FFFFFF) })
    }
    private fun dangerButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(RED)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(30).toFloat(); setColor(0x00000000); setStroke(dp(1), 0x88F87171.toInt()) })
    }
    // the MOVE IT logo (same picture as the app icon)
    private fun logoMark(sizeDp: Int) = ImageView(this).apply { setImageResource(R.drawable.ic_launcher); scaleType = ImageView.ScaleType.FIT_CENTER; adjustViewBounds = true }
    private fun overlayLogo() { panel.addView(logoMark(56), LinearLayout.LayoutParams(dp(56), dp(56)).also { it.bottomMargin = dp(10); it.gravity = Gravity.CENTER_HORIZONTAL }) }
    private fun stepTitle(n: Int, t: String) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
        addView(TextView(this@MainActivity).apply {
            text = n.toString(); textSize = ts(12f); setTextColor(ACC); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(0x00000000); setStroke(dp(1), ACC) }
        }, LinearLayout.LayoutParams(dp(26), dp(26)).also { it.marginEnd = dp(12) })
        addView(TextView(this@MainActivity).apply { text = t; textSize = ts(17f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
    }
    // green = connected / done, red = problem, amber = working / not connected (the colour constants are only used to pick the dot colour)
    private fun say(t: String, color: Int = 0x44F59E0B) = ui.post {
        status.text = t
        statusDot.background = dot(when (color) { 0x5522C55E -> GREEN; 0x55EF4444 -> RED; else -> AMBER })
    }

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
                connected = true; say("Connected to $name$via", 0x5522C55E)
                ui.post { showScan(true); if (!running) beginScan() }   // scanning starts the moment the laptop answers: the laptop shows its scan animation too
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

    // Shows the scanning screen at once. If Android still has to ask for access, its questions come on top of this screen (all in one go);
    // whatever is refused is simply skipped.
    private fun beginScan() {
        if (running) return
        val missing = permGroups().flatMap { it.list }.distinct().filter { !has(it) }
        showScanScreen("Getting ready…")
        if (missing.isNotEmpty() && !askedPerms) {
            askedPerms = true
            sStep?.text = "Allow access when Android asks"
            report(0, "Waiting for access", "perm")
            keepAlive()
            requestPermissions(missing.toTypedArray(), 8)
        } else io.execute { scanAndWait() }
    }

    @Deprecated("legacy permission callback")
    override fun onRequestPermissionsResult(rq: Int, perms: Array<out String>, res: IntArray) {
        if (rq != 8) return
        choosing = false
        io.execute { scanAndWait() }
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
        ui.post { showScanScreen("Getting ready…") }
        fun progress(i: Int, part: Float, text: String) {
            val p = ((i + part) * 100 / 6).toInt()
            ui.post { sPct?.text = "$p%"; sStep?.text = text }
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

    // ---------------- overlay screens (transparent: the aurora shows through, nothing is boxed) ----------------
    private fun openOverlay() {
        wSub = null; tRing = null; tFile = null; tCount = null; tBytes = null; tSpeed = null; tNote = null; sStep = null; sPct = null; scanShown = false
        panel.removeAllViews(); mainView.visibility = View.GONE; overlayScreen.visibility = View.VISIBLE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); fx(AuroraView.IDLE, false)
    }
    private fun closeOverlay() {
        choosing = false; phase = 0; scanShown = false
        overlayScreen.visibility = View.GONE; mainView.visibility = View.VISIBLE; panel.removeAllViews()
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); fx(AuroraView.IDLE, false); showScan(connected)
    }
    private fun label(t: String, size: Float, color: Int) = TextView(this).apply { text = t; textSize = ts(size); setTextColor(color); gravity = Gravity.CENTER; setPadding(0, dp(6), 0, dp(6)) }
    private fun heading(t: String, color: Int = WHITE) = label(t, 26f, color).apply { setTypeface(Typeface.create("sans-serif-light", Typeface.NORMAL), Typeface.NORMAL) }
    private fun ring(m: Int): RingView = RingView(this).apply { mode = m }
    private fun ringSize() = dp(if (tablet) 230 else 190)
    private fun hairline() = View(this).apply { setBackgroundColor(LINE) }

    // scanning screen: phone / tablet picture with the scan line, the percent, particles flying in
    private fun showScanScreen(sub: String) {
        if (scanShown) return
        openOverlay(); scanShown = true; phase = 0
        fx(AuroraView.IDLE, true)
        panel.addView(heading("Scanning this device"))
        sStep = label(sub, 14f, GREY).also { panel.addView(it) }
        panel.addView(ScanView(this), LinearLayout.LayoutParams(-1, dp(if (tablet) 380 else 320)))
        sPct = label("0%", 34f, ACC).also { panel.addView(it) }
    }

    private fun setFor(p: Int) = when (p) { 0 -> ids.toSet(); 1 -> setOf("contacts", "accounts"); else -> custom }
    private fun summary(set: Set<String>): String {
        val bytes = set.sumOf { scanned[it]?.optLong("bytes") ?: 0L }
        val size = if (bytes >= 1L shl 30) "%.2f GB".format(bytes / 1073741824.0) else "%.1f MB".format(bytes / 1048576.0)
        val minutes = maxOf(1L, bytes / (if (cable) 40_000_000L else 20_000_000L) / 60)   // rough estimate
        return "$size, about $minutes min"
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
        panel.addView(heading("Select data to transfer"))
        panel.addView(label("Choose what to move to your laptop.", 14f, GREY))
        panel.addView(View(this), LinearLayout.LayoutParams(-1, dp(14)))
        panel.addView(hairline(), LinearLayout.LayoutParams(-1, dp(1)))
        option(0, "Everything", summary(setFor(0)))
        option(1, "Just accounts and contacts", summary(setFor(1)) + "\nCalls and messages cannot be moved.")
        option(2, "Custom", if (custom.isEmpty()) "Choose items yourself" else summary(custom))
        if (scanned.values.any { it.optString("state") == "denied" })
            panel.addView(label("Some access is off. Open settings", 14f, AMBER).apply {
                paintFlags = paintFlags or Paint.UNDERLINE_TEXT_FLAG; setPadding(0, dp(18), 0, dp(4))
                setOnClickListener { try { startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null))) } catch (e: Exception) { } }
            })
        panel.addView(label("See what can't be transferred", 14f, GREY).apply {
            paintFlags = paintFlags or Paint.UNDERLINE_TEXT_FLAG; setPadding(0, dp(14), 0, dp(8))
            setOnClickListener { AlertDialog.Builder(this@MainActivity).setTitle("Cannot be transferred")
                .setMessage("Passwords and sign-ins, SMS and call history, app data and app files, phone settings, home screen layout. Documents are not supported yet.")
                .setPositiveButton("OK", null).show() }
        })
        panel.addView(primaryButton("Next") { sendChoice() })
    }

    private fun radio(on: Boolean): Drawable {
        val ring = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(0x00000000); setStroke(dp(2), if (on) ACC else 0x66FFFFFF) }
        if (!on) return ring
        val inner = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(ACC) }
        return LayerDrawable(arrayOf<Drawable>(ring, inner)).also { it.setLayerInset(1, dp(6), dp(6), dp(6), dp(6)) }
    }

    // one choice: title + small text + a round selector. No box: rows are separated by a hairline, the picked row turns teal.
    private fun option(p: Int, title: String, sub: String) {
        val on = preset == p
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(4), dp(18), dp(4), dp(18))
            background = ripple(ColorDrawable(Color.TRANSPARENT))
            isSelected = on
            setOnClickListener { preset = p; if (p == 2) pickCustom() else showChoice() }
        }
        val texts = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        texts.addView(TextView(this).apply { text = title; textSize = ts(17f); setTextColor(if (on) ACC else WHITE); setTypeface(null, Typeface.BOLD) })
        texts.addView(TextView(this).apply { text = sub; textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(3), 0, 0) })
        box.addView(texts, LinearLayout.LayoutParams(0, -2, 1f))
        box.addView(View(this).apply { background = radio(on) }, LinearLayout.LayoutParams(dp(24), dp(24)).also { it.marginStart = dp(14) })
        panel.addView(box, LinearLayout.LayoutParams(-1, -2))
        panel.addView(hairline(), LinearLayout.LayoutParams(-1, dp(1)))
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
        panel.addView(heading("Waiting for the laptop"))
        wSub = label(sub, 14f, GREY).also { panel.addView(it) }
        panel.addView(ghostButton("Cancel") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })
    }

    // sending screen: ring with percent, file name, counts, speed. Particles fly in while data moves.
    private fun showTransfer() {
        phase = 2; openOverlay(); fx(AuroraView.IDLE, true)
        tRing = ring(RingView.PROGRESS).also { panel.addView(it, LinearLayout.LayoutParams(ringSize(), ringSize()).also { lp -> lp.bottomMargin = dp(14) }) }
        panel.addView(heading("Sending to the laptop"))
        tFile = label("Starting…", 15f, WHITE).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE }.also { panel.addView(it) }
        tCount = label("", 14f, WHITE).also { panel.addView(it) }
        tBytes = label("", 14f, GREY).also { panel.addView(it) }
        tSpeed = label("", 14f, ACC).also { panel.addView(it) }
        tNote = label("", 14f, AMBER).also { panel.addView(it) }
        panel.addView(dangerButton("Cancel migration") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
    }

    // finished screen: tick (all good) or cross (problems / cancelled)
    private fun showDone(kind: Int, title: String, lines: List<String>) {
        phase = 3; openOverlay()
        fx(if (kind == K_OK) AuroraView.OK else if (kind == K_PROBLEM) AuroraView.BAD else AuroraView.IDLE, false)
        panel.addView(ring(if (kind == K_OK) RingView.DONE else RingView.ERROR), LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(18) })
        panel.addView(heading(title, if (kind == K_OK) GREEN else if (kind == K_CANCEL) AMBER else RED))
        for (t in lines) panel.addView(label(t, 14f, if (t == lines.first()) WHITE else GREY))
        panel.addView(primaryButton("Done") { closeOverlay() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(24) })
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
        if (overlayScreen.visibility != View.VISIBLE) { super.onBackPressed(); return }
        when {
            phase == 1 || phase == 2 -> confirmCancel()
            phase == 3 -> closeOverlay()
            choosing && !running -> { closeOverlay(); say("Selection closed. Tap Scan this phone again to start.") }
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

    private fun readStatus(s: Socket): Int = try {
        val line = s.getInputStream().bufferedReader().readLine() ?: ""
        line.split(" ").getOrNull(1)?.toIntOrNull() ?: 0
    } catch (e: Exception) { 0 }

    // opens a file of the phone at byte position off (off = 0: normal stream). Used by the parallel parts of a big file.
    private fun openAt(uri: Uri, off: Long): java.io.InputStream? {
        if (off <= 0L) return contentResolver.openInputStream(uri)
        try {
            val pfd = contentResolver.openFileDescriptor(uri, "r")
            if (pfd != null) {
                val fis = java.io.FileInputStream(pfd.fileDescriptor)
                fis.channel.position(off)
                return object : java.io.FilterInputStream(fis) {
                    override fun close() { try { super.close() } finally { try { pfd.close() } catch (ignored: Exception) { } } }
                }
            }
        } catch (ignored: Exception) { }
        val ins = contentResolver.openInputStream(uri) ?: return null
        var left = off
        while (left > 0) { val k = ins.skip(left); if (k <= 0) { if (ins.read() < 0) break; left-- } else left -= k }
        return ins
    }

    // sends ONE file over its own plain socket: big send buffer, no per-chunk HTTP overhead.
    // R_NET = the connection broke (worth sending again), R_FAIL = refused / unreadable (sending again will not help)
    private fun sendOne(j: Job, n: Int, count: Int, sent: Long, total: Long, off: Long, len: Long, fileId: String, onBytes: (Long) -> Unit): Int {
        var sock: Socket? = null
        try {
            val s = Socket(); sock = s
            s.tcpNoDelay = true
            try { s.trafficClass = 0x08 } catch (ignored: Exception) { }   // "I want throughput"
            s.sendBufferSize = 1 shl 20          // must be set before connect() so that a big TCP window is negotiated
            s.connect(InetSocketAddress(host, port.toInt()), 6000)
            s.soTimeout = 60000
            val h = StringBuilder()
            h.append("POST /up HTTP/1.1\r\nHost: ").append(host).append(':').append(port).append("\r\n")
            h.append("User-Agent: ").append(ua.filter { it.code in 32..126 }).append("\r\n")
            h.append("Content-Length: ").append(len).append("\r\n")
            if (fileId.isNotEmpty()) h.append("X-FileId: ").append(fileId).append("\r\nX-FileSize: ").append(j.size).append("\r\nX-FileOffset: ").append(off).append("\r\n")
            h.append("X-Code: ").append(code).append("\r\nX-Batch: ").append(batch).append("\r\n")
            h.append("X-Name: ").append(URLEncoder.encode(j.name, "UTF-8").replace("+", "%20")).append("\r\n")
            h.append("X-Index: ").append(n).append("\r\nX-Count: ").append(count).append("\r\n")
            h.append("X-Offset: ").append(sent).append("\r\nX-BatchTotal: ").append(total).append("\r\nX-Cat: ").append(j.cat).append("\r\n")
            if (j.rel.isNotEmpty()) h.append("X-Rel: ").append(URLEncoder.encode(j.rel, "UTF-8").replace("+", "%20").replace("%2F", "/")).append("\r\n")
            h.append("Connection: close\r\n\r\n")
            val out = s.getOutputStream()
            out.write(h.toString().toByteArray(Charsets.US_ASCII))
            var wrote = 0L
            if (j.bytes != null) { out.write(j.bytes); wrote = j.bytes.size.toLong(); onBytes(wrote) }
            else openAt(j.uri!!, off)?.use { ins ->
                val buf = ByteArray(512 * 1024)
                while (wrote < len && !cancelled) {
                    val t1 = System.nanoTime()
                    val r = ins.read(buf, 0, minOf(buf.size.toLong(), len - wrote).toInt()); if (r < 0) break
                    val t2 = System.nanoTime()
                    out.write(buf, 0, r)
                    val t3 = System.nanoTime()
                    rdNs.addAndGet(t2 - t1); wrNs.addAndGet(t3 - t2); rdBytes.addAndGet(r.toLong())
                    wrote += r; onBytes(wrote)
                }
            }
            out.flush()
            if (cancelled) return R_CANCEL
            val rc = readStatus(s)
            if (rc == 409) { cancelled = true; return R_CANCEL }
            return if (rc == 200 && wrote == len) R_OK else if (rc == 0) R_NET else R_FAIL
        } catch (e: Exception) {
            if (cancelled) return R_CANCEL
            // the laptop may have answered "cancelled" and closed the line while we were still writing
            val rc = try { sock?.soTimeout = 2000; if (sock != null) readStatus(sock) else 0 } catch (x: Exception) { 0 }
            if (rc == 409) { cancelled = true; return R_CANCEL }
            return R_NET
        } finally { try { sock?.close() } catch (ignored: Exception) { } }
    }

    // keeps the Wi-Fi chip out of power-saving while files are sent (phones slow Wi-Fi down on purpose otherwise)
    private fun boostWifi(on: Boolean) {
        try {
            if (on) {
                if (wifiLock == null) {
                    val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
                    @Suppress("DEPRECATION")
                    val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
                    wifiLock = wm.createWifiLock(mode, "moveit")
                }
                wifiLock?.setReferenceCounted(false); wifiLock?.acquire()
            } else wifiLock?.let { if (it.isHeld) it.release() }
        } catch (e: Exception) { }
    }

    private fun upload(plan: JSONObject) {
        boostWifi(true)
        try { uploadInner(plan) } finally { boostWifi(false) }
    }

    private fun uploadInner(plan: JSONObject) {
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
        rdNs.set(0); wrNs.set(0); rdBytes.set(0)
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
        // several files at once (PARALLEL connections): much faster for many photos than one file after the other
        // sends one file (len = j.size, off = 0) or ONE PART of a big file; sends again after a broken connection
        fun sendPart(j: Job, n: Int, off: Long, len: Long, fid: String): Int {
            var counted = 0L; var tries = 0; var res = R_OK
            while (true) {
                res = sendOne(j, n, jobs.size, sentAll.get() - counted, total, off, len, fid) { w2 -> val d = w2 - counted; counted = w2; sentAll.addAndGet(d); tick(j.name, false) }
                if (res != R_NET || cancelled) break
                if (++tries > 3) break
                // the connection broke in the middle: wait for the laptop, then send this file (part) again
                sentAll.addAndGet(-counted); counted = 0L
                say("Connection interrupted. Trying again…")
                ui.post { tNote?.text = "Connection interrupted. Trying again…" }
                if (!waitForLaptop()) { lostA.set(true); break }
                ui.post { tNote?.text = "" }
            }
            sentAll.addAndGet(len - counted)
            return res
        }
        val queue = java.util.concurrent.ConcurrentLinkedQueue(jobs.withIndex().toList())
        val workers = ArrayList<Thread>()
        for (w in 0 until minOf(PARALLEL, jobs.size)) {
            val t = Thread {
                while (!cancelled && !lostA.get()) {
                    val iv = queue.poll() ?: break
                    val j = iv.value; val n = iv.index + 1
                    val nParts = if (j.uri != null && j.bytes == null && j.size >= BIG_FILE && jobs.size <= 2) (if (j.size >= 1024L * 1024 * 1024) RANGES * 2 else RANGES) else 1   // 8 parts from 1 GB
                    val res: Int
                    if (nParts <= 1) res = sendPart(j, n, 0L, j.size, "")
                    else {
                        // ONE big file: several parts at the same time, each over its own connection
                        val fid = "f$n"
                        val chunk = (j.size + nParts - 1) / nParts
                        val results = IntArray(nParts) { R_OK }
                        val ts = ArrayList<Thread>()
                        for (p in 0 until nParts) {
                            val off = p * chunk; val ln = minOf(chunk, j.size - off)
                            if (ln <= 0L) continue
                            val t2 = Thread { results[p] = sendPart(j, n, off, ln, fid) }
                            t2.start(); ts.add(t2)
                        }
                        for (t2 in ts) { try { t2.join() } catch (ignored: InterruptedException) { } }
                        res = if (results.any { it == R_CANCEL }) R_CANCEL else if (results.all { it == R_OK }) R_OK else if (results.any { it == R_NET }) R_NET else R_FAIL
                    }
                    if (res == R_CANCEL || cancelled || lostA.get()) break
                    if (res == R_OK) okA.incrementAndGet() else failedA.incrementAndGet()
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
                end(K_OK, "Transfer complete", listOf("${jobs.size} file(s) sent", "${fmtBytes(total)} in ${fmtTime(secs)}", speedCheck(), "They are on the laptop in the Android-Migration folder."))
            }
            else -> {
                say("Finished: ${jobs.size - failed} sent, $failed failed.", 0x55EF4444)
                end(K_PROBLEM, "Finished with problems", listOf("${jobs.size - failed} of ${jobs.size} files arrived.", "$failed file(s) failed. Start again to send them."))
            }
        }
    }

    // one line that shows where the time went: reading the phone storage or pushing data into Wi-Fi (per connection)
    private fun speedCheck(): String {
        val rb = rdBytes.get()
        if (rb <= 0L) return "Speed check: –"
        val rs = maxOf(rdNs.get() / 1e9, 0.001); val ws = maxOf(wrNs.get() / 1e9, 0.001)
        return "Speed check (one connection): storage read ${fmtBytes((rb / rs).toLong())}/s, Wi-Fi send ${fmtBytes((rb / ws).toLong())}/s"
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
