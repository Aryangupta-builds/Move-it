package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import android.provider.DocumentsContract.Document as Doc
import android.util.Base64
import com.jcraft.jsch.ChannelShell
import com.jcraft.jsch.JSch
import com.jcraft.jsch.Session
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Matrix
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.ByteArrayOutputStream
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
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.Executors
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import java.util.zip.Deflater
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

/**
 * Share with a link, phone side (the phone is the server, like the laptop app's LinkShare.cs).
 * Rules: 32 random bytes in the URL (/s/<token>/), only the chosen files (by index, no paths from the visitor),
 * Range (206) for resuming, streamed ZIP without resume, optional password (cookie + try limit), expiry, Stop,
 * no scripts on the page, strict CSP (images only from itself or inline), nosniff, noindex. The pages are the same HTML and CSS as LinkShare.cs.
 */

class LinkFile(rel: String, val size: Long, val uri: Uri) {
    /** name inside the share, folders separated by "/", never "..", never a leading slash */
    val rel: String = rel.replace('\\', '/').split('/').filter { it.isNotEmpty() && it != "." && it != ".." }.joinToString("/").ifEmpty { "file" }
    val name: String get() = rel.substringAfterLast('/')
}

/** The one running link share. The state lives here (not in the screen), so the share goes on when the app is closed. [ShareService] keeps the process alive and shows the notification. */
object ShareRun {
    @Volatile var server: LinkServer? = null
    @Volatile var tunnel: LinkTunnel? = null
    @Volatile var publicUrl: String? = null
    @Volatile var tunnelState = 0   // 0 none, 1 connecting, 2 ready, 3 failed
    @Volatile var tunnelNote: String? = null
    /** true = "Share locally": the link is the phone's Wi-Fi address (plain http, same network only) and NO tunnel is ever started; false = "Share globally" */
    @Volatile var local = false
    /** set by the share screen while it is on show; null when the app is closed */
    @Volatile var uiStop: ((String) -> Unit)? = null
    /** why the last share ended, kept until the share screen is opened again */
    @Volatile var lastStop: String? = null

    val running: Boolean get() = server?.alive() == true

    @Volatile var failures = 0; private set
    @Volatile var retryAt = 0L; private set

    /** (re)make the public link. No screen needed: it is also used by the automatic retry below. */
    fun startTunnel(srv: LinkServer) {
        try { tunnel?.stop() } catch (e: Exception) { }
        tunnelState = 1; publicUrl = null
        val t = LinkTunnel(srv.port) { url, err ->
            publicUrl = url; tunnelNote = err; tunnelState = if (url != null) 2 else 3
            if (url != null) failures = 0
            else { failures++; retryAt = SystemClock.elapsedRealtime() + minOf(60_000L, 5_000L shl minOf(failures - 1, 4)) }   // 5, 10, 20, 40, then 60 s
        }
        tunnel = t; srv.attach(t); t.start()
    }

    /** called every few seconds by ShareService: if the public link dropped (Wi-Fi changed, no network for a while), make it again. The address changes then, the live page shows the new one. */
    fun retryIfNeeded() {
        val s = server ?: return
        if (tunnelState == 3 && s.alive() && SystemClock.elapsedRealtime() >= retryAt) startTunnel(s)
    }

    fun begin(c: Context, srv: LinkServer) {
        val app = c.applicationContext
        lastStop = null; failures = 0; retryAt = 0L
        server = srv
        srv.onStop = { reason -> ended(app, reason) }
        ShareService.start(app)
    }

    private fun ended(app: Context, reason: String) {
        server = null; tunnel = null; publicUrl = null; tunnelState = 0; tunnelNote = null; local = false
        ShareService.stopNow(app, reason)
        val ui = uiStop
        if (ui != null) ui(reason) else lastStop = reason
    }
}

/** one download, shown in the live list */
class LinkDownload(val id: Int, val name: String, val total: Long, val who: String) {
    @Volatile var sent = 0L
    @Volatile var done = false
    @Volatile var failed = false
    @Volatile var fileIdx = -1   // which file of the list this is (-1 = the ZIP), so the web page can ask for the progress of one file
    val startedAt = SystemClock.elapsedRealtime()
}

class LinkServer(private val ctx: Context, val files: List<LinkFile>, password: String?, private val ttlMs: Long, private val deviceName: String) {
    private val ss = ServerSocket(0)
    val port: Int = ss.localPort
    val token: String = ByteArray(32).also { SecureRandom().nextBytes(it) }.let { Base64.encodeToString(it, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
    @Volatile private var deadline = SystemClock.elapsedRealtime() + ttlMs
    @Volatile private var pwHash: ByteArray? = password?.takeIf { it.isNotEmpty() }?.let { sha(it) }
    val hasPassword: Boolean get() = pwHash != null

    /** turn the password on, change it, or remove it (null) while sharing; everybody who was let in has to log in again */
    fun setPassword(pw: String?) {
        pwHash = pw?.takeIf { it.isNotEmpty() }?.let { sha(it) }
        sessions.clear()
        synchronized(fails) { fails.clear() }
    }
    @Volatile var stoppedReason: String? = null
        private set
    val downloads = CopyOnWriteArrayList<LinkDownload>()
    var onStop: ((String) -> Unit)? = null
    /** called once, when every file has been downloaded completely */
    var onAllDone: (() -> Unit)? = null
    /** true = stop by itself after the last download (after [keepAfterMs]); false = keep going until the link expires */
    @Volatile var autoStop = true
    @Volatile var keepAfterMs = 0L
    private val doneFiles = java.util.concurrent.ConcurrentHashMap.newKeySet<Int>()
    val filesDone: Int get() = doneFiles.size
    @Volatile var allDoneAt = 0L
        private set
    @Volatile private var autoStopAt = 0L
    private var expiryTask: java.util.concurrent.ScheduledFuture<*>? = null
    private var autoStopTask: java.util.concurrent.ScheduledFuture<*>? = null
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
        expiryTask = sched.schedule({ stop("The link expired") }, ttlMs, TimeUnit.MILLISECONDS)
    }

    /** milliseconds until the link stops for any reason (time is up, or the auto-stop after the last download) */
    fun stopsInMs(): Long {
        val t = msLeft()
        val a = autoStopAt
        return if (a != 0L) minOf(t, maxOf(0L, a - SystemClock.elapsedRealtime())) else t
    }

    /** more time for the link (the Extend button); also moves a pending auto-stop later */
    @Synchronized fun extend(ms: Long) {
        if (stoppedReason != null || ms <= 0L) return
        deadline += ms
        try {
            expiryTask?.cancel(false)
            expiryTask = sched.schedule({ stop("The link expired") }, msLeft(), TimeUnit.MILLISECONDS)
            if (autoStopAt != 0L && autoStopTask != null) {
                autoStopTask?.cancel(false)
                autoStopAt += ms
                autoStopTask = sched.schedule({ stop("All files were downloaded") }, maxOf(0L, autoStopAt - SystemClock.elapsedRealtime()), TimeUnit.MILLISECONDS)
            }
        } catch (e: Exception) { }
    }

    /** one file has been sent completely; when that was the last one, start the auto-stop timer */
    private fun fileDone(i: Int) {
        doneFiles.add(i)
        if (doneFiles.size < files.size) return
        synchronized(this) {
            if (allDoneAt != 0L || stoppedReason != null) return
            allDoneAt = SystemClock.elapsedRealtime()
            try { onAllDone?.invoke() } catch (e: Exception) { }
            if (autoStop) {
                val wait = maxOf(keepAfterMs, 4000L)   // at least 4 s, so the web page can still show "Done"
                autoStopAt = allDoneAt + wait
                try { autoStopTask = sched.schedule({ stop("All files were downloaded") }, wait, TimeUnit.MILLISECONDS) } catch (e: Exception) { }
            }
        }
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
            if (!privateClient(s)) { try { s.close() } catch (e: Exception) { }; continue }   // not this phone (tunnel) and not a private network: closed at once
            if (active.size >= 24) { try { s.close() } catch (e: Exception) { }; continue }
            active.add(s)
            try {
                pool.execute { try { handle(s) } catch (e: Throwable) { } finally { active.remove(s); try { s.close() } catch (e: Exception) { } } }
            } catch (e: Exception) { active.remove(s); try { s.close() } catch (x: Exception) { } }
        }
    }

