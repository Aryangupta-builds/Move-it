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
    internal val chat by lazy { ChatScreen(this) }   // Local Chat
    internal val webChat by lazy { WebChatScreen(this) }
    internal val globalChat by lazy { ChatGlobalScreen(this) }   // Global Chat (over the internet)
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
        if (b == null) ChatMode.closed(this)   // a fresh start of the screen: nothing of an earlier incognito session may remain
        ChatMode.watchClose(this)
        ChatProfiles.init(this)
        try { ChatEngine.resumeBackground(this) } catch (e: Exception) { }   // Local Chat: only a choice of "until I stop it" comes back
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
    /** tablet Local Chat (Phase 2b): the page uses the whole window width, with a thin margin, so the list and the conversation fill the screen */
    private var chatFull = false
    private fun applyWide() {
        val wide = resources.configuration.screenWidthDp >= 840
        val pad = if (tablet && !wide) 32 else 24
        if (chatFull && tablet) { colView.setPadding(dp(12), dp(10), dp(12), dp(10)); colView.maxPx = dp(6000) }
        else {
            colView.setPadding(dp(pad), dp(24), dp(pad), dp(28))
            colView.maxPx = if (!tablet) dp(520) else if (colWide) dp(1240) else dp(640 + pad * 2)
        }
        cardsHost.orientation = LinearLayout.VERTICAL
        for (v in listOfNotNull(c1v, c2v, c3v, homeV, transV, devV, histV, setV, p2pV, pageV)) v.layoutParams = LinearLayout.LayoutParams(-1, -2)
        colView.requestLayout()
        drawQuick(if (tablet) 3 else 2)
        // (the Home / Send / Receive cards re-arrange themselves: AdaptiveRow decides from the width it gets)
    }

    /** the Send / Receive pages use the wide column on a tablet (cards in one row or a 2 x 2 grid); every other page keeps the normal column */
    private var pageWide = false
    internal fun setColumn(wide: Boolean) { if (colWide != wide || chatFull) { colWide = wide; chatFull = false; applyWide() } }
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
    internal fun showPage(title: String, back: () -> Unit, wide: Boolean = false, full: Boolean = false, build: LinearLayout.() -> Unit) {
        val p = pageV ?: return
        p.removeAllViews(); p.gravity = Gravity.TOP; p.minimumHeight = 0
        hideMainViews()
        pageWide = wide
        if (full && tablet) { if (!chatFull) { chatFull = true; applyWide() } } else applyPageWidth()
        p.visibility = View.VISIBLE
        backAction = back
        setPageTitle(title)
        if (full && tablet) titleV?.visibility = View.GONE   // the panes carry their own headers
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

    private var chatCard: View? = null   // the Home "Chat" card: shown only while Local Chat is on in Settings

    internal fun showHome() {
        chatCard?.visibility = if (ChatMode.enabled(this)) View.VISIBLE else View.GONE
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

    // Home = the Windows Home page: logo + "Transfer your data" + info chip on the left, the big cards (Send / Receive / Chat) on the right.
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
        val talk = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16), dp(14), dp(16), dp(14))
            background = rip(box(Theme.card, Theme.R_BIG))
            addView(tileIcon("chat", Theme.TILE_VIOLET), LinearLayout.LayoutParams(dp(44), dp(44)).also { it.marginEnd = dp(14) })
            addView(LinearLayout(this@MainActivity).apply {
                orientation = LinearLayout.VERTICAL
                addView(label("Chat", 16f, Theme.ink, true))
                addView(label("Local, Global and Web chat", 12f, Theme.grey))
            }, LinearLayout.LayoutParams(0, -2, 1f))
            addView(GlyphIcon(this@MainActivity, "right").apply { tint = Theme.grey }, LinearLayout.LayoutParams(dp(20), dp(20)))
            isClickable = true; contentDescription = "Chat"; setOnClickListener { chooseChat() }
        }
        chatCard = talk; talk.visibility = if (ChatMode.enabled(this)) View.VISIBLE else View.GONE
        for (card in listOf(send, recv)) card.minimumHeight = dp(if (tablet) 160 else 132)   // three cards: a little lower than the earlier two
        cards.addView(send, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(14) })
        cards.addView(recv, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(14) })
        cards.addView(talk, LinearLayout.LayoutParams(-1, -2))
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
        val bottom = dp(if (on) 24 else if (chatFull) 10 else 28)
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
            android.app.AlertDialog.Builder(this)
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

    /** Chat: two choices. Local Chat = your paired devices on the same Wi-Fi (Global Chat is reached from its menu). Web Chat = a browser, on this Wi-Fi or over the internet. */
    internal fun chooseChat() {
        if (!ChatMode.enabled(this)) { showHome(); return }
        // the Normal / Incognito switch is gone: every chat is temporary and encrypted anyway. A phone that was left in Incognito goes back to Normal.
        if (ChatMode.incognito(this)) ChatMode.set(this, false)
        val who = if (tablet) "tablet" else "phone"
        choicePage("Chat", { showHome() }, "Which chat?", "Choose how this $who chats", listOf(
            Choice("wifi", Theme.TILE_BLUE, "Local Chat", "Paired devices on this Wi-Fi") { chat.show() },
            Choice("globe", Theme.TILE_VIOLET, "Web Chat", "Any browser, temporary") { webChat.show() }))
    }

    /** Receive goes straight to the radar (like the Windows Receive page). Receiving from another Android phone is one small button on that page. */
    internal fun chooseReceive() { p2p.showReceive(true) }

    /** Bottom sheet: slides up over a dimmed screen, title + text + pill buttons (first = filled, the others outlined). */
    internal fun showSheet(title: String, msg: String, buttons: List<Triple<String, Boolean, () -> Unit>>, danger: Boolean = false, cancelable: Boolean = true): android.app.Dialog {
        val dlg = android.app.Dialog(this)
        dlg.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
        val r = dp(26).toFloat()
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
            *(if (Distribution.FULL) arrayOf<Pair<String, () -> Unit>>(
                "Save text messages" to { saveSmsCopy() },
                "Restore text messages" to { smsRestoreStart() }
            ) else emptyArray<Pair<String, () -> Unit>>()),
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
            "Chat", "Local Chat" -> "chat" to 0xFF7A4DFF.toInt()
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
            addView(actionRow("usb", "Backup full device", if (Distribution.FULL) "Files, contacts, calls, calendar and texts." else "Needs the full version (not on Google Play).") { backup.fullStart() }, lp(top = 8))
            addView(actionRow("folder", "Backup one file", "Copy a single file to a drive or folder.") { backup.oneStart() }, lp(top = 8))
            addView(actionRow("upload", "Restore from a backup", if (Distribution.FULL) "Put things back from a Move It backup." else "Needs the full version (not on Google Play).") { backup.restoreStart() }, lp(top = 8))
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
        // Local Chat
        add(4, settingsGroup("Local Chat", "Private messages and files between your paired devices.") {
            val chatOn = ChatMode.enabled(this@MainActivity)
            addView(switchRow("Local Chat", "Off: the Chat card is hidden, this $deviceWord does not listen for chat and no chat port is open.", chatOn) { v ->
                ChatMode.setEnabled(this@MainActivity, v)
                setV?.post { showSettings() }
            }, lp(top = 8))
            if (chatOn) {
                addView(actionRow("person", "Your profile", "Your name and photo for paired devices.") { ChatProfileUi.show(this@MainActivity) }, lp(top = 8))
                addView(switchRow("Copy clipboard items automatically", "Off: a notification with a Copy button appears and your clipboard is never changed by itself.", ClipInbox.auto(this@MainActivity)) { v -> ClipInbox.setAuto(this@MainActivity, v) }, lp(top = 8))
                addView(actionRow("devices", "Pair devices", "Add a Windows laptop, a phone or a tablet.") { chat.show() }, lp(top = 8))
            }
        })
        // Notifications
        add(6, settingsGroup("Notifications", "What Move It tells you while it works.") {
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
        add(5, settingsGroup("Privacy and security", "Encryption, texts and history.") {
            addView(label("Phone to Phone and PC to Phone are encrypted. Both screens show a 4-digit code: if the codes differ, stop.\nPhone to PC: file contents are encrypted when the laptop also has the latest Move It (the app tells you when it is not). File names and the pairing code are still visible on the local network.\nShare with a link: the public link goes through localhost.run (a relay run by someone else) and only while you share.", 12f, GREY, false), lp(top = 8))
            addView(actionRow("info", "Privacy Policy", "") { try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://aryangupta-builds.github.io/Move-it/privacy.html"))) } catch (e: Exception) { say("No browser found on this ${deviceWord}.") } }, lp(top = 8))
            addView(actionRow("trash", "Clear transfer history (" + TransferHistory.list(this@MainActivity).size + ")", "") {
                showSheet("Clear history?", "The list of past transfers on this ${deviceWord} is deleted. Received files are not touched.",
                    listOf(Triple("Clear", true, { TransferHistory.clear(this@MainActivity); showSettings() }), Triple("Keep", false, { })), danger = true)
            }, lp(top = 8))
        })
        // About
        add(8, settingsGroup("About", "") {
            val row = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
            row.addView(logoMark(40), LinearLayout.LayoutParams(dp(40), dp(40)).also { it.marginEnd = dp(12) })
            val col = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.VERTICAL }
            col.addView(label("Move It", 15f, WHITE, true)); col.addView(label("Version " + Theme.VERSION + " (pre-release)", 12f, GREY, false))
            row.addView(col)
            addView(row, lp(top = 8))
            addView(label("Your files go straight between your own devices over your local network. No cloud and no account. Share with a link is the one exception.", 12f, GREY, false), lp(top = 12))
        })
        add(7, settingsGroup("Updates", "New versions of Move It.") {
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

    // Phase B7: the ten Settings categories (General, Appearance, Transfers, Backup, Sharing, Chat, Privacy and security, Notifications, Updates, About)
    private val settingsNames = listOf("General", "Appearance", "Transfers", "Backup", "Chat", "Privacy and security", "Notifications", "Updates", "About MOVE IT")
    private val settingsSubs = listOf("The name other devices see", "System, light or dark", "Speed, background, saved files", "Copies to a drive or folder", "Private messages and files", "Encryption, policy and history", "Progress and finished alerts", "Check for a new version", "Version and how Move It works")
    private val settingsIcons = listOf("sliders", "sun", "transfers", "folder", "chat", "shield", "bell", "up", "info")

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
                val row = child as? LinearLayout ?: continue
                val isSwitch = row.childCount == 2 && row.getChildAt(1) is WinSwitch
                val isAction = row.childCount == 3 && row.getChildAt(0) is GlyphIcon
                if (isSwitch || isAction) texts.forEachIndexed { n, t -> t.textSize = ts(if (n == 0) 16f else 13f) }
                if (isSwitch) row.addView(GlyphIcon(this, icons[cat]).apply { tint = Theme.acc }, 0, lp(20, 20, end = 12))
            }
        }
        val search = field(s, "Search settings", InputType.TYPE_CLASS_TEXT)
        search.addTextChangedListener(object : android.text.TextWatcher {
            override fun afterTextChanged(e: android.text.Editable?) {
                val q = e?.toString()?.trim() ?: ""
                body.visibility = if (q.isEmpty()) View.VISIBLE else View.GONE
                results.visibility = if (q.isEmpty()) View.GONE else View.VISIBLE
                results.removeAllViews()
                if (q.isEmpty()) return
                val hits = index.filter { it.third.contains(q, true) || names[it.first].contains(q, true) }
                if (hits.isEmpty()) results.addView(label("No setting matches. Try another word.", 13f, Theme.grey))
                for (h in hits) results.addView(actionRow(icons[h.first], h.second, names[h.first]) { settingsSel = h.first; showSettings() }, lp(bottom = 8))
            }
            override fun beforeTextChanged(c: CharSequence?, a: Int, b: Int, d: Int) {}
            override fun onTextChanged(c: CharSequence?, a: Int, b: Int, d: Int) {}
        })
        s.addView(results, lp(top = 12))
        s.addView(body, lp(top = 12))
        val menu = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        for (n in names.indices) {
            val sel = wide && n == settingsSel
            val row = LinearLayout(this).apply {
                gravity = Gravity.CENTER_VERTICAL; minimumHeight = dp(64); setPadding(dp(14), dp(10), dp(14), dp(10))
                background = box(if (sel) Theme.field else Theme.card, 12, 0)
                isSelected = sel
                setOnClickListener { settingsSel = n; showSettings() }
            }
            val tile = FrameLayout(this).apply { background = box(if (sel) Theme.acc else Theme.field, 10, 0) }
            tile.addView(GlyphIcon(this, icons[n]).apply { tint = if (sel) Color.WHITE else Theme.acc }, FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER))
            row.addView(tile, lp(40, 40, end = 14))
            val col = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
            col.addView(label(names[n], 16f, Theme.ink, sel))
            col.addView(label(settingsSubs[n], 12f, Theme.grey))
            row.addView(col, LinearLayout.LayoutParams(0, -2, 1f))
            if (!wide) row.addView(label("\u203A", 22f, Theme.grey))
            menu.addView(row, lp(bottom = 6))
        }
        val detail = MaxWidthLinear(this, dp(720)).apply { orientation = LinearLayout.VERTICAL }
        if (settingsSel >= 0) detail.addView(label(names[settingsSel].uppercase(), 12f, Theme.grey, true).apply { if (Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true }, lp(bottom = 8))
        for ((cat, card) in cards) if (cat == settingsSel) detail.addView(card, lp(bottom = 12))
        if (wide) {
            val two = LinearLayout(this)
            two.addView(menu, LinearLayout.LayoutParams(dp(260), -2))
            val holder = android.widget.FrameLayout(this)
            holder.addView(detail, android.widget.FrameLayout.LayoutParams(-1, -2, Gravity.CENTER_HORIZONTAL))
            two.addView(holder, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(24) })
            body.addView(two, lp())
        } else if (settingsSel < 0) body.addView(menu, lp())
        else {
            body.addView(ghostButton("All settings") { settingsSel = -1; showSettings() }, lp(bottom = 12))
            body.addView(detail, lp())
        }
    }

    /** store build: tells the person, once and clearly, that this feature is in the sideloaded full version */
    internal fun showFullBuildOnly(feature: String) {
        showSheet("Full version only", Distribution.storeNote(feature),
            listOf(Triple("Get the full version", true, { openReleases() }), Triple("Close", false, { })))
    }

    internal fun openReleases() {
        try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://github.com/Aryangupta-builds/Move-it/releases"))) } catch (e: Exception) { }
    }

    /** the text messages as an SMS Backup & Restore XML file: bytes + how many messages. Needs READ_SMS. */
    internal fun buildSmsXml(): Pair<ByteArray, Int> {
        var count = 0
        fun esc(s: String?): String {
            val sb = StringBuilder()
            for (ch in s ?: "") {
                when {
                    ch == '&' -> sb.append("&amp;")
                    ch == '<' -> sb.append("&lt;")
                    ch == '>' -> sb.append("&gt;")
                    ch == '"' -> sb.append("&quot;")
                    ch.code < 32 && ch != '\n' && ch != '\r' && ch != '\t' -> { }
                    else -> sb.append(ch)
                }
            }
            return sb.toString()
        }
        val rows = StringBuilder()
        contentResolver.query(Uri.parse("content://sms"), arrayOf("address", "body", "date", "type", "read"), null, null, "date ASC")?.use { c ->
            while (c.moveToNext()) {
                count++
                rows.append("  <sms protocol=\"0\" address=\"").append(esc(c.getString(0))).append("\" date=\"").append(c.getLong(2)).append("\" type=\"").append(c.getInt(3))
                    .append("\" read=\"").append(c.getInt(4)).append("\" body=\"").append(esc(c.getString(1))).append("\" />\n")
            }
        }
        val bytes = ("<?xml version='1.0' encoding='UTF-8' standalone='yes' ?>\n<smses count=\"" + count + "\">\n" + rows + "</smses>\n").toByteArray(Charsets.UTF_8)
        return Pair(bytes, count)
    }

    internal fun smsRestoreFrom(u: Uri) { smsFile = u; smsAskDefault() }

    /** Settings > "Save a copy of text messages": writes Downloads/MOVE IT/MOVE IT messages.xml (SMS Backup & Restore XML format). Nothing is sent. The file can then be sent like any file. */
    private fun saveSmsCopy() {
        if (!has(Manifest.permission.READ_SMS)) { requestPermissions(arrayOf(Manifest.permission.READ_SMS), 11); return }
        android.widget.Toast.makeText(this, "Saving a copy of your text messages…", android.widget.Toast.LENGTH_SHORT).show()
        Thread {
            var count = 0; var err = ""
            try {
                val (bytes, n) = buildSmsXml(); count = n
                if (Build.VERSION.SDK_INT >= 29) {
                    val cv = android.content.ContentValues()
                    cv.put(MediaStore.MediaColumns.DISPLAY_NAME, "MOVE IT messages.xml"); cv.put(MediaStore.MediaColumns.MIME_TYPE, "text/xml")
                    cv.put(MediaStore.MediaColumns.RELATIVE_PATH, "Download/MOVE IT")
                    val u = contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv) ?: throw java.io.IOException("Could not create the file in Downloads.")
                    contentResolver.openOutputStream(u)?.use { it.write(bytes) } ?: throw java.io.IOException("Could not write the file.")
                } else {
                    val d = java.io.File(getExternalFilesDir(null) ?: filesDir, "MOVE IT"); d.mkdirs()
                    java.io.File(d, "MOVE IT messages.xml").writeBytes(bytes)
                }
            } catch (e: Exception) { err = e.message ?: "unknown error" }
            ui.post {
                android.widget.Toast.makeText(this, if (err.isEmpty()) "Saved $count message(s) in Downloads/MOVE IT as \"MOVE IT messages.xml\"." else "Could not save the messages: $err", android.widget.Toast.LENGTH_LONG).show()
            }
        }.start()
    }

    // ---------------- text messages: put back ----------------
    private var smsFile: Uri? = null
    private var smsPrev: String? = null

    private fun smsRestoreStart() {
        ChatSheet.Builder(this).setTitle("Put text messages back")
            .setMessage("1. Choose the messages file (\"MOVE IT messages.xml\" or an SMS Backup & Restore XML file).\n2. Android asks to make Move It your default SMS app. Allow it, only for this.\n3. The messages are added (ones already on the phone are skipped).\n4. Set your normal SMS app as the default again.\n\nPicture messages (MMS) are not restored. Nothing is sent anywhere.")
            .setPositiveButton("Choose file") { _, _ ->
                try {
                    val i = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*" }
                    startActivityForResult(i, 31)
                } catch (e: Exception) { android.widget.Toast.makeText(this, "No file picker found on this ${deviceWord}.", android.widget.Toast.LENGTH_LONG).show() }
            }.setNegativeButton("Cancel", null).show()
    }

    private fun smsAskDefault() {
        smsPrev = SmsRestore.currentDefault(this)
        if (SmsRestore.isDefault(this)) { smsAfterRole(); return }
        try {
            if (Build.VERSION.SDK_INT >= 29) {
                val rm = getSystemService(android.app.role.RoleManager::class.java)
                if (rm == null || !rm.isRoleAvailable(android.app.role.RoleManager.ROLE_SMS)) { smsNoRole(); return }
                startActivityForResult(rm.createRequestRoleIntent(android.app.role.RoleManager.ROLE_SMS), 32)
            } else {
                val i = Intent(android.provider.Telephony.Sms.Intents.ACTION_CHANGE_DEFAULT)
                i.putExtra(android.provider.Telephony.Sms.Intents.EXTRA_PACKAGE_NAME, packageName)
                startActivityForResult(i, 32)
            }
        } catch (e: Exception) { smsNoRole() }
    }

    private fun smsNoRole() {
        android.widget.Toast.makeText(this, "This ${deviceWord} does not let Move It become the SMS app, so the messages cannot be put back here.", android.widget.Toast.LENGTH_LONG).show()
    }

    private fun smsAfterRole() {
        val f = smsFile
        if (f == null || !SmsRestore.isDefault(this)) {
            android.widget.Toast.makeText(this, "Not done: Move It was not made the default SMS app. Nothing was changed.", android.widget.Toast.LENGTH_LONG).show(); return
        }
        val dlg = ChatSheet.Builder(this).setTitle("Putting messages back…").setMessage("0 messages checked").setCancelable(false).show()
        Thread {
            val r = SmsRestore.run(this, f) { n -> ui.post { try { dlg.setMessage("$n messages checked") } catch (e: Exception) { } } }
            ui.post {
                try { dlg.dismiss() } catch (e: Exception) { }
                val t = if (r.error.isEmpty()) "${r.added} added, ${r.skipped} were already there" + (if (r.failed > 0) ", ${r.failed} could not be added" else "") + "."
                        else "Stopped: ${r.error}\n${r.added} added before that."
                ChatSheet.Builder(this).setTitle(if (r.error.isEmpty()) "Done" else "Problem").setMessage(t + "\n\nNow set your normal SMS app as the default again, or you will not get your messages there.")
                    .setPositiveButton("Open default apps") { _, _ -> smsGiveBack() }.setCancelable(false).show()
            }
        }.start()
    }

    private fun smsGiveBack() {
        try {
            val prev = smsPrev
            if (Build.VERSION.SDK_INT < 29 && prev != null && prev != packageName) {
                val i = Intent(android.provider.Telephony.Sms.Intents.ACTION_CHANGE_DEFAULT)
                i.putExtra(android.provider.Telephony.Sms.Intents.EXTRA_PACKAGE_NAME, prev)
                startActivity(i)
            } else startActivity(Intent(Settings.ACTION_MANAGE_DEFAULT_APPS_SETTINGS))
        } catch (e: Exception) {
            try { startActivity(Intent(Settings.ACTION_SETTINGS)) } catch (x: Exception) { }
        }
    }

    private var devState: TextView? = null
    private fun devOn(): Boolean = try { Settings.Global.getInt(contentResolver, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, 0) == 1 } catch (e: Exception) { false }
    private fun adbOn(): Boolean = try { Settings.Global.getInt(contentResolver, Settings.Global.ADB_ENABLED, 0) == 1 } catch (e: Exception) { false }
    // live status line of the USB cable guide: tells at once which step is still missing
    private fun refreshDevState() {
        val t = devState ?: return
        val d = devOn(); val a = adbOn()
        t.text = "Developer options: " + (if (d) "ON" else "OFF - do step 2") + "   \u2022   USB debugging: " + (if (a) "ON" else if (d) "OFF - do step 3" else "OFF")
        t.setTextColor(if (d && a) GREEN else AMBER)
    }
    private fun openAboutPhone() {
        try { startActivity(Intent(Settings.ACTION_DEVICE_INFO_SETTINGS)) }
        catch (e: Exception) { say("Open the phone's Settings > About phone and tap Build number 7 times.") }
    }
    private fun openDevSettings() {
        // while Developer options are still off, Android only shows "Turn on Developer options first" and opens nothing: show the About phone page instead
        if (!devOn()) { say("Developer options are off. Tap Build number 7 times on this page."); openAboutPhone(); return }
        try { startActivity(Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)) }
        catch (e: Exception) {
            try { startActivity(Intent(Settings.ACTION_DEVICE_INFO_SETTINGS)) }
            catch (x: Exception) { say("Open the phone's Settings > About phone and tap Build number 7 times.") }
        }
    }

    override fun onConfigurationChanged(n: Configuration) {
        super.onConfigurationChanged(n); applyWide(); homeV?.requestLayout()
        if (transV?.visibility == View.VISIBLE) showTransfers()   // card row: side by side when wide, stacked otherwise
        if (setV?.visibility == View.VISIBLE && (tablet && n.screenWidthDp >= 720) != colWide) showSettings()   // Phase B9: a turned tablet switches between the category list and the two panes
        redrawIfThemeChanged()
    }

    // the phone switched between light and dark: build the screen again (not while a migration is on screen)
    private fun redrawIfThemeChanged() {
        if (Theme.want(this) != Theme.dark && !running && overlayScreen.visibility != View.VISIBLE && p2pV?.visibility != View.VISIBLE) recreate()
    }

    // ---------------- wireless or cable ----------------
    private fun setMode(c: Boolean) {
        cable = c
        styleMode(wifiBtn, !c); styleMode(cableBtn, c)
        if (::modeChip.isInitialized) modeChip.text = (if (c) "USB cable" else "Wireless") + "  •  Change"
        tetherBtn.visibility = if (c) View.VISIBLE else View.GONE
        hotBtn.visibility = if (c) View.GONE else View.VISIBLE
        linkHint.text = if (c) "1. Connect this ${deviceWord} to the laptop with a USB data cable.\n2. Turn on USB tethering.\n3. On the laptop choose Cable, then scan its QR code."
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
        btn.setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(btn === cableBtn, if (!selected) GREY else if (btn === cableBtn) 0xFF3DDC84.toInt() else 0xFF0078D4.toInt()), null, null)
        btn.background = ripple(GradientDrawable().apply { cornerRadius = dp(Theme.R_BIG).toFloat(); setColor(if (selected) (Theme.acc and 0x00FFFFFF) or 0x1A000000 else CARD); setStroke(dp(if (selected) 2 else 1), if (selected) ACC else LINE) })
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
        // exact shapes of the Windows logos (LinkChoiceUi.LinkLogo, 24 x 24 grid); the colour is the Windows colour when selected, grey when not
        if (usb) {
            line.strokeWidth = 1.8f
            g.drawPath(Path().apply { moveTo(8.5f, 8f); lineTo(8.5f, 2f); lineTo(15.5f, 2f); lineTo(15.5f, 8f) }, line)
            val black = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.BLACK; style = Paint.Style.FILL }
            g.drawRect(10f, 4f, 11.4f, 5.8f, black); g.drawRect(12.6f, 4f, 14f, 5.8f, black)
            g.drawPath(Path().apply { moveTo(6f, 8f); lineTo(18f, 8f); lineTo(18f, 13f); quadTo(18f, 16f, 15f, 16f); lineTo(9f, 16f); quadTo(6f, 16f, 6f, 13f); close() }, fill)
            line.strokeWidth = 2.2f
            g.drawPath(Path().apply { moveTo(12f, 16f); lineTo(12f, 18f); cubicTo(12f, 22.5f, 19f, 22.5f, 21f, 20f) }, line)
        } else {
            // "M x1,y A r,r 0 0 1 x2,y": small arc, clockwise over the top, centre below the chord
            fun arc(x1: Float, x2: Float, y: Float, r: Float) {
                val half = (x2 - x1) / 2f; val cx = (x1 + x2) / 2f
                val cy = y + Math.sqrt((r * r - half * half).toDouble()).toFloat()
                val a1 = Math.toDegrees(Math.atan2((y - cy).toDouble(), (x1 - cx).toDouble())).toFloat().let { if (it < 0f) it + 360f else it }
                val a2 = Math.toDegrees(Math.atan2((y - cy).toDouble(), (x2 - cx).toDouble())).toFloat().let { if (it < 0f) it + 360f else it }
                g.drawArc(cx - r, cy - r, cx + r, cy + r, a1, a2 - a1, false, line)
            }
            arc(2.5f, 21.5f, 10f, 13.5f); arc(5.6f, 18.4f, 13.1f, 9f); arc(8.8f, 15.2f, 16.3f, 4.5f)
            g.drawCircle(12f, 19.5f, 1.8f, fill)
        }
        return BitmapDrawable(resources, bmp)
    }

    // what kind of Wi-Fi the phone is on (a 2.4 GHz network is the usual reason for a slow transfer)
    // networkId is -1 without the location permission even when Wi-Fi is connected, so ask ConnectivityManager
    @Suppress("DEPRECATION")
    private fun onWifiNetwork(): Boolean {
        val cm = getSystemService(android.content.Context.CONNECTIVITY_SERVICE) as android.net.ConnectivityManager
        return cm.allNetworks.any { cm.getNetworkCapabilities(it)?.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI) == true }
    }

    private fun wifiInfo(): String = try {
        val wm = applicationContext.getSystemService(android.content.Context.WIFI_SERVICE) as WifiManager
        @Suppress("DEPRECATION") val i = wm.connectionInfo
        if (hotRes != null) "This phone's own hotspot is on: the laptop must join it."
        else if (!onWifiNetwork()) "This ${deviceWord} is not on Wi-Fi. Join the laptop's network, use the cable, or use the phone hotspot (button below)."
        else {
            val band = if (i.frequency >= 5900) "6 GHz" else if (i.frequency >= 4900) "5 GHz" else "2.4 GHz"
            "Wi-Fi: $band, link speed ${i.linkSpeed} Mbps" + (if (i.frequency in 1..3000) ". Slow band: for big files join the 5 GHz network, or use the cable or the hotspot." else "")
        }
    } catch (e: Exception) { "" }

    override fun onStart() { super.onStart(); ChatLock.back(this, ChatEngine.inPages) }
    override fun onStop() { if (!isChangingConfigurations) ChatLock.left(); super.onStop() }
    override fun onResume() { super.onResume(); refreshDevState(); startNearby(); startFindResponder(); startPresence(); SendDiscoverUi.current?.resume(); ui.postDelayed({ if (!running && !isFinishing) askNotifOnce() }, 1000); ui.postDelayed({ if (!running && !isFinishing) askBatteryOnce() }, 12000); try { qrView?.resume() } catch (e: Throwable) { }; redrawIfThemeChanged(); if (!cable && !running) setMode(false); if (::p2p.isInitialized) p2p.refreshPerms(); try { backup.onResume() } catch (e: Exception) { } }
    override fun onPause() { nearOn = false; findOn = false; P2pPresence.stop(); SendDiscoverUi.current?.pause(); try { qrView?.pause() } catch (e: Throwable) { }; super.onPause() }   // refreshes the Wi-Fi line when the user comes back from Settings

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
                override fun onFailed(reason: Int) { ui.post { say("This ${deviceWord} could not start the hotspot by itself (code $reason). Turn it on by hand."); showHotspotHelp() } }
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
        ChatSheet.Builder(this).setTitle("Hotspot is on")
            .setMessage("1. On the laptop, join this Wi-Fi:\n\nName:  $ssid\nPassword:  $pass\n\n2. On the laptop open Move It, choose Wireless. Its QR code now carries the hotspot address.\n3. Come back here and tap Scan QR Code.\n\nNo router and no mobile data needed. This hotspot has no internet, only the transfer.")
            .setPositiveButton("Close", null)
            .setNegativeButton("Turn hotspot off") { _, _ -> try { hotRes?.close() } catch (e: Exception) { }; hotRes = null; say("Hotspot is off.") }
            .show()
    }

    override fun onDestroy() { SendSelectUi.current = null; cancelPair(); SendPairUi.current = null; SendDiscoverUi.current?.pause(); SendDiscoverUi.current = null; if (isFinishing) ChatMode.closed(this); ChatLock.gone(); try { BackupRun.detach() } catch (e: Exception) { }; try { P2pDirect.leave(this) } catch (e: Exception) { }; try { hotRes?.close() } catch (e: Exception) { }; if (::p2p.isInitialized) p2p.stopAll(); try { shareLink.stopAll() } catch (e: Exception) { }; super.onDestroy() }

    private fun showHotspotHelp() {
        ChatSheet.Builder(this).setTitle("Use this phone's hotspot")
            .setMessage("No router needed, and no mobile data is used for the transfer itself.\n\n1. Turn on this phone's Mobile hotspot (5 GHz band if the phone offers it).\n2. Connect the laptop to the hotspot's Wi-Fi name.\n3. On the laptop open Move It: its QR code now carries the hotspot address. Scan it here.\n\nTip: set the laptop's hotspot connection to \"metered\" so Windows does not update in the background.")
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
            val advice = (if (best in 1..10239) "Link is under 10 MB/s. For top speed use the 5 GHz Wi-Fi or this phone's hotspot." else "") + wifiHint().let { if (it.isEmpty()) "" else (if (best in 1..10239) "\n" else "") + it }
            val live = if (best > 0) "Speed test: up to ${mb(best)} (${if (tunedParts <= 1) "1 connection" else "$tunedParts connections"} work best)." + (if (advice.isEmpty()) "" else "\n$advice") else ""
            if (live.isNotEmpty()) ui.post { if (connected && !uploading && status.text.startsWith("Connected")) status.text = status.text.toString().substringBefore("\nSpeed test:") + "\n" + live }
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
            bv.setStatusText(qrPrompt)
            val square = (minOf(resources.displayMetrics.widthPixels, resources.displayMetrics.heightPixels) * 0.62f).toInt()
            bv.barcodeView.framingRectSize = com.journeyapps.barcodescanner.Size(square, square)   // QR codes are square, so is the frame
            bv.barcodeView.decoderFactory = DefaultDecoderFactory(listOf(BarcodeFormat.QR_CODE))
            val layer = FrameLayout(this).apply { setBackgroundColor(Color.BLACK); isClickable = true }
            layer.addView(bv, FrameLayout.LayoutParams(-1, -1))
            layer.addView(ghostButton("Cancel") { closeQr() }, FrameLayout.LayoutParams(-1, -2).also { it.gravity = Gravity.BOTTOM; it.setMargins(dp(24), 0, dp(24), dp(40)) })
            content.addView(layer, FrameLayout.LayoutParams(-1, -1))
            qrView = bv; qrLayer = layer
            bv.decodeSingle(object : BarcodeCallback {
                override fun barcodeResult(result: BarcodeResult) { val t = result.text; ui.post { closeQr(); val cb = qrCallback; if (cb != null) cb(t) else onQrText(t) } }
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
        if (u.host.isNullOrBlank()) { say("That QR code is not from Move It."); return }
        val ssid = u.getQueryParameter("ssid"); val pass = u.getQueryParameter("pass")
        val h = u.host; val prt = if (u.port > 0) u.port.toString() else "50507"; val cd = u.getQueryParameter("c")
        if (!ssid.isNullOrBlank() && !pass.isNullOrBlank()) {
            // the laptop made its own Wi-Fi Direct network: join it first (the system asks once), then connect as usual
            say("Joining the laptop's Wi-Fi Direct network…")
            P2pDirect.join(this, ssid, pass) { ok, why -> if (ok) fill(h, prt, cd, true) else say(why, 0x55EF4444) }
            return
        }
        fill(h, prt, cd, true)
    }

    private fun connectHelp(onUsb: Boolean): String = when {
        !cable -> "Both devices need the same Wi-Fi and the right code."
        onUsb -> "Keep the laptop on the QR screen and allow Move It in Windows Firewall."
        usbLinks().isEmpty() -> "USB tethering seems to be off. Turn it on, then scan the QR code again."
        else -> "This address may not be on the USB cable. On the laptop choose Cable and scan the new QR code."
    }

    override fun onNewIntent(i: Intent) { super.onNewIntent(i); handleIntent(i) }

    private fun handleIntent(i: Intent?) {
        i?.getStringExtra("clip_copy")?.let { id ->   // the Copy button of a clipboard notification (Phase 5)
            i.removeExtra("clip_copy")
            android.widget.Toast.makeText(this, if (ClipInbox.copy(this, id)) "Copied" else "That clipboard item expired. Ask the other device to send it again.", android.widget.Toast.LENGTH_SHORT).show()
            return
        }
        if (i != null && (i.action == Intent.ACTION_SEND || i.action == Intent.ACTION_SEND_MULTIPLE)) { handleShare(i); return }
        val d = i?.data ?: return
        // a Local Chat invitation or code opened as a link (moveit://pair#1... / moveit://join#1...): it never pairs by itself, the pairing pages ask first
        if (d.scheme == "moveit" && (d.host == "pair" || d.host == "join") && !d.fragment.isNullOrEmpty()) { chat.openLink("moveit://" + d.host + "#" + d.fragment); return }
        if (d.scheme == "moveit" && d.host == "pair") fill(d.getQueryParameter("host"), d.getQueryParameter("port"), d.getQueryParameter("c"), true)
    }

    // ---------------- "Share > Move It" ----------------
    private fun handleShare(i: Intent) {
        if (i.getBooleanExtra("moveit_done", false) || (i.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) != 0) return
        i.putExtra("moveit_done", true)   // a re-created screen must not ask again
        if (running || p2p.busy) { android.widget.Toast.makeText(this, "A transfer is running. Share again after it finishes.", android.widget.Toast.LENGTH_LONG).show(); return }
        val uris = ArrayList<Uri>()
        try {
            @Suppress("DEPRECATION")
            if (i.action == Intent.ACTION_SEND_MULTIPLE) i.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)?.let { uris.addAll(it) }
            else i.getParcelableExtra<Uri>(Intent.EXTRA_STREAM)?.let { uris.add(it) }
        } catch (e: Exception) { }
        // only content:// from other apps: a file:// or our own provider could point at MOVE IT's private data
        uris.retainAll { it.scheme == "content" && it.authority?.startsWith(packageName) == false && it.authority?.startsWith("com.moveit.companion") == false }
        if (uris.isEmpty()) i.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()?.takeIf { it.isNotBlank() }?.let { t ->
            try {
                val dir = java.io.File(cacheDir, "shared_text").apply { mkdirs() }
                dir.listFiles()?.forEach { it.delete() }
                uris.add(Uri.fromFile(java.io.File(dir, "text-" + System.currentTimeMillis() + ".txt").apply { writeText(t) }))
            } catch (e: Exception) { }
        }
        if (uris.isEmpty()) { android.widget.Toast.makeText(this, "Nothing that Move It can send was shared.", android.widget.Toast.LENGTH_LONG).show(); return }
        showSheet("Send ${uris.size} file(s)", "Which device receives them?", listOf(
            Triple("Android phone or tablet", true, { sharedForPc = null; p2p.sendShared(uris) }),
            Triple("Windows laptop", false, { sharedForPc = uris; chooseMode(false) }),
            Triple("Cancel", false, { })))
    }

    private fun fill(h: String?, p: String?, c: String?, go: Boolean) {
        if (stage != 2 && pairName == null) showStage(2)   // stay on the new pairing screen
        if (!h.isNullOrBlank()) hostEdit.setText(h)
        if (!p.isNullOrBlank()) portEdit.setText(p)
        if (!c.isNullOrBlank()) codeEdit.setText(c)
        if (go && host.isNotEmpty() && code.isNotEmpty()) connect()
    }

    @Deprecated("ZXing legacy result callback")
    override fun onActivityResult(rq: Int, rs: Int, data: Intent?) {
        if (rq == ShareLinkScreen.REQ_FILES || rq == ShareLinkScreen.REQ_TREE) { shareLink.onResult(rq, rs, data); return }
        if (rq == ChatFilePanel.REQ_PICK || rq == ChatFilePanel.REQ_SAVE || rq == ChatFilePanel.REQ_FOLDER || rq == ChatFilePanel.REQ_PICK_OV) { ChatFilePanel.onResult(this, rq, rs, data); return }
        if (rq == WebChatScreen.REQ_ATTACH || rq == WebChatScreen.REQ_SAVE) { webChat.onResult(rq, rs, data); return }
        if (rq == ChatProfileUi.REQ_PHOTO) { ChatProfileUi.onResult(this, rs, data); return }
        if (rq == ChatLock.REQ) { ChatLock.onResult(rs == RESULT_OK); return }
        if (rq == SendSelectUi.REQ_FILES || rq == SendSelectUi.REQ_TREE) { SendSelectUi.current?.onResult(rq, rs, data); return }
        if (rq == SaveFolder.REQ) { if (rs == RESULT_OK) data?.data?.let { SaveFolder.set(this, it); android.widget.Toast.makeText(this, "Received files go to " + SaveFolder.label(this), android.widget.Toast.LENGTH_LONG).show() }; return }
        if (rq == 21) { onFilesPicked(if (rs == RESULT_OK) data else null); return }
        if (rq == 31) { smsFile = if (rs == RESULT_OK) data?.data else null; if (smsFile != null) smsAskDefault(); return }
        if (rq == 32) { smsAfterRole(); return }
        if (rq == P2pScreen.REQ_PICK) { p2p.onPicked(rs, data); return }
        if (rq == P2pScreen.REQ_FOLDER) { p2p.onFolderPicked(rs, data); return }
        if (backup.onResult(rq, rs, data)) return
        val text = IntentIntegrator.parseActivityResult(rq, rs, data)?.contents
        if (text == null) { super.onActivityResult(rq, rs, data); return }
        onQrText(text)
    }

    // ---------------- small helpers ----------------
    internal fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()

    /** short fade and slide when a screen appears (the phone's "remove animations" setting switches it off by itself) */
    // a page eases in: fades up from 18 dp on the Windows decelerate curve (skipped when the phone has "remove animations" on)
    internal fun fadeIn(v: View) {
        if (reducedMotion(this)) { v.alpha = 1f; v.translationY = 0f; return }
        try { v.animate().cancel(); v.alpha = 0f; v.translationY = dp(18).toFloat(); v.animate().alpha(1f).translationY(0f).setDuration(360L).setInterpolator(Motion.decel).withLayer().start() } catch (e: Exception) { v.alpha = 1f; v.translationY = 0f }
    }
    private fun rounded(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }
    private fun dot(color: Int) = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(color) }
    private fun ripple(d: Drawable): Drawable = RippleDrawable(ColorStateList.valueOf(0x222563EB), d, null)
    private fun showScan(v: Boolean) { scanBtn.visibility = if (v) View.VISIBLE else View.GONE }
    private fun fx(m: Int, flow: Boolean) { aurora.mode = m; aurora.flow = flow; immersive.mode = m; immersive.flow = flow }

    // a section is a white rounded card with a thin border
    internal fun section() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(20), dp(20), dp(20))
        background = GradientDrawable().apply { cornerRadius = dp(Theme.R_CARD).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
        elevation = dp(2).toFloat()
    }

    // text field: light rounded box with a thin border that turns blue while you type
    internal fun field(parent: LinearLayout, hint: String, type: Int): EditText {
        fun bg(f: Boolean) = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(Theme.field); setStroke(dp(if (f) 2 else 1), if (f) ACC else LINE) }
        val e = EditText(this).apply {
            this.hint = hint; inputType = type; textSize = ts(16f); setTextColor(WHITE); setHintTextColor(Theme.hint)
            background = bg(false); setPadding(dp(16), dp(12), dp(16), dp(12)); maxLines = 1
        }
        e.setOnFocusChangeListener { _, focus -> e.background = bg(focus) }
        parent.addView(e, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
        return e
    }

    private fun Button.on(v: Boolean) { isEnabled = v; alpha = if (v) 1f else 0.4f }
    private fun baseButton(t: String, click: () -> Unit) = Button(this).apply {
        text = t; setTextColor(WHITE); isAllCaps = false; textSize = ts(15f); setTypeface(null, Typeface.BOLD); setPadding(dp(20), dp(12), dp(20), dp(12))
        stateListAnimator = null; elevation = 0f; minHeight = 0; minimumHeight = dp(44)   // touch target >= 44 dp
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) }; gravity = Gravity.CENTER; setOnClickListener { click() }
    }
    // Windows primary button: solid accent, radius 22, min height 44
    internal fun primaryButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(Theme.onAcc); minimumHeight = dp(44)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(Theme.R_PRIMARY).toFloat(); setColor(Theme.acc) })
    }
    // Windows normal button: field fill + thin line, radius 20, min height 40
    internal fun ghostButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(WHITE)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(Theme.R_BTN).toFloat(); setColor(Theme.field); setStroke(dp(1), LINE) })
    }
    internal fun dangerButton(t: String, click: () -> Unit) = baseButton(t, click).apply {
        setTextColor(Theme.err)
        background = ripple(GradientDrawable().apply { cornerRadius = dp(Theme.R_BTN).toFloat(); setColor(Theme.field); setStroke(dp(1), 0x88EF4444.toInt()) })
    }
    // the MOVE IT logo (same picture as the app icon)
    private fun logoMark(sizeDp: Int) = ImageView(this).apply { setImageResource(R.drawable.ic_launcher); scaleType = ImageView.ScaleType.FIT_CENTER; adjustViewBounds = true }
    /** moves the background rings to the middle of [v] and starts them outside it. Uses layout positions, so entry animations do not shift it. */
    private fun anchorRings(v: View) {
        val place = Runnable {
            var y = v.height / 2f; var p: View? = v
            while (p != null && p !== overlayScreen) { y += p.top - ((p.parent as? View)?.scrollY ?: 0); p = p.parent as? View }
            if (p != null && immersive.height > 0 && v.isAttachedToWindow) {
                immersive.focusY = (overlayScreen.top + y - immersive.top) / immersive.height
                immersive.startDp = v.width / 2f / resources.displayMetrics.density + 16f
                immersive.invalidate()
            }
        }
        v.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> v.post(place) }
        v.post(place)
    }
    private fun overlayLogo() { panel.addView(logoMark(56), LinearLayout.LayoutParams(dp(56), dp(56)).also { it.bottomMargin = dp(12); it.gravity = Gravity.CENTER_HORIZONTAL }) }
    /** laptops that are on this network right now: one tap connects, the laptop only has to press Allow. Refreshed while the screen is visible. */
    private fun laptopList(screen: View): View {
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        var drawn: String? = null
        val tick = object : Runnable {
            override fun run() {
                if (isDestroyed) return
                if (screen.isShown && !running) {
                    val now = SystemClock.elapsedRealtime()
                    val live = nearby.entries.filter { now - it.value.seen < 15000 }.sortedBy { it.value.name }
                    val key = live.joinToString { it.key + it.value.name }
                    if (key != drawn) {
                        drawn = key; box.removeAllViews()
                        if (live.isEmpty()) box.addView(label("Looking for laptops\u2026 Open Move It on the laptop, on the same Wi-Fi.", 13f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 8))
                        for (e in live) box.addView(optionCard("devices", Theme.TILE_BLUE, e.value.name, "Tap to connect") { nearbyTap(e.key, e.value) }, lp(top = 8))
                    }
                }
                ui.postDelayed(this, 1500)
            }
        }
        ui.post(tick)
        return box
    }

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

    internal fun fmtBytes(n: Long): String = when {
        n >= 1L shl 30 -> "%.2f GB".format(n / 1073741824.0)
        n >= 1L shl 20 -> "%.1f MB".format(n / 1048576.0)
        else -> "%d KB".format(n / 1024)
    }
    internal fun fmtTime(s: Long): String = if (s < 60) "${maxOf(1L, s)} s" else if (s < 3600) "${s / 60} min" else "${s / 3600} h ${(s % 3600) / 60} min"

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
    /** says what really went wrong instead of a bare technical text */
    private fun connectError(e: Exception): String {
        val m = e.message ?: ""
        return when {
            m.startsWith("HTTP 401") || m.startsWith("HTTP 403") -> "the pairing code was not accepted. Check the 6-digit code on the laptop screen."
            e is java.net.SocketTimeoutException -> "the laptop did not answer in time. Check that both devices are on the same Wi-Fi and that Move It is open on the laptop."
            e is java.net.ConnectException -> "nothing answered at this address. Check the address and the port."
            m.isEmpty() -> "unknown problem."
            else -> m + "."
        }
    }

    // Only the pairing code was typed: look for laptops that have MOVE IT open (same broadcast as the nearby list) and connect to the one found.
    private fun connectByCode() {
        say("Looking for the laptop…")
        startNearby()
        io.execute {
            var live: List<Map.Entry<String, Near>> = emptyList()
            val end = SystemClock.elapsedRealtime() + 6000
            while (SystemClock.elapsedRealtime() < end) {
                val now = SystemClock.elapsedRealtime()
                live = nearby.entries.filter { now - it.value.seen < 15000 }
                if (live.isNotEmpty()) break
                try { nap(300) } catch (e: InterruptedException) { break }
            }
            ui.post {
                when {
                    live.isEmpty() -> say("No laptop answered. Both must be on the same Wi-Fi with Move It open on the laptop. You can also type the laptop's address below.", 0x55EF4444)
                    live.size == 1 -> useFoundLaptop(live[0].key, live[0].value.port)
                    else -> {
                        val names = live.map { it.value.name + "  (" + it.key + ")" }.toTypedArray()
                        ChatSheet.Builder(this).setTitle("Which laptop?").setItems(names) { _, w -> useFoundLaptop(live[w].key, live[w].value.port) }.setNegativeButton("Cancel", null).show()
                    }
                }
            }
        }
    }

    private fun useFoundLaptop(ip: String, port: Int) { hostEdit.setText(ip); portEdit.setText(port.toString()); connect() }

    private fun connect() {
        if (host.isEmpty() && code.isNotEmpty()) { connectByCode(); return }   // only the code typed: the laptop is found on the network
        if (host.isEmpty() || code.isEmpty()) { say("Enter the 6-digit pairing code, or scan the QR code."); return }
        val onUsb = overUsb(host)
        val savedHost = host; val savedPort = portEdit.text.toString().toIntOrNull() ?: 50507
        if (onUsb) setMode(true)   // the QR code / address points at the cable
        say(if (cable) "Connecting over the cable…" else "Connecting…")
        io.execute {
            try {
                val kp = WebEnc.newPair()
                val hi = JSONObject(get("/hello", "&k=" + URLEncoder.encode(WebEnc.pubB64(kp), "UTF-8")))
                val name = hi.optString("name", "your laptop"); laptopName = name; filesOnly = false; linkResult = ""; linkLine = ""
                webEnc = try { if (hi.has("k") && hi.optString("sid").isNotEmpty()) WebEnc.finish(kp, hi.getString("k"), hi.getString("sid"), code) else null } catch (e: Exception) { null }
                val via = if (!cable) "" else if (onUsb) " over the USB cable" else ".\nCould not confirm that this goes over the USB cable"
                val lock = if (webEnc != null) "\nFile contents are encrypted." else "\nThis laptop has an older Move It: files are sent WITHOUT encryption. Update Move It on the laptop."
                connected = true; pairName = null; PairedLaptops.add(applicationContext, name, savedHost, savedPort); say("Connected to $name$via$lock", 0x5522C55E)
                if (pickMode || sharedForPc != null || selectedForPc != null) { ui.post { pickFiles() } } else ui.post { showScan(true); if (!running) beginScan() }   // scanning starts the moment the laptop answers: the laptop shows its scan animation too
            } catch (e: Exception) {
                connected = false; say("Could not connect: ${connectError(e)}\n${connectHelp(onUsb)}", 0x55EF4444)
                if (pairName != null) { val why = connectError(e).replaceFirstChar { it.uppercase() }; ui.post { showPairProblem(why) } }   // Phase B4
            }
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
            else {
                say("Camera permission is off. Allow Camera for Move It in the phone's Settings, or type the address and code.", 0x55EF4444)
                if (qrCallback != null) android.widget.Toast.makeText(this, "Camera permission is off. Type the address instead.", android.widget.Toast.LENGTH_LONG).show()
            }
            return
        }
        if (rq == 10) {
            if (res.isNotEmpty() && res[0] == PackageManager.PERMISSION_GRANTED) startOwnHotspot()
            else say("Permission is off. Allow it for Move It in Settings, or turn the hotspot on by hand.", 0x55EF4444)
            return
        }
        if (rq == 11) {
            if (res.isNotEmpty() && res[0] == PackageManager.PERMISSION_GRANTED) saveSmsCopy()
            else android.widget.Toast.makeText(this, "Messages permission is off. Allow it for Move It in the phone's Settings.", android.widget.Toast.LENGTH_LONG).show()
            return
        }
        if (rq == P2pScreen.REQ_PERM) { p2p.refreshPerms(); return }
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
            progress(4, 0f, if (Distribution.FULL) "Listing apps…" else "Skipping the app list…"); apps = if (Distribution.FULL) appList() else JSONArray()
            progress(5, 0f, "Checking accounts…"); accounts = accountList()
            progress(6, 0f, "Scan complete")
            report(100, "Scan complete", "choose")
            scanOk = true
        } catch (e: Exception) { ui.post { closeOverlay() }; say("Scan failed: ${e.message}", 0x55EF4444) }
        if (!scanOk) { running = false; keepRunning(false); return }
        nap(600)
        ui.post { showConnectedScreen() }   // phone: only "Connected to <laptop>"; the laptop shows what to move
        sendScanToLaptop()
    }

    // ---------------- overlay screens (transparent: the aurora shows through, nothing is boxed) ----------------
    private fun openOverlay() {
        wSub = null; tRing = null; tLink = null; tFile = null; tPrevName = null; tPrevSub = null; tCount = null; tBytes = null; tSpeed = null; tNote = null; sStep = null; sPct = null; scanShown = false
        panel.removeAllViews(); mainView.visibility = View.GONE; navBar?.visibility = View.GONE; aurora.visibility = View.GONE; immersive.visibility = View.VISIBLE; overlayScreen.visibility = View.VISIBLE
        immersive.focusY = 0.42f; immersive.startDp = 56f
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); fx(AuroraView.IDLE, false)
        val step = when (phase) { 1 -> 3; 2 -> 4; 3 -> if (doneKind == K_OK) 5 else 4; else -> 3 }
        if (!filesOnly) panel.addView(StepsView(this).also { it.step = step }, LinearLayout.LayoutParams(-1, dp(76)).also { it.bottomMargin = dp(14) })
    }
    private fun closeOverlay() {
        choosing = false; phase = 0; scanShown = false
        overlayScreen.visibility = View.GONE; immersive.visibility = View.GONE; aurora.visibility = View.GONE; mainView.visibility = View.VISIBLE; panel.removeAllViews(); updateNav(navSel)
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); fx(AuroraView.IDLE, false); showScan(connected)
    }
    private fun cLabel(t: String, size: Float, color: Int) = TextView(this).apply { text = t; textSize = ts(size); setTextColor(color); gravity = Gravity.CENTER; setPadding(0, dp(8), 0, dp(8)) }
    private fun heading(t: String, color: Int = WHITE) = cLabel(t, 28f, color).apply { setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL), Typeface.NORMAL) }
    private fun ring(m: Int): RingView = RingView(this).apply { mode = m }
    private fun ringSize() = dp(if (tablet) 230 else 190)
    private fun hairline() = View(this).apply { setBackgroundColor(LINE) }

    // scanning screen: phone / tablet picture with the scan line, the percent, particles flying in
    private fun showScanScreen(sub: String) {
        if (scanShown) return
        openOverlay(); scanShown = true; phase = 0
        fx(AuroraView.IDLE, true)
        panel.addView(heading("Scanning this device"))
        sStep = cLabel(sub, 14f, GREY).also { panel.addView(it) }
        panel.addView(ScanView(this), LinearLayout.LayoutParams(-1, dp(if (tablet) 380 else 320)))
        sPct = cLabel("0%", 34f, ACC).also { panel.addView(it); anchorRings(it) }
    }

    // keeps the laptop connection alive while the user decides
    private fun keepAlive() {
        if (choosing) return
        choosing = true; val gen = ++choiceGen
        Thread { while (choosing && gen == choiceGen && !isDestroyed) { try { get("/status") } catch (ignored: Exception) { }; nap(4000) } }.start()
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
            val scanBytes = body.toString().toByteArray(Charsets.UTF_8)
            val we = webEnc
            if (we != null) { val (cn, ck) = WebEnc.newConn(we); post("/android/scan", WebEnc.sealAll(ck, scanBytes), "X-Sid" to we.sid, "X-CN" to cn, "X-PlainLen" to scanBytes.size.toString()) }
            else post("/android/scan", scanBytes)
            say("Connected to $laptopName. Choose what to move on the laptop.", 0x5522C55E)
            Thread { linkTest() }.also { it.isDaemon = true }.start()   // speed test while the person chooses on the laptop
            waitForPlan()
        } catch (e: Exception) {
            say("Could not send: ${e.message}", 0x55EF4444)
            end(K_PROBLEM, "Could not reach the laptop", listOf("${e.message}", "Check the connection and the pairing code, then try again."))
        } finally {
            running = false; keepRunning(false); ui.post { window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
        }
    }

    // keeps the app and the CPU awake (foreground service) so the transfer continues with the screen off
    internal fun keepRunning(on: Boolean) {
        try {
            val i = Intent(this, TransferService::class.java)
            if (on) { if (Build.VERSION.SDK_INT >= 26) startForegroundService(i) else startService(i) } else stopService(i)
        } catch (e: Exception) { }
    }


    // after the scan: only the laptop's name. Everything else (what to move) is decided on the laptop.
    private fun showConnectedScreen() {
        phase = 1; openOverlay()
        overlayLogo()
        val mark = ring(RingView.DONE)
        panel.addView(mark, LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(20) })
        anchorRings(mark)
        panel.addView(heading("Connected to $laptopName", GREEN))
        wSub = cLabel("Scan finished. Choose what to move on the laptop.", 14f, GREY).also { panel.addView(it) }
        tLink = cLabel(if (linkLine.isEmpty()) "Testing the link…" else linkLine, 12f, GREY).also { panel.addView(it) }
        panel.addView(dangerButton(if (filesOnly) "Cancel transfer" else "Cancel migration") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(28) })
    }

    /** Source device, arrow, destination device, drawn as line icons on small tiles. Static on purpose: the real progress is the ring below. */
    internal fun routeRow(from: String, to: String, desc: String): View {
        fun tile(kind: String) = FrameLayout(this).apply {
            background = GradientDrawable().apply { setColor(Color.TRANSPARENT) }
            // "devices" = a Windows laptop (real Windows logo), "phone" = an Android phone / tablet (robot)
            if (kind == "devices" || kind == "phone") addView(BigLogoView(this@MainActivity, if (kind == "devices") "windows" else "android"), FrameLayout.LayoutParams(dp(34), dp(34), Gravity.CENTER))
            else addView(GlyphIcon(this@MainActivity, kind).apply { tint = ACC }, FrameLayout.LayoutParams(dp(28), dp(28), Gravity.CENTER))
        }
        return LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER
            contentDescription = desc
            addView(tile(from), LinearLayout.LayoutParams(dp(54), dp(54)))
            addView(GlyphIcon(this@MainActivity, "right").apply { tint = GREY }, LinearLayout.LayoutParams(dp(24), dp(24)).also { it.marginStart = dp(12); it.marginEnd = dp(12) })
            addView(tile(to), LinearLayout.LayoutParams(dp(54), dp(54)))
        }
    }

    // sending screen (like a phone-switch app): big ring, numbers, link test, one row per category with its own bar
    private fun showTransfer(catTotal: Map<String, Int>) {
        phase = 2; openOverlay(); fx(AuroraView.IDLE, true)
        panel.addView(heading(if (filesOnly) "Sending to $laptopName" else "Sending to the laptop"))
        panel.addView(routeRow("phone", "devices", "From this ${deviceWord} to the laptop"), LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) })
        // preview of the file that is being sent (like the amount in shot 2): it is part of this screen, so it turns to dust together with it when the transfer ends
        val pc = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16), dp(12), dp(16), dp(12))
            background = GradientDrawable().apply { setColor(Color.TRANSPARENT) }
        }
        pc.addView(TextView(this).apply { text = "FILE"; setTextColor(Color.WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; textSize = ts(11f); background = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(ACC) } },
            LinearLayout.LayoutParams(dp(46), dp(46)).also { it.marginEnd = dp(12) })
        val pm = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        tPrevName = TextView(this).apply { text = "Getting ready…"; textSize = ts(14f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD); maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE }
        tPrevSub = TextView(this).apply { text = "Starting"; textSize = ts(12f); setTextColor(GREY) }
        pm.addView(tPrevName); pm.addView(tPrevSub)
        pc.addView(pm, LinearLayout.LayoutParams(0, -2, 1f))
        panel.addView(pc, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12); it.bottomMargin = dp(8) })
        tRing = ring(RingView.PROGRESS).also { panel.addView(it, LinearLayout.LayoutParams(-1, dp(if (tablet) 150 else 120)).also { lp -> lp.topMargin = dp(8); lp.bottomMargin = dp(8) }) }
        tBytes = cLabel("", 15f, WHITE).also { panel.addView(it) }
        tSpeed = cLabel("", 14f, ACC).also { panel.addView(it) }
        tCount = cLabel("", 13f, GREY).also { panel.addView(it) }
        tFile = cLabel("Starting…", 12f, GREY).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE }.also { panel.addView(it) }
        tLink = cLabel(if (linkLine.isEmpty()) "Testing the link…" else linkLine, 12f, GREY).also { panel.addView(it) }
        if (filesOnly) { tCount?.visibility = View.GONE; tFile?.visibility = View.GONE; tLink?.visibility = View.GONE }   // the file card above already says it
        catRows.clear()
        if (catTotal.isNotEmpty() && !filesOnly) {
            val card = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL; setPadding(dp(16), dp(4), dp(16), dp(4))
                background = GradientDrawable().apply { setColor(Color.TRANSPARENT) }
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
            panel.addView(card, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(20) })
        }
        tNote = cLabel("", 14f, AMBER).also { panel.addView(it) }
        panel.addView(cLabel("The screen stays on while files are being sent.", 12f, GREY).apply { setPadding(0, dp(16), 0, dp(4)) })
        panel.addView(dangerButton(if (filesOnly) "Cancel transfer" else "Cancel migration") { confirmCancel() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(12) })
    }

    // finished screen: tick (all good) or cross (problems / cancelled)
    private fun showDone(kind: Int, title: String, lines: List<String>, details: String = "") {
        TransferHistory.add(applicationContext, if (kind == K_OK) "Completed" else if (kind == K_CANCEL) "Cancelled" else "Failed", title, laptopName, lines.take(4).joinToString("\n") + (if (details.isNotBlank()) "\n" + details else ""))
        if (kind == K_OK || kind == K_PROBLEM) TransferService.finished(applicationContext, title, lines.firstOrNull() ?: "")
        doneKind = kind; phase = 3; openOverlay()
        fx(if (kind == K_PROBLEM) AuroraView.BAD else AuroraView.IDLE, false)
        // completed: a plain green tick that draws itself (no particles); problems / cancelled keep the cross ring
        val mark: View = if (kind == K_OK) TickView(this, GREEN) else ring(RingView.ERROR)
        panel.addView(mark, LinearLayout.LayoutParams(ringSize(), ringSize()).also { it.bottomMargin = dp(20) })
        anchorRings(mark)
        panel.addView(heading(title, if (kind == K_OK) GREEN else if (kind == K_CANCEL) AMBER else RED))
        panel.addView(BigLogoView(this, "windows"), LinearLayout.LayoutParams(dp(64), dp(64)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = dp(16); it.bottomMargin = dp(8) })   // the laptop that received
        for (t in lines) panel.addView(cLabel(t, 14f, if (t == lines.first()) WHITE else GREY), LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) })
        panel.addView(primaryButton("Done") { closeOverlay() }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(24) })
        // speed check, link test and phone load are for people who want them: hidden until the small "Details" button is tapped
        if (details.isNotBlank()) {
            val dv = cLabel(details, 12f, GREY).apply { visibility = View.GONE }
            panel.addView(TextView(this).apply {
                text = "Details"; textSize = ts(13f); setTextColor(ACC); setTypeface(null, Typeface.BOLD); setPadding(dp(14), dp(10), dp(14), dp(10)); isClickable = true
                setOnClickListener { val on = dv.visibility != View.VISIBLE; dv.visibility = if (on) View.VISIBLE else View.GONE; text = if (on) "Hide details" else "Details" }
            }, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.END; it.topMargin = dp(12) })
            panel.addView(dv)
        }
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        popIn(panel)
    }

    private fun end(kind: Int, title: String, lines: List<String>, details: String = "") {
        ui.post { try { dissolveThenDone(kind, title, lines, details) } catch (e: Exception) { dusting = false; try { panel.alpha = 1f; panel.scaleX = 1f; panel.scaleY = 1f; panel.visibility = View.VISIBLE; showDone(kind, title, lines, details) } catch (x: Exception) { } } }
    }

    // motion from the 60fps shots: the sending screen turns to dust (completed: floats up like a sent amount, cancelled: sweeps away left to right),
    // then the result screen pops in. If anything is not possible (animations off, no memory) the result screen simply shows at once.
    private var dusting = false
    private fun dissolveThenDone(kind: Int, title: String, lines: List<String>, details: String) {
        val host = overlayScreen.parent as? FrameLayout
        val reduced = try { android.provider.Settings.Global.getFloat(contentResolver, android.provider.Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f } catch (e: Exception) { false }
        var started = false
        if (!dusting && phase == 2 && kind == K_CANCEL && host != null && overlayScreen.visibility == View.VISIBLE && !reduced) {
            dusting = true
            var fired = false
            val finish: () -> Unit = {
                if (!fired) {
                    fired = true; dusting = false; panel.visibility = View.VISIBLE
                    showDone(kind, title, lines, details)
                    if (kind == K_OK) sentChip(if (laptopName.isEmpty()) title else "$title · $laptopName")
                }
            }
            if (kind == K_CANCEL) {   // the card shrinks a little and fades out, then the result shows
                ui.postDelayed({ finish() }, 1500L)   // safety: the result always shows
                try {
                    panel.pivotX = panel.width / 2f; panel.pivotY = panel.height / 2f
                    panel.animate().scaleX(0.94f).scaleY(0.94f).alpha(0f).setDuration(320L).setInterpolator(Motion.accel).withLayer().withEndAction {
                        panel.scaleX = 1f; panel.scaleY = 1f; panel.alpha = 1f
                        finish()
                    }.start()
                    started = true
                } catch (e: Exception) { panel.scaleX = 1f; panel.scaleY = 1f; panel.alpha = 1f; started = false; dusting = false }
            } else {
                dusting = false
            }
        }
        if (!started) showDone(kind, title, lines, details)
    }

    // small pill at the top (like "Sent $23.00 · Platinum" in the shot): slides in, stays, fades out
    private fun sentChip(text: String) {
        val host = overlayScreen.parent as? FrameLayout ?: return
        val chip = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            addView(GlyphIcon(this@MainActivity, "check").apply { tint = Theme.ok }, LinearLayout.LayoutParams(dp(16), dp(16)).also { it.marginEnd = dp(8) })
            addView(TextView(this@MainActivity).apply { this.text = text; textSize = ts(13f); setTextColor(WHITE); maxLines = 1; ellipsize = TextUtils.TruncateAt.END })
            setPadding(dp(16), dp(10), dp(16), dp(10)); alpha = 0f
            background = GradientDrawable().apply { cornerRadius = dp(22).toFloat(); setColor(CARD); setStroke(dp(1), LINE) }
        }
        host.addView(chip, FrameLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.TOP or Gravity.CENTER_HORIZONTAL; it.topMargin = dp(56) })
        chip.translationY = -dp(22).toFloat(); chip.scaleX = 0.94f; chip.scaleY = 0.94f
        chip.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f).setDuration(420L).setInterpolator(Motion.decel).withLayer()
            .withEndAction { chip.animate().alpha(0f).translationY(-dp(10).toFloat()).setStartDelay(2200L).setDuration(300L).setInterpolator(Motion.accel).withEndAction { host.removeView(chip) }.start() }.start()
    }

    // the result screen grows in with a small spring overshoot (the card pop-in from the shot)
    private fun popIn(v: View) {
        try {
            v.pivotX = v.width / 2f; v.pivotY = dp(160).toFloat()
            v.alpha = 0f; v.scaleX = 0.94f; v.scaleY = 0.94f
            v.animate().alpha(1f).scaleX(1f).scaleY(1f).setDuration(460L).setInterpolator(Motion.settle).withLayer().start()
        } catch (e: Exception) { v.alpha = 1f; v.scaleX = 1f; v.scaleY = 1f }
    }

    private fun confirmCancel() {
        showSheet(if (filesOnly) "Cancel the transfer?" else "Cancel the migration?", "Files that already arrived stay on the laptop. Nothing on this ${deviceWord} is changed.",
            listOf(Triple(if (filesOnly) "Cancel transfer" else "Cancel migration", true, { cancelAll() }), Triple("Keep going", false, { })), danger = true)
    }

    @Deprecated("legacy back handling")
    override fun onBackPressed() {
        if (qrLayer != null) { closeQr(); return }
        if (overlayScreen.visibility != View.VISIBLE) {
            if (p2pV?.visibility == View.VISIBLE) { p2p.back(); return }
            if (pageV?.visibility == View.VISIBLE) { backAction(); return }
            if (homeV != null && homeV?.visibility != View.VISIBLE && !running) { backAction(); return }
            super.onBackPressed(); return
        }
        when {
            phase == 1 || phase == 2 -> confirmCancel()
            phase == 3 -> closeOverlay()
            choosing && !running -> { closeOverlay(); say("Selection closed. Tap Scan this ${deviceWord} again to start.") }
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
            nap(1500)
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
            nap(2000)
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
            val we = webEnc; val conn = if (we != null) WebEnc.newConn(we) else null
            h.append("Content-Length: ").append(if (we != null) WebEnc.cipherLen(len) else len).append("\r\n")
            if (we != null && conn != null) h.append("X-Sid: ").append(we.sid).append("\r\nX-CN: ").append(conn.first).append("\r\nX-PlainLen: ").append(len).append("\r\n")
            if (fileId.isNotEmpty()) h.append("X-FileId: ").append(fileId).append("\r\nX-FileSize: ").append(j.size).append("\r\nX-FileOffset: ").append(off).append("\r\n")
            h.append("X-Code: ").append(code).append("\r\nX-Batch: ").append(batch).append("\r\n")
            h.append("X-Name: ").append(URLEncoder.encode(j.name, "UTF-8").replace("+", "%20")).append("\r\n")
            h.append("X-Index: ").append(n).append("\r\nX-Count: ").append(count).append("\r\n")
            h.append("X-Offset: ").append(sent).append("\r\nX-BatchTotal: ").append(total).append("\r\nX-Cat: ").append(j.cat).append("\r\n")
            if (j.rel.isNotEmpty()) h.append("X-Rel: ").append(URLEncoder.encode(j.rel, "UTF-8").replace("+", "%20").replace("%2F", "/")).append("\r\n")
            h.append("Connection: close\r\n\r\n")
            val raw = s.getOutputStream()
            raw.write(h.toString().toByteArray(Charsets.US_ASCII))
            val out: java.io.OutputStream = if (conn != null) SecureOut(raw, conn.second) else raw   // from here on the body is encrypted (when the laptop supports it)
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
            val we = webEnc; val conn = if (we != null) WebEnc.newConn(we) else null
            val encHead = if (we != null && conn != null) "X-Sid: ${we.sid}\r\nX-CN: ${conn.first}\r\nX-PlainLen: $body\r\n" else ""
            val h = "POST /pack HTTP/1.1\r\nHost: $host:$port\r\nUser-Agent: ${ua.filter { it.code in 32..126 }}\r\nContent-Length: ${if (we != null) WebEnc.cipherLen(body) else body}\r\n" + encHead +
                "X-Code: $code\r\nX-Batch: $batch\r\nX-Cat: ${items[0].value.cat}\r\nX-Count: $count\r\nX-BatchTotal: $total\r\nConnection: close\r\n\r\n"
            val raw = java.io.BufferedOutputStream(s.getOutputStream(), 256 * 1024)
            raw.write(h.toByteArray(Charsets.US_ASCII))
            val out: java.io.OutputStream = if (conn != null) SecureOut(raw, conn.second) else raw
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
    internal fun boostWifi(on: Boolean) {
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

    // ---------------- laptop looks for this phone (Receive > Android on the laptop) ----------------
    @Volatile private var findOn = false
    @Volatile internal var lastFindAt = 0L   // Phase B5: when a laptop last asked "MOVEIT-FIND?" (the Receive screen shows that a laptop is searching for this phone)
    @Volatile private var findGen = 0
    private var lastCallAt = 0L

    // while the app is open: answers "MOVEIT-FIND?" from a laptop (UDP 50511) and reacts to "MOVEIT-CALL:<port>:<laptop name>" (the person tapped this phone on the laptop)
    private fun startFindResponder() {
        if (findOn) return
        findOn = true
        val myGen = ++findGen
        Thread {
            var fs: java.net.DatagramSocket? = null
            try {
                fs = java.net.DatagramSocket(null); fs.reuseAddress = true; fs.bind(InetSocketAddress(50511)); fs.soTimeout = 700
                val fbuf = ByteArray(512)
                while (findOn && myGen == findGen) {
                    try {
                        val fp = java.net.DatagramPacket(fbuf, fbuf.size); fs.receive(fp)
                        val fmsg = String(fp.data, 0, fp.length, Charsets.UTF_8)
                        if (fmsg == "MOVEIT-FIND?") {
                            lastFindAt = SystemClock.elapsedRealtime()
                            val fr = JSONObject().put("app", "moveit-phone").put("name", Build.MODEL ?: "Android phone").toString().toByteArray(Charsets.UTF_8)
                            fs.send(java.net.DatagramPacket(fr, fr.size, fp.address, fp.port))
                        } else if (fmsg.startsWith("MOVEIT-CALL:")) {
                            val fparts = fmsg.split(":", limit = 3)
                            val fport = fparts.getOrNull(1)?.toIntOrNull() ?: 50507
                            val fname = (fparts.getOrNull(2) ?: "").trim().ifEmpty { "Laptop" }
                            val fip = fp.address.hostAddress ?: ""
                            ui.post { onLaptopCall(fip, fport, fname) }
                        }
                    } catch (e: java.net.SocketTimeoutException) { }
                }
            } catch (e: Exception) { }
            finally { try { fs?.close() } catch (ignored: Exception) { }; if (myGen == findGen) findOn = false }
        }.also { it.isDaemon = true }.start()
    }

    // the laptop found this phone: ask what to do, then use the normal wake + pair flow (the laptop opens the matching page by itself)
    private fun onLaptopCall(ip: String, port: Int, name: String) {
        if (isFinishing) return
        if (running) { say("A transfer is running. Wait for it to finish."); return }
        val now = SystemClock.elapsedRealtime()
        if (now - lastCallAt < 4000) return   // one tap on the laptop = one question here
        lastCallAt = now
        val n = Near(name, port, false, now)
        showLaptopChoice(ip, n)
    }

    private var homeNear: LinearLayout? = null
    private fun drawNearby() { for (l in listOfNotNull(nearList, homeNear)) drawNearbyInto(l) }

    private fun drawNearbyInto(l: LinearLayout) {
        l.removeAllViews()
        val now = SystemClock.elapsedRealtime()
        val live = nearby.entries.filter { now - it.value.seen < 15000 }
        if (live.isEmpty()) {
            l.addView(TextView(this).apply { text = "Looking for laptops… Open Move It on the laptop and keep both on the same Wi-Fi."; textSize = ts(13f); setTextColor(GREY); setPadding(dp(4), dp(10), dp(4), 0) })
            return
        }
        for (e in live) {
            val ip = e.key; val n = e.value
            val t = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16), dp(14), dp(14), dp(14))
                background = ripple(GradientDrawable().apply { cornerRadius = dp(Theme.R_BTN).toFloat(); setColor(Theme.field); setStroke(dp(if (n.ready) 2 else 1), if (n.ready) ACC else LINE) })
                addView(BigLogoView(this@MainActivity, "windows").apply { alpha = if (n.ready) 1f else 0.45f }, LinearLayout.LayoutParams(dp(26), dp(26)).also { it.marginEnd = dp(14) })
                val col = LinearLayout(this@MainActivity).apply { orientation = LinearLayout.VERTICAL }
                col.addView(TextView(this@MainActivity).apply { text = n.name; textSize = ts(15f); setTextColor(WHITE); setTypeface(null, Typeface.BOLD) })
                col.addView(TextView(this@MainActivity).apply { text = if (n.ready) "Ready to receive  •  tap to send files" else "Open Receive on this laptop first"; textSize = ts(12f); setTextColor(GREY) })
                addView(col, LinearLayout.LayoutParams(0, -2, 1f))
                addView(GlyphIcon(this@MainActivity, "chevron").apply { tint = Theme.hint }, LinearLayout.LayoutParams(dp(14), dp(14)).also { it.marginStart = dp(8) })
                isClickable = true; setOnClickListener { nearbyTap(ip, n) }
            }
            l.addView(t, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) })
        }
    }

    // Tap a laptop in the list: the laptop shows "Allow / Deny", no QR code and no typing. Only if that fails (other network, no answer) the code is asked.
    private fun nearbyTap(ip: String, n: Near) {
        if (running) { say("A transfer is running. Wait for it to finish."); return }
        showLaptopChoice(ip, n)
    }

    // 1) if the laptop is not on its Receive page yet, wake it up (it opens the right page by itself)  2) ask it to Allow this phone  3) connect with the code it hands over
    // Phase B4: [pui] = the pairing screen (steps + problems). Without it (laptop calls this phone, Home list) the old status line and code page are used.
    // cancelPair() stops the waiting: the request is closed and a late answer is ignored.
    @Volatile private var pairGen = 0
    @Volatile private var pairConn: java.net.HttpURLConnection? = null
    private var pairIp = ""; private var pairName: String? = null; private var pairPort = 50507; private var pairReady = false

    internal fun cancelPair() { pairGen++; try { pairConn?.disconnect() } catch (e: Exception) { } }

    private fun autoPair(ip: String, n: Near, kind: String, pui: SendPairUi? = null) {
        val gen = ++pairGen
        if (pui == null) say(if (n.ready) "Waiting for ${n.name} to allow this ${deviceWord}\u2026" else "Waking up ${n.name}\u2026")
        io.execute {
            // always send the wake: a laptop that is still on the "complete migration" page switches to the files page
            try {
                val ds = java.net.DatagramSocket()
                try { val m = ("MOVEIT-WAKE:" + kind).toByteArray(Charsets.US_ASCII); ds.send(java.net.DatagramPacket(m, m.size, java.net.InetAddress.getByName(ip), 50509)) }
                finally { ds.close() }
                nap(400)
            } catch (ignored: Exception) { }
            if (pui != null) ui.post { if (gen == pairGen) pui.step(1) }
            var c: String? = null; var denied = false; var tries = 0; var quickNo = 0; var why = 0   // why: 1 = the laptop said no, 2 = no answer at all, 3 = answers stopped
            while (c == null && !denied && tries < 9 && gen == pairGen) {
                tries++
                val t0 = SystemClock.elapsedRealtime()
                try {
                    val u = java.net.URL("http://$ip:${n.port}/pair?n=" + URLEncoder.encode(Build.MODEL ?: "Android phone", "UTF-8").replace("+", "%20"))
                    val h = u.openConnection() as java.net.HttpURLConnection
                    pairConn = h
                    h.connectTimeout = 3000; h.readTimeout = 45000
                    val rc = h.responseCode
                    if (rc == 200) c = JSONObject(h.inputStream.bufferedReader().readText()).optString("code", "").ifEmpty { null }
                    // a "no" within 1.5 s is not the person tapping Deny (the laptop page was still changing): try a few more times
                    else if (rc == 403) { denied = SystemClock.elapsedRealtime() - t0 > 1500 || ++quickNo >= 3; if (denied) why = 1 }
                    h.disconnect()
                } catch (e: Exception) { if (SystemClock.elapsedRealtime() - t0 > 20000) { denied = true; why = 2 } }
                if (c == null && !denied && gen == pairGen) { try { nap(700) } catch (ignored: InterruptedException) { } }
            }
            if (gen != pairGen) return@execute   // cancelled: nothing more happens
            if (c == null && why == 0) why = 3
            ui.post {
                if (gen != pairGen) return@post
                if (c != null) { pui?.step(2); fill(ip, n.port.toString(), c, true) }
                else if (pui != null) {
                    when (why) {
                        1 -> pui.fail("Not allowed", "${n.name} did not allow this ${deviceWord}. Ask the person at the laptop to press Allow, then try again.", true)
                        2 -> pui.fail("Can't reach ${n.name}", "No answer. Check that both devices are on the same Wi-Fi and that Move It is open on the laptop.", true)
                        else -> pui.fail("No answer from ${n.name}", "The laptop did not respond in time. Open Receive on the laptop, then try again.", true)
                    }
                } else askCodeFallback(ip, n, kind)
            }
        }
    }

    /** Phase B4: the pairing screen for a Windows laptop chosen on the discovery screen */
    private fun showPairing(ip: String, name: String, port: Int, ready: Boolean) {
        pairIp = ip; pairName = name; pairPort = port; pairReady = ready
        showPage("Send", { cancelPair(); showSendDiscovery() }, wide = true) {
            titleV?.visibility = View.GONE
            val u = SendPairUi(this@MainActivity, this, name, onDevices = { cancelPair(); pairName = null; showSendDiscovery() },
                onRetry = { showPairing(ip, name, port, ready) }, onCode = { cancelPair(); sendToLaptopManual() })
            u.build()
            autoPair(ip, Near(name, port, ready, SystemClock.elapsedRealtime()), "files", u)
        }
    }

    /** Phase B4: the laptop answered the pairing but the connection itself failed: show it on the pairing screen with the way out */
    private fun showPairProblem(msg: String) {
        val name = pairName ?: return
        if (c2v.visibility != View.VISIBLE && pageV?.visibility != View.VISIBLE) return   // the person already left the pairing page
        showPage("Send", { pairName = null; showSendDiscovery() }, wide = true) {
            titleV?.visibility = View.GONE
            val u = SendPairUi(this@MainActivity, this, name, onDevices = { pairName = null; showSendDiscovery() },
                onRetry = { showPairing(pairIp, name, pairPort, pairReady) }, onCode = { sendToLaptopManual() })
            u.build(); u.fail("Could not connect", msg, true)
        }
    }

    // not allowed / no answer / other network: the old way, type the code that the laptop shows
    private fun askCodeFallback(ip: String, n: Near, kind: String) {
        if (overlayScreen.visibility == View.VISIBLE) return
        showPage("Connect to " + n.name, { showHome() }) {
            addView(label("The laptop did not allow it automatically. Tap Try again and press Allow on the laptop, or type the code shown on the laptop's Receive page.", 14f, GREY, false), lp(bottom = 8))
            val e = field(this, "Code shown on the laptop", InputType.TYPE_CLASS_TEXT)
            addView(primaryButton("Connect") { fill(ip, n.port.toString(), e.text.toString().replace(" ", "").trim(), true) }, lp(top = 8))
            addView(ghostButton("Try again") { val keep = sharedForPc; val keepSel = selectedForPc; showHome(); sharedForPc = keep; selectedForPc = keepSel; pickMode = kind == "files"; autoPair(ip, n, kind) }, lp(top = 8))
            addView(ghostButton("Back") { showHome() })
        }
    }

    // one page for both "this laptop found your phone" and a tap on a laptop in the list
    private fun showLaptopChoice(ip: String, n: Near) {
        if (overlayScreen.visibility == View.VISIBLE) return
        if (selectedForPc != null) { pickMode = true; showPairing(ip, n.name, n.port, n.ready); return }   // Phase B2: the files are already chosen, nothing more to ask. Phase B4: the pairing screen shows the steps.
        showPage(n.name, { showHome() }) {
            addView(label("This laptop found your phone. What do you want to do?", 14f, GREY, false), lp(bottom = 14))
            addView(optionCard("upload", Theme.TILE_BLUE, "Share some files", "Pick files and send them to this laptop.") { pickMode = true; autoPair(ip, n, "files") }, lp(bottom = 12))
            addView(optionCard("transfers", Theme.TILE_VIOLET, "Complete data migration", "Move photos, videos, contacts and more.") { pickMode = false; sharedForPc = null; autoPair(ip, n, "all") }, lp(bottom = 12))
            addView(ghostButton("Back") { showHome() })
        }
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
            ChatSheet.Builder(this).setTitle("Keep transfers running")
                .setMessage("Allow Move It to work in the background, so a long transfer does not stop when the screen turns off.")
                .setPositiveButton("Allow") { _, _ ->
                    try { startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName"))) }
                    catch (e: Exception) { try { startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (x: Exception) { } }
                }
                .setNegativeButton("Not now", null).show()
        } catch (e: Exception) { }
    }

    private fun pickFiles() {
        filesOnly = true
        selectedForPc?.let { sel ->   // Phase B2: chosen on the first Send screen: nothing is chosen twice, the list goes straight to the confirm step
            selectedForPc = null
            say("Connected to $laptopName. Sending the files you chose.", 0x5522C55E)
            val chosen = ArrayList<Job>()
            for (i in sel) if (i.size > 0) chosen.add(Job("", i.name, i.rel, i.size, i.uri, null))
            confirmPicked(chosen)
            return
        }
        say("Connected to $laptopName. Choose the files to send.", 0x5522C55E)
        sharedForPc?.let { sharedForPc = null; addAndConfirm(it); return }
        if (browsePick && Distribution.FULL) {
            p2p.browseForLaptop({ connected = false; showStage(0) }) { items ->
                showStage(2)
                val list = ArrayList<Job>()
                for (i in items) { val f = i.file; if (f != null && i.size > 0) list.add(Job("", i.name, "", i.size, Uri.fromFile(f), null)) }
                confirmPicked(list)
            }
            return
        }
        try {
            val i = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true) }
            startActivityForResult(i, 21)
        } catch (e: Exception) { say("No file picker found on this ${deviceWord}.", 0x55EF4444) }
    }

    private fun onFilesPicked(data: Intent?) {
        if (data == null) { say("No files chosen."); pickMode = false; connected = false; showStage(0); return }
        val uris = ArrayList<Uri>()
        val cd = data.clipData
        if (cd != null) { for (i in 0 until cd.itemCount) uris.add(cd.getItemAt(i).uri) } else { data.data?.let { uris.add(it) } }
        addAndConfirm(uris)
    }

    private fun addAndConfirm(uris: List<Uri>) {
        val list = ArrayList<Job>()
        var skipped = 0
        fun add(u: Uri) {
            var name = "file"; var size = 0L
            if (u.scheme == "file") { val f = java.io.File(u.path ?: ""); name = f.name; size = f.length() }
            else try {
                contentResolver.query(u, null, null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        val ni = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME); val si = c.getColumnIndex(android.provider.OpenableColumns.SIZE)
                        if (ni >= 0) name = c.getString(ni) ?: name
                        if (si >= 0 && !c.isNull(si)) size = c.getLong(si)
                    }
                }
            } catch (e: Exception) { }
            if (size > 0) list.add(Job("", name, "", size, u, null)) else skipped++
        }
        for (u in uris) add(u)
        if (skipped > 0) android.widget.Toast.makeText(this, "$skipped file(s) skipped: empty, still in the cloud (not downloaded to this ${deviceWord}), or not readable.", android.widget.Toast.LENGTH_LONG).show()
        confirmPicked(list)
    }

    /** Phone to PC: the files are sent as soon as they are chosen; the laptop has already allowed this device */
    private fun confirmPicked(list: List<Job>) {
        if (list.isNotEmpty()) { showHome(); pickMode = true }   // the old pairing page must not stay behind the transfer
        startPicked(list)
    }

    private fun startPicked(list: List<Job>) {
        if (list.isEmpty()) { say("Nothing to send."); pickMode = false; connected = false; showStage(0); return }
        pickedJobs = list
        SendSelection.clear()   // Phase B2: the files are in the transfer now
        io.execute {
            if (running) return@execute
            running = true; cancelled = false; choosing = false; keepRunning(true)
            try { upload(JSONObject()) }
            finally {
                pickedJobs = null; pickMode = false; running = false; keepRunning(false)
                ui.post { window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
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
            say("Nothing to send.", 0x5522C55E)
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
        val meterLock = Any(); var cAt = 0L; var cDone = 0L; var cEma = 0.0   // "now" speed: measured over windows of at least one second, lightly smoothed
        fun tick(name: String, force: Boolean) {
            val now = SystemClock.uptimeMillis()
            if (!force && now - lastUi < 200) return
            lastUi = now
            try { val rt = Runtime.getRuntime(); val used = rt.totalMemory() - rt.freeMemory(); if (used > peakHeap.get()) peakHeap.set(used) } catch (ignored: Exception) { }
            val done = sentAll.get()
            val n = minOf(doneFiles.get() + 1, jobs.size)
            val secs = maxOf((now - t0) / 1000.0, 0.5); val speed = done / secs
            val left = if (speed > 1) ((total - done) / speed).toLong() else 0L
            val curSpeed = synchronized(meterLock) {
                if (now - cAt >= 1000) {
                    if (cAt > 0L) { val inst = (done - cDone) * 1000.0 / (now - cAt); cEma = if (cEma <= 0.0) inst else cEma * 0.6 + inst * 0.4 }
                    cAt = now; cDone = done
                }
                if (cEma > 0.0) cEma else speed
            }
            val frac = if (total > 0) done.toFloat() / total else 1f
            lastFrac = frac
            if (running && now - lastNote >= 1000) {   // the notification has a real progress bar
                lastNote = now
                TransferService.update(applicationContext, name, (frac * 100).toInt())
            }
            ui.post {
                tRing?.setProgress(frac)
                for ((id, tr) in catRows) { val d = minOf(catDone[id]?.get() ?: 0, tr.third); tr.second.progress = d; tr.first.text = "$d / ${tr.third}"; if (d >= tr.third) tr.first.setTextColor(GREEN) }
                tFile?.text = name
                tPrevName?.text = name; tPrevSub?.text = (if (name.contains('.')) name.substringAfterLast('.').uppercase() + " file" else "File") + "  •  " + n + " of " + jobs.size
                tCount?.text = "File $n of ${jobs.size}"
                tBytes?.text = "${fmtBytes(done)} of ${fmtBytes(total)}"
                tSpeed?.text = "Now ${fmtBytes(curSpeed.toLong())}/s  •  Average ${fmtBytes(speed.toLong())}/s\nabout ${fmtTime(left)} left"
            }
        }
        val watcher = Thread { while (running && !cancelled) { try { if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) { cancelled = true; dropSockets() } } catch (ignored: Exception) { }; nap(1500) } }.also { it.isDaemon = true; it.start() }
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
                try { nap(3000) } catch (ignored: InterruptedException) { return@Thread }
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
                    if (busy.get() >= allowed.get()) { try { nap(150) } catch (ignored: InterruptedException) { }; continue }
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
                say("Done. ${jobs.size} file(s) sent.", 0x5522C55E)
                end(K_OK, "Transfer complete", listOf("${jobs.size} file(s) sent", "${fmtBytes(total)} in ${fmtTime(secs)}", "They are on the laptop in the Android-Migration folder."), speedTxt)
            }
            else -> {
                say("Finished: ${jobs.size - failed} sent, $failed failed.", 0x55EF4444)
                end(K_PROBLEM, "Finished with problems", listOf("${jobs.size - failed} of ${jobs.size} files arrived.", "$failed file(s) failed. Start again to send them."), speedTxt)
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
