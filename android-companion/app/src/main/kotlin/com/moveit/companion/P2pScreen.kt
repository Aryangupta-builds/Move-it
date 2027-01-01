package com.moveit.companion

import android.Manifest
import android.app.Activity
import android.app.DownloadManager
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.graphics.Bitmap
import android.util.Size
import android.view.DragEvent
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.provider.Settings
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.WindowManager
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import com.google.zxing.BarcodeFormat
import com.journeyapps.barcodescanner.BarcodeEncoder
import java.net.Socket
import java.util.concurrent.atomic.AtomicBoolean

/** All Phone to Phone screens (and "Receive from laptop"). They are drawn inside [host]. */
class P2pScreen(private val a: MainActivity, private val host: LinearLayout) {
    private val ui = Handler(Looper.getMainLooper())
    private var rx: P2pReceiver? = null
    // ---- Phase 9: several devices at once (main thread only) ----
    private class RxMeta(val req: P2pRequest)
    private val rxMeta = LinkedHashMap<String, RxMeta>()                 // devices whose transfer was accepted and has not ended
    private val rxResults = ArrayList<Pair<P2pRequest, P2pResult>>()     // ended ones of this screen, for the one summary at the end
    private var rows: TransferRows? = null                              // one row per device; null while only one device sends (the normal single view)
    private var rxCardView: View? = null                                // the big single-transfer card (hidden while the rows are shown)
    private class Tx(val f: P2pFound) { val stop = AtomicBoolean(false); @Volatile var sock: Socket? = null; var res: P2pResult? = null }
    private val manyTx = LinkedHashMap<String, Tx>()                     // "send to several phones": one connection per phone
    private var manyRows: TransferRows? = null
    private var manyBtn: View? = null
    /** after a receive finished the receiver keeps listening, so the next "Send files" from a laptop or phone still gets a request (it used to be closed on the finished screen) */
    private var standbyUi = false
    private var rxFromPc = false
    private var doneReturn: Runnable? = null
    private fun cancelDoneReturn() { doneReturn?.let { ui.removeCallbacks(it) }; doneReturn = null }
    @Volatile private var sock: Socket? = null
    private var cancel = AtomicBoolean(false)
    private var stopFind = AtomicBoolean(true)
    private var scanStop = AtomicBoolean(false)
    private var gen = 0                       // grows on every new screen: late background results are dropped
    private var backTo: () -> Unit = { a.showHome() }
    var busy = false                          // a transfer is running
        private set
    private var start = 0L
    private var lastNote = 0L
    // measured speed: smoothed current speed, highest smoothed speed seen, last sample (reset automatically when a new transfer starts)
    private var meterAt = 0L; private var meterDone = 0L; private var meterNow = 0L; private var meterPeak = 0L
    private var dialog: android.app.Dialog? = null
    private var status: TextView? = null
    private var fileLine: TextView? = null
    private var whyLine: TextView? = null      // Task 10: why the speed is what it is (from the real measurements of AtiSession)
    private var techBtn: TextView? = null
    private var techLine: TextView? = null
    private var techOpen = false
    private var lastAti: AtiStats? = null
    private var bar: ProgressBar? = null
    private var recvRadar: DeviceRadarView? = null   // Phase 7: the radar of the Receive screen, one circle per nearby phone (stops while a transfer runs)
    private var nearby: NearbyPhones? = null
    private var failBtn: View? = null          // "Back to devices" after a failed send (added once per screen)
    // Phase B6: state chip, big percent, three stat tiles, current-file row (all filled only from real P2pProgress values)
    private var stateChip: TextView? = null
    private var pctBig: TextView? = null
    private var statBox: LinearLayout? = null
    private var tSpeed: TextView? = null
    private var tLeft: TextView? = null
    private var tFiles: TextView? = null
    private var fileBox: LinearLayout? = null
    private var extBadge: TextView? = null
    private var fileName: TextView? = null
    private var fileSub: TextView? = null
    private var fileBar: ProgressBar? = null
    private var retryBtn: View? = null          // "Try again" after a failed send
    private var rxCodeBig: TextView? = null    // Upgrade Phase 1: the big pairing code on the Receive screen (the real code of this receiver)
    private var codeLine: TextView? = null     // Phase B4: the 4-digit check code of a sending phone, big, while the other phone decides
    private var permBox: LinearLayout? = null
    private var permNeeds: List<Need> = emptyList()
    private var found: LinearLayout? = null
    private var hint: TextView? = null
    private var roleNote: TextView? = null
    private var myRole = ""                   // "old" / "new" after the person tapped it on this phone
    private var roleGen = 0                   // the screen (gen) that belongs to that choice
    private val catCounts = LinkedHashMap<String, Int>()   // items started so far per category (live counts)
    private var lastIdx = 0

    // chosen documents (system picker) and the result of the storage scan
    private val picked: ArrayList<P2pItem> = SendSelection.items   // Phase B2: one shared list for the whole Send flow (kept when the person goes back and forth)
    private var pickedLine: TextView? = null
    private var library: Map<String, List<P2pItem>> = emptyMap()
    private val chosen = HashSet<P2pItem>()
    private var migrate = false
    private var lastFromPc = false   // the device that sent the last transfer was a Windows laptop (for the logo on the finished screen)
    private var pcDone: ((List<P2pItem>) -> Unit)? = null   // set while files are being chosen for the laptop
    private var pcBack: () -> Unit = { }

    private class Need(val title: String, val why: String, val ok: () -> Boolean, val ask: () -> Unit)

    private val deviceName: String get() {
        val own = a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: ""
        return (if (own.isNotBlank()) own else Build.MANUFACTURER + " " + Build.MODEL).trim().take(40)
    }

    // ---------------- small building blocks ----------------
    private fun text(t: String, size: Float, color: Int, bold: Boolean = false): TextView = TextView(a).apply {
        this.text = t; textSize = a.ts(size); setTextColor(color); setPadding(0, a.dp(4), 0, 0); if (bold) setTypeface(null, Typeface.BOLD)
    }

    private fun card(title: String, body: String, fill: LinearLayout.() -> Unit = {}) {
        val c = a.section()
        if (title.isNotEmpty()) c.addView(text(title, 17f, Theme.ink, true))
        if (body.isNotEmpty()) c.addView(text(body, 13f, Theme.grey).apply { setPadding(0, a.dp(8), 0, 0) })
        c.fill()
        host.addView(c, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
    }

    private fun screen(title: String, back: () -> Unit) {
        gen++; stopFind.set(true); scanStop.set(true)
        status = null; stateChip = null; pctBig = null; statBox = null; tSpeed = null; tLeft = null; tFiles = null; fileBox = null; extBadge = null; fileName = null; fileSub = null; fileBar = null; retryBtn = null; codeLine = null; failBtn = null; recvRadar = null; fileLine = null; whyLine = null; techBtn = null; techLine = null; lastAti = null; bar = null; permBox = null; permNeeds = emptyList(); found = null; hint = null; pickedLine = null; previewBox = null; roleNote = null
        rows = null; rxCardView = null; rxMeta.clear(); rxResults.clear(); manyRows = null; manyBtn = null
        backTo = back
        host.removeAllViews()
        host.gravity = Gravity.TOP; host.minimumHeight = 0
        a.showP2pHost()
        a.setPageTitle(title)
    }

    private fun backButton() { host.addView(a.ghostButton("Back") { back() }) }

    fun back() {
        if (busy) {
            a.showSheet("Cancel the transfer?", "Files that already arrived stay on the receiving phone.",
                listOf(Triple("Cancel transfer", true, { cancelTransfer() }), Triple("Keep going", false, { })), danger = true)
        } else backTo()
    }

    private fun cancelMany() { for (x in manyTx.values) { x.stop.set(true); try { x.sock?.close() } catch (e: Exception) { } } }

    private fun cancelTransfer() {
        cancel.set(true); cancelMany()
        try { sock?.close() } catch (e: Exception) { }
        try { rx?.stop() } catch (e: Exception) { }   // the receiver then reports "stopped", which is saved in History
    }

    fun stopAll() {
        cancelDoneReturn(); standbyUi = false
        gen++; cancel.set(true); cancelMany(); stopFind.set(true); scanStop.set(true)
        P2pDirect.leave(a.applicationContext); P2pDirect.stopFind()
        stopReceiver()
        try { sock?.close() } catch (e: Exception) { }
        try { dialog?.dismiss() } catch (e: Exception) { }
        if (busy) setRunning(false)
    }

    private fun stopReceiver() {
        closeRadar()
        P2pDirect.stopHost()
        try { rx?.stop() } catch (e: Exception) { }
        rx = null
        if (!busy) a.window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    }

    private fun setRunning(on: Boolean) {
        busy = on
        recvRadar?.scanning = !on
        if (on) nearby?.stop() else if (waiting != null) nearby?.start()
        if (on) { catCounts.clear(); lastIdx = 0 }
        a.keepRunning(on); a.boostWifi(on)
        if (on) a.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) else a.window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    }