    /** Only this phone itself (the tunnel connects from 127.0.0.1) and private networks may connect: 10/8, 172.16/12, 192.168/16, link-local, IPv6 unique-local (fc00::/7). Same rule for the local and the global link. */
    private fun privateClient(s: Socket): Boolean {
        val ad = s.inetAddress ?: return false
        if (ad.isLoopbackAddress || ad.isSiteLocalAddress || ad.isLinkLocalAddress) return true
        val b = ad.address
        return b.size == 16 && (b[0].toInt() and 0xFE) == 0xFC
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
        if (!alive()) { html(out, 410, "Gone", stoppedPage(), method == "HEAD"); return }
        if (!rest.contains('/')) { redirect(out, "/s/$token/"); return }
        val sub = rest.substringAfter('/')
        val head0 = method == "HEAD"
        val ip = who(h, s)
        val secure = (h["x-forwarded-proto"] ?: "").equals("https", true)
        if (sub == "login" && method == "POST") { login(out, inp, h, ip, secure); return }
        if (!authed(h)) {
            if (sub == "") html(out, 200, "OK", loginPage(false, "", secure), head0) else redirect(out, "/s/$token/")
            return
        }
        when {
            sub == "" -> {
                // the one-by-one download needs a small script: allowed only on this page, only with this random nonce
                val nn = if (files.size in 2..MAX_SEQ) Base64.encodeToString(ByteArray(16).also { rnd.nextBytes(it) }, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) else null
                html(out, 200, "OK", page(nn), head0, nn)
            }
            sub == "st" -> {
                val i = target.substringAfter('?', "").split('&').firstOrNull { it.startsWith("i=") }?.substring(2)?.toIntOrNull()
                if (i == null || i !in files.indices) text(out, 404, "Not Found", "Not found.") else json(out, statusJson(i, ip), head0)
            }
            sub.startsWith("f/") -> {
                val i = sub.substring(2).toIntOrNull()
                if (i == null || i !in files.indices) text(out, 404, "Not Found", "Not found.") else serveFile(out, h, i, head0, ip)
            }
            sub.startsWith("t/") -> {
                val i = sub.substring(2).toIntOrNull()
                val sz = target.substringAfter('?', "").let { q -> if (q.isEmpty()) "" else if (q == "s=s" || q == "s=l") q.substring(2) else "bad" }   // only s or l are accepted
                if (i == null || i !in files.indices || sz == "bad") text(out, 404, "Not Found", "Not found.") else serveThumb(out, i, sz == "l", head0)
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
        if (locked(ip)) { html(out, 429, "Too Many Requests", loginPage(true, "Too many wrong tries. Wait 10 minutes.", secure), false); return }
        val raw = String(b, Charsets.ISO_8859_1).split('&').firstOrNull { it.startsWith("p=") }?.substring(2) ?: ""
        val pw = try { URLDecoder.decode(raw, "UTF-8") } catch (e: Exception) { "" }
        val ph = pwHash
        val ok = ph != null && MessageDigest.isEqual(sha(pw), ph)
        if (!ok) {
            synchronized(fails) { fails.add(ip to SystemClock.elapsedRealtime()) }
            html(out, 401, "Unauthorized", loginPage(true, "Wrong password.", secure), false)
            return
        }
        val sid = ByteArray(24).also { rnd.nextBytes(it) }.let { Base64.encodeToString(it, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
        sessions.add(sid)
        val ck = "Set-Cookie: mi=$sid; Path=/s/$token/; HttpOnly; SameSite=Strict" + (if (secure) "; Secure" else "")
        html(out, 200, "OK", unlockedPage(secure), false, null, listOf(ck))   // the padlock opens for a moment, then the page goes on to the files (meta refresh, no script)
    }

    /** progress of one file for the web page: only counts and flags, for the visitor that asks */
    private fun statusJson(i: Int, ip: String): String {
        var best: LinkDownload? = null
        for (d in downloads) {
            if (d.fileIdx != i || d.who != ip) continue
            val b = best
            val run = !d.done && !d.failed
            val bRun = b != null && !b.done && !b.failed
            if (b == null || (run && !bRun) || (run == bRun && d.id > b.id)) best = d
        }
        val b = best ?: return "{\"id\":0,\"s\":0,\"t\":0,\"d\":0,\"f\":0}"
        return "{\"id\":${b.id},\"s\":${b.sent},\"t\":${b.total},\"d\":${if (b.done) 1 else 0},\"f\":${if (b.failed) 1 else 0}}"
    }

    private fun json(out: OutputStream, body: String, headOnly: Boolean) {
        val b = body.toByteArray(Charsets.UTF_8)
        head(out, 200, "OK", listOf("Content-Type: application/json; charset=utf-8", "Content-Length: " + b.size))
        if (!headOnly) out.write(b)
        out.flush()
    }

    // ---------------- answers ----------------
    private fun csp(nonce: String?): String =
        "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'" +
            (if (nonce != null) "; script-src 'nonce-$nonce'; connect-src 'self'" else "")

    private val sec = listOf(
        "X-Content-Type-Options: nosniff", "X-Robots-Tag: noindex, nofollow", "Referrer-Policy: no-referrer", "Cache-Control: no-store", "Connection: close")

    private fun head(out: OutputStream, code: Int, msg: String, extra: List<String>, nonce: String? = null) {
        val sb = StringBuilder("HTTP/1.1 ").append(code).append(' ').append(msg).append("\r\n")
        for (e in extra) sb.append(e).append("\r\n")
        sb.append(csp(nonce)).append("\r\n")
        for (e in sec) sb.append(e).append("\r\n")
        sb.append("\r\n")
        out.write(sb.toString().toByteArray(Charsets.ISO_8859_1))
    }

    private fun html(out: OutputStream, code: Int, msg: String, body: String, headOnly: Boolean, nonce: String? = null, extra: List<String> = emptyList()) {
        val b = body.toByteArray(Charsets.UTF_8)
        head(out, code, msg, listOf("Content-Type: text/html; charset=utf-8", "Content-Length: " + b.size) + extra, nonce)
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
        if (headOnly) { out.flush(); return }
        val dl = LinkDownload(nextId++, f.name, len, ip)
        dl.fileIdx = i
        downloads.add(dl)
        if (len == 0L) { dl.done = true; out.flush(); fileDone(i); return }   // an empty file: nothing to send, but it is a finished download, so the web page shows "Done" and not "Did not start"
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
            if (dl.sent == len) { dl.done = true; if (end == total - 1) fileDone(i) } else dl.failed = true
        } catch (e: IOException) { dl.failed = true }
    }

    // ---------------- thumbnails (images only, JPEG, kept in memory) ----------------
    // Two sizes, same as LinkShare.cs: /t/<i> = small (192 px, <= 256 KB) for the tiles, /t/<i>?s=l = large (800 px, <= 400 KB) for the big preview.
    private val thumbs = ConcurrentHashMap<Int, ByteArray>()   // key = index * 2 + (1 if large); an empty array means "no thumbnail for this file"
    private val thumbGate = Semaphore(2)

    private fun hasThumb(name: String): Boolean = name.substringAfterLast('.', "").lowercase() in setOf("jpg", "jpeg", "png", "gif", "webp", "bmp", "heic", "heif")

    private fun makeThumb(f: LinkFile, large: Boolean): ByteArray {
        val none = ByteArray(0)
        val target = if (large) 800 else 192
        val cap = if (large) 400 * 1024 else 256 * 1024
        if (!hasThumb(f.name) || f.size <= 0 || f.size > 60L * 1024 * 1024) return none
        try {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            openAt(f.uri, 0L)?.use { BitmapFactory.decodeStream(it, null, bounds) }
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return none   // e.g. HEIC on an old Android: the page shows the type badge
            var sample = 1
            while (bounds.outWidth / (sample * 2) >= target * 2 && bounds.outHeight / (sample * 2) >= target * 2) sample *= 2
            val opts = BitmapFactory.Options().apply { inSampleSize = sample }
            val bmp = openAt(f.uri, 0L)?.use { BitmapFactory.decodeStream(it, null, opts) } ?: return none
            var rot = 0
            try {
                openAt(f.uri, 0L)?.use {
                    rot = when (android.media.ExifInterface(it).getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, android.media.ExifInterface.ORIENTATION_NORMAL)) {
                        android.media.ExifInterface.ORIENTATION_ROTATE_90 -> 90
                        android.media.ExifInterface.ORIENTATION_ROTATE_180 -> 180
                        android.media.ExifInterface.ORIENTATION_ROTATE_270 -> 270
                        else -> 0
                    }
                }
            } catch (e: Exception) { }
            val longest = maxOf(bmp.width, bmp.height)
            val m = Matrix()
            if (longest > target) { val sc = target.toFloat() / longest; m.postScale(sc, sc) }   // never enlarge
            if (rot != 0) m.postRotate(rot.toFloat())
            val scaled = Bitmap.createBitmap(bmp, 0, 0, bmp.width, bmp.height, m, true)
            // JPEG has no transparency: paint on white so a transparent PNG does not turn black
            val flat = Bitmap.createBitmap(scaled.width, scaled.height, Bitmap.Config.ARGB_8888)
            Canvas(flat).apply { drawColor(android.graphics.Color.WHITE); drawBitmap(scaled, 0f, 0f, null) }
            if (scaled !== bmp) scaled.recycle()
            bmp.recycle()
            var best = none
            for (q in intArrayOf(80, 65, 50, 35)) {
                val bo = ByteArrayOutputStream()
                flat.compress(Bitmap.CompressFormat.JPEG, q, bo)
                val b = bo.toByteArray()
                if (b.size <= cap) { best = b; break }
            }
            flat.recycle()
            return best
        } catch (e: Throwable) { return none }   // includes out-of-memory on a huge picture: the page then shows the type badge
    }

    private fun serveThumb(out: OutputStream, i: Int, large: Boolean, headOnly: Boolean) {
        val key = i * 2 + (if (large) 1 else 0)
        val cached = thumbs[key]
        val b: ByteArray = if (cached != null && cached.isNotEmpty()) cached else {
            try { thumbGate.acquire() } catch (e: InterruptedException) { return }
            try { makeThumb(files[i], large).also { if (thumbs.size > 300) thumbs.clear(); thumbs[key] = it } } finally { thumbGate.release() }
        }
        if (b.isEmpty()) { text(out, 404, "Not Found", "Not found."); return }
        head(out, 200, "OK", listOf("Content-Type: image/jpeg", "Content-Length: " + b.size))
        if (!headOnly) out.write(b)
        out.flush()
    }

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
            for (k in files.indices) doneFiles.add(k)
            fileDone(0)
        } catch (e: IOException) { dl.failed = true }
    }

