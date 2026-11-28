package com.moveit.companion

import android.Manifest
import android.accounts.AccountManager
import android.app.Activity
import android.content.ContentUris
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Typeface
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.ContactsContract
import android.provider.MediaStore
import android.provider.Settings
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.widget.EditText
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

/**
 * MOVE IT Android Companion (protocol: ANDROID_PROTOCOL.md). Written WITHOUT a compiler: build it with the
 * android-companion GitHub workflow and fix whatever the build reports.
 *
 * What it does: pair with the PC (QR / link / typed address), scan THIS phone (counts only, nothing is sent yet),
 * wait until the user presses Start on the PC, then upload exactly what the PC's plan lists.
 * What it never does: send passwords, tokens, cookies, Wi-Fi passwords or APKs; read SMS / call history.
 */
class MainActivity : Activity() {
    private val ui = Handler(Looper.getMainLooper())
    private val io = Executors.newSingleThreadExecutor()
    private lateinit var status: TextView
    private lateinit var hostEdit: EditText
    private lateinit var portEdit: EditText
    private lateinit var codeEdit: EditText
    private lateinit var scanBtn: Button
    private lateinit var cancelBtn: Button
    private lateinit var wifiBtn: Button
    private lateinit var cableBtn: Button
    private lateinit var tetherBtn: Button
    private lateinit var linkHint: TextView
    private var cable = false   // false = Wireless (Wi-Fi), true = Cable (USB tethering)
    private var connected = false
    @Volatile private var cancelled = false
    @Volatile private var running = false
    private var batch = ""

    private val host get() = hostEdit.text.toString().trim()
    private val port get() = portEdit.text.toString().trim().ifEmpty { "50507" }
    private val code get() = codeEdit.text.toString().trim()
    private val ua get() = "MoveItAndroid/1.4.0 (${Build.MANUFACTURER} ${Build.MODEL})"

