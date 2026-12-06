package com.moveit.companion

import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.provider.MediaStore
import android.util.Base64
import android.webkit.MimeTypeMap
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/**
 * MOVE IT direct transfer, version 4 (encrypted, see P2pCrypto.kt). Used by phone -> phone (files and full migration) and by laptop -> phone (PhoneSend.cs).
 * UDP 50510: the sender asks "MOVEIT-P2P?", every receiving phone answers with its name.
 * TCP 50508. All numbers are big-endian. A "frame" is int length + UTF-8 JSON.
 *   sender: 4 bytes "MIP4", frame({pub}) ; receiver: frame({pub}) ; from here on everything is inside the encrypted records of P2pCrypto.kt
 *   sender: frame(header: name, from, kind "files"|"migrate", session, count, bytes, cats, preview); both screens show the 4-digit code from the key exchange
 *   receiver: frame({ok, why})   (after a tap on Accept; a migration that was accepted and then cut off continues without a second tap)
 *   per item: sender frame(meta: cat, name, rel, size, mtime, label, set) ; receiver 1 byte: 1 send, 0 already there, 2 cannot save
 *             if 1: chunks (int n > 0 + n bytes) ... then int 0 + 32 bytes SHA-256 = complete, or int -1 = abandoned by the sender
 *   end: sender int 0 ; receiver frame({saved, skipped, failed, bytes, problems})
 * Nothing is ever accepted without a tap on the receiving phone. The data is encrypted; the person compares the 4-digit code on both screens.
 */
object P2p {
    const val TCP_PORT = 50508
    const val UDP_PORT = 50510
    const val MAX_ITEMS = 200000
    const val CHUNK = 1 shl 18
    const val FOLDER = "MOVE IT"
    val MAGIC = byteArrayOf(0x4D, 0x49, 0x50, 0x34)   // "MIP4"

    /** a file name for Downloads/MOVE IT */
    fun cleanName(n: String): String {
        var s = segment(n.substringAfterLast('/').substringAfterLast('\\')).trim()
        if (s.isEmpty() || s == "." || s == "..") s = "file"
        return s
    }

    /** one path part: characters that shared storage refuses are replaced, very long names are cut (the extension stays) */
    fun segment(n: String): String {
        var s = n.replace(Regex("[\\\\/:*?\"<>|\\u0000-\\u001F]"), "_")
        if (s.toByteArray(Charsets.UTF_8).size > 240) {
            val ext = if (s.contains('.')) "." + s.substringAfterLast('.').take(10) else ""
            s = s.take(70) + ext
        }
        return s
    }

    /** a relative folder inside shared storage, or null when it is not allowed */
    fun cleanRel(rel: String): String? {
        val parts = rel.replace('\\', '/').split('/').filter { it.isNotEmpty() }
        if (parts.any { it == "." || it == ".." }) return null
        if (parts.size >= 2 && parts[0].equals("Android", true) && (parts[1].equals("data", true) || parts[1].equals("obb", true))) return null
        return parts.joinToString("/") { segment(it) }
    }

    fun writeFrame(o: DataOutputStream, j: JSONObject) {
        val b = j.toString().toByteArray(Charsets.UTF_8)
        o.writeInt(b.size); o.write(b)
    }

    /** null = a frame of length 0 (the end mark) */
    fun readFrame(i: DataInputStream): JSONObject? {
        val n = i.readInt()
        if (n == 0) return null
        if (n < 0 || n > (1 shl 20)) throw IOException("Bad data from the other device.")
        val b = ByteArray(n); i.readFully(b)
        return JSONObject(String(b, Charsets.UTF_8))
    }

    fun broadcasts(): List<InetAddress> {
        val l = ArrayList<InetAddress>()
        try { l.add(InetAddress.getByName("255.255.255.255")) } catch (e: Exception) { }
        try {
            val all = NetworkInterface.getNetworkInterfaces()
            if (all != null) for (ni in java.util.Collections.list(all)) {
                if (!ni.isUp || ni.isLoopback) continue
                for (ia in ni.interfaceAddresses) { val b = ia.broadcast; if (b != null) l.add(b) }
            }
        } catch (e: Exception) { }
        return l
    }