    // ---------------- pages (same HTML and CSS as LinkShare.cs on the laptop; light + dark, no scripts, logo and icons inline) ----------------
    private fun esc(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;").replace("'", "&#39;")

    private fun fmt(n: Long): String = when {
        n >= 1L shl 30 -> "%.2f GB".format(n / 1073741824.0)
        n >= 1L shl 20 -> "%.1f MB".format(n / 1048576.0)
        n >= 1L shl 10 -> "%.0f KB".format(n / 1024.0)
        else -> "$n B"
    }

    private fun ext(name: String): String = if (name.contains('.')) name.substringAfterLast('.').lowercase() else ""

    private fun kind(name: String): String = when (ext(name)) {
        "jpg", "jpeg", "png", "gif", "webp", "bmp", "heic", "heif", "avif", "svg", "tif", "tiff" -> "img"
        "mp4", "mov", "mkv", "avi", "webm", "m4v", "wmv", "3gp" -> "vid"
        "mp3", "wav", "flac", "m4a", "aac", "ogg", "opus" -> "aud"
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "rtf", "csv", "odt", "md" -> "doc"
        "zip", "rar", "7z", "tar", "gz", "iso" -> "zip"
        else -> "oth"
    }

    private fun badge(name: String): String { val e = ext(name).uppercase(); return if (e.isEmpty()) "FILE" else if (e.length > 4) e.substring(0, 4) else e }

    private fun lock(cls: String): String =
        "<svg class='lk " + cls + "' viewBox='0 0 48 48' fill=none stroke=currentColor stroke-width=2.6 stroke-linecap=round stroke-linejoin=round aria-hidden=true><g class=sh><path d='M16 22v-6a8 8 0 0 1 16 0v6' /></g><rect x=10 y=22 width=28 height=20 rx=5 /><circle cx=24 cy=32 r=2.2 fill=currentColor stroke=none /></svg>"

    private fun headHtml(title: String, extraHead: String = ""): String =
        "<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><meta name=color-scheme content='light dark'>" + extraHead + "<title>" + esc(title) + "</title><style>" + CSS + CSS2 +
        "</style><body><main><div class=top><img src='" + LOGO + "' alt='Move It'><b>Move It</b><span>Private link</span></div>"

    private fun footHtml(note: String, extra: String = ""): String =
        "<footer>" + (if (note.isEmpty()) "" else "<p>$note</p>") + (if (ShareCard.brandOn(ctx)) "<a href='" + SITE + "' rel='noopener noreferrer'>Sent with Move It · get the app</a>" else "") + "</footer>" + extra + "</main></body></html>"

    private fun left(): String {
        val mins = (msLeft() + 59999L) / 60000L
        val days = mins / 1440; val hours = (mins % 1440) / 60; val m = mins % 60
        return if (days >= 1) "$days d $hours h" else if (mins >= 60) "${mins / 60} h $m min" else "${maxOf(1L, mins)} min"
    }

    private fun page(nonce: String?): String {
        val sb = StringBuilder(headHtml("Files from $deviceName"))
        sb.append("<h1>Files from ").append(esc(deviceName)).append("</h1><p class=meta><span><b>").append(files.size).append("</b> ").append(if (files.size == 1) "file" else "files")
            .append("</span><span><b>").append(fmt(totalBytes)).append("</b> in total</span><span>Link stops in <b>").append(left()).append("</b></span></p><div class=card>")
        val bigPreview = files.size <= 3   // 1 to 3 files: a big picture on top; 4 or more: small tiles in the rows
        for (i in files.indices) {
            val it = files[i]
            val th = hasThumb(it.name)
            val big = th && bigPreview
            // The picture is a CSS background on a layer ABOVE the type badge. If the picture cannot be made, the layer stays empty and the badge shows: no broken-image icon, no script.
            if (big) sb.append("<div class=fx><div class='pv k-").append(kind(it.rel)).append("'><i>").append(esc(badge(it.rel))).append("</i><u style=\"background-image:url('t/").append(i).append("?s=l')\"></u></div>")
            sb.append("<div class=row data-i=").append(i).append('>')
            if (!big) {
                sb.append("<span class='ic k-").append(kind(it.rel)).append("'><i>").append(esc(badge(it.rel))).append("</i>")
                if (th) sb.append("<u style=\"background-image:url('t/").append(i).append("')\"></u>")
                sb.append("</span>")
            }
            sb.append("<span class=nm><b title='").append(esc(it.rel)).append("'>").append(esc(it.rel)).append("</b><small>").append(fmt(it.size))
                .append("</small><span class=bar><i></i></span><span class=ps></span></span><svg class=ok viewBox='0 0 24 24' fill=none stroke='#16a34a' stroke-width=2.2 stroke-linecap=round stroke-linejoin=round aria-hidden=true><circle cx=12 cy=12 r=10 opacity=.3 /><path d='M7 12.5l3.2 3.2L17 9' pathLength=1 /></svg><svg class=no viewBox='0 0 24 24' fill=none stroke='#dc2626' stroke-width=2.2 stroke-linecap=round aria-hidden=true><circle cx=12 cy=12 r=10 opacity=.3 /><path d='M8.5 8.5l7 7M15.5 8.5l-7 7' /></svg><button type=button class='b o rt'>Try again</button><a class=b href='f/").append(i).append("'>Download</a></div>")
            if (big) sb.append("</div>")
        }
        sb.append("</div>")
        if (files.size > 1 && zipOk()) sb.append("<div class=all><a class='b o' href='zip'>Download all as ZIP</a><span class=hint>One file, made while it downloads. If it breaks, start it again.</span></div>")
        if (nonce != null) sb.append("<div class=all><button class='b o' id=seq type=button>Download all files one by one</button><span class=hint id=seqh aria-live=polite>Starts each file after the previous one finished. If your browser asks, choose Allow.</span></div>")
        sb.append(footHtml("These files come straight from that phone, so speed depends on its connection.", if (nonce == null) "" else "<script nonce='$nonce'>" + SEQ_JS + "</script>"))
        return sb.toString()
    }

    private fun loginPage(wrong: Boolean, msg: String, https: Boolean): String {
        val sb = StringBuilder(headHtml("Password needed"))
        sb.append("<div class='card pw'><div class=lkw>").append(lock(if (wrong) "sk" else "")).append("</div><h2>Password needed</h2><p>The sender protected these files. Type the password to open them.</p>")
            .append("<form method=post action='login'><label>Password<input type=password name=p autofocus autocomplete=off></label><button class=b type=submit>Open files</button>")
        if (wrong) sb.append("<p class=e>").append(esc(msg)).append("</p>")
        sb.append("</form>")
        if (https) sb.append("<p class=hint>Connection is encrypted (HTTPS)</p>")
        sb.append("</div>").append(footHtml(""))
        return sb.toString()
    }

    private fun unlockedPage(https: Boolean): String {
        val sb = StringBuilder(headHtml("Unlocked", "<meta http-equiv=refresh content='1.4;url=/s/$token/'>"))
        sb.append("<div class='card pw un'><div class=lkw>").append(lock("op")).append("<span class=rg></span></div><h2>Unlocked</h2><p>Opening the files...</p><a class=b href='/s/").append(token).append("/'>Continue</a>")
        if (https) sb.append("<p class=hint>Connection is encrypted (HTTPS)</p>")
        sb.append("</div>").append(footHtml(""))
        return sb.toString()
    }

    private fun stoppedPage(): String =
        headHtml("Link stopped") + "<div class='card pw'>" + OFF_SVG + "<h2>This link has stopped</h2><p>The sender stopped sharing, or the link expired. Ask them to send you a new link.</p></div>" + footHtml("")

    private companion object {
        fun sha(s: String): ByteArray = MessageDigest.getInstance("SHA-256").digest(s.toByteArray(Charsets.UTF_8))
        const val SITE = "https://aryangupta-builds.github.io/Move-it/"
        const val LOGO = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAEgAAABICAMAAABiM0N1AAABIFBMVEUM1PoDWN8DF1kAKZqj1O53h6IBBzJic5WenqUJF22YsM1dz/YOUKx5en2UnrHJ0d7///9dm90CKqEEY+4MpO4IYatibKMA//+Tm68AO8Ygo+sMcHalsOh8fP8EZ9YHntcMUql4//8DAicMoN9hpvAAAP8DqbFPV3NZbJQRK28CMKQRTq5wpauos82n//8AMqAAXdMbyfGqxNoFH25Nc8qOlKZZYXl7jK8EEz4sQms6UHspSG4HjLpfbJdqz/H/AP8APMcuhrcPw7RNN2NNbsBtjL1Bmepjy/K/AACFeYvGydYAAADQ2OWtuMm5w9Tz9/rCy9mLmK4BGWzZ4+6YpbkBFFEAZ/EANrHl6vEAJo4BRs4AdvYBhvgBlvkHt/oCpvmM3up6AAAAYHRSTlP7+vv5+/r69iIQ+vj6BPnwAfgUExgMGQFQ++sJDAJgYmQCHqERAQ35nWFlnhGaA5mhrZWt/JtYVVxjo/5QVaEBbvoRF0WYr3YELKIA/fz9/fz7/P37/f38/fz9/fz9/PxJ9xoNAAAHiElEQVR42u3Y+VMiSRYHcOrAooqiigIBgW5BwfbqttU+ZnZm59hjZo9XF5RAgdr+///Ffl9mFkePG9N7RGzExuQPahjmh/cyX16W6L/USr9B/xuoUzv5V7qedE6eg+p18e2q/WVKp3PEncbNzyDBHNvi5+aXMPy1wX9/dbIN1Ygqt76fRs5PQ6j9X3H2iVqDm1Kp+v1f8GN/A70k++95gpbnYRQcEo1/JZxXo08l0arm9za6K6hGNV8oeRimaer83KRx5586r4gGvafHxydpmWZTSCUeH9uX4WShn8aRFwcDEf6zrUV/HD3c3z8UEKRGvSMheiMdhmJAd545ajwvdZq035trc4bW0i0IQDVq59JBZn4cAZpMnOqAjjrPhEODe20FSIRUSGM6AvSCbiWTZRgiCXnlu+oz6e1jlLXuaqVxSBupektXgOrkK2cDTcqWV71pUOczZ7+3MgAhJE5uI9l0UqpTLUwUE4rBjhgqW5ZT3aejzSo4adJAWxiLxcIMurtStU39Uo0qWcGEMqQ7zg2USK+oc3w/dI2lgeYnzmq1I43pdeklVcJC+VyaVG+KgWpR69o1jCVLZpKE2o60T2MBbTdRSUgOkudNzJt9ITWpeW1MORxQJldLsNI2EmZhF+IMseI4pAkYfDGRXoca1Owup2hMSSiJtiR82g6UoaByTs5hCe3uzgurh/Samgtd16eqmX6WQQrfr2QVPAnoiCp+6rMS5okfRWGeqeQY8qI4rF7ToaHrbq8XoDmOiSYkTk9WZgHFKWeVRKd7aKdxppJDQFGUhrmp6fofelgSPBzValVKvBwiV+PstqA0zBKPGWTwzpEStwifkYT6t70HWcm9AoKU5TnSY+lJjVEq/rzMymw2Nc6pHCoJmaV5NHMf1WBshcQSWhJAesKkKijOJnt7MzDT6fKCyFKSE8WZM3MfxCrdhCQkHtUwl8kpCCUYR+wwszQufiA6M7kuPYz9ZObOufiKkDbJ8QSVlwt8yBaUfiscLrfuBcqGzrAxOZ4XW3uuxqtdbByPRW5Kiq3pQlSTgrAnlvdUOIuu9iOgOp1FsXcXWTOXdw0FyYmTUByHE326WIid4FBBUcTVthTOSjvkiOo0RL6ncBaF9KC5mNPh4TCoOo4Tm5Y+XTKkbUGWLsNhZy4gbFXnzulMw66xEjvZ3J1xeRwT2YEJJ9L30EVCc4ZqDOkznX/ZVXxLrvfzqcvbD2+Jc02HMtOx6NoNQPFEx2AIiPv8mV4Ceh1NEI9ROA8SqtfHdGEUkIt+M/1tg+w+AcIc8KAy5HLiB1QB1I4sdrrKeRQQH1UNahjSN3R8/AKHsE0COpXFspQhrYICwo4lwpF7OkMVsm8r+N4Q0BKZL9wh8b5rA/ogFsFUhgTKPKAXnJqjHLXnAapT288rdIReRrdrIBpNa4k5YMomXpISgmQ8mDKiimMUwyNq7vCHKzoI8xQQYrKxk2EZjPqFw5SAlLR0SyqiSrBQR9UjlxxWIL3Jc19A3Putpl0PSU4lNVq23TpmSITE0mM1LKDuxin1mmS/wT6pICrOI3F5sVVEul6ENDW0J7OA3ncL51Np1MLwJLgFpHGlflVHq2HExs0a360Q1Pm7dygCfSNpD4GfqjF6r61vBaO/0lchb9wM/fLkb2DLRaVc7MncZvpUu+/hKqSgYO0MeHiSRF5LDiovNm08HrdpaEynDK0WM0kZ93M4cVqMkXRKcGx5w8nEORnxaSLObxzgltW/XCIGrigsGV6/mMx5z4QTFhGtnba6ca0P3AI5PT09v+RB4YBcsQeh3c8D/KGAZETy+vV7MTxJkZm4TBSQZQ2x+kVAEsL+NJ9rDt+ntiDliLTUFTBWEYk7gFU+GxrsTDEshuvyIpjPewHv7NjvfUBt3o8C3kEH1P+QrSHOTB63HlNn10txNnBAgHjFB07o8zByQAKq0d8COD08IOhjrDLbgridvdWFIyFjwYqIRgSEM1FC7R4Se4Vrb51+52xBgnKcyPvu7Uw5mH3DDRycaWEcReuABNShP/VwwxG3vNdk36mxjtSp7X04sA3eZBma6q4VOBxDGMbxGsoEhCcIoJG8T/XpuJwkErpTC4saX0tn6lrlMi4EODU55HgTUPYV6gihjLiEXolOeBudZbmsIvlOqrd5kSIrF5NXQKm/DeVhn2olhDLYQLzIz8JMQDV+63A7JvudK4oJtziG0F1BIqDExPCW0LXFUHGnRkLfRGEkIqqtf9e5VJC862CYBCSmLE8OBCRyu9m6UvPk4cE12UCsDwtI5MYQNxGQL58Q1O80SqWW2gFJTN55Ofa2IR68hlsuS0hEwsmJ6Uuy73BWiGdWh4YoyK09uU1fl6NdCEEdX0pJ5JaKxg4SqxQPvxYNP/Uau70sp78D8TQM3bKnQkrV9TXhBbt5iu6TPdIOG7vSbkRoR2RfWkVEkkn8j1TffhxjgFqXF/bO59u/eGXhfLkAFfEVlS+jmX9Aylk/1/sd2u1qP/fus3Gu2OffWOUJisn78FGW8Gf/QOg3v+S933opa/T4WJXKv/8vDdsuetcr//n/Ruy+/dv/j/4PoH8AB1rIjGUWQBkAAAAASUVORK5CYII="
        const val MAX_SEQ = 500
        const val CSS2 = ".bar{display:none;height:6px;margin-top:7px;border-radius:99px;background:var(--line);overflow:hidden}.bar i{display:block;height:100%;width:0;background:var(--acc);border-radius:99px;transition:width .4s}.ps{display:none;margin-top:3px;color:var(--dim);font-size:12px}.seq .bar,.seq .ps{display:block}.ok,.no,.rt{display:none;flex:none}.ok,.no{width:28px;height:28px}.seq .row a.b{display:none}.row.r{box-shadow:inset 3px 0 0 var(--acc);padding-left:10px}.row.d .bar i{background:#16a34a}.row.d .ok{display:block}.row.d .ps{color:#16a34a}.row.x .bar i{background:var(--err)}.row.x .ps{color:var(--err)}.row.x .no{display:block}.row.x .rt{display:inline-flex}.row.d .ok path{stroke-dasharray:1;stroke-dashoffset:1;animation:dr .5s .05s ease forwards}@keyframes dr{to{stroke-dashoffset:0}}button.b.o{background:transparent;color:var(--ink);border:1px solid var(--line)}button.b:disabled{opacity:.6;cursor:default}button.b.rt{min-height:34px;padding:0 14px}.pw .lk{display:block;width:72px;height:72px;margin:0 auto;color:var(--acc);overflow:visible}.lkw{position:relative;width:72px;margin:0 auto 14px}.lk .sh{transform-origin:32px 22px}.lk.sk{animation:shk .5s}@keyframes shk{20%,60%{transform:translateX(-6px)}40%,80%{transform:translateX(6px)}100%{transform:none}}.lk.op .sh{transform:translate(0,-5px) rotate(24deg);animation:lift .7s .2s cubic-bezier(.3,1.5,.5,1) backwards}@keyframes lift{from{transform:none}}.lkw .rg{position:absolute;inset:-6px;border-radius:50%;border:2px solid var(--acc);opacity:0;animation:rg 1s .55s ease-out}@keyframes rg{0%{transform:scale(.7);opacity:.7}100%{transform:scale(1.5);opacity:0}}.pw.un{text-align:center}.pw.un h2{animation:fi .4s .5s backwards}@keyframes fi{from{opacity:0}}@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}.row.d .ok path{stroke-dashoffset:0}}"
        const val SEQ_JS = """
(function(){
var b=document.getElementById('seq');if(!b)return;
var rows=document.querySelectorAll('.row[data-i]'),n=rows.length,base=[],cur=-1,busy=false,single=false,t0=0,fs=0,hint=document.getElementById('seqh');
var label=b.textContent;
function fmt(x){if(x<1024)return x+' B';var u=['KB','MB','GB','TB'],i=-1;do{x/=1024;i++}while(x>=1024&&i<3);return x.toFixed(x<10?1:0)+' '+u[i]}
function st(i,c,t,p){var r=rows[i];r.classList.remove('w','r','d','x');r.classList.add(c);r.querySelector('.ps').textContent=t;r.querySelector('.bar i').style.width=p+'%'}
function get(i,ok,no){fetch('st?i='+i,{credentials:'same-origin',cache:'no-store'}).then(function(r){if(!r.ok)throw 0;return r.json()}).then(ok,no)}
function fin(){busy=false;single=false;b.disabled=false;b.textContent=label;var x=document.querySelectorAll('.row.x').length;hint.textContent=x?'Finished. '+x+' file(s) need another try.':'All files finished.'}
function next(){if(single||cur+1>=n){fin();return}go(cur+1)}
function go(i){get(i,function(e){base[i]=e.id;cur=i;t0=Date.now();fs=0;st(i,'r','Starting...',0);
try{rows[i].scrollIntoView({block:'nearest',behavior:'smooth'})}catch(z){}
var a=document.createElement('a');a.href='f/'+i;a.download='';a.style.display='none';document.body.appendChild(a);a.click();a.remove();tick()},
function(){hint.textContent='Could not reach the sender. Reload the page and try again.';fin()})}
function tick(){setTimeout(function(){get(cur,function(e){var i=cur;
if(e.id>base[i]){var p=e.t?Math.min(100,Math.floor(e.s*100/e.t)):0;
if(e.d){st(i,'d','Done - '+fmt(e.t),100);next();return}
if(e.f){if(!fs)fs=Date.now();if(Date.now()-fs>4000){st(i,'x','Stopped. You can try this file again.',p);next();return}}else{fs=0}
st(i,'r',fmt(e.s)+' of '+fmt(e.t)+' ('+p+'%)',p)}
else if(Date.now()-t0>20000){st(i,'x','Did not start. Your browser may have blocked it.',0);next();return}
tick()},function(){tick()})},500)}
b.onclick=function(){if(busy)return;busy=true;single=false;b.disabled=true;document.body.classList.add('seq');
for(var i=0;i<n;i++)st(i,'w','Waiting',0);go(0)};
[].forEach.call(document.querySelectorAll('.rt'),function(btn){btn.onclick=function(){if(busy)return;
var i=+btn.closest('.row').getAttribute('data-i');busy=true;single=true;b.disabled=true;document.body.classList.add('seq');st(i,'w','Waiting',0);go(i)}});
})();
"""
        const val LOCK_SVG = "<svg viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round' aria-hidden='true'><rect x='4' y='10.5' width='16' height='10' rx='3'/><path d='M8 10.5V8a4 4 0 0 1 8 0v2.5'/></svg>"
        const val OFF_SVG = "<svg viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' aria-hidden='true'><circle cx='12' cy='12' r='9'/><path d='M5.6 5.6l12.8 12.8'/></svg>"
        const val CSS = ":root{color-scheme:light dark;--f:Geist,Inter,system-ui,-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;--bg:#f5f6fa;--card:#fff;--line:#e4e7ee;--ink:#0e1016;--dim:#5d6473;--acc:#2563eb;--accT:#fff;--wa:rgba(37,99,235,.20);--wb:rgba(124,58,237,.15);--err:#dc2626;--sh:0 1px 2px rgba(16,24,40,.04),0 8px 28px rgba(16,24,40,.06)}@media(prefers-color-scheme:dark){:root{--bg:#09090b;--card:#141418;--line:#26262d;--ink:#f4f4f6;--dim:#9a9aa6;--acc:#4f8dff;--accT:#08101f;--wa:rgba(79,141,255,.24);--wb:rgba(139,92,246,.20);--err:#f87171;--sh:0 1px 2px rgba(0,0,0,.3),0 12px 36px rgba(0,0,0,.35)}}*{box-sizing:border-box}html{-webkit-text-size-adjust:100%}body{margin:0;min-height:100vh;display:flex;justify-content:center;padding:26px 16px 40px;color:var(--ink);font:15px/1.5 var(--f);-webkit-font-smoothing:antialiased;background:radial-gradient(60% 50% at 18% 0,var(--wa),transparent 70%),radial-gradient(55% 50% at 85% 0,var(--wb),transparent 70%),var(--bg);background-repeat:no-repeat}main{width:100%;max-width:640px}.top{display:flex;align-items:center;gap:10px;margin-bottom:26px}.top img{width:36px;height:36px;border-radius:10px}.top b{font-size:15px;font-weight:700;letter-spacing:.14em}.top span{margin-left:auto;font-size:12px;color:var(--dim);background:var(--card);border:1px solid var(--line);border-radius:999px;padding:4px 12px}h1{margin:0 0 8px;font-size:clamp(26px,6vw,34px);line-height:1.15;font-weight:650;letter-spacing:-.03em;overflow-wrap:anywhere}.meta{display:flex;flex-wrap:wrap;gap:4px 18px;margin:0 0 22px;color:var(--dim);font-size:14px}.meta b{color:var(--ink);font-weight:600}.card{background:var(--card);border:1px solid var(--line);border-radius:24px;box-shadow:var(--sh);padding:6px 18px}.row{display:flex;align-items:center;gap:14px;padding:13px 0;border-bottom:1px solid var(--line)}.row:last-child{border-bottom:0}.ic,.pv{position:relative;display:grid;place-items:center;overflow:hidden;background:var(--cs);color:var(--c);font:700 11px/1 ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;letter-spacing:.04em}.ic{flex:none;width:56px;height:56px;border-radius:14px}.ic i,.pv i{font-style:normal}.ic u,.pv u{position:absolute;inset:0;background-position:center;background-size:cover;background-repeat:no-repeat;text-decoration:none}.pv{width:100%;aspect-ratio:16/10;max-height:320px;margin:14px 0 0;border-radius:18px;font-size:13px}.fx{border-bottom:1px solid var(--line)}.fx:last-child{border-bottom:0}.fx .row{border-bottom:0;padding:12px 0 14px}.k-img{--c:#3b82f6;--cs:rgba(59,130,246,.15)}.k-vid{--c:#8b5cf6;--cs:rgba(139,92,246,.15)}.k-aud{--c:#f43f5e;--cs:rgba(244,63,94,.14)}.k-doc{--c:#d97706;--cs:rgba(217,119,6,.15)}.k-zip{--c:#16a34a;--cs:rgba(22,163,74,.15)}.k-oth{--c:#64748b;--cs:rgba(100,116,139,.16)}.nm{flex:1;min-width:0}.nm b{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:14px;font-weight:600}.nm small{color:var(--dim);font-size:12px}a.b,button.b{display:inline-flex;align-items:center;justify-content:center;min-height:42px;padding:0 20px;border:0;border-radius:20px;background:var(--acc);color:var(--accT);font:600 14px/1 var(--f);text-decoration:none;cursor:pointer;white-space:nowrap}a.b:hover,button.b:hover{filter:brightness(1.08)}a.b.o{background:transparent;color:var(--ink);border:1px solid var(--line)}.all{display:flex;flex-wrap:wrap;align-items:center;gap:12px;margin-top:16px}.hint{color:var(--dim);font-size:12px}.pw{padding:26px 22px}.pw svg{display:block;width:44px;height:44px;margin-bottom:12px;color:var(--acc)}.pw h2{margin:0 0 4px;font-size:20px;font-weight:650;letter-spacing:-.02em}.pw p{margin:0 0 16px;color:var(--dim);font-size:14px}label{display:block;color:var(--dim);font-size:13px;font-weight:600}input{width:100%;margin:8px 0 14px;padding:12px 14px;border:1px solid var(--line);border-radius:14px;background:var(--bg);color:var(--ink);font:16px var(--f)}input:focus{outline:2px solid var(--acc);outline-offset:1px}.pw p.e{margin:12px 0 0;color:var(--err);font-size:13px}footer{margin-top:26px;color:var(--dim);font-size:12px;text-align:center}footer a{color:var(--acc);font-weight:600;text-decoration:none}@media(max-width:420px){.row{gap:11px}.ic{width:48px;height:48px}a.b{padding:0 14px;min-height:38px}}"
    }
}

/**
 * The link people open. The tunnel gives a random address like https://xxxx.lhr.life/s/<token>/ (no custom domain without an account).
 * The app shows and shares a MOVE IT address instead: <site>get/#<base64url(host)>.<token>. Everything after # never leaves the browser;
 * website/public/get/index.html checks the host (only *.trycloudflare.com or *.lhr.life) and then opens the real link.
 */
object LinkBrand {
    const val SITE = "https://aryangupta-builds.github.io/Move-it/get/"

