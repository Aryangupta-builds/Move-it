package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.util.Base64
import java.nio.ByteBuffer
import java.security.MessageDigest
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import org.json.JSONArray
import org.json.JSONObject
import java.io.InputStream
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * Web Chat: this phone serves one small chat page to browsers on the same network. Messages live in memory only, every one disappears
 * after [LIFE_MS], and everything is gone when the chat is stopped. Only who has the link (a random token) gets in.
 * Messages and files are encrypted with a key kept in the link. It can work on this Wi-Fi (plain HTTP page) or, when switched on, over the internet through a free relay (https page).
 * It keeps running in the background ([WebChatService]) until the time the person chose is up or Stop is pressed. It is separate from the paired, encrypted Local Chat.
 */
object WebChat {
    class Msg(val n: Long, val from: String, val text: String, val at: Long, val cid: String)

    /** the host's random name for this chat run: nobody is asked for a name */
    @Volatile var hostName = "Host"
    fun anon(): String { val r = SecureRandom(); val a = listOf("Swift","Quiet","Brave","Calm","Lucky","Sunny","Misty","Clever","Gentle","Bold"); val b = listOf("Otter","Falcon","Panda","Fox","Heron","Koala","Lynx","Robin","Tiger","Whale"); return a[r.nextInt(10)] + " " + b[r.nextInt(10)] + " " + (10 + r.nextInt(90)) }

    const val FILE_MARK = '\u0001'   // a file message is FILE_MARK + 32 hex id + ":" + name
    const val LIFE_MS = 5 * 60_000L
    const val MAX_FILE = 10 shl 20
    private const val MAX_FILES = 50L shl 20
    private val msgs = ArrayList<Msg>()
    private val files = HashMap<String, Pair<ByteArray, Long>>()
    private val used = HashSet<String>()
    // Capped, not purged by age: the sealed bodies carry no timestamp, so forgetting an iv after LIFE_MS would let a recorded request be sent again.
    // Only a holder of the key can add to it (the tag is checked first) and it is cleared whenever the chat starts or stops.
    private const val MAX_USED = 50_000
    private var next = 1L
    private var server: ServerSocket? = null
    private var token = ""
    private var key = ByteArray(32)
    private var page = ""

    @Synchronized fun live(): List<Msg> { val now = System.currentTimeMillis(); msgs.removeAll { now - it.at >= LIFE_MS }; files.values.removeAll { now - it.second >= LIFE_MS }; return ArrayList(msgs) }

    @Synchronized fun add(from: String, text: String, cid: String = "app") {
        val t = text.trim().take(2000)
        if (t.isEmpty() || server == null) return
        msgs.add(Msg(next++, from.trim().take(30).ifEmpty { "Guest" }, t, System.currentTimeMillis(), cid))
        while (msgs.size > 200) msgs.removeAt(0)
    }

    @Synchronized fun file(id: String): ByteArray? { live(); return files[id]?.first }

    /** puts a file from this phone into the chat. False when it is empty, too big, or the 50 MB of room is used up. */
    @Synchronized fun addFile(from: String, name: String, data: ByteArray): Boolean {
        if (server == null) return false
        val mark = keep(name, data) ?: return false
        add(from, mark)
        return true
    }

    @Synchronized private fun keep(name: String, data: ByteArray): String? {
        live()
        if (data.isEmpty() || data.size > MAX_FILE || files.values.sumOf { it.first.size.toLong() } + data.size > MAX_FILES) return null
        val id = hex(random(16))
        files[id] = data to System.currentTimeMillis()
        return "$FILE_MARK$id:" + name.filter { !it.isISOControl() && it != '/' && it != '\\' }.take(120).ifEmpty { "file" }
    }

