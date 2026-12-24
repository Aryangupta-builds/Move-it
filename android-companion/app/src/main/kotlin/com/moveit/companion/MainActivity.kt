package com.moveit.companion

import android.Manifest
import android.accounts.AccountManager
import android.app.Activity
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
 * The laptop migration never sends passwords, tokens, cookies, Wi-Fi passwords, APKs, SMS or call history.
 * Phone to Phone (P2p.kt, P2pData.kt) moves call history and app packages too, only when the person selects and allows them. Never SMS or passwords.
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
    internal val tablet by lazy { resources.configuration.smallestScreenWidthDp >= 600 }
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
    private var advBtn: View? = null
    private lateinit var codeEdit: EditText
    private lateinit var scanBtn: Button
    private lateinit var wifiBtn: TextView
    private lateinit var cableBtn: TextView
    private lateinit var tetherBtn: Button
    private lateinit var hotBtn: Button
    @Volatile private var tunedParts = 4        // parallel connections for ONE big file, chosen by the link test after connecting
    @Volatile private var linkResult = ""      // text of the link test, shown on the finished screen
    private lateinit var linkHint: TextView
    private lateinit var colView: MaxWidthLinear
    private lateinit var cardsHost: LinearLayout
    private lateinit var c1v: View
    private lateinit var c2v: View
    private var typeCodeBtn: View? = null   // unfolds the manual code entry
    private lateinit var c3v: View            // the USB cable guide
    private var homeV: View? = null           // the home screen with the three transfer cards
    private var histV: LinearLayout? = null   // History screen
    private var transV: LinearLayout? = null  // Transfers tab
    private val backup by lazy { DeviceBackup(this) }
    private var setV: LinearLayout? = null    // Settings screen
    private var p2pV: LinearLayout? = null           // Phone to Phone screens
    private lateinit var p2p: P2pScreen              // all Phone to Phone / receive screens
    private var pillV: View? = null           // the connection status pill (hidden on home / history / settings)
    private var headView: LinearLayout? = null
    private var navBar: LinearLayout? = null  // bottom bar: Home / History / Settings
    private var navSel = -1                   // selected bottom tab, -1 = bar hidden
    private var homeCards: LinearLayout? = null
    private var qrCallback: ((String) -> Unit)? = null   // null = the scanned code is a laptop pairing code
    private var qrPrompt = "Point at the QR code on the laptop"
    private lateinit var modeChip: TextView   // "Wireless" / "USB cable" + Change, on the pairing card
    // NEARBY + SEND FILES: laptops that answer the broadcast; "pickMode" = the person wants to send chosen files instead of moving everything
    private class Near(val name: String, val port: Int, val ready: Boolean, val seen: Long)
    private val nearby = java.util.concurrent.ConcurrentHashMap<String, Near>()
    private var nearList: LinearLayout? = null
    @Volatile private var nearOn = false
    private var pickMode = false
    private var browsePick = false             // pickMode with the category browser instead of the system picker
    @Volatile private var pickedJobs: List<Job>? = null
    private var sharedForPc: List<Uri>? = null   // files from "Share > Move It" waiting for a laptop to connect
    private var selectedForPc: List<P2pItem>? = null   // Phase B2: files chosen on the first Send screen, waiting for a laptop to connect (keeps folder paths)
    private var stage = 0                     // 0 = choose Wireless or USB cable, 1 = USB cable guide, 2 = pair with the laptop
    private var pageV: LinearLayout? = null           // generic full page (showPage)
    private var titleV: TextView? = null              // big page title under the header
    private var backPill: View? = null
    private var headRight: LinearLayout? = null
    private var headExtra: LinearLayout? = null   // buttons that one page puts in the top right corner
    internal var backAction: () -> Unit = { }         // what the header Back pill does
    private lateinit var immersive: ImmersiveView
    internal val shareLink by lazy { ShareLinkScreen(this) }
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
    private var filesOnly = false   // sending chosen files (not a migration): no connection steps, only the transfer
    private var laptopName = "your laptop"
    @Volatile private var webEnc: WebEnc.Session? = null   // set after /hello when the laptop supports encryption (null = old laptop, plain HTTP)
    @Volatile private var uploading = false           // true while files are being sent (the link test must not disturb that)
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
    @Volatile private var linkLine = ""                 // result of the link test, shown on screen
    @Volatile private var lastFrac = 0f
    private val catRows = HashMap<String, Triple<TextView, android.widget.ProgressBar, Int>>()   // category rows on the sending screen
    private var tFile: TextView? = null
    private var tPrevName: TextView? = null
    private var tPrevSub: TextView? = null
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
    private val code get() = codeEdit.text.toString().filter { it.isDigit() }   // "482 913" and "482913" both work
    private val ua get() = "MoveItAndroid/2.0.0 (${Build.MANUFACTURER} ${Build.MODEL})"
    internal fun ts(v: Float) = if (tablet) v * 1.15f else v
    /** "tablet" or "phone", for texts like "This tablet is visible as ..." */
    internal val deviceWord: String get() = if (tablet) "tablet" else "phone"
    /** the line on the home card: the name the person chose, or "This tablet · <model>" when none is set */
    internal var homeNameV: TextView? = null
    internal fun homeNameText(): String {
        val custom = (getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "").trim()
        val ip = try { P2p.localIps().firstOrNull() } catch (e: Exception) { null }
        return "This $deviceWord \u00B7 " + (if (custom.isNotEmpty()) custom else Build.MODEL) + (if (ip != null) "  \u2022  $ip" else "")
    }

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
        immersive = ImmersiveView(this).apply { visibility = View.GONE }
        val col = MaxWidthLinear(this, dp(if (tablet) 980 else 520)).also { colView = it }.apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(24), dp(20), dp(28)) }
        // Windows header: Back pill, logo, name, version chip; history / settings / more on Home only; big title under it
        val head = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val bar = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val back = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(10), dp(8), dp(14), dp(8))
            background = ripple(box(CARD, 18)); isClickable = true; contentDescription = "Back"
            addView(GlyphIcon(this@MainActivity, "chevron").apply { tint = WHITE; rotation = 180f }, LinearLayout.LayoutParams(dp(16), dp(16)))
            addView(TextView(this@MainActivity).apply { text = "Back"; textSize = ts(13.5f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(4), 0, 0, 0) })
            setOnClickListener { backAction() }
        }
        backPill = back
        bar.addView(back, LinearLayout.LayoutParams(-2, -2).also { it.marginEnd = dp(12) })
        bar.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))
        headExtra = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }.also { bar.addView(it) }
        val right = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        right.addView(headerIconButton("more", "More") { showSettings() }, LinearLayout.LayoutParams(dp(40), dp(36)).also { it.marginStart = dp(8) })
        headRight = right; bar.addView(right)
        head.addView(bar)
        titleV = TextView(this).apply { textSize = ts(26f); setTypeface(null, Typeface.BOLD); setTextColor(WHITE); setPadding(dp(2), dp(18), 0, 0); visibility = View.GONE }
        head.addView(titleV)
        headView = head; col.addView(head)
        val st = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER }
        statusDot = View(this).apply { background = dot(AMBER) }
        st.addView(statusDot, LinearLayout.LayoutParams(dp(8), dp(8)).also { it.marginEnd = dp(10) })
        status = TextView(this).apply { text = "Not connected."; textSize = ts(14f); setTextColor(WHITE); gravity = Gravity.CENTER }
        st.addView(status, LinearLayout.LayoutParams(-2, -2))
        stepsView = StepsView(this); stepsView.step = 1
        col.addView(stepsView, LinearLayout.LayoutParams(-1, dp(76)).also { it.topMargin = dp(18) })
        pillV = st
        st.background = GradientDrawable().apply { cornerRadius = dp(20).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
        st.setPadding(dp(16), dp(9), dp(16), dp(9))
        col.addView(st, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(8); it.gravity = Gravity.CENTER_HORIZONTAL })

        // 1) how the phone and the laptop are connected (no box: just a title and two outlined choices)
        val c1 = section()
        c1.addView(stepTitle(1, "Choose your laptop"))
        c1.addView(TextView(this).apply { text = "Open Move It on the laptop (same Wi-Fi). It appears here by itself. Tap it to send."; textSize = ts(13f); setTextColor(GREY); setPadding(dp(2), dp(6), 0, 0) })
        nearList = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        c1.addView(nearList)
        drawNearby()
        c1.addView(actionRow("windows", "Scan the laptop's QR code or type its code", "Use this when the laptop is not in the list") { pickMode = true; browsePick = false; showStage(2) }, lp(top = 16))
        c1.addView(actionRow("folder", "Choose by category", "Photos, videos and more") { pickMode = true; browsePick = true; showStage(2) }, lp(top = 8))
        c1.addView(TextView(this).apply { text = "Connection"; textSize = ts(14f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(22), 0, 0) })
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        wifiBtn = modeButton("Wireless Transfer", false); cableBtn = modeButton("USB Cable Transfer", true)
        row.addView(wifiBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(10); it.marginEnd = dp(6) })
        row.addView(cableBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(10); it.marginStart = dp(6) })
        c1.addView(row)
        c1v = c1

        // 1b) USB cable guide (shown only after "USB Cable Transfer" is chosen)
        val c3 = section()
        c3.addView(stepTitle(1, "Connect with a USB cable"))
        // numbered steps: accent circle + text, like the numbered rows of the Windows pages
        fun guide(n: Int, t: String) = c3.addView(LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; setPadding(0, dp(12), 0, 0)
            addView(TextView(this@MainActivity).apply {
                text = "$n"; textSize = ts(12f); setTextColor(Theme.onAcc); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER
                background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Theme.acc) }
            }, LinearLayout.LayoutParams(dp(24), dp(24)).also { it.marginEnd = dp(12) })
            addView(TextView(this@MainActivity).apply { text = t; textSize = ts(14f); setTextColor(WHITE) }, LinearLayout.LayoutParams(0, -2, 1f))
        })
        devState = TextView(this).apply { textSize = ts(13f); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(12), 0, 0) }
        c3.addView(devState)
        guide(1, "Connect the phone to the laptop with a USB data cable. A charge-only cable will not work.")
        guide(2, "Turn on Developer options (only once). Tap \"Open About phone\" below. On Samsung: About phone > Software information. Tap \"Build number\" 7 times. Type your PIN or pattern if asked. You will see \"You are now a developer\".")
        guide(3, "Open Developer options and switch it ON. Samsung: Settings, scroll to the very bottom, Developer options. Other phones: Settings > System > Developer options. Then turn on \"USB debugging\" and tap OK.")
        guide(4, "If the phone asks \"Allow USB debugging?\", tap Allow (tick \"Always allow from this computer\").")
        guide(5, "Turn on USB tethering (Settings > Hotspot & tethering > USB tethering). This is the setting that carries the files. It may use mobile data, so turn it off if needed.")
        guide(6, "On the laptop choose Cable.")
        c3.addView(ghostButton("Open About phone (Build number)") { openAboutPhone() })
        c3.addView(ghostButton("Open Developer options") { openDevSettings() })
        c3.addView(ghostButton("Open USB tethering settings") { openTetherSettings() })
        refreshDevState()
        c3.addView(primaryButton("Done, continue") { showStage(2) }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        c3.addView(ghostButton("Back") { showStage(0) })
        c3v = c3

        // 2) pairing with the laptop
        val c2 = section()
        c2.addView(stepTitle(2, "Pair with the laptop"))
        modeChip = TextView(this).apply {
            textSize = ts(14f); setTextColor(ACC); setTypeface(null, Typeface.BOLD); setPadding(dp(4), dp(12), dp(4), dp(4))
            isClickable = true; setOnClickListener { if (running) say("A migration is running. Cancel it before changing the connection.") else showStage(0) }
        }
        c2.addView(modeChip)
        linkHint = TextView(this).apply { textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(4), dp(4), 0) }
        c2.addView(linkHint)
        tetherBtn = ghostButton("Open USB tethering settings") { openTetherSettings() }; c2.addView(tetherBtn)
        hotBtn = ghostButton("No Wi-Fi? Start a hotspot on this ${deviceWord}") { startOwnHotspot() }; c2.addView(hotBtn)
        linkView = LinkView(this)
        c2.addView(linkView, LinearLayout.LayoutParams(-1, dp(96)).also { it.topMargin = dp(8) })
        c2.addView(laptopList(c2))
        c2.addView(primaryButton("Scan QR Code") { qrCallback = null; qrPrompt = "Point at the QR code on the laptop"; startQrScan() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        // manual pairing: a clearly separated block, every value has its own label (what the laptop shows in its "No camera?" box)
        val manualAt = c2.childCount   // tablet: everything from here goes to the right column
        c2.addView(View(this).apply { setBackgroundColor(LINE) }, LinearLayout.LayoutParams(-1, dp(1)).also { it.topMargin = dp(24) })
        c2.addView(TextView(this).apply { text = "Connect manually"; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(20), 0, 0) })
        c2.addView(TextView(this).apply { text = "QR not working or no camera? Just type the 6-digit code that the laptop shows. Move It finds the laptop by itself on the same Wi-Fi."; textSize = ts(13f); setTextColor(GREY); setPadding(dp(2), dp(4), 0, 0) })
        fun lab(t: String): TextView = TextView(this).apply { text = t; textSize = ts(12f); setTextColor(GREY); setTypeface(null, Typeface.BOLD); setPadding(dp(2), dp(16), 0, 0) }.also { c2.addView(it) }
        lab("6-DIGIT PAIRING CODE")
        codeEdit = field(c2, "6 digits", InputType.TYPE_CLASS_NUMBER)
        val advLab1 = lab("LAPTOP IP ADDRESS")
        hostEdit = field(c2, "e.g. 192.168.1.5 (leave empty)", InputType.TYPE_CLASS_TEXT)
        val advLab2 = lab("PORT (leave as it is)")
        portEdit = field(c2, "50507", InputType.TYPE_CLASS_NUMBER); portEdit.setText("50507")
        val advanced = listOf<View>(advLab1, hostEdit, advLab2, portEdit)
        advanced.forEach { it.visibility = View.GONE }   // address and port stay hidden: the code alone is enough
        advBtn = ghostButton("Code does not work? Enter the laptop address") { advanced.forEach { it.visibility = View.VISIBLE }; advBtn?.visibility = View.GONE }
        c2.addView(advBtn)
        c2.addView(ghostButton("Connect") { connect() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18) })
        // typing the code is the fallback: it stays folded away until asked for
        val manual = (manualAt until c2.childCount).map { c2.getChildAt(it) }.map { it to it.visibility }
        manual.forEach { it.first.visibility = View.GONE }
        var typeBtn: View? = null
        typeBtn = ghostButton("Type the 6-digit code instead") { manual.forEach { it.first.visibility = it.second }; typeBtn?.visibility = View.GONE }
        c2.addView(typeBtn, manualAt); typeCodeBtn = typeBtn
        c2.tabletSplit(1, (manualAt until c2.childCount).toSet())
        c2v = c2
        cardsHost = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        homeV = buildHome(); histV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }; setV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }; devV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }; transV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        p2pV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        pageV = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        cardsHost.addView(homeV!!); cardsHost.addView(transV!!); cardsHost.addView(devV!!); cardsHost.addView(histV!!); cardsHost.addView(setV!!); cardsHost.addView(p2pV!!); cardsHost.addView(pageV!!)
        cardsHost.addView(c1); cardsHost.addView(c3); cardsHost.addView(c2)
        p2p = P2pScreen(this, p2pV!!)
        col.addView(cardsHost, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })

        scanBtn = primaryButton("Scan this ${deviceWord} again") { beginScan() }.also { it.visibility = View.GONE }; col.addView(scanBtn, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        mainView = ScrollView(this).apply { setBackgroundColor(Color.TRANSPARENT); isFillViewport = true; isVerticalScrollBarEnabled = false; addView(col, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        panel = MaxWidthLinear(this, dp(if (tablet) 560 else 480)).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; setPadding(dp(28), dp(36), dp(28), dp(36)) }
        overlayScreen = ScrollView(this).apply { isFillViewport = true; isClickable = true; isVerticalScrollBarEnabled = false; setBackgroundColor(Color.TRANSPARENT); visibility = View.GONE; addView(panel, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL }) }
        val body = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            addView(mainView, LinearLayout.LayoutParams(-1, 0, 1f))
        }
        mainView.viewTreeObserver.addOnGlobalLayoutListener { fitHome() }
        setContentView(FrameLayout(this).apply { setBackgroundColor(BG); addView(aurora, FrameLayout.LayoutParams(-1, -1)); addView(immersive, FrameLayout.LayoutParams(-1, -1)); addView(body, FrameLayout.LayoutParams(-1, -1)); addView(overlayScreen) })
        setMode(false)
        applyWide()
        showHome()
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
            ChatSheet.Builder(this).setTitle("The app closed by itself last time")
                .setMessage(txt)
                .setPositiveButton("Copy") { _, _ ->
                    try { (getSystemService(CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("Move It error", txt)) } catch (x: Throwable) { }
                }
                .setNegativeButton("Close", null).show()
        } catch (e: Throwable) { }
    }

    /**
     * ONE centred column per page: the header, the page title and the cards all live inside [colView], so they share the same left edge
     * (like the Windows window). Pages with a row of cards (Home, Send, Receive, Transfers) use the wide column; every other page a narrower one.
     */
    private var colWide = false
    private fun applyWide() {
        val wide = resources.configuration.screenWidthDp >= 840
        val pad = if (tablet && !wide) 32 else 24
        colView.setPadding(dp(pad), dp(24), dp(pad), dp(28))
        colView.maxPx = if (!tablet) dp(520) else if (colWide) dp(1240) else dp(640 + pad * 2)
        cardsHost.orientation = LinearLayout.VERTICAL
        for (v in listOfNotNull(c1v, c2v, c3v, homeV, transV, devV, histV, setV, p2pV, pageV)) v.layoutParams = LinearLayout.LayoutParams(-1, -2)
        colView.requestLayout()
        drawQuick(if (tablet) 3 else 2)
        // (the Home / Send / Receive cards re-arrange themselves: AdaptiveRow decides from the width it gets)
    }

    /** the Send / Receive pages use the wide column on a tablet (cards in one row or a 2 x 2 grid); every other page keeps the normal column */
    private var pageWide = false
    internal fun setColumn(wide: Boolean) { if (colWide != wide) { colWide = wide; applyWide() } }
    private fun applyPageWidth() = setColumn(pageWide)

    // the connect steps, one after the other: choose Wireless or USB cable -> (USB cable guide) -> pair with the laptop
    private fun showStage(n: Int) {
        stage = n
        headExtra?.removeAllViews()
        setColumn(tablet && n == 2)
        if (n == 0) { try { P2pDirect.leave(this) } catch (e: Exception) { } }   // gives the Wi-Fi Direct network back (no-op when none was joined)
        homeV?.visibility = View.GONE; transV?.visibility = View.GONE; devV?.visibility = View.GONE; histV?.visibility = View.GONE; setV?.visibility = View.GONE; p2pV?.visibility = View.GONE; pageV?.visibility = View.GONE
        pillV?.visibility = View.VISIBLE; stepsView.visibility = View.VISIBLE; showScan(connected); updateNav(-1)
        headView?.visibility = View.VISIBLE; backPill?.visibility = View.VISIBLE; headRight?.visibility = View.GONE
        titleV?.text = when (n) { 0 -> "Send files to a Windows laptop"; 1 -> "Connect with a USB cable"; else -> "Pair with the laptop" }; titleV?.visibility = View.VISIBLE
        backAction = { if (SendSelection.items.isNotEmpty()) showSendDiscovery() else chooseSendTarget() }   // Phase B3: Back returns to the device search when files are chosen
        if (n == 0) { pickMode = false; browsePick = false }
        c1v.visibility = if (n == 0) View.VISIBLE else View.GONE
        c3v.visibility = if (n == 1) View.VISIBLE else View.GONE
        c2v.visibility = if (n == 2) View.VISIBLE else View.GONE
        modeChip.text = (if (cable) "USB cable" else "Wireless") + "  •  Change"
    }



    // ---------------- phone to phone ----------------
    internal fun showP2pHost() {
        hideMainViews(); p2pV?.visibility = View.VISIBLE; backAction = { p2p.back() }; aurora.visibility = View.GONE; mainView.scrollTo(0, 0); p2pV?.let { fadeIn(it) }
    }

    /** Windows-style chooser header for the phone-to-phone pages: the wide centred column, no header title, a big centred title and a grey line under it */
    internal fun windowsChooserHeader(host: LinearLayout, title: String, sub: String) {
        titleV?.visibility = View.GONE
        setColumn(true)
        if (tablet) host.centreOnTablet()
        host.addView(label(title, 28f, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp(top = 8))
        host.addView(label(sub, 14f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 4, bottom = 24))
    }

    /** call while the page is built; the buttons go away when any other screen opens */
    internal fun setHeaderActions(vararg views: View) {
        val h = headExtra ?: return
        h.removeAllViews()
        for (v in views) h.addView(v, LinearLayout.LayoutParams(-2, -2).also { it.marginStart = dp(8) })
    }

    internal fun setPageTitle(t: String) { titleV?.text = t; titleV?.visibility = View.VISIBLE }

    /** A full page with the Windows header (Back pill + big title). [build] fills the page; [back] is what Back does. */
    internal fun showPage(title: String, back: () -> Unit, wide: Boolean = false, build: LinearLayout.() -> Unit) {
        val p = pageV ?: return
        p.removeAllViews(); p.gravity = Gravity.TOP; p.minimumHeight = 0
        hideMainViews()
        pageWide = wide
        applyPageWidth()
        p.visibility = View.VISIBLE
        backAction = back
        setPageTitle(title)
        p.build()
        mainView.scrollTo(0, 0); fadeIn(p)
    }

    internal fun scanQr(prompt: String, onText: (String) -> Unit) { qrPrompt = prompt; qrCallback = onText; startQrScan() }

    private fun updateNav(sel: Int) {
        navSel = sel
        val bar = navBar ?: return
        bar.visibility = if (sel < 0) View.GONE else View.VISIBLE
        for (i in 0 until bar.childCount) (bar.getChildAt(i) as? LinearLayout)?.let { item ->
            val on = i == sel
            (item.getChildAt(0) as? GlyphIcon)?.tint = if (on) ACC else GREY
            (item.getChildAt(1) as? TextView)?.setTextColor(if (on) ACC else GREY)
            item.background = ripple(GradientDrawable().apply { cornerRadius = dp(18).toFloat(); setColor(if (on) 0x1F2563EB else 0x00000000) })
        }
    }

    private fun buildNav(): LinearLayout {
        val bar = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; setBackgroundColor(CARD); setPadding(dp(12), dp(8), dp(12), dp(8)); elevation = dp(8).toFloat() }
        val kinds = listOf("home", "transfers", "devices", "history", "settings")
        for ((i, t) in listOf("Home", "Transfers", "Devices", "History", "Settings").withIndex()) bar.addView(LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(0, dp(8), 0, dp(8))
            contentDescription = t
            addView(GlyphIcon(this@MainActivity, kinds[i]), LinearLayout.LayoutParams(dp(24), dp(24)))
            addView(TextView(this@MainActivity).apply { text = t; textSize = ts(11f); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; setPadding(0, dp(2), 0, 0); maxLines = 1 })
            isClickable = true; setOnClickListener { when (i) { 0 -> showHome(); 1 -> showTransfers(); 2 -> showDevices(); 3 -> showHistory(); else -> showSettings() } }
        }, LinearLayout.LayoutParams(0, -2, 1f))
        return bar
    }

    // ---------------- home, history, settings ----------------
    private fun hideMainViews() {
        headExtra?.removeAllViews()
        if (!tablet) requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED   // Phase B9: screens other than Home may turn on a phone
        for (v in listOf(c1v, c2v, c3v)) v.visibility = View.GONE
        homeV?.visibility = View.GONE; transV?.visibility = View.GONE; devV?.visibility = View.GONE; histV?.visibility = View.GONE; setV?.visibility = View.GONE; p2pV?.visibility = View.GONE
        pillV?.visibility = View.GONE; stepsView.visibility = View.GONE; showScan(false); updateNav(-1)
        pageV?.visibility = View.GONE; titleV?.visibility = View.GONE
        headView?.visibility = View.VISIBLE; backPill?.visibility = View.VISIBLE; headRight?.visibility = View.GONE; aurora.visibility = View.GONE
        pageWide = false; setColumn(false)
        backAction = { showHome() }
    }


    internal fun showHome() {
        stage = 0; pickMode = false; sharedForPc = null; selectedForPc = null; pairName = null; cancelPair(); SendSelection.clear()   // Phase B2: Home = start over, no old choice stays
        drawHomeDevices()
        hideMainViews(); homeV?.visibility = View.VISIBLE; updateNav(0); homeV?.let { fadeIn(it) }
        if (!tablet) requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT   // Home stays upright, as before
        headView?.visibility = View.VISIBLE; backPill?.visibility = View.GONE; headRight?.visibility = View.VISIBLE; titleV?.visibility = View.GONE; aurora.visibility = View.GONE
        setColumn(true)
        cardsPop()
        mainView.scrollTo(0, 0)
        // Auto updater (Settings): ask at most once a week whether to open the official download page
        val sp = getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE)
        if (sp.getBoolean("auto_update", false) && System.currentTimeMillis() - sp.getLong("update_ask", 0L) > 7L * 86400000L) {
            sp.edit().putLong("update_ask", System.currentTimeMillis()).apply()
            showSheet("Check for a new version", "Open the official download page to see if a newer Move It is out?", listOf(Triple("Open download page", true, { openReleases() }), Triple("Not now", false, { })))
        }
    }

    private fun homeCard(from: Int, to: Int, title: String, desc: String, action: String, click: () -> Unit): View {
        val card = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(18), dp(20), dp(18)); elevation = dp(2).toFloat()
            background = ripple(GradientDrawable().apply { cornerRadius = dp(22).toFloat(); setColor(CARD); setStroke(dp(1), LINE) })
            isClickable = true; setOnClickListener { click() }
        }
        val top = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        top.addView(FlowIcon(this, from, to), LinearLayout.LayoutParams(dp(104), dp(60)).also { it.marginEnd = dp(14) })
        val tx = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        tx.addView(TextView(this).apply { text = title; textSize = ts(18f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
        tx.addView(TextView(this).apply { text = desc; textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(3), 0, 0) })
        top.addView(tx, LinearLayout.LayoutParams(0, -2, 1f))
        card.addView(top, LinearLayout.LayoutParams(-1, -2))
        card.addView(TextView(this).apply {
            text = action; textSize = ts(14f); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; setPadding(dp(16), dp(12), dp(16), dp(12))
            setTextColor(Color.WHITE); background = GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, intArrayOf(VIOLET, ACC)).apply { cornerRadius = dp(26).toFloat() }
        }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        return card
    }

    // the other screens are behind the three-dot menu (top right), like in the phone-switch apps; there is no bottom bar

    // Home = the Windows Home page: logo + "Transfer your data" + info chip on the left, the big cards (Send / Receive) on the right.
    // On a tablet on its side the two columns stand side by side; on a phone everything is stacked and centred.
    private fun buildHome(): View {
        val who = if (tablet) "tablet" else "phone"
        val v = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }

        val left = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
        left.addView(logoMark(72), LinearLayout.LayoutParams(dp(72), dp(72)).also { it.bottomMargin = dp(14) })
        val title = TextView(this).apply { text = "Transfer your data"; textSize = ts(34f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER }
        left.addView(title, LinearLayout.LayoutParams(-1, -2))
        val body = TextView(this).apply { text = "Move everything that matters between your devices, directly over your own network. No cloud, no account."; textSize = ts(14f); setTextColor(GREY); gravity = Gravity.CENTER }
        left.addView(body, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        val chip = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(12), dp(6), dp(12), dp(6))
            background = box(Theme.card, 16)
            addView(View(this@MainActivity).apply { background = dot(Theme.ok) }, LinearLayout.LayoutParams(dp(8), dp(8)).also { it.marginEnd = dp(8) })
            val ip = try { P2p.localIps().firstOrNull() } catch (e: Exception) { null }
            addView(TextView(this@MainActivity).apply { text = homeNameText(); textSize = ts(12f); setTextColor(GREY); maxLines = 1; homeNameV = this })
        }
        left.addView(chip, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = dp(16) })

        val cards = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val send = winBigCard(tileIcon("upload", Theme.TILE_BLUE), 56, "Send from this $who", "", 15f) { chooseSend() }
        val recv = winBigCard(tileIcon("download", Theme.TILE_GREEN), 56, "Receive on this $who", "", 15f) { chooseReceive() }
        for (card in listOf(send, recv)) card.minimumHeight = dp(if (tablet) 160 else 132)
        cards.addView(send, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(14) })
        cards.addView(recv, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(14) })
        homeCards = cards

        val row = AdaptiveRow(this, 840, if (tablet) 56 else 40)
        row.addView(left); row.addView(cards)
        row.onMode = { hz ->
            left.gravity = if (hz) (Gravity.CENTER_VERTICAL or Gravity.START) else Gravity.CENTER_HORIZONTAL
            cards.gravity = Gravity.CENTER_VERTICAL
            title.gravity = if (hz) Gravity.START else Gravity.CENTER
            body.gravity = if (hz) Gravity.START else Gravity.CENTER
            (left.getChildAt(0).layoutParams as LinearLayout.LayoutParams).gravity = if (hz) Gravity.START else Gravity.CENTER_HORIZONTAL
            (chip.layoutParams as LinearLayout.LayoutParams).gravity = if (hz) Gravity.START else Gravity.CENTER_HORIZONTAL
            if (!hz) (left.layoutParams as LinearLayout.LayoutParams).bottomMargin = dp(28)
        }
        if (tablet) {   // hero + cards stand in the middle of the free area, the hero is centred against the two cards
            v.gravity = Gravity.CENTER
            v.setPadding(0, dp(48), 0, dp(48))   // equal room above and below: clear of the three-dot button, and still centred
            // two columns no wider than on Windows, in the middle of the page (fitHome gives the height)
            v.addView(MaxWidthLinear(this, dp(1040)).apply { orientation = LinearLayout.VERTICAL; addView(row, LinearLayout.LayoutParams(-1, -2)) }, LinearLayout.LayoutParams(-1, -2))
        } else v.addView(row, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(24) })
        return v
    }

    /**
     * Tablet Home: the block is centred on the whole visible screen, like on Windows. The header (only the three-dot button here) lies over the
     * top of it and takes no height, so it cannot push the content off centre. Runs after every layout pass (turning the tablet, split screen),
     * and puts the normal spacing back on every other page. It only writes when a value is different.
     */
    private fun fitHome() {
        if (!tablet) return
        val home = homeV ?: return
        val head = headView ?: return
        val on = home.visibility == View.VISIBLE
        if (on && (mainView.height <= 0 || head.height <= 0)) return
        val lp = cardsHost.layoutParams as? LinearLayout.LayoutParams ?: return
        val top = if (on) -head.height else dp(28)
        if (lp.topMargin != top) { lp.topMargin = top; cardsHost.layoutParams = lp }
        val bottom = dp(if (on) 24 else 28)
        if (colView.paddingBottom != bottom) colView.setPadding(colView.paddingLeft, colView.paddingTop, colView.paddingRight, bottom)
        val min = if (on) (mainView.height - colView.paddingTop - bottom).coerceAtLeast(0) else 0
        if (home.minimumHeight != min) home.minimumHeight = min
    }

    // tablets: the block of a chooser page sits in the middle of the free area under the header (vertically and, because the column is centred, horizontally)
    private fun LinearLayout.centreOnTablet() {
        gravity = Gravity.CENTER_VERTICAL
        minimumHeight = (resources.displayMetrics.heightPixels - dp(190)).coerceAtLeast(dp(360))
    }

    /** Phase B2: Send starts with the files (Select files / Select folder, summary, remove, Continue, Cancel). Phase B3: Continue opens the device discovery screen (showSendDiscovery). */
    /** Send = the Windows "Send from this laptop" page: two big cards. Complete Data Migration (move everything to a new device) or Transfer Some Files (choose files, then the radar). */
    internal fun chooseSend() {
        selectedForPc = null; pendingAsk = null
        val who = if (tablet) "tablet" else "phone"
        showPage("Send", { showHome() }, wide = true) {
            titleV?.visibility = View.GONE
            if (tablet) centreOnTablet()
            addView(label("Send from this $who", 28f, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp(top = 8))
            addView(label("What do you want to do?", 14f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 4, bottom = 24))
            val row = AdaptiveRow(this@MainActivity, 640, 24, if (tablet) 364 else 260, if (tablet) 240 else 172)
            row.addView(winBigCard(tileIcon("sync", Theme.TILE_VIOLET), 76, "Complete Data Migration", "Set up a new device from this one. You choose what to move and see a summary first. Passwords are not copied.") { SendSelection.clear(); selectedForPc = null; chooseSendTarget() })
            row.addView(winBigCard(tileIcon("upload", Theme.TILE_BLUE), 76, "Transfer Some Files", "Choose files or folders, then pick a nearby laptop, phone or tablet. No device found? Share a link instead.") { chooseSendFiles() })
            addView(row, lp())
            popIn(List(row.childCount) { row.getChildAt(it) })
        }
    }

    /** Transfer Some Files, step 1: choose the files once (big box), then Continue searches nearby devices with the radar */
    internal fun chooseSendFiles() {
        selectedForPc = null
        showPage("Send", { chooseSend() }, wide = tablet) {
            SendSelectUi(this@MainActivity, this, onContinue = { showSendDiscovery() }, onCancel = { chooseSend() }).build()
        }
    }

    /** Phase B3: after Continue the nearby devices are searched at once (radar, live list, QR and manual fallbacks). Without chosen files (Complete data migration) the old device chooser is used. */
    internal fun showSendDiscovery() {
        selectedForPc = null
        val asker = pendingAsk
        if (asker != null && SendSelection.items.isNotEmpty()) { pendingAsk = null; sendToAndroid(asker); return }   // Phase 7: the phone that asked is the target, no search
        if (SendSelection.items.isEmpty()) { chooseSendTarget(); return }
        showPage("Send", { chooseSendFiles() }, wide = true) {
            titleV?.visibility = View.GONE
            SendDiscoverUi(this@MainActivity, this, onBack = { chooseSendFiles() }, onCancel = { showHome() }, onLink = { shareLink.show() }).build()
        }
    }

    /** Phase B3: a Windows laptop was tapped on the discovery screen. The chosen files go along; the existing wake + Allow/Deny + code steps do the rest. False = nothing was started. */
    internal fun sendToLaptop(ip: String, name: String, port: Int, ready: Boolean): Boolean {
        if (running) { say("A transfer is running. Wait for it to finish."); return false }
        if (overlayScreen.visibility == View.VISIBLE || SendSelection.items.isEmpty()) return false
        selectedForPc = ArrayList(SendSelection.items); pickMode = true
        showLaptopChoice(ip, Near(name, port, ready, SystemClock.elapsedRealtime()))
        return true
    }

    /** Phase B3: "Connect manually > Windows laptop": the existing pairing page (QR / address / code) with the chosen files */
    internal fun sendToLaptopManual() {
        pairName = null
        selectedForPc = if (SendSelection.items.isEmpty()) null else ArrayList(SendSelection.items)
        chooseMode(false)
    }

    private fun startPresence() {
        val own = getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: ""
        P2pPresence.onAsk = { who, ip -> ui.post { onAskedToSend(who, ip) } }
        P2pPresence.start((if (own.isNotBlank()) own else android.os.Build.MANUFACTURER + " " + android.os.Build.MODEL).trim().take(40))
    }

    // Phase 7: another phone on its Receive radar tapped this phone. Only a question: nothing is sent unless the person chooses files here.
    private var pendingAsk: P2pFound? = null
    private var askShown = false

    private fun onAskedToSend(who: String, ip: String) {
        if (isFinishing || askShown) return
        if (running) return   // a transfer is running: the other phone just gets no answer
        askShown = true
        try {
            ChatSheet.Builder(this)
                .setTitle("$who wants to receive files")
                .setMessage("Choose the files to send to $who. It is waiting on its Receive screen.")
                .setPositiveButton("Choose files") { _, _ ->
                    askShown = false
                    if (running) return@setPositiveButton
                    SendSelection.clear(); pendingAsk = P2pFound(who, ip, P2p.TCP_PORT)
                    chooseSendFiles()
                }
                .setNegativeButton("Not now") { _, _ -> askShown = false }
                .setOnCancelListener { askShown = false }
                .show()
        } catch (e: Exception) { askShown = false }
    }

    internal fun sendToLaptopCode(ip: String, port: Int, code: String) {
        pairName = null
        selectedForPc = if (SendSelection.items.isEmpty()) null else ArrayList(SendSelection.items)
        pickMode = true
        onQrText("http://$ip:$port/?c=$code")
    }

    /** Phase B3: one QR button for both kinds. A Move It phone code (moveitp2p://) goes to the phone-to-phone sender, anything else is handled as a laptop pairing code. */
    internal fun scanSendQr() {
        scanQr("Point at the QR code on the other device") { t ->
            if (!p2p.sendSelectedQr(t)) { pairName = null; selectedForPc = if (SendSelection.items.isEmpty()) null else ArrayList(SendSelection.items); pickMode = true; onQrText(t) }
        }
    }

    internal fun sendToAndroid(f: P2pFound) = p2p.sendSelectedTo(f)
    internal fun sendToAndroidMany(list: List<P2pFound>) = p2p.sendSelectedToMany(list)   // Phase 9: several phones ticked on the device search
    internal fun sendToAndroidAddress(ip: String) = p2p.sendSelectedAddress(ip)
    internal fun sendToAndroidDirect() = p2p.sendSelected()      // the existing connect page: Wi-Fi Direct, QR, address
    internal fun sendToAndroidUsb() = p2p.showLinkType()         // the existing USB cable path

    // the Windows "Send to which device?" page: centred title + subtitle, then big glass cards.
    // With files chosen on the first Send screen (Phase B2) they go along and are not asked for again; with none (Complete data migration) it works as before.
    internal fun chooseSendTarget() {
        val who = if (tablet) "tablet" else "phone"
        val n = SendSelection.items.size
        val files = n > 0
        showPage("Send", { chooseSend() }, wide = true) {
            titleV?.visibility = View.GONE
            if (tablet) centreOnTablet()
            addView(label(if (files) "Send " + (if (n == 1) "1 file" else "$n files") + " to which device?" else "Send to which device?", 28f, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp(top = 8))
            addView(label((if (files) fmtBytes(SendSelection.totalBytes()) + " in total. " else "") + "Choose the device that receives from this $who", 14f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 4, bottom = 24))
            val row = AdaptiveRow(this@MainActivity, 1000, 24, if (tablet) 364 else 260, if (tablet) 240 else 172)
            row.addView(winBigCard(BigLogoView(this@MainActivity, "windows"), 76, "Windows", "Over Wi-Fi, on the same network.") { pairName = null; selectedForPc = if (files) ArrayList(SendSelection.items) else null; chooseMode(false) })
            row.addView(winBigCard(BigLogoView(this@MainActivity, "android"), 76, "Android", if (files) "Wireless or Wi-Fi Direct." else "Wireless, or with a USB cable.") { if (files) p2p.sendSelected() else p2p.showLinkType() })
            if (files) row.addView(winBigCard(BigLogoView(this@MainActivity, "link"), 76, "Share with a link", "Your $who itself becomes the server. Anyone can download from any network, nothing is uploaded.") { shareLink.show() })
            addView(row, lp())
            if (files) addView(ghostButton("Android with a USB cable") { p2p.showLinkType() }, lp(top = 12))
            popIn(List(row.childCount) { row.getChildAt(it) })
        }
    }

    internal class Choice(val icon: String, val colour: Int, val name: String, val about: String, val open: () -> Unit)

    /** a full screen with a question and square cards side by side */
    internal fun choicePage(title: String, back: () -> Unit, heading: String, sub: String, choices: List<Choice>) {
        showPage(title, back, wide = true) {
            titleV?.visibility = View.GONE
            if (tablet) centreOnTablet()
            addView(label(heading, 28f, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp(top = 8))
            addView(label(sub, 14f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 4, bottom = 24))
            val side = minOf((resources.displayMetrics.widthPixels - dp(60)) / 2, dp(340))
            val row = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_HORIZONTAL }
            for (c in choices) {
                val card = LinearLayout(this@MainActivity).apply {
                    orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER
                    minimumHeight = side
                    setPadding(dp(12), dp(14), dp(12), dp(14))
                    background = GradientDrawable().apply { setColor(Theme.card); cornerRadius = dp(22).toFloat(); setStroke(dp(1), Theme.line) }
                    isClickable = true; isFocusable = true; setOnClickListener { c.open() }
                }
                card.addView(tileIcon(c.icon, c.colour), LinearLayout.LayoutParams(dp(88), dp(88)))
                card.addView(label(c.name, 24f, Theme.ink, true).apply { gravity = Gravity.CENTER }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
                card.addView(label(c.about, 16f, Theme.grey).apply { gravity = Gravity.CENTER }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(2) })
                row.addView(card, LinearLayout.LayoutParams(side, -2).also { it.leftMargin = dp(6); it.rightMargin = dp(6) })
            }
            addView(row, lp())
            popIn(List(row.childCount) { row.getChildAt(it) })
        }
    }

    /** Receive goes straight to the radar (like the Windows Receive page). Receiving from another Android phone is one small button on that page. */
    internal fun chooseReceive() { p2p.showReceive(true) }

    /** Bottom sheet: slides up over a dimmed screen, title + text + pill buttons (first = filled, the others outlined). */
    internal fun showSheet(title: String, msg: String, buttons: List<Triple<String, Boolean, () -> Unit>>, danger: Boolean = false, cancelable: Boolean = true): android.app.Dialog {
        val dlg = android.app.Dialog(this)
        dlg.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
        val r = dp(ChatSheet.RADIUS_DP).toFloat()
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; setPadding(dp(22), dp(10), dp(22), dp(24))
            background = GradientDrawable().apply { cornerRadii = floatArrayOf(r, r, r, r, 0f, 0f, 0f, 0f); setColor(CARD); setStroke(dp(1), LINE) }
        }
        box.addView(View(this).apply { background = GradientDrawable().apply { cornerRadius = dp(2).toFloat(); setColor(LINE) } }, LinearLayout.LayoutParams(dp(40), dp(4)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.bottomMargin = dp(14) })
        box.addView(TextView(this).apply { text = title; textSize = ts(20f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER })
        if (msg.isNotEmpty()) box.addView(TextView(this).apply { text = msg; textSize = ts(14f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(8), 0, dp(6)) })
        val row = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        for ((label, filled, act) in buttons) {
            val b = if (filled) (if (danger) dangerButton(label) { dlg.dismiss(); act() } else primaryButton(label) { dlg.dismiss(); act() }) else ghostButton(label) { dlg.dismiss(); act() }
            row.addView(b, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        }
        box.addView(row)
        dlg.setContentView(box)
        dlg.setCancelable(cancelable)
        dlg.window?.apply {
            setBackgroundDrawable(ColorDrawable(Color.TRANSPARENT)); setGravity(Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL); setLayout(minOf(dp(640), resources.displayMetrics.widthPixels), -2); setDimAmount(0.6f)
            attributes = attributes.also { it.windowAnimations = android.R.style.Animation_InputMethod }
        }
        dlg.show()
        return dlg
    }

    // the home cards slide in one after the other: smooth decelerate like Windows, no bounce
    private fun cardsPop() {
        val row = homeCards ?: return
        val reduced = try { android.provider.Settings.Global.getFloat(contentResolver, android.provider.Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f } catch (e: Exception) { false }
        if (reduced) return
        for (i in 0 until row.childCount) {
            val c = row.getChildAt(i)
            c.alpha = 0f; c.translationY = dp(22).toFloat(); c.scaleX = 0.98f; c.scaleY = 0.98f
            c.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f).setStartDelay(70L * i).setDuration(480L)
                .setInterpolator(Motion.decel).withLayer().start()
        }
    }

    private var homeDev: LinearLayout? = null
    private var homeQuick: LinearLayout? = null

    // Home: the most recent laptops with a one-tap connect; an empty state when none was connected yet
    private fun drawHomeDevices() {
        val d = homeDev ?: return
        d.removeAllViews()
        val list = PairedLaptops.list(this).take(2)
        if (list.isEmpty()) {
            d.addView(section().apply {
                addView(TextView(this@MainActivity).apply { text = "No laptop connected yet"; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
                addView(TextView(this@MainActivity).apply { text = "Open Move It on your Windows laptop, then connect once. It is remembered here."; textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(4), 0, 0) })
                addView(primaryButton("Connect a laptop") { chooseMode(false) })
            })
            return
        }
        val now = SystemClock.elapsedRealtime()
        val df = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
        for (e in list) {
            val near = nearby.entries.firstOrNull { now - it.value.seen < 15000 && (it.key == e.ip || it.value.name == e.name) }
            d.addView(section().apply {
                addView(TextView(this@MainActivity).apply { text = e.name; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
                addView(TextView(this@MainActivity).apply {
                    text = "Windows laptop  \u2022  " + (if (near != null) "Online now" else "Not seen on this Wi-Fi") + "  \u2022  Last: " + df.format(java.util.Date(e.time))
                    textSize = ts(12f); setTextColor(if (near != null) GREEN else GREY); setPadding(0, dp(3), 0, 0)
                })
                addView(ghostButton(if (near != null) "Quick connect" else "Connect with its code") {
                    if (near != null) nearbyTap(near.key, near.value)
                    else { hostEdit.setText(e.ip); portEdit.setText(e.port.toString()); pickMode = true; showStage(2); typeCodeBtn?.performClick(); android.widget.Toast.makeText(this@MainActivity, "Type the 6-digit code shown on the laptop.", android.widget.Toast.LENGTH_LONG).show() }
                })
            }, LinearLayout.LayoutParams(-1, -2).also { p -> p.bottomMargin = dp(8) })
        }
        if (PairedLaptops.list(this).size > 2) d.addView(ghostButton("All devices") { showDevices() })
    }

    // Quick actions in [cols] columns: History, Phone to phone, Save / restore texts, Settings. Each one is an existing feature.
    private fun drawQuick(cols: Int) {
        val q = homeQuick ?: return
        q.removeAllViews()
        val items = listOf<Pair<String, () -> Unit>>(
            "Transfer history" to { showHistory() },
            "Phone to phone" to { p2p.showLinkType() },
            "Save text messages" to { saveSmsCopy() },
            "Restore text messages" to { smsRestoreStart() },
            "Settings" to { showSettings() }
        )
        var i = 0
        while (i < items.size) {
            val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
            for (c in 0 until cols) {
                val item = items.getOrNull(i + c)
                if (item == null) { row.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f)); continue }
                row.addView(TextView(this).apply {
                    text = item.first; textSize = ts(14f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER_VERTICAL
                    minHeight = dp(56); setPadding(dp(16), dp(12), dp(16), dp(12))
                    background = ripple(GradientDrawable().apply { cornerRadius = dp(16).toFloat(); setColor(CARD); setStroke(dp(1), LINE) })
                    isClickable = true; setOnClickListener { item.second() }
                }, LinearLayout.LayoutParams(0, -2, 1f).also { lp -> lp.setMargins(dp(4), dp(4), dp(4), dp(4)) })
            }
            q.addView(row, LinearLayout.LayoutParams(-1, -2))
            i += cols
        }
    }

    // Transfers tab: the three ways to move files, the connection type and the last transfers (real list from this phone)
    /** Round badge with an up (sent) or down (received) arrow, tinted with the status colour. Used by the Transfers tab. */
    private fun directionBadge(sent: Boolean, col: Int, size: Int): View = FrameLayout(this).apply {
        background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor((col and 0x00FFFFFF) or 0x26000000) }
        addView(GlyphIcon(this@MainActivity, if (sent) "up" else "down").apply { tint = col }, FrameLayout.LayoutParams(dp(size / 2), dp(size / 2), Gravity.CENTER))
    }

    private fun showTransfers() {
        val t = transV ?: return
        t.removeAllViews()
        t.addView(TextView(this).apply { text = "Transfers"; textSize = ts(22f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), 0, 0, dp(4)) })
        t.addView(TextView(this).apply { text = "Choose what you want to move and where."; textSize = ts(14f); setTextColor(GREY); setPadding(dp(2), 0, 0, dp(14)) })
        val wide = tablet && resources.configuration.screenWidthDp >= 840
        val cards = LinearLayout(this).apply { orientation = if (wide) LinearLayout.HORIZONTAL else LinearLayout.VERTICAL }
        val list = listOf(
            homeCard(0, 1, "Send", "Send photos, videos and files from this ${deviceWord}.", "Send") { chooseSend() },
            homeCard(1, 0, "Receive", "Get files from a phone or laptop.", "Receive") { chooseReceive() }
        )
        for (c in list) cards.addView(c, if (wide) LinearLayout.LayoutParams(0, -1, 1f).also { it.marginStart = dp(7); it.marginEnd = dp(7) } else LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(14) })
        t.addView(cards, LinearLayout.LayoutParams(-1, -2))
        val conn = section()
        conn.addView(sectionHead("Connection to a laptop", "Works over Wi-Fi, on the same network."))
        conn.addView(ghostButton("Wireless transfer") { chooseMode(false) })
        conn.addView(ghostButton("Choose by category (photos, videos…)") { pickMode = true; browsePick = true; showStage(2) })
        t.addView(conn, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(6); it.bottomMargin = dp(12) })
        val recent = TransferHistory.list(this).take(3)
        val rc = section()
        rc.addView(TextView(this).apply { text = "Recent transfers"; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
        if (recent.isEmpty()) {
            rc.addView(TextView(this).apply { text = "No transfers yet. Finished, failed and cancelled transfers appear here."; textSize = ts(13f); setTextColor(GREY); setPadding(0, dp(4), 0, 0) })
        } else {
            val df = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
            for (rec in recent) {
                val col = if (rec.status == "Completed") GREEN else if (rec.status == "Cancelled") AMBER else RED
                rc.addView(LinearLayout(this).apply {
                    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(0, dp(10), 0, 0)
                    addView(directionBadge(rec.dir.startsWith("Sent"), col, 36), LinearLayout.LayoutParams(dp(36), dp(36)))
                    val mid = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(12), 0, dp(8), 0) }
                    mid.addView(TextView(this@MainActivity).apply { text = rec.dir; textSize = ts(14f); setTextColor(WHITE) })
                    mid.addView(TextView(this@MainActivity).apply { text = rec.device + "  \u2022  " + df.format(java.util.Date(rec.time)); textSize = ts(12f); setTextColor(GREY) })
                    addView(mid, LinearLayout.LayoutParams(0, -2, 1f))
                    addView(TextView(this@MainActivity).apply { text = rec.status; textSize = ts(12f); setTextColor(col); setTypeface(null, Typeface.BOLD) })
                })
            }
            rc.addView(ghostButton("All transfers") { showHistory() })
        }
        t.addView(rc, LinearLayout.LayoutParams(-1, -2))
        hideMainViews(); setColumn(true); t.visibility = View.VISIBLE; updateNav(1); mainView.scrollTo(0, 0); fadeIn(t)
    }

    private var devV: LinearLayout? = null

    // Devices tab: laptops this phone connected to before. "Online now" = that laptop answers the nearby search right now.
    private fun showDevices() {
        val d = devV ?: return
        d.removeAllViews()
        val list = PairedLaptops.list(this)
        d.addView(TextView(this).apply { text = "Devices"; textSize = ts(22f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), 0, 0, dp(if (list.isEmpty()) 12 else 2)) })
        if (list.isNotEmpty()) d.addView(TextView(this).apply { text = if (list.size == 1) "1 laptop remembered" else list.size.toString() + " laptops remembered"; textSize = ts(13f); setTextColor(GREY); setPadding(dp(2), 0, 0, dp(12)) })
        val now = SystemClock.elapsedRealtime()
        if (list.isEmpty()) {
            d.addView(section().apply {
                addView(TextView(this@MainActivity).apply { text = "No laptops yet"; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER })
                addView(TextView(this@MainActivity).apply { text = "A laptop you connect to is remembered here, so you can find it again quickly."; textSize = ts(13f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(6), 0, dp(12)) })
                addView(primaryButton("Find a laptop") { chooseMode(false) })
            })
        } else {
            val df = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
            for (e in list) {
                val near = nearby.entries.firstOrNull { now - it.value.seen < 15000 && (it.key == e.ip || it.value.name == e.name) }
                d.addView(section().apply {
                    addView(LinearLayout(this@MainActivity).apply {
                        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
                        addView(BigLogoView(this@MainActivity, "windows"), LinearLayout.LayoutParams(dp(40), dp(40)))   // real Windows logo
                        addView(LinearLayout(this@MainActivity).apply {
                            orientation = LinearLayout.VERTICAL; setPadding(dp(12), 0, 0, 0)
                            addView(TextView(this@MainActivity).apply { text = e.name; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
                            val stCol = if (near != null) GREEN else GREY
                            addView(LinearLayout(this@MainActivity).apply {
                                orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(0, dp(4), 0, 0)
                                addView(TextView(this@MainActivity).apply {
                                    text = if (near != null) "Online now" else "Not seen on this Wi-Fi"; textSize = ts(11f); setTextColor(stCol); setTypeface(null, Typeface.BOLD)
                                    setPadding(dp(8), dp(3), dp(8), dp(3)); background = GradientDrawable().apply { cornerRadius = dp(10).toFloat(); setColor((stCol and 0x00FFFFFF) or 0x22000000) }
                                })
                                addView(TextView(this@MainActivity).apply { text = "Windows laptop"; textSize = ts(12f); setTextColor(GREY); setPadding(dp(8), 0, 0, 0) })
                            })
                        }, LinearLayout.LayoutParams(0, -2, 1f))
                    })
                    addView(TextView(this@MainActivity).apply { text = "Last connected: " + df.format(java.util.Date(e.time)); textSize = ts(12f); setTextColor(GREY); setPadding(0, dp(2), 0, dp(8)) })
                    addView(primaryButton(if (near != null) "Quick connect" else "Connect with its code") {
                        if (near != null) nearbyTap(near.key, near.value)
                        else { hostEdit.setText(e.ip); portEdit.setText(e.port.toString()); pickMode = true; showStage(2); typeCodeBtn?.performClick(); android.widget.Toast.makeText(this@MainActivity, "Type the 6-digit code shown on the laptop.", android.widget.Toast.LENGTH_LONG).show() }
                    })
                    addView(ghostButton("Forget this laptop") { PairedLaptops.remove(this@MainActivity, e.name); showDevices() })
                }, LinearLayout.LayoutParams(-1, -2).also { p -> p.bottomMargin = dp(10) })
            }
        }
        hideMainViews(); d.visibility = View.VISIBLE; updateNav(2); mainView.scrollTo(0, 0); fadeIn(d)
    }

    private var histFilter = 0

    private fun dayLabel(t: Long): String {
        fun key(ms: Long): Int { val c = java.util.Calendar.getInstance(); c.timeInMillis = ms; return c.get(java.util.Calendar.YEAR) * 1000 + c.get(java.util.Calendar.DAY_OF_YEAR) }
        val now = System.currentTimeMillis()
        val k = key(t)
        return if (k == key(now)) "Today" else if (k == key(now - 86400000L)) "Yesterday" else java.text.DateFormat.getDateInstance(java.text.DateFormat.MEDIUM).format(java.util.Date(t))
    }

    private fun showHistory() {
        val h = histV ?: return
        h.removeAllViews()
        val items = TransferHistory.list(this)
        val filtered = items.filter { when (histFilter) { 1 -> it.dir.startsWith("Sent"); 2 -> !it.dir.startsWith("Sent"); else -> true } }   // Phase B8: All / Sent / Received
        // Windows: big title on the left, "Clear" button on the right
        val head = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        head.addView(TextView(this).apply { text = "Transfer history"; textSize = ts(26f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(2), 0, 0, 0) }, LinearLayout.LayoutParams(0, -2, 1f))
        if (items.isNotEmpty()) head.addView(TextView(this).apply {
            text = "Clear"; textSize = ts(13.5f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); setPadding(dp(16), dp(9), dp(16), dp(9))
            background = rip(box(Theme.card, Theme.R_BTN)); isClickable = true; contentDescription = "Clear history"
            setOnClickListener {
                showSheet("Clear history?", "The list of past transfers on this ${deviceWord} is deleted. Received files are not touched.",
                    listOf(Triple("Clear", true, { TransferHistory.clear(this@MainActivity); showHistory() }), Triple("Keep", false, { })), danger = true)
            }
        })
        h.addView(head, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(16) })
        if (items.isNotEmpty()) {   // Phase B8: counts of the saved records, then the filter
            fun tile(n: Int, name: String, col: Int) = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(0, dp(12), 0, dp(12)); background = box(Theme.card, 12)
                addView(TextView(this@MainActivity).apply { text = n.toString(); textSize = ts(20f); setTextColor(col); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER })
                addView(TextView(this@MainActivity).apply { text = name; textSize = ts(12f); setTextColor(GREY); gravity = Gravity.CENTER })
            }
            val tiles = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
            tiles.addView(tile(items.count { it.status == "Completed" }, "Completed", GREEN), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = dp(5) })
            tiles.addView(tile(items.count { it.status == "Cancelled" }, "Cancelled", AMBER), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(5); it.marginEnd = dp(5) })
            tiles.addView(tile(items.count { it.status != "Completed" && it.status != "Cancelled" }, "Failed", RED), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(5) })
            h.addView(tiles, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(12) })
            h.addView(Segmented(this, listOf("All", "Sent", "Received"), histFilter) { i -> histFilter = i; showHistory() }, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(12) })
        }
        if (items.isNotEmpty() && filtered.isEmpty()) h.addView(section().apply {
            addView(TextView(this@MainActivity).apply { text = if (histFilter == 1) "Nothing sent yet" else "Nothing received yet"; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER })
        })
        if (items.isEmpty()) {
            h.addView(section().apply {
                gravity = Gravity.CENTER_HORIZONTAL
                addView(GlyphIcon(this@MainActivity, "history").apply { tint = Theme.hint }, LinearLayout.LayoutParams(dp(28), dp(28)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.bottomMargin = dp(8) })
                addView(TextView(this@MainActivity).apply { text = "No transfers yet"; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER })
                addView(TextView(this@MainActivity).apply { text = "Completed, cancelled and failed transfers will show up here."; textSize = ts(12f); setTextColor(GREY); gravity = Gravity.CENTER; setPadding(0, dp(6), 0, 0) })
            })
        } else {
            val df = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
            var lastDay = ""
            for (rec in filtered) {
                val day = dayLabel(rec.time)
                if (day != lastDay) { lastDay = day; h.addView(TextView(this).apply { text = day.uppercase(); textSize = ts(12f); setTextColor(GREY); setTypeface(null, Typeface.BOLD); setPadding(dp(4), dp(4), 0, dp(8)) }) }
                val col = if (rec.status == "Completed") GREEN else if (rec.status == "Cancelled") AMBER else RED
                val sent = rec.dir.startsWith("Sent")
                h.addView(section().apply {
                    setPadding(dp(16), dp(14), dp(16), dp(14))
                    val row = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
                    row.addView(FrameLayout(this@MainActivity).apply {
                        background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor((col and 0x00FFFFFF) or 0x2E000000) }
                        addView(GlyphIcon(this@MainActivity, if (sent) "up" else "down").apply { tint = col }, FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER))
                    }, LinearLayout.LayoutParams(dp(40), dp(40)))
                    // the other device: Windows logo for a laptop, Android robot for a phone / tablet
                    row.addView(BigLogoView(this@MainActivity, if (rec.dir.contains("PC")) "windows" else "android"), LinearLayout.LayoutParams(dp(28), dp(28)).also { it.marginStart = dp(12) })
                    val mid = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(12), 0, dp(8), 0) }
                    mid.addView(TextView(this@MainActivity).apply { text = rec.dir; textSize = ts(14f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END })
                    mid.addView(TextView(this@MainActivity).apply { text = rec.device + "  \u2022  " + df.format(java.util.Date(rec.time)); textSize = ts(12f); setTextColor(GREY); setPadding(0, dp(2), 0, 0) })
                    if (rec.details.isNotEmpty()) mid.addView(TextView(this@MainActivity).apply { text = rec.details.lines().first(); textSize = ts(12f); setTextColor(GREY); setPadding(0, dp(2), 0, 0); maxLines = 2 })
                    row.addView(mid, LinearLayout.LayoutParams(0, -2, 1f))
                    row.addView(TextView(this@MainActivity).apply { text = rec.status; textSize = ts(12f); setTextColor(col); setTypeface(null, Typeface.BOLD) })
                    addView(row)
                    isClickable = true
                    setOnClickListener {
                        showSheet(rec.dir + "  \u2022  " + rec.status, "Type: " + rec.title + "\nDevice: " + rec.device + "\nDate: " + df.format(java.util.Date(rec.time)) + (if (rec.details.isNotEmpty()) "\n\n" + rec.details else ""),
                            listOf(Triple("Close", false, { })))
                    }
                }, LinearLayout.LayoutParams(-1, -2).also { p -> p.bottomMargin = dp(12) })
            }
        }
        hideMainViews(); h.visibility = View.VISIBLE; updateNav(3); mainView.scrollTo(0, 0); fadeIn(h)
    }

    // a settings heading with the same kind of icon as the laptop app: white glyph on a coloured rounded square
    private fun sectionHead(title: String, sub: String): View {
        val (kind, colour) = when (title) {
            "This ${deviceWord}" -> "phone" to 0xFF2F7BF5.toInt()
            "Backup" -> "usb" to Theme.TILE_GREEN
            "Link sharing" -> "globe" to 0xFF0EA5E9.toInt()
            "Updates" -> "up" to 0xFF14B8A6.toInt()
            "Appearance" -> "sun" to 0xFF8B5CF6.toInt()
            "General" -> "sliders" to Theme.TILE_BLUE
            "Where files are saved" -> "download" to 0xFF16A34A.toInt()
            "Notifications", "Transfers" -> "bell" to 0xFFF59E0B.toInt()
            "Transfer speed" -> "transfers" to Theme.TILE_BLUE
            "Background and permissions" -> "shield" to Theme.TILE_TEAL
            "Storage on this ${deviceWord}" -> "devices" to 0xFF0EA5E9.toInt()
            "Tools" -> "upload" to 0xFFEC4899.toInt()
            "Auto updater" -> "up" to 0xFF14B8A6.toInt()
            "Privacy and security" -> "shield" to 0xFF64748B.toInt()
            "About" -> "info" to Theme.TILE_PINK
            else -> "home" to 0xFF2F7BF5.toInt()
        }
        val tile = FrameLayout(this).apply { background = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(colour) } }
        if (kind == "windows") tile.addView(BigLogoView(this, "windows"), FrameLayout.LayoutParams(dp(24), dp(24), Gravity.CENTER))   // the current Windows logo, not the old glyph
        else tile.addView(GlyphIcon(this, kind).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER))
        val texts = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            addView(TextView(this@MainActivity).apply { text = title; textSize = ts(16f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
            addView(TextView(this@MainActivity).apply { text = sub; textSize = ts(12f); setTextColor(GREY); setPadding(0, dp(2), 0, dp(2)) })
        }
        return LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            addView(tile, LinearLayout.LayoutParams(dp(40), dp(40)).also { it.marginEnd = dp(12) })
            addView(texts, LinearLayout.LayoutParams(0, -2, 1f))
        }
    }

    /** A Settings group like the laptop app's: the coloured icon tile with the title, then the rows. */
    private fun settingsGroup(title: String, sub: String, fill: LinearLayout.() -> Unit): LinearLayout {
        val c = section()
        c.addView(sectionHead(title, sub))
        c.fill()
        return c
    }

    /** One settings row: title + short explanation on the left, a switch on the right. The whole row is tappable. */
    private fun toggleRow(title: String, sub: String, on: Boolean, change: (Boolean) -> Unit): View = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(0, dp(8), 0, dp(8))
        val col = LinearLayout(this@MainActivity).apply {
            orientation = LinearLayout.VERTICAL
            addView(TextView(this@MainActivity).apply { text = title; textSize = ts(14f); setTextColor(WHITE) })
            addView(TextView(this@MainActivity).apply { text = sub; textSize = ts(12f); setTextColor(GREY) })
        }
        val sw = android.widget.Switch(this@MainActivity).apply { isChecked = on; contentDescription = title; setOnCheckedChangeListener { _, v -> change(v) } }
        addView(col, LinearLayout.LayoutParams(0, -2, 1f))
        addView(sw)
        isClickable = true; setOnClickListener { sw.toggle() }
    }

    // ---------- Clean up / Backup rows (used by Settings) ----------
    private fun showSettings() {
        val s = setV ?: return
        val fresh = s.visibility != View.VISIBLE   // opened from somewhere else: start at the beginning
        if (fresh) settingsSel = -1
        s.removeAllViews()
        val sp = getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE)
        val bg = try { (getSystemService(android.content.Context.POWER_SERVICE) as android.os.PowerManager).isIgnoringBatteryOptimizations(packageName) } catch (e: Exception) { false }
        val notif = try { (getSystemService(android.content.Context.NOTIFICATION_SERVICE) as android.app.NotificationManager).areNotificationsEnabled() } catch (e: Exception) { true }
        val cards = ArrayList<Pair<Int, View>>()
        fun add(cat: Int, c: View) { cards.add(cat to c) }
        // Backup: the only tool section in Settings
        add(3, settingsGroup("Backup", "Copies that stay with you: on this ${deviceWord}, a USB drive or a folder you choose.") {
            addView(actionRow("usb", "Backup full device", "Files, contacts, calls, calendar and texts.") { backup.fullStart() }, lp(top = 8))
            addView(actionRow("folder", "Backup one file", "Copy a single file to a drive or folder.") { backup.oneStart() }, lp(top = 8))
            addView(actionRow("upload", "Restore from a backup", "Put things back from a Move It backup.") { backup.restoreStart() }, lp(top = 8))
        })
        // Appearance
        add(1, settingsGroup("Appearance", "System, light or dark.") {
            addView(Segmented(this@MainActivity, listOf("System", "Light", "Dark"), Theme.pref(this@MainActivity)) { i ->
                sp.edit().putInt("theme", i).apply(); recreate()
            }, lp(top = 8))
            addView(android.widget.Switch(this@MainActivity).apply {
                text = "Optimize for OLED (pure black in dark mode)"; setTextColor(Theme.ink)
                isChecked = sp.getBoolean("oled", false)
                setOnCheckedChangeListener { _, on -> sp.edit().putBoolean("oled", on).apply(); Theme.init(this@MainActivity); recreate() }
            })
        })
        // General
        add(0, settingsGroup("General", "The name other devices see.") {
            addView(label("The name other devices see", 12f, GREY, false), lp(top = 12))
            val nameBox = field(this, Build.MANUFACTURER + " " + Build.MODEL, InputType.TYPE_CLASS_TEXT)
            nameBox.setText(sp.getString("device_name", "") ?: "")
            val prev = nameBox.onFocusChangeListener
            nameBox.setOnFocusChangeListener { v, f -> prev?.onFocusChange(v, f); if (!f) { sp.edit().putString("device_name", nameBox.text.toString().trim().take(40)).apply(); homeNameV?.text = homeNameText() } }
            // an explicit Save button, so the person sees that the name is kept
            val nameSaveBtn = arrayOfNulls<TextView>(1)
            val nb = ghostButton("Save name") {
                sp.edit().putString("device_name", nameBox.text.toString().trim().take(40)).apply()
                homeNameV?.text = homeNameText()
                nameSaveBtn[0]?.text = "Saved"; nameSaveBtn[0]?.postDelayed({ nameSaveBtn[0]?.text = "Save name" }, 1500)
            }
            nameSaveBtn[0] = nb
            addView(nb, lp(top = 8))
            addView(switchRow("MOVE IT branding", "Off removes the MOVE IT name and the picture card from shared links, and the name from the footer of the download page.", ShareCard.brandOn(this@MainActivity)) { v -> sp.edit().putBoolean("share_brand", v).putBoolean("share_card", v).apply() }, lp(top = 12))
        })
        // Notifications
        add(5, settingsGroup("Notifications", "What Move It tells you while it works.") {
            addView(switchRow("Transfer finished notification", "Show a notification when a transfer ends.", TransferService.doneNoteOn(this@MainActivity)) { v -> sp.edit().putBoolean("note_done", v).apply() }, lp(top = 8))
            addView(switchRow("File name in the progress notification", "Off shows the percentage only.", TransferService.showFile(this@MainActivity)) { v -> sp.edit().putBoolean("note_file", v).apply() }, lp(top = 8))
            addView(actionRow("bell", "Notification settings", if (notif) "Progress notification: on" else "Progress notification: off") {
                try {
                    if (Build.VERSION.SDK_INT >= 26) startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, packageName))
                    else startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")))
                } catch (e: Exception) { }
            }, lp(top = 8))
        })
        // Background, permissions and where files go
        // Phase B7 fix: the speed profile the transfer engine already reads (Ati.selected); until now no screen could set it
        add(2, settingsGroup("Transfer speed", "How hard Move It works during a transfer. Applies to the next transfer.") {
            val profileInfo = listOf(
                "Adaptive: Move It chooses from this ${deviceWord}'s own measurements (speed, battery, heat, memory).",
                "Efficient: gentler on battery and heat, usually slower.",
                "Balanced: a steady middle level.",
                "Turbo: the fastest level. It is lowered by itself when this ${deviceWord} is hot or short of memory.")
            val info = label(profileInfo[Ati.selected(this@MainActivity).ordinal], 12f, GREY, false)
            addView(Segmented(this@MainActivity, listOf("Adaptive", "Efficient", "Balanced", "Turbo"), Ati.selected(this@MainActivity).ordinal) { i ->
                Ati.setSelected(this@MainActivity, PerfProfile.values()[i.coerceIn(0, 3)]); info.text = profileInfo[i.coerceIn(0, 3)]
            }, lp(top = 8))
            addView(info, lp(top = 8))
        })
        add(2, settingsGroup("Background and permissions", "Keep transfers running, and where files are saved.") {
            addView(actionRow("sliders", "Background and battery", if (bg) "Background transfers: allowed" else "Background transfers: not allowed") {
                try { startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (e: Exception) { }
            }, lp(top = 8))
            addView(actionRow("shield", "App permissions", "") { try { startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))) } catch (e: Exception) { } }, lp(top = 8))
            addView(actionRow("info", "Connection log", "Why receiving did not start, in plain lines.") {
                ChatSheet.Builder(this@MainActivity).setTitle("Connection log")
                    .setMessage(P2pDiag.text().ifEmpty { "Nothing yet. Open a Receive screen first." } + "\n\nAddresses: " + P2p.localIps().joinToString(", ").ifEmpty { "none (no Wi-Fi, cable or USB tethering)" })
                    .setPositiveButton("Close", null).show()
            }, lp(top = 8))
        })
        add(2, settingsGroup("Where files are saved", "") {
            addView(label("Sent to a laptop: the folder chosen in the Move It laptop app.\nIf a name is already there, both are kept and the new one gets (1).", 13f, GREY, false), lp(top = 8))
            addView(actionRow("folder", "Folder for received files", SaveFolder.label(this@MainActivity)) {
                showSheet("Folder for received files", "Now: " + SaveFolder.label(this@MainActivity) + ". Android does not let the folder picker select Download itself, so use the Download option here.", listOf(
                    Triple("Download (default)", SaveFolder.label(this@MainActivity) == "Download", { SaveFolder.set(this@MainActivity, null) }),
                    Triple("Download/MOVE IT", SaveFolder.label(this@MainActivity) == "Download/MOVE IT", { SaveFolder.useMoveIt(this@MainActivity) }),
                    Triple("Other folder… (make a new one if asked)", false, { try { startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), SaveFolder.REQ) } catch (e: Exception) { } }),
                    Triple("Cancel", false, { })))
            }, lp(top = 8))
        })
        add(2, settingsGroup("Storage on this ${deviceWord}", "") {
            val sf = try { android.os.StatFs(android.os.Environment.getExternalStorageDirectory().path) } catch (e: Exception) { null }
            if (sf == null) addView(label("Could not read the free space.", 13f, GREY, false), lp(top = 8))
            else {
                val total = sf.totalBytes; val free = sf.availableBytes
                addView(label(fmtBytes(free) + " free of " + fmtBytes(total), 14f, WHITE, true), lp(top = 8))
                addView(android.widget.ProgressBar(this@MainActivity, null, android.R.attr.progressBarStyleHorizontal).apply { max = 1000; progress = if (total > 0) ((total - free) * 1000 / total).toInt().coerceIn(0, 1000) else 0 }, lp(h = 10, top = 8))
            }
        })
        // Privacy and security
        add(4, settingsGroup("Privacy and security", "Encryption, texts and history.") {
            addView(label("Phone to Phone and PC to Phone are encrypted. Both screens show a 4-digit code: if the codes differ, stop.\nPhone to PC: file contents are encrypted when the laptop also has the latest Move It (the app tells you when it is not). File names and the pairing code are still visible on the local network.\nShare with a link: the public link goes through localhost.run (a relay run by someone else) and only while you share.", 12f, GREY, false), lp(top = 8))
            addView(actionRow("info", "Privacy Policy", "") { try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://aryangupta-builds.github.io/Move-it/privacy.html"))) } catch (e: Exception) { say("No browser found on this ${deviceWord}.") } }, lp(top = 8))
            addView(actionRow("trash", "Clear transfer history (" + TransferHistory.list(this@MainActivity).size + ")", "") {
                showSheet("Clear history?", "The list of past transfers on this ${deviceWord} is deleted. Received files are not touched.",
                    listOf(Triple("Clear", true, { TransferHistory.clear(this@MainActivity); showSettings() }), Triple("Keep", false, { })), danger = true)
            }, lp(top = 8))
        })
        // About
        add(7, settingsGroup("About", "") {
            val row = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
            row.addView(logoMark(40), LinearLayout.LayoutParams(dp(40), dp(40)).also { it.marginEnd = dp(12) })
            val col = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.VERTICAL }
            col.addView(label("Move It", 15f, WHITE, true)); col.addView(label("Version " + Theme.VERSION + " (pre-release)", 12f, GREY, false))
            row.addView(col)
            addView(row, lp(top = 8))
            addView(label("Your files go straight between your own devices over your local network. No cloud and no account. Share with a link is the one exception.", 12f, GREY, false), lp(top = 12))
        })
        add(6, settingsGroup("Updates", "New versions of Move It.") {
            addView(switchRow("Auto updater", "Once a week I ask if you want to open the official download page.", sp.getBoolean("auto_update", false)) { v -> sp.edit().putBoolean("auto_update", v).apply() }, lp(top = 8))
            addView(actionRow("up", "Check for a new version", "") { openReleases() }, lp(top = 8))
        })
        showSettingsCategories(s, cards)
        hideMainViews(); setColumn((tablet && resources.configuration.screenWidthDp >= 720)); s.visibility = View.VISIBLE; setPageTitle(if (settingsSel in settingsNames.indices && (!tablet || resources.configuration.screenWidthDp < 720)) settingsNames[settingsSel] else "Settings"); mainView.scrollTo(0, 0)
        if (settingsSel >= 0 && (!tablet || resources.configuration.screenWidthDp < 720)) backAction = { settingsSel = -1; showSettings() }
        else backAction = { showHome() }
        if (fresh) fadeIn(s)
    }

    private var settingsSel = -1

    // Phase B7: the Settings categories (General, Appearance, Transfers, Backup, Sharing, Privacy and security, Notifications, Updates, About)
    private val settingsNames = listOf("General", "Appearance", "Transfers", "Backup", "Privacy and security", "Notifications", "Updates", "About MOVE IT")
    private val settingsSubs = listOf("The name other devices see", "System, light or dark", "Speed, background, saved files", "Copies to a drive or folder", "Encryption, policy and history", "Progress and finished alerts", "Check for a new version", "Version and how Move It works")
    private val settingsIcons = listOf("sliders", "sun", "transfers", "folder", "shield", "bell", "up", "info")

    private fun textsIn(v: View): List<TextView> = when (v) {
        is TextView -> if (v is android.widget.EditText || v.text.isNullOrBlank()) emptyList() else listOf(v)
        is android.view.ViewGroup -> (0 until v.childCount).flatMap { textsIn(v.getChildAt(it)) }
        else -> emptyList()
    }

    /** tablet: categories on the left, the chosen one on the right. Phone: the category list, then one category at a time. */
    private fun showSettingsCategories(s: LinearLayout, cards: List<Pair<Int, View>>) {
        val names = settingsNames
        val icons = settingsIcons
        val wide = (tablet && resources.configuration.screenWidthDp >= 720)
        setColumn(wide)
        if (wide && settingsSel < 0) settingsSel = 0
        val body = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val results = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        val index = ArrayList<Triple<Int, String, String>>()   // category, setting title, all its words
        for ((cat, card) in cards) {
            val group = card as? LinearLayout ?: continue
            group.background = box(Theme.card, 12)
            for (k in 0 until group.childCount) {
                val child = group.getChildAt(k)
                val texts = textsIn(child)
                if (texts.isNotEmpty()) index.add(Triple(cat, texts[0].text.toString(), texts.joinToString(" ") { it.text.toString() }))
   