    /** this phone's addresses on local networks, Wi-Fi / hotspot first */
    fun localIps(): List<String> {
        val found = ArrayList<Pair<Int, String>>()
        try {
            val all = NetworkInterface.getNetworkInterfaces()
            if (all != null) for (ni in java.util.Collections.list(all)) {
                if (!ni.isUp || ni.isLoopback) continue
                val rank = if (ni.name.startsWith("wlan") || ni.name.startsWith("ap") || ni.name.startsWith("swlan")) 0 else 1
                for (a in java.util.Collections.list(ni.inetAddresses)) {
                    val ip = a.hostAddress
                    if (a is Inet4Address && a.isSiteLocalAddress && ip != null) found.add(Pair(rank, ip))
                }
            }
        } catch (e: Exception) { }
        return found.sortedBy { it.first }.map { it.second }
    }

    fun freeBytes(): Long = try { StatFs(Environment.getExternalStorageDirectory().path).availableBytes } catch (e: Exception) { -1L }
}

/** one thing to send: a file on disk, a picked document, or data made in memory (contacts, call history, calendar) */
class P2pItem(
    val cat: String, val name: String, val rel: String, val size: Long, val mtime: Long = 0L,
    val file: File? = null, val uri: Uri? = null, val bytes: ByteArray? = null,
    val label: String = "", val set: String = "", val entries: Int = 0
)

class P2pFound(val name: String, val ip: String, val port: Int)
class P2pRequest(
    val sender: String, val fromPc: Boolean, val migrate: Boolean, val code: String, val count: Int, val bytes: Long,
    val cats: List<Triple<String, Int, Long>>, val preview: List<String>, val session: String
)
class P2pProgress(val done: Long, val total: Long, val file: String, val index: Int, val count: Int, val cat: String = "")

/** kind: 1 finished, 2 failed, 3 rejected or cancelled */
class P2pResult(
    val kind: Int, val message: String, val saved: Int = 0, val skipped: Int = 0, val failed: Int = 0,
    val bytes: Long = 0L, val notes: List<String> = emptyList(), val accepted: Boolean = false
)

