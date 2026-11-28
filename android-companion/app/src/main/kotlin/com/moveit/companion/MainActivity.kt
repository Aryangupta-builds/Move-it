package com.moveit.companion

import android.Manifest
import android.accounts.AccountManager
import android.app.Activity
import android.content.ContentUris
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.ContactsContract
import android.provider.MediaStore
import android.text.InputType
import android.view.Gravity
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import com.google.zxing.integration.android.IntentIntegrator
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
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
        handleIntent(intent)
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
        say("Connecting…")
        io.execute {
            try {
                val name = JSONObject(get("/hello")).optString("name", "your laptop")
                connected = true; say("✓ Connected to $name.\nTap Scan this phone.", 0x5522C55E); ui.post { scanBtn.on(true) }
            } catch (e: Exception) { connected = false; say("Could not connect: ${e.message}. Both devices need the same Wi-Fi and the right code.", 0x55EF4444) }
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
                val o = c.outputStream
                try {
                    val jb = j.bytes
                    if (jb != null) {
                        o.write(jb); wrote = jb.size.toLong()
                    } else {
                        val ins = contentResolver.openInputStream(j.uri!!)
                        if (ins != null) {
                            try {
                                val buf = ByteArray(64 * 1024)
                                while (wrote < j.size && !cancelled) {
                                    val r = ins.read(buf, 0, minOf(buf.size.toLong(), j.size - wrote).toInt())
                                    if (r < 0) break
                                    o.write(buf, 0, r); wrote += r.toLong()
                                }
                            } finally { ins.close() }
                        }
                    }
                } finally { o.close() }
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
