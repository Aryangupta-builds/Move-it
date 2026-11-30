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
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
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
import com.google.zxing.BarcodeFormat
import com.google.zxing.ResultPoint
import com.journeyapps.barcodescanner.BarcodeCallback
import com.journeyapps.barcodescanner.BarcodeResult
import com.journeyapps.barcodescanner.DecoratedBarcodeView
import com.journeyapps.barcodescanner.DefaultDecoderFactory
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
    // LIGHT theme: soft white-grey background, white cards, blue + cyan accents (names kept so the rest of the code did not change)
    private val ACC get() = Theme.acc             // blue accent (lighter in dark mode)
    private val VIOLET = 0xFF06B6D4.toInt()    // cyan (second colour of the gradient buttons)
    private val WHITE get() = Theme.ink           // main text colour
    private val GREY get() = Theme.grey           // secondary text
    private val GREEN = 0xFF16A34A.toInt()
    private val RED = 0xFFDC2626.toInt()
    private val AMBER = 0xFFF59E0B.toInt()
    private val LINE get() = Theme.line           // hairline / card border
    private val BG get() = Theme.bg               // screen background
    private val CARD get() = Theme.card           // card surface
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
    private lateinit var stepsView: StepsView
    private lateinit var linkView: LinkView
    private var doneKind = 0
    private val openSocks = java.util.concurrent.CopyOnWriteArraySet<Socket>()   // sockets of the running upload (closed at once when the user cancels)
    private lateinit var aurora: AuroraView
    private lateinit var mainView: ScrollView
    private lateinit var hostEdit: EditText
    private lateinit var portEdit: EditText
    private lateinit var codeEdit: EditText
    private lateinit var scanBtn: Button
    private lateinit var wifiBtn: TextView
    private lateinit var cableBtn: TextView
    private lateinit var tetherBtn: Button
    private lateinit var hotBtn: Button
    @Volatile private var tunedParts = 4        // parallel connections for ONE big file, chosen by the link test after connecting
    @Volatile private var linkResult = ""      // text of the link test, shown on the finished screen
    private lateinit var linkHint: TextView
    private lateinit var colView: LinearLayout
    private lateinit var cardsHost: LinearLayout
    private lateinit var c1v: View
    private lateinit var c2v: View
    private lateinit var c3v: View            // the USB cable guide
    private lateinit var modeChip: TextView   // "Wireless" / "USB cable" + Change, on the pairing card
    // NEARBY + SEND FILES: laptops that answer the broadcast; "pickMode" = the person wants to send chosen files instead of moving everything
    private class Near(val name: String, val port: Int, val ready: Boolean, val seen: Long)
    private val nearby = java.util.concurrent.ConcurrentHashMap<String, Near>()
    private var nearList: LinearLayout? = null
    @Volatile private var nearOn = false
    private var pickMode = false
    @Volatile private var pickedJobs: List<Job>? = null
    private var stage = 0                     // 0 = choose Wireless or USB cable, 1 = USB cable guide, 2 = pair with the laptop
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
    private var laptopName = "your laptop"
    @Volatile private var uploading = false           // true while files are being sent (the link test must not disturb that)
    private var dimView: FrameLayout? = null          // black "battery saver" screen
    private var dimText: TextView? = null
    @Volatile private var cpuStartMs = 0L; @Volatile private var wallStartMs = 0L; private val peakHeap = java.util.concurrent.atomic.AtomicLong(0)   // phone CPU / memory during the transfer (for the speed check line)
    private val rdNs = java.util.concurrent.atomic.AtomicLong(0); private val wrNs = java.util.concurrent.atomic.AtomicLong(0); private val rdBytes = java.util.concurrent.atomic.AtomicLong(0)   // speed check: time spent reading the phone storage vs. pushing into Wi-Fi
    // views of the scanning / waiting / sending screens
    private var scanShown = false
    private var sStep: TextView? = null
    private var sPct: TextView? = null
    private var wSub: TextView? = null
    private var tRing: RingView? = null
    private var qrView: DecoratedBarcodeView? = null    // the camera view of the QR scanner (inside this screen, no second activity)
    private var qrLayer: FrameLayout? = null
    private var tLink: TextView? = null                 // the link test line (transfer + connected screens)
    private var dimRing: RingView? = null               // progress ring on the automatic dim screen
    @Volatile private var linkLine = ""                 // result of the link test, shown on screen
    @Volatile private var lastFrac = 0f
    private val catRows = HashMap<String, Triple<TextView, android.widget.ProgressBar, Int>>()   // category rows on the sending screen
    private val dimRun = Runnable { if (phase == 2 && uploading) setDim(true) }
    private var tFile: TextView? = null
    private var tCount: TextView? = null
    private var tBytes: TextView? = null
    private var tSpeed: TextView? = null
    private var tNote: TextView? = null

    private companion object {
        const val R_OK = 0; const val R_NET = 1; const val R_FAIL = 2; const val R_CANCEL = 3   // result of sending one file
        const val K_OK = 1; const val K_PROBLEM = 2; const val K_CANCEL = 3                    // kind of finished screen
        const val BIG_FILE = 8L * 1024 * 1024; const val RANGES = 4   // a file this big is sent as RANGES parts at the same time (when only 1-2 files are sent)
        const val PACK_SMALL = 3L * 1024 * 1024; const val PACK_BYTES = 12L * 1024 * 1024; const val PACK_FILES = 48   // small files are sent in packs (one connection, many files)
        const val PARALLEL = 6                                                                 // files sent at the same time
    }

    private val hostRaw get() = hostEdit.text.toString().trim().removePrefix("http://").removePrefix("https://").trimEnd('/')
    private val host get() = hostRaw.substringBefore(':')   // "192.168.1.13:50507" typed in the address box works too
    private val port get() = portEdit.text.toString().trim().ifEmpty { hostRaw.substringAfter(':', "").ifEmpty { "50507" } }
    private val code get() = codeEdit.text.toString().trim()
    private val ua get() = "MoveItAndroid/1.4.0 (${Build.MANUFACTURER} ${Build.MODEL})"
    private fun ts(v: Float) = if (tablet) v * 1.15f else v

    // ---------------- screen ----------------
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        installCrashReporter()
        Theme.init(this)
        if (!tablet) requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT   // phones stay upright, tablets may turn
        window.setBackgroundDrawable(ColorDrawable(BG))
        window.statusBarColor = BG
        window.navigationBarColor = BG
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = if (Theme.dark) 0 else (View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or (if (Build.VERSION.SDK_INT >= 26) View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR else 0))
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
        stepsView = StepsView(this); stepsView.step = 1
        col.addView(stepsView, LinearLayout.LayoutParams(-1, dp(76)).also { it.topMargin = dp(18) })
        st.background = GradientDrawable().apply { cornerRadius = dp(20).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
        st.setPadding(dp(16), dp(9), dp(16), dp(9))
        col.addView(st, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(8); it.gravity = Gravity.CENTER_HORIZONTAL })

        // 1) how the phone and the laptop are connected (no box: just a title and two outlined choices)
        val c1 = section()
        c1.addView(stepTitle(1, "How do you want to connect?"))
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        wifiBtn = modeButton("Wireless Transfer", false); cableBtn = modeButton("USB Cable Transfer", true)
        row.addView(wifiBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(14); it.marginEnd = dp(6) })
        row.addView(cableBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(14); it.marginStart = dp(6) })
        c1.addView(row)
        c1.addView(primaryButton("Send files to a laptop") { pickMode = true; showStage(2) }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        c1.addView(TextView(this).apply { text = "Laptops nearby"; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(26), 0, 0) })
        nearList = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        c1.addView(nearList)
        drawNearby()
        c1v = c1

        // 1b) USB cable guide (shown only after "USB Cable Transfer" is chosen)
        val c3 = section()
        c3.addView(stepTitle(1, "Connect with a USB cable"))
        fun guide(n: Int, t: String) = c3.addView(TextView(this).apply { text = "$n.  $t"; textSize = ts(14f); setTextColor(GREY); setPadding(dp(4), dp(12), dp(4), 0) })
        guide(1, "Connect the phone to the laptop with a USB data cable. A charge-only cable will not work.")
        guide(2, "Turn on USB debugging. First open Settings > About phone and tap Build number 7 times. Then open Settings > System > Developer options and turn on USB debugging.")
        guide(3, "If the phone asks \"Allow USB debugging?\", tap Allow.")
        guide(4, "Turn on USB tethering (Settings > Hotspot & tethering > USB tethering). This is the setting that carries the files. It may use mobile data, so turn it off if needed.")
        guide(5, "On the laptop choose Cable.")
        c3.addView(ghostButton("Open Developer options") { openDevSettings() })
        c3.addView(ghostButton("Open USB tethering settings") { openTetherSettings() })
        c3.addView(primaryButton("Done, continue") { showStage(2) }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        c3.addView(ghostButton("Back") { showStage(0) })
        c3v = c3

        // 2) pairing with the laptop
        val c2 = section()
        c2.addView(stepTitle(2, "Pair with the laptop"))
        modeChip = TextView(this).apply {
            textSize = ts(14f); setTextColor(ACC); setTypeface(null, Typeface.BOLD); setPadding(dp(4), dp(10), dp(4), dp(4))
            isClickable = true; setOnClickListener { if (running) say("A migration is running. Cancel it before changing the connection.") else showStage(0) }
        }
        c2.addView(modeChip)
        linkHint = TextView(this).apply { textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(4), dp(4), 0) }
        c2.addView(linkHint)
        tetherBtn = ghostButton("Open USB tethering settings") { openTetherSettings() }; c2.addView(tetherBtn)
        hotBtn = ghostButton("No Wi-Fi? Start a hotspot on this phone") { startOwnHotspot() }; c2.addView(hotBtn)
        linkView = LinkView(this)
        c2.addView(linkView, LinearLayout.LayoutParams(-1, dp(96)).also { it.topMargin = dp(6) })
        c2.addView(primaryButton("Scan QR Code") { startQrScan() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
        // manual pairing: a clearly separated block, every value has its own label (what the laptop shows in its "No camera?" box)
        c2.addView(View(this).apply { setBackgroundColor(LINE) }, LinearLayout.LayoutParams(-1, dp(1)).also { it.topMargin = dp(22) })
        c2.addView(TextView(this).apply { text = "Connect manually"; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(18), 0, 0) })
        c2.addView(TextView(this).apply { text = "QR not working or no camera? Type the three values that the laptop shows under \"No camera?\"."; textSize = ts(13f); setTextColor(GREY); setPadding(dp(2), dp(4), 0, 0) })
        fun lab(t: String) = c2.addView(TextView(this).apply { text = t; textSize = ts(12f); setTextColor(GREY); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(14), 0, 0) })
        lab("1  LAPTOP IP ADDRESS")
        hostEdit = field(c2, "e.g. 192.168.1.5", InputType.TYPE_CLASS_TEXT)
        lab("2  PORT")
        portEdit = field(c2, "50507", InputType.TYPE_CLASS_NUMBER); portEdit.setText("50507")
        lab("3  6-DIGIT PAIRING CODE")
        codeEdit = field(c2, "6 digits", InputType.TYPE_CLASS_NUMBER)
        c2.addView(ghostButton("Connect") { connect() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        c2v = c2
        cardsHost = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        cardsHost.addView(c1); cardsHost.addView(c3); cardsHost.addView(c2)
        col.addView(cardsHost, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })

        scanBtn = primaryButton("Scan this phone again") { beginScan() }.also { it.visibility = View.GONE }; col.addView(scanBtn, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        col.addView(TextView(this).apply {
            text = "Your data stays on your devices. Nothing is transferred until you authorize the migration."
            textSize = ts(12f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(24), 0, 0)
        })
        col.addView(TextView(this).apply {
            text = "Build 96  •  ${if (Theme.dark) "Dark" else "Light"} theme (follows the phone)"
            textSize = ts(11f); setTextColor(Theme.hint); gravity = Gravity.CENTER; setPadding(0, dp(8), 0, 0)
        })
        mainView = ScrollView(this).apply { setBackgroundColor(Color.TRANSPARENT); isFillViewport = true; isVerticalScrollBarEnabled = false; addView(col, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        panel = MaxWidthLinear(this, dp(if (tablet) 560 else 480)).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(dp(28), dp(36), dp(28), dp(36)) }
        overlayScreen = ScrollView(this).apply { isFillViewport = true; isClickable = true; isVerticalScrollBarEnabled = false; setBackgroundColor(Color.TRANSPARENT); visibility = View.GONE; addView(panel, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        setContentView(FrameLayout(this).apply { setBackgroundColor(BG); addView(aurora, FrameLayout.LayoutParams(-1, -1)); addView(mainView); addView(overlayScreen) })
        setMode(false)
        applyWide()
        showStage(0)
        handleIntent(intent)
        showLastCrash()
    }

    // If the app ever crashes, the error text is kept and shown the next time the app opens (with a Copy button).
    private fun installCrashReporter() {
        try {
            val prefs = getSharedPreferences("crash", MODE_PRIVATE)
            val old = Thread.getDefaultUncaughtExceptionHandler()
            Thread.setDefaultUncaughtExceptionHandler { t, e ->
                try { prefs.edit().putString("last", android.util.Log.getStackTraceString(e).take(3500)).commit() } catch (x: Throwable) { }
                old?.uncaughtException(t, e)
            }
        } catch (e: Throwable) { }
    }

    private fun showLastCrash() {
        try {
            val prefs = getSharedPreferences("crash", MODE_PRIVATE)
            val txt = prefs.getString("last", null) ?: return
            prefs.edit().remove("last").apply()
            AlertDialog.Builder(this).setTitle("The app closed by itself last time")
                .setMessage(txt)
                .setPositiveButton("Copy") { _, _ ->
                    try { (getSystemService(CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("MOVE IT error", txt)) } catch (x: Throwable) { }
                }
                .setNegativeButton("Close", null).show()
        } catch (e: Throwable) { }
    }

    // Tablet turned sideways (wide screen): the two sections sit side by side. Otherwise one column.
    private fun applyWide() {
        val wide = resources.configuration.screenWidthDp >= 840
        cardsHost.orientation = LinearLayout.VERTICAL
        val pad = if (tablet && !wide) 72 else 24
        colView.setPadding(dp(pad), dp(36), dp(pad), dp(32))
        // only one card is on screen at a time: on a tablet it stays a comfortable width in the middle
        val w = if (tablet) minOf(dp(560), resources.displayMetrics.widthPixels - dp(pad * 2)) else -1
        for (v in listOf(c1v, c2v, c3v)) v.layoutParams = LinearLayout.LayoutParams(w, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }
    }

    // the connect steps, one after the other: choose Wireless or USB cable -> (USB cable guide) -> pair with the laptop
    private fun showStage(n: Int) {
        stage = n
        if (n == 0) pickMode = false
        c1v.visibility = if (n == 0) View.VISIBLE else View.GONE
        c3v.visibility = if (n == 1) View.VISIBLE else View.GONE
        c2v.visibility = if (n == 2) View.VISIBLE else View.GONE
        modeChip.text = (if (cable) "USB cable" else "Wireless") + "  •  Change"
    }

    private fun openDevSettings() {
        try { startActivity(Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)) }
        catch (e: Exception) {
            try { startActivity(Intent(Settings.ACTION_DEVICE_INFO_SETTINGS)) }
            catch (x: Exception) { say("Open the phone's Settings > About phone and tap Build number 7 times.") }
        }
    }

    override fun onConfigurationChanged(n: Configuration) {
        super.onConfigurationChanged(n); applyWide()
        redrawIfThemeChanged()
    }

    // the phone switched between light and dark: build the screen again (not while a migration is on screen)
    private fun redrawIfThemeChanged() {
        if (Theme.systemDark(this) != Theme.dark && !running && overlayScreen.visibility != View.VISIBLE) recreate()
    }

    // ---------------- wireless or cable ----------------
    private fun setMode(c: Boolean) {
        cable = c
        styleMode(wifiBtn, !c); styleMode(cableBtn, c)
        if (::modeChip.isInitialized) modeChip.text = (if (c) "USB cable" else "Wireless") + "  •  Change"
        tetherBtn.visibility = if (c) View.VISIBLE else View.GONE
        hotBtn.visibility = if (c) View.GONE else View.VISIBLE
        linkHint.text = if (c) "1. Connect this phone to the laptop with a USB data cable.\n2. Turn on USB tethering.\n3. On the laptop choose Cable, then scan its QR code."
            else "The phone and the laptop must be on the same Wi-Fi. On the laptop choose Wireless, then scan its QR code.\n" + wifiInfo()
    }

    private fun modeButton(t: String, usb: Boolean) = TextView(this).apply {
        val cap = if (usb) "Fastest for big files" else "Same Wi-Fi, no cable"
        text = android.text.SpannableStringBuilder(t + "\n" + cap).also { sp ->
            sp.setSpan(android.text.style.StyleSpan(Typeface.BOLD), 0, t.length, 0)
            sp.setSpan(android.text.style.RelativeSizeSpan(0.82f), t.length + 1, sp.length, 0)
            sp.setSpan(android.text.style.ForegroundColorSpan(GREY), t.length + 1, sp.length, 0)
        }
        textSize = ts(15f); setTextColor(WHITE); gravity = Gravity.CENTER; setPadding(dp(10), dp(18), dp(10), dp(16))
        setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(usb, GREY), null, null); compoundDrawablePadding = dp(10)
        isClickable = true; setOnClickListener { chooseMode(usb) }
    }

    private fun styleMode(btn: TextView, selected: Boolean) {
        btn.alpha = if (selected) 1f else 0.7f
        btn.setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(btn === cableBtn, if (selected) ACC else GREY), null, null)
        btn.background = ripple(GradientDrawable().apply { cornerRadius = dp(18).toFloat(); setColor(if (selected) 0x142563EB else CARD); setStroke(dp(if (selected) 2 else 1), if (selected) ACC else LINE) })
    }

    private fun chooseMode(c: Boolean) {
        if (running) { say("A migration is running. Cancel it before changing the connection."); return }
        if (c != cable) {
            setMode(c)
            connected = false; showScan(false)
            say("Connection type changed. Scan the QR code on the laptop again.")
        }
        showStage(if (c) 1 else 2)   // Wireless: start pairing at once. USB cable: explain the cable steps first.
    }

    // Wi-Fi logo / USB cable logo, drawn on a 24 x 24 grid (no extra image files needed)
    private fun linkIcon(usb: Boolean, col: Int): BitmapDrawable {
        val size = dp(32)
        val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        val g = Canvas(bmp); g.scale(size / 24f, size / 24f)
        val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = col; style = Paint.Style.STROKE; strokeWidth = 2.2f; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
        val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = col; style = Paint.Style.FILL }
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

    // what kind of Wi-Fi the phone is on (a 2.4 GHz network is the usual reason for a slow transfer)
    private fun wifiInfo(): String = try {
        val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
        @Suppress("DEPRECATION") val i = wm.connectionInfo
        if (hotRes != null) "This phone's own hotspot is on: the laptop must join it."
        else if (i == null || i.networkId == -1) "This phone is not on Wi-Fi. Join the laptop's network, use the cable, or use the phone hotspot (button below)."
        else {
            val band = if (i.frequency >= 5900) "6 GHz" else if (i.frequency >= 4900) "5 GHz" else "2.4 GHz"
            "Wi-Fi: $band, link speed ${i.linkSpeed} Mbps" + (if (i.frequency in 1..3000) ". Slow band: for big files join the 5 GHz network, or use the cable or the hotspot." else "")
        }
    } catch (e: Exception) { "" }

    override fun onResume() { super.onResume(); startNearby(); ui.postDelayed({ if (!running && !isFinishing) askNotifOnce() }, 1000); ui.postDelayed({ if (!running && !isFinishing) askBatteryOnce() }, 12000); try { qrView?.resume() } catch (e: Throwable) { }; redrawIfThemeChanged(); if (!cable && !running) setMode(false) }
    override fun onPause() { nearOn = false; try { qrView?.pause() } catch (e: Throwable) { }; super.onPause() }   // refreshes the Wi-Fi line when the user comes back from Settings

    // HOTSPOT BY THE APP: Android lets an app start a private "local-only" hotspot (no internet, nothing to switch on by hand).
    // Some phones refuse it (for example when tethering is blocked): then the manual guide below opens.
    private var hotRes: WifiManager.LocalOnlyHotspotReservation? = null

    private fun startOwnHotspot() {
        if (Build.VERSION.SDK_INT < 26) { showHotspotHelp(); return }
        val perm = if (Build.VERSION.SDK_INT >= 33) Manifest.permission.NEARBY_WIFI_DEVICES else Manifest.permission.ACCESS_FINE_LOCATION
        if (!has(perm)) { requestPermissions(arrayOf(perm), 10); return }
        hotRes?.let { showHotspotInfo(it); return }
        say("Starting the hotspot…")
        try {
            val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
            wm.startLocalOnlyHotspot(object : WifiManager.LocalOnlyHotspotCallback() {
                override fun onStarted(reservation: WifiManager.LocalOnlyHotspotReservation) { hotRes = reservation; ui.post { setMode(false); say("Hotspot is on."); showHotspotInfo(reservation) } }
                override fun onStopped() { hotRes = null }
                override fun onFailed(reason: Int) { ui.post { say("This phone could not start the hotspot by itself (code $reason). Turn it on by hand."); showHotspotHelp() } }
            }, Handler(Looper.getMainLooper()))
        } catch (e: Exception) { say("Could not start the hotspot: ${e.message}"); showHotspotHelp() }
    }

    private fun showHotspotInfo(r: WifiManager.LocalOnlyHotspotReservation) {
        var ssid = ""; var pass = ""
        try {
            if (Build.VERSION.SDK_INT >= 30) { val c = r.softApConfiguration; ssid = c.ssid ?: ""; pass = c.passphrase ?: "" }
            else { @Suppress("DEPRECATION") val c = r.wifiConfiguration; ssid = c?.SSID ?: ""; pass = c?.preSharedKey ?: "" }
        } catch (e: Exception) { }
        ssid = ssid.trim('"'); pass = pass.trim('"')
        AlertDialog.Builder(this).setTitle("Hotspot is on")
            .setMessage("1. On the laptop, join this Wi-Fi:\n\nName:  $ssid\nPassword:  $pass\n\n2. On the laptop open MOVE IT, choose Wireless. Its QR code now carries the hotspot address.\n3. Come back here and tap Scan QR Code.\n\nNo router and no mobile data needed. This hotspot has no internet, only the transfer.")
            .setPositiveButton("Close", null)
            .setNegativeButton("Turn hotspot off") { _, _ -> try { hotRes?.close() } catch (e: Exception) { }; hotRes = null; say("Hotspot is off.") }
            .show()
    }

    override fun onDestroy() { try { hotRes?.close() } catch (e: Exception) { }; super.onDestroy() }

    private fun showHotspotHelp() {
        AlertDialog.Builder(this).setTitle("Use this phone's hotspot")
            .setMessage("No router needed, and no mobile data is used for the transfer itself.\n\n1. Turn on this phone's Mobile hotspot (5 GHz band if the phone offers it).\n2. Connect the laptop to the hotspot's Wi-Fi name.\n3. On the laptop open MOVE IT: its QR code now carries the hotspot address. Scan it here.\n\nTip: set the laptop's hotspot connection to \"metered\" so Windows does not update in the background.")
            .setPositiveButton("Open hotspot settings") { _, _ -> openTetherSettings() }
            .setNegativeButton("Close", null).show()
    }

    // SPEED IDEA 1: pin all sockets of this app to the Wi-Fi / cable network. Android may otherwise route local traffic badly
    // when the Wi-Fi has "no internet" (it prefers mobile data). Undone when sending ends.
    private fun pinToLan(on: Boolean) {
        try {
            val cm = applicationContext.getSystemService(android.content.Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            if (!on) { cm.bindProcessToNetwork(null); return }
            @Suppress("DEPRECATION")
            val lan = cm.allNetworks.firstOrNull { n ->
                val c = cm.getNetworkCapabilities(n)
                c != null && !c.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) &&
                    (c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || c.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))
            }
            if (lan != null) cm.bindProcessToNetwork(lan)
        } catch (e: Exception) { }
    }

    // SPEED IDEA 2: tell the user WHY it is slow (2.4 GHz band, weak signal, low negotiated link speed)
    private fun wifiHint(): String {
        try {
            val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
            @Suppress("DEPRECATION")
            val i = wm.connectionInfo ?: return ""
            val f = if (Build.VERSION.SDK_INT >= 21) i.frequency else 0
            val ls = i.linkSpeed
            val parts = ArrayList<String>()
            if (f in 2400..2500) parts.add("You are on 2.4 GHz Wi-Fi (slow). Connect both devices to the 5 GHz network.")
            if (i.rssi in -127..-72) parts.add("Wi-Fi signal is weak. Move closer to the router.")
            if (ls in 1..99) parts.add("Wi-Fi link is only $ls Mbps.")
            return parts.joinToString(" ")
        } catch (e: Exception) { return "" }
    }

    // LINK TEST (about 6 seconds, in the background right after connecting): sends zeros to the laptop's /sink with 1, then 4, then 8 connections
    // and measures what each setup really delivers. The best count is used for big files. Nothing is written on the laptop.
    private fun linkTest() {
        try {
            pinToLan(true)
            val counts = intArrayOf(1, 4, 8); val kbs = IntArray(3)
            val zeros = ByteArray(256 * 1024)
            val allow = 1L shl 20   // what each socket can swallow into its buffer before the network is really used: not counted
            for ((idx, n) in counts.withIndex()) {
                val total = java.util.concurrent.atomic.AtomicLong(0)
                val t0 = System.nanoTime(); val deadline = t0 + 2_000_000_000L
                val ts = ArrayList<Thread>()
                repeat(n) {
                    val t = Thread {
                        var sock: Socket? = null
                        try {
                            val sk = Socket(); sock = sk; sk.tcpNoDelay = true; sk.sendBufferSize = 1 shl 20
                            sk.connect(InetSocketAddress(host, port.toInt()), 4000); sk.soTimeout = 8000
                            val want = 64L * 1024 * 1024
                            val out = sk.getOutputStream()
                            out.write("POST /sink HTTP/1.1\r\nHost: $host:$port\r\nX-Code: $code\r\nContent-Length: $want\r\n\r\n".toByteArray())
                            var sent = 0L
                            while (sent < want && System.nanoTime() < deadline && !uploading) { out.write(zeros); sent += zeros.size; total.addAndGet(zeros.size.toLong()) }
                            out.flush()
                        } catch (ignored: Exception) { } finally { try { sock?.close() } catch (ignored: Exception) { } }
                    }
                    t.isDaemon = true; t.start(); ts.add(t)
                }
                for (t in ts) { try { t.join(6000) } catch (ignored: InterruptedException) { } }
                val secs = maxOf((System.nanoTime() - t0) / 1e9, 0.2)
                kbs[idx] = (maxOf(0L, total.get() - n * allow) / secs / 1024).toInt()
                if (uploading) { if (linkLine.isEmpty()) { linkLine = "Link test: skipped (sending started first)"; ui.post { tLink?.text = linkLine } }; return }   // sending started: stop testing, do not disturb it
            }
            val (a, b, c) = Triple(kbs[0], kbs[1], kbs[2])
            tunedParts = if (a <= 0 && b <= 0 && c <= 0) 4 else if (c > b * 1.15 && c > a) 8 else if (b > a * 1.15) 4 else 1
            fun mb(k: Int) = "%.1f MB/s".format(k / 1024.0)
            val best = maxOf(a, maxOf(b, c))
            val advice = (if (best in 1..10239) "Link is under 10 MB/s. For top speed use the 5 GHz Wi-Fi, the USB cable, or this phone's hotspot." else "") + wifiHint().let { if (it.isEmpty()) "" else (if (best in 1..10239) "\n" else "") + it }
            val live = if (best > 0) "Speed test: up to ${mb(best)} (${if (tunedParts <= 1) "1 connection" else "$tunedParts connections"} work best)." + (if (advice.isEmpty()) "" else "\n$advice") else ""
            if (live.isNotEmpty()) ui.post { if (connected && !uploading && status.text.startsWith("Connected")) status.text = status.text.toString().substringBefore("\n\u26A1") + "\n\u26A1 " + live }
            linkLine = if (best > 0) "Link test: up to ${mb(best)}  •  " + (if (tunedParts <= 1) "1 connection works best" else "$tunedParts connections work best") + (if (advice.isEmpty()) "" else "\n$advice") else "Link test: no result"
            ui.post { tLink?.text = linkLine }
            linkResult = "Link test: 1 connection ${mb(a)}, 4 connections ${mb(b)}, 8 connections ${mb(c)}. Big files use ${if (tunedParts <= 1) "1 connection" else "$tunedParts parallel connections"}."
        } catch (ignored: Exception) { }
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

    // QR scanner: ask for the camera first (before this the button did nothing when the permission was missing)
    private fun startQrScan() {
        if (Build.VERSION.SDK_INT >= 23 && checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) { requestPermissions(arrayOf(Manifest.permission.CAMERA), 9); return }
        if (qrLayer != null) return
        try {
            val content = findViewById<android.view.ViewGroup>(android.R.id.content)
            val bv = DecoratedBarcodeView(this)
            bv.setStatusText("Point at the QR code on the laptop")
            bv.barcodeView.decoderFactory = DefaultDecoderFactory(listOf(BarcodeFormat.QR_CODE))
            val layer = FrameLayout(this).apply { setBackgroundColor(Color.BLACK); isClickable = true }
            layer.addView(bv, FrameLayout.LayoutParams(-1, -1))
            layer.addView(ghostButton("Cancel") { closeQr() }, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.BOTTOM; it.setMargins(dp(24), 0, dp(24), dp(40)) })
            content.addView(layer, FrameLayout.LayoutParams(-1, -1))
            qrView = bv; qrLayer = layer
            bv.decodeSingle(object : BarcodeCallback {
                override fun barcodeResult(result: BarcodeResult) { val t = result.text; ui.post { closeQr(); onQrText(t) } }
                override fun possibleResultPoints(resultPoints: List<ResultPoint>) { }
            })
            bv.resume()
        } catch (e: Throwable) {
            closeQr()
            say("Could not open the camera: ${e.message}. Type the address and code instead.", 0x55EF4444)
        }
    }

    private fun closeQr() {
        try { qrView?.pause() } catch (e: Throwable) { }
        try { qrLayer?.let { (it.parent as? android.view.ViewGroup)?.removeView(it) } } catch (e: Throwable) { }
        qrView = null; qrLayer = null
    }

    // text of a scanned QR code: http://<pc-ip>:50507/?c=123456
    private fun onQrText(text: String?) {
        if (text == null) return
        val u = Uri.parse(text)
        if (u.host.isNullOrBlank()) { say("That QR code is not from MOVE IT."); return }
        fill(u.host, if (u.port > 0) u.port.toString() else "50507", u.getQueryParameter("c"), true)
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
        if (stage != 2) showStage(2)
        if (!h.isNullOrBlank()) hostEdit.setText(h)
        if (!p.isNullOrBlank()) portEdit.setText(p)
        if (!c.isNullOrBlank()) codeEdit.setText(c)
        if (go && host.isNotEmpty() && code.isNotEmpty()) connect()
    }

    @Deprecated("ZXing legacy result callback")
    override fun onActivityResult(rq: Int, rs: Int, data: Intent?) {
        if (rq == 21) { onFilesPicked(if (rs == RESULT_OK) data else null); return }
        val text = IntentIntegrator.parseActivityResult(rq, rs, data)?.contents
        if (text == null) { super.onActivityResult(rq, rs, data); return }
        onQrText(text)
    }

    // ---------------- small helpers ----------------
    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun rounded(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }
    private fun dot(color: Int) = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(color) }
    private fun ripple(d: Drawable): Drawable = RippleDrawable(ColorStateList.valueOf(0x222563EB), d, null)
    private fun showScan(v: Boolean) { scanBtn.visibility = if (v) View.VISIBLE else View.GONE }
    private fun fx(m: Int, flow: Boolean) { aurora.mode = m; aurora.flow = flow }

    // a section is a white rounded card with a thin border
    private fun section() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(20), dp(20), dp(22))
        background = GradientDrawable().apply { cornerRadius = dp(22).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
        elevation = dp(2).toFloat()
    }

    // text field: light rounded box with a thin border that turns blue while you type
    private fun field(parent: LinearLayout, hint: String, type: Int): EditText {
        fun bg(f: Boolean) = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(Theme.field); setStroke(dp(if (f) 2 else 1), if (f) ACC else LINE) }
        val e = EditText(this).apply {
            this.hint = hint; inputType = type; textSize = ts(16f); setTextColor(WHITE); setHintTextColor(Theme.hint)
            background = bg(false); setPadding(dp(14), dp(13), dp(14), dp(13)); maxLines = 1
        }
        e.setOnFocusChangeListener { _, focus -> e.background = bg(focus) }
        parent.addView(e, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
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
        setTextColor(Color.WHITE)
        background = ripple(GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, intArrayOf(VIOLET, ACC)).apply { cornerRadius = dp(30).toFloat() })
    }
    // outlined pill
    private fun ghostButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(ACC)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(30).toFloat(); setColor(CARD); setStroke(dp(1), ACC) })
    }
    private fun dangerButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(RED)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(30).toFloat(); setColor(0x00000000); setStroke(dp(1), 0x88DC2626.toInt()) })
    }
    // the MOVE IT logo (same picture as the app icon)
    private fun logoMark(sizeDp: Int) = ImageView(this).apply { setImageResource(R.drawable.ic_launcher); scaleType = ImageView.ScaleType.FIT_CENTER; adjustViewBounds = true }
    private fun overlayLogo() { panel.addView(logoMark(56), LinearLayout.LayoutParams(dp(56), dp(56)).also { it.bottomMargin = dp(10); it.gravity = Gravity.CENTER_HORIZONTAL }) }
    private fun stepTitle(n: Int, t: String) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
        addView(TextView(this@MainActivity).apply { text = t; textSize = ts(17f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
    }
    // green = connected / done, red = problem, amber = working / not connected (the colour constants are only used to pick the dot colour)
    private fun say(t: String, color: Int = 0x44F59E0B) = ui.post {
        status.text = t
        statusDot.background = dot(when (color) { 0x5522C55E -> GREEN; 0x55EF4444 -> RED; else -> AMBER })
        linkView.state = if (color == 0x5522C55E) 2 else if (color == 0x55EF4444) 3 else if (t.startsWith("Connecting")) 1 else 0
        stepsView.step = if (color == 0x5522C55E) 3 else if (t.startsWith("Connecting")) 2 else 1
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
                val name = JSONObject(get("/hello")).optString("name", "your laptop"); laptopName = name; linkResult = ""; linkLine = ""
                val via = if (!cable) "" else if (onUsb) " over the USB cable" else ".\nCould not confirm that this goes over the USB cable"
                connected = true; say("Connected to $name$via", 0x5522C55E)
                if (pickMode) { ui.post { pickFiles() } } else ui.post { showScan(true); if (!running) beginScan() }   // scanning starts the moment the laptop answers: the laptop shows its scan animation too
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
        if (rq == 9) {
            if (res.isNotEmpty() && res[0] == PackageManager.PERMISSION_GRANTED) startQrScan()
            else say("Camera permission is off. Allow Camera for MOVE IT in the phone's Settings, or type the address and code.", 0x55EF4444)
            return
        }
        if (rq == 10) {
            if (res.isNotEmpty() && res[0] == PackageManager.PERMISSION_GRANTED) startOwnHotspot()
            else say("Permission is off. Allow it for MOVE IT in Settings, or turn the hotspot on by hand.", 0x55EF4444)
            return
        }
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
        keepRunning(true)
        ui.post { showScanScreen("Getting ready…") }
        fun progress(i: Int, part: Float, text: String) {
            val p = ((i + part) * 100 / 6).toInt()
            ui.post { sPct?.text = "$p%"; sStep?.text = text }
            report(p, text, "scan")   // the laptop shows the same percent
        }
        var scanOk = false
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
            report(100, "Scan complete", "choose")
            scanOk = true
        } catch (e: Exception) { ui.post { closeOverlay() }; say("Scan failed: ${e.message}", 0x55EF4444) }
        if (!scanOk) { running = false; keepRunning(false); return }
        Thread.sleep(600)
        ui.post { showConnectedScreen() }   // phone: only "Connected to <laptop>"; the laptop shows what to move
        sendScanToLaptop()
    }

    // ---------------- overlay screens (transparent: the aurora shows through, nothing is boxed) ----------------
    private fun openOverlay() {
        wSub = null; tRing = null; tLink = null; tFile = null; tCount = null; tBytes = null; tSpeed = null; tNote = null; sStep = null; sPct = null; scanShown = false
        panel.removeAllViews(); mainView.visibility = View.GONE; overlayScreen.visibility = View.VISIBLE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); fx(AuroraView.IDLE, false)
        val step = when (phase) { 1 -> 3; 2 -> 4; 3 -> if (doneKind == K_OK) 5 else 4; else -> 3 }
        panel.addView(StepsView(this).also { it.step = step }, LinearLayout.LayoutParams(-1, dp(76)).also { it.bottomMargin = dp(14) })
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

    // keeps the laptop connection alive while the user decides
    private fun keepAlive() {
        if (choosing) return
        choosing = true; val gen = ++choiceGen
        Thread { while (choosing && gen == choiceGen && !isDestroyed) { try { get("/status") } catch (ignored: Exception) { }; Thread.sleep(4000) } }.start()
    }

    // ---------------- the laptop asks what to move ----------------
    private fun sendScanToLaptop() {
        batch = System.currentTimeMillis().toString(36)
        try {
            val cats = JSONArray()
            for (id in listOf("images", "videos", "audio", "contacts")) { val o = scanned[id] ?: continue; cats.put(o) }
            cats.put(cat("documents", "unavailable", 0, 0, "Android only lets an app read documents in folders you pick. Not in this version."))
            cats.put(cat("messages", "unavailable", 0, 0, "SMS and call history are restricted by Android. This app does not read them."))
            cats.put(cat("settings", "unavailable", 0, 0, "Phone settings cannot be read by an ordinary app."))
            cats.put(cat("homescreen", "unavailable", 0, 0, "Home screen layout cannot be read by an ordinary app."))
            // no "chosen" list: the laptop shows the choice screen (Everything / Essential / Custom) and sends back the plan
            val body = JSONObject().put("v", 1)
                .put("device", JSONObject().put("name", Build.MODEL).put("model", "${Build.MANUFACTURER} ${Build.MODEL}").put("android", Build.VERSION.RELEASE).put("tablet", tablet))
                .put("categories", cats).put("apps", apps).put("accounts", accounts)
            post("/android/scan", body.toString().toByteArray(Charsets.UTF_8))
            say("Connected to $laptopName. Choose what to move on the laptop.", 0x5522C55E)
            Thread { linkTest() }.also { it.isDaemon = true }.start()   // speed test while the person chooses on the laptop
            waitForPlan()
        } catch (e: Exception) {
            say("Could not send: ${e.message}", 0x55EF4444)
            end(K_PROBLEM, "Could not reach the laptop", listOf("${e.message}", "Check the connection and the pairing code, then try again."))
        } finally {
            running = false; keepRunning(false); ui.post { setDim(false); window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
        }
    }

    // keeps the app and the CPU awake (foreground service) so the transfer continues with the screen off
    private fun keepRunning(on: Boolean) {
        try {
            val i = Intent(this, TransferService::class.java)
            if (on) { if (Build.VERSION.SDK_INT >= 26) startForegroundService(i) else startService(i) } else stopService(i)
        } catch (e: Exception) { }
    }

    // battery saver: switches on by itself a few seconds after you stop touching the phone while sending.
    // Black screen, the MOVE IT logo and the progress ring, minimum brightness. The transfer goes on. Tap to wake.
    private fun setDim(on: Boolean) {
        try {
            val content = findViewById<android.view.ViewGroup>(android.R.id.content)
            val lp = window.attributes
            if (on) {
                if (dimView != null) return
                val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
                box.addView(logoMark(56), LinearLayout.LayoutParams(dp(56), dp(56)).also { it.bottomMargin = dp(20) })
                val rg = RingView(this).apply { mode = RingView.PROGRESS; onDark = true; setProgress(lastFrac) }
                dimRing = rg; box.addView(rg, LinearLayout.LayoutParams(dp(190), dp(190)))
                val tx = TextView(this).apply { setTextColor(0xFF7A8496.toInt()); textSize = 14f; gravity = Gravity.CENTER; setPadding(0, dp(16), 0, 0); text = "Sending to the laptop…\nTap the screen to wake it up" }
                dimText = tx; box.addView(tx)
                val v = FrameLayout(this).apply { setBackgroundColor(Color.BLACK); isClickable = true; setOnClickListener { setDim(false) }; addView(box, FrameLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.CENTER }) }
                dimView = v; content.addView(v, FrameLayout.LayoutParams(-1, -1))
                lp.screenBrightness = 0.01f
            } else {
                dimView?.let { content.removeView(it) }; dimView = null; dimText = null; dimRing = null
                lp.screenBrightness = WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE
                armDim()
            }
            window.attributes = lp
        } catch (e: Exception) { }
    }

    // after 20 seconds without a touch while sending, the dim screen comes on by itself
    private fun armDim() {
        ui.removeCallbacks(dimRun)
        if (phase == 2 && uploading && dimView == null) ui.postDelayed(dimRun, 20_000L)
    }

    override fun onUserInteraction() { super.onUserInteraction(); armDim() }

    // after the scan: only the laptop's name. Everything else (what to move) is decided on the laptop.
    private fun showConnectedScreen() {
        phase = 1; openOverlay()
        overlayLogo()
        panel.addView(ring(RingView.DONE), LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(18) })
        panel.addView(heading("Connected to $laptopName", GREEN))
        wSub = label("Scan finished. Choose what to move on the laptop.", 14f, GREY).also { panel.addView(it) }
        tLink = label(if (linkLine.isEmpty()) "Testing the link…" else linkLine, 12f, GREY).also { panel.addView(it) }
        panel.addView(ghostButton("Cancel") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })
    }

    // sending screen (like a phone-switch app): big ring, numbers, link test, one row per category with its own bar
    private fun showTransfer(catTotal: Map<String, Int>) {
        phase = 2; openOverlay(); fx(AuroraView.IDLE, true)
        panel.addView(heading("Sending to the laptop"))
        tRing = ring(RingView.PROGRESS).also { panel.addView(it, LinearLayout.LayoutParams(ringSize(), ringSize()).also { lp -> lp.bottomMargin = dp(8) }) }
        tBytes = label("", 15f, WHITE).also { panel.addView(it) }
        tSpeed = label("", 14f, ACC).also { panel.addView(it) }
        tCount = label("", 13f, GREY).also { panel.addView(it) }
        tFile = label("Starting…", 12f, GREY).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE }.also { panel.addView(it) }
        tLink = label(if (linkLine.isEmpty()) "Testing the link…" else linkLine, 12f, GREY).also { panel.addView(it) }
        catRows.clear()
        if (catTotal.isNotEmpty()) {
            val card = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL; setPadding(dp(16), dp(4), dp(16), dp(4))
                background = GradientDrawable().apply { cornerRadius = dp(20).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
            }
            val colors = mapOf("images" to 0xFFEC4899.toInt(), "videos" to 0xFF8B5CF6.toInt(), "audio" to 0xFF14B8A6.toInt(), "contacts" to 0xFF22C55E.toInt())
            val titles = mapOf("images" to "Photos", "videos" to "Videos", "audio" to "Audio", "contacts" to "Contacts")
            var i = 0
            for ((id, n) in catTotal) {
                val color = colors[id] ?: ACC; val title = titles[id] ?: id
                val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(0, dp(12), 0, dp(12)) }
                row.addView(TextView(this).apply { text = title.take(1); setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; textSize = ts(15f); background = dot(color) },
                    LinearLayout.LayoutParams(dp(38), dp(38)).also { it.marginEnd = dp(12) })
                val mid = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
                mid.addView(TextView(this).apply { text = title; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
                val bar = android.widget.ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal).apply {
                    max = maxOf(1, n); progress = 0
                    progressTintList = ColorStateList.valueOf(color); progressBackgroundTintList = ColorStateList.valueOf(Theme.track)
                }
                mid.addView(bar, LinearLayout.LayoutParams(-1, dp(6)).also { it.topMargin = dp(8) })
                row.addView(mid, LinearLayout.LayoutParams(0, -2, 1f))
                val cnt = TextView(this).apply { text = "0 / $n"; textSize = ts(13f); setTextColor(GREY); setPadding(dp(12), 0, 0, 0) }
                row.addView(cnt)
                card.addView(row)
                if (++i < catTotal.size) card.addView(hairline(), LinearLayout.LayoutParams(-1, dp(1)))
                catRows[id] = Triple(cnt, bar, n)
            }
            panel.addView(card, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        }
        tNote = label("", 14f, AMBER).also { panel.addView(it) }
        panel.addView(label("The screen dims by itself to save battery. Tap it to wake it up. The transfer also continues if the screen turns off.", 12f, GREY).apply { setPadding(0, dp(16), 0, dp(4)) })
        panel.addView(dangerButton("Cancel migration") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        armDim()
    }

    // finished screen: tick (all good) or cross (problems / cancelled)
    private fun showDone(kind: Int, title: String, lines: List<String>) {
        if (kind == K_OK || kind == K_PROBLEM) TransferService.finished(applicationContext, title, lines.firstOrNull() ?: "")
        ui.removeCallbacks(dimRun); setDim(false); doneKind = kind; phase = 3; openOverlay()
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
        if (qrLayer != null) { closeQr(); return }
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
            val s = Socket(); sock = s; openSocks.add(s)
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
                // READ-AHEAD: one thread reads the phone storage into a few buffers while this thread pushes the previous buffer into Wi-Fi
                // (before, both waited for each other). Four 512 KB buffers go round and round, so memory stays small.
                class Blk(val b: ByteArray, var n: Int)
                val full = java.util.concurrent.ArrayBlockingQueue<Blk>(5); val free = java.util.concurrent.ArrayBlockingQueue<Blk>(4)
                repeat(4) { free.add(Blk(ByteArray(512 * 1024), 0)) }
                val eof = Blk(ByteArray(0), -1)
                val stopRd = java.util.concurrent.atomic.AtomicBoolean(false)
                fun give(b: Blk) { while (!stopRd.get() && !full.offer(b, 200, java.util.concurrent.TimeUnit.MILLISECONDS)) { } }
                val reader = Thread {
                    try {
                        var left = len
                        while (left > 0 && !cancelled && !stopRd.get()) {
                            val blk = free.poll(200, java.util.concurrent.TimeUnit.MILLISECONDS) ?: continue
                            val t1 = System.nanoTime()
                            val r = ins.read(blk.b, 0, minOf(blk.b.size.toLong(), left).toInt())
                            rdNs.addAndGet(System.nanoTime() - t1)
                            if (r < 0) break
                            blk.n = r; left -= r; rdBytes.addAndGet(r.toLong())
                            give(blk)
                        }
                    } catch (ignored: Exception) { }
                    give(eof)   // always tell the sender that the reading is over (normal end or error)
                }
                reader.isDaemon = true; reader.start()
                while (wrote < len && !cancelled) {
                    val blk = full.poll(500, java.util.concurrent.TimeUnit.MILLISECONDS) ?: continue
                    if (blk.n < 0) break
                    val t2 = System.nanoTime()
                    out.write(blk.b, 0, blk.n)
                    wrNs.addAndGet(System.nanoTime() - t2)
                    wrote += blk.n; onBytes(wrote)
                    free.offer(blk)
                }
                stopRd.set(true)
                try { reader.join(2000) } catch (ignored: InterruptedException) { }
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
        } finally { try { sock?.close() } catch (ignored: Exception) { }; sock?.let { openSocks.remove(it) } }
    }

    private fun packSize(j: Job): Long = j.bytes?.size?.toLong() ?: j.size

    // PACK: sends MANY small files over ONE connection (one request, no handshake and no slow start per file). Laptop route: /pack.
    // Returns R_OK (the reply was read; `failed` = file numbers the laptop could not write) or R_NET (broken line / refused: caller sends again or falls back to single files).
    private fun sendPack(items: List<IndexedValue<Job>>, count: Int, total: Long, onBytes: (Long) -> Unit, failed: MutableSet<Int>): Int {
        var sock: Socket? = null
        try {
            val metas = ArrayList<ByteArray>(); var body = 0L
            for (iv in items) {
                val j = iv.value
                val rel = if (j.rel.isEmpty()) "" else URLEncoder.encode(j.rel, "UTF-8").replace("+", "%20").replace("%2F", "/")
                val m = (iv.index + 1).toString() + "\n" + URLEncoder.encode(j.name, "UTF-8").replace("+", "%20") + "\n" + rel + "\n" + packSize(j)
                val mb = m.toByteArray(Charsets.UTF_8); metas.add(mb); body += 4 + mb.size + packSize(j)
            }
            val s = Socket(); sock = s; openSocks.add(s)
            s.tcpNoDelay = true
            s.sendBufferSize = 1 shl 20
            s.connect(InetSocketAddress(host, port.toInt()), 6000)
            s.soTimeout = 60000
            val h = "POST /pack HTTP/1.1\r\nHost: $host:$port\r\nUser-Agent: ${ua.filter { it.code in 32..126 }}\r\nContent-Length: $body\r\n" +
                "X-Code: $code\r\nX-Batch: $batch\r\nX-Cat: ${items[0].value.cat}\r\nX-Count: $count\r\nX-BatchTotal: $total\r\nConnection: close\r\n\r\n"
            val out = java.io.BufferedOutputStream(s.getOutputStream(), 256 * 1024)
            out.write(h.toByteArray(Charsets.US_ASCII))
            val buf = ByteArray(256 * 1024); var cum = 0L
            for ((k, iv) in items.withIndex()) {
                if (cancelled) return R_CANCEL
                val j = iv.value
                out.write(java.nio.ByteBuffer.allocate(4).putInt(metas[k].size).array()); out.write(metas[k])
                var w = 0L
                if (j.bytes != null) { out.write(j.bytes); w = j.bytes.size.toLong(); cum += w; onBytes(cum) }
                else openAt(j.uri!!, 0L)?.use { ins ->
                    while (w < j.size && !cancelled) {
                        val r = ins.read(buf, 0, minOf(buf.size.toLong(), j.size - w).toInt())
                        if (r < 0) break
                        out.write(buf, 0, r); w += r; cum += r; onBytes(cum)
                    }
                }
                if (w != j.size && j.bytes == null) return R_NET   // the file changed while sending: the single-file path decides what to do with it
            }
            out.flush()
            if (cancelled) return R_CANCEL
            val txt = s.getInputStream().bufferedReader().readText()
            val status = txt.substringAfter("HTTP/1.1 ", "").take(3).toIntOrNull() ?: 0
            if (status != 200) return R_NET
            val fa = JSONObject(txt.substringAfter("\r\n\r\n")).optJSONArray("failed")
            if (fa != null) for (i in 0 until fa.length()) failed.add(fa.getInt(i))
            return R_OK
        } catch (e: Exception) {
            return if (cancelled) R_CANCEL else R_NET
        } finally { try { sock?.close() } catch (ignored: Exception) { }; sock?.let { openSocks.remove(it) } }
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


    // ---------------- nearby laptops + send chosen files ----------------
    private fun lanBroadcast(): java.net.InetAddress? {
        try {
            val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
            @Suppress("DEPRECATION") val d = wm.dhcpInfo ?: return null
            if (d.ipAddress == 0 || d.netmask == 0) return null
            val b = (d.ipAddress and d.netmask) or d.netmask.inv()
            return java.net.InetAddress.getByAddress(byteArrayOf((b and 0xff).toByte(), ((b shr 8) and 0xff).toByte(), ((b shr 16) and 0xff).toByte(), ((b shr 24) and 0xff).toByte()))
        } catch (e: Exception) { return null }
    }

    // asks the network "who has MOVE IT open?" every few seconds while the first screen is visible
    private fun startNearby() {
        if (nearOn) return
        nearOn = true
        Thread {
            var s: java.net.DatagramSocket? = null
            try {
                s = java.net.DatagramSocket(null); s.reuseAddress = true; s.bind(InetSocketAddress(0)); s.broadcast = true; s.soTimeout = 700
                val q = "MOVEIT-NEARBY?".toByteArray(Charsets.US_ASCII); val buf = ByteArray(1024); var round = 0
                while (nearOn) {
                    if (round % 6 == 0) {
                        val targets = ArrayList<java.net.InetAddress>()
                        try { targets.add(java.net.InetAddress.getByName("255.255.255.255")) } catch (ignored: Exception) { }
                        lanBroadcast()?.let { targets.add(it) }
                        for (a in targets) try { s.send(java.net.DatagramPacket(q, q.size, a, 50509)) } catch (ignored: Exception) { }
                    }
                    round++
                    try {
                        val pk = java.net.DatagramPacket(buf, buf.size); s.receive(pk)
                        val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                        if (j.optString("app") == "moveit") nearby[pk.address.hostAddress ?: ""] = Near(j.optString("name", "Laptop"), j.optInt("port", 50507), j.optBoolean("ready"), SystemClock.elapsedRealtime())
                    } catch (e: java.net.SocketTimeoutException) { } catch (e: org.json.JSONException) { }
                    ui.post { drawNearby() }
                }
            } catch (e: Exception) { }
            finally { try { s?.close() } catch (ignored: Exception) { }; nearOn = false }
        }.also { it.isDaemon = true }.start()
    }

    private fun drawNearby() {
        val l = nearList ?: return
        l.removeAllViews()
        val now = SystemClock.elapsedRealtime()
        val live = nearby.entries.filter { now - it.value.seen < 15000 }
        if (live.isEmpty()) {
            l.addView(TextView(this).apply { text = "Looking for laptops… Open MOVE IT on your laptop (same Wi-Fi)."; textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(10), dp(4), 0) })
            return
        }
        for (e in live) {
            val ip = e.key; val n = e.value
            val t = TextView(this).apply {
                text = n.name + "\n" + (if (n.ready) "Ready to receive  •  tap to send files" else "Open Receive on this laptop first")
                textSize = ts(15f); setTextColor(WHITE); setPadding(dp(16), dp(14), dp(16), dp(14))
                background = GradientDrawable().apply { cornerRadius = dp(18).toFloat(); setColor(CARD); setStroke(dp(1), if (n.ready) ACC else LINE) }
                isClickable = true; setOnClickListener { nearbyTap(ip, n) }
            }
            l.addView(t, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
        }
    }

    // Tap a laptop in the list: the laptop shows "Allow / Deny", no QR code and no typing. Only if that fails (other network, no answer) the code is asked.
    private fun nearbyTap(ip: String, n: Near) {
        if (running) { say("A transfer is running. Wait for it to finish."); return }
        AlertDialog.Builder(this).setTitle(n.name).setMessage("What do you want to do?")
            .setPositiveButton("Send files") { _, _ -> pickMode = true; autoPair(ip, n, "files") }
            .setNeutralButton("Move everything") { _, _ -> pickMode = false; autoPair(ip, n, "all") }
            .setNegativeButton("Cancel", null).show()
    }

    // 1) if the laptop is not on its Receive page yet, wake it up (it opens the right page by itself)  2) ask it to Allow this phone  3) connect with the code it hands over
    private fun autoPair(ip: String, n: Near, kind: String) {
        say(if (n.ready) "Waiting for ${n.name} to allow this phone…" else "Waking up ${n.name}…")
        io.execute {
            if (!n.ready) {
                val ds = java.net.DatagramSocket()
                try { val m = ("MOVEIT-WAKE:" + kind).toByteArray(Charsets.US_ASCII); ds.send(java.net.DatagramPacket(m, m.size, java.net.InetAddress.getByName(ip), 50509)) }
                catch (ignored: Exception) { } finally { ds.close() }
            }
            var c: String? = null; var denied = false; var tries = 0
            while (c == null && !denied && tries < (if (n.ready) 1 else 9)) {
                tries++
                try {
                    val u = java.net.URL("http://$ip:${n.port}/pair?n=" + URLEncoder.encode(Build.MODEL ?: "Android phone", "UTF-8").replace("+", "%20"))
                    val h = u.openConnection() as java.net.HttpURLConnection
                    h.connectTimeout = 3000; h.readTimeout = 45000
                    val rc = h.responseCode
                    if (rc == 200) c = JSONObject(h.inputStream.bufferedReader().readText()).optString("code", "").ifEmpty { null }
                    else if (rc == 403) denied = true
                    h.disconnect()
                } catch (e: Exception) { }
                if (c == null && !denied && tries < 9 && !n.ready) { try { Thread.sleep(700) } catch (ignored: InterruptedException) { } }   // the laptop needs a moment to open its receive page
            }
            ui.post {
                if (c != null) fill(ip, n.port.toString(), c, true)
                else askCodeFallback(ip, n)
            }
        }
    }

    // not allowed / no answer / other network: the old way, type the code that the laptop shows
    private fun askCodeFallback(ip: String, n: Near) {
        val e = EditText(this).apply { hint = "Code shown on the laptop"; inputType = InputType.TYPE_CLASS_TEXT; setPadding(dp(24), dp(16), dp(24), dp(16)) }
        AlertDialog.Builder(this).setTitle("Connect to " + n.name).setMessage("The laptop did not allow it automatically. Type the pairing code that the laptop shows.").setView(e)
            .setPositiveButton("Connect") { _, _ -> fill(ip, n.port.toString(), e.text.toString().trim(), true) }
            .setNegativeButton("Cancel", null).show()
    }

    // Android 13+: notifications (the progress bar) need a permission. Asked once; the answer is not needed for anything else (request code 31 is ignored by the result handler).
    private fun askNotifOnce() {
        try {
            if (Build.VERSION.SDK_INT < 33 || has(Manifest.permission.POST_NOTIFICATIONS)) return
            val sp = getSharedPreferences("moveit", MODE_PRIVATE)
            if (sp.getBoolean("askedNotif", false)) return
            sp.edit().putBoolean("askedNotif", true).apply()
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 31)
        } catch (e: Exception) { }
    }

    // once: ask to run in the background (battery optimisation off) so a long transfer is not stopped when the screen turns off
    private fun askBatteryOnce() {
        try {
            val pm = getSystemService(android.content.Context.POWER_SERVICE) as android.os.PowerManager
            if (pm.isIgnoringBatteryOptimizations(packageName)) return
            val sp = getSharedPreferences("moveit", MODE_PRIVATE)
            if (sp.getBoolean("askedBattery", false)) return
            sp.edit().putBoolean("askedBattery", true).apply()
            AlertDialog.Builder(this).setTitle("Keep transfers running")
                .setMessage("Allow MOVE IT to work in the background, so a long transfer does not stop when the screen turns off.")
                .setPositiveButton("Allow") { _, _ ->
                    try { startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName"))) }
                    catch (e: Exception) { try { startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (x: Exception) { } }
                }
                .setNegativeButton("Not now", null).show()
        } catch (e: Exception) { }
    }

    private fun pickFiles() {
        say("Connected to $laptopName. Choose the files to send.", 0x5522C55E)
        try {
            val i = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true) }
            startActivityForResult(i, 21)
        } catch (e: Exception) { say("No file picker found on this phone.", 0x55EF4444) }
    }

    private fun onFilesPicked(data: Intent?) {
        if (data == null) { say("No files chosen."); pickMode = false; connected = false; showStage(0); return }
        val list = ArrayList<Job>()
        fun add(u: Uri) {
            var name = "file"; var size = 0L
            try {
                contentResolver.query(u, null, null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        val ni = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME); val si = c.getColumnIndex(android.provider.OpenableColumns.SIZE)
                        if (ni >= 0) name = c.getString(ni) ?: name
                        if (si >= 0 && !c.isNull(si)) size = c.getLong(si)
                    }
                }
            } catch (e: Exception) { }
            if (size > 0) list.add(Job("", name, "", size, u, null))
        }
        val cd = data.clipData
        if (cd != null) { for (i in 0 until cd.itemCount) add(cd.getItemAt(i).uri) } else { data.data?.let { add(it) } }
        if (list.isEmpty()) { say("Nothing to send."); pickMode = false; connected = false; showStage(0); return }
        pickedJobs = list
        io.execute {
            if (running) return@execute
            running = true; cancelled = false; choosing = false; keepRunning(true)
            try { upload(JSONObject()) }
            finally {
                pickedJobs = null; pickMode = false; running = false; keepRunning(false)
                ui.post { setDim(false); window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
            }
        }
    }

    private fun upload(plan: JSONObject) {
        boostWifi(true); pinToLan(true)
        try { uploadInner(plan) } finally { uploading = false; boostWifi(false); pinToLan(false) }
    }

    private fun uploadInner(plan: JSONObject) {
        val jobs = ArrayList<Job>(); pickedJobs?.let { jobs.addAll(it) }; val cs = plan.optJSONArray("categories") ?: JSONArray()
        for (i in 0 until cs.length()) {
            val c = cs.getJSONObject(i); val id = c.optString("id"); val excl = HashSet<String>()
            c.optJSONArray("excluded")?.let { for (k in 0 until it.length()) excl += it.getString(k) }
            when (id) {
                "images", "videos", "audio" -> found[id].orEmpty().filter { it.id.toString() !in excl }.forEach { jobs += Job(id, it.name, it.rel, it.size, it.uri, null) }
                "contacts" -> if (has(Manifest.permission.READ_CONTACTS)) { val v = buildVcf(); if (v.isNotEmpty()) jobs += Job("contacts", "contacts.vcf", "", v.size.toLong(), null, v) }
            }
        }
        val total = jobs.sumOf { it.size }
        if (jobs.isEmpty()) {
            try { post("/done", null, "X-Failed" to "0") } catch (ignored: Exception) { }
            say("✓ Nothing to send.", 0x5522C55E)
            end(K_OK, "Nothing to send", listOf("The laptop plan had no files.")); return
        }
        val catTotal = LinkedHashMap<String, Int>()
        for (id in listOf("images", "videos", "audio", "contacts")) { val n = jobs.count { it.cat == id }; if (n > 0) catTotal[id] = n }
        val catDone = HashMap<String, AtomicInteger>(); for (id in catTotal.keys) catDone[id] = AtomicInteger(0)
        uploading = true
        ui.post { showTransfer(catTotal) }
        rdNs.set(0); wrNs.set(0); rdBytes.set(0); peakHeap.set(0)
        cpuStartMs = android.os.Process.getElapsedCpuTime(); wallStartMs = SystemClock.elapsedRealtime()
        val t0 = SystemClock.uptimeMillis()
        var lastUi = 0L; var lastNote = 0L
        val sentAll = java.util.concurrent.atomic.AtomicLong(0)   // bytes counted so far: finished files + the part of files being sent right now
        val doneFiles = AtomicInteger(0)
        val okA = AtomicInteger(0); val failedA = AtomicInteger(0)
        val lostA = java.util.concurrent.atomic.AtomicBoolean(false)
        fun tick(name: String, force: Boolean) {
            val now = SystemClock.uptimeMillis()
            if (!force && now - lastUi < 200) return
            lastUi = now
            try { val rt = Runtime.getRuntime(); val used = rt.totalMemory() - rt.freeMemory(); if (used > peakHeap.get()) peakHeap.set(used) } catch (ignored: Exception) { }
            val done = sentAll.get()
            val n = minOf(doneFiles.get() + 1, jobs.size)
            val secs = maxOf((now - t0) / 1000.0, 0.5); val speed = done / secs
            val left = if (speed > 1) ((total - done) / speed).toLong() else 0L
            val frac = if (total > 0) done.toFloat() / total else 1f
            lastFrac = frac
            if (running && now - lastNote >= 1000) {   // the notification has a real progress bar
                lastNote = now
                TransferService.update(applicationContext, "${fmtBytes(done)} of ${fmtBytes(total)}  •  ${fmtBytes(speed.toLong())}/s  •  file $n of ${jobs.size}", (frac * 100).toInt())
            }
            ui.post {
                tRing?.setProgress(frac)
                for ((id, tr) in catRows) { val d = minOf(catDone[id]?.get() ?: 0, tr.third); tr.second.progress = d; tr.first.text = if (d >= tr.third) "✓ ${tr.third}" else "$d / ${tr.third}"; if (d >= tr.third) tr.first.setTextColor(GREEN) }
                tFile?.text = name
                tCount?.text = "File $n of ${jobs.size}"
                tBytes?.text = "${fmtBytes(done)} of ${fmtBytes(total)}"
                tSpeed?.text = "${fmtBytes(speed.toLong())}/s  •  about ${fmtTime(left)} left"
                dimRing?.setProgress(frac)
                dimText?.text = "File $n of ${jobs.size}\nTap the screen to wake it up"
            }
        }
        val watcher = Thread { while (running && !cancelled) { try { if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) { cancelled = true; dropSockets() } } catch (ignored: Exception) { }; Thread.sleep(1500) } }.also { it.isDaemon = true; it.start() }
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
        val noPack = java.util.concurrent.ConcurrentHashMap.newKeySet<Int>()   // files that must go the single-file way (pack failed, or it is alone)
        val workers = ArrayList<Thread>()
        val par = if (tunedParts >= 8) 10 else if (tunedParts <= 1) 2 else PARALLEL   // the link test decides how many files go at the same time
        // ADAPTIVE CONCURRENCY (many files): up to 8 worker threads exist, but only "allowed" of them work at a time. A controller looks at the
        // real speed every 3 seconds: if the last change (one more or one less file at a time) made it clearly faster it goes on in that direction,
        // if clearly slower it turns around, otherwise it holds. Never below 2 or above 8.
        val allowed = AtomicInteger(par); val busy = AtomicInteger(0)
        if (jobs.size >= 8) Thread {
            var lastBytes = sentAll.get(); var lastRate = -1.0; var dir = 1
            while (running && !cancelled && !lostA.get() && doneFiles.get() < jobs.size) {
                try { Thread.sleep(3000) } catch (ignored: InterruptedException) { return@Thread }
                val nowBytes = sentAll.get(); val rate = (nowBytes - lastBytes) / 3.0; lastBytes = nowBytes
                if (lastRate >= 0) {
                    if (rate < lastRate * 0.92) dir = -dir
                    else if (rate <= lastRate * 1.08) { lastRate = rate; continue }
                }
                lastRate = rate
                allowed.set((allowed.get() + dir).coerceIn(2, 12))
            }
        }.also { it.isDaemon = true; it.start() }
        for (w in 0 until minOf(12, jobs.size)) {
            val t = Thread {
                try { android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY) } catch (ignored: Exception) { }   // sender threads get CPU first
                while (!cancelled && !lostA.get()) {
                    if (busy.get() >= allowed.get()) { try { Thread.sleep(150) } catch (ignored: InterruptedException) { }; continue }
                    val iv = queue.poll() ?: break
                    busy.incrementAndGet()
                    try {
                    // PACK: many small files of one category go together over ONE connection
                    if (jobs.size >= 8 && iv.index !in noPack && iv.value.uri != null && iv.value.bytes == null && iv.value.size < PACK_SMALL) {
                        val first = iv.value
                        val pack = arrayListOf(iv); var pbytes = first.size
                        while (pack.size < PACK_FILES && pbytes < PACK_BYTES) {
                            val nx = queue.peek() ?: break
                            val v = nx.value
                            if (nx.index in noPack || v.cat != first.cat || v.uri == null || v.bytes != null || v.size >= PACK_SMALL) break
                            val got = queue.poll() ?: break
                            if (got.value.cat != first.cat || got.index in noPack || got.value.uri == null || got.value.bytes != null || got.value.size >= PACK_SMALL) { queue.add(got); break }   // another worker took the one we saw
                            pack.add(got); pbytes += got.value.size
                        }
                        if (pack.size >= 2) {
                            var counted = 0L; var tries = 0; var res = R_NET; val failedNo = HashSet<Int>()
                            while (true) {
                                failedNo.clear()
                                res = sendPack(pack, jobs.size, total, { c -> val d = c - counted; counted = c; sentAll.addAndGet(d); tick(first.name, false) }, failedNo)
                                if (res != R_NET || cancelled) break
                                if (++tries > 3) break
                                sentAll.addAndGet(-counted); counted = 0L
                                say("Connection interrupted. Trying again…")
                                ui.post { tNote?.text = "Connection interrupted. Trying again…" }
                                if (!waitForLaptop()) { lostA.set(true); break }
                                ui.post { tNote?.text = "" }
                            }
                            if (res == R_CANCEL || cancelled || lostA.get()) break
                            if (res != R_OK) {   // the pack did not work: every file goes the old way, one by one
                                sentAll.addAndGet(-counted)
                                for (x in pack) { noPack.add(x.index); queue.add(x) }
                                continue
                            }
                            for (x in pack) {
                                if ((x.index + 1) in failedNo) { sentAll.addAndGet(-x.value.size); noPack.add(x.index); queue.add(x); continue }   // laptop could not write it: try the old way
                                okA.incrementAndGet(); doneFiles.incrementAndGet(); catDone[x.value.cat]?.incrementAndGet(); tick(x.value.name, true)
                            }
                            continue
                        }
                        queue.add(iv); noPack.add(iv.index); continue   // a pack of one is just a normal file
                    }
                    val j = iv.value; val n = iv.index + 1
                    val nParts = if (j.uri != null && j.bytes == null && j.size >= BIG_FILE && jobs.size <= 2 && tunedParts >= 2) (if (jobs.size == 2) maxOf(2, tunedParts / 2) else tunedParts) else 1   // chosen by the link test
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
                    doneFiles.incrementAndGet(); catDone[j.cat]?.incrementAndGet()
                    tick(j.name, true)
                    } finally { busy.decrementAndGet() }
                }
            }
            t.start(); workers.add(t)
        }
        for (t in workers) { try { t.join() } catch (ignored: InterruptedException) { } }
        val failed = failedA.get(); val okCount = okA.get(); val lost = lostA.get()
        watcher.interrupt()
        val speedTxt = try { speedCheck() } catch (e: Exception) { "" }
        if (!lost) try { post("/done", null, "X-Failed" to failed.toString(), "X-Speed" to URLEncoder.encode(speedTxt, "UTF-8").replace("+", "%20")) } catch (ignored: Exception) { }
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
                end(K_OK, "Transfer complete", listOf("${jobs.size} file(s) sent", "${fmtBytes(total)} in ${fmtTime(secs)}", speedTxt, "They are on the laptop in the Android-Migration folder."))
            }
            else -> {
                say("Finished: ${jobs.size - failed} sent, $failed failed.", 0x55EF4444)
                end(K_PROBLEM, "Finished with problems", listOf("${jobs.size - failed} of ${jobs.size} files arrived.", "$failed file(s) failed. Start again to send them.", speedTxt))
            }
        }
    }

    // one line that shows where the time went: reading the phone storage or pushing data into Wi-Fi (per connection)
    private fun speedCheck(): String {
        val rb = rdBytes.get()
        val lt = if (linkResult.isNotEmpty()) linkResult + "\n" else ""
        if (rb <= 0L) return lt + "Speed check: –"
        val rs = maxOf(rdNs.get() / 1e9, 0.001); val ws = maxOf(wrNs.get() / 1e9, 0.001)
        val wall = maxOf(SystemClock.elapsedRealtime() - wallStartMs, 1L); val cpu = android.os.Process.getElapsedCpuTime() - cpuStartMs
        val load = "\nPhone load: CPU ${(100.0 * cpu / wall).toInt()} % of one core, app memory peak ${peakHeap.get() / 1048576} MB"
        return lt + "Speed check (one connection): storage read ${fmtBytes((rb / rs).toLong())}/s, Wi-Fi send ${fmtBytes((rb / ws).toLong())}/s" + load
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

    private fun dropSockets() { for (k in openSocks) { try { k.close() } catch (ignored: Exception) { } } }

    private fun cancelAll() {
        cancelled = true; dropSockets()   // closing the sockets stops a write that is waiting for the laptop at once
        Thread { try { post("/cancel", null) } catch (ignored: Exception) { } }.start()   // not on io: it is busy with the transfer
        say("Cancelling…")
    }
}