/** Waits for the other device. Callbacks come from background threads: the screen code must post to the UI thread. */
class P2pReceiver(
    private val ctx: Context,
    private val myName: String,
    private val onRequest: (P2pRequest, (Boolean) -> Unit) -> Unit,
    private val refusal: (P2pRequest) -> String?,
    private val onResume: (P2pRequest) -> Unit,
    private val onProgress: (P2pProgress) -> Unit,
    private val onFinish: (P2pRequest?, P2pResult) -> Unit,
    private val onRole: (String, String) -> Unit = { _, _ -> },   // the other phone says "I am the old / new phone": this screen switches by itself
    private val onPair: (String, String, (Boolean) -> Unit) -> Unit = { _, _, decide -> decide(false) }   // the other phone asks to pair: (its name, the check code, answer)
) {
    @Volatile private var allowed = ""   // the migration the person accepted on this screen (it may reconnect)
    private val running = AtomicBoolean(false)
    private var server: ServerSocket? = null
    private var udp: DatagramSocket? = null
    @Volatile private var active: Socket? = null

    private class Sink(val stream: OutputStream, val finish: (Boolean) -> Unit)

    fun start() {
        if (!running.compareAndSet(false, true)) return
        try {
            val ss = ServerSocket()
            try { ss.receiveBufferSize = 1 shl 20 } catch (e: Exception) { }   // big TCP window = more speed on fast Wi-Fi (must be set before bind)
            ss.reuseAddress = true
            ss.bind(InetSocketAddress(P2p.TCP_PORT))
            server = ss
        } catch (e: Exception) { running.set(false); throw e }
        Thread { acceptLoop() }.also { it.isDaemon = true }.start()
        Thread { udpLoop() }.also { it.isDaemon = true }.start()
    }

    val isListening: Boolean get() = running.get()

    fun stop() {
        running.set(false)
        try { server?.close() } catch (e: Exception) { }
        try { udp?.close() } catch (e: Exception) { }
        try { active?.close() } catch (e: Exception) { }
    }

    private fun udpLoop() {
        try {
            val s = DatagramSocket(null as java.net.SocketAddress?)
            s.reuseAddress = true
            s.bind(InetSocketAddress(P2p.UDP_PORT))
            udp = s
            if (!running.get()) { s.close(); return }
            val buf = ByteArray(256)
            while (running.get()) {
                val pk = DatagramPacket(buf, buf.size)
                s.receive(pk)
                val msg = String(pk.data, 0, pk.length, Charsets.UTF_8)
                if (msg == "MOVEIT-P2P?") {
                    val reply = JSONObject().put("app", "moveit-p2p").put("name", myName).put("port", P2p.TCP_PORT).toString().toByteArray(Charsets.UTF_8)
                    s.send(DatagramPacket(reply, reply.size, pk.address, pk.port))
                }
            }
        } catch (e: Exception) { }
    }

    private fun acceptLoop() {
        while (running.get()) {
            val c: Socket = try { server?.accept() ?: return } catch (e: Exception) { return }
            active = c
            try { handle(c) } catch (e: Exception) { } finally { try { c.close() } catch (x: Exception) { }; active = null }
        }
    }

    private fun parseRequest(h: JSONObject, code: String): P2pRequest {
        val count = h.getInt("count"); val bytes = h.getLong("bytes")
        if (count <= 0 || count > P2p.MAX_ITEMS || bytes < 0) throw IOException("Bad request")
        val cats = ArrayList<Triple<String, Int, Long>>()
        val ca = h.optJSONArray("cats") ?: JSONArray()
        for (i in 0 until minOf(ca.length(), 20)) { val o = ca.getJSONObject(i); cats.add(Triple(o.optString("id"), o.optInt("n"), o.optLong("bytes"))) }
        val preview = ArrayList<String>()
        val pa = h.optJSONArray("preview") ?: JSONArray()
        for (i in 0 until minOf(pa.length(), 8)) preview.add(pa.optString(i).take(160))
        return P2pRequest(h.optString("name", "Another device").take(60), h.optString("from") == "pc", h.optString("kind") == "migrate",
            code, count, bytes, cats, preview, h.optString("session").take(64))
    }

    private fun handle(c: Socket) {
        var req: P2pRequest? = null
        var saved = 0; var skipped = 0; var failed = 0; var bytes = 0L
        val notes = ArrayList<String>()
        val scan = ArrayList<String>()
        fun note(t: String) { if (notes.size < 20) notes.add(t) }
        fun flushScan() { if (scan.isNotEmpty()) { MediaScannerConnection.scanFile(ctx, scan.toTypedArray(), null, null); scan.clear() } }
        try {
            c.soTimeout = 15000; c.tcpNoDelay = true
            val rawIn = c.getInputStream().buffered(1 shl 18)
            val rawOut = c.getOutputStream().buffered(1 shl 12)
            val hin = DataInputStream(rawIn)
            val magic = ByteArray(4); hin.readFully(magic)
            if (!magic.contentEquals(P2p.MAGIC)) return
            val theirs = P2p.readFrame(hin) ?: return
            val pair = P2pCrypto.newPair()
            val hout = DataOutputStream(rawOut)
            P2p.writeFrame(hout, JSONObject().put("pub", Base64.encodeToString(pair.public.encoded, Base64.NO_WRAP))); hout.flush()
            val keys = P2pCrypto.derive(pair, Base64.decode(theirs.getString("pub"), Base64.NO_WRAP), false)
            val din = DataInputStream(SecureIn(rawIn, keys.recv))
            val dout = DataOutputStream(SecureOut(rawOut, keys.send))
            val hdr = P2p.readFrame(din) ?: return
            if (hdr.optString("kind") == "role") {   // a tiny message, no files: only used by "Complete migration" to pick the roles on both phones
                val role = hdr.optString("role")
                if (role == "old" || role == "new") onRole(hdr.optString("name", "Another phone").take(60), role)
                P2p.writeFrame(dout, JSONObject().put("ok", true)); dout.flush()
                return
            }
            if (hdr.optString("kind") == "pair") {   // "Pair these two phones": the person here sees the same 4-digit check code as on the other phone and accepts or not
                val q = ArrayBlockingQueue<Boolean>(1)
                onPair(hdr.optString("name", "Another phone").take(60), keys.code) { yes -> q.offer(yes) }
                val yes = q.poll(60, TimeUnit.SECONDS) == true
                P2p.writeFrame(dout, JSONObject().put("ok", yes)); dout.flush()
                return
            }
            val r = parseRequest(hdr, keys.code)
            req = r
            var why = refusal(r)
            val resumed = r.migrate && r.session.isNotEmpty() && r.session == allowed
            if (why == null && resumed) onResume(r)
            if (why == null && !resumed) {
                val q = ArrayBlockingQueue<Boolean>(1)
                onRequest(r) { yes -> q.offer(yes) }
                if (q.poll(60, TimeUnit.SECONDS) != true) why = "The transfer was not accepted on the other phone."
            }
            val reason = why
            if (reason != null) {
                P2p.writeFrame(dout, JSONObject().put("ok", false).put("why", reason)); dout.flush()
                onFinish(r, P2pResult(3, reason))
                return
            }
            if (r.migrate) allowed = r.session
            P2p.writeFrame(dout, JSONObject().put("ok", true)); dout.flush()
            c.soTimeout = 90000   // a lost connection is noticed, so the sender can come back
            val digest = MessageDigest.getInstance("SHA-256")
            val buf = ByteArray(P2p.CHUNK)
            var done = 0L; var lastTick = 0L; var index = 0
            while (true) {
                val m = P2p.readFrame(din) ?: break
                if (!running.get()) throw IOException("Receiving was stopped.")
                if (++index > r.count) throw IOException("The other device sent more files than it announced.")
                val cat = m.optString("cat", "other"); val name = m.getString("name"); val size = m.getLong("size")
                if (size < 0) throw IOException("Bad file size")
                val isData = r.migrate && (cat == "contacts" || cat == "calls" || cat == "calendar")
                var answer = 1
                var sink: Sink? = null
                var mem: ByteArrayOutputStream? = null
                try {
                    if (isData) {
                        if (size > 64L * 1024 * 1024) throw IOException("too large")
                        mem = ByteArrayOutputStream()
                    } else {
                        sink = if (!r.migrate) openDownload(P2p.cleanName(name), P2p.cleanRel(m.optString("rel")) ?: "") else if (cat == "apps") openApp(m, size) else openShared(m, size, index, scan)
                    }
                    if (!isData && sink == null) answer = 0
                } catch (e: Exception) {
                    if (isFull(e)) throw e
                    answer = 2; note("$name: could not be saved (${e.message})")
                }
                dout.writeByte(answer); dout.flush()
                if (answer != 1) {
                    if (answer == 0) skipped++ else failed++
                    done += size
                    continue
                }
                var broken: Exception? = null
                var got = 0L; var complete = false
                digest.reset()
                try {
                    while (true) {
                        val n = din.readInt()
                        if (n == 0) {
                            val sum = ByteArray(32); din.readFully(sum)
                            complete = got == size && MessageDigest.isEqual(sum, digest.digest())
                            break
                        }
                        if (n < 0) break
                        if (n > buf.size || got + n > size) throw IOException("Bad data from the other device.")
                        din.readFully(buf, 0, n); got += n; done += n
                        digest.update(buf, 0, n)
                        if (broken == null) {
                            try { if (mem != null) mem.write(buf, 0, n) else sink?.stream?.write(buf, 0, n) }
                            catch (e: Exception) { if (isFull(e)) throw e; broken = e }
                        }
                        val now = System.currentTimeMillis()
                        if (now - lastTick > 250) { lastTick = now; onProgress(P2pProgress(done, r.bytes, name, index, r.count, cat)) }
                    }
                } catch (e: Exception) { sink?.finish?.invoke(false); throw e }
                if (!complete || broken != null) {
                    sink?.finish?.invoke(false); failed++
                    note(name + ": " + (broken?.message ?: "it did not arrive complete or the check did not match"))
                    continue
                }
                try {
                    if (mem != null) {
                        val data = mem.toByteArray()
                        onProgress(P2pProgress(done, r.bytes, "Adding $name…", index, r.count, cat))
                        note(when (cat) { "contacts" -> P2pData.importContacts(ctx, data); "calls" -> P2pData.importCalls(ctx, data); else -> P2pData.importCalendar(ctx, data) })
                    } else {
                        sink?.stream?.flush(); sink?.finish?.invoke(true)
                    }
                    saved++; bytes += size
                } catch (e: Exception) { failed++; note("$name: ${e.message}") }
                if (scan.size >= 400) flushScan()
            }
            flushScan()
            onProgress(P2pProgress(done, r.bytes, "", index, r.count))
            val sum = JSONObject().put("saved", saved).put("skipped", skipped).put("failed", failed).put("bytes", bytes)
                .put("problems", JSONArray().also { a -> notes.forEach { a.put(it) } })
            try { P2p.writeFrame(dout, sum); dout.flush() } catch (e: Exception) { }
            if (index >= r.count) allowed = ""
            val short = if (index < r.count) "Only $index of ${r.count} items arrived." else ""
            onFinish(r, P2pResult(if (index < r.count) 2 else 1, short, saved, skipped, failed, bytes, notes))
        } catch (e: Exception) {
            flushScan()
            val m = e.message ?: ""
            val text = if (isFull(e)) "This phone is out of storage space." else if (!running.get()) "Receiving was stopped." else if (m.isEmpty()) "The connection was interrupted." else m
            if (req != null) onFinish(req, P2pResult(if (!running.get()) 3 else 2, text, saved, skipped, failed, bytes, notes))
        }
    }

    private fun isFull(e: Exception): Boolean { val m = e.message ?: ""; return m.contains("ENOSPC") || m.contains("No space") }

    private fun mime(name: String): String {
        val ext = name.substringAfterLast('.', "").lowercase()
        return MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext) ?: "application/octet-stream"
    }

    /** chosen files go to Downloads/MOVE IT */
    private fun openDownload(name: String, rel: String): Sink {
        val folder = if (rel.isEmpty()) P2p.FOLDER else P2p.FOLDER + "/" + rel
        if (Build.VERSION.SDK_INT >= 29) {
            val cv = ContentValues()
            cv.put(MediaStore.MediaColumns.DISPLAY_NAME, name)
            cv.put(MediaStore.MediaColumns.MIME_TYPE, mime(name))
            cv.put(MediaStore.MediaColumns.RELATIVE_PATH, "Download/$folder")
            cv.put(MediaStore.MediaColumns.IS_PENDING, 1)
            val cr = ctx.contentResolver
            val uri = cr.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv) ?: throw IOException("Could not create the file in Downloads.")
            val os = cr.openOutputStream(uri) ?: throw IOException("Could not open the file for writing.")
            return Sink(os) { ok ->
                try { os.close() } catch (e: Exception) { }
                try {
                    if (ok) { val v = ContentValues(); v.put(MediaStore.MediaColumns.IS_PENDING, 0); cr.update(uri, v, null, null) }
                    else cr.delete(uri, null, null)
                } catch (e: Exception) { }
            }
        }
        val dir = File(ctx.getExternalFilesDir(null) ?: ctx.filesDir, folder)
        dir.mkdirs()
        val base = name.substringBeforeLast('.')
        val ext = if (name.contains('.')) "." + name.substringAfterLast('.') else ""
        var f = File(dir, name); var n = 1
        while (f.exists()) { f = File(dir, "$base ($n)$ext"); n++ }
        val os = FileOutputStream(f)
        return Sink(os) { ok -> try { os.close() } catch (e: Exception) { }; if (!ok) f.delete() }
    }

    /** migration: the file goes to the same folder as on the old phone. null = it is already there (same name and size). */
    private fun openShared(m: JSONObject, size: Long, index: Int, scan: ArrayList<String>): Sink? {
        val rel = P2p.cleanRel(m.optString("rel")) ?: throw IOException("this folder is not allowed")
        val name = P2p.segment(m.getString("name"))
        if (name.isEmpty() || name == "." || name == "..") throw IOException("bad file name")
        val root = Environment.getExternalStorageDirectory()
        val dir = if (rel.isEmpty()) root else File(root, rel)
        if (!dir.isDirectory && !dir.mkdirs()) throw IOException("the folder could not be created")
        val dot = name.lastIndexOf('.')
        val base = if (dot > 0) name.substring(0, dot) else name
        val ext = if (dot > 0) name.substring(dot) else ""
        var f = File(dir, name); var n = 1
        while (f.exists()) {
            if (f.isFile && f.length() == size) return null
            f = File(dir, "$base ($n)$ext"); n++
        }
        val target = f
        val part = File(dir, "moveit-$index.moveit-part")
        val os = FileOutputStream(part)
        val time = m.optLong("mtime")
        return Sink(os) { ok ->
            try { os.close() } catch (e: Exception) { }
            if (!ok) part.delete()
            else {
                if (!part.renameTo(target)) { part.delete(); throw IOException("could not be renamed") }
                if (time > 0) target.setLastModified(time)
                scan.add(target.absolutePath)
            }
        }
    }

    /** migration: app packages are kept in the app's own folder until the person installs them */
    private fun openApp(m: JSONObject, size: Long): Sink? {
        val pkg = m.optString("rel")
        val name = m.getString("name")
        if (!pkg.matches(Regex("[A-Za-z0-9_]+(\\.[A-Za-z0-9_]+)+")) || !name.matches(Regex("[A-Za-z0-9_.\\-]+\\.apk"))) throw IOException("bad app file")
        val dir = File(P2pData.appsDir(ctx), pkg)
        if (!dir.isDirectory && !dir.mkdirs()) throw IOException("the folder could not be created")
        File(dir, "label.txt").writeText(m.optString("label", pkg).take(80))
        File(dir, "set.txt").writeText(m.optString("set"))
        val target = File(dir, name)
        if (target.isFile && target.length() == size) return null
        val part = File(dir, "$name.moveit-part")
        val os = FileOutputStream(part)
        return Sink(os) { ok ->
            try { os.close() } catch (e: Exception) { }
            if (!ok) part.delete()
            else { target.delete(); if (!part.renameTo(target)) throw IOException("could not be renamed") }
        }
    }
}