    /** the Move It Cloudflare Worker (moveit-link-worker.js); the same address as the Windows app. Empty in Settings/the field below = the old Move It link */
    const val DEFAULT_WORKER = "https://cold-king-5e4f.moveitwindows.workers.dev"

    /** "" when the text is empty or not a plain https address; otherwise https://host (no path, no slash at the end) */
    fun normalizeWorker(text: String?): String {
        var s = (text ?: "").trim()
        if (s.isEmpty()) return ""
        if (!s.contains("://")) s = "https://$s"
        return try {
            val u = Uri.parse(s)
            val host = u.host ?: ""
            if (u.scheme != "https" || host.isEmpty() || !host.contains('.')) "" else "https://" + host + (if (u.port > 0) ":" + u.port else "")
        } catch (e: Exception) { "" }
    }

    /**
     * Short link: <worker>/lhr/<name>/<token>. The phone's public address is xxxx.lhr.life (localhost.run), so the Worker needs the "lhr" prefix
     * (the Windows app uses <worker>/<name>/<token> for trycloudflare). The Worker opens the real address for the visitor.
     */
    fun short(worker: String?, publicUrl: String, token: String): String {
        val w = normalizeWorker(worker)
        if (w.isEmpty()) return branded(publicUrl, token)
        return try {
            val u = Uri.parse(publicUrl)
            val host = (u.host ?: "").lowercase()
            val suffix = ".lhr.life"
            if (u.scheme == "https" && host.endsWith(suffix) && host.length > suffix.length) {
                val name = host.substring(0, host.length - suffix.length)
                if (!name.contains('.')) "$w/lhr/$name/$token" else branded(publicUrl, token)
            } else branded(publicUrl, token)
        } catch (e: Exception) { branded(publicUrl, token) }
    }