    private fun random(n: Int) = ByteArray(n).also { SecureRandom().nextBytes(it) }
    private fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }

    // the same format as the Windows Web Chat: iv(16) | data XOR HMAC-SHA256 counter stream | HMAC tag(32)
    private fun hmac(k: ByteArray) = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(k, "HmacSHA256")) }
    private fun sub(label: String) = hmac(key).doFinal(label.toByteArray())
    private fun mix(iv: ByteArray, d: ByteArray): ByteArray {
        val m = hmac(sub("enc")); val input = iv.copyOf(20); val out = ByteArray(d.size)
        var i = 0; var n = 0
        while (i < d.size) {
            ByteBuffer.wrap(input).putInt(16, n++)
            val block = m.doFinal(input)
            var j = 0
            while (j < 32 && i < d.size) { out[i] = (d[i].toInt() xor block[j++].toInt()).toByte(); i++ }
        }
        return out
    }
    private fun tag(label: String, head: ByteArray) = hmac(sub("mac")).run { update(label.toByteArray()); doFinal(head) }
    private fun seal(label: String, plain: ByteArray): ByteArray { val iv = random(16); val head = iv + mix(iv, plain); return head + tag(label, head) }
    @Synchronized private fun open(label: String, blob: ByteArray, once: Boolean = true): ByteArray? {
        if (blob.size < 48) return null
        val head = blob.copyOf(blob.size - 32)
        if (!MessageDigest.isEqual(tag(label, head), blob.copyOfRange(blob.size - 32, blob.size))) return null
        if (once && (used.size >= MAX_USED || !used.add(hex(head.copyOf(16))))) return null
        return mix(head.copyOf(16), head.copyOfRange(16, head.size))
    }

    // ---- how long it runs, and the internet side ----
    @Volatile var stopAt = 0L              // when the chat ends by itself; 0 = until the person stops it
    private val gl = GlobalLinkState()      // the state of the internet link (GlobalLinkStateTest)
    val globalWanted: Boolean get() = gl.wanted   // the internet link is switched on
    val globalState: Int get() = gl.state         // 0 off, 1 connecting, 2 ready, 3 failed
    val globalNote: String? get() = gl.note       // the plain reason when it failed
    /** what the tunnel is doing right now, for the "Going global..." line */
    fun globalStep(): String = LinkTunnel.step
    @Volatile private var publicUrl: String? = null
    @Volatile private var tunnel: LinkTunnel? = null

    val running: Boolean get() = server != null

    private val devices = LinkedHashMap<String, Long>()   // browser id -> last seen; the order gives each device its number
    @Synchronized private fun seen(cid: String) { if (cid in devices || devices.size < 100) devices[cid] = System.currentTimeMillis() }
    /** the numbers of the browsers that asked for messages in the last 10 seconds */
    @Synchronized fun connected(): List<Int> {
        val now = System.currentTimeMillis()
        return devices.values.mapIndexedNotNull { i, t -> if (now - t < 10_000) i + 1 else null }
    }

    @Volatile private var endedToken = ""   // the stopped chat's address, answered with the "ended" page for a few seconds
    @Volatile private var endedPage = ""

    /** starts the chat server (nothing happens when it already runs). [minutes] 0 = until it is stopped. False when it could not start. */
    @Synchronized fun begin(context: Context, minutes: Int): Boolean {
        if (server == null) {
            try {
                page = context.assets.open("webchat.html").bufferedReader().use { it.readText() }
                endedPage = context.assets.open("chatended.html").bufferedReader().use { it.readText() }
                key = random(32)
                hostName = anon()
                ServerSocket(0).also { ss ->
                    server = ss
                    token = hex(random(12))
                    Thread({ accept(ss) }, "moveit-webchat").start()
                }
            } catch (e: Exception) { server = null; return false }
        }
        stopAt = if (minutes <= 0) 0L else System.currentTimeMillis() + minutes * 60_000L
        return true
    }

    /** the link for this Wi-Fi, or null when this phone is on no network. The key is after "#", which a browser never sends. */
    fun localLink(): String? {
        val s = server ?: return null
        val ip = P2p.localIps().firstOrNull() ?: return null
        return "http://$ip:${s.localPort}/$token#k=" + hex(key)
    }

    /** the link that works from any network, or null while it is being made */
    fun globalLink(): String? {
        if (server == null) return null
        val u = publicUrl ?: return null
        return u.trimEnd('/') + "/$token#k=" + hex(key)
    }

    fun timeLeftMs(): Long = if (stopAt == 0L) Long.MAX_VALUE else maxOf(0L, stopAt - System.currentTimeMillis())
    fun extend(ms: Long) { if (stopAt != 0L) stopAt += ms }

    /** gives this phone an https address on the internet through a free relay (the same helper "Share with a link" uses) */
    @Volatile var asker = ""          // a browser user asking to go global
    @Volatile var denied = false
    private fun globalHeaders(): String {
        val state = if (globalWanted) when (globalState) { 2 -> "ready"; 3 -> "failed"; else -> "starting" } else if (asker.isNotEmpty()) "asked" else if (denied) "denied" else ""
        val info = if (state == "ready") publicUrl?.let { "$it/$token" } else if (state == "failed") globalNote else null
        return "X-Global: $state\r\n" + (info?.let { "X-Global-Info: " + Base64.encodeToString(seal("g>", it.toByteArray()), Base64.NO_WRAP) + "\r\n" } ?: "")
    }

    @Synchronized fun startGlobal() {
        asker = ""; denied = false
        val s = server ?: return
        if (!gl.begin()) return   // a second tap must not kill the tunnel being made
        try { tunnel?.stop() } catch (e: Exception) { }
        publicUrl = null
        val t = LinkTunnel(s.localPort) { url, err ->
            publicUrl = url
            gl.onResult(url, err)   // 5, 10, 20, 40, then 60 s before the next try
        }
        tunnel = t; t.start()
    }

    /** the Retry button: tries at once instead of waiting */
    fun retryGlobal() { gl.retryNow(); startGlobal() }

    /** called every few seconds by [WebChatService]: ends the chat when its time is up, and makes the internet link again if it dropped */
    fun tick() {
        if (server == null) return
        if (stopAt != 0L && System.currentTimeMillis() >= stopAt) { stop(); return }
        if (gl.retryDue()) startGlobal()
        live()
    }

    @Synchronized fun stop() {
        val old = server
        if (old != null) {
            endedToken = token
            Thread({ try { Thread.sleep(6000) } catch (e: InterruptedException) { }; try { old.close() } catch (e: Exception) { } }, "moveit-webchat-end").start()
        }
        val oldTunnel = tunnel
        Thread { try { Thread.sleep(6000) } catch (e: InterruptedException) { }; try { oldTunnel?.stop() } catch (e: Exception) { } }.start()
        server = null; token = ""; tunnel = null; publicUrl = null
        gl.reset(); stopAt = 0L; asker = ""; denied = false
        msgs.clear(); files.clear(); used.clear(); devices.clear()
    }

    private fun accept(ss: ServerSocket) {
        val pool = ThreadPoolExecutor(8, 8, 10, TimeUnit.SECONDS, ArrayBlockingQueue<Runnable>(32))
        while (!ss.isClosed) {
            val c = try { ss.accept() } catch (e: Exception) { break }
            val a = c.inetAddress
            if (!a.isSiteLocalAddress && !a.isLinkLocalAddress && !(a.isLoopbackAddress && (tunnel != null || ss !== server))) { try { c.close() } catch (e: Exception) { }; continue }
            try { pool.execute { serve(c) } } catch (e: Exception) { try { c.close() } catch (x: Exception) { } }
        }
        pool.shutdownNow()
    }

    private fun line(i: InputStream): String {
        val b = java.io.ByteArrayOutputStream()
        while (true) {
            val x = i.read()
            if (x < 0 || x == '\n'.code) break
            if (b.size() > 4096) throw java.io.IOException("too long")
            b.write(x)
        }
        return b.toString("UTF-8").trim()
    }

    private fun serve(c: Socket) {
        try {
            c.use {
                c.soTimeout = 15000
                val i = c.getInputStream().buffered()
                val req = line(i).split(" ")
                val head = HashMap<String, String>()
                while (true) {
                    val h = line(i); if (h.isEmpty()) break
                    if (head.size > 60) return
                    head[h.substringBefore(':').lowercase()] = h.substringAfter(':').trim()
                }
                val tok = token
                val path = req.getOrNull(1) ?: return
                val gone = endedToken
                if (gone.isNotEmpty() && (path == "/$gone" || path.startsWith("/$gone/"))) return reply(c, "410 Gone", "text/html", endedPage)
                if (tok.isEmpty() || !(path == "/$tok" || path.startsWith("/$tok/"))) return reply(c, "404 Not Found", "text/plain", "Not found")
                val rest = path.removePrefix("/$tok")
                val cid = head["x-cid"].orEmpty().filter { it in '0'..'9' || it in 'a'..'f' }.take(32)
                if (cid.length == 32) seen(cid)
                fun body(max: Int): ByteArray? {
                    val len = head["content-length"]?.toIntOrNull() ?: return null
                    if (len !in 1..max) return null
                    val b = ByteArray(len); var got = 0
                    while (got < len) { val n = i.read(b, got, len - got); if (n < 0) return null; got += n }
                    return b
                }
                fun list() {
                    val arr = JSONArray()
                    for (m in live()) arr.put(JSONArray().put(m.from).put(m.text).put(m.at).put(m.cid))
                    reply(c, "200 OK", "text/plain", Base64.encodeToString(seal("s>", arr.toString().toByteArray()), Base64.NO_WRAP))
                }
                if (req[0] == "GET" && rest == "") reply(c, "200 OK", "text/html", page)
                else if (req[0] == "GET" && rest.startsWith("/p")) reply(c, "200 OK", "text/javascript", ";")
                else if (req[0] == "POST" && rest == "/g") {
                    val who = body(16_000)?.let { open("g>", it) } ?: return reply(c, "400 Bad Request", "text/plain", "Bad request")
                    if (!globalWanted) { asker = String(who).take(30); denied = false }
                    reply(c, "200 OK", "text/plain", "ok")
                }
                else if (req[0] == "GET" && rest == "/m") list()
                else if (req[0] == "POST" && rest == "/m") {
                    val p = body(16_000)?.let { open("m>", it) }?.let { String(it).split('\n', limit = 2) }
                    if (p == null || p.size != 2) return reply(c, "400 Bad Request", "text/plain", "Bad message")
                    add(p[0], p[1], cid); list()
                } else if (req[0] == "POST" && rest == "/f") {
                    val data = body(MAX_FILE + 48)?.let { open("f>", it) }
                    // sender and file name are ONE sealed, use-once header: "from\nfile name" (the old unsealed X-From is ignored)
                    val np = (try { open("n>", Base64.decode(head["x-name"].orEmpty(), Base64.DEFAULT)) } catch (e: IllegalArgumentException) { null })?.let { String(it).split('\n', limit = 2) }
                    val mark = if (data == null || np == null || np.size != 2) null else keep(np[1], data)
                    if (mark == null) return reply(c, "413 Payload Too Large", "text/plain", "No room for this file")
                    add(np!![0].trim().ifEmpty { "Guest" }, mark, cid)
                    reply(c, "200 OK", "text/plain", "OK")
                } else if (req[0] == "GET" && rest.startsWith("/f/")) {
                    val id = rest.removePrefix("/f/")
                    val data = file(id) ?: return reply(c, "404 Not Found", "text/plain", "Gone")
                    send(c, "200 OK", "application/octet-stream", seal("d>$id", data))
                } else reply(c, "404 Not Found", "text/plain", "Not found")
            }
        } catch (e: Exception) { }
    }

    private fun reply(c: Socket, status: String, type: String, body: String) = send(c, status, "$type; charset=utf-8", body.toByteArray(Charsets.UTF_8))

    private fun send(c: Socket, status: String, type: String, b: ByteArray) {
        val o = c.getOutputStream()
        o.write(("HTTP/1.1 $status\r\nContent-Type: $type\r\nContent-Length: ${b.size}\r\nCache-Control: no-store\r\nX-Now: ${System.currentTimeMillis()}\r\n" + globalHeaders() +
            "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n").toByteArray(Charsets.UTF_8))
        o.write(b); o.flush()
    }
}

