package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import android.provider.DocumentsContract.Document as Doc
import android.util.Base64
import com.jcraft.jsch.ChannelShell
import com.jcraft.jsch.JSch
import com.jcraft.jsch.Session
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.FileInputStream
import java.io.FilterInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.zip.Deflater
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

/**
 * Share with a link, phone side (the phone is the server, like the laptop app's LinkShare.cs).
 * Rules: 32 random bytes in the URL (/s/<token>/), only the chosen files (by index, no paths from the visitor),
 * Range (206) for resuming, streamed ZIP without resume, optional password (cookie + try limit), expiry, Stop,
 * no scripts on the page, strict CSP, nosniff, noindex. NOT compiled or tested yet.
 */

class LinkFile(rel: String, val size: Long, val uri: Uri) {
    /** name inside the share, folders separated by "/", never "..", never a leading slash */
    val rel: String = rel.replace('\\', '/').split('/').filter { it.isNotEmpty() && it != "." && it != ".." }.joinToString("/").ifEmpty { "file" }
    val name: String get() = rel.substringAfterLast('/')
}

/** one download, shown in the live list */
class LinkDownload(val id: Int, val name: String, val total: Long, val who: String) {
    @Volatile var sent = 0L
    @Volatile var done = false
    @Volatile var failed = false
    val startedAt = SystemClock.elapsedRealtime()
}