    fun direct(publicUrl: String, token: String): String = publicUrl.trimEnd('/') + "/s/" + token + "/"

    fun branded(publicUrl: String, token: String): String {
        return try {
            val u = Uri.parse(publicUrl)
            val host = (u.host ?: "").lowercase()
            if (u.scheme != "https" || !host.endsWith(".lhr.life")) direct(publicUrl, token)
            else SITE + "#" + Base64.encodeToString(host.toByteArray(Charsets.UTF_8), Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) + "." + token
        } catch (e: Exception) { direct(publicUrl, token) }
    }
}

/**
 * Public link through a reverse SSH tunnel (JSch). The phone asks a free tunnel service for an https address that leads to this phone's link server
 * (remote port -> 127.0.0.1:<port of LinkServer>). One service alone was not reliable on real phones (localhost.run stopped at "opening the reply channel"),
 * so [LinkTunnel] now tries several in turn: localhost.run, pinggy.io, serveo.net. The one that worked last time is tried first.
 * A third party relays the traffic (it can see it). If all fail the screen offers the same-Wi-Fi link instead and "Copy connection log" shows every step.
 */
/** the last lines of the SSH conversation with the tunnel host, so a failure on a real device can be diagnosed */
object TunnelLog : com.jcraft.jsch.Logger {
    private val lines = java.util.ArrayDeque<String>()
    @Synchronized fun add(line: String) { lines.addLast("${System.currentTimeMillis() % 1000000} $line"); while (lines.size > 250) lines.removeFirst() }
    fun start(way: String) { JSch.setLogger(this); add("---- new try ($way) ----") }
    @Synchronized fun text(): String = lines.joinToString("\n")
    override fun isEnabled(level: Int) = true
    override fun log(level: Int, message: String) = add(message)
}

/** one free reverse-SSH tunnel service */
internal class TunnelHost(
    val name: String, val host: String, val port: Int, val user: String, val remotePort: Int,
    /** the https address the service prints */
    val addr: Regex,
    /** localhost.run only: the machine readable answer of "--output json" */
    val json: Regex?,
    /** true = answer a password question with an empty password (pinggy, serveo ask for one but accept anything) */
    val emptyPassword: Boolean,
    /** the ways to read the address: false = "exec" channel (only localhost.run), true = a shell with a terminal like a plain "ssh" command */
    val ways: List<Boolean>
)

/** answers the "Password:" question of services that accept any password */
private object EmptyPassword : com.jcraft.jsch.UserInfo {
    override fun getPassphrase(): String? = null
    override fun getPassword(): String = ""
    override fun promptPassword(message: String?): Boolean = true
    override fun promptPassphrase(message: String?): Boolean = false
    override fun promptYesNo(message: String?): Boolean = true
    override fun showMessage(message: String?) { TunnelLog.add("server message: " + (message ?: "")) }
}

class LinkTunnel(private val localPort: Int, private val result: (String?, String?) -> Unit) {
    @Volatile private var stopped = false
    private val sessions = java.util.concurrent.CopyOnWriteArrayList<Session>()   // every tunnel service is tried at the same time

    companion object {
        @Volatile var step = "starting"
        /** which service made the current public link (shown in the connection log and the status line) */
        @Volatile var usedName = ""
        /** index in [HOSTS] of the service that worked last: tried first next time */
        @Volatile private var lastGood = 0

        internal val HOSTS = listOf(
            TunnelHost("localhost.run", "localhost.run", 22, "nokey", 80,
                Regex("https://[A-Za-z0-9-]+\\.lhr\\.life"), Regex("\"address\"\\s*:\\s*\"([A-Za-z0-9-]+\\.lhr\\.life)\""), false, listOf(false, true)),
            TunnelHost("pinggy.io", "a.pinggy.io", 443, "moveit", 0,
                Regex("https://[A-Za-z0-9-]+(?:\\.[A-Za-z0-9-]+)*\\.pinggy\\.(?:link|io)"), null, true, listOf(true)),
            TunnelHost("serveo.net", "serveo.net", 22, "moveit", 80,
                Regex("https://[A-Za-z0-9-]+\\.(?:serveousercontent\\.com|serveo\\.net)"), null, true, listOf(true))
        )
    }

    fun start() { Thread({ run() }, "moveit-tunnel").also { it.isDaemon = true }.start() }

    fun stop() { stopped = true; proc?.destroy(); close() }

    private fun close() { for (s in sessions) { try { s.disconnect() } catch (e: Exception) { } }; sessions.clear() }   // also closes the channels

    /** a short plain reason, followed by what the library said */
    private fun reason(e: Throwable): String {
        val m = e.message ?: e.javaClass.simpleName
        val all = (m + " " + (e.cause?.toString() ?: "")).lowercase()
        val short = when {
            "unknownhost" in all || "unreachable" in all || "unable to resolve" in all -> "no internet"
            "timeout" in all || "timed out" in all -> "timeout"
            "refused" in all || "channel is not opened" in all || "port forwarding failed" in all -> "tunnel host refused"
            "auth" in all -> "tunnel host did not accept the login"
            else -> "connection failed"
        }
        return "$short (${m.take(80)})"
    }

    /**
     * All tunnel services are asked at the same moment; the first one that gives an address wins and the others are closed.
     * (Before, they were tried one after the other, 15 s + 20 s each, so a slow first service delayed everything by minutes.)
     */
    @Volatile private var proc: Process? = null

    /** Cloudflare quick tunnel, when the APK carries libcloudflared.so (tools/build-cloudflared-android.sh). false = not there or no address: use the SSH services. */
    private fun cloudflared(): Boolean {
        val bin = (LinkTunnel::class.java.classLoader as? dalvik.system.BaseDexClassLoader)?.findLibrary("cloudflared") ?: return false
        return try {
            step = "cloudflare: connecting"
            TunnelLog.add("---- new try (cloudflared) ----")
            val p = ProcessBuilder(bin, "tunnel", "--no-autoupdate", "--protocol", "http2", "--url", "http://127.0.0.1:$localPort").redirectErrorStream(true).start()
            proc = p
            if (stopped) { p.destroy(); return true }
            val got = java.util.concurrent.atomic.AtomicBoolean(false)
            Thread { try { Thread.sleep(30000) } catch (e: InterruptedException) { }; if (!got.get()) p.destroy() }.also { it.isDaemon = true }.start()
            var url: String? = null
            val addr = Regex("https://(?!api\\.)[a-z0-9-]+\\.trycloudflare\\.com")
            try {
                p.inputStream.bufferedReader().forEachLine { line ->
                    if (!got.get()) TunnelLog.add(line.takeLast(200))
                    if (url == null) url = addr.find(line)?.value
                    // the address is useful only once the connection to Cloudflare is registered
                    if (url != null && "Registered tunnel connection" in line && got.compareAndSet(false, true)) { usedName = "cloudflare"; result(url, null) }
                }
            } catch (e: java.io.IOException) { }   // destroyed
            p.destroy()
            if (got.get() && !stopped) result(null, "the public link dropped (cloudflare)")
            got.get() || stopped
        } catch (e: Exception) { TunnelLog.add("cloudflared could not run: " + e.message); false }
    }

    private fun run() {
        if (cloudflared()) return
        val won = java.util.concurrent.atomic.AtomicBoolean(false)
        val whys = java.util.concurrent.ConcurrentHashMap<Int, String>()
        val latch = java.util.concurrent.CountDownLatch(HOSTS.size)
        for (i in HOSTS.indices) Thread({ try { attempt(i, won, whys) } catch (e: Throwable) { whys[i] = "connection failed" } finally { latch.countDown() } }, "moveit-tunnel-$i").also { it.isDaemon = true }.start()
        latch.await()
        if (!stopped && !won.get()) result(null, whys.values.firstOrNull() ?: "no tunnel service sent an address")
    }