object P2pSender {
    private const val RETRIES = 12

    /** Tells a waiting phone which role this phone took ("old" or "new"). Same encrypted handshake as a transfer. Blocking, throws on failure. */
    fun sendRole(ip: String, port: Int, myName: String, role: String) {
        val s = Socket()
        try {
            s.connect(InetSocketAddress(ip, port), 4000); s.tcpNoDelay = true; s.soTimeout = 8000
            val rawOut = s.getOutputStream().buffered(1 shl 12); val rawIn = s.getInputStream().buffered(1 shl 12)
            val hout = DataOutputStream(rawOut)
            val pair = P2pCrypto.newPair()
            hout.write(P2p.MAGIC)
            P2p.writeFrame(hout, JSONObject().put("pub", Base64.encodeToString(pair.public.encoded, Base64.NO_WRAP))); hout.flush()
            val theirs = P2p.readFrame(DataInputStream(rawIn)) ?: throw IOException("no answer")
            val keys = P2pCrypto.derive(pair, Base64.decode(theirs.getString("pub"), Base64.NO_WRAP), true)
            val dout = DataOutputStream(SecureOut(rawOut, keys.send)); val din = DataInputStream(SecureIn(rawIn, keys.recv))
            P2p.writeFrame(dout, JSONObject().put("kind", "role").put("name", myName).put("role", role)); dout.flush()
            P2p.readFrame(din)
        } finally { try { s.close() } catch (e: Exception) { } }
    }