/** the phone's side: link and QR code, the messages, and a box to answer. Leaving the page ends the chat and erases it. */
internal class WebChatScreen(private val a: MainActivity) {
    companion object { const val REQ_ATTACH = 4606; const val REQ_SAVE = 4607 }

    private var saving: Pair<String, ByteArray>? = null   // a received file waiting for the person to pick where it goes (Android 9 and older)
    private var onAttached: () -> Unit = { }

    private fun toast(t: String, long: Boolean = false) = a.runOnUiThread { android.widget.Toast.makeText(a, t, if (long) android.widget.Toast.LENGTH_LONG else android.widget.Toast.LENGTH_SHORT).show() }

    /** Android 10 and newer: one tap saves into Downloads. Older: the system "save as" screen opens, which needs no storage permission. */
    private fun save(mark: String) {
        val data = WebChat.file(mark.substring(1, 33))
        val name = mark.substring(34).ifEmpty { "file" }
        if (data == null) { toast("This file is gone. Files disappear after 5 minutes."); return }
        if (android.os.Build.VERSION.SDK_INT >= 29) {
            val ok = try {
                val v = android.content.ContentValues().apply {
                    put(android.provider.MediaStore.Downloads.DISPLAY_NAME, name)
                    put(android.provider.MediaStore.Downloads.MIME_TYPE, ChatFileProvider.mime(name))
                }
                val uri = a.contentResolver.insert(android.provider.MediaStore.Downloads.EXTERNAL_CONTENT_URI, v)!!
                a.contentResolver.openOutputStream(uri)!!.use { it.write(data) }
                true
            } catch (e: Exception) { false }
            toast(if (ok) "Saved to Downloads" else "Could not save this file")
        } else {
            saving = name to data
            try {
                @Suppress("DEPRECATION")
                a.startActivityForResult(android.content.Intent(android.content.Intent.ACTION_CREATE_DOCUMENT).addCategory(android.content.Intent.CATEGORY_OPENABLE).setType(ChatFileProvider.mime(name)).putExtra(android.content.Intent.EXTRA_TITLE, name), REQ_SAVE)
            } catch (e: Exception) { saving = null; toast("No file manager found to save this file.", true) }
        }
    }