    private fun progressCard(from: String? = null, to: String? = null, desc: String = "") {
        if (from != null && to != null) host.addView(a.routeRow(from, to, desc), LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
        card("", "") {
            val s = text("", 14f, Theme.ink).apply { setPadding(0, 0, 0, 0) }
            val b = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 1000; visibility = View.GONE }
            val l = text("", 12f, Theme.grey).apply { setPadding(0, 0, 0, 0) }
            val w = text("", 12f, Theme.grey).apply { setPadding(0, 0, 0, 0); visibility = View.GONE }
            val tb = text("Show transfer information", 12f, Theme.grey).apply { setPadding(0, a.dp(8), 0, a.dp(4)); paintFlags = paintFlags or android.graphics.Paint.UNDERLINE_TEXT_FLAG; visibility = View.GONE }
            val tl = text("", 12f, Theme.grey).apply { setPadding(0, 0, 0, 0); visibility = View.GONE }
            tb.setOnClickListener { techOpen = !techOpen; showTech() }
            whyLine = w; techBtn = tb; techLine = tl
            status = s; bar = b; fileLine = l
            val cv = text("", 30f, Theme.acc, true).apply { setPadding(0, a.dp(12), 0, 0); visibility = View.GONE; letterSpacing = 0.2f }
            codeLine = cv
            // Phase B6
            val chip = text("", 12f, Theme.acc, true).apply { setPadding(a.dp(10), a.dp(4), a.dp(10), a.dp(4)); visibility = View.GONE }
            stateChip = chip
            val pb = text("", 30f, Theme.ink, true).apply { setPadding(0, a.dp(10), 0, 0); visibility = View.GONE }
            pctBig = pb
            val sb = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; visibility = View.GONE }
            fun stat(label: String): TextView {
                val v = text("\u2014", 15f, Theme.ink, true).apply { gravity = Gravity.CENTER }
                val col = LinearLayout(a).apply {
                    orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(a.dp(4), a.dp(10), a.dp(4), a.dp(10))
                    background = GradientDrawable().apply { cornerRadius = a.dp(14).toFloat(); setColor(Theme.field) }
                    addView(v); addView(text(label, 11f, Theme.grey).apply { gravity = Gravity.CENTER })
                }
                sb.addView(col, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(3); it.marginEnd = a.dp(3) })
                return v
            }
            tSpeed = stat("Speed"); tLeft = stat("Time left"); tFiles = stat("Files")
            statBox = sb
            val ext = text("", 11f, Theme.acc, true).apply { gravity = Gravity.CENTER; background = GradientDrawable().apply { cornerRadius = a.dp(10).toFloat(); setColor((Theme.acc and 0x00FFFFFF) or 0x22000000) } }
            extBadge = ext
            val nm = text("", 14f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE }
            val sub = text("", 12f, Theme.grey).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE }
            fileName = nm; fileSub = sub
            val fb = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; visibility = View.GONE }
            fb.addView(ext, LinearLayout.LayoutParams(a.dp(44), a.dp(44)).also { it.marginEnd = a.dp(12) })
            val fbar = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 1000; visibility = View.GONE }
            fileBar = fbar
            fb.addView(LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; addView(nm); addView(sub); addView(fbar, LinearLayout.LayoutParams(-1, a.dp(6)).also { it.topMargin = a.dp(6) }) }, LinearLayout.LayoutParams(0, -2, 1f))
            fileBox = fb
            addView(chip); addView(pb); addView(s); addView(cv)
            addView(b, LinearLayout.LayoutParams(-1, a.dp(12)).also { it.topMargin = a.dp(12) })
            addView(sb, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(12) })
            addView(fb, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(12) })
            addView(l, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(8) })
            addView(w, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(4) }); addView(tb); addView(tl)
        }
        rxCardView = host.getChildAt(host.childCount - 1)
    }

    /** Phase B6: the state chip. tone 0 active, 1 waiting or paused, 2 done, 3 problem. */
    private fun setState(label: String, tone: Int = 0) {
        val c = stateChip ?: return
        val col = when (tone) { 1 -> Theme.warn; 2 -> Theme.ok; 3 -> 0xFFDC2626.toInt(); else -> Theme.acc }
        c.text = label; c.setTextColor(col)
        c.background = GradientDrawable().apply { cornerRadius = a.dp(12).toFloat(); setColor((col and 0x00FFFFFF) or 0x22000000) }
        c.visibility = View.VISIBLE
    }

    /** Phase B6: the chip follows the real status messages of the transfer code (display only) */
    private fun phase(t: String) {
        val low = t.lowercase()
        when {
            low.contains("trying again") || low.contains("retry") || low.contains("connection lost") -> setState("Reconnecting", 1)
            Regex("code \\d{4}").containsMatchIn(t) || low.contains("waiting for") || low.contains("to accept") -> setState("Waiting for approval", 1)
            low.contains("connected again") -> setState("Transferring", 0)
            low.startsWith("connecting") -> setState("Connecting", 0)
            low.startsWith("sending") || low.startsWith("receiving") || low.startsWith("transfer") || low.startsWith("finishing") -> setState("Transferring", 0)
            low.startsWith("preparing") || low.startsWith("looking") || low.startsWith("counting") -> setState("Preparing", 0)
        }
    }

    private fun fileKind(ext: String): String = when (ext.lowercase()) {
        "jpg", "jpeg", "png", "gif", "webp", "heic", "bmp" -> "Photo"
        "mp4", "mkv", "mov", "avi", "webm", "3gp" -> "Video"
        "mp3", "m4a", "wav", "flac", "ogg", "aac" -> "Audio"
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv" -> "Document"
        "zip", "rar", "7z", "tar", "gz" -> "Archive"
        "apk" -> "App"
        else -> "File"
    }

    // Task 10: only real values. AtiStats comes from the running AtiSession (measured wire speed, real RAM / battery / heat reads). Nothing here is invented.
    private fun showAti(st: AtiStats?) {
        if (st != null) lastAti = st
        val w = whyLine ?: return
        val x = st ?: lastAti
        if (x == null) { w.visibility = View.GONE; techBtn?.visibility = View.GONE; techLine?.visibility = View.GONE; return }
        w.visibility = View.GONE   // nothing is shown until the person opens "transfer information"
        techBtn?.visibility = View.VISIBLE
        showTech()
    }

    private fun showTech() {
        val t = techLine ?: return
        val x = lastAti
        techBtn?.text = if (techOpen) "Hide transfer information" else "Show transfer information"
        if (!techOpen || x == null) { t.visibility = View.GONE; return }
        val prof = when (x.selected) { PerfProfile.ADAPTIVE -> "Adaptive"; PerfProfile.EFFICIENCY -> "Efficiency"; PerfProfile.BALANCED -> "Balanced"; PerfProfile.TURBO -> "Turbo" }
        val lines = ArrayList<String>()
        if (x.explanation.isNotEmpty()) lines.add(x.explanation)
        lines.add("Profile: " + prof + "  \u2022  level " + x.tier)
        lines.add("Network speed: now " + a.fmtBytes(x.speedBps.toLong()) + "/s, average " + a.fmtBytes(x.averageBps.toLong()) + "/s, peak " + a.fmtBytes(x.peakBps.toLong()) + "/s")
        lines.add("TCP streams for the current file: " + x.streams + (if (x.rttMs >= 0) "  \u2022  connect time " + x.rttMs + " ms" else ""))
        t.text = lines.joinToString("\n"); t.visibility = View.VISIBLE
    }

    private fun progress(p: P2pProgress) {
        val now = SystemClock.elapsedRealtime()
        val el = maxOf(1L, now - start)
        val avg = p.done * 1000 / el
        if (meterAt < start) { meterAt = start; meterDone = 0L; meterNow = 0L; meterPeak = 0L }
        if (now - meterAt >= 400) {
            val inst = maxOf(0L, p.done - meterDone) * 1000 / (now - meterAt)
            meterNow = if (meterNow <= 0L) inst else (meterNow * 7 + inst * 3) / 10
            if (meterNow > meterPeak) meterPeak = meterNow
            meterAt = now; meterDone = p.done
        }
        val speed = if (meterNow > 0L) meterNow else avg
        val pct = if (p.total > 0) (p.done * 1000 / p.total).toInt().coerceIn(0, 1000) else 0
        bar?.visibility = View.VISIBLE; bar?.progress = pct
        setState("Transferring", 0)
        pctBig?.text = "${pct / 10}%"; pctBig?.visibility = View.VISIBLE
        tSpeed?.text = a.fmtBytes(speed) + "/s"
        tLeft?.text = if (speed > 0 && p.total > p.done) a.fmtTime((p.total - p.done) / speed) else "\u2014"
        tFiles?.text = if (p.count > 0) "${p.index} of ${p.count}" else "\u2014"
        statBox?.visibility = View.VISIBLE
        status?.text = a.fmtBytes(p.done) + " of " + a.fmtBytes(p.total) +
            (if (el >= 2000L && avg > 0L) "  •  average " + a.fmtBytes(avg) + "/s" else "")
        if (p.cat.isNotEmpty()) {   // live count per category (photos, videos, files, contacts, calls, calendar, apps)
            if (p.index < lastIdx) catCounts.clear()
            if (p.index != lastIdx) { lastIdx = p.index; catCounts[p.cat] = (catCounts[p.cat] ?: 0) + 1 }
        }
        val perCat = if (catCounts.isEmpty()) "" else "\n" + catCounts.entries.joinToString("  \u2022  ") { P2pData.title(it.key) + " " + it.value }
        if (p.file.isEmpty()) fileBox?.visibility = View.GONE else {   // Phase B6: the file name, its type and its folder (the engine reports no size or progress per file, so none is shown)
            val clean = p.file.replace('\\', '/')
            val base = clean.substringAfterLast('/')
            val parent = clean.substringBeforeLast('/', "")
            val ext = if (base.contains('.')) base.substringAfterLast('.') else ""
            extBadge?.text = ext.uppercase().take(4).ifEmpty { "FILE" }
            fileName?.text = base
            fileSub?.text = (if (p.cat.isNotEmpty()) P2pData.title(p.cat) else fileKind(ext)) + (if (p.fileSize > 0) "  \u2022  " + a.fmtBytes(p.fileSize) else "") + (if (parent.isNotEmpty()) "  \u2022  " + parent else "")
            if (p.fileSize > 0 && p.fileDone >= 0) { fileBar?.visibility = View.VISIBLE; fileBar?.progress = (p.fileDone.coerceIn(0L, p.fileSize) * 1000 / p.fileSize).toInt() } else fileBar?.visibility = View.GONE
            fileBox?.visibility = View.VISIBLE
        }
        fileLine?.text = if (p.file.isEmpty()) "" else "${maxOf(0, p.index - 1)} finished, ${maxOf(0, p.count - p.index + 1)} left" + perCat
        showAti(p.ati)
        if (SystemClock.elapsedRealtime() - lastNote > 1000) {
            lastNote = SystemClock.elapsedRealtime()
            TransferService.update(a.applicationContext, p.file.ifEmpty { "Finishing…" }, pct / 10)
        }
    }

    // ---------------- permissions ----------------
    private fun filesNeed() = Need("All files access", "Photos, videos, music, documents and other files.", { P2pData.hasFiles(a) }) {
        if (Build.VERSION.SDK_INT >= 30) {
            try { a.startActivity(Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + a.packageName))) }
            catch (e: Exception) { try { a.startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)) } catch (x: Exception) { } }
        } else a.requestPermissions(arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE), REQ_PERM)
    }

    private fun need(title: String, why: String, vararg p: String) = Need(title, why, { p.all { P2pData.has(a, it) } }) {
        a.requestPermissions(arrayOf(*p), REQ_PERM)
    }

    private fun installNeed() = Need("Install apps", "Needed to install the apps that arrive.", { Build.VERSION.SDK_INT < 26 || a.packageManager.canRequestPackageInstalls() }) {
        if (Build.VERSION.SDK_INT >= 26) {
            try { a.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + a.packageName))) } catch (e: Exception) { }
        }
    }

    private fun permCard(title: String, needs: List<Need>) {
        card(title, "Each one is optional. What is not allowed is left out.") {
            permNeeds = needs
            val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            permBox = box; addView(box)
            addView(a.ghostButton("Open app permissions") {
                try { a.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + a.packageName))) } catch (e: Exception) { }
            })
        }
        refreshPerms()
    }

    /** called when the screen comes back from Android's settings or a permission question */
    fun refreshPerms() {
        val box = permBox ?: return
        box.removeAllViews()
        for (n in permNeeds) {
            val ok = n.ok()
            box.addView(LinearLayout(a).apply {
                orientation = LinearLayout.HORIZONTAL; gravity = android.view.Gravity.CENTER_VERTICAL; setPadding(0, a.dp(12), 0, 0)
                addView(GlyphIcon(a, if (ok) "check" else "info").apply { tint = if (ok) Theme.ok else Theme.warn }, a.lp(18, 18, end = 10))
                addView(text(n.title, 15f, Theme.ink, true))
            })
            box.addView(text(if (ok) "Allowed" else n.why, 12f, Theme.grey))
            if (!ok) box.addView(a.ghostButton("Allow") { n.ask() })
        }
    }

    // ---------------- step 1: Wireless or Wired ----------------
    private var linkRecv = false   // true when the person came from Receive (the same steps follow: connection type, find the phone, then ask)

    fun showLinkType(recv: Boolean = false) {
        linkRecv = recv; selectBack = null
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null
        screen(if (recv) "Receive from Android" else "Send to Android") { stopAll(); if (recv) a.chooseReceive() else a.chooseSendTarget() }
        a.windowsChooserHeader(host, "How will the two phones connect?", (if (recv) "Receiving from an Android phone or tablet. " else "Sending to an Android phone or tablet. ") + "Wireless is the easy way. Choose Wired only if wireless does not work.")
        val row = AdaptiveRow(a, 640, 24, if (a.tablet) 364 else 260, if (a.tablet) 240 else 172)
        row.addView(a.winBigCard(BigLogoView(a, "wifi"), 76, "Wireless", if (recv) "Both devices on the same Wi-Fi network." else "Both devices on the same Wi-Fi network.") { showMenu() })
        row.addView(a.winBigCard(BigLogoView(a, "usb"), 76, "Wired", "A USB cable between the two phones. Use it when wireless does not work.") { showWired() })
        host.addView(row, LinearLayout.LayoutParams(-1, -2))
        a.popIn(List(row.childCount) { row.getChildAt(it) })
    }

    /** (not used any more: Wireless and Wired both go to the connect step, then Sender / Receiver is asked) AlterSend style: no pairing and no "who sends" step. Send = the file chooser opens at once, then the other phone is searched. Receive = this phone is ready with its code. The 4-digit check code still must match on both phones. */
    private fun quickStart() { if (linkRecv) showReceive(false) else quickSend(true) }

    /** the cable way: USB tethering turns the cable into a small network, then the same pairing steps as Wireless follow */
    private fun showWired() {
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null
        screen("Wired connection") { showLinkType(linkRecv) }
        host.addView(text("Connect with a USB cable", 20f, Theme.ink, true).apply { setPadding(a.dp(2), 0, 0, a.dp(8)) })
        card("Do these steps", "1. Join the two phones with a USB cable that carries data (a charge-only cable will not work). Some phones need a USB-C to USB-C cable or an OTG adapter.\n2. On ONE of the phones turn on USB tethering: Settings > Hotspot & tethering > USB tethering.\n3. Open Move It on both phones and tap the button below.\n\nUSB tethering may use mobile data on the phone that shares it. Turn it off after the transfer.") {
            addView(a.ghostButton("Open tethering settings") {
                try { a.startActivity(Intent("android.settings.TETHER_SETTINGS")) }
                catch (e: Exception) { try { a.startActivity(Intent(Settings.ACTION_WIRELESS_SETTINGS)) } catch (x: Exception) { } }
            })
        }
        host.addView(a.primaryButton("The cable is connected, continue") { showMenu() })
        backButton()
    }

    // ---------------- menu (step 2: find and pair with the other phone, Wireless) ----------------
    fun showMenu() {
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null
        screen("Connect the phones") { stopAll(); showLinkType(linkRecv) }
        a.setColumn(a.tablet)
        val g = gen
        host.addView(text("Both phones must be on the same Wi-Fi (or one phone joins the other's hotspot, or the cable is connected). Open Move It on the other phone and come to this same screen.", 13f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(8)) })
        val anim = RadarView(a).apply { scanning = true }   // Phase B5: the same quiet radar as the Send search
        host.addView(anim, LinearLayout.LayoutParams(-1, a.dp(if (a.tablet) 260 else 200)))
        val wait = text("Looking for the other phone…", 15f, Theme.ink, true).apply { setPadding(a.dp(2), 0, 0, a.dp(4)) }
        host.addView(wait)
        // the two big boxes (like the Windows page) appear only while the other phone is found; "Show the options anyway" appears after a while so nobody is locked out
        val row = AdaptiveRow(a, 640, 24, if (a.tablet) 364 else 260, if (a.tablet) 240 else 172)
        // after pairing: first who sends and who receives (the other phone switches by itself), then what to send
        row.addView(a.winBigCard(a.tileIcon("upload", Theme.TILE_BLUE), 56, "Sender", "This device sends. Data goes from this device to the other one.") { chooseSide("old") })
        row.addView(a.winBigCard(a.tileIcon("download", Theme.TILE_GREEN), 56, "Receiver", "This device receives. Data comes from the other device to this one.") { chooseSide("new") })
        row.visibility = View.GONE
        host.addView(row, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(8); it.bottomMargin = a.dp(12) })
        val anyway = a.ghostButton("Not found? Show the options anyway") { wait.text = "Options shown without the other phone."; row.visibility = View.VISIBLE }
        anyway.visibility = View.GONE
        host.addView(anyway)
        val pairBtn = a.primaryButton("Pair with the other phone") { }
        pairBtn.visibility = View.GONE
        host.addView(pairBtn)
        // QR way: the phone that is not found by itself can be found by scanning this code (or scan the other phone's code)
        val qrBox = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; visibility = if (linkRecv) View.VISIBLE else View.GONE }   // Phase B5: Receive shows its QR code at once
        val qrBtn = a.ghostButton("Show or hide the QR code") { qrBox.visibility = if (qrBox.visibility == View.VISIBLE) View.GONE else View.VISIBLE }
        host.addView(qrBtn)
        // "Connected" means paired: both people accepted the same 4-digit check code (or they were paired before)
        fun connected(name: String) { wait.text = "Connected to $name. Select the transfer direction: which device will send and which will receive?"; row.visibility = View.VISIBLE; anyway.visibility = View.GONE; pairBtn.visibility = View.GONE; anim.visibility = View.GONE; qrBox.visibility = View.GONE; qrBtn.visibility = View.GONE }
        // asks the other phone to pair (the person there taps Pair; both see the same 4-digit code)
        fun pairWith(f: P2pFound) {
            pairBtn.visibility = View.GONE; wait.text = "Waiting for " + f.name + " to accept…"
            Thread {
                var ok = false; var reached = true
                try { ok = P2pSender.sendPair(f.ip, f.port, deviceName) { code -> ui.post { if (g == gen) wait.text = "Waiting for " + f.name + " to accept. The code on both phones must be " + code + "." } } } catch (e: Exception) { reached = false }
                ui.post {
                    if (g == gen) {
                        if (ok) { PairedPhones.add(a, f.name); connected(f.name) }
                        else { wait.text = if (reached) f.name + " did not accept." else "Could not reach " + f.name + ". Both phones must be on the same Wi-Fi, hotspot or cable."; pairBtn.visibility = View.VISIBLE; pairBtn.setOnClickListener { pairWith(f) } }
                    }
                }
            }.start()
        }
        // the QR block is after pairWith on purpose: a local function must be declared before it is used
        fun fillQr() {   // Phase B5 fix: also used by "Refresh the QR code" (the address of this phone may have changed)
            qrBox.removeAllViews()
            val ip = P2p.localIps().firstOrNull()
            if (ip == null) qrBox.addView(text("No network. Join Wi-Fi (or turn on a hotspot) first.", 13f, Theme.warn))
            else {
                val link = "moveit-phone://" + ip + ":" + P2p.TCP_PORT + "?n=" + java.net.URLEncoder.encode(deviceName, "UTF-8")
                val img = ImageView(a)
                try { val px = a.dp(180); img.setImageBitmap(LogoQr(a).encodeBitmap(link, BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
                val tile = FrameLayout(a).apply { background = a.box(android.graphics.Color.WHITE, 20, 0); setPadding(a.dp(12), a.dp(12), a.dp(12), a.dp(12)); addView(img, FrameLayout.LayoutParams(a.dp(180), a.dp(180))) }
                qrBox.addView(tile, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = a.dp(8) })
                qrBox.addView(text("Let the other phone scan this code. Or scan the code on the other phone.", 13f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(0, a.dp(8), 0, a.dp(4)) })
            }
            qrBox.addView(a.primaryButton("Scan the other phone's QR code") {
                a.scanQr("Point at the QR code on the other phone") { t ->
                    val u = try { Uri.parse(t) } catch (e: Exception) { null }
                    if (u == null || u.scheme != "moveit-phone" || u.host.isNullOrBlank()) { wait.text = "That QR code is not from a Move It phone." }
                    else pairWith(P2pFound(u.getQueryParameter("n") ?: "the other phone", u.host!!, if (u.port > 0) u.port else P2p.TCP_PORT))
                }
            })
            qrBox.addView(a.ghostButton("Refresh the QR code") { fillQr() })
        }
        fillQr()
        host.addView(qrBox)
        if ((P2pData.appsDir(a).listFiles()?.size ?: 0) > 0) host.addView(a.ghostButton("Received apps") { showApps() })
        backButton()
        // this phone answers the other phone's search (so both see each other); it refuses any file request on this screen
        try {
            val r = P2pReceiver(a.applicationContext, deviceName,
                onRequest = { _, decide -> decide(false) }, refusal = { "Choose sends or receives on this phone first." }, onResume = { }, onProgress = { }, onFinish = { _, _ -> },
                onRole = { _, role -> ui.post { if (g == gen) { if (role == "old") { showReceive(false); myRole = "new"; roleGen = gen } else { showSenderChoice(); myRole = "old"; roleGen = gen } } else if (roleGen == gen) roleClash(role) } },
                onPair = { name, code, decide ->
                    ui.post {
                        if (g != gen) decide(false)
                        else a.showSheet("Pair with $name?", "The code $code must be the same on both phones.",
                            listOf(Triple("Pair", true, { PairedPhones.add(a, name); decide(true); connected(name) }), Triple("Not now", false, { decide(false) })))
                    }
                },
                onState = { st, why -> if (st == P2pState.FAILED) ui.post { if (g == gen) android.widget.Toast.makeText(a, "Could not start receiving: " + (why ?: "unknown error"), android.widget.Toast.LENGTH_LONG).show() } })
            r.start(); rx = r
        } catch (e: Exception) { }
        val stop = AtomicBoolean(false); stopFind = stop
        val mine = P2p.localIps()
        ui.postDelayed({ if (g == gen && row.visibility != View.VISIBLE) anyway.visibility = View.VISIBLE }, 8000)
        Thread {
            var got: P2pFound? = null
            while (g == gen && !stop.get() && got == null) P2pDiscovery.find(3000, { f -> if (got == null && f.ip !in mine && (mine.isNotEmpty() || f.name != deviceName)) got = f }, stop)   // not this phone itself
            val f = got
            if (f != null) ui.post {
                if (g != gen) return@post
                if (PairedPhones.has(a, f.name)) { connected(f.name); return@post }
                wait.text = "Found " + f.name + ". Pair the two phones to continue."
                (pairBtn as? TextView)?.text = "Pair with " + f.name
                pairBtn.visibility = View.VISIBLE; anyway.visibility = View.GONE
                pairBtn.setOnClickListener { pairWith(f) }
            }
        }.start()
        host.tabletSplit(1, (2 until host.childCount).toSet())   // tablet: animation on the left, status and buttons on the right
    }

    // asked only after "Complete migration" was chosen
    // Open this screen on BOTH phones: tap OLD or NEW on one of them and the other phone switches to the opposite role by itself.
    private fun showRole() {
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null; myRole = ""
        screen("Complete migration") { stopReceiver(); showMenu() }
        host.addView(text("Which phone is this?", 20f, Theme.ink, true).apply { setPadding(a.dp(2), 0, 0, a.dp(8)) })
        host.addView(text("Open Complete migration on both phones. Tap your choice on one phone: the other phone switches by itself.", 13f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(12)) })
        card("Old phone", "Your current phone. Its data is sent to the new phone.") { addView(a.primaryButton("This is the OLD phone") { chooseRole("old") }) }
        card("New phone", "The phone that gets everything.") { addView(a.primaryButton("This is the NEW phone") { chooseRole("new") }) }
        backButton()
        val g = gen
        try {   // wait quietly for the other phone's choice; no file request is accepted on this screen
            val r = P2pReceiver(a.applicationContext, deviceName,
                onRequest = { _, decide -> decide(false) }, refusal = { "Choose OLD or NEW on this phone first." }, onResume = { }, onProgress = { }, onFinish = { _, _ -> },
                onRole = { _, role -> ui.post { if (g == gen) { if (role == "old") { showReceive(false); myRole = "new"; roleGen = gen } else { showOldPhone(); myRole = "old"; roleGen = gen } } else if (roleGen == gen) roleClash(role) } },
                onState = { st, why -> if (st == P2pState.FAILED) ui.post { if (g == gen) android.widget.Toast.makeText(a, "Could not start receiving: " + (why ?: "unknown error"), android.widget.Toast.LENGTH_LONG).show() } })
            r.start(); rx = r
        } catch (e: Exception) { }
    }

    /** step 3: the person tapped "sends" ("old") or "receives" ("new") on this phone; the other phone is told and switches to the opposite side by itself */
    private fun chooseSide(role: String) {
        if (role == "old") showSenderChoice() else showReceive(false)
        myRole = role; roleGen = gen
        tellPeer(role)
    }

    /** Fewer steps (like AlterSend): the sending phone goes straight to choosing files; with [open] the file chooser opens at once. "Send everything" is one tap away on that screen. */
    private fun quickSend(open: Boolean) {
        showSendFiles()
        val g = gen
        if (open) ui.postDelayed({ if (g == gen) openPicker() }, 250)
    }

    /** step 4, on the sending phone only: a few files, or everything (full migration) */
    private fun showSenderChoice() {
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null
        screen("What to send") { showMenu() }
        host.addView(text("What would you like to send?", 20f, Theme.ink, true).apply { setPadding(a.dp(2), 0, 0, a.dp(4)) })
        host.addView(text("The receiving device is ready.", 13f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(12)) })
        val row = AdaptiveRow(a, 640, 24, if (a.tablet) 364 else 260, if (a.tablet) 240 else 172)
        row.addView(a.winBigCard(a.tileIcon("upload", Theme.TILE_GREEN), 56, "Selected files", "Choose individual files or a folder to send.") { fromShare = false; selectBack = null; showSendFiles() })
        row.addView(a.winBigCard(a.tileIcon("sync", Theme.TILE_BLUE), 56, "Complete migration", "Photos, videos, files, contacts, call history, calendar and apps.") { showOldPhone() })
        host.addView(row, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(8); it.bottomMargin = a.dp(12) })
        a.popIn(List(row.childCount) { row.getChildAt(it) })
        backButton()
    }

    /** the person tapped OLD or NEW on this phone: show that screen first, then tell the other phone (it switches by itself) */
    private fun chooseRole(role: String) {
        if (role == "old") showOldPhone() else showReceive(false)
        myRole = role; roleGen = gen
        tellPeer(role)
    }

    /** a short line at the top of the screen (replaces the previous one) */
    private fun notice(t: String) {
        roleNote?.let { host.removeView(it) }
        val v = text(t, 13f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(10)) }
        roleNote = v; host.addView(v, 0)
    }

    /** both phones tapped the same choice (at the same moment): say so, nobody is switched by force */
    private fun roleClash(role: String) {
        if (roleGen == gen && myRole.isNotEmpty() && role == myRole) notice("Both phones chose " + role.uppercase() + ". One phone must be OLD and the other NEW. Go back and change it on one of them.")
    }

    /** looks for the other phone for 3 seconds and tells the first one it finds (never this phone: own addresses are skipped, so two phones with the same name still work) */
    private fun tellPeer(role: String) {
        val me = deviceName; val mine = P2p.localIps(); val stop = AtomicBoolean(false); val g = gen
        Thread {
            var told = 0
            try {
                P2pDiscovery.find(3000, { f ->
                    if (told == 0 && f.ip !in mine && (mine.isNotEmpty() || f.name != me)) {
                        try { P2pSender.sendRole(f.ip, f.port, me, role); told++ } catch (e: Exception) { }
                    }
                }, stop)
            } catch (e: Exception) { }
            val ok = told > 0
            ui.post {
                if (g == gen) notice(if (ok) "The other phone was told and switches by itself." else "The other phone did not answer. Open Complete migration on it and tap the opposite choice yourself.")
            }
        }.start()
    }

    // ---------------- receive ----------------
    /** Upgrade Phase 1: who this device is for the others (its name) and the pairing code, big. Only the real name and the real code of this receiver are shown. */
    private fun receiveIdentityCard() {
        val c = a.section()
        val top = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        top.addView(a.tileIcon("devices", Theme.TILE_BLUE), a.lp(48, 48, end = 12))
        val names = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        names.addView(a.label(deviceName, 17f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END })
        names.addView(a.label("Visible to nearby devices on this Wi-Fi", 12f, Theme.grey))
        top.addView(names, LinearLayout.LayoutParams(0, -2, 1f))
        c.addView(top)
        c.addView(a.label("PAIRING CODE", 11f, Theme.grey, true).apply { letterSpacing = 0.12f }, a.lp(top = 16))
        val code = a.label("\u2014", 34f, Theme.acc, true).apply { letterSpacing = 0.18f; contentDescription = "Pairing code" }
        rxCodeBig = code
        c.addView(code, a.lp(top = 2))
        host.addView(c, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
    }

    private val showDirectOnReceive = false   // the Wi-Fi Direct card is not shown on the phone-to-phone receive screen any more (the phones are already connected); true brings it back

    fun showReceive(fromPc: Boolean) {
        stopReceiver(); cancel = AtomicBoolean(false); pcDone = null
        cancelDoneReturn(); standbyUi = false; rxFromPc = fromPc
        screen("Ready to Receive") { stopReceiver(); if (fromPc) a.showHome() else showLinkType(true) }
        rxCodeBig = null; receiveIdentityCard()
        progressCard("devices", "phone", "From a phone or laptop to this ${a.deviceWord}")
        val ips = P2p.localIps()
        if (fromPc || !showDirectOnReceive) showRadar(ips)
        if (!fromPc && showDirectOnReceive) card("No shared Wi-Fi? Use Wi-Fi Direct", "This ${a.deviceWord} makes its own direct link. The other phone scans the new QR code and joins it (Android 10 or newer on the sending phone). Not tested on all phones yet.") {
            val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            val st = text("", 13f, Theme.grey)
            addView(a.ghostButton("Start Wi-Fi Direct") {
                if (!P2pData.has(a, P2pDirect.permission())) {
                    st.text = "Allow \"Nearby devices\" first."
                    a.requestPermissions(arrayOf(P2pDirect.permission()), REQ_PERM)
                } else {
                    st.text = "Starting Wi-Fi Direct…"; box.removeAllViews()
                    val g2 = gen
                    P2pDirect.host(a) { ssid, pass, why ->
                        if (g2 != gen) return@host
                        if (ssid == null || pass == null) { st.text = why; return@host }
                        st.text = "Wi-Fi Direct is ready. On the other phone choose Send, then \"Scan its QR code\" and scan this one. Network: $ssid"
                        try {
                            val link = "moveitp2p://" + P2pDirect.GO_IP + ":" + P2p.TCP_PORT + "?ssid=" + Uri.encode(ssid) + "&pass=" + Uri.encode(pass)
                            val bmp = LogoQr(a).encodeBitmap(link, BarcodeFormat.QR_CODE, a.dp(200), a.dp(200))
                            box.addView(ImageView(a).apply { setImageBitmap(bmp) }, LinearLayout.LayoutParams(a.dp(200), a.dp(200)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(10) })
                        } catch (e: Exception) { }
                    }
                }
            })
            addView(st); addView(box)
        }
        // The permission panel is NOT shown while the phone only waits: it appears by itself when the other device asks for a complete migration
        val stopBtn = a.dangerButton("Stop receiving") { if (busy) back() else backTo() }
        host.addView(stopBtn)
        var permsShown = false
        fun revealMigrationPerms() {
            if (permsShown || fromPc) return
            closeRadar()
            permsShown = true
            host.removeView(stopBtn)
            permCard("For a full migration, allow these first", listOf(
                filesNeed(),
                need("Contacts", "To add the contacts.", Manifest.permission.READ_CONTACTS, Manifest.permission.WRITE_CONTACTS),
                need("Call history", "To add the call history.", Manifest.permission.READ_CALL_LOG, Manifest.permission.WRITE_CALL_LOG),
                need("Calendar", "To add calendar events.", Manifest.permission.READ_CALENDAR, Manifest.permission.WRITE_CALENDAR),
                installNeed()
            ))
            host.addView(stopBtn)
        }
        status?.text = "Waiting…\nThis ${a.deviceWord} is visible as \"$deviceName\"."
        setState("Waiting for a sender", 1)
        val g = gen
        val receiver = P2pReceiver(a.applicationContext, deviceName,
            onRequest = { r, decide -> ui.post { if (g == gen) { if (standbyUi) rebuildReceiveScreen(); incoming(r, decide) } else decide(false) } },
            refusal = { r ->
                if (r.migrate) ui.post { if (g == gen) revealMigrationPerms() }   // a complete migration was asked for: only now the permission panel appears
                if (r.migrate && !P2pData.hasFiles(a.applicationContext)) "Allow \"All files access\" on the new phone, then send again."
                else if (!r.migrate && P2p.freeBytes() in 0 until r.bytes) "Not enough free space on the receiving phone."
                else null
            },
            onResume = { r -> ui.post { if (g == gen) rxStart(r, true) } },   // a cut send that continues, or a device that was already allowed: no question, only its row
            onProgress = { p -> ui.post { if (g == gen && busy) { if (rows != null) { rows?.progress(p); rxNotify() } else progress(p) } } },
            onFinish = { r, res -> ui.post { try { if (g == gen) received(r, res) } catch (e: Throwable) { P2pDiag.add("receive: result screen failed: ${e.javaClass.simpleName} ${e.message}") } } },
            onRole = { _, role -> ui.post { if (g == gen) { closeRadar(); roleClash(role) } } },
            onState = { st, why -> if (st == P2pState.FAILED) ui.post { if (g == gen) { closeRadar(); status?.text = "Could not start receiving.\n" + (why ?: "unknown error"); setState("Failed", 3) } } })
        rxCodeBig?.text = receiver.shareCode.take(3) + " " + receiver.shareCode.drop(3)
        status?.text = if (rxCodeBig != null) "Type this code on the sending device. This ${a.deviceWord} is visible as \"$deviceName\"."
                       else "Code: ${receiver.shareCode.take(3)} ${receiver.shareCode.drop(3)}\nType it on the sending device. This ${a.deviceWord} is visible as \"$deviceName\"."
        try {
            receiver.start(); rx = receiver
            a.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } catch (e: Exception) {
            closeRadar()
            status?.text = "Could not start receiving: " + (e.message ?: "unknown error") + "\nClose the app completely and open it again."
        }
    }

    // ---------------- Phase 9: several devices send to this phone at the same time ----------------

    /** a device starts (accepted, already allowed, or continued after a cut). One device: the normal single view. Two or more: one row each. */
    private fun rxStart(r: P2pRequest, again: Boolean) {
        closeRadar()
        if (r.replaces.isNotEmpty()) { rxMeta.remove(r.replaces); rows?.remove(r.replaces) }
        rxMeta[r.id] = RxMeta(r)
        if (!busy) { start = SystemClock.elapsedRealtime(); setRunning(true) }
        else if (again && rxMeta.size == 1) start = SystemClock.elapsedRealtime()
        if (rxMeta.size >= 2 || rows != null) {
            enterRows()
            val tr = rows
            if (tr != null) { if (tr.has(r.id)) tr.resume(r.id, "Connected again\u2026") else tr.add(r.id, r.sender, r.peer, r.fromPc, if (again) "Connected again\u2026" else "Starting\u2026") }
        } else {
            status?.text = if (again) "Connected again to ${r.sender}\u2026" else "Receiving from ${r.sender}\u2026"
            setState("Transferring", 0); bar?.visibility = View.VISIBLE; bar?.progress = 0
        }
        rxNotify()
    }

    /** the second device started while the first still runs: the single card is replaced by one row per device */
    private fun enterRows() {
        if (rows != null) return
        val tr = TransferRows(a) { id -> askCancelRow(id) }
        rows = tr
        val card = rxCardView
        val at = if (card != null) host.indexOfChild(card) else -1
        card?.visibility = View.GONE
        val box = a.section()
        box.addView(text("Receiving from several devices", 17f, Theme.ink, true))
        box.addView(tr.view, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(10) })
        host.addView(box, if (at >= 0) at + 1 else host.childCount, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
        for (m in rxMeta.values) tr.add(m.req.id, m.req.sender, m.req.peer, m.req.fromPc, "Starting\u2026")
    }

    /** ONE notification for all devices (name and percent of each) */
    private fun rxNotify() {
        val tr = rows ?: return
        val tot = tr.totals()
        TransferService.updateAll(a.applicationContext, tr.lines(), if (tot.second > 0) (tot.first * 100 / tot.second).toInt() else 0, false)
    }

    private fun askCancelRow(id: String) {
        val m = rxMeta[id] ?: return
        a.showSheet("Stop receiving from ${m.req.sender}?", "Files that already arrived stay on this ${a.deviceWord}. The other devices keep going.",
            listOf(Triple("Stop this device", true, { cancelRow(id) }), Triple("Keep going", false, { })), danger = true)
    }

    private fun cancelRow(id: String) {
        val r = rx
        if (r != null && r.hasSession(id)) { r.cancelSession(id); return }   // the receiver then reports "cancelled" for this device only
        val m = rxMeta.remove(id) ?: return   // it was waiting for a reconnect: nothing is open any more, the row ends here
        rxEnded(m, P2pResult(3, "Cancelled on this ${a.deviceWord}."))
    }

    /** one device ended: only its row changes. When the last one ends, one summary of all of them. */
    private fun rxEnded(m: RxMeta, res: P2pResult) {
        val r = m.req
        record(r, res, false, r.sender, false)
        rxResults.add(Pair(r, res))
        val label = if (res.kind == 1) (if (res.failed > 0) "Done" else "Done") else if (res.kind == 3) "Cancelled" else "Failed"
        val tone = if (res.kind == 1) (if (res.failed > 0) 2 else 1) else if (res.kind == 3) 2 else 3
        val text = if (res.kind == 1) "${res.saved} file(s) saved" + (if (res.skipped > 0) ", ${res.skipped} already there" else "") + (if (res.failed > 0) ", ${res.failed} failed" else "")
                   else res.message.ifEmpty { if (res.kind == 3) "Stopped." else "It did not finish." }
        rows?.end(r.id, label, tone, text)
        if (rxMeta.isNotEmpty()) { rxNotify(); return }
        rxAllDone()
    }

    private fun rxAllDone() {
        try { dialog?.dismiss() } catch (e: Exception) { }
        if (busy) setRunning(false)
        a.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val list = ArrayList(rxResults)
        val good = list.count { it.second.kind == 1 }
        val bad = list.size - good
        val kind = if (good > 0) 1 else if (list.all { it.second.kind == 3 }) 3 else 2
        val notes = ArrayList<String>()
        for ((rq, rs) in list) {
            if (rs.kind != 1) notes.add(rq.sender + ": " + rs.message.ifEmpty { if (rs.kind == 3) "stopped" else "did not finish" })
            else for (n in rs.notes.take(3)) notes.add(rq.sender + ": " + n)
        }
        val agg = P2pResult(kind, if (kind == 1) "" else notes.firstOrNull() ?: "", list.sumOf { it.second.saved }, list.sumOf { it.second.skipped }, list.sumOf { it.second.failed } + bad, list.sumOf { it.second.bytes }, notes.take(20))
        TransferService.finished(a.applicationContext, if (kind == 1 && bad == 0) "Transfer completed" else "Transfer stopped", "${agg.saved} item(s) received from ${list.size} devices")
        lastFromPc = list.any { it.first.fromPc }
        showDone(agg, false, false, if (list.size == 1) list[0].first.sender else "${list.size} devices")
    }

    private var waiting: android.app.Dialog? = null

    /** Phase 7: a tap on a phone circle of the Receive radar. The other phone is asked (it then chooses files here); nothing is sent without its owner. */
    private fun askToSend(ip: String, rd: DeviceRadarView, key: String) {
        val name = deviceName.replace(":", " ")
        Thread {
            val ok = P2pPresence.ask(ip, name)
            ui.post {
                if (ok) { nearby?.markAsked(ip); rd.showName(key); android.widget.Toast.makeText(a, "Asked. Waiting for it to choose files.", android.widget.Toast.LENGTH_SHORT).show() }
                else android.widget.Toast.makeText(a, "Could not reach that phone.", android.widget.Toast.LENGTH_SHORT).show()
            }
        }.also { it.isDaemon = true }.start()
    }

    private fun closeRadar() { nearby?.stop(); nearby = null; try { waiting?.dismiss() } catch (e: Exception) { }; waiting = null }

    /** The waiting screen: a small radar in the middle. Back stops receiving. Laptops and Android phones can both send. */
    private fun showRadar(ips: List<String>) {
        closeRadar()
        val d = android.app.Dialog(a, android.R.style.Theme_DeviceDefault_NoActionBar)
        val rd = DeviceRadarView(a).apply { actionVerb = "Nearby device: "; scanning = ips.isNotEmpty() }
        rd.onChosen = { k -> if (k.startsWith("a")) askToSend(k.substring(1), rd, k) else rd.showName(k) }   // phone: ask it to send. Laptop: it finds this phone by itself, so a tap only shows its name
        recvRadar = rd
        val words = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; setPadding(a.dp(24), 0, a.dp(24), 0) }
        words.addView(a.label(if (ips.isEmpty()) "Not on a network" else "Ready to receive", 24f, Theme.ink, true).apply { gravity = Gravity.CENTER })
        words.addView(a.label(if (ips.isEmpty()) "Join Wi-Fi or turn on a hotspot, then open this again." else deviceName, 16f, Theme.acc, true).apply { gravity = Gravity.CENTER })
        if (ips.isNotEmpty()) words.addView(a.label("Tap a phone to ask it to send. A laptop that is searching finds this phone by itself.", 12f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 8))
        if (ips.isNotEmpty()) words.addView(a.label("Same Wi-Fi or hotspot. Not listed? Type " + ips.joinToString(" or "), 12f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 8))
        // a small radar with the words under it, in the middle of a plain screen
        val dm = a.resources.displayMetrics
        val size = minOf(a.dp(if (a.tablet) 340 else 300), dm.widthPixels - a.dp(48), (dm.heightPixels * 0.55f).toInt())
        val column = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER
            setPadding(0, a.dp(80), 0, a.dp(80))   // the same above and below: centred, and never under the Back button
            addView(rd, LinearLayout.LayoutParams(size, size))
            addView(words, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(24) })
        }
        val back = FrameLayout(a).apply {
            background = a.rip(GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Theme.card); setStroke(a.dp(1), Theme.line) })
            isClickable = true; contentDescription = "Back"; setOnClickListener { d.cancel() }
            addView(GlyphIcon(a, "chevron").apply { tint = Theme.ink; rotation = 180f; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, FrameLayout.LayoutParams(a.dp(20), a.dp(20), Gravity.CENTER))
        }
        d.setContentView(FrameLayout(a).apply {
            setBackgroundColor(Theme.bg)   // same grey as the home screen
            addView(android.widget.ScrollView(a).apply { isFillViewport = true; addView(column, FrameLayout.LayoutParams(-1, -2)) }, FrameLayout.LayoutParams(-1, -1))
            addView(back, FrameLayout.LayoutParams(a.dp(48), a.dp(48), Gravity.TOP or Gravity.START).also { it.setMargins(a.dp(16), a.dp(16), 0, 0) })
        })
        d.setOnCancelListener { nearby?.stop(); nearby = null; waiting = null; backTo() }
        d.window?.let { it.setLayout(-1, -1); it.statusBarColor = Theme.bg; it.navigationBarColor = Theme.bg }   // no grey bars around a pure black (OLED) screen
        d.show()
        waiting = d
        if (ips.isNotEmpty()) {
            val np = NearbyPhones { list -> if (waiting === d && recvRadar === rd) rd.update(list) }
            nearby = np; np.start()
        }
    }

    /** a new sender arrived while the "Transfer completed" screen was showing: the progress screen is built again around the receiver that is still listening */
    private fun rebuildReceiveScreen() {
        standbyUi = false; cancelDoneReturn(); pcDone = null
        val fromPc = rxFromPc
        screen("Ready to Receive") { stopReceiver(); if (fromPc) a.showHome() else showLinkType(true) }
        rxCodeBig = null   // a sender is already here: no pairing code card
        progressCard("devices", "phone", "From a phone or laptop to this ${a.deviceWord}")
        host.addView(a.dangerButton("Stop receiving") { if (busy) back() else backTo() })
    }

    private fun incoming(r: P2pRequest, decide: (Boolean) -> Unit) {
        status?.text = "Request from ${r.sender}. Waiting for your answer."
        setState("Waiting for approval", 1)
        var answered = false
        try { dialog?.dismiss() } catch (e: Exception) { }
        val dlg = android.app.Dialog(a)
        dlg.requestWindowFeature(android.view.Window.FEATURE_NO_TITLE)
        val rad = a.dp(ChatSheet.RADIUS_DP).toFloat()
        val box = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; setPadding(a.dp(20), a.dp(10), a.dp(20), a.dp(22))
            background = GradientDrawable().apply { cornerRadius = rad; setColor(Theme.sheet); setStroke(a.dp(1), Theme.line) }
        }

        // who is sending: logo tile (Windows laptop or Android) + name
        val fromWin = r.fromPc
        // the real logo of the other device: Windows four panes or the Android robot (64 dp)
        box.addView(BigLogoView(a, if (fromWin) "windows" else "android"), LinearLayout.LayoutParams(a.dp(64), a.dp(64)).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        box.addView(text(r.sender, 20f, Theme.ink, true).apply { gravity = Gravity.CENTER; setPadding(0, a.dp(12), 0, 0) })
        box.addView(text(if (r.migrate) "wants to move everything to this ${a.deviceWord}" else "wants to send you files", 14f, Theme.grey).apply { gravity = Gravity.CENTER })

        // three small facts: items, size, code
        val facts = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; setPadding(0, a.dp(16), 0, a.dp(4)) }
        fun chip(v: String, l: String) = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(a.dp(8), a.dp(12), a.dp(8), a.dp(12))
            background = GradientDrawable().apply { cornerRadius = a.dp(14).toFloat(); setColor(Theme.field) }
            addView(text(v, 17f, Theme.ink, true).apply { gravity = Gravity.CENTER }); addView(text(l, 11f, Theme.grey).apply { gravity = Gravity.CENTER })
        }
        facts.addView(chip(r.count.toString(), "items"), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
        facts.addView(chip(a.fmtBytes(r.bytes), "total size"), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6); it.marginEnd = a.dp(6) })
        if (r.code.isNotEmpty()) facts.addView(chip(r.code, "code on both screens"), LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
        box.addView(facts)

        // what is coming
        val list = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; setPadding(a.dp(16), a.dp(8), a.dp(16), a.dp(8))
            background = GradientDrawable().apply { cornerRadius = a.dp(16).toFloat(); setStroke(a.dp(1), Theme.line) }
        }
        if (r.migrate) {
            for (c in r.cats) list.addView(LinearLayout(a).apply {
                orientation = LinearLayout.HORIZONTAL; setPadding(0, a.dp(8), 0, a.dp(8))
                addView(text(P2pData.title(c.first), 14f, Theme.ink, true), LinearLayout.LayoutParams(0, -2, 1f))
                addView(text(c.second.toString() + "  \u2022  " + a.fmtBytes(c.third), 13f, Theme.grey))
            })
        } else {
            for (n in r.preview.take(5)) list.addView(LinearLayout(a).apply {
                orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(0, a.dp(8), 0, a.dp(8))
                addView(GlyphIcon(a, "folder").apply { tint = Theme.acc }, LinearLayout.LayoutParams(a.dp(18), a.dp(18)).also { it.marginEnd = a.dp(10) })
                addView(text(n, 14f, Theme.ink).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE }, LinearLayout.LayoutParams(0, -2, 1f))
            })
            if (r.count > 5) list.addView(text("and " + (r.count - 5) + " more\u2026", 13f, Theme.grey).apply { setPadding(0, a.dp(4), 0, a.dp(6)) })
        }
        box.addView(list, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(12) })

        val free = P2p.freeBytes()
        if (free >= 0 && r.bytes > free) box.addView(text("Only " + a.fmtBytes(free) + " is free on this ${a.deviceWord}. It may not all fit.", 13f, 0xFFF59E0B.toInt(), true).apply { setPadding(0, a.dp(12), 0, 0) })
        box.addView(text(if (r.migrate) "Files go into the same folders as on the old phone. Nothing is deleted or overwritten." else "Saved in " + SaveFolder.label(a) + ".", 12f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(0, a.dp(12), 0, a.dp(16)) })

        // two buttons side by side: Reject (red outline) and Accept (filled)
        val btns = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
        btns.addView(TextView(a).apply {
            this.text = "Decline"; textSize = a.ts(15f); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; setTextColor(0xFFDC2626.toInt()); setPadding(0, a.dp(14), 0, a.dp(14))
            background = GradientDrawable().apply { cornerRadius = a.dp(28).toFloat(); setStroke(a.dp(2), 0xFFDC2626.toInt()) }
            isClickable = true; setOnClickListener { if (!answered) { answered = true; dlg.dismiss(); decide(false) } }
        }, LinearLayout.LayoutParams(0, a.dp(52), 1f).also { it.marginEnd = a.dp(6) })
        btns.addView(TextView(a).apply {
            this.text = "Accept"; textSize = a.ts(15f); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; setTextColor(Theme.onAcc); setPadding(0, a.dp(14), 0, a.dp(14))
            background = GradientDrawable().apply { cornerRadius = a.dp(26).toFloat(); setColor(Theme.acc) }   // solid accent, like Windows
            isClickable = true
            setOnClickListener {
                if (!answered) {
                    answered = true; dlg.dismiss()
                    rxStart(r, false)
                    decide(true)
                }
            }
        }, LinearLayout.LayoutParams(0, a.dp(52), 1f).also { it.marginStart = a.dp(6) })
        box.addView(btns)

        val scroll = android.widget.ScrollView(a).apply { addView(box); isVerticalScrollBarEnabled = false }
        dlg.setContentView(scroll)
        dlg.setCancelable(false)
        dlg.window?.apply {
            setBackgroundDrawable(android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT)); setGravity(Gravity.CENTER); setLayout(minOf(a.dp(640), a.resources.displayMetrics.widthPixels), -2); setDimAmount(0.6f)
            attributes = attributes.also { it.windowAnimations = android.R.style.Animation_InputMethod }
        }
        dlg.show()
        Theme.blur(dlg.window)
        dlg.window?.setLayout(minOf(a.dp(480), a.resources.displayMetrics.widthPixels - a.dp(32)), -2)
        dialog = dlg
    }

    private fun record(r: P2pRequest?, res: P2pResult, sending: Boolean, device: String, full: Boolean) {
        val state = if (res.kind == 1) "Completed" else if (res.kind == 3) "Cancelled" else "Failed"
        val d = StringBuilder("${res.saved} saved, ${res.skipped} already there, ${res.failed} failed  •  " + a.fmtBytes(res.bytes))
        if (res.message.isNotEmpty()) d.append("\n").append(res.message)
        for (n in res.notes) d.append("\n").append(n)
        val dir = if (sending) "Sent to Android" else if (r?.fromPc == true) "Received from PC" else "Received from Android"
        TransferHistory.add(a.applicationContext, state, if (full) "Full migration" else "Files", device, d.toString(), dir)
    }

    private fun received(r: P2pRequest?, res: P2pResult) {
        val rid = r?.id ?: ""
        if (r != null && rid.isNotEmpty()) {
            val meta = rxMeta.remove(rid)
            if (meta == null && (rxMeta.isNotEmpty() || rows != null)) {
                // a device that was never accepted here (refused, busy, no space) while others keep going: only a short note, the running transfers are not touched
                if (res.message.isNotEmpty()) android.widget.Toast.makeText(a, r.sender + ": " + res.message, android.widget.Toast.LENGTH_LONG).show()
                return
            }
            if (meta != null && rows != null) {
                if (res.kind == 2 && r.resumable && rx?.isListening == true) {   // cut, but it may come back by itself: the row waits
                    rxMeta[rid] = meta
                    rows?.pause(rid, "Connection lost. Waiting for it to connect again\u2026"); rxNotify()
                    return
                }
                rxEnded(meta, res)
                return
            }
        }
        try { dialog?.dismiss() } catch (e: Exception) { }
        val was = busy
        if (busy) setRunning(false)
        a.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (!was) { status?.text = res.message + "\n\nStill waiting for a transfer."; return }
        val full = r?.migrate == true
        record(r, res, false, r?.sender ?: "Another device", full)
        if ((full || r?.resumable == true) && res.kind == 2 && rx?.isListening == true) {
            // keep listening: the old phone reconnects by itself and files that arrived are skipped
            a.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            bar?.visibility = View.GONE; fileLine?.text = ""
            status?.text = res.message + "\n\nWaiting for the other device to connect again. Keep this screen open."
            setState("Paused: waiting to reconnect", 1)
            return
        }
        TransferService.finished(a.applicationContext, if (res.kind == 1) "Transfer completed" else "Transfer stopped", "${res.saved} item(s) received")
        lastFromPc = r?.fromPc == true
        showDone(res, false, full, r?.sender ?: "the other device")
    }

    /** Transfer of a few files finished without problems: a big green tick, then back to Home by itself (a new sender cancels that) */
    private fun showSimpleDone(res: P2pResult, sending: Boolean, device: String) {
        cancelDoneReturn()
        screen("Transfer completed") { cancelDoneReturn(); standbyUi = false; stopReceiver(); showMenu() }
        (host.getChildAt(0) as? TextView)?.apply { gravity = Gravity.CENTER; setPadding(0, 0, 0, a.dp(4)) }
        val col = 0xFF16A34A.toInt()
        val badge = FrameLayout(a).apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor((col and 0x00FFFFFF) or 0x22000000) }
            addView(FrameLayout(a).apply {
                background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(col) }
                addView(GlyphIcon(a, "check").apply { tint = android.graphics.Color.WHITE }, FrameLayout.LayoutParams(a.dp(60), a.dp(60), Gravity.CENTER))
            }, FrameLayout.LayoutParams(a.dp(120), a.dp(120), Gravity.CENTER))
        }
        host.addView(badge, 0, LinearLayout.LayoutParams(a.dp(170), a.dp(170)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(36); it.bottomMargin = a.dp(10) })
        try {
            if (reducedMotion(a)) { badge.scaleX = 1f; badge.scaleY = 1f; badge.alpha = 1f } else {
                badge.scaleX = 0.5f; badge.scaleY = 0.5f; badge.alpha = 0f
                badge.animate().scaleX(1f).scaleY(1f).alpha(1f).setDuration(520L).setInterpolator(Motion.settle).withLayer().start()
            }
        } catch (e: Exception) { badge.scaleX = 1f; badge.scaleY = 1f; badge.alpha = 1f }
        val who = if (device.isNotEmpty()) device else "the other device"
        host.addView(text(if (sending) "Sent to $who" else "${res.saved} file(s) received from $who", 16f, Theme.ink, true).apply { gravity = Gravity.CENTER })
        if (!sending) host.addView(text("Saved in " + SaveFolder.label(a), 13f, Theme.grey).apply { gravity = Gravity.CENTER })
        if (!sending) host.addView(a.primaryButton("View received files") {
            try { a.startActivity(Intent(DownloadManager.ACTION_VIEW_DOWNLOADS)) } catch (e: Exception) { }
        }, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(24); it.bottomMargin = a.dp(8) })
        host.addView(a.ghostButton("Done") { cancelDoneReturn(); try { stopAll() } catch (t: Throwable) { P2pDiag.add("done stop: " + t.javaClass.simpleName) }; try { a.showHome() } catch (t: Throwable) { P2pDiag.add("done home: " + t.javaClass.simpleName) } }, LinearLayout.LayoutParams(-1, -2).also { if (sending) it.topMargin = a.dp(24) })
        // this runs 4 seconds after the tick, by itself: an error here used to close the whole app, so it can never leave this block
        val r = Runnable { doneReturn = null; try { stopAll() } catch (t: Throwable) { P2pDiag.add("auto return stop: " + t.javaClass.simpleName + " " + t.message) }; try { a.showHome() } catch (t: Throwable) { P2pDiag.add("auto return home: " + t.javaClass.simpleName + " " + t.message) } }
        doneReturn = r; ui.postDelayed(r, 4000L)
    }

    /** some files were not saved and the phones do not say which, so the whole list stays for another try */
    private fun keptListLine() {
        host.addView(text("Some files were not saved. Your list is kept, so you can try again.", 13f, Theme.grey))
    }

    private fun showDone(res: P2pResult, sending: Boolean, full: Boolean, device: String) {
        if (sending) TaskNotify.show(a.applicationContext, if (res.kind == 1) "Transfer sent" else "Transfer stopped", if (device.isNotEmpty()) "To $device" else "Finished")
        if (sending || full) stopReceiver() else { closeRadar(); standbyUi = true }   // some files: keep listening for the next sender
        // some files, all fine: one calm green tick (a full migration keeps its detailed report below)
        if (!full && res.kind == 1 && res.failed == 0 && res.saved > 0) { showSimpleDone(res, sending, device); return }
        val secs = maxOf(1L, (SystemClock.elapsedRealtime() - start) / 1000)
        val title = if (res.kind == 1) { if (res.failed > 0) "Finished with some problems" else "Transfer Completed!" } else if (res.kind == 3) "Transfer cancelled" else "Transfer failed"
        screen(title) { cancelDoneReturn(); standbyUi = false; stopReceiver(); showMenu() }
        val arrivalTarget = host.childCount
        // check mark + title centred, then the numbers with no box, like the other redesigned screens
        (host.getChildAt(0) as? TextView)?.apply { gravity = Gravity.CENTER; setPadding(0, 0, 0, a.dp(4)) }
        val ok = res.kind == 1 && res.failed == 0
        val badgeCol = if (res.kind == 1) (if (ok) 0xFF16A34A.toInt() else 0xFFF59E0B.toInt()) else if (res.kind == 3) 0xFFF59E0B.toInt() else 0xFFDC2626.toInt()
        val badge = FrameLayout(a).apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor((badgeCol and 0x00FFFFFF) or 0x22000000) }
            addView(FrameLayout(a).apply {
                background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(badgeCol) }
                addView(if (ok) GlyphIcon(a, "check").apply { tint = android.graphics.Color.WHITE } else TextView(a).apply { text = "!"; textSize = a.ts(30f); gravity = Gravity.CENTER; setTypeface(null, Typeface.BOLD); setTextColor(android.graphics.Color.WHITE) },
                    FrameLayout.LayoutParams(a.dp(40), a.dp(40), Gravity.CENTER))
            }, FrameLayout.LayoutParams(a.dp(76), a.dp(76), Gravity.CENTER))
        }
        host.addView(badge, 0, LinearLayout.LayoutParams(a.dp(110), a.dp(110)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(10); it.bottomMargin = a.dp(6) })
        try {   // the badge settles in with a soft curve (no bounce) (the phone's "remove animations" setting skips it)
            if (reducedMotion(a)) { badge.scaleX = 1f; badge.scaleY = 1f; badge.alpha = 1f } else {
                badge.scaleX = 0.6f; badge.scaleY = 0.6f; badge.alpha = 0f
                badge.animate().scaleX(1f).scaleY(1f).alpha(1f).setDuration(520L).setInterpolator(Motion.settle).withLayer().start()
            }
        } catch (e: Exception) { badge.scaleX = 1f; badge.scaleY = 1f; badge.alpha = 1f }
        // the other device: real Windows logo for a laptop, the Android robot for a phone / tablet (64 dp)
        host.addView(BigLogoView(a, if (!sending && lastFromPc) "windows" else "android"), LinearLayout.LayoutParams(a.dp(64), a.dp(64)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(8); it.bottomMargin = a.dp(8) })
        host.addView(text(if (sending) "Sent to $device" else "Received from $device", 16f, Theme.ink, true).apply { gravity = Gravity.CENTER })
        val sub = (if (res.message.isNotEmpty()) res.message + "\n" else "") +
            (if (!sending) (if (full) "Files are in the same folders as on the old phone." else "Saved in " + SaveFolder.label(a) + ".") else "")
        if (sub.isNotBlank()) host.addView(text(sub.trim(), 13f, Theme.grey).apply { gravity = Gravity.CENTER })
        val pillText = if (res.kind == 1) (if (res.failed > 0) "Completed with problems" else "Completed") else if (res.kind == 3) "Cancelled" else "Failed"   // Phase B6
        host.addView(text(pillText, 12f, badgeCol, true).apply { gravity = Gravity.CENTER; setPadding(a.dp(12), a.dp(4), a.dp(12), a.dp(4)); background = GradientDrawable().apply { cornerRadius = a.dp(12).toFloat(); setColor((badgeCol and 0x00FFFFFF) or 0x22000000) } },
            LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(8) })
        // every number below is measured on this phone: counted items, bytes, wall-clock time
        fun tile(value: String, label: String): LinearLayout = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(0, a.dp(12), 0, a.dp(12))
            background = GradientDrawable().apply { cornerRadius = a.dp(16).toFloat(); setColor(Theme.field) }
            addView(text(value, 18f, Theme.ink, true).apply { gravity = Gravity.CENTER }); addView(text(label, 12f, Theme.grey).apply { gravity = Gravity.CENTER })
        }
        val avgSpeed = if (res.bytes > 0 && secs >= 1) a.fmtBytes(res.bytes / secs) + "/s" else "\u2014"
        val peakSpeed = if (meterPeak > 0L) a.fmtBytes(meterPeak) + "/s" else "\u2014"
        val grid = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        fun line(vararg t: LinearLayout) { val r = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }; for (x in t) r.addView(x, LinearLayout.LayoutParams(0, -2, 1f).also { it.setMargins(a.dp(6), a.dp(6), a.dp(6), a.dp(6)) }); grid.addView(r) }
        line(tile(res.saved.toString(), if (sending) "Files sent" else "Files saved"), tile(a.fmtBytes(res.bytes), "Data"), tile(a.fmtTime(secs), "Duration"))
        line(tile(avgSpeed, "Average speed"), tile(peakSpeed, "Peak speed"), tile(res.failed.toString(), "Failed"))
        if (res.skipped > 0) line(tile(res.skipped.toString(), "Already there"))
        host.addView(grid, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(16); it.bottomMargin = a.dp(12) })
        if (res.kind != 1 && full) card("To continue", "Start the same transfer again. Files that already arrived are skipped.")
        // the extra facts are behind a small button, so the normal user sees a calm screen
        val more = StringBuilder()
        if (res.skipped > 0) more.append("Already there: ${res.skipped}\n")
        for (n in res.notes) more.append(n).append("\n")
        if (full) more.append("Not moved: SMS, app data and logins (for example chats inside apps), Wi-Fi passwords and phone settings. Sign in to your accounts again on the new phone.\n")
        val moreText = more.toString().trim()
        if (!sending) {
            if (full && (P2pData.appsDir(a).listFiles()?.size ?: 0) > 0) host.addView(a.primaryButton("Install received apps") { showApps() }, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
            if (!full) host.addView(a.primaryButton("View received files") {
                try { a.startActivity(Intent(DownloadManager.ACTION_VIEW_DOWNLOADS)) } catch (e: Exception) { }
            }, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
        }
        // the two follow-up actions share one row, so the screen has a single main button
        val more2 = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
        val again = a.ghostButton(if (sending) "Send more files" else "Receive more files") { if (sending) { if (full) showOldPhone() else showSendFiles() } else showReceive(false) }
        val home = a.ghostButton("Back to Home") { stopAll(); a.showHome() }
        more2.addView(again, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
        more2.addView(home, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })   // 12 dp between the two
        host.addView(more2)
        if (!sending && res.kind == 1 && res.saved > 0 && arrivalTarget < host.childCount) arrive(host.getChildAt(arrivalTarget))
        if (moreText.isNotEmpty()) {
            val dv = text(moreText, 12f, Theme.grey).apply { visibility = View.GONE }
            host.addView(TextView(a).apply {
                this.text = "Details"; textSize = a.ts(13f); setTextColor(Theme.acc); setTypeface(null, Typeface.BOLD); setPadding(a.dp(16), a.dp(12), a.dp(16), a.dp(12)); isClickable = true
                setOnClickListener { val on = dv.visibility != View.VISIBLE; dv.visibility = if (on) View.VISIBLE else View.GONE; this.text = if (on) "Hide details" else "Details" }
            }, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.END })
            host.addView(dv)
        }
    }

    // files arrived on this phone: the result card rises into place on the Windows decelerate curve (no particles, no bounce)
    private fun arrive(t: View) {
        if (reducedMotion(a)) return
        try {
            t.alpha = 0f; t.translationY = a.dp(24).toFloat(); t.scaleX = 0.97f; t.scaleY = 0.97f
            t.pivotX = 0f; t.pivotY = 0f
            t.post {
                t.pivotX = t.width / 2f; t.pivotY = t.height / 2f
                t.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f).setDuration(480L).setInterpolator(Motion.settle).withLayer().start()
            }
        } catch (e: Exception) { t.alpha = 1f; t.translationY = 0f; t.scaleX = 1f; t.scaleY = 1f }
    }

    // ---------------- received apps ----------------
    private fun showApps() {
        screen("Received apps") { showMenu() }
        permCard("Permission", listOf(installNeed()))
        val dirs = P2pData.appsDir(a).listFiles()?.filter { it.isDirectory } ?: emptyList()
        if (dirs.isEmpty()) card("No apps waiting", "")
        for (d in dirs) {
            val label = try { java.io.File(d, "label.txt").readText() } catch (e: Exception) { d.name }
            val installed = try { a.packageManager.getPackageInfo(d.name, 0); true } catch (e: PackageManager.NameNotFoundException) { false }
            card(label, if (installed) "Installed on this ${a.deviceWord}" else "Not installed yet") {
                // the copied installer is the version from the OLD phone: the Play Store knows if a newer version supports this phone
                addView(a.ghostButton("Get the latest version (Play Store)") {
                    ChatSheet.Builder(a).setTitle("Update $label?").setMessage("The copied app is the version from your old phone. The Play Store can give you the latest version that supports this ${a.deviceWord}. Open the Play Store page?")
                        .setPositiveButton("Open Play Store") { _, _ ->
                            try { a.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("market://details?id=" + d.name)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
                            catch (e: Exception) { try { a.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://play.google.com/store/apps/details?id=" + d.name))) } catch (e2: Exception) { } }
                        }.setNegativeButton("Not now", null).show()
                })
                if (!installed) addView(a.ghostButton("Install") {
                    val app = a.applicationContext
                    Thread {
                        try { P2pData.install(app, d) }
                        catch (e: Exception) { ui.post { ChatSheet.Builder(a).setTitle("Could not install").setMessage(e.message ?: "Unknown error").setPositiveButton("OK", null).show() } }
                    }.start()
                })
            }
        }
        host.addView(a.ghostButton("Refresh list") { showApps() })
        if (dirs.isNotEmpty()) host.addView(a.dangerButton("Delete the received app files") {
            ChatSheet.Builder(a).setTitle("Delete app files?").setMessage("Installed apps stay. Only the copied installer files are removed.")
                .setPositiveButton("Delete") { _, _ -> P2pData.appsDir(a).deleteRecursively(); showMenu() }.setDanger(true).setNegativeButton("Keep", null).show()
        })
        backButton()
    }

    // ---------------- send chosen files ----------------
    /** "Send by category" for the laptop: same browser, the chosen files go back to the caller */
    fun browseForLaptop(onBack: () -> Unit, onDone: (List<P2pItem>) -> Unit) {
        pcBack = onBack; pcDone = onDone; migrate = false; picked.clear()
        if (P2pData.hasFiles(a)) { scan(false); return }
        screen("Choose files for the laptop") { pcBack() }
        permCard("Permission needed", listOf(filesNeed()))
        host.addView(a.primaryButton("Continue") { if (P2pData.hasFiles(a)) scan(false) })
        backButton()
    }

    private fun leaveSelect(full: Boolean) { if (pcDone != null) pcBack() else if (full) showOldPhone() else showSendFiles() }

    /** files that came in through "Share > Move It": they are already chosen, the person only connects the other phone */
    fun sendShared(uris: List<Uri>) {
        linkRecv = false; picked.clear(); fromShare = true; selectBack = null
        val res = SendSelection.readUris(a.contentResolver, uris)
        SendSelection.merge(res.first)
        showSendFiles()
        if (res.second > 0) android.widget.Toast.makeText(a, "${res.second} file(s) skipped: unreadable or still in the cloud (not on this ${a.deviceWord}).", android.widget.Toast.LENGTH_LONG).show()
    }

    /** Phase B2: the files were chosen on the first Send screen and "Android" was tapped: straight to finding the other phone, nothing is chosen twice */
    fun sendSelected() {
        linkRecv = false; migrate = false; fromShare = true
        selectBack = { a.showSendDiscovery() }
        showConnect(ArrayList(picked), { a.showSendDiscovery() })   // Phase B3: Back returns to the device search, the files stay chosen
    }

    /** Phase B3: an Android device was tapped on the discovery screen: straight to sending, no second search and no second tap. The 4-digit code is still shown on both phones. */
    fun sendSelectedTo(f: P2pFound) = startSelected { items, code -> send(f, items, code) }

    /** Phase 9: the person ticked several phones on the device search: the chosen files go to all of them at the same time */
    fun sendSelectedToMany(list: List<P2pFound>) {
        if (list.isEmpty()) return
        if (list.size == 1) { sendSelectedTo(list[0]); return }
        linkRecv = false; migrate = false; fromShare = true
        selectBack = { a.showSendDiscovery() }
        sendMany(list, ArrayList(picked))
    }

    /** One connection, one row and one Cancel per phone. A phone that declines, fails or is cancelled does not stop the others. */
    private fun sendMany(targets: List<P2pFound>, items: List<P2pItem>) {
        stopReceiver(); stopFind.set(true)
        cancel = AtomicBoolean(false)
        screen("Sending") { if (busy) back() else a.showSendDiscovery() }
        manyTx.clear()
        host.addView(text("${items.size} item(s), " + a.fmtBytes(items.sumOf { it.size }) + " to ${targets.size} devices. Each phone shows its own request.", 13f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(8)) })
        val tr = TransferRows(a) { id -> askCancelTx(id) }
        manyRows = tr
        val box = a.section()
        box.addView(text("Sending to several devices", 17f, Theme.ink, true))
        box.addView(tr.view, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(10) })
        host.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(12) })
        val all = a.dangerButton("Cancel all transfers") { if (busy) back() else a.showSendDiscovery() }
        manyBtn = all; host.addView(all)
        start = SystemClock.elapsedRealtime(); setRunning(true)
        val app = a.applicationContext
        val g = gen
        for ((i, f) in targets.withIndex()) {
            val id = "t$i"
            val tx = Tx(f); manyTx[id] = tx
            tr.add(id, f.name, f.ip, false, "Connecting\u2026")
            Thread {
                // a cancel closes the socket under this thread: whatever that throws becomes a normal "cancelled" / "failed" result, never a crash
                val res = try {
                    P2pSender.sendWithRetry(app, f.ip, f.port, deviceName, false, "", items, tx.stop, { tx.sock = it },
                        { s -> ui.post { try { if (g == gen) tr.status(id, s) } catch (e: Exception) { } } },
                        { p -> p.id = id; ui.post { try { if (g == gen && busy) { tr.progress(p); manyNotify(tr) } } catch (e: Exception) { } } })
                } catch (e: Throwable) {
                    if (tx.stop.get()) P2pResult(3, "Transfer cancelled.") else P2pResult(2, e.message ?: "The connection was interrupted.")
                }
                ui.post { try { if (g == gen) manyEnded(id, tx, res, items) } catch (e: Exception) { P2pDiag.add("send: result screen failed: ${e.javaClass.simpleName} ${e.message}") } }
            }.also { it.isDaemon = true }.start()
        }
    }

    private fun manyNotify(tr: TransferRows) {
        val tot = tr.totals()
        TransferService.updateAll(a.applicationContext, tr.lines(), if (tot.second > 0) (tot.first * 100 / tot.second).toInt() else 0, true)
    }

    private fun askCancelTx(id: String) {
        val tx = manyTx[id] ?: return
        if (tx.res != null) return
        a.showSheet("Stop sending to ${tx.f.name}?", "The other phones keep going.",
            listOf(Triple("Stop this phone", true, { tx.stop.set(true); try { tx.sock?.close() } catch (e: Exception) { } }), Triple("Keep going", false, { })), danger = true)
    }

    private fun manyEnded(id: String, tx: Tx, res: P2pResult, items: List<P2pItem>) {
        tx.res = res
        record(null, res, true, tx.f.name, false)
        val cancelled = res.kind == 3 && res.message.lowercase().contains("cancel")
        manyRows?.end(id, if (res.kind == 1) "Sent" else if (cancelled) "Cancelled" else if (res.kind == 3) "Declined" else "Failed",
            if (res.kind == 1) 1 else if (res.kind == 3) 2 else 3,
            if (res.kind == 1) "${res.saved} item(s) saved" + (if (res.skipped > 0) ", ${res.skipped} already there" else "") + (if (res.failed > 0) ", ${res.failed} failed" else "") else friendlyFail(res, tx.f.name))
        if (manyTx.values.any { it.res == null }) { manyRows?.let { manyNotify(it) }; return }
        manyAllDone(items)
    }

    private fun manyAllDone(items: List<P2pItem>) {
        if (busy) setRunning(false)
        manyBtn?.let { host.removeView(it) }; manyBtn = null
        val all = manyTx.values.toList()
        val bad = all.filter { it.res?.kind != 1 }
        val app = a.applicationContext
        TransferService.finished(app, if (bad.isEmpty()) "Transfer completed" else "Transfer stopped", "Sent to ${all.size - bad.size} of ${all.size} devices")
        if (bad.isEmpty()) {
            val failed = all.sumOf { it.res?.failed ?: 0 }
            if (failed == 0) picked.clear()
            val agg = P2pResult(1, "", all.sumOf { it.res?.saved ?: 0 }, all.sumOf { it.res?.skipped ?: 0 }, 0, all.sumOf { it.res?.bytes ?: 0L })
            showDone(agg, true, false, "${all.size} devices")
            if (failed > 0) keptListLine()
            return
        }
        // some phones did not get it: this screen stays (the rows say why) and offers to try those again
        host.addView(text("Sent to ${all.size - bad.size} of ${all.size} devices.", 15f, Theme.ink, true).apply { setPadding(a.dp(2), 0, 0, 0) })
        host.addView(a.primaryButton(if (bad.size == 1) "Try again for ${bad[0].f.name}" else "Try again for the ${bad.size} that did not get it") { sendMany(bad.map { it.f }, items) })
        host.addView(a.ghostButton("Back to devices") { a.showSendDiscovery() })
        host.addView(a.ghostButton("Done") { stopAll(); a.showHome() })
    }

    /** Phase B3: the address of an Android device typed on the discovery screen */
    fun sendSelectedAddress(ip: String) = startSelected { items, code -> send(P2pFound(ip, ip, P2p.TCP_PORT), items, code) }

    /** Phase B3: a Move It phone QR code (moveitp2p://) scanned on the discovery screen. False = it is not such a code. */
    fun sendSelectedQr(text: String): Boolean {
        val u = Uri.parse(text)
        val ip = u.host
        if (u.scheme != "moveitp2p" || ip == null) return false
        val ssid = u.getQueryParameter("ssid"); val pass = u.getQueryParameter("pass")
        val port = if (u.port > 0) u.port else P2p.TCP_PORT
        startSelected { items, code ->
            if (ssid != null && pass != null) {
                hint?.text = "Joining Wi-Fi Direct. Android may ask you to confirm\u2026"
                P2pDirect.join(a, ssid, pass) { ok, why -> if (ok) send(P2pFound("the other phone", ip, port), items, code) else hint?.text = why }
            } else send(P2pFound("the other phone", ip, port), items, code)
        }
        return true
    }

    private fun startSelected(auto: (List<P2pItem>, String) -> Unit) {
        linkRecv = false; migrate = false; fromShare = true
        selectBack = { a.showSendDiscovery() }
        showConnect(ArrayList(picked), { a.showSendDiscovery() }, auto)
    }

    private var fromShare = false   // the files came in through "Share > Move It": Back goes to the connection type, not to "What would you like to send?"
    private var selectBack: (() -> Unit)? = null   // Phase B2: where Back goes from the file screen when the files were chosen on the first Send screen

    /** Phase B2: the file-selection screen (SendSelectUi). Same list as the first Send screen: files are never asked for twice. */
    private fun showSendFiles() {
        stopReceiver(); migrate = false; pcDone = null   // the waiting receiver of the menu is not needed while files are chosen
        val sb = selectBack
        screen("Send Files") { if (sb != null) sb() else if (fromShare) showLinkType(linkRecv) else showSenderChoice() }
        SendSelectUi(a, host, onContinue = { showConnect(ArrayList(it)) }, onCancel = { SendSelection.clear(); stopAll(); a.showHome() }).build()
        backButton()
    }

    private fun openFolderPicker() {
        try {
            @Suppress("DEPRECATION")
            a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_FOLDER)
        } catch (e: Exception) { pickedLine?.text = "Could not open the folder chooser." }
    }

    /** the person chose a folder: every file inside it (also in sub-folders) is added, with its folder path so the other device keeps the same structure */
    fun onFolderPicked(resultCode: Int, data: Intent?) {
        if (resultCode != Activity.RESULT_OK) return
        val tree = data?.data ?: return
        try { a.contentResolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (e: Exception) { }
        pickedLine?.text = "Reading the folder…"
        Thread {
            val found = ArrayList<P2pItem>(); var skipped = 0
            fun walk(docId: String, rel: String) {
                val kids = DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
                try {
                    a.contentResolver.query(kids, arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME, DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED), null, null, null)?.use { c ->
                        while (c.moveToNext()) {
                            val id = c.getString(0); val nm = c.getString(1) ?: "file"
                            if (c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR) { walk(id, if (rel.isEmpty()) nm else "$rel/$nm"); continue }
                            val size = if (c.isNull(3)) -1L else c.getLong(3)
                            if (size < 0 || picked.size + found.size >= P2p.MAX_ITEMS) { skipped++; continue }
                            found.add(P2pItem("other", P2p.cleanName(nm), rel, size, if (c.isNull(4)) 0L else c.getLong(4), uri = DocumentsContract.buildDocumentUriUsingTree(tree, id)))
                        }
                    }
                } catch (e: Exception) { skipped++ }
            }
            var rootName = "Folder"
            try {
                val rootId = DocumentsContract.getTreeDocumentId(tree)
                a.contentResolver.query(DocumentsContract.buildDocumentUriUsingTree(tree, rootId), arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c -> if (c.moveToFirst() && !c.isNull(0)) rootName = P2p.cleanName(c.getString(0)) }
                walk(rootId, rootName)
            } catch (e: Exception) { skipped++ }
            ui.post {
                picked.addAll(found); refreshPicked()
                if (skipped > 0) pickedLine?.text = pickedLine?.text.toString() + "\n$skipped item(s) skipped: unreadable or still in the cloud."
                else if (found.isEmpty()) pickedLine?.text = "That folder has no files."
            }
        }.start()
    }

    /** the chosen files one by one, each can be taken out of the selection (first 100 are listed) */
    private fun showPicked() {
        screen("Chosen files") { showSendFiles() }
        if (picked.isEmpty()) {
            card("No files chosen yet", "Go back and choose files.")
        } else {
            card(picked.size.toString() + " file(s)", a.fmtBytes(picked.sumOf { it.size }) + " in total")
            for (item in picked.take(100)) {
                card(item.name, a.fmtBytes(item.size)) {
                    addView(a.ghostButton("Remove") { picked.remove(item); showPicked() })
                }
            }
            if (picked.size > 100) host.addView(text("Only the first 100 are listed. Use Clear selection to start again.", 12f, Theme.grey))
        }
        backButton()
    }

    private var previewBox: LinearLayout? = null

    private fun refreshPicked() {
        pickedLine?.text = if (picked.isEmpty()) "Nothing selected yet." else "${picked.size} file(s) selected, " + a.fmtBytes(picked.sumOf { it.size })
        val box = previewBox ?: return
        box.removeAllViews()
        for (item in picked.take(30)) box.addView(previewRow(item), LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(8) })
        if (picked.size > 30) box.addView(text("and ${picked.size - 30} more file(s)", 12f, Theme.grey))
    }

    /** one chosen file: small preview (picture or video frame, otherwise its type), name, size and a remove button */
    private fun previewRow(item: P2pItem): View {
        val row = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val ext = item.name.substringAfterLast('.', "").take(4).uppercase()
        val thumb = ImageView(a).apply {
            scaleType = ImageView.ScaleType.CENTER_CROP; clipToOutline = true
            background = GradientDrawable().apply { cornerRadius = a.dp(10).toFloat(); setColor(Theme.field) }
        }
        val frame = FrameLayout(a)
        frame.addView(thumb, FrameLayout.LayoutParams(a.dp(48), a.dp(48)))
        val tag = text(if (ext.isEmpty()) "FILE" else ext, 11f, Theme.grey, true).apply { gravity = Gravity.CENTER }
        frame.addView(tag, FrameLayout.LayoutParams(a.dp(48), a.dp(48)))
        val u = item.uri
        if (u != null && Build.VERSION.SDK_INT >= 29) Thread {
            try {
                val bmp: Bitmap = a.contentResolver.loadThumbnail(u, Size(144, 144), null)
                a.runOnUiThread { thumb.setImageBitmap(bmp); tag.visibility = View.GONE }
            } catch (e: Exception) { }
        }.start()
        row.addView(frame, LinearLayout.LayoutParams(a.dp(48), a.dp(48)).also { it.marginEnd = a.dp(12) })
        val tx = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        tx.addView(text(item.name, 14f, Theme.ink).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE })
        tx.addView(text(a.fmtBytes(item.size), 12f, Theme.grey))
        row.addView(tx, LinearLayout.LayoutParams(0, -2, 1f))
        row.addView(android.widget.FrameLayout(a).apply {
            contentDescription = "Remove from the list"; isClickable = true; setOnClickListener { picked.remove(item); refreshPicked() }
            addView(GlyphIcon(a, "close").apply { tint = Theme.grey }, android.widget.FrameLayout.LayoutParams(a.dp(18), a.dp(18), android.view.Gravity.CENTER))
        }, LinearLayout.LayoutParams(a.dp(44), a.dp(40)))
        return row
    }

    /** drag and drop from another app (split-screen or a floating window) */
    private fun onDrop(ev: DragEvent): Boolean {
        when (ev.action) {
            DragEvent.ACTION_DRAG_STARTED -> return ev.clipDescription != null
            DragEvent.ACTION_DROP -> {
                val cd = ev.clipData ?: return false
                try { a.requestDragAndDropPermissions(ev) } catch (e: Exception) { }
                val uris = ArrayList<Uri>()
                for (i in 0 until cd.itemCount) cd.getItemAt(i).uri?.let { uris.add(it) }
                addUris(uris)
                return true
            }
        }
        return true
    }

    private fun openPicker() {
        try {
            val i = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true) }
            @Suppress("DEPRECATION")
            a.startActivityForResult(i, REQ_PICK)
        } catch (e: Exception) { pickedLine?.text = "Could not open the file chooser." }
    }

    fun onPicked(resultCode: Int, data: Intent?) {
        if (resultCode != Activity.RESULT_OK || data == null) return
        val uris = ArrayList<Uri>()
        val cd = data.clipData
        if (cd != null) { for (i in 0 until cd.itemCount) uris.add(cd.getItemAt(i).uri) } else data.data?.let { uris.add(it) }
        addUris(uris)
    }

    private fun addUris(uris: List<Uri>) {
        var left = 0
        for (u in uris) {
            if (picked.any { it.uri == u }) continue
            var name = if (u.scheme == "file") u.lastPathSegment ?: "file" else "file"; var size = -1L
            try {
                a.contentResolver.query(u, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        if (!c.isNull(0)) name = c.getString(0)
                        if (!c.isNull(1)) size = c.getLong(1)
                    }
                }
            } catch (e: Exception) { }
            if (size < 0) { try { a.contentResolver.openFileDescriptor(u, "r")?.use { size = it.statSize } } catch (e: Exception) { } }
            if (size < 0 || picked.size >= P2p.MAX_ITEMS) { left++; continue }
            picked.add(P2pItem("other", P2p.cleanName(name), "", size, uri = u))
        }
        refreshPicked()
        if (left > 0) pickedLine?.text = pickedLine?.text.toString() + "\n$left file(s) skipped: unreadable, still in the cloud (not on this ${a.deviceWord}), or too many files at once."
    }

    private fun showBrowse() {
        screen("Browse by category") { showSendFiles() }
        if (!P2pData.hasFiles(a)) {
            permCard("Permission needed", listOf(filesNeed()))
            host.addView(a.primaryButton("Continue") { if (P2pData.hasFiles(a)) showBrowse() })
            backButton()
        } else scan(false)
    }

    // ---------------- old phone: full migration ----------------
    private fun showOldPhone() {
        migrate = true; cancel = AtomicBoolean(false); pcDone = null
        screen("Old phone") { showMenu() }
        permCard("Allow what you want to move", listOf(
            filesNeed(),
            need("Contacts", "Names, numbers, emails, addresses, photos.", Manifest.permission.READ_CONTACTS),
            need("Call history", "Incoming, outgoing and missed calls.", Manifest.permission.READ_CALL_LOG),
            need("Calendar", "Your events.", Manifest.permission.READ_CALENDAR)
        ))
        host.addView(a.primaryButton("Scan this ${a.deviceWord}") { scan(true) })
        backButton()
    }

    private fun scan(full: Boolean) {
        migrate = full
        screen("Scanning this ${a.deviceWord}") { leaveSelect(full) }
        progressCard(); backButton()
        status?.text = "Looking for your data…"
        setState("Preparing", 0)
        val g = gen
        val stop = AtomicBoolean(false); scanStop = stop
        val app = a.applicationContext
        Thread {
            val out = LinkedHashMap<String, List<P2pItem>>()
            val problems = ArrayList<String>()
            fun say(t: String) { ui.post { if (g == gen) { status?.text = t; phase(t) } } }
            try {
                if (P2pData.hasFiles(app)) {
                    val files = P2pData.scanFiles(stop) { n -> say("$n files found…") }
                    for (c in P2pData.FILE_CATS) { val l = files[c]; if (l != null && l.isNotEmpty()) out[c] = l }
                    if (files.values.sumOf { it.size } >= P2p.MAX_ITEMS - 5000) problems.add("Too many files: only the first ${P2p.MAX_ITEMS - 5000} are listed.")
                } else problems.add("Files: access is off")
            } catch (e: Exception) { problems.add("Files: ${e.message}") }
            if (full) {
                fun one(title: String, perm: String, make: () -> P2pItem?) {
                    if (!P2pData.has(app, perm)) { problems.add("$title: access is off"); return }
                    say("Reading $title…")
                    try { val item = make(); if (item != null) out[item.cat] = listOf(item) } catch (e: Exception) { problems.add("$title: ${e.message}") }
                }
                one("Contacts", Manifest.permission.READ_CONTACTS) { P2pData.exportContacts(app) }
                one("Call history", Manifest.permission.READ_CALL_LOG) { P2pData.exportCalls(app) }
                one("Calendar", Manifest.permission.READ_CALENDAR) { P2pData.exportCalendar(app) }
                say("Listing apps…")
                val apps = P2pData.scanApps(app)
                if (apps.isNotEmpty()) out["apps"] = apps
            }
            ui.post {
                if (g == gen) {
                    library = out; chosen.clear()
                    if (full) for (l in out.values) chosen.addAll(l)
                    showSelect(problems)
                }
            }
        }.start()
    }

    private fun showSelect(problems: List<String> = emptyList()) {
        val full = migrate
        screen(if (full) "What to move" else "Choose files") { leaveSelect(full) }
        val total = text("", 15f, Theme.ink, true)
        fun refresh() {
            val cats = library.count { (_, l) -> l.any { it in chosen } }
            total.text = "Selected: " + cats + " of " + library.size + " categories  \u2022  " + a.fmtBytes(chosen.sumOf { it.size })
        }
        if (library.isEmpty()) card("Nothing found", "Allow access on the previous screen and scan again.")
        // Everything / Essential / Custom. Essential = the personal data that cannot be downloaded again.
        val essential = setOf("photos", "documents", "contacts", "calls", "calendar")
        fun pickOnly(keys: Set<String>?) {
            chosen.clear()
            for ((cat, l) in library) if (keys == null || cat in keys) chosen.addAll(l)
            showSelect(problems)
        }
        if (library.isNotEmpty()) {
            val everything = library.values.all { l -> l.all { it in chosen } }
            val ess = library.all { (cat, l) -> if (cat in essential) l.all { it in chosen } else l.none { it in chosen } } && library.keys.any { it in essential }
            val mode = if (everything) 0 else if (ess) 1 else 2
            val bar = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
            fun seg(label: String, idx: Int, click: () -> Unit) {
                val b = if (mode == idx) a.primaryButton(label, click) else a.ghostButton(label, click)
                bar.addView(b, LinearLayout.LayoutParams(0, -2, 1f).also { it.rightMargin = a.dp(6) })
            }
            seg("Everything", 0) { pickOnly(null) }
            seg("Essential", 1) { pickOnly(essential) }
            seg("Custom", 2) { chosen.clear(); showSelect(problems) }
            host.addView(bar, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(4) })
            host.addView(text("Essential: photos, documents, contacts, call history and calendar. Custom: tick the categories you want.", 12f, Theme.grey).apply { setPadding(a.dp(2), 0, 0, a.dp(12)) })
        }
        for ((cat, list) in library) {
            val isData = cat == "contacts" || cat == "calls" || cat == "calendar"
            val count = if (isData) list.sumOf { it.entries } else if (cat == "apps") list.map { it.rel }.distinct().size else list.size
            val on = list.count { it in chosen }
            card("", "") {
                val row = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
                row.addView(CatIcon(a, cat), LinearLayout.LayoutParams(a.dp(44), a.dp(44)))
                val mid = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), 0, a.dp(8), 0) }
                mid.addView(text(P2pData.title(cat), 16f, Theme.ink, true))
                mid.addView(text(count.toString() + (if (count == 1) " item" else " items") + "  \u2022  " + a.fmtBytes(list.sumOf { it.size }), 13f, Theme.grey))
                if (on > 0 && on < list.size) mid.addView(text("Only part of this category is selected.", 12f, Theme.grey))
                row.addView(mid, LinearLayout.LayoutParams(0, -2, 1f))
                val cb = CheckBox(a).apply {
                    isChecked = on > 0; contentDescription = "Select " + P2pData.title(cat)
                    setOnCheckedChangeListener { _, v -> if (v) chosen.addAll(list) else chosen.removeAll(list.toSet()); refresh() }
                }
                row.addView(cb)
                row.setOnClickListener { cb.toggle() }
                addView(row)
                if (!isData) addView(a.ghostButton("Choose one by one") { showItems(cat, 0) })
            }
        }
        if (problems.isNotEmpty()) card("Left out", problems.joinToString("\n"))
        refresh(); host.addView(total)
        host.addView(a.primaryButton("Continue") {
            val items = ArrayList<P2pItem>()
            for (l in library.values) for (f in l) if (f in chosen) items.add(f)
            val done = pcDone
            if (items.isEmpty()) { total.setText("Select something first.") }
            else if (done != null) { pcDone = null; done(items) }
            else { showConnect(items) }
        })
        backButton()
    }

    private fun showItems(cat: String, page: Int) {
        val list = library[cat] ?: return
        screen(P2pData.title(cat)) { showSelect() }
        // one row per file, or per app (an app can have several package files)
        val rows: List<List<P2pItem>> = if (cat == "apps") list.groupBy { it.rel }.values.toList() else list.sortedByDescending { it.mtime }.map { listOf(it) }
        val pages = maxOf(1, (rows.size + PAGE - 1) / PAGE)
        host.addView(a.ghostButton("Select all") { chosen.addAll(list); showItems(cat, page) })
        host.addView(a.ghostButton("Select none") { chosen.removeAll(list.toSet()); showItems(cat, page) })
        card("", "Page ${page + 1} of $pages") {
            for (r in rows.drop(page * PAGE).take(PAGE)) {
                val f = r[0]
                val name = if (cat == "apps") f.label else f.name
                addView(CheckBox(a).apply {
                    this.text = name + "\n" + a.fmtBytes(r.sumOf { it.size }) + (if (cat != "apps" && f.rel.isNotEmpty()) "  •  " + f.rel else "")
                    textSize = a.ts(13f); setTextColor(Theme.ink); isChecked = r.all { it in chosen }
                    setOnCheckedChangeListener { _, v -> if (v) chosen.addAll(r) else chosen.removeAll(r.toSet()) }
                })
            }
        }
        if (page + 1 < pages) host.addView(a.ghostButton("Next page") { showItems(cat, page + 1) })
        if (page > 0) host.addView(a.ghostButton("Previous page") { showItems(cat, page - 1) })
        host.addView(a.primaryButton("Done") { showSelect() })
    }

    // ---------------- find the other phone and send ----------------
    private fun showConnect(items: List<P2pItem>, backOverride: (() -> Unit)? = null, auto: ((List<P2pItem>, String) -> Unit)? = null) {
        val full = migrate
        cancel = AtomicBoolean(false)
        screen("Connect") { if (backOverride != null) backOverride() else if (full || library.isNotEmpty() && picked.isEmpty()) showSelect() else showSendFiles() }   // Phase B3: backOverride = back to the device search
        val code = (1000 + java.security.SecureRandom().nextInt(9000)).toString()
        card("Ready to send", "${items.size} item(s), " + a.fmtBytes(items.sumOf { it.size }) + "\nA 4-digit code appears on both phones while connecting. It must be the same.")
        progressCard("phone", "phone", "From this ${a.deviceWord} to another phone")
        card("Choose the receiving phone", "") {
            val h = text("On the other phone open Receive, then Android, then Wireless. Its name appears below.", 13f, Theme.grey); hint = h; addView(h)
            val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }; found = box; addView(box)
            addView(a.primaryButton("Find nearby phones") { discover(items, code) })
            addView(a.ghostButton("Find with Wi-Fi Direct (no shared Wi-Fi)") {
                if (busy) return@ghostButton
                if (!P2pData.has(a, P2pDirect.permission())) { hint?.text = "Allow \"Nearby devices\", then tap again."; a.requestPermissions(arrayOf(P2pDirect.permission()), REQ_PERM); return@ghostButton }
                found?.removeAllViews(); hint?.text = "Searching with Wi-Fi Direct… The other phone must have tapped Start Wi-Fi Direct."
                val g3 = gen
                P2pDirect.findPeers(a, { list ->
                    if (g3 == gen) {
                        found?.removeAllViews()
                        for (d in list) found?.addView(a.ghostButton((d.deviceName.ifEmpty { "Android phone" }).take(40)) {
                            hint?.text = "Asking ${d.deviceName} to connect. The other phone may ask you to accept…"
                            P2pDirect.connectTo(a, d) { ip, why ->
                                if (g3 != gen) return@connectTo
                                if (ip != null) send(P2pFound(d.deviceName.ifEmpty { "the other phone" }, ip, P2p.TCP_PORT), items, code) else hint?.text = why
                            }
                        })
                    }
                }, { why -> if (g3 == gen) { if (why.isNotEmpty()) hint?.text = why else if ((found?.childCount ?: 0) == 0) hint?.text = "No Wi-Fi Direct phone found. Tap Start Wi-Fi Direct on the other phone and try again." else hint?.text = "Tap a phone to connect." } })
            })
            addView(a.ghostButton("Scan its QR code") {
                if (!busy) a.scanQr("Point at the QR code on the other phone") { t ->
                    val u = Uri.parse(t)
                    val ip = u.host
                    val ssid = u.getQueryParameter("ssid"); val pass = u.getQueryParameter("pass")
                    if (u.scheme == "moveitp2p" && ip != null && ssid != null && pass != null) {
                        hint?.text = "Joining Wi-Fi Direct. Android may ask you to confirm…"
                        P2pDirect.join(a, ssid, pass) { ok, why ->
                            if (ok) send(P2pFound("the other phone", ip, if (u.port > 0) u.port else P2p.TCP_PORT), items, code)
                            else hint?.text = why
                        }
                    }
                    else if (u.scheme == "moveitp2p" && ip != null) send(P2pFound("the other phone", ip, if (u.port > 0) u.port else P2p.TCP_PORT), items, code)
                    else { hint?.setText("That is not the QR code of a Move It phone.") }
                }
            })
            val edit = EditText(a).apply { this.hint = "Or type its address, e.g. 192.168.43.1"; inputType = InputType.TYPE_CLASS_TEXT; textSize = a.ts(15f); setTextColor(Theme.ink); setHintTextColor(Theme.hint); maxLines = 1 }
            addView(edit, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(12) })
            addView(a.ghostButton("Send to this address") {
                val ip = edit.text.toString().trim()
                if (ip.isNotEmpty()) send(P2pFound(ip, ip, P2p.TCP_PORT), items, code)
            })
        }
        host.addView(a.dangerButton("Cancel transfer") { if (busy) back() })
        backButton()
        val g0 = gen
        ui.postDelayed({ if (g0 == gen && !busy) { if (auto != null) auto(items, code) else discover(items, code) } }, 300)   // no extra tap: the nearby phones are searched at once (Phase B3: or the device chosen on the discovery screen is used)
    }

    private fun discover(items: List<P2pItem>, code: String) {
        if (busy) return
        found?.removeAllViews(); hint?.text = "Searching…"
        stopFind.set(true)
        val stop = AtomicBoolean(false); stopFind = stop
        val g = gen
        Thread {
            P2pDiscovery.find(6000, { f -> ui.post { if (g == gen) { hint?.text = "Tap a phone to send."; found?.addView(a.ghostButton(f.name) { send(f, items, code) }) } } }, stop)
            ui.post {
                if (g == gen && !stop.get() && (found?.childCount ?: 0) == 0) hint?.text = "No phone found. Check the Wi-Fi, or use the QR code or the address."
            }
        }.start()
    }

    /** Phase B4 fix: the raw reason of a failed send in plain words (display only, the transfer code is untouched) */
    private fun friendlyFail(res: P2pResult, who: String): String {
        val m = res.message
        val low = m.lowercase()
        val head = when {
            res.kind == 3 && low.contains("cancel") -> "Transfer cancelled."
            res.kind == 3 -> "$who declined the transfer."
            low.contains("failed to connect") || low.contains("refused") || low.contains("unreachable") || low.contains("no route") -> "Can't reach $who. Check that it is on its Receive screen and on the same Wi-Fi."
            low.contains("timed out") || low.contains("did not answer") -> "$who did not answer. Check that it shows Ready to Receive."
            low.contains("reset") || low.contains("broken pipe") || low.contains("interrupted") || low.contains("closed") -> "The connection to $who was lost."
            m.isEmpty() -> "The transfer stopped."
            else -> m
        }
        return head + (if (res.kind == 3 && low.contains("cancel")) "" else "\nYou can try again.")
    }

    /** Phase B4: the sender's status line carries the 4-digit check code ("... shows the code 1234"): it is shown big, with what to compare, until the sending starts */
    private fun showCode(t: String) {
        val cv = codeLine ?: return
        val m = Regex("code (\\d{4})").find(t)
        if (m != null) { cv.text = m.groupValues[1]; cv.visibility = View.VISIBLE }
        else if (t.startsWith("Sending") || t.startsWith("Transfer") || t.startsWith("Finishing")) cv.visibility = View.GONE
    }

    private fun send(f: P2pFound, items: List<P2pItem>, code: String) {
        if (busy) return
        stopFind.set(true)
        val stop = AtomicBoolean(false); cancel = stop
        val full = migrate
        start = SystemClock.elapsedRealtime(); setRunning(true)
        bar?.visibility = View.VISIBLE; bar?.progress = 0; fileLine?.text = ""
        status?.text = "Connecting to ${f.name}…"; setState("Connecting", 0)
        retryBtn?.let { host.removeView(it) }; retryBtn = null; failBtn?.let { host.removeView(it) }; failBtn = null
        val g = gen
        val app = a.applicationContext
        Thread {
            // a cancel closes the sockets under this thread: whatever that throws becomes a normal "cancelled" / "failed" result, never a crash
            val res = try {
                P2pSender.sendWithRetry(app, f.ip, f.port, deviceName, full, code, items, stop, { sock = it },
                    { t -> ui.post { try { if (g == gen) { status?.text = t; showCode(t); phase(t) } } catch (e: Exception) { } } },
                    { p -> ui.post { try { if (g == gen && busy) progress(p) } catch (e: Exception) { } } })
            } catch (e: Throwable) {
                if (stop.get()) P2pResult(3, "Transfer cancelled.") else P2pResult(2, e.message ?: "The connection was interrupted.")
            }
            ui.post {
              try {
                P2pDirect.leave(app); P2pDirect.disconnect()
                if (g == gen) {
                    setRunning(false)
                    record(null, res, true, f.name, full)
                    TransferService.finished(app, if (res.kind == 1) "Transfer completed" else "Transfer stopped", "${res.saved} item(s) sent")
                    if (res.kind == 1) {
                        if (!full && res.failed == 0) picked.clear()
                        showDone(res, true, full, f.name)
                        if (!full && res.failed > 0) keptListLine()
                    }
                    else {
                        bar?.visibility = View.GONE; fileLine?.text = ""; codeLine?.visibility = View.GONE
                        status?.text = friendlyFail(res, f.name)
                        pctBig?.visibility = View.GONE; statBox?.visibility = View.GONE; fileBox?.visibility = View.GONE
                        if (res.kind == 3) setState(if (res.message.lowercase().contains("cancel")) "Cancelled" else "Declined", 1) else setState("Failed", 3)
                        if (retryBtn == null) retryBtn = a.primaryButton("Try again") { send(f, items, code) }.also { host.addView(it) }
                        if (failBtn == null && !full) failBtn = a.ghostButton("Back to devices") { a.showSendDiscovery() }.also { host.addView(it) }   // Phase B4 fix
                    }
                }
              } catch (e: Exception) { P2pDiag.add("send: result screen failed: ${e.javaClass.simpleName} ${e.message}") }
            }
        }.start()
    }

    companion object {
        const val REQ_PICK = 41
        const val REQ_FOLDER = 42
        const val REQ_PERM = 60
        private const val PAGE = 60
    }
}