    private fun attempt(i: Int, won: java.util.concurrent.atomic.AtomicBoolean, whys: java.util.concurrent.ConcurrentHashMap<Int, String>) {
        val h = HOSTS[i]
        // Each way gets its OWN connection: after a failed channel the same connection may not open another one.
        for (useShell in h.ways) {
            if (stopped || won.get()) return
            var url: String? = null
            var s: Session? = null
            try {
                step = h.name + ": connecting (port " + h.port + ")"
                TunnelLog.start(h.name + " / " + (if (useShell) "shell" else "exec"))
                val sn = JSch().getSession(h.user, h.host, h.port)
                s = sn
                sn.setConfig("StrictHostKeyChecking", "no")   // the host key is not pinned yet (decision for the owner)
                if (h.emptyPassword) { sn.setUserInfo(EmptyPassword); sn.setPassword("") }
                sn.setServerAliveInterval(15000)
                sn.setServerAliveCountMax(3)
                sessions.add(sn)
                sn.connect(10000)
                if (stopped || won.get()) { sn.disconnect(); return }
                sn.setPortForwardingR(h.remotePort, "127.0.0.1", localPort)
                val ch: com.jcraft.jsch.Channel = if (useShell) (sn.openChannel("shell") as ChannelShell).also { it.setPty(true) }
                    else (sn.openChannel("exec") as com.jcraft.jsch.ChannelExec).also { it.setCommand("--output json") }
                val streams = listOf(ch.inputStream, ch.extInputStream)   // JSch wants these taken before connect()
                // localhost.run (russh) may never answer the shell/exec request, but still send the address on this channel.
                // So connect() waits on its own thread (closing the channel would drop the tunnel) while we read here.
                val failed = java.util.concurrent.atomic.AtomicReference<Throwable>()
                Thread({ try { ch.connect(Int.MAX_VALUE) } catch (e: Throwable) { failed.set(e) } }, "moveit-tunnel-reply")
                    .also { it.isDaemon = true }.start()
                val acc = StringBuilder(); val b = ByteArray(1024)
                val until = SystemClock.elapsedRealtime() + 15000
                while (!stopped && !won.get() && url == null && SystemClock.elapsedRealtime() < until && sn.isConnected) {
                    for (src in streams) if (src.available() > 0) { val n = src.read(b); if (n > 0) acc.append(String(b, 0, n)) }
                    url = h.json?.find(acc)?.let { "https://" + it.groupValues[1] } ?: h.addr.find(acc)?.value
                    if (url == null) {
                        failed.get()?.let { if (streams.all { s0 -> s0.available() == 0 }) throw it }
                        Thread.sleep(100)
                    }
                }
                if (stopped) { sn.disconnect(); return }
                if (url != null) {
                    if (!won.compareAndSet(false, true)) { sn.disconnect(); return }   // another service was faster
                    lastGood = i; usedName = h.name
                    TunnelLog.add("PUBLIC ADDRESS READY via " + h.name)
                    result(url, null)
                    while (!stopped && sn.isConnected) { for (src in streams) if (src.available() > 0) src.skip(src.available().toLong()); Thread.sleep(500) }
                    try { sn.disconnect() } catch (e: Exception) { }
                    if (!stopped) result(null, "the public link dropped (" + h.name + ")")
                    return
                }
                if (won.get()) { sn.disconnect(); return }
                whys[i] = h.name + ": timeout (no address sent)"
                TunnelLog.add("Server text: " + acc.toString().takeLast(300))
                TunnelLog.add("FAILED at " + whys[i])
            } catch (e: Throwable) {
                whys[i] = h.name + ": " + reason(e)
                TunnelLog.add("FAILED at " + whys[i] + " / " + e)
                if (url != null) { try { s?.disconnect() } catch (x: Exception) { }; if (!stopped && won.get()) result(null, whys[i]); return }
            }
            try { s?.disconnect() } catch (e: Exception) { }
        }
    }
}

/**
 * The "Share with a link" pages on the phone: setup (files, expiry, password) and the live page (link, QR, downloads, Stop).
 * Needs from MainActivity (internal): showPage(title, back, build), showSheet, showHome, keepRunning, boostWifi, field, label, lp, settingsCard.
 * MainActivity must route onActivityResult 71 / 72 to [onResult] and call [stopAll] in onDestroy.
 */
class ShareLinkScreen(private val a: MainActivity) {
    companion object { const val REQ_FILES = 71; const val REQ_TREE = 72 }
    private val ui = android.os.Handler(android.os.Looper.getMainLooper())
    private val picked = ArrayList<LinkFile>()
    private var expiry = 1
    // the running share is kept in ShareRun, so it survives closing the app (ShareService)
    private var server: LinkServer?
        get() = ShareRun.server
        set(v) { ShareRun.server = v }
    private var tunnel: LinkTunnel?
        get() = ShareRun.tunnel
        set(v) { ShareRun.tunnel = v }
    private var publicUrl: String?
        get() = ShareRun.publicUrl
        set(v) { ShareRun.publicUrl = v }
    private var tunnelState: Int
        get() = ShareRun.tunnelState
        set(v) { ShareRun.tunnelState = v }
    private var tunnelNote: String?
        get() = ShareRun.tunnelNote
        set(v) { ShareRun.tunnelNote = v }
    private val prefs get() = a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE)
    private var keepOn = false          // after the last download keep the link on for a while?
    private var keepIdx = 1             // 0 = 5 min, 1 = 15 min, 2 = 1 hour, 3 = custom
    private var keepCustom = 30
    private var keepUnit = 0               // unit of the custom time: 0 = minutes, 1 = hours, 2 = days
    private var summary: android.widget.TextView? = null
    private var startBtn: android.view.View? = null
    private var clearBtn: android.view.View? = null
    private var listBox: android.widget.LinearLayout? = null
    private var pwField: android.widget.EditText? = null
    private var password = ""
    private var linkV: android.widget.TextView? = null
    private var statusV: android.widget.TextView? = null
    private var metaV: android.widget.TextView? = null      // "Link stops in" value
    private var factPw: android.widget.TextView? = null     // "Password" value
    private var factFiles: android.widget.TextView? = null  // "Files shared" value
    private var qrV: android.widget.ImageView? = null
    private var dlBox: android.widget.LinearLayout? = null
    private class DlRow(val wrap: android.widget.LinearLayout, val st: android.widget.TextView, val bar: android.widget.ProgressBar, var final: Boolean = false)
    private val dlRows = HashMap<String, DlRow>()          // one row per file + visitor, updated in place (no rebuild, no flicker)
    private var dlEmpty: android.widget.TextView? = null
    private var sealDlg: android.app.Dialog? = null          // full-screen padlock animation, shown only when a password is set (before the result)
    private var retryBtn: android.view.View? = null
    private var shownLink = ""
    private var polling = false

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()

    fun show() {
        keepOn = prefs.getBoolean("share_keep", false); keepIdx = prefs.getInt("share_keep_idx", 1); keepCustom = prefs.getInt("share_keep_custom", 30); keepUnit = prefs.getInt("share_keep_unit", 0).coerceIn(0, 2)
        // when the share ends while this page is on screen, show the "stopped" page; otherwise remember the reason for next time
        ShareRun.uiStop = { reason -> ui.post { if (statusV?.isAttachedToWindow == true) showStopped(reason) else ShareRun.lastStop = reason } }
        val last = ShareRun.lastStop
        if (server?.alive() == true) showLive()
        else if (last != null) { ShareRun.lastStop = null; showStopped(last) }
        else showSetup()
    }

    /** the app screen is going away: the link is NOT stopped, it goes on in ShareService (Stop is in the notification and on the live page) */
    fun stopAll() { ShareRun.uiStop = null; ui.removeCallbacks(sealEnd); try { sealDlg?.setOnDismissListener(null); sealDlg?.dismiss() } catch (e: Exception) { }; sealDlg = null }

    /** minutes to keep the link on after the last download, 0 = stop right away */
    private fun keepMs(): Long {
        if (!keepOn) return 0L
        val m = when (keepIdx) { 0 -> 5; 1 -> 15; 2 -> 60; else -> (keepCustom.coerceAtLeast(1).toLong() * (when (keepUnit) { 1 -> 60L; 2 -> 1440L; else -> 1L })).coerceIn(1L, 10080L).toInt() }
        return m * 60_000L
    }