    /** the phone's own files go into the chat through the system file picker (no storage permission needed) */
    /** the attach popup, WhatsApp style: a card above the attach button with round coloured icons and a name under each */
    private fun attachSheet(anchor: android.view.View) {
        val items = listOf(
            arrayOf("file", "Document", "*/*"), arrayOf("image", "Photos", "image/*"),
            arrayOf("video", "Videos", "video/*"), arrayOf("audio", "Audio", "audio/*"))
        val colors = intArrayOf(Theme.TILE_VIOLET, Theme.TILE_PINK, Theme.TILE_AMBER, Theme.TILE_TEAL)
        var pop: android.widget.PopupWindow? = null
        val grid = android.widget.GridLayout(a).apply { columnCount = 2; background = a.box(Theme.card, 22, Theme.line); setPadding(a.dp(14), a.dp(16), a.dp(14), a.dp(10)) }
        for ((i, item) in items.withIndex()) {
            val cell = android.widget.LinearLayout(a).apply {
                orientation = android.widget.LinearLayout.VERTICAL; gravity = android.view.Gravity.CENTER_HORIZONTAL
                setPadding(a.dp(10), a.dp(4), a.dp(10), a.dp(10)); isClickable = true; contentDescription = item[1]
                val circle = android.widget.FrameLayout(a).apply { background = a.box(colors[i], 28, 0) }
                circle.addView(GlyphIcon(a, item[0]).apply { tint = 0xFFFFFFFF.toInt(); importantForAccessibility = android.view.View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(a.dp(26), a.dp(26), android.view.Gravity.CENTER))
                addView(circle, android.widget.LinearLayout.LayoutParams(a.dp(56), a.dp(56)))
                addView(a.label(item[1], 13f, Theme.ink), a.lp(-2, -2, top = 6))
                setOnClickListener { pop?.dismiss(); pickToAttach({ }, item[2]) }
            }
            grid.addView(cell, android.widget.GridLayout.LayoutParams().apply { width = a.dp(92); height = android.view.ViewGroup.LayoutParams.WRAP_CONTENT })
        }
        grid.measure(android.view.View.MeasureSpec.makeMeasureSpec(0, android.view.View.MeasureSpec.UNSPECIFIED), android.view.View.MeasureSpec.makeMeasureSpec(0, android.view.View.MeasureSpec.UNSPECIFIED))
        val popup = android.widget.PopupWindow(grid, android.view.ViewGroup.LayoutParams.WRAP_CONTENT, android.view.ViewGroup.LayoutParams.WRAP_CONTENT, true).apply {
            isOutsideTouchable = true; elevation = a.dp(12).toFloat()
            setBackgroundDrawable(android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT))
        }
        pop = popup
        val loc = IntArray(2); anchor.getLocationOnScreen(loc)
        popup.showAtLocation(anchor, android.view.Gravity.NO_GRAVITY, maxOf(a.dp(8), loc[0]), maxOf(a.dp(8), loc[1] - grid.measuredHeight - a.dp(8)))
    }