    /**
     * Asks another phone to pair. [onCode] gets the 4-digit check code (the other phone shows the same one). Returns true only if the person there accepted.
     * Same encrypted handshake as a transfer. Blocking, throws on a connection failure.
     */
    fun sendPair(ip: String, port: Int, myName: String, onCode: (String) -> Unit): Boolean {
        val s = Socket()
        try {
            s.connect(InetSocketAddress(ip, port), 4000); s.tcpNoDelay = true; s.soTimeout = 75000
            val rawOut = s.getOutputStream().buffered(1 shl 12); val rawIn = s.getInputStream().buffered(1 shl 12)
            val hout = DataOutputStream(rawOut)
            val pair = P2pCrypto.newPair()
            hout.write(P2p.MAGIC)
            P2p.writeFrame(hout, JSONObject().put("pub", Base64.encodeToString(pair.public.encoded, Base64.NO_WRAP))); hout.flush()
            val theirs = P2p.readFrame(DataInputStream(rawIn)) ?: throw IOException("no answer")
            val keys = P2pCrypto.derive(pair, Base64.decode(theirs.getString("pub"), Base64.NO_WRAP), true)
            val dout = DataOutputStream(SecureOut(rawOut, keys.send)); val din = DataInputStream(SecureIn(rawIn, keys.recv))
            onCode(keys.code)
            P2p.writeFrame(dout, JSONObject().put("kind", "pair").put("name", myName)); dout.flush()
            return P2p.readFrame(din)?.optBoolean("ok", false) == true
        } finally { try { s.close() } catch (e: Exception) { } }
    }