class LinkServer(private val ctx: Context, val files: List<LinkFile>, password: String?, private val ttlMs: Long, private val deviceName: String) {
    private val ss = ServerSocket(0)
    val port: Int = ss.localPort
    val token: String = ByteArray(32).also { SecureRandom().nextBytes(it) }.let { Base64.encodeToString(it, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
    private val deadline = SystemClock.elapsedRealtime() + ttlMs
    private val pwHash: ByteArray? = password?.takeIf { it.isNotEmpty() }?.let { sha(it) }
    val hasPassword: Boolean get() = pwHash != null
    @Volatile var stoppedReason: String? = null
        private set
    val downloads = CopyOnWriteArrayList<LinkDownload>()
    var onStop: ((String) -> Unit)? = null
    private var tunnel: LinkTunnel? = null
    private val pool = Executors.newCachedThreadPool()
    private val sched = Executors.newSingleThreadScheduledExecutor()
    private val active = CopyOnWriteArraySet<Socket>()
    private val sessions = CopyOnWriteArraySet<String>()
    private val fails = ArrayList<Pair<String, Long>>()
    @Volatile private var nextId = 1
    private val rnd = SecureRandom()

    fun msLeft(): Long = maxOf(0L, deadline - SystemClock.elapsedRealtime())
    fun alive(): Boolean = stoppedReason == null && SystemClock.elapsedRealtime() < deadline
    fun attach(t: LinkTunnel?) { tunnel = t }
    val totalBytes: Long get() = files.sumOf { it.size }

    fun start() {
        pool.execute { acceptLoop() }
        sched.schedule({ stop("The link expired") }, ttlMs, TimeUnit.MILLISECONDS)
    }

    @Synchronized fun stop(reason: String) {
        if (stoppedReason != null) return
        stoppedReason = reason
        try { ss.close() } catch (e: Exception) { }
        for (s in active) { try { s.close() } catch (e: Exception) { } }
        try { tunnel?.stop() } catch (e: Exception) { }
        try { sched.shutdownNow() } catch (e: Exception) { }
        try { pool.shutdownNow() } catch (e: Exception) { }
        try { onStop?.invoke(reason) } catch (e: Exception) { }
    }

    private fun acceptLoop() {
        while (stoppedReason == null) {
            val s = try { ss.accept() } catch (e: IOException) { break }
            if (active.size >= 24) { try { s.close() } catch (e: Exception) { }; continue }
            active.add(s)
            try {
                pool.execute { try { handle(s) } catch (e: Throwable) { } finally { active.remove(s); try { s.close() } catch (e: Exception) { } } }
            } catch (e: Exception) { active.remove(s); try { s.close() } catch (x: Exception) { } }
        }
    }

    // ---------------- one request ----------------
    private fun readHead(inp: InputStream): String? {
        val sb = StringBuilder()
        while (sb.length < 8192) {
            val c = inp.read()
            if (c < 0) return null
            sb.append(c.toChar())
            if (sb.length >= 4 && sb.endsWith("\r\n\r\n")) return sb.toString()
        }
        return null
    }

    private fun handle(s: Socket) {
        s.soTimeout = 20000
        val inp = BufferedInputStream(s.getInputStream(), 8192)
        val out = BufferedOutputStream(s.getOutputStream(), 65536)
        val head = readHead(inp) ?: return
        val lines = head.split("\r\n")
        val first = lines[0].split(" ")
        if (first.size < 3) { text(out, 400, "Bad Request", "Bad request."); return }
        val method = first[0]
        val target = first[1]
        val h = HashMap<String, String>()
        for (i in 1 until lines.size) { val k = lines[i].indexOf(':'); if (k > 0) h[lines[i].substring(0, k).trim().lowercase()] = lines[i].substring(k + 1).trim() }
        if (method != "GET" && method != "HEAD" && method != "POST") { text(out, 405, "Method Not Allowed", "Not allowed."); return }
        val path = target.substringBefore('?')
        if (!path.startsWith("/s/")) { text(out, 404, "Not Found", "Not found."); return }
        val rest = path.substring(3)
        val tk = rest.substringBefore('/')
        if (!MessageDigest.isEqual(tk.toByteArray(), token.toByteArray())) { text(out, 404, "Not Found", "Not found."); return }
        if (!alive()) { text(out, 410, "Gone", "This link has stopped working."); return }
        if (!rest.contains('/')) { redirect(out, "/s/$token/"); return }
        val sub = rest.substringAfter('/')
        val head0 = method == "HEAD"
        val ip = who(h, s)
        val secure = (h["x-forwarded-proto"] ?: "").equals("https", true)
        if (sub == "login" && method == "POST") { login(out, inp, h, ip, secure); return }
        if (!authed(h)) {
            if (sub == "") html(out, 200, "OK", loginPage(false, ""), head0) else redirect(out, "/s/$token/")
            return
        }
        when {
            sub == "" -> html(out, 200, "OK", page(), head0)
            sub.startsWith("f/") -> {
                val i = sub.substring(2).toIntOrNull()
                if (i == null || i !in files.indices) text(out, 404, "Not Found", "Not found.") else serveFile(out, h, i, head0, ip)
            }
            sub == "zip" -> if (files.size > 1 && zipOk()) serveZip(out, head0, ip) else text(out, 404, "Not Found", "Not found.")
            else -> text(out, 404, "Not Found", "Not found.")
        }
    }

    private fun who(h: Map<String, String>, s: Socket): String {
        val x = h["x-forwarded-for"]?.split(',')?.lastOrNull()?.trim()   // the tunnel adds the real address at the end
        return if (!x.isNullOrEmpty()) x.take(45) else (s.inetAddress?.hostAddress ?: "?")
    }

    private fun authed(h: Map<String, String>): Boolean {
        if (pwHash == null) return true
        val c = h["cookie"] ?: return false
        for (p in c.split(';')) { val t = p.trim(); if (t.startsWith("mi=") && sessions.contains(t.substring(3))) return true }
        return false
    }

    private fun locked(ip: String): Boolean = synchronized(fails) {
        val now = SystemClock.elapsedRealtime()
        fails.removeAll { now - it.second > 600000L }
        fails.count { it.first == ip } >= 5 || fails.size >= 40
    }

    private fun login(out: OutputStream, inp: InputStream, h: Map<String, String>, ip: String, secure: Boolean) {
        val len = h["content-length"]?.toIntOrNull() ?: 0
        if (len !in 1..512) { text(out, 400, "Bad Request", "Bad request."); return }
        val b = ByteArray(len); var got = 0
        while (got < len) { val n = inp.read(b, got, len - got); if (n < 0) return; got += n }
        if (locked(ip)) { html(out, 429, "Too Many Requests", loginPage(true, "Too many wrong tries. Wait 10 minutes."), false); return }
        val raw = String(b, Charsets.ISO_8859_1).split('&').firstOrNull { it.startsWith("p=") }?.substring(2) ?: ""
        val pw = try { URLDecoder.decode(raw, "UTF-8") } catch (e: Exception) { "" }
        val ok = pwHash != null && MessageDigest.isEqual(sha(pw), pwHash)
        if (!ok) {
            synchronized(fails) { fails.add(ip to SystemClock.elapsedRealtime()) }
            html(out, 401, "Unauthorized", loginPage(true, "Wrong password."), false)
            return
        }
        val sid = ByteArray(24).also { rnd.nextBytes(it) }.let { Base64.encodeToString(it, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
        sessions.add(sid)
        val ck = "Set-Cookie: mi=$sid; Path=/s/$token/; HttpOnly; SameSite=Strict" + (if (secure) "; Secure" else "")
        head(out, 303, "See Other", listOf("Location: /s/$token/", ck, "Content-Length: 0"))
        out.flush()
    }

    // ---------------- answers ----------------
    private val sec = listOf(
        "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'",
        "X-Content-Type-Options: nosniff", "X-Robots-Tag: noindex, nofollow", "Referrer-Policy: no-referrer", "Cache-Control: no-store", "Connection: close")

    private fun head(out: OutputStream, code: Int, msg: String, extra: List<String>) {
        val sb = StringBuilder("HTTP/1.1 ").append(code).append(' ').append(msg).append("\r\n")
        for (e in extra) sb.append(e).append("\r\n")
        for (e in sec) sb.append(e).append("\r\n")
        sb.append("\r\n")
        out.write(sb.toString().toByteArray(Charsets.ISO_8859_1))
    }

    private fun html(out: OutputStream, code: Int, msg: String, body: String, headOnly: Boolean) {
        val b = body.toByteArray(Charsets.UTF_8)
        head(out, code, msg, listOf("Content-Type: text/html; charset=utf-8", "Content-Length: " + b.size))
        if (!headOnly) out.write(b)
        out.flush()
    }

    private fun text(out: OutputStream, code: Int, msg: String, body: String) {
        val b = body.toByteArray(Charsets.UTF_8)
        head(out, code, msg, listOf("Content-Type: text/plain; charset=utf-8", "Content-Length: " + b.size))
        out.write(b); out.flush()
    }

    private fun redirect(out: OutputStream, to: String) { head(out, 302, "Found", listOf("Location: $to", "Content-Length: 0")); out.flush() }

    private fun openAt(uri: Uri, off: Long): InputStream? {
        try {
            val pfd = ctx.contentResolver.openFileDescriptor(uri, "r")
            if (pfd != null) {
                val fis = FileInputStream(pfd.fileDescriptor)
                try {
                    if (off > 0) fis.channel.position(off)
                    return object : FilterInputStream(fis) {
                        override fun close() { try { super.close() } finally { try { pfd.close() } catch (e: Exception) { } } }
                    }
                } catch (e: IOException) {
                    try { fis.close() } catch (x: Exception) { }
                    try { pfd.close() } catch (x: Exception) { }
                }
            }
        } catch (e: Exception) { }
        val ins = ctx.contentResolver.openInputStream(uri) ?: return null
        var left = off
        while (left > 0) { val k = ins.skip(left); if (k <= 0) { if (ins.read() < 0) break; left-- } else left -= k }
        return ins
    }

    private fun disposition(name: String): String {
        val ascii = name.map { if (it.code in 32..126 && it != '"' && it != '\\' && it != ';') it else '_' }.joinToString("")
        val enc = URLEncoder.encode(name, "UTF-8").replace("+", "%20")
        return "Content-Disposition: attachment; filename=\"$ascii\"; filename*=UTF-8''$enc"
    }

    private fun serveFile(out: OutputStream, h: Map<String, String>, i: Int, headOnly: Boolean, ip: String) {
        val f = files[i]
        val total = f.size
        var start = 0L; var end = total - 1; var partial = false
        val m = Regex("^bytes=(\\d*)-(\\d*)$").find((h["range"] ?: "").trim())
        if (m != null && total > 0 && !(m.groupValues[1].isEmpty() && m.groupValues[2].isEmpty())) {
            val a = m.groupValues[1]; val b = m.groupValues[2]
            var bad = false
            if (a.isEmpty()) {
                val n = b.toLongOrNull()
                if (n == null || n <= 0) bad = true else { start = maxOf(0L, total - n); end = total - 1 }
            } else {
                val s0 = a.toLongOrNull()
                val e0 = if (b.isEmpty()) total - 1 else b.toLongOrNull()
                if (s0 == null || e0 == null) bad = true else { start = s0; end = minOf(e0, total - 1); if (start >= total || start > end) bad = true }
            }
            if (bad) { head(out, 416, "Range Not Satisfiable", listOf("Content-Range: bytes */$total", "Content-Length: 0")); out.flush(); return }
            partial = true
        }
        val len = if (total <= 0) 0L else end - start + 1
        val hd = ArrayList<String>()
        hd.add("Content-Type: application/octet-stream"); hd.add("Accept-Ranges: bytes"); hd.add(disposition(f.name)); hd.add("Content-Length: $len")
        if (partial) hd.add("Content-Range: bytes $start-$end/$total")
        head(out, if (partial) 206 else 200, if (partial) "Partial Content" else "OK", hd)
        if (headOnly || len == 0L) { out.flush(); return }
        val dl = LinkDownload(nextId++, f.name, len, ip)
        downloads.add(dl)
        try {
            val ins = openAt(f.uri, start) ?: throw IOException("cannot open")
            ins.use {
                val buf = ByteArray(65536); var left = len
                while (left > 0) {
                    val n = it.read(buf, 0, minOf(buf.size.toLong(), left).toInt())
                    if (n < 0) break
                    out.write(buf, 0, n); left -= n; dl.sent += n
                }
            }
            out.flush()
            if (dl.sent == len) dl.done = true else dl.failed = true
        } catch (e: IOException) { dl.failed = true }
    }

    /** zip is hidden when the set is near 4 GB: Android's zip writer is not trusted above that */
    private fun zipOk(): Boolean = totalBytes < 3500L * 1024 * 1024

    private class Chunked(val o: OutputStream) : OutputStream() {
        override fun write(b: Int) { write(byteArrayOf(b.toByte()), 0, 1) }
        override fun write(b: ByteArray, off: Int, len: Int) {
            if (len <= 0) return
            o.write((Integer.toHexString(len) + "\r\n").toByteArray()); o.write(b, off, len); o.write("\r\n".toByteArray())
        }
        override fun flush() { o.flush() }
        fun finish() { o.write("0\r\n\r\n".toByteArray()); o.flush() }
    }

    private fun serveZip(out: OutputStream, headOnly: Boolean, ip: String) {
        head(out, 200, "OK", listOf("Content-Type: application/zip", "Content-Disposition: attachment; filename=\"MoveIt-files.zip\"", "Transfer-Encoding: chunked"))
        if (headOnly) { out.flush(); return }
        val dl = LinkDownload(nextId++, "All files (ZIP)", totalBytes, ip)
        downloads.add(dl)
        try {
            val co = Chunked(out)
            val bo = BufferedOutputStream(co, 65536)
            val zip = ZipOutputStream(bo)
            zip.setLevel(Deflater.NO_COMPRESSION)   // photos and videos are already compressed; this keeps the phone cool
            val used = HashSet<String>()
            for (f in files) {
                var nm = f.rel; var k = 1
                while (!used.add(nm.lowercase())) { val dot = f.rel.lastIndexOf('.'); nm = if (dot > f.rel.lastIndexOf('/') + 1) f.rel.substring(0, dot) + " (" + (k++) + ")" + f.rel.substring(dot) else f.rel + " (" + (k++) + ")" }
                zip.putNextEntry(ZipEntry(nm))
                val ins = openAt(f.uri, 0L) ?: throw IOException("cannot open")
                ins.use {
                    val buf = ByteArray(65536)
                    while (true) { val n = it.read(buf); if (n < 0) break; zip.write(buf, 0, n); dl.sent += n }
                }
                zip.closeEntry()
            }
            zip.finish(); bo.flush(); co.finish()
            dl.done = true
        } catch (e: IOException) { dl.failed = true }
    }

    // ---------------- pages (same CSS as LinkShare.cs on the laptop) ----------------
    private fun esc(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;").replace("'", "&#39;")

    private fun fmt(n: Long): String = when {
        n >= 1L shl 30 -> "%.2f GB".format(n / 1073741824.0)
        n >= 1L shl 20 -> "%.1f MB".format(n / 1048576.0)
        n >= 1L shl 10 -> "%.0f KB".format(n / 1024.0)
        else -> "$n B"
    }

    private fun page(): String {
        val sb = StringBuilder()
        sb.append("<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><title>Files from ").append(esc(deviceName)).append("</title><style>").append(CSS).append("</style><main>")
        sb.append("<h1>Files from ").append(esc(deviceName)).append("</h1><p class=s>").append(files.size).append(if (files.size == 1) " file, " else " files, ").append(fmt(totalBytes)).append(". They come straight from that phone, so speed depends on its connection.</p><div class=card>")
        for (i in files.indices) {
            val it = files[i]
            sb.append("<div class=row><span class=n title='").append(esc(it.rel)).append("'>").append(esc(it.rel)).append("</span><span class=z>").append(fmt(it.size)).append("</span><a class=b href='f/").append(i).append("'>Download</a></div>")
        }
        sb.append("</div>")
        if (files.size > 1 && zipOk()) sb.append("<div class=all><a class='b o' href='zip'>Download all as ZIP</a><span class=z>One file, made while it downloads. If it breaks, start it again.</span></div>")
        sb.append("<footer>Sent with MOVE IT. This link stops working when the sender stops sharing.</footer></main></html>")
        return sb.toString()
    }

    private fun loginPage(wrong: Boolean, msg: String): String =
        "<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><title>Password needed</title><style>" + CSS + "</style><main>" +
        "<h1>Password needed</h1><p class=s>The sender protected these files.</p><div class=card style='padding:22px'><form method=post action='login'><label>Password<input type=password name=p autofocus autocomplete=off></label><button class=b type=submit>Open</button>" +
        (if (wrong) "<p class=e>" + esc(msg) + "</p>" else "") + "</form></div></main></html>"

    private companion object {
        fun sha(s: String): ByteArray = MessageDigest.getInstance("SHA-256").digest(s.toByteArray(Charsets.UTF_8))
        const val CSS = ":root{color-scheme:dark light;--bg:#101114;--card:#1c1e23;--line:#2a2d34;--text:#f3f4f6;--dim:#9aa0ab;--acc:#3e91ff;--accT:#0b1220}" +
            "@media (prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--text:#14161a;--dim:#5b6270;--acc:#1a73e8;--accT:#fff}}" +
            "*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font-family:'Segoe UI Variable','Segoe UI',system-ui,sans-serif;min-height:100vh;display:flex;justify-content:center;padding:28px 16px}" +
            "main{width:100%;max-width:640px}h1{font-size:28px;font-weight:600;margin:0 0 4px}p.s{color:var(--dim);margin:0 0 22px;font-size:14px}" +
            ".card{background:var(--card);border:1px solid var(--line);border-radius:24px;padding:8px 22px}" +
            ".row{display:flex;align-items:center;gap:14px;padding:14px 0;border-bottom:1px solid var(--line)}.row:last-child{border-bottom:0}" +
            ".n{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:600;font-size:14px}.z{color:var(--dim);font-size:12px;white-space:nowrap}" +
            "a.b,button.b{display:inline-block;background:var(--acc);color:var(--accT);border:0;border-radius:20px;min-height:40px;padding:9px 20px;font:600 14px 'Segoe UI Variable','Segoe UI',system-ui,sans-serif;text-decoration:none;cursor:pointer}" +
            "a.b.o{background:transparent;color:var(--text);border:1px solid var(--line)}.all{margin-top:18px;display:flex;gap:12px;align-items:center;flex-wrap:wrap}" +
            "input{width:100%;padding:11px 14px;border-radius:14px;border:1px solid var(--line);background:var(--bg);color:var(--text);font-size:15px;margin:8px 0 14px}.e{color:#ef4444;font-size:13px;margin:6px 0 0}" +
            "footer{color:var(--dim);font-size:12px;margin-top:22px}"
    }
}

/**
 * Public link through a reverse SSH tunnel to localhost.run (JSch, user "nokey", remote port 80 -> this phone's server).
 * localhost.run prints the https address (xxxx.lhr.life) on the shell channel. A third party relays the traffic
 * (it can see it). If this fails the screen offers the same-Wi-Fi link instead. NOT tested on a real phone yet.
 */
class LinkTunnel(private val localPort: Int, private val result: (String?, String?) -> Unit) {
    @Volatile private var stopped = false
    @Volatile private var sess: Session? = null

    fun start() { Thread({ run() }, "moveit-tunnel").also { it.isDaemon = true }.start() }

    fun stop() { stopped = true; try { sess?.disconnect() } catch (e: Exception) { } }

    private fun run() {
        try {
            val s = JSch().getSession("nokey", "localhost.run", 22)
            s.setConfig("StrictHostKeyChecking", "no")   // the host key is not pinned yet (decision for the owner)
            s.setServerAliveInterval(30000)
            s.connect(15000)
            sess = s
            s.setPortForwardingR(80, "localhost", localPort)
            val ch = s.openChannel("shell") as ChannelShell
            ch.setPty(false)
            val ins = ch.inputStream
            ch.connect(10000)
            val re = Regex("https://[A-Za-z0-9-]+\\.lhr\\.life")
            val acc = StringBuilder(); val b = ByteArray(1024)
            val until = SystemClock.elapsedRealtime() + 30000
            var url: String? = null
            while (!stopped && url == null && SystemClock.elapsedRealtime() < until && s.isConnected) {
                if (ins.available() > 0) { val n = ins.read(b); if (n > 0) { acc.append(String(b, 0, n)); url = re.find(acc)?.value } }
                else Thread.sleep(150)
            }
            if (stopped) return
            if (url == null) { result(null, "localhost.run did not answer"); try { s.disconnect() } catch (e: Exception) { }; return }
            result(url, null)
            while (!stopped && s.isConnected) { if (ins.available() > 0) ins.skip(ins.available().toLong()) else Thread.sleep(500) }
            if (!stopped) result(null, "the public link dropped")
        } catch (e: Throwable) {
            if (!stopped) result(null, (e.message ?: e.javaClass.simpleName).take(80))
        }
    }
}

/**
 * The "Share with a link" pages on the phone: setup (files, expiry, password) and the live page (link, QR, downloads, Stop).
 * Needs from MainActivity (internal): showPage(title, back, build), showSheet, showHome, keepRunning, boostWifi, field, label, lp, settingsCard.
 * MainActivity must route onActivityResult 71 / 72 to [onResult] and call [stopAll] in onDestroy. NOT compiled or tested yet.
 */
class ShareLinkScreen(private val a: MainActivity) {
    companion object { const val REQ_FILES = 71; const val REQ_TREE = 72 }
    private val ui = android.os.Handler(android.os.Looper.getMainLooper())
    private val picked = ArrayList<LinkFile>()
    private var expiry = 1
    private var server: LinkServer? = null
    private var tunnel: LinkTunnel? = null
    @Volatile private var publicUrl: String? = null
    @Volatile private var tunnelState = 0   // 0 none, 1 connecting, 2 ready, 3 failed
    @Volatile private var tunnelNote: String? = null
    private var summary: android.widget.TextView? = null
    private var startBtn: android.view.View? = null
    private var clearBtn: android.view.View? = null
    private var pwField: android.widget.EditText? = null
    private var password = ""
    private var linkV: android.widget.TextView? = null
    private var statusV: android.widget.TextView? = null
    private var metaV: android.widget.TextView? = null
    private var qrV: android.widget.ImageView? = null
    private var dlBox: android.widget.LinearLayout? = null
    private var retryBtn: android.view.View? = null
    private var shownLink = ""
    private var polling = false

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()

    fun show() { if (server?.alive() == true) showLive() else showSetup() }

    fun stopAll() { try { server?.stop("The app closed") } catch (e: Exception) { }; try { tunnel?.stop() } catch (e: Exception) { } }

    // ---------------- setup ----------------
    private fun showSetup() {
        a.showPage("Share with a link", { a.showHome() }) {
            addView(a.label("This phone becomes the server. Files go straight from here to whoever opens the link. Nothing is uploaded to a cloud.", 13f, Theme.grey), a.lp(bottom = 14))
            addView(a.settingsCard("Files", "Pick files or a whole folder.") {
                addView(a.ghostButton("Choose files") { pickFiles() })
                addView(a.ghostButton("Choose a folder") { pickFolder() })
                summary = a.label("", 13f, Theme.ink).also { addView(it, a.lp(top = 12)) }
                clearBtn = a.ghostButton("Clear the list") { picked.clear(); refreshSetup() }.also { addView(it) }
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Link lasts", "It stops by itself after this time.") {
                addView(Segmented(a, listOf("1 hour", "24 hours", "7 days"), expiry) { expiry = it }, a.lp(top = 10))
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Password", "Optional. Leave it empty for no password.") {
                pwField = a.field(this, "Password", android.text.InputType.TYPE_CLASS_TEXT or android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD).also { it.setText(password) }
            }, a.lp(bottom = 12))
            startBtn = a.primaryButton("Start sharing") { start() }.also { addView(it) }
            refreshSetup()
        }
    }

    private fun refreshSetup() {
        val n = picked.size
        summary?.text = if (n == 0) "Nothing chosen yet." else "$n " + (if (n == 1) "file" else "files") + ", " + a.fmtBytes(picked.sumOf { it.size })
        clearBtn?.visibility = if (n == 0) android.view.View.GONE else android.view.View.VISIBLE
        startBtn?.alpha = if (n == 0) 0.4f else 1f
    }

    private fun pickFiles() {
        try { a.startActivityForResult(android.content.Intent(android.content.Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(android.content.Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(android.content.Intent.EXTRA_ALLOW_MULTIPLE, true) }, REQ_FILES) }
        catch (e: Exception) { toast("No file picker found on this phone.") }
    }

    private fun pickFolder() {
        try { a.startActivityForResult(android.content.Intent(android.content.Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_TREE) }
        catch (e: Exception) { toast("No folder picker found on this phone.") }
    }

    fun onResult(rq: Int, rs: Int, data: android.content.Intent?) {
        if (rs != android.app.Activity.RESULT_OK || data == null) return
        Thread {
            val add = ArrayList<LinkFile>()
            try {
                if (rq == REQ_FILES) {
                    val uris = ArrayList<Uri>()
                    data.clipData?.let { for (i in 0 until it.itemCount) uris.add(it.getItemAt(i).uri) }
                    if (uris.isEmpty()) data.data?.let { uris.add(it) }
                    for (u in uris) {
                        try { a.contentResolver.takePersistableUriPermission(u, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (e: Exception) { }
                        var name = "file"; var size = -1L
                        a.contentResolver.query(u, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME, android.provider.OpenableColumns.SIZE), null, null, null)?.use { c ->
                            if (c.moveToFirst()) { c.getString(0)?.let { name = it }; if (!c.isNull(1)) size = c.getLong(1) }
                        }
                        if (size < 0) try { a.contentResolver.openFileDescriptor(u, "r")?.use { size = it.statSize } } catch (e: Exception) { }
                        if (size >= 0) add.add(LinkFile(name, size, u))
                    }
                } else {
                    val tree = data.data ?: return@Thread
                    try { a.contentResolver.takePersistableUriPermission(tree, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (e: Exception) { }
                    val root = android.provider.DocumentsContract.getTreeDocumentId(tree)
                    var top = "folder"
                    a.contentResolver.query(android.provider.DocumentsContract.buildDocumentUriUsingTree(tree, root), arrayOf(android.provider.DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c -> if (c.moveToFirst()) c.getString(0)?.let { top = it } }
                    walk(tree, root, "$top/", add)
                }
            } catch (e: Exception) { }
            ui.post {
                val seen = picked.map { it.uri.toString() }.toHashSet()
                for (f in add) if (seen.add(f.uri.toString())) picked.add(f)
                refreshSetup()
                if (add.isEmpty()) toast("I could not read any file from that choice.")
            }
        }.start()
    }

    private fun walk(tree: Uri, docId: String, prefix: String, out: MutableList<LinkFile>) {
        val kids = android.provider.DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
        a.contentResolver.query(kids, arrayOf(Doc.COLUMN_DOCUMENT_ID, Doc.COLUMN_DISPLAY_NAME, Doc.COLUMN_MIME_TYPE, Doc.COLUMN_SIZE), null, null, null)?.use { c ->
            while (c.moveToNext() && out.size < 5000) {
                val id = c.getString(0) ?: continue
                val name = c.getString(1) ?: "file"; val mime = c.getString(2) ?: ""
                val size = if (c.isNull(3)) -1L else c.getLong(3)
                if (mime == Doc.MIME_TYPE_DIR) walk(tree, id, "$prefix$name/", out)
                else if (size >= 0) out.add(LinkFile(prefix + name, size, android.provider.DocumentsContract.buildDocumentUriUsingTree(tree, id)))
            }
        }
    }

    // ---------------- start / stop ----------------
    private fun start() {
        pwField?.let { password = it.text.toString() }
        if (picked.isEmpty()) { toast("Choose at least one file first."); return }
        val sp = a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE)
        if (sp.getBoolean("link_notice", false)) { go(); return }
        a.showSheet("Before I share", "Anyone who has the link can download these files until the link stops. The public link goes through localhost.run, a free service run by someone else, so that service can see the traffic. Do not share secrets this way.",
            listOf(Triple("I understand, start", true, { sp.edit().putBoolean("link_notice", true).apply(); go() }), Triple("Cancel", false, { })))
    }

    private fun go() {
        val ttl = longArrayOf(3600000L, 86400000L, 604800000L)[expiry]
        val name = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "").ifBlank { android.os.Build.MANUFACTURER + " " + android.os.Build.MODEL }.trim().take(40)
        val srv = try { LinkServer(a, picked.toList(), password, ttl, name) } catch (e: Exception) { toast("Could not start the server."); return }
        srv.onStop = { reason -> ui.post { a.keepRunning(false); a.boostWifi(false); server = null; tunnel = null; showStopped(reason) } }
        server = srv; srv.start(); a.keepRunning(true); a.boostWifi(true)
        startTunnel(srv)
        showLive()
    }

    private fun startTunnel(srv: LinkServer) {
        try { tunnel?.stop() } catch (e: Exception) { }
        tunnelState = 1; publicUrl = null; tunnelNote = null
        val t = LinkTunnel(srv.port) { url, err -> publicUrl = url; tunnelNote = err; tunnelState = if (url != null) 2 else 3; ui.post { refreshLive() } }
        tunnel = t; srv.attach(t); t.start()
    }

    private fun askStop() {
        a.showSheet("Stop sharing?", "The link stops working right away.", listOf(Triple("Stop sharing", true, { server?.stop("You stopped sharing"); Unit }), Triple("Keep sharing", false, { })), danger = true)
    }

    private fun showStopped(reason: String) {
        a.showPage("Sharing stopped", { a.showHome() }) {
            addView(a.settingsCard(reason, "The link no longer works. Nobody can download these files from this phone.") {
                addView(a.primaryButton("Done") { a.showHome() })
            })
        }
    }

    // ---------------- live page ----------------
    private fun lanLink(srv: LinkServer): String? = P2p.localIps().firstOrNull()?.let { "http://$it:${srv.port}/s/${srv.token}/" }

    private fun showLive() {
        val srv = server ?: return showSetup()
        a.showPage("Sharing", { askStop() }) {
            addView(a.settingsCard("Link", "") {
                linkV = a.label("", 14f, Theme.ink, true).also { it.setTextIsSelectable(true); addView(it, a.lp(top = 8)) }
                statusV = a.label("", 12f, Theme.grey).also { addView(it, a.lp(top = 6)) }
                val row = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL }
                row.addView(a.ghostButton("Copy") { currentLink()?.let { l -> (a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("MOVE IT link", l)); toast("Link copied.") } }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
                row.addView(a.ghostButton("Share") { currentLink()?.let { l -> try { a.startActivity(android.content.Intent.createChooser(android.content.Intent(android.content.Intent.ACTION_SEND).setType("text/plain").putExtra(android.content.Intent.EXTRA_TEXT, l), "Share link")) } catch (e: Exception) { } } }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
                addView(row)
                retryBtn = a.ghostButton("Try the public link again") { server?.let { startTunnel(it); refreshLive() } }.also { it.visibility = android.view.View.GONE; addView(it) }
                qrV = android.widget.ImageView(a).also { addView(it, a.lp(w = 200, h = 200, top = 14).also { p -> p.gravity = android.view.Gravity.CENTER_HORIZONTAL }) }
                metaV = a.label("", 12f, Theme.grey).also { addView(it, a.lp(top = 10)) }
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Downloads", "Who is downloading right now.") { dlBox = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }; addView(dlBox) }, a.lp(bottom = 12))
            addView(a.dangerButton("Stop sharing") { askStop() })
        }
        shownLink = ""
        refreshLive()
        if (!polling) { polling = true; ui.post(poll) }
    }

    private val poll = object : Runnable {
        override fun run() {
            val v = statusV
            if (server != null && v != null && v.isAttachedToWindow) { refreshLive(); ui.postDelayed(this, 800) } else polling = false
        }
    }

    private fun currentLink(): String? { val s = server ?: return null; return publicUrl?.let { "$it/s/${s.token}/" } ?: lanLink(s) }

    private fun refreshLive() {
        val srv = server ?: return
        val link = currentLink()
        linkV?.text = link ?: "No network. Join Wi-Fi first."
        statusV?.text = when (tunnelState) {
            1 -> "Making the public link… The same-Wi-Fi link works already."
            2 -> "Public link is ready. It works on any network (https)."
            3 -> "No public link (" + (tunnelNote ?: "failed") + "). This link works on the same Wi-Fi only and is not encrypted."
            else -> ""
        }
        statusV?.setTextColor(if (tunnelState == 3) Theme.warn else Theme.grey)
        retryBtn?.visibility = if (tunnelState == 3) android.view.View.VISIBLE else android.view.View.GONE
        if (link != null && link != shownLink) {
            shownLink = link
            try { val px = a.dp(200); qrV?.setImageBitmap(com.journeyapps.barcodescanner.BarcodeEncoder().encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
        }
        metaV?.text = "Stops in " + a.fmtTime(srv.msLeft() / 1000) + "  •  " + (if (srv.hasPassword) "password on" else "no password") + "  •  " + srv.files.size + (if (srv.files.size == 1) " file" else " files")
        val box = dlBox ?: return
        box.removeAllViews()
        val list = srv.downloads.toList().takeLast(8).reversed()
        if (list.isEmpty()) box.addView(a.label("Nobody has downloaded anything yet.", 13f, Theme.grey), a.lp(top = 8))
        for (d in list) {
            val st = if (d.failed) "Stopped" else if (d.done) "Done" else "Downloading"
            box.addView(a.label(d.name, 14f, Theme.ink), a.lp(top = 10))
            box.addView(a.label(st + "  •  " + a.fmtBytes(d.sent) + " of " + a.fmtBytes(d.total) + "  •  " + d.who, 12f, if (d.failed) Theme.err else if (d.done) Theme.ok else Theme.grey))
            box.addView(android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply {
                max = 1000; progress = if (d.total > 0) (d.sent * 1000 / d.total).toInt() else 1000
                progressTintList = android.content.res.ColorStateList.valueOf(Theme.acc); progressBackgroundTintList = android.content.res.ColorStateList.valueOf(Theme.track)
            }, a.lp(h = 6, top = 6))
        }
    }
}