    private fun pickToAttach(done: () -> Unit, mime: String = "*/*") {
        onAttached = done
        try {
            @Suppress("DEPRECATION")
            a.startActivityForResult(android.content.Intent(android.content.Intent.ACTION_OPEN_DOCUMENT).addCategory(android.content.Intent.CATEGORY_OPENABLE).setType(mime).putExtra(android.content.Intent.EXTRA_ALLOW_MULTIPLE, true), REQ_ATTACH)
        } catch (e: Exception) { toast("No file picker found on this phone.", true) }
    }

    private fun readCapped(i: java.io.InputStream, max: Int): ByteArray? {
        val out = java.io.ByteArrayOutputStream(); val buf = ByteArray(64 * 1024)
        while (true) {
            val n = i.read(buf); if (n < 0) break
            if (out.size() + n > max) return null
            out.write(buf, 0, n)
        }
        return out.toByteArray()
    }

    private fun attach(uris: List<android.net.Uri>) {
        Thread({
            var sent = 0; var big = 0; var full = 0; var bad = 0
            for (u in uris) {
                try {
                    val name = a.contentResolver.query(u, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null } ?: u.lastPathSegment ?: "file"
                    val data = a.contentResolver.openInputStream(u)?.use { readCapped(it, WebChat.MAX_FILE) }
                    if (data == null) { big++; continue }
                    if (WebChat.addFile(WebChat.hostName, name, data)) sent++ else if (data.isEmpty()) bad++ else full++
                } catch (e: Exception) { bad++ }
            }
            val parts = ArrayList<String>()
            if (sent > 0) parts.add(if (sent == 1) "File sent" else "$sent files sent")
            if (big > 0) parts.add("$big too big (10 MB each)")
            if (full > 0) parts.add("$full not sent: the chat has no room left, files go after 5 minutes")
            if (bad > 0) parts.add("$bad could not be read")
            toast(parts.joinToString(". "), big + full + bad > 0)
            a.runOnUiThread { onAttached() }
        }, "moveit-webchat-attach").start()
    }