    /** Sends, and for a migration reconnects by itself when the connection breaks after the other phone accepted. Blocking. */
    fun sendWithRetry(
        ctx: Context, ip: String, port: Int, myName: String, migrate: Boolean, code: String, items: List<P2pItem>, cancel: AtomicBoolean,
        sock: (Socket) -> Unit, status: (String) -> Unit, progress: (P2pProgress) -> Unit
    ): P2pResult {
        val session = java.util.UUID.randomUUID().toString()
        var res = send(ctx, ip, port, myName, migrate, session, code, items, cancel, sock, status, progress)
        if (!migrate || !res.accepted) return res
        var tries = 0
        while (res.kind == 2 && tries < RETRIES && !cancel.get()) {
            tries++
            status("Connection lost. Trying again ($tries of $RETRIES)…")
            var waited = 0
            while (waited < 100 && !cancel.get()) { Thread.sleep(100); waited++ }
            if (cancel.get()) return P2pResult(3, "Transfer cancelled.", res.saved, res.skipped, res.failed, res.bytes, res.notes)
            val next = send(ctx, ip, port, myName, migrate, session, code, items, cancel, sock, status, progress)
            if (next.accepted) tries = 0
            res = next
        }
        return res
    }

    private fun send(
        ctx: Context, ip: String, port: Int, myName: String, migrate: Boolean, session: String, code: String, items: List<P2pItem>, cancel: AtomicBoolean,
        sock: (Socket) -> Unit, status: (String) -> Unit, progress: (P2pProgress) -> Unit
    ): P2pResult {
        val total = items.sumOf { it.size }
        val s = Socket()
        var sent = 0; var skipped = 0; var failed = 0; var sentBytes = 0L
        val notes = ArrayList<String>()
        var accepted = false
        try {
            if (cancel.get()) throw IOException("Cancelled")
            sock(s)
            try { s.sendBufferSize = 1 shl 20; s.receiveBufferSize = 1 shl 18 } catch (e: Exception) { }   // before connect: big TCP window
            s.connect(InetSocketAddress(ip, port), 6000)
            s.tcpNoDelay = true; s.soTimeout = 75000
            val rawOut = s.getOutputStream().buffered(1 shl 18)
            val rawIn = s.getInputStream().buffered(1 shl 12)
            val hout = DataOutputStream(rawOut)
            val pair = P2pCrypto.newPair()
            hout.write(P2p.MAGIC)
            P2p.writeFrame(hout, JSONObject().put("pub", Base64.encodeToString(pair.public.encoded, Base64.NO_WRAP))); hout.flush()
            val theirs = P2p.readFrame(DataInputStream(rawIn)) ?: throw IOException("Bad answer from the other phone.")
            val keys = P2pCrypto.derive(pair, Base64.decode(theirs.getString("pub"), Base64.NO_WRAP), true)
            val dout = DataOutputStream(SecureOut(rawOut, keys.send))
            val din = DataInputStream(SecureIn(rawIn, keys.recv))
            val cats = JSONArray()
            for ((id, list) in items.groupBy { it.cat }) {
                val n = if (id == "contacts" || id == "calls" || id == "calendar") list.sumOf { it.entries } else if (id == "apps") list.map { it.rel }.distinct().size else list.size
                cats.put(JSONObject().put("id", id).put("n", n).put("bytes", list.sumOf { it.size }))
            }
            val preview = JSONArray()
            for (f in items.take(8)) preview.put(f.name)
            P2p.writeFrame(dout, JSONObject().put("name", myName).put("from", "phone").put("kind", if (migrate) "migrate" else "files")
                .put("session", session).put("count", items.size).put("bytes", total).put("cats", cats).put("preview", preview))
            dout.flush()
            status("Waiting for the other phone to accept…  Check that it shows the code ${keys.code}.")
            val hello = P2p.readFrame(din) ?: throw IOException("Bad answer from the other phone.")
            if (!hello.optBoolean("ok")) return P2pResult(3, hello.optString("why", "The other phone rejected the transfer."))
            accepted = true
            s.soTimeout = 300000
            status("Sending…")
            val digest = MessageDigest.getInstance("SHA-256")
            val buf = ByteArray(P2p.CHUNK); var done = 0L; var lastTick = 0L
            for ((i, f) in items.withIndex()) {
                if (cancel.get()) throw IOException("Cancelled")
                P2p.writeFrame(dout, JSONObject().put("cat", f.cat).put("name", f.name).put("rel", f.rel).put("size", f.size)
                    .put("mtime", f.mtime).put("label", f.label).put("set", f.set))
                dout.flush()
                val answer = din.readByte().toInt()
                if (answer != 1) {
                    if (answer == 0) skipped++ else failed++
                    done += f.size
                    continue
                }
                var left = f.size
                digest.reset()
                var input: InputStream? = null
                try {
                    input = try { open(ctx, f) } catch (e: Exception) { null }
                    while (input != null && left > 0) {
                        if (cancel.get()) throw IOException("Cancelled")
                        val n = try { input.read(buf, 0, minOf(buf.size.toLong(), left).toInt()) } catch (e: IOException) { -1 }
                        if (n < 0) break
                        if (n == 0) continue
                        dout.writeInt(n); dout.write(buf, 0, n); left -= n; done += n
                        digest.update(buf, 0, n)
                        val now = System.currentTimeMillis()
                        if (now - lastTick > 250) { lastTick = now; progress(P2pProgress(done, total, f.name, i + 1, items.size, f.cat)) }
                    }
                } finally { try { input?.close() } catch (e: Exception) { } }
                if (input != null && left == 0L) { dout.writeInt(0); dout.write(digest.digest()); sent++; sentBytes += f.size }
                else { dout.writeInt(-1); failed++; done += left; if (notes.size < 20) notes.add(f.name + ": could not be read completely") }
            }
            dout.writeInt(0); dout.flush()
            progress(P2pProgress(done, total, "", items.size, items.size))
            status("Finishing on the other phone…")
            val sum = P2p.readFrame(din) ?: throw IOException("The other phone did not confirm.")
            val pa = sum.optJSONArray("problems") ?: JSONArray()
            for (i in 0 until pa.length()) notes.add(pa.optString(i))
            return P2pResult(1, "", sum.optInt("saved"), sum.optInt("skipped"), sum.optInt("failed"), sum.optLong("bytes"), notes, true)
        } catch (e: Exception) {
            if (cancel.get()) return P2pResult(3, "Transfer cancelled.", sent, skipped, failed, sentBytes, notes, accepted)
            val m = e.message ?: ""
            val text = if (e is SocketTimeoutException) "The other phone did not answer. Check that it shows Ready to Receive." else if (m.isEmpty()) "The connection was interrupted." else m
            return P2pResult(2, text, sent, skipped, failed, sentBytes, notes, accepted)
        } finally { try { s.close() } catch (e: Exception) { } }
    }