    // ---------------- setup ----------------
    private fun showSetup() {
        a.showPage("Share with a link", { a.showHome() }, wide = a.tablet) {
            // header card: link logo + the promise (Windows: "Files go straight from this laptop. Nothing is uploaded to a cloud.")
            addView(a.section().apply {
                orientation = android.widget.LinearLayout.HORIZONTAL; gravity = android.view.Gravity.CENTER_VERTICAL
                addView(BigLogoView(a, "link"), android.widget.LinearLayout.LayoutParams(a.dp(44), a.dp(44)).also { it.marginEnd = a.dp(14) })
                val col = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
                col.addView(a.label("Share with a link", 16f, Theme.ink, true))
                col.addView(a.label("Files go straight from this phone. Nothing is uploaded to a cloud.", 12f, Theme.grey), a.lp(top = 4))
                addView(col, android.widget.LinearLayout.LayoutParams(0, -2, 1f))
            }, a.lp(bottom = 12))
            // files: two buttons, the list with a remove button per file, total
            addView(a.settingsCard("Files", "Pick files or a whole folder.") {
                val row = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL }
                row.addView(a.ghostButton("Choose files") { pickFiles() }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
                row.addView(a.ghostButton("Choose a folder") { pickFolder() }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
                addView(row, a.lp(top = 12))
                listBox = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }.also { addView(it, a.lp(top = 8)) }
                summary = a.label("", 13f, Theme.ink, true).also { addView(it, a.lp(top = 12)) }
                clearBtn = a.ghostButton("Clear the list") { picked.clear(); refreshSetup() }.also { addView(it) }
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Link works for", "It stops by itself after this time.") {
                addView(Segmented(a, listOf("1 hour", "24 hours", "7 days"), expiry) { expiry = it }, a.lp(top = 12))
            }, a.lp(bottom = 12))
            addView(a.settingsCard("When everything is downloaded", "Stop sharing at once, or keep the link working a little longer.") {
                val timeBox = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; visibility = if (keepOn) android.view.View.VISIBLE else android.view.View.GONE }
                addView(Segmented(a, listOf("Stop right away", "Keep it on"), if (keepOn) 1 else 0) {
                    keepOn = it == 1; prefs.edit().putBoolean("share_keep", keepOn).apply()
                    timeBox.visibility = if (keepOn) android.view.View.VISIBLE else android.view.View.GONE
                }, a.lp(top = 12))
                timeBox.addView(a.label("Keep the link working for", 12.5f, Theme.grey), a.lp(top = 12))
                val custom = a.field(timeBox, "Amount", android.text.InputType.TYPE_CLASS_NUMBER).apply {
                    setText(keepCustom.toString()); visibility = if (keepIdx == 3) android.view.View.VISIBLE else android.view.View.GONE
                    addTextChangedListener(object : android.text.TextWatcher {
                        override fun afterTextChanged(e: android.text.Editable?) { e?.toString()?.toIntOrNull()?.let { keepCustom = it.coerceIn(1, 10080); prefs.edit().putInt("share_keep_custom", keepCustom).apply() } }
                        override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) { }
                        override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) { }
                    })
                }
                val unitSeg = Segmented(a, listOf("Minutes", "Hours", "Days"), keepUnit) { keepUnit = it; prefs.edit().putInt("share_keep_unit", it).apply() }
                unitSeg.visibility = if (keepIdx == 3) android.view.View.VISIBLE else android.view.View.GONE
                timeBox.addView(unitSeg, a.lp(top = 8))
                timeBox.addView(Segmented(a, listOf("5 min", "15 min", "1 hour", "Custom"), keepIdx) {
                    keepIdx = it; prefs.edit().putInt("share_keep_idx", it).apply()
                    custom.visibility = if (it == 3) android.view.View.VISIBLE else android.view.View.GONE
                    unitSeg.visibility = custom.visibility
                }, 1, a.lp(top = 8))
                addView(timeBox)
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Password", "Optional. Leave it empty for no password.") {
                val f = a.field(this, "Password", android.text.InputType.TYPE_CLASS_TEXT or android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD).also { it.setText(password) }
                pwField = f
                var shown = false
                val toggle = a.label("Show password", 13f, Theme.acc, true).apply {
                    setPadding(a.dp(2), a.dp(12), a.dp(2), a.dp(12)); minHeight = a.dp(44); gravity = android.view.Gravity.CENTER_VERTICAL; isClickable = true
                    setOnClickListener {
                        shown = !shown
                        // switch the input type (not only the transformation) so the keyboard and the field agree; keep the text, the cursor and the font
                        val tf = f.typeface; val st = f.selectionStart; val en = f.selectionEnd
                        f.inputType = android.text.InputType.TYPE_CLASS_TEXT or (if (shown) android.text.InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD else android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD)
                        f.typeface = tf
                        val n = f.text.length
                        f.setSelection(st.coerceIn(0, n), en.coerceIn(0, n))
                        text = if (shown) "Hide password" else "Show password"
                    }
                }
                addView(toggle)
            }, a.lp(bottom = 12))
            startBtn = a.primaryButton("Create link") { start() }.also { addView(it) }
            refreshSetup()
            tabletSplit(1, setOf(2, 3, 4))   // tablet: files + Create link on the left, options on the right
        }
    }

    private fun shareKind(ext: String): String = when (ext.lowercase()) {
        "jpg", "jpeg", "png", "gif", "webp", "heic", "bmp" -> "Photo"
        "mp4", "mkv", "mov", "avi", "webm", "3gp" -> "Video"
        "mp3", "m4a", "wav", "flac", "ogg", "aac" -> "Audio"
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv" -> "Document"
        "zip", "rar", "7z", "tar", "gz" -> "Archive"
        "apk" -> "App"
        else -> "File"
    }

    private fun refreshSetup() {
        val n = picked.size
        summary?.text = if (n == 0) "Nothing chosen yet." else "$n " + (if (n == 1) "file" else "files") + "  \u2022  " + a.fmtBytes(picked.sumOf { it.size })
        clearBtn?.visibility = if (n == 0) android.view.View.GONE else android.view.View.VISIBLE
        startBtn?.alpha = if (n == 0) 0.4f else 1f
        val box = listBox ?: return
        box.removeAllViews()
        for (f in picked.take(30).toList()) {
            val row = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL; gravity = android.view.Gravity.CENTER_VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(4), a.dp(8)); background = a.box(Theme.field, Theme.R_BTN, 0) }
            val col = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
            col.addView(a.label(f.name.substringAfterLast('/'), 13.5f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE })
            val ext = if (f.name.contains('.')) f.name.substringAfterLast('.') else ""
            col.addView(a.label(shareKind(ext) + "  \u2022  " + a.fmtBytes(f.size), 11.5f, Theme.grey))
            // Phase B8 fix: the same extension badge as the transfer screens
            row.addView(a.label(ext.uppercase().take(4).ifEmpty { "FILE" }, 10f, Theme.acc, true).apply {
                gravity = android.view.Gravity.CENTER
                background = android.graphics.drawable.GradientDrawable().apply { cornerRadius = a.dp(10).toFloat(); setColor((Theme.acc and 0x00FFFFFF) or 0x22000000) }
            }, android.widget.LinearLayout.LayoutParams(a.dp(40), a.dp(40)).also { it.marginEnd = a.dp(10) })
            row.addView(col, android.widget.LinearLayout.LayoutParams(0, -2, 1f))
            row.addView(android.widget.FrameLayout(a).apply {
                contentDescription = "Remove " + f.name; isClickable = true
                setOnClickListener { picked.remove(f); refreshSetup() }
                addView(GlyphIcon(a, "close").apply { tint = Theme.hint }, android.widget.FrameLayout.LayoutParams(a.dp(16), a.dp(16), android.view.Gravity.CENTER))
            }, android.widget.LinearLayout.LayoutParams(a.dp(44), a.dp(40)))
            box.addView(row, a.lp(top = 8))
        }
        if (picked.size > 30) box.addView(a.label("+ " + (picked.size - 30) + " more files", 12f, Theme.grey), a.lp(top = 8))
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
        showMode()
    }

    // ---------------- choice: locally or globally (same look as Wireless / Wired) ----------------
    private fun showMode() {
        a.showPage("Share with a link", { showSetup() }) {
            addView(a.label("How do you want to share?", 24f, Theme.ink, true).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 8))
            addView(a.label("Choose who can open the link.", 14f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 4, bottom = 20))
            val row = AdaptiveRow(a, 640, 24, if (a.tablet) 364 else 260, if (a.tablet) 240 else 172)
            row.addView(a.winBigCard(a.tileIcon("wifi", Theme.TILE_BLUE), 56, "Share locally",
                "Only people on the same Wi-Fi or network as this phone can open it. No internet needed, fast.\nNot encrypted (plain http). Use it at home or in the office.") { beginShare(true) })
            row.addView(a.winBigCard(a.tileIcon("globe", Theme.TILE_GREEN), 56, "Share globally",
                "Works from anywhere, over the internet, with an https link.\nThe link goes through a free tunnel service (localhost.run, pinggy.io or serveo.net) run by someone else.") { beginShare(false) })
            addView(row, android.widget.LinearLayout.LayoutParams(-1, -2))
            a.popIn(List(row.childCount) { row.getChildAt(it) })
        }
    }

    /** the person chose: show the matching notice once, then (battery question) start */
    private fun beginShare(local: Boolean) {
        if (local && P2p.localIps().isEmpty()) { toast("Join a Wi-Fi network first. Share locally needs the same Wi-Fi or network."); return }
        val sp = a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE)
        val key = if (local) "link_notice_local" else "link_notice"
        if (sp.getBoolean(key, false)) { goChecked(local); return }
        val text = if (local) "Anyone on this Wi-Fi or network who has the link can download these files until the link stops. The local link is not encrypted (plain http). Use it at home or in the office, and do not share secrets this way."
            else "Anyone who has the link can download these files until the link stops. The public link goes through a free tunnel service (localhost.run, pinggy.io or serveo.net) run by someone else, so that service can see the traffic. Do not share secrets this way."
        a.showSheet("Before I share", text,
            listOf(Triple("I understand, create link", true, { sp.edit().putBoolean(key, true).apply(); goChecked(local) }), Triple("Cancel", false, { })))
    }

    private var batteryAsked = false

    /** battery saving can stop a long share when the screen is off: ask once (it never blocks the share) */
    private fun goChecked(local: Boolean) {
        val ok = try { (a.getSystemService(android.content.Context.POWER_SERVICE) as android.os.PowerManager).isIgnoringBatteryOptimizations(a.packageName) } catch (e: Exception) { true }
        if (ok || batteryAsked) { go(local); return }
        batteryAsked = true
        a.showSheet("Keep the link running", "Battery saving on some phones stops sharing when the screen is off. Allow Move It to work in the background so the link keeps working.",
            listOf(Triple("Allow, then share", true, {
                try { a.startActivity(android.content.Intent(android.provider.Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + a.packageName))) }
                catch (e: Exception) { try { a.startActivity(android.content.Intent(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (x: Exception) { } }
                go(local)
            }), Triple("Share anyway", false, { go(local) }), Triple("Cancel", false, { })))
    }

    private fun go(local: Boolean) {
        val ttl = longArrayOf(3600000L, 86400000L, 604800000L)[expiry]
        val name = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "").ifBlank { android.os.Build.MANUFACTURER + " " + android.os.Build.MODEL }.trim().take(40)
        val srv = try { LinkServer(a, picked.toList(), password, ttl, name) } catch (e: Exception) { toast("Could not start the server: " + (e.message ?: e.javaClass.simpleName)); return }
        srv.autoStop = true; srv.keepAfterMs = keepMs()   // "stop right away" = 0, otherwise the chosen time
        ShareRun.local = local                            // set BEFORE begin(): the live page and the links read it
        ShareRun.begin(a, srv)                            // registers the share and starts ShareService (notification, wake lock, Wi-Fi lock)
        srv.start()
        if (local) {
            // Share locally never opens a tunnel and never talks to the internet: only the phone's own Wi-Fi address is shown
            ShareRun.tunnelState = 0; ShareRun.publicUrl = null; ShareRun.tunnelNote = null
        } else startTunnel(srv)
        showLive()
        if (srv.hasPassword) showSeal()                   // password set: the padlock animation covers the WHOLE screen first, then the result page is visible
    }

    /**
     * Full-screen "locking the link" animation (same idea as the Windows ShareLockFx). It is a picture only: it covers the whole screen for one
     * animation cycle and then the result page (QR, link, buttons, facts) is shown. Back or a tap closes it early. Skipped when the phone has
     * "remove animations" on. It is only shown when a password is set, so the words say "password", not "encryption": a local link is plain http.
     */
    private fun showSeal() {
        if (reducedMotion(a) || a.isFinishing) return
        try {
            val d = android.app.Dialog(a, android.R.style.Theme_Black_NoTitleBar_Fullscreen)
            val box = android.widget.FrameLayout(a).apply { setBackgroundColor(Theme.bg); isClickable = true; setOnClickListener { d.dismiss() } }
            val col = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; gravity = android.view.Gravity.CENTER_HORIZONTAL }
            col.addView(LockFxView(a), android.widget.LinearLayout.LayoutParams(a.dp(240), a.dp(240)))
            col.addView(a.label("Locking the link with your password…", 18f, Theme.ink, true).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 12))
            col.addView(a.label(if (ShareRun.local) "People on this Wi-Fi will need the password to download." else "People who open the link will need the password to download.", 13f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 8))
            box.addView(col, android.widget.FrameLayout.LayoutParams(-2, -2, android.view.Gravity.CENTER).also { it.leftMargin = a.dp(32); it.rightMargin = a.dp(32) })
            d.setContentView(box)
            d.window?.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(Theme.bg))
            d.window?.setLayout(-1, -1)
            d.setOnDismissListener { ui.removeCallbacks(sealEnd); if (sealDlg === d) sealDlg = null; refreshLive() }
            sealDlg?.dismiss(); sealDlg = d
            d.show()
            ui.postDelayed(sealEnd, 3600L)                // one full cycle of the animation (LockFxView period 3.6 s)
        } catch (e: Exception) { sealDlg = null }
    }
    private val sealEnd = Runnable { try { sealDlg?.dismiss() } catch (e: Exception) { }; sealDlg = null }

    private fun startTunnel(srv: LinkServer) { ShareRun.startTunnel(srv); refreshLive() }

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

    /** Share as a LINK (the MOVE IT card with the QR code, plus the link as text) or as a QR CARD (the same picture alone). Branding of the card is always on; the text line follows Settings > MOVE IT branding. */
    private fun shareNow(asQrCard: Boolean = false) {
        val link = currentLink() ?: directLink() ?: return
        val srv = server
        val text = ShareCard.brandedText(a, link)
        var uri: android.net.Uri? = null
        if ((ShareCard.cardOn(a) || asQrCard) && srv != null) {
            try { uri = ShareCard.save(a, ShareCard.build(a, srv.files, srv.hasPassword, link)) } catch (e: Throwable) { }
        }
        val it = android.content.Intent(android.content.Intent.ACTION_SEND)
        if (uri != null) { it.setType("image/png").putExtra(android.content.Intent.EXTRA_STREAM, uri).addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) } else it.setType("text/plain")
        if (uri == null || !asQrCard) it.putExtra(android.content.Intent.EXTRA_TEXT, text)   // QR card form: the picture alone
        try { a.startActivity(android.content.Intent.createChooser(it, if (asQrCard) "Share QR card" else "Share link")) } catch (e: Exception) { }
    }

    private fun showLive() {
        val srv = server ?: return showSetup()
        a.showPage("Sharing", { askStop() }, wide = a.tablet) {
            // same order as the Windows live page: promise line, link card (QR, link, Copy + Share), facts card, downloads, red Stop
            addView(a.label("Sharing runs in the background. You can close the app; the notification has Stop and +15 min.", 12.5f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(bottom = 12))
            addView(a.settingsCard(if (ShareRun.local) "Your local link" else "Your link", if (ShareRun.local) "Works only on the same Wi-Fi or network. Not encrypted (plain http)." else "") {
                // QR on a white rounded tile (scans well in light and dark)
                val qrImg = android.widget.ImageView(a); qrV = qrImg
                val qrBox = android.widget.FrameLayout(a).apply {
                    background = a.box(android.graphics.Color.WHITE, 20, 0)
                    setPadding(a.dp(12), a.dp(12), a.dp(12), a.dp(12))
                    addView(qrImg, android.widget.FrameLayout.LayoutParams(a.dp(188), a.dp(188)))
                }
                addView(qrBox, a.lp(w = -2, h = -2, top = 16).also { p -> p.gravity = android.view.Gravity.CENTER_HORIZONTAL })
                linkV = a.label("", 13f, Theme.ink).also { it.setTextIsSelectable(true); it.typeface = android.graphics.Typeface.MONOSPACE; it.gravity = android.view.Gravity.CENTER; addView(it, a.lp(top = 16)) }
                statusV = a.label("", 12f, Theme.grey).also { it.gravity = android.view.Gravity.CENTER; addView(it, a.lp(top = 8)) }
                val row = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL }
                row.addView(a.primaryButton("Copy link") { (currentLink() ?: directLink())?.let { l -> copyText(l) } }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
                row.addView(a.ghostButton("Share link") { shareNow() }, android.widget.LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
                addView(row, a.lp(top = 8))
                addView(a.ghostButton("Share QR card") { shareNow(true) })
                retryBtn = null
                if (!ShareRun.local) {   // a local link has only one address and no tunnel to retry
                    addView(a.ghostButton("Copy direct link") { directLink()?.let { l -> copyText(l) } })
                    addView(a.ghostButton("Copy connection log") { copyText(TunnelLog.text()) })
                    retryBtn = a.ghostButton("Try the public link again") { server?.let { startTunnel(it); refreshLive() } }.also { it.visibility = android.view.View.GONE; addView(it) }
                }
            }, a.lp(bottom = 12))
            // facts card: stops in / password / files shared (three columns like the Windows page)
            addView(a.section().apply {
                val facts = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.HORIZONTAL }
                fun fact(caption: String): android.widget.TextView {
                    val col = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
                    val v = a.label("", 17f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END }
                    col.addView(v); col.addView(a.label(caption, 12f, Theme.grey))
                    facts.addView(col, android.widget.LinearLayout.LayoutParams(0, -2, 1f))
                    return v
                }
                metaV = fact("Link stops in"); factPw = fact("Password"); factFiles = fact("Files shared")
                addView(facts)
            }, a.lp(bottom = 12))
            // password card: on / change / off while sharing (the link stays the same, nothing is stopped)
            addView(a.settingsCard("Password", "Turn it on, change it or turn it off while sharing. The link stays the same.") {
                val f = a.field(this, "New password", android.text.InputType.TYPE_CLASS_TEXT or android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD)
                val info = a.label(if (server?.hasPassword == true) "Password is on" else "Password is off", 12.5f, Theme.grey)
                val bar = android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply {
                    max = 1000; visibility = android.view.View.GONE
                    progressTintList = android.content.res.ColorStateList.valueOf(Theme.acc); progressBackgroundTintList = android.content.res.ColorStateList.valueOf(Theme.track)
                }
                var setB: android.view.View? = null
                var offB: android.view.View? = null
                fun applyPw(pw: String?) {
                    val s = server ?: return
                    setB?.isEnabled = false; offB?.isEnabled = false; f.isEnabled = false
                    bar.visibility = android.view.View.VISIBLE; bar.progress = 0
                    info.setTextColor(Theme.grey); info.text = if (pw != null) "Locking the link…" else "Removing the password…"
                    val an = android.animation.ValueAnimator.ofInt(0, 1000).setDuration(1000)
                    an.addUpdateListener { bar.progress = it.animatedValue as Int }
                    an.addListener(object : android.animation.AnimatorListenerAdapter() {
                        override fun onAnimationEnd(x: android.animation.Animator) {
                            if (server === s && s.alive()) {
                                s.setPassword(pw)
                                info.text = if (pw != null) "Password is on. People who were already inside must type it again." else "Password is off"
                                f.setText(""); factPw?.text = if (pw != null) "On" else "Off"
                            }
                            bar.visibility = android.view.View.GONE
                            setB?.isEnabled = true; offB?.isEnabled = true; f.isEnabled = true
                        }
                    })
                    an.start()
                }
                addView(info, a.lp(top = 8))
                addView(bar, a.lp(h = 6, top = 8))
                a.primaryButton("Set or change password") {
                    val t = f.text.toString()
                    if (t.length < 4) { info.setTextColor(Theme.warn); info.text = "Use at least 4 characters." } else applyPw(t)
                }.also { setB = it; addView(it, a.lp(top = 8)) }
                a.ghostButton("Turn password off") {
                    if (server?.hasPassword != true) { info.setTextColor(Theme.grey); info.text = "Password is off" } else applyPw(null)
                }.also { offB = it; addView(it) }
            }, a.lp(bottom = 12))
            addView(a.settingsCard("Downloads", "Who is downloading right now.") { dlRows.clear(); dlEmpty = null; dlBox = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }; addView(dlBox) }, a.lp(bottom = 12))
            addView(a.ghostButton("Add 15 more minutes") { server?.extend(15 * 60_000L); refreshLive(); toast("15 minutes added.") }, a.lp(bottom = 4))
            // red filled Stop button (Windows: RedButton)
            addView(a.primaryButton("Stop sharing") { askStop() }.apply { setTextColor(android.graphics.Color.WHITE); background = a.rip(a.box(Theme.err, Theme.R_PRIMARY, 0)) })
            tabletSplit(1, (2 until childCount).toSet())   // tablet: link + QR on the left; facts, password, downloads, Stop on the right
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

    /** the Worker address: the same default as the Windows app (LinkBrand.DEFAULT_WORKER). Saved key "worker_url" in the "moveit" preferences overrides it when it holds a valid https address (there is no screen for it on the phone yet) */
    private fun workerUrl(): String = LinkBrand.normalizeWorker(prefs.getString("worker_url", null)).ifEmpty { LinkBrand.DEFAULT_WORKER }

    private fun currentLink(): String? { val s = server ?: return null; if (ShareRun.local) return lanLink(s); return publicUrl?.let { LinkBrand.short(workerUrl(), it, s.token) } }

    /** the long public address of the tunnel (no short link, no MOVE IT page in between), for people who want it */
    private fun directLink(): String? { val s = server ?: return null; if (ShareRun.local) return lanLink(s); return publicUrl?.let { LinkBrand.direct(it, s.token) } ?: lanLink(s) }   // no public link: the same-Wi-Fi one

    private fun copyText(l: String) { (a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("Move It link", l)); toast("Link copied.") }

    private fun refreshLive() {
        val srv = server ?: return
        val link = currentLink()
        linkV?.text = link ?: if (ShareRun.local) "No network. Join Wi-Fi first." else "Public link is not ready yet."
        (qrV?.parent as? android.view.View)?.visibility = if (link != null) android.view.View.VISIBLE else android.view.View.GONE   // no empty white square
        statusV?.text = if (ShareRun.local) "Local link: works only for people on the same Wi-Fi or network. It is not encrypted (plain http). No internet is used." else when (tunnelState) {
            1 -> "Making the public link: " + LinkTunnel.step + (tunnelNote?.let { "\nLast try failed at " + it } ?: "")
            2 -> "Public link is ready. It works on any network (https)." + (if (LinkTunnel.usedName.isNotEmpty()) "\nMade through " + LinkTunnel.usedName + "." else "")
            3 -> (lanLink(srv)?.let { "Public link failed, but people on the same Wi-Fi can use the direct link:\n$it" } ?: "Public link failed. Join Wi-Fi to get a direct link.") +
                "\n\nFailed at " + (tunnelNote ?: "unknown step") + ". Try " + ShareRun.failures + " failed, next try in " + maxOf(0L, (ShareRun.retryAt - SystemClock.elapsedRealtime()) / 1000) + " s."
            else -> ""
        }
        statusV?.setTextColor(if (!ShareRun.local && tunnelState == 3) Theme.warn else Theme.grey)
        retryBtn?.visibility = if (!ShareRun.local && tunnelState == 3) android.view.View.VISIBLE else android.view.View.GONE
        if (link != null && link != shownLink) {
            shownLink = link
            try { val px = a.dp(188); qrV?.setImageBitmap(LogoQr(a).encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
        }
        metaV?.text = if (srv.msLeft() <= 0L) "Stopped" else a.fmtTime(srv.stopsInMs() / 1000)
        factPw?.text = if (srv.hasPassword) "On" else "Off"
        factFiles?.text = srv.files.size.toString() + " (" + a.fmtBytes(srv.files.sumOf { it.size }) + ")"
        val box = dlBox ?: return
        // one entry per file + visitor: the running one wins, otherwise the latest
        val shownList = srv.downloads.toList().groupBy { it.name + "|" + it.who }
            .map { (_, g) -> g.firstOrNull { !it.done && !it.failed } ?: g.last() }
            .sortedBy { it.startedAt }.takeLast(8)
        if (shownList.isEmpty()) {
            if (dlEmpty == null) { box.removeAllViews(); dlRows.clear(); dlEmpty = a.label("Nobody has downloaded anything yet.", 13f, Theme.grey).also { box.addView(it, a.lp(top = 8)) } }
            return
        }
        dlEmpty?.let { box.removeView(it) }; dlEmpty = null
        val keep = HashSet<String>()
        for (d in shownList) {
            val key = d.name + "|" + d.who; keep.add(key)
            var r = dlRows[key]
            if (r == null) {
                val wrap = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
                val st = a.label("", 12f, Theme.grey)
                val bar = android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply {
                    max = 1000
                    progressTintList = android.content.res.ColorStateList.valueOf(Theme.acc); progressBackgroundTintList = android.content.res.ColorStateList.valueOf(Theme.track)
                }
                wrap.addView(a.label(d.name, 14f, Theme.ink), a.lp(top = 12)); wrap.addView(st); wrap.addView(bar, a.lp(h = 6, top = 8))
                r = DlRow(wrap, st, bar); dlRows[key] = r; box.addView(wrap, 0)
            } else if (r.final && (d.done || d.failed)) continue   // a finished row is never touched again
            r.st.text = (if (d.failed) "Stopped" else if (d.done) "Done" else "Downloading") + "  •  " + a.fmtBytes(d.sent) + " of " + a.fmtBytes(d.total) + "  •  " + d.who
            r.st.setTextColor(if (d.failed) Theme.err else if (d.done) Theme.ok else Theme.grey)
            r.bar.progress = if (d.total > 0) (d.sent * 1000 / d.total).toInt() else 1000
            r.final = d.done || d.failed
        }
        for (k in dlRows.keys.toList()) if (k !in keep) dlRows.remove(k)?.let { box.removeView(it.wrap) }
    }
}