    /** called by MainActivity for [REQ_ATTACH] and [REQ_SAVE] */
    fun onResult(rq: Int, rs: Int, data: android.content.Intent?) {
        if (rq == REQ_SAVE) {
            val s = saving; saving = null
            val uri = if (rs == android.app.Activity.RESULT_OK) data?.data else null
            if (s == null || uri == null) return
            val ok = try { a.contentResolver.openOutputStream(uri)!!.use { it.write(s.second) }; true } catch (e: Exception) { false }
            toast(if (ok) "Saved" else "Could not save this file")
            return
        }
        if (rq == REQ_ATTACH) {
            if (rs != android.app.Activity.RESULT_OK || data == null) return
            val list = ArrayList<android.net.Uri>()
            val clip = data.clipData
            if (clip != null) {
                for (i in 0 until clip.itemCount) clip.getItemAt(i).uri?.let { list.add(it) }
            } else {
                data.data?.let { list.add(it) }
            }
            if (list.isNotEmpty()) attach(list)
        }
    }

    private fun notifPermission() {
        try {
            if (android.os.Build.VERSION.SDK_INT >= 33 && a.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED)
                a.requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 31)   // the notification is the visible sign that the chat runs
        } catch (e: Exception) { }
    }

    private fun fmt(ms: Long): String {
        val m = (ms + 59_999L) / 60_000L
        return if (m < 1) "under 1 min" else if (m < 60) "$m min" else "${m / 60} h ${m % 60} min"
    }

    private fun copy(link: String) {
        try { (a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("Move It link", link)); toast("Link copied") } catch (e: Exception) { }
    }

    /** hands the link to any other app (WhatsApp, Messages, Mail...). Move It keeps running in the background meanwhile. */
    private fun share(link: String) {
        try {
            val i = android.content.Intent(android.content.Intent.ACTION_SEND).setType("text/plain").putExtra(android.content.Intent.EXTRA_TEXT, "Join my Move It temporary chat: $link")
            a.startActivity(android.content.Intent.createChooser(i, "Share the link"))
        } catch (e: Exception) { toast("No app found to share with.") }
    }

    private fun sheet(title: String, msg: String, buttons: List<Triple<String, Boolean, () -> Unit>>) { a.showSheet(title, msg, buttons) }

    /** the Web Chat card was tapped: a chat that already runs is shown again, otherwise two questions and then the chat */
    fun show() {
        if (!ChatMode.enabled(a)) { a.showHome(); return }
        if (WebChat.running) { page(); return }
        a.choicePage("Web Chat", { a.chooseChat() }, "Where should it work?", "A temporary chat in any browser. Encrypted, and erased after 5 minutes.", listOf(
            MainActivity.Choice("wifi", Theme.TILE_BLUE, "Locally", "Only on this Wi-Fi") { askTime(false) },
            MainActivity.Choice("globe", Theme.TILE_VIOLET, "Globally", "Over the internet") { askTime(true) }))
    }

    private fun askTime(global: Boolean) {
        if (!global && P2p.localIps().firstOrNull() == null) { toast("Connect to Wi-Fi or start a hotspot first.", true); return }
        sheet("How long should it stay on?", "It keeps running in the background, even if you close Move It, until the time is up or you press Stop. A notification is shown while it runs.", listOf(
            Triple("15 minutes", false, { begin(global, 15) }),
            Triple("1 hour", true, { begin(global, 60) }),
            Triple("3 hours", false, { begin(global, 180) }),
            Triple("Until I stop it", false, { begin(global, 0) })))
    }

    private fun begin(global: Boolean, minutes: Int) {
        if (!WebChat.begin(a, minutes)) { toast("Could not start Web Chat.", true); return }
        if (global) WebChat.startGlobal()
        notifPermission()
        WebChatService.start(a)
        page()
    }

    private fun stopAll() { WebChat.stop(); WebChatService.stopNow(a) }

    /** one pill button for the top right corner */
    private fun pill(t: String, colour: Int) = a.label(t, 13.5f, colour, true).apply {
        setPadding(a.dp(14), a.dp(9), a.dp(14), a.dp(9)); background = a.rip(a.box(Theme.card, 18, Theme.line))
        maxLines = 1; isClickable = true; isFocusable = true
    }

    /** the small dropdown under "Stop server". A tap outside closes it. Its shadow has the same round shape as the card. */
    private fun stopMenu(anchor: android.view.View, stop: () -> Unit): android.widget.PopupWindow {
        val box = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; setPadding(a.dp(6), a.dp(6), a.dp(6), a.dp(6)) }
        val width = a.dp(260)
        val pop = android.widget.PopupWindow(box, width, -2, true)
        fun row(t: String, colour: Int, act: () -> Unit) = box.addView(a.label(t, 15f, colour).apply {
            setPadding(a.dp(14), a.dp(13), a.dp(14), a.dp(13)); background = a.rip(a.box(Theme.card, 12, 0))
            isClickable = true; isFocusable = true; setOnClickListener { pop.dismiss(); act() }
        }, android.widget.LinearLayout.LayoutParams(-1, -2))
        if (WebChat.stopAt != 0L) row("Keep it on 15 more minutes", Theme.ink) { WebChat.extend(15 * 60_000L); WebChatService.refresh(a); toast("15 minutes added") }
        row("Stop and erase", Theme.err) {
            a.showSheet("Stop and erase?", "The server stops and all messages and files of this chat are erased.",
                listOf(Triple("Stop and erase", true, stop), Triple("Cancel", false, { })), danger = true)
        }
        pop.setBackgroundDrawable(a.box(Theme.card, 16, Theme.line))
        pop.isOutsideTouchable = true
        pop.elevation = a.dp(8).toFloat()
        pop.showAsDropDown(anchor, anchor.width - width, a.dp(6))
        return pop
    }

    /**
     * The chat page: only the QR code, the link, Copy and Share; "Go global" and "Stop server" in the top corner.
     * Messages and files live on the chat screen (WebChatRoom). Leaving the page does NOT stop the chat; only Stop and erase or the timer does.
     */
    private fun page() {
        a.window.addFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)   // only while this page is open; the service keeps the chat alive without it
        fun leave() { a.window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
        a.showPage("Web Chat", { leave(); a.chooseChat() }) {
            val page = this
            var menu: android.widget.PopupWindow? = null
            fun end() { stopAll(); leave(); a.chooseChat() }
            // connected devices and time left; a tap opens the chat screen again
            val line = a.label("", 14f, Theme.grey).apply { setPadding(a.dp(2), a.dp(4), a.dp(2), a.dp(8)) }
            addView(line, a.lp())

            val goGlobal = pill("Go global", Theme.acc)
            val stopServer = pill("Stop server", Theme.err)
            stopServer.setOnClickListener { menu = stopMenu(stopServer) { end() } }
            a.setHeaderActions(goGlobal, stopServer)

            val linkBox = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; gravity = android.view.Gravity.CENTER_HORIZONTAL }
            val dm = a.resources.displayMetrics
            val side = minOf(a.dp(280), dm.widthPixels - a.dp(72), maxOf(a.dp(160), dm.heightPixels - a.dp(330)))
            addView(linkBox, android.widget.LinearLayout.LayoutParams(minOf(a.dp(440), dm.widthPixels - a.dp(40)), -2).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL; it.topMargin = a.dp(8) })
            var shownLinks = ""
            fun links() {
                val local = WebChat.localLink(); val global = WebChat.globalLink()
                val sig = "$local|$global|${WebChat.globalState}|${WebChat.globalWanted}|" + (if (WebChat.globalState == 1) WebChat.globalStep() else "")
                if (sig == shownLinks) return
                shownLinks = sig; linkBox.removeAllViews()
                fun note(t: String, colour: Int) = linkBox.addView(a.label(t, 13f, colour).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 12))
                val main = global ?: local
                if (main != null) {
                    try {
                        val img = android.widget.ImageView(a)
                        img.setImageBitmap(LogoQr(a).encodeBitmap(main, com.google.zxing.BarcodeFormat.QR_CODE, side, side))
                        img.contentDescription = "QR code of the web chat link"
                        val card = android.widget.FrameLayout(a).apply {
                            background = a.box(-1, 24, 0); setPadding(a.dp(12), a.dp(12), a.dp(12), a.dp(12))   // white in both themes, so any camera reads it
                            addView(img, android.widget.FrameLayout.LayoutParams(side, side))
                        }
                        linkBox.addView(card, android.widget.LinearLayout.LayoutParams(-2, -2))
                    } catch (e: Exception) { }
                }
                if (WebChat.globalWanted && global == null) {
                    if (WebChat.globalState == 3) {
                        note("Could not go global" + (WebChat.globalNote?.let { ": $it" } ?: "") + ". It tries again by itself." + (if (local != null) " This code works on this Wi-Fi." else ""), Theme.err)
                        linkBox.addView(a.ghostButton("Try again now") { WebChat.retryGlobal(); links() }, a.lp(top = 8))
                    } else note("Going global\u2026 " + WebChat.globalStep() + (if (local != null) " For now this code works on this Wi-Fi only." else ""), Theme.grey)
                }
                if (main != null) {
                    linkBox.addView(a.label(main, 12f, Theme.grey).apply { gravity = android.view.Gravity.CENTER; maxLines = 2; ellipsize = android.text.TextUtils.TruncateAt.END }, a.lp(top = 12))
                    val row = android.widget.LinearLayout(a)
                    row.addView(a.ghostButton("Copy link") { copy(main) }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
                    row.addView(a.primaryButton("Share") { share(main) }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
                    linkBox.addView(row, a.lp(top = 8))
                    if (global != null && local != null) {   // the Wi-Fi link stays as a second, labelled choice
                        linkBox.addView(a.label("Same Wi-Fi only", 12f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 16))
                        linkBox.addView(a.ghostButton("Copy Wi-Fi link") { copy(local) }, a.lp(top = 6))
                    }
                } else if (!WebChat.globalWanted) note("This phone is not on a network right now.", Theme.err)
            }

            // "Close chat" / "Go global" on the chat screen
            fun roomCorner() {
                if (WebChat.globalWanted) sheet("Close this chat?", "All messages and files are erased.", listOf(
                    Triple("Close and erase", true, { end() }), Triple("Cancel", false, { })))
                else WebChat.startGlobal()
            }
            val room = WebChatRoom(a, { attachSheet(it) }, { save(it) }, { roomCorner() })
            goGlobal.setOnClickListener { if (!WebChat.globalWanted) { WebChat.startGlobal(); links() } else if (WebChat.globalState == 3) { WebChat.retryGlobal(); links() } }
            line.setOnClickListener { if (WebChat.connected().isNotEmpty() || WebChat.live().isNotEmpty()) room.show() }
            val seenDevices = HashSet<Int>()
            var prompted = false
            fun refresh() {
                val ids = WebChat.connected()
                val devices = if (ids.isEmpty()) "No device connected" else if (ids.size == 1) "1 device connected" else "${ids.size} devices connected"
                val left = WebChat.timeLeftMs()
                val canOpen = ids.isNotEmpty() || WebChat.live().isNotEmpty()
                line.text = devices + "  \u2022  " + (if (left == Long.MAX_VALUE) "on until you stop it" else fmt(left) + " left") + (if (canOpen) "  \u2022  Open chat \u203A" else "")
                goGlobal.text = if (!WebChat.globalWanted) "Go global" else when (WebChat.globalState) { 2 -> "Global \u2713"; 3 -> "Try again"; else -> "Going global\u2026" }
                links()
                if (WebChat.asker.isEmpty()) prompted = false
                else if (!prompted) {
                    prompted = true
                    sheet("Make this chat global?", WebChat.asker + " is asking. Anyone with the link and key can then join over the internet.", listOf(
                        Triple("Allow", false, { WebChat.startGlobal() }), Triple("Deny", false, { WebChat.asker = ""; WebChat.denied = true })))
                }
                if (seenDevices.addAll(ids)) room.show()   // a device that was not here before: the chat screen opens
                room.update(devices, if (WebChat.globalWanted) "Close chat" else "Go global")
            }
            refresh()
            val tick = object : Runnable {
                override fun run() {
                    // the person went to another screen: this page's updates end, the chat itself goes on
                    if (!line.isAttachedToWindow || page.visibility != android.view.View.VISIBLE) { menu?.dismiss(); room.close(); leave(); return }
                    if (!WebChat.running) { menu?.dismiss(); room.close(); toast("Web Chat has ended. Everything was erased."); leave(); a.chooseChat(); return }
                    refresh(); page.postDelayed(this, 1000)
                }
            }
            page.postDelayed(tick, 1000)
        }
    }
}