    private fun open(ctx: Context, f: P2pItem): InputStream {
        val b = f.bytes
        if (b != null) return ByteArrayInputStream(b)
        val file = f.file
        if (file != null) return FileInputStream(file)
        val u = f.uri ?: throw IOException("Nothing to read")
        return ctx.contentResolver.openInputStream(u) ?: throw IOException("Could not read " + f.name)
    }
}

object P2pDiscovery {
    /** Asks every phone on the network to answer, for [ms] milliseconds. [stop] = true ends it early. */
    fun find(ms: Int, onFound: (P2pFound) -> Unit, stop: AtomicBoolean) {
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(null as java.net.SocketAddress?)
            s.reuseAddress = true; s.bind(InetSocketAddress(0)); s.broadcast = true; s.soTimeout = 400
            val q = "MOVEIT-P2P?".toByteArray(Charsets.UTF_8)
            val targets = P2p.broadcasts()
            val end = System.currentTimeMillis() + ms; var lastSend = 0L
            val seen = HashSet<String>(); val buf = ByteArray(512)
            while (System.currentTimeMillis() < end && !stop.get()) {
                val now = System.currentTimeMillis()
                if (now - lastSend > 1000) {
                    lastSend = now
                    for (t in targets) { try { s.send(DatagramPacket(q, q.size, t, P2p.UDP_PORT)) } catch (e: Exception) { } }
                }
                try {
                    val pk = DatagramPacket(buf, buf.size)
                    s.receive(pk)
                    val j = JSONObject(String(pk.data, 0, pk.length, Charsets.UTF_8))
                    val ip = pk.address.hostAddress
                    if (j.optString("app") == "moveit-p2p" && ip != null && seen.add(ip)) onFound(P2pFound(j.optString("name", "Android phone").take(60), ip, j.optInt("port", P2p.TCP_PORT)))
                } catch (e: SocketTimeoutException) { } catch (e: JSONException) { }
            }
        } catch (e: Exception) { } finally { try { s?.close() } catch (e: Exception) { } }
    }
}