    // ---------------- screen ----------------
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        val col = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(20), dp(28), dp(20), dp(28)) }
        col.addView(TextView(this).apply { text = "MOVE IT"; textSize = 30f; setTypeface(null, Typeface.BOLD); setTextColor(0xFFC4B5FD.toInt()) })
        col.addView(TextView(this).apply { text = "Companion for your Windows laptop"; textSize = 14f; setTextColor(0xFF67E8F9.toInt()) })
        status = TextView(this).apply { text = "Not connected."; textSize = 15f; setTextColor(Color.WHITE); setPadding(dp(16), dp(14), dp(16), dp(14)); background = rounded(0x33F59E0B, 16) }
        col.addView(status, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(18); it.bottomMargin = dp(10) })
        col.addView(TextView(this).apply { text = "How do you want to connect?"; textSize = 15f; setTextColor(Color.WHITE); setPadding(0, dp(6), 0, 0) })
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        wifiBtn = button("Wireless", 0xFF3B82F6.toInt()) { chooseMode(false) }
        cableBtn = button("Cable (USB)", 0xFF22C55E.toInt()) { chooseMode(true) }
        listOf(wifiBtn to false, cableBtn to true).forEach { (btn, usb) ->
            btn.setCompoundDrawablesWithIntrinsicBounds(null, linkIcon(usb), null, null)
            btn.compoundDrawablePadding = dp(6)
        }
        row.addView(wifiBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(8); it.marginEnd = dp(5) })
        row.addView(cableBtn, LinearLayout.LayoutParams(0, -2, 1f).also { it.topMargin = dp(8); it.marginStart = dp(5) })
        col.addView(row)
        linkHint = TextView(this).apply { textSize = 13f; setTextColor(0xFFC7CCE6.toInt()); setPadding(0, dp(8), 0, 0) }
        col.addView(linkHint)
        tetherBtn = button("Open USB tethering settings", 0xFF475569.toInt()) { openTetherSettings() }; col.addView(tetherBtn)
        hostEdit = field("Laptop address, e.g. 192.168.1.5", InputType.TYPE_CLASS_TEXT); col.addView(hostEdit)
        portEdit = field("Port (default 50507)", InputType.TYPE_CLASS_NUMBER); col.addView(portEdit)
        codeEdit = field("6-digit pairing code", InputType.TYPE_CLASS_NUMBER); col.addView(codeEdit)
        col.addView(button("Scan QR from the laptop", 0xFF8B5CF6.toInt()) { IntentIntegrator(this).setDesiredBarcodeFormats(IntentIntegrator.QR_CODE).setPrompt("Point at the QR code on the laptop").setBeepEnabled(false).initiateScan() })
        col.addView(button("Connect", 0xFF0EA5A4.toInt()) { connect() })
        scanBtn = button("Scan this phone", 0xFF3B82F6.toInt()) { askPermissions() }.also { it.on(false) }; col.addView(scanBtn)
        cancelBtn = button("Cancel migration", 0xFFEF4444.toInt()) { cancelAll() }.also { it.on(false) }; col.addView(cancelBtn)
        col.addView(TextView(this).apply {
            text = "Nothing leaves this phone until you press Start migration on the laptop. Passwords, app data, SMS and call history are never read or sent."
            textSize = 12f; setTextColor(0xFFC7CCE6.toInt()); setPadding(0, dp(16), 0, 0)
        })
        setContentView(ScrollView(this).apply { background = GradientDrawable(GradientDrawable.Orientation.TL_BR, intArrayOf(0xFF0B0F2E.toInt(), 0xFF1E1160.toInt(), 0xFF063B4F.toInt())); addView(col) })
        setMode(false)
        handleIntent(intent)
    }

    // ---------------- wireless or cable ----------------
    private fun setMode(c: Boolean) {
        cable = c
        wifiBtn.alpha = if (c) 0.4f else 1f
        cableBtn.alpha = if (c) 1f else 0.4f
        wifiBtn.isSelected = !c
        cableBtn.isSelected = c
        tetherBtn.visibility = if (c) View.VISIBLE else View.GONE
        linkHint.text = if (c) "1. Connect this phone to the laptop with a USB data cable.\n2. Turn on USB tethering.\n3. On the laptop choose Cable, then scan its QR code."
            else "The phone and the laptop must be on the same Wi-Fi. On the laptop choose Wireless, then scan its QR code."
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

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun field(hint: String, type: Int) = EditText(this).apply { this.hint = hint; inputType = type; setTextColor(Color.WHITE); setHintTextColor(0xFF9AA3C7.toInt()); setPadding(dp(14), dp(12), dp(14), dp(12)); background = rounded(0x338B5CF6, 14); layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(8) } }
    private fun rounded(color: Int, r: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(r).toFloat() }
    private fun Button.on(v: Boolean) { isEnabled = v; alpha = if (v) 1f else 0.4f }
    private fun button(t: String, color: Int, click: () -> Unit) = Button(this).apply {
        text = t; setTextColor(Color.WHITE); background = rounded(color, 16); isAllCaps = false; textSize = 16f; setTypeface(null, Typeface.BOLD); setPadding(dp(16), dp(14), dp(16), dp(14))
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.topMargin = dp(10) }; gravity = Gravity.CENTER; setOnClickListener { click() }
    }
    private fun say(t: String, color: Int = 0x33F59E0B) = ui.post { status.text = t; status.background = rounded(color, 16) }   // amber = working / not connected, green = connected / done, red = problem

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
                connected = true; say("✓ Connected to $name$via.\nTap Scan this phone.", 0x5522C55E); ui.post { scanBtn.on(true) }
            } catch (e: Exception) { connected = false; say("Could not connect: ${e.message}.\n${connectHelp(onUsb)}", 0x55EF4444) }
        }
    }

    // ---------------- 2) permissions + scan ----------------
    private fun askPermissions() {
        val p = ArrayList<String>()
        if (Build.VERSION.SDK_INT >= 33) { p += Manifest.permission.READ_MEDIA_IMAGES; p += Manifest.permission.READ_MEDIA_VIDEO; p += Manifest.permission.READ_MEDIA_AUDIO }
        else p += Manifest.permission.READ_EXTERNAL_STORAGE
        p += Manifest.permission.READ_CONTACTS; p += Manifest.permission.GET_ACCOUNTS
        requestPermissions(p.toTypedArray(), 7)   // every one can be refused; a refused category is reported as "denied", the rest still works
    }

    @Deprecated("legacy permission callback")
    override fun onRequestPermissionsResult(rq: Int, perms: Array<out String>, res: IntArray) { if (rq == 7) io.execute { scanAndWait() } }

    private fun has(p: String) = checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED
    private fun mediaOk(kind: String) = if (Build.VERSION.SDK_INT >= 33) has(when (kind) { "images" -> Manifest.permission.READ_MEDIA_IMAGES; "videos" -> Manifest.permission.READ_MEDIA_VIDEO; else -> Manifest.permission.READ_MEDIA_AUDIO }) else has(Manifest.permission.READ_EXTERNAL_STORAGE)

    private class Media(val id: Long, val name: String, val size: Long, val uri: Uri, val rel: String)

    private fun mediaUri(kind: String): Uri = when (kind) { "images" -> MediaStore.Images.Media.EXTERNAL_CONTENT_URI; "videos" -> MediaStore.Video.Media.EXTERNAL_CONTENT_URI; else -> MediaStore.Audio.Media.EXTERNAL_CONTENT_URI }

    private fun listMedia(kind: String): List<Media> {
        val out = ArrayList<Media>(); val base = mediaUri(kind)
        val cols = ArrayList<String>().apply { add(MediaStore.MediaColumns._ID); add(MediaStore.MediaColumns.DISPLAY_NAME); add(MediaStore.MediaColumns.SIZE); if (Build.VERSION.SDK_INT >= 29) add(MediaStore.MediaColumns.RELATIVE_PATH) }
        contentResolver.query(base, cols.toTypedArray(), null, null, null)?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0); val size = c.getLong(2); if (size <= 0) continue
                val rel = if (Build.VERSION.SDK_INT >= 29) (c.getString(3) ?: "").trim('/') else ""
                out += Media(id, c.getString(1) ?: "file_$id", size, ContentUris.withAppendedId(base, id), rel)
            }
        }
        return out
    }

    private fun scanAndWait() {
        if (running) return
        running = true; cancelled = false; batch = System.currentTimeMillis().toString(36)
        try {
            say("Scanning this phone…")
            val cats = JSONArray()
            for (kind in listOf("images", "videos", "audio")) {
                if (!mediaOk(kind)) { cats.put(cat(kind, "denied", 0, 0, "Permission was not given.")); continue }
                val l = listMedia(kind)
                val o = cat(kind, if (l.isEmpty()) "empty" else "ok", l.size, l.sumOf { it.size }, "")
                if (l.isNotEmpty() && l.size <= 300) o.put("items", JSONArray().also { a -> l.forEach { m -> a.put(JSONObject().put("i", m.id.toString()).put("n", m.name).put("s", m.size)) } })
                cats.put(o)
            }
            if (!has(Manifest.permission.READ_CONTACTS)) cats.put(cat("contacts", "denied", 0, 0, "Permission was not given."))
            else { val n = contactCount(); cats.put(cat("contacts", if (n == 0) "empty" else "ok", n, n * 200L, "Sent as one .vcf file (names, phones, emails).")) }
            cats.put(cat("documents", "unavailable", 0, 0, "Android only lets an app read documents in folders you pick. Not in this version."))
            cats.put(cat("messages", "unavailable", 0, 0, "SMS and call history are restricted by Android. This app does not read them."))
            cats.put(cat("settings", "unavailable", 0, 0, "Phone settings cannot be read by an ordinary app."))
            cats.put(cat("homescreen", "unavailable", 0, 0, "Home screen layout cannot be read by an ordinary app."))
            val body = JSONObject().put("v", 1)
                .put("device", JSONObject().put("name", Build.MODEL).put("model", "${Build.MANUFACTURER} ${Build.MODEL}").put("android", Build.VERSION.RELEASE))
                .put("categories", cats).put("apps", appList()).put("accounts", accountList())
            post("/android/scan", body.toString().toByteArray(Charsets.UTF_8))
            ui.post { cancelBtn.on(true) }
            say("Scan sent. On the laptop choose what to move and press Start migration.")
            waitForPlan()
        } catch (e: Exception) { say("Scan failed: ${e.message}") } finally { running = false; ui.post { cancelBtn.on(false) } }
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
        while (!cancelled) {
            try {
                val j = JSONObject(get("/android/plan", "&b=$batch"))
                if (j.optBoolean("ready")) { upload(j); return }
                if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) { say("Cancelled from the laptop."); return }
            } catch (e: Exception) { say("Lost the connection to the laptop."); return }
            Thread.sleep(1500)
        }
        say("Cancelled.")
    }

    private class Job(val cat: String, val name: String, val rel: String, val size: Long, val uri: Uri?, val bytes: ByteArray?)

    private fun upload(plan: JSONObject) {
        val jobs = ArrayList<Job>(); val cs = plan.optJSONArray("categories") ?: JSONArray()
        for (i in 0 until cs.length()) {
            val c = cs.getJSONObject(i); val id = c.optString("id"); val excl = HashSet<String>()
            c.optJSONArray("excluded")?.let { for (k in 0 until it.length()) excl += it.getString(k) }
            when (id) {
                "images", "videos", "audio" -> if (mediaOk(id)) listMedia(id).filter { it.id.toString() !in excl }.forEach { jobs += Job(id, it.name, it.rel, it.size, it.uri, null) }
                "contacts" -> if (has(Manifest.permission.READ_CONTACTS)) { val v = buildVcf(); if (v.isNotEmpty()) jobs += Job("contacts", "contacts.vcf", "", v.size.toLong(), null, v) }
            }
        }
        val total = jobs.sumOf { it.size }; var sent = 0L; var failed = 0
        val watcher = Thread { while (running && !cancelled) { try { if (JSONObject(get("/status", "&b=$batch")).optBoolean("cancel")) cancelled = true } catch (ignored: Exception) { }; Thread.sleep(1500) } }.also { it.isDaemon = true; it.start() }
        for ((n, j) in jobs.withIndex()) {
            if (cancelled) break
            say("Sending ${n + 1} of ${jobs.size}: ${j.name}")
            try {
                val c = URL("http://$host:$port/up").openConnection() as HttpURLConnection
                c.requestMethod = "POST"; c.doOutput = true; c.connectTimeout = 6000; c.readTimeout = 60000; c.setFixedLengthStreamingMode(j.size)
                c.setRequestProperty("User-Agent", ua); c.setRequestProperty("X-Code", code); c.setRequestProperty("X-Batch", batch)
                c.setRequestProperty("X-Name", URLEncoder.encode(j.name, "UTF-8").replace("+", "%20")); c.setRequestProperty("X-Index", (n + 1).toString()); c.setRequestProperty("X-Count", jobs.size.toString())
                c.setRequestProperty("X-Offset", sent.toString()); c.setRequestProperty("X-BatchTotal", total.toString()); c.setRequestProperty("X-Cat", j.cat)
                if (j.rel.isNotEmpty()) c.setRequestProperty("X-Rel", URLEncoder.encode(j.rel, "UTF-8").replace("+", "%20").replace("%2F", "/"))
                var wrote = 0L
                c.outputStream.use { o ->
                    if (j.bytes != null) { o.write(j.bytes); wrote = j.bytes.size.toLong() }
                    else contentResolver.openInputStream(j.uri!!)?.use { ins ->
                        val buf = ByteArray(64 * 1024)
                        while (wrote < j.size && !cancelled) { val r = ins.read(buf, 0, minOf(buf.size.toLong(), j.size - wrote).toInt()); if (r < 0) break; o.write(buf, 0, r); wrote += r }
                    }
                }
                val rc = c.responseCode; c.disconnect()
                if (rc == 409) { cancelled = true; break }
                if (rc != 200 || wrote != j.size) failed++
            } catch (e: Exception) { if (!cancelled) failed++ }
            sent += j.size
        }
        watcher.interrupt()
        try { post("/done", null, "X-Failed" to failed.toString()) } catch (ignored: Exception) { }
        say(if (cancelled) "Cancelled. Files that already arrived stay on the laptop." else if (failed == 0) "✓ Done. ${jobs.size} file(s) sent." else "Finished: ${jobs.size - failed} sent, $failed failed.", if (!cancelled && failed == 0) 0x5522C55E else 0x55EF4444)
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
        io.execute { try { post("/cancel", null) } catch (ignored: Exception) { } }
        say("Cancelling…")
    }
}
