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
 * Optional extension "pl" (small-file pipelining): only when the sender put "pl":1 in its header AND the receiver answered "pl":1 in its ok frame. Then a file of up to P2p.SMALL bytes is sent with "pl":1 in its meta frame
 *   WITHOUT waiting for the 1 byte answer (the answers are read later, in order); if the answer is 0 or 2 the receiver reads and drops that file's data frames. An older phone or laptop never sees the key.
 * Optional extension "rs" (resume and identical-file check, migration only, same two-sided announcement): for a file that is not pipelined the receiver may answer 3 + long length + 32 bytes SHA-256 of what it
 *   already has (an unfinished part, or a file of the same size). The sender hashes the same number of bytes and answers 1 (send only the rest) or 0 (send from the start). The final SHA-256 is always of the whole file.
 * Optional extension "cz" (compression, same two-sided announcement): a file whose meta has "cz":1 sends each chunk as int n + int original length + n bytes (zlib; n == original length means stored as it is). SHA-256 is of the original data.
 * "rs" also works for chosen files from the laptop (PhoneSend.cs): there only an unfinished file of the same send is offered.
 * Optional extension "pc" (parallel connections for big files of a phone -> phone migration, two-sided announcement): see P2pParallel.kt. Meta "pc": number of streams; after answer 1 the sender sends 1 byte, 1 = parallel, 0 = normal.
 * Nothing is ever accepted without a tap on the receiving phone. The data is encrypted; the person compares the 4-digit code on both screens.
 */
object P2p {
    const val TCP_PORT = 50508
    const val UDP_PORT = 50510
    const val MAX_ITEMS = 200000
    const val CHUNK = 1 shl 18
    const val RESERVE_MIN = 4L shl 20   // from this size the space for a received file is set aside before the data comes
    const val SMALL = 256 shl 10        // up to this size a file may be sent pipelined (extension "pl")
    const val BIG = 1 shl 20            // from this size a thread reads ahead (sender) or writes behind (receiver)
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
                    if (a is Inet4Address && ip != null) {
                        if (a.isSiteLocalAddress) found.add(Pair(rank, ip))
                        else if (a.isLinkLocalAddress) found.add(Pair(2, ip))   // 169.254.x.x: a cable or USB link without a DHCP server; tried last
                    }
                }
            }
        } catch (e: Exception) { }
        return found.sortedBy { it.first }.map { it.second }
    }

    /** how many devices may send to this phone at the same time (the next one is told it is busy) */
    const val MAX_SESSIONS = 6

    fun freeBytes(): Long = try { StatFs(Environment.getExternalStorageDirectory().path).availableBytes } catch (e: Exception) { -1L }
}

/** one thing to send: a file on disk, a picked document, or data made in memory (contacts, call history, calendar) */
class P2pItem(
    val cat: String, val name: String, val rel: String, val size: Long, val mtime: Long = 0L,
    val file: File? = null, val uri: Uri? = null, val bytes: ByteArray? = null,
    val label: String = "", val set: String = "", val entries: Int = 0
)

/** reads [length] bytes into [d]; false when the stream ends early */
private fun feed(input: InputStream, length: Long, d: MessageDigest, stopped: () -> Boolean): Boolean {
    val b = ByteArray(P2p.CHUNK); var left = length
    while (left > 0) {
        if (stopped()) throw IOException("Cancelled")
        val n = input.read(b, 0, minOf(b.size.toLong(), left).toInt())
        if (n < 0) return false
        d.update(b, 0, n); left -= n
    }
    return true
}

private val COMPRESSIBLE = setOf("txt", "csv", "tsv", "json", "xml", "log", "html", "htm", "css", "js", "md", "sql", "svg", "vcf", "ics", "srt", "bmp", "wav")

/** one zlib block; -1 when it does not save at least a tenth (the block is then sent as it is) */
private fun pack(d: java.util.zip.Deflater, data: ByteArray, len: Int, out: ByteArray): Int {
    d.reset(); d.setInput(data, 0, len); d.finish()
    var n = 0
    while (!d.finished() && n < out.size) n += d.deflate(out, n, out.size - n)
    return if (d.finished() && n < len - len / 10) n else -1
}

private fun unpack(i: java.util.zip.Inflater, data: ByteArray, n: Int, out: ByteArray, raw: Int) {
    i.reset(); i.setInput(data, 0, n)
    var o = 0
    try {
        while (o < raw) { val k = i.inflate(out, o, raw - o); if (k == 0) break; o += k }
    } catch (e: java.util.zip.DataFormatException) { throw IOException("Bad data from the other device.") }
    if (o != raw) throw IOException("Bad data from the other device.")
}

class P2pFound(val name: String, val ip: String, val port: Int)
class P2pRequest(
    val sender: String, val fromPc: Boolean, val migrate: Boolean, val code: String, val count: Int, val bytes: Long,
    val cats: List<Triple<String, Int, Long>>, val preview: List<String>, val session: String, val resumable: Boolean = false
) {
    /** set by the receiver: "s1", "s2"... one per connection. The screen keeps one row per id. */
    var id: String = ""
    /** id of an older connection of the same send (same session) that this one continues: its row is taken over */
    var replaces: String = ""
    /** address of the sender (one Allow covers every transfer of that device while the screen is open) */
    var peer: String = ""
}
/** fileSize / fileDone: size and bytes done of the current file, -1 when not known (Phase B6, display only) */
class P2pProgress(val done: Long, val total: Long, val file: String, val index: Int, val count: Int, val cat: String = "", val ati: AtiStats? = null, val fileSize: Long = -1L, val fileDone: Long = -1L) {
    /** id of the connection this progress belongs to (set by the receiver; "" for a sender) */
    var id: String = ""
}

/** kind: 1 finished, 2 failed, 3 rejected or cancelled */
class P2pResult(
    val kind: Int, val message: String, val saved: Int = 0, val skipped: Int = 0, val failed: Int = 0,
    val bytes: Long = 0L, val notes: List<String> = emptyList(), val accepted: Boolean = false
)

/** where the receiving port is: STARTING while it opens on a background thread, READY when it really listens */
enum class P2pState { STOPPED, STARTING, READY, FAILED }

/** The last few lines about the receiving server (ports, errors, addresses). Never holds file names, contents, codes or keys. */
object P2pDiag {
    private val lines = java.util.ArrayDeque<String>()
    @Synchronized fun add(t: String) {
        lines.addLast(android.text.format.DateFormat.format("HH:mm:ss", System.currentTimeMillis()).toString() + "  " + t.take(300))
        while (lines.size > 60) lines.removeFirst()
    }
    @Synchronized fun text(): String = lines.joinToString("\n")
}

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
    private val onPair: (String, String, (Boolean) -> Unit) -> Unit = { _, _, decide -> decide(false) },   // the other phone asks to pair: (its name, the check code, answer)
    private val onState: (P2pState, String?) -> Unit = { _, _ -> }   // READY when the port is really open, FAILED with a readable reason (called from a background thread)
) {
    /** sessions the person accepted on this screen: a send that was cut may reconnect and continue without a second question */
    private val allowedSessions: MutableSet<String> = java.util.Collections.synchronizedSet(HashSet<String>())
    /** addresses that already got one Allow: that device is not asked again while this screen is open (not for a full migration) */
    private val allowedPeers: MutableSet<String> = java.util.Collections.synchronizedSet(HashSet<String>())
    /** permission questions come one at a time, in the order the senders arrived */
    private val approveGate = java.util.concurrent.Semaphore(1, true)
    private val sessionCounter = java.util.concurrent.atomic.AtomicInteger(0)
    private val nameLock = Any()   // two devices sending a file with the same name: the free name is taken under this lock
    /** one connection of a sender. Several can run at the same time, each on its own thread. */
    private class Session(val id: String, val sock: Socket, val peer: String) {
        @Volatile var cancelled = false     // this one only: cancel of one device, the others go on
        @Volatile var superseded = false    // the same sender came back and a newer connection continues it: no result is reported for this one
        @Volatile var req: P2pRequest? = null
        @Volatile var migrate = false
        @Volatile var accepted = false      // the answer "ok" was sent: the data is on its way
        @Volatile var done = 0L             // bytes of this transfer that arrived (for the free-space check of the next device)
        val ended = java.util.concurrent.CountDownLatch(1)
    }
    private val sessions = java.util.concurrent.ConcurrentHashMap<String, Session>()
    private val running = AtomicBoolean(false)   // true from start() until stop() or a failure: a second start() while true does nothing (never two servers)
    private val lock = Any()
    @Volatile private var generation = 0          // every start/stop makes a new number; the loops of an older number end by themselves
    @Volatile private var server: ServerSocket? = null
    @Volatile private var udp: DatagramSocket? = null
    @Volatile var state: P2pState = P2pState.STOPPED; private set
    @Volatile var lastError: String? = null; private set
    @Volatile var searchReady: Boolean = false; private set   // the nearby-search (UDP) socket is open

    /** something already here that may be offered to the sender: an unfinished part, or (migration) a file of the same size */
    private class Have(val length: Long, val read: () -> InputStream, val drop: () -> Unit, val twin: File?)

    /** keep: closes an unfinished file WITHOUT deleting it, so that it can be continued (null = cannot be continued) */
    private class Sink(val stream: OutputStream, val keep: (() -> Unit)? = null, val finish: (Boolean) -> Unit)
    private val verified: MutableSet<String> = java.util.Collections.synchronizedSet(HashSet<String>())   // files of the running migration that arrived complete and passed the SHA-256 check: only these may be answered "already there" when the sender comes back

    /**
     * Opens the receiving port. Returns at once: everything slow (opening the port, clearing old unfinished files) runs on a background thread.
     * The result arrives through [state] / the onState callback. Calling it again while it is starting or ready does nothing.
     */
    /** 6-digit code shown on the Receive page; a sender that types it finds this phone. It only locates: the person still has to accept. */
    val shareCode: String = String.format(java.util.Locale.US, "%06d", java.security.SecureRandom().nextInt(1000000))
    private val wrongCodes = HashSet<String>()

    fun start() {
        var g = 0
        synchronized(lock) {
            if (!running.compareAndSet(false, true)) return
            generation++; g = generation
            state = P2pState.STARTING; lastError = null; searchReady = false
        }
        P2pDiag.add("receiver $g: starting on TCP ${P2p.TCP_PORT}, addresses ${P2p.localIps()}")
        val mine = g
        Thread({ try { boot(mine) } catch (t: Throwable) { P2pDiag.add("receiver start: " + t.javaClass.simpleName + " " + t.message) } }, "moveit-rx-start").also { it.isDaemon = true }.start()
    }

    /** true only while the port is really open and accepting (not just "start() was called") */
    val isListening: Boolean get() = running.get() && state == P2pState.READY

    private fun boot(g: Int) {
        var bound: ServerSocket? = null
        var err: Exception? = null
        for (attempt in 1..4) {   // the port can still be closing from the previous screen: wait a little instead of failing at once
            if (g != generation || !running.get()) return
            try {
                val s = ServerSocket()
                try {
                    try { s.receiveBufferSize = 1 shl 20 } catch (e: Exception) { }   // big TCP window = more speed on fast Wi-Fi (must be set before bind)
                    s.reuseAddress = true
                    s.bind(InetSocketAddress(P2p.TCP_PORT))
                } catch (e: Exception) { try { s.close() } catch (x: Exception) { }; throw e }
                bound = s; break
            } catch (e: Exception) {
                err = e
                P2pDiag.add("receiver $g: bind attempt $attempt failed: ${e.javaClass.simpleName} ${e.message}")
                try { Thread.sleep(250L * attempt) } catch (x: InterruptedException) { return }
            }
        }
        val ss = bound
        if (ss == null) {
            val why = err?.message ?: "unknown error"
            fail(g, "Cannot open port ${P2p.TCP_PORT} ($why). Another Move It screen or app may still be using it. Close Move It completely and open it again.")
            return
        }
        synchronized(lock) {
            if (g != generation || !running.get()) { try { ss.close() } catch (e: Exception) { }; return }   // stopped while opening: never leave the socket open
            server = ss; state = P2pState.READY
        }
        P2pDiag.add("receiver $g: ready")
        try { onState(P2pState.READY, null) } catch (e: Exception) { }
        try { expireParts(); expireDownloads() } catch (e: Exception) { P2pDiag.add("receiver $g: clean-up of old files failed: ${e.message}") }   // unfinished files stay for 24 hours so that they can be continued
        if (g != generation || !running.get()) return
        Thread({ try { acceptLoop(g, ss) } catch (t: Throwable) { P2pDiag.add("receiver accept: " + t.javaClass.simpleName + " " + t.message) } }, "moveit-rx-accept").also { it.isDaemon = true }.start()
        Thread({ try { udpLoop(g) } catch (t: Throwable) { P2pDiag.add("receiver search: " + t.javaClass.simpleName + " " + t.message) } }, "moveit-rx-search").also { it.isDaemon = true }.start()
    }

    private fun fail(g: Int, why: String) {
        synchronized(lock) {
            if (g != generation) return
            running.set(false); state = P2pState.FAILED; lastError = why
            try { server?.close() } catch (e: Exception) { }
            server = null
        }
        P2pDiag.add("receiver $g: FAILED: $why")
        try { onState(P2pState.FAILED, why) } catch (e: Exception) { }
    }

    fun stop() {
        synchronized(lock) {
            running.set(false); generation++   // the loops of the old number end by themselves, even if start() is called again at once
            try { server?.close() } catch (e: Exception) { }
            try { udp?.close() } catch (e: Exception) { }
            server = null; udp = null; searchReady = false
            if (state != P2pState.FAILED) state = P2pState.STOPPED
        }
        for (s in sessions.values) { s.cancelled = true; try { s.sock.close() } catch (e: Exception) { } }   // every running transfer ends as "stopped"
        allowedPeers.clear(); allowedSessions.clear()
        P2pDiag.add("receiver: stopped")
    }

    /** Cancels ONE transfer (the device with this id). The others keep running. The device is asked again if it sends again. */
    fun cancelSession(id: String) {
        val s = sessions[id] ?: return
        s.cancelled = true
        allowedPeers.remove(s.peer)
        s.req?.session?.let { if (it.isNotEmpty()) allowedSessions.remove(it) }
        try { s.sock.close() } catch (e: Exception) { }
        P2pDiag.add("receiver: transfer $id cancelled")
    }

    /** true while the connection with this id is open (a transfer that was cut and waits for the sender to come back has none) */
    fun hasSession(id: String): Boolean = sessions.containsKey(id)

    /** how many devices are sending right now (accepted or waiting for the answer) */
    fun activeCount(): Int = sessions.values.count { it.req != null }

    private fun udpLoop(g: Int) {
        var s: DatagramSocket? = null
        try {
            val sock = DatagramSocket(null as java.net.SocketAddress?)
            s = sock
            sock.reuseAddress = true
            sock.bind(InetSocketAddress(P2p.UDP_PORT))
            synchronized(lock) {
                if (g != generation || !running.get()) return
                udp = sock; searchReady = true
            }
            val buf = ByteArray(256)
            while (running.get() && g == generation) {
                val pk = DatagramPacket(buf, buf.size)
                sock.receive(pk)
                val msg = String(pk.data, 0, pk.length, Charsets.UTF_8)
                val typed = msg.removePrefix("MOVEIT-P2P?")
                val asked = msg.startsWith("MOVEIT-P2P?") && typed.isNotEmpty()
                if (asked && typed != shareCode && wrongCodes.size < 10) wrongCodes.add(typed)
                if (msg == "MOVEIT-P2P?" || (asked && typed == shareCode && wrongCodes.size < 10)) {
                    val reply = JSONObject().put("app", "moveit-p2p").put("name", myName).put("port", P2p.TCP_PORT).toString().toByteArray(Charsets.UTF_8)
                    sock.send(DatagramPacket(reply, reply.size, pk.address, pk.port))
                }
            }
        } catch (e: Exception) {
            // the port itself still works (a sender can type the address); only the automatic search is off
            if (running.get() && g == generation) P2pDiag.add("receiver $g: nearby search (UDP ${P2p.UDP_PORT}) is off: ${e.javaClass.simpleName} ${e.message}")
        } finally {
            try { s?.close() } catch (e: Exception) { }
            synchronized(lock) { if (udp === s) { udp = null; searchReady = false } }
        }
    }

    private fun acceptLoop(g: Int, ss: ServerSocket) {
        while (running.get() && g == generation) {
            val c: Socket = try { ss.accept() } catch (e: Exception) {
                if (running.get() && g == generation) fail(g, "Receiving stopped unexpectedly (${e.message ?: e.javaClass.simpleName}). Open the receive screen again.")
                break
            }
            Thread({ try { serve(c) } catch (t: Throwable) { P2pDiag.add("receive thread: " + t.javaClass.simpleName + " " + t.message); try { c.close() } catch (x: Exception) { } } }, "moveit-rx-conn").also { it.isDaemon = true }.start()   // every connection has its own thread: several devices can send at the same time
        }
        try { ss.close() } catch (e: Exception) { }   // this server socket is never left open
        synchronized(lock) { if (server === ss) server = null }
    }

    /** one connection, on its own thread. An extra stream of a parallel file ("MIPC") is handed to P2pParallel and stays open; everything else is a transfer. */
    private fun serve(c: Socket) {
        var keep = false
        try {
            c.soTimeout = 15000; c.tcpNoDelay = true
            val first = DataInputStream(c.getInputStream())   // no buffer: exactly 4 bytes are read here, the rest stays for whoever takes the socket
            val magic = ByteArray(4); first.readFully(magic)
            if (magic.contentEquals(P2pParallel.MAGIC)) {
                val f = first.readInt(); val i = first.readInt()
                P2pParallel.offer(c, f, i); keep = true
            } else if (magic.contentEquals(P2p.MAGIC)) handle(c)
        } catch (e: Throwable) {
            P2pDiag.add("receiver: connection ended: ${e.javaClass.simpleName} ${e.message}")
        } finally { if (!keep) try { c.close() } catch (x: Exception) { } }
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
            code, count, bytes, cats, preview, h.optString("session").take(64), h.optInt("rs") == 1 && h.optString("session").isNotEmpty())
    }

    private fun handle(c: Socket) {
        var req: P2pRequest? = null
        val sid = "s" + sessionCounter.incrementAndGet()
        val sess = Session(sid, c, c.inetAddress?.hostAddress ?: "")
        sessions[sid] = sess
        fun stopped() = !running.get() || sess.cancelled   // the whole receiver was stopped, or only this device was cancelled
        fun emit(p: P2pProgress) { p.id = sid; sess.done = p.done; onProgress(p) }
        val ati = Ati.begin(ctx, "receive", P2p.CHUNK)
        var saved = 0; var skipped = 0; var failed = 0; var bytes = 0L
        val notes = ArrayList<String>()
        val scan = ArrayList<String>()
        fun note(t: String) { if (notes.size < 20) notes.add(t) }
        // the list is emptied FIRST and a failing scan is ignored: this is also called from the catch block below, where a second error used to end the thread and close the app right after a transfer
        fun flushScan() { if (scan.isEmpty()) return; val paths = scan.toTypedArray(); scan.clear(); try { MediaScannerConnection.scanFile(ctx, paths, null, null) } catch (t: Throwable) { P2pDiag.add("media scan: " + t.javaClass.simpleName) } }
        try {
            c.soTimeout = 15000; c.tcpNoDelay = true
            val rawIn = TimedIn(c.getInputStream(), ati).buffered(ati.ioBuf)   // the time spent waiting here is the network
            val rawOut = c.getOutputStream().buffered(1 shl 12)
            val hin = DataInputStream(rawIn)
            val theirs = P2p.readFrame(hin) ?: return   // the 4 magic bytes were already read and checked in serve()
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
            r.id = sid; r.peer = sess.peer
            req = r; sess.req = r; sess.migrate = r.migrate
            // the same send came back after a cut: the older connection of it is closed and this one takes over its row
            if (r.session.isNotEmpty()) for (o in sessions.values) {
                if (o !== sess && o.req?.session == r.session) {
                    r.replaces = o.id; o.superseded = true; o.cancelled = true
                    try { o.sock.close() } catch (e: Exception) { }
                    try { o.ended.await(5, TimeUnit.SECONDS) } catch (e: InterruptedException) { }
                }
            }
            val resumed = (r.migrate || r.resumable) && r.session.isNotEmpty() && allowedSessions.contains(r.session)
            val others = sessions.values.count { it !== sess && it.req != null }
            var why: String? = null
            if (r.migrate && others > 0) why = "This phone is already receiving from another device. A full migration needs it to be free."
            else if (!r.migrate && sessions.values.any { it !== sess && it.migrate }) why = "This phone is receiving a full migration. Try again when it is finished."
            else if (others >= P2p.MAX_SESSIONS) why = "This phone is already receiving from ${P2p.MAX_SESSIONS} devices. Try again in a moment."
            if (why == null && !r.migrate && !resumed) {   // free space for this send PLUS what the transfers that already run still have to write
                val free = P2p.freeBytes()
                val coming = sessions.values.filter { it !== sess && it.accepted && !it.migrate }.sumOf { maxOf(0L, (it.req?.bytes ?: 0L) - it.done) }
                if (free >= 0 && free < r.bytes + coming) why = "Not enough free space on the receiving phone."
            }
            if (why == null && !(resumed && !r.migrate)) why = refusal(r)   // a continued file send was already checked: part of it is on the phone
            if (why == null && resumed) onResume(r)
            if (why == null && !resumed) {
                var asked = false
                if (!approveGate.tryAcquire(100, TimeUnit.SECONDS)) why = "The other requests on this phone were not answered in time. Try again."
                else try {
                    if (stopped()) why = "Receiving was stopped."
                    else if (r.migrate || !allowedPeers.contains(sess.peer)) {   // a device that already got an Allow (also while it waited in the queue) is not asked again
                        val q = ArrayBlockingQueue<Boolean>(1)
                        onRequest(r) { yes -> q.offer(yes) }
                        if (q.poll(60, TimeUnit.SECONDS) != true) why = "The transfer was not accepted on the other phone." else asked = true
                    }
                } finally { approveGate.release() }
                if (why == null && asked && !r.migrate) allowedPeers.add(sess.peer)
                if (why == null && !asked && !stopped()) onResume(r)   // already allowed: no question, the screen only adds the row of this device
            }
            val reason = why
            if (reason != null) {
                P2p.writeFrame(dout, JSONObject().put("ok", false).put("why", reason)); dout.flush()
                if (!sess.superseded) onFinish(r, P2pResult(3, reason))
                return
            }
            if (r.migrate || r.resumable) { if (r.migrate && !allowedSessions.contains(r.session)) verified.clear(); if (r.session.isNotEmpty()) allowedSessions.add(r.session) }
            sess.accepted = true
            val plOk = hdr.optInt("pl") == 1   // the sender announced small-file pipelining: answered only then (an older sender never sees the key)
            val czOk = hdr.optInt("cz") == 1
            val rsOk = r.resumable
            val pcOk = r.migrate && hdr.optInt("pc") == 1
            P2p.writeFrame(dout, JSONObject().put("ok", true).also { if (plOk) it.put("pl", 1); if (rsOk) it.put("rs", 1); if (czOk) it.put("cz", 1); if (pcOk) it.put("pc", 1) }); dout.flush()
            ati.start()
            c.soTimeout = 90000   // a lost connection is noticed, so the sender can come back
            val digest = MessageDigest.getInstance("SHA-256")
            val buf = ByteArray(P2p.CHUNK)
            val zbuf = ByteArray(P2p.CHUNK); val inflater = java.util.zip.Inflater()
            var done = 0L; var lastTick = 0L; var index = 0; var wireIn = 0L
            while (true) {
                val m = P2p.readFrame(din) ?: break
                if (stopped()) throw IOException("Receiving was stopped.")
                if (++index > r.count) throw IOException("The other device sent more files than it announced.")
                val cat = m.optString("cat", "other"); val name = m.getString("name"); val size = m.getLong("size")
                if (size < 0) throw IOException("Bad file size")
                val isData = r.migrate && (cat == "contacts" || cat == "calls" || cat == "calendar")
                var answer = 1
                var sink: Sink? = null
                var mem: ByteArrayOutputStream? = null
                val piped = plOk && m.optInt("pl") == 1
                val packed = czOk && m.optInt("cz") == 1
                val dlKey = if (rsOk && !r.migrate) hex(listOf(r.session, index.toString(), m.optString("rel"), name, size.toString(), m.optLong("mtime").toString()).joinToString("\u0000")) else ""
                val open: (Long) -> Sink? = { offset ->
                    if (!r.migrate && dlKey.isNotEmpty()) openDownloadPart(P2p.cleanName(name), P2p.cleanRel(m.optString("rel")) ?: "", dlKey, offset)
                    else if (!r.migrate) openDownload(P2p.cleanName(name), P2p.cleanRel(m.optString("rel")) ?: "")
                    else if (cat == "apps") openApp(m, size, rsOk, offset)
                    else openShared(m, size, scan, rsOk, offset)
                }
                // "rs": offer what is already here (never for a pipelined file: its data is already on the way)
                var offer: Have? = null; var have = 0L
                digest.reset()
                if (rsOk && !isData && !piped) {
                    try {
                        offer = if (!r.migrate) { if (verified.contains(dlKey)) null else downloadHave(dlKey, size) }
                        else {
                            val part = partFile(m, cat, size)
                            if (part.isFile && part.length() in 1..size) Have(part.length(), { FileInputStream(part) }, { part.delete(); forgetPart(part) }, null)
                            else twin(m, cat, size)?.takeIf { !verified.contains(it.absolutePath) }?.let { t -> Have(t.length(), { FileInputStream(t) }, { }, t) }
                        }
                        val o = offer
                        if (o != null) {
                            have = o.length
                            val ok = o.read().use { feed(it, have, digest) { stopped() } }
                            if (!ok) offer = null
                        }
                    } catch (e: Exception) { if (stopped()) throw e; offer = null }
                    if (offer == null) { digest.reset(); have = 0L }
                }
                var got = 0L
                var sameAsHere: File? = null
                val offered = offer
                if (offered != null) {
                    dout.writeByte(3); dout.writeLong(have); dout.write((digest.clone() as MessageDigest).digest()); dout.flush()
                    c.soTimeout = 900000   // the sender now hashes the same bytes: a very large file takes minutes
                    val go = din.readByte().toInt()
                    c.soTimeout = 90000
                    if (go != 1) { digest.reset(); offered.drop() }
                    try {
                        if (go == 1 && offered.twin != null) {   // the file here is the same: nothing to write, only the final check follows
                            sameAsHere = offered.twin; got = have
                            if (cat == "apps") appDir(m)
                        } else {
                            val s = open(if (go == 1) have else 0L)
                            sink = s
                            if (go == 1) got = have
                            if (s == null) throw IOException("it is already there")
                            if (size >= P2p.RESERVE_MIN) reserve(s, size)
                        }
                    } catch (e: Exception) {
                        if (isFull(e)) throw e
                        note("$name: could not be saved (${e.message})"); failed++; done += size
                        drainBody(din, buf, packed)
                        continue
                    }
                    done += got
                } else {
                try {
                    if (isData) {
                        if (size > 64L * 1024 * 1024) throw IOException("too large")
                        mem = ByteArrayOutputStream()
                    } else {
                        sink = open(0L)
                    }
                    if (!isData && sink == null) answer = 0
                    if (sink != null && size >= P2p.RESERVE_MIN) reserve(sink, size)
                } catch (e: Exception) {
                    if (isFull(e)) throw e
                    answer = 2; note("$name: could not be saved (${e.message})")
                }
                dout.writeByte(answer); dout.flush()
                if (answer != 1) {
                    if (answer == 0) skipped++ else failed++
                    done += size
                    if (piped) drainBody(din, buf, packed)   // a pipelined file: its data is already on the way, read it and drop it
                    continue
                }
                }
                var broken: Exception? = null
                var complete = false
                var sum = ByteArray(0)
                var parallel = false
                val asked = m.optInt("pc")
                if (offered == null && pcOk && asked in 2..P2pParallel.MAX_STREAMS) parallel = din.readByte().toInt() == 1
                if (parallel) {
                    val s = sink ?: throw IOException("Bad data from the other device.")
                    val out = s.stream as? FileOutputStream ?: throw IOException("Bad data from the other device.")
                    val before = done; val wireBefore = wireIn
                    try {
                        ati.streams = asked
                        val joined = P2pParallel.receive(out.channel, size, asked, keys.recv, index, ati, { stopped() }) { n ->
                            done = before + n; wireIn = wireBefore + n
                            val now = System.currentTimeMillis()
                            if (now - lastTick > 250) { lastTick = now; ati.observe(wireIn); emit(P2pProgress(done, r.bytes, name, index, r.count, cat, ati.stats, size.toLong(), n.toLong())) }
                        }
                        val end = din.readInt()
                        if (end == 0) { sum = ByteArray(32); din.readFully(sum); complete = joined != null && MessageDigest.isEqual(sum, joined) }
                    } catch (e: Exception) {
                        val keep = s.keep
                        if (keep != null && !isFull(e)) keep() else s.finish(false)
                        throw e
                    } finally { ati.streams = 1 }
                }
                val wr: AtiWriter? = if (!parallel && sink != null && size >= P2p.BIG) AtiWriter(sink.stream, ati) { stopped() } else null   // big file: writing to storage runs behind the network reading
                try {
                    while (!parallel) {
                        val n = din.readInt()
                        if (n == 0) {
                            sum = ByteArray(32); din.readFully(sum)
                            complete = got == size && MessageDigest.isEqual(sum, digest.digest())
                            break
                        }
                        if (n < 0) break
                        val raw = if (packed) din.readInt() else n   // raw = bytes of the file, n = bytes on the wire
                        if (n > buf.size || raw <= 0 || raw > buf.size || n > raw || got + raw > size) throw IOException("Bad data from the other device.")
                        if (!ati.gate(n, { stopped() }, { })) throw IOException("Receiving was stopped.")
                        if (wr != null) {
                            val blk = wr.take() ?: throw IOException("Receiving was stopped.")
                            if (n < raw) { din.readFully(zbuf, 0, n); unpack(inflater, zbuf, n, blk.data, raw) } else din.readFully(blk.data, 0, n)
                            got += raw; done += raw; wireIn += n
                            digest.update(blk.data, 0, raw)
                            wr.put(blk, raw)
                            val we = wr.error
                            if (we != null && isFull(we)) throw we
                        } else {
                            if (n < raw) { din.readFully(zbuf, 0, n); unpack(inflater, zbuf, n, buf, raw) } else din.readFully(buf, 0, n)
                            got += raw; done += raw; wireIn += n
                            digest.update(buf, 0, raw)
                            if (broken == null) {
                                val t0 = System.nanoTime()
                                try { if (mem != null) mem.write(buf, 0, raw) else sink?.stream?.write(buf, 0, raw) }
                                catch (e: Exception) { if (isFull(e)) throw e; broken = e }
                                ati.waitedDisk(System.nanoTime() - t0)
                            }
                        }
                        val now = System.currentTimeMillis()
                        if (now - lastTick > 250) { lastTick = now; ati.observe(wireIn); emit(P2pProgress(done, r.bytes, name, index, r.count, cat, ati.stats, size.toLong(), got.toLong())) }
                    }
                    if (wr != null) { wr.finish(); val we = wr.error; if (we != null) { if (isFull(we)) throw we; broken = we } }
                } catch (e: Exception) {
                    wr?.abort()
                    val keep = sink?.keep
                    if (keep != null && !isFull(e)) keep() else sink?.finish?.invoke(false)   // "rs": a cut connection leaves the part for the next try
                    throw e
                }
                if (!complete || broken != null) {
                    sink?.finish?.invoke(false); failed++
                    note(name + ": " + (broken?.message ?: "it did not arrive complete or the check did not match"))
                    continue
                }
                var identical = sameAsHere
                if (identical == null && r.migrate && (piped || !rsOk) && sink != null) {   // pipelined file or older sender: compared by SHA-256 after it arrived
                    try {
                        val t = twin(m, cat, size)
                        if (t != null) {
                            val d = MessageDigest.getInstance("SHA-256")
                            if (FileInputStream(t).use { feed(it, size, d) { stopped() } } && MessageDigest.isEqual(d.digest(), sum)) identical = t
                        }
                    } catch (e: Exception) { }
                }
                if (identical != null) {
                    sink?.finish?.invoke(false); verified.add(identical.absolutePath); skipped++
                    continue
                }
                try {
                    if (mem != null) {
                        val data = mem.toByteArray()
                        emit(P2pProgress(done, r.bytes, "Adding $name…", index, r.count, cat))
                        note(when (cat) { "contacts" -> P2pData.importContacts(ctx, data); "calls" -> P2pData.importCalls(ctx, data); else -> P2pData.importCalendar(ctx, data) })
                    } else {
                        sink?.stream?.flush(); sink?.finish?.invoke(true)
                    }
                    saved++; bytes += size
                } catch (e: Exception) { failed++; note("$name: ${e.message}") }
                if (scan.size >= 400) flushScan()
            }
            flushScan()
            emit(P2pProgress(done, r.bytes, "", index, r.count))
            val sum = JSONObject().put("saved", saved).put("skipped", skipped).put("failed", failed).put("bytes", bytes)
                .put("problems", JSONArray().also { a -> notes.forEach { a.put(it) } })
            try { P2p.writeFrame(dout, sum); dout.flush() } catch (e: Exception) { }
            if (index >= r.count) { allowedSessions.remove(r.session); if (r.migrate) clearParts() }
            val short = if (index < r.count) "Only $index of ${r.count} items arrived." else ""
            if (!sess.superseded) onFinish(r, P2pResult(if (index < r.count) 2 else 1, short, saved, skipped, failed, bytes, notes))
        } catch (e: Exception) {
            flushScan()
            val m = e.message ?: ""
            val text = if (isFull(e)) "This phone is out of storage space." else if (sess.cancelled && !running.get()) "Receiving was stopped." else if (sess.cancelled) "Cancelled on this phone." else if (!running.get()) "Receiving was stopped." else if (m.isEmpty()) "The connection was interrupted." else m
            if (req != null && !sess.superseded) onFinish(req, P2pResult(if (stopped()) 3 else 2, text, saved, skipped, failed, bytes, notes))
        } finally { ati.end(); sessions.remove(sid); sess.ended.countDown() }
    }

    /** a pipelined file that was refused: its data frames are read and dropped up to the end mark */
    private fun drainBody(din: DataInputStream, buf: ByteArray, packed: Boolean) {
        while (true) {
            val n = din.readInt()
            if (n == 0) { din.readFully(buf, 0, 32); return }
            if (n < 0) return
            if (packed) din.readInt()
            if (n > buf.size) throw IOException("Bad data from the other device.")
            din.readFully(buf, 0, n)
        }
    }

    /** Big file: Android sets the space aside now, so a full phone is noticed before the data starts (and not after gigabytes). Only "no space" counts; a file system that cannot do this is simply ignored. */
    private fun reserve(sink: Sink, size: Long) {
        val out = sink.stream as? FileOutputStream ?: return
        if (sink.keep != null) {   // a part that may be continued is not pre-sized (its length must stay what really arrived): only the free space is checked
            val free = P2p.freeBytes()
            if (free >= 0 && free < size - out.channel.position()) { sink.finish(false); throw IOException("ENOSPC: No space left on device") }
            return
        }
        val fd = out.fd
        try { android.system.Os.posix_fallocate(fd, 0L, size) }
        catch (e: android.system.ErrnoException) {
            if (e.errno == android.system.OsConstants.ENOSPC) { sink.finish(false); throw IOException("ENOSPC: No space left on device") }
        }
        catch (e: Exception) { }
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
                    if (ok) { val v = ContentValues(); v.put(MediaStore.MediaColumns.IS_PENDING, 0); cr.update(uri, v, null, null); SaveFolder.move(ctx, uri, name, rel) }
                    else cr.delete(uri, null, null)
                } catch (e: Exception) { }
            }
        }
        val dir = File(ctx.getExternalFilesDir(null) ?: ctx.filesDir, folder)
        dir.mkdirs()
        val base = name.substringBeforeLast('.')
        val ext = if (name.contains('.')) "." + name.substringAfterLast('.') else ""
        var f = File(dir, name)
        val os: FileOutputStream = synchronized(nameLock) {   // two devices with the same file name: the free name is taken and the file created under one lock
            var n = 1
            while (f.exists()) { f = File(dir, "$base ($n)$ext"); n++ }
            FileOutputStream(f)
        }
        return Sink(os) { ok -> try { os.close() } catch (e: Exception) { }; if (!ok) f.delete() else SaveFolder.move(ctx, Uri.fromFile(f), name, rel) }
    }

    // ---------- unfinished files (".moveit-part"): their paths are listed in an app-private file ----------
    private fun registry() = File(ctx.filesDir, "moveit-parts.txt")
    @Synchronized private fun listed(): List<String> = try { registry().readLines().filter { it.isNotEmpty() } } catch (e: Exception) { emptyList() }
    @Synchronized private fun rememberPart(f: File) { try { if (f.absolutePath !in listed()) registry().appendText(f.absolutePath + "\n") } catch (e: Exception) { } }
    @Synchronized private fun forgetPart(f: File) { try { registry().writeText(listed().filter { it != f.absolutePath }.joinToString("") { it + "\n" }) } catch (e: Exception) { } }
    private fun expireParts() {
        for (p in listed()) {
            val f = File(p)
            if (p.endsWith(".moveit-part") && System.currentTimeMillis() - f.lastModified() > 24L * 60 * 60 * 1000) { f.delete(); forgetPart(f) }
        }
    }
    private fun clearParts() {
        for (p in listed()) if (p.endsWith(".moveit-part")) try { File(p).delete() } catch (e: Exception) { }
        try { registry().delete() } catch (e: Exception) { }
    }

    // ---------- unfinished chosen files from the laptop: "id TAB location TAB time" ----------
    private fun hex(key: String) = MessageDigest.getInstance("SHA-256").digest(key.toByteArray(Charsets.UTF_8)).take(16).joinToString("") { "%02x".format(it.toInt() and 0xFF) }
    private fun dlRegistry() = File(ctx.filesDir, "moveit-downloads.txt")
    @Synchronized private fun dlList(): List<List<String>> = try { dlRegistry().readLines().map { it.split('\t') }.filter { it.size == 3 } } catch (e: Exception) { emptyList() }
    @Synchronized private fun dlSave(l: List<List<String>>) { try { dlRegistry().writeText(l.joinToString("") { it.joinToString("\t") + "\n" }) } catch (e: Exception) { } }
    @Synchronized private fun dlFind(id: String): String? = dlList().firstOrNull { it[0] == id }?.get(1)
    @Synchronized private fun dlRemember(id: String, where: String) = dlSave(dlList().filter { it[0] != id } + listOf(listOf(id, where, System.currentTimeMillis().toString())))
    @Synchronized private fun dlForget(id: String) = dlSave(dlList().filter { it[0] != id })
    private fun dlDelete(where: String) {
        try { if (where.startsWith("content:")) ctx.contentResolver.delete(Uri.parse(where), null, null) else File(where).delete() } catch (e: Exception) { }
    }
    private fun expireDownloads() {
        for (e in dlList()) if (System.currentTimeMillis() - (e[2].toLongOrNull() ?: 0L) > 24L * 60 * 60 * 1000) { dlDelete(e[1]); dlForget(e[0]) }
    }

    private fun downloadHave(id: String, size: Long): Have? {
        val where = dlFind(id) ?: return null
        val read: () -> InputStream
        val length: Long
        if (where.startsWith("content:")) {
            val uri = Uri.parse(where)
            length = ctx.contentResolver.openFileDescriptor(uri, "r")?.use { it.statSize } ?: return null
            read = { ctx.contentResolver.openInputStream(uri) ?: throw IOException("Could not read the unfinished file.") }
        } else {
            val f = File(where); length = f.length()
            read = { FileInputStream(f) }
        }
        return if (length in 1..size) Have(length, read, { dlDelete(where); dlForget(id) }, null) else null
    }

    /** like openDownload, but a cut connection keeps the unfinished file. null = this send already delivered it. */
    private fun openDownloadPart(name: String, rel: String, id: String, offset: Long): Sink? {
        if (verified.contains(id)) return null
        val folder = if (rel.isEmpty()) P2p.FOLDER else P2p.FOLDER + "/" + rel
        var where = dlFind(id)
        if (where != null && offset == 0L) { dlDelete(where); dlForget(id); where = null }
        val os: FileOutputStream
        val close: () -> Unit
        val publish: () -> Unit
        if (Build.VERSION.SDK_INT >= 29) {
            val cr = ctx.contentResolver
            val uri = if (where != null) Uri.parse(where) else {
                val cv = ContentValues()
                cv.put(MediaStore.MediaColumns.DISPLAY_NAME, name)
                cv.put(MediaStore.MediaColumns.MIME_TYPE, mime(name))
                cv.put(MediaStore.MediaColumns.RELATIVE_PATH, "Download/$folder")
                cv.put(MediaStore.MediaColumns.IS_PENDING, 1)
                cr.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv) ?: throw IOException("Could not create the file in Downloads.")
            }
            dlRemember(id, uri.toString())
            val pfd = cr.openFileDescriptor(uri, "rw") ?: throw IOException("Could not open the file for writing.")
            os = FileOutputStream(pfd.fileDescriptor)
            close = { try { pfd.close() } catch (e: Exception) { } }
            publish = { val v = ContentValues(); v.put(MediaStore.MediaColumns.IS_PENDING, 0); cr.update(uri, v, null, null); SaveFolder.move(ctx, uri, name, rel) }
        } else {
            val dir = File(ctx.getExternalFilesDir(null) ?: ctx.filesDir, folder)
            dir.mkdirs()
            val part = File(dir, "moveit-$id.moveit-part")
            dlRemember(id, part.absolutePath)
            val raf = java.io.RandomAccessFile(part, "rw")
            os = FileOutputStream(raf.fd)
            close = { try { raf.close() } catch (e: Exception) { } }
            publish = {
                var f = numbered(dir, name, 0)
                synchronized(nameLock) {
                    var n = 0
                    while (f.exists()) f = numbered(dir, name, ++n)
                    if (!part.renameTo(f)) throw IOException("could not be renamed")
                }
                SaveFolder.move(ctx, Uri.fromFile(f), name, rel)
            }
        }
        try { os.channel.truncate(offset); os.channel.position(offset) } catch (e: Exception) { close(); throw e }
        val keep: () -> Unit = { try { os.channel.truncate(os.channel.position()) } catch (e: Exception) { }; close() }
        return Sink(os, keep) { ok ->
            close()
            if (ok) { publish(); verified.add(id) } else dlFind(id)?.let { dlDelete(it) }
            dlForget(id)
        }
    }

    /** the folder of a migrated file and its checked name */
    private fun sharedPlace(m: JSONObject): Pair<File, String> {
        val rel = P2p.cleanRel(m.optString("rel")) ?: throw IOException("this folder is not allowed")
        val name = P2p.segment(m.getString("name"))
        if (name.isEmpty() || name == "." || name == "..") throw IOException("bad file name")
        val root = Environment.getExternalStorageDirectory()
        return Pair(if (rel.isEmpty()) root else File(root, rel), name)
    }

    private fun numbered(dir: File, name: String, n: Int): File {
        if (n == 0) return File(dir, name)
        val dot = name.lastIndexOf('.')
        return File(dir, if (dot > 0) name.substring(0, dot) + " ($n)" + name.substring(dot) else "$name ($n)")
    }

    /** the folder of one migrated app, with its label files */
    private fun appDir(m: JSONObject): File {
        val pkg = m.optString("rel")
        val name = m.getString("name")
        if (!pkg.matches(Regex("[A-Za-z0-9_]+(\\.[A-Za-z0-9_]+)+")) || !name.matches(Regex("[A-Za-z0-9_.\\-]+\\.apk"))) throw IOException("bad app file")
        val dir = File(P2pData.appsDir(ctx), pkg)
        if (!dir.isDirectory && !dir.mkdirs()) throw IOException("the folder could not be created")
        File(dir, "label.txt").writeText(m.optString("label", pkg).take(80))
        File(dir, "set.txt").writeText(m.optString("set"))
        return dir
    }

    /** the same folder, name, size and time always give the same part file (also after a restart; the SHA-256 check decides whether it is used) */
    private fun partFile(m: JSONObject, cat: String, size: Long): File {
        val key = listOf(cat, m.optString("rel"), m.getString("name"), size.toString(), m.optLong("mtime").toString()).joinToString("\u0000")
        val id = MessageDigest.getInstance("SHA-256").digest(key.toByteArray(Charsets.UTF_8)).take(12).joinToString("") { "%02x".format(it.toInt() and 0xFF) }
        val dir = if (cat == "apps") appDir(m) else sharedPlace(m).first
        return File(dir, "moveit-$id.moveit-part")
    }

    /** a file with this name (or "name (n)") and size; the one with the same time first. Same name and size is NOT proof: the caller compares the SHA-256. */
    private fun twin(m: JSONObject, cat: String, size: Long): File? {
        if (cat == "apps") return File(appDir(m), m.getString("name")).takeIf { it.isFile && it.length() == size }
        val (dir, name) = sharedPlace(m)
        val time = m.optLong("mtime")
        var first: File? = null; var n = 0
        while (true) {
            val f = numbered(dir, name, n++)
            if (!f.exists()) return first
            if (f.isFile && f.length() == size) {
                if (time > 0 && Math.abs(f.lastModified() - time) <= 2000) return f
                if (first == null) first = f
            }
        }
    }

    /** opens the part file, new (offset 0) or to be continued after [offset] bytes */
    private fun partSink(part: File, offset: Long, resumable: Boolean, done: () -> Unit): Sink {
        val raf = java.io.RandomAccessFile(part, "rw")
        val os: FileOutputStream
        try { raf.setLength(offset); raf.seek(offset); os = FileOutputStream(raf.fd) }
        catch (e: Exception) { try { raf.close() } catch (x: Exception) { }; throw e }
        rememberPart(part)
        fun close() { try { raf.close() } catch (e: Exception) { } }
        // reserved space beyond the written bytes is cut off, so the length of a kept part is what really arrived
        val keep: (() -> Unit)? = if (!resumable) null else ({ try { os.channel.truncate(os.channel.position()) } catch (e: Exception) { }; close() })
        return Sink(os, keep) { ok ->
            close()
            try { if (ok) done() else part.delete() } finally { forgetPart(part) }
        }
    }

    /** migration: the file goes to the same folder as on the old phone. null = it is already there. */
    private fun openShared(m: JSONObject, size: Long, scan: ArrayList<String>, rs: Boolean, offset: Long): Sink? {
        val (dir, name) = sharedPlace(m)
        if (!dir.isDirectory && !dir.mkdirs()) throw IOException("the folder could not be created")
        val time = m.optLong("mtime")
        var n = 0
        var f = numbered(dir, name, 0)
        while (f.exists()) {
            if (f.isFile && f.length() == size && verified.contains(f.absolutePath)) return null   // delivered and checked by this migration
            f = numbered(dir, name, ++n)
        }
        val target = f
        val part = partFile(m, m.optString("cat", "other"), size)
        return partSink(part, offset, rs) {
            if (!part.renameTo(target)) { part.delete(); throw IOException("could not be renamed") }
            if (time > 0) target.setLastModified(time)
            scan.add(target.absolutePath); verified.add(target.absolutePath)
        }
    }

    /** migration: app packages are kept in the app's own folder until the person installs them */
    private fun openApp(m: JSONObject, size: Long, rs: Boolean, offset: Long): Sink? {
        val target = File(appDir(m), m.getString("name"))
        if (target.isFile && target.length() == size && verified.contains(target.absolutePath)) return null
        val part = partFile(m, "apps", size)
        return partSink(part, offset, rs) {
            target.delete(); if (!part.renameTo(target)) throw IOException("could not be renamed"); verified.add(target.absolutePath)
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
        val ati = Ati.begin(ctx, "send", P2p.CHUNK)
        try {
            if (cancel.get()) throw IOException("Cancelled")
            sock(s)
            try { s.sendBufferSize = 1 shl 20; s.receiveBufferSize = 1 shl 18 } catch (e: Exception) { }   // before connect: big TCP window
            val t0 = System.nanoTime()
            s.connect(InetSocketAddress(ip, port), 6000)
            ati.rttMs = (System.nanoTime() - t0) / 1_000_000   // one latency sample: the TCP connect
            s.tcpNoDelay = true; s.soTimeout = 75000
            val rawOut = TimedOut(s.getOutputStream(), ati).buffered(ati.ioBuf)   // the time spent in a network write is measured here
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
                .put("session", session).put("count", items.size).put("bytes", total).put("cats", cats).put("preview", preview).put("pl", 1).put("cz", 1).also { if (migrate) { it.put("rs", 1); it.put("pc", 1) } })   // "pl": small-file pipelining, "rs": resume and identical-file check; an older receiver ignores the keys
            dout.flush()
            status("Waiting for the other phone to accept…  Check that it shows the code ${keys.code}.")
            s.soTimeout = 200000   // the other phone may ask several senders one after the other: this one can wait in the queue
            val hello = P2p.readFrame(din) ?: throw IOException("Bad answer from the other phone.")
            if (!hello.optBoolean("ok")) return P2pResult(3, hello.optString("why", "The other phone rejected the transfer."))
            val pipelined = hello.optInt("pl") == 1   // only when the receiver answered "pl" 1
            val resumable = migrate && hello.optInt("rs") == 1
            accepted = true
            s.soTimeout = if (resumable) 900000 else 300000   // "rs": the receiver may need minutes to hash a very large file
            ati.start()
            status("Sending…")
            val digest = MessageDigest.getInstance("SHA-256")
            val buf = ByteArray(P2p.CHUNK); var done = 0L; var lastTick = 0L; var wire = 0L
            val compress = hello.optInt("cz") == 1
            val parallelOk = migrate && hello.optInt("pc") == 1
            val deflater = java.util.zip.Deflater(java.util.zip.Deflater.BEST_SPEED); val zbuf = ByteArray(P2p.CHUNK)
            fun block(data: ByteArray, len: Int, packed: Boolean) {
                if (!packed) { dout.writeInt(len); dout.write(data, 0, len); wire += len; return }
                val z = pack(deflater, data, len, zbuf)
                val n = if (z < 0) len else z
                dout.writeInt(n); dout.writeInt(len); dout.write(if (z < 0) data else zbuf, 0, n); wire += n
            }
            val pending = java.util.ArrayDeque<Long>()   // pipelined files whose answer is not read yet: their size, or -1 when already counted as failed
            fun drain() {
                while (pending.isNotEmpty()) {
                    val sz: Long = pending.poll()
                    val a = din.readByte().toInt()
                    if (sz < 0) continue
                    if (a == 1) { sent++; sentBytes += sz } else if (a == 0) skipped++ else failed++
                }
            }
            val prefix = LongArray(items.size + 1)   // Phase B6: bytes of the files before file i (done minus this = bytes of the current file)
            for (k in items.indices) prefix[k + 1] = prefix[k] + items[k].size
            fun tick(f: P2pItem, i: Int) {
                val now = System.currentTimeMillis()
                if (now - lastTick > 250) { lastTick = now; ati.observe(wire); progress(P2pProgress(done, total, f.name, i + 1, items.size, f.cat, ati.stats, f.size, (done - prefix[i]).coerceIn(0L, maxOf(0L, f.size)))) }
            }
            for ((i, f) in items.withIndex()) {
                if (cancel.get()) throw IOException("Cancelled")
                val pl = pipelined && f.size <= P2p.SMALL
                val meta = JSONObject().put("cat", f.cat).put("name", f.name).put("rel", f.rel).put("size", f.size)
                    .put("mtime", f.mtime).put("label", f.label).put("set", f.set)
                if (pl) meta.put("pl", 1)
                val packed = compress && ati.plan.tier >= 2 && f.size > 1024 && f.name.substringAfterLast('.', "").lowercase() in COMPRESSIBLE
                if (packed) meta.put("cz", 1)
                // parallel streams only after a measured fast link (tier 3 is earned, or chosen by the person), never for small or packed files
                val source = f.file
                val streams = if (parallelOk && !packed && source != null && f.size >= P2pParallel.MIN_SIZE && ati.plan.tier >= 3) 2 else 0
                if (streams > 0) meta.put("pc", streams)
                P2p.writeFrame(dout, meta)
                var offset = 0L
                var offered = false; var theirLen = 0L; val theirSum = ByteArray(32)
                if (!pl) {
                    dout.flush()
                    drain()   // the answers of earlier pipelined files come first
                    val answer = din.readByte().toInt()
                    if (answer == 3 && resumable) {
                        offered = true
                        theirLen = din.readLong(); din.readFully(theirSum)
                        if (theirLen < 0 || theirLen > f.size) throw IOException("Bad data from the other device.")
                    } else if (answer != 1) {
                        if (answer == 0) skipped++ else failed++
                        done += f.size
                        continue
                    }
                }
                if (!offered && streams > 0 && source != null) {   // here the answer was 1
                    val socks = P2pParallel.connect(ip, port, i + 1, streams)
                    dout.writeByte(if (socks != null) 1 else 0); dout.flush()
                    if (socks != null) {
                        val before = done; val wireBefore = wire
                        ati.streams = streams
                        val joined = try {
                            P2pParallel.send(source, f.size, socks, keys.send, i + 1, ati, { cancel.get() }) { n -> done = before + n; wire = wireBefore + n; tick(f, i) }
                        } finally { ati.streams = 1 }
                        if (joined != null) { dout.writeInt(0); dout.write(joined); sent++; sentBytes += f.size }
                        else { dout.writeInt(-1); failed++; done = before + f.size; if (notes.size < 20) notes.add(f.name + ": could not be read completely") }
                        continue
                    }
                }
                digest.reset()
                var input: InputStream? = null
                var okRead = false
                var left = f.size
                try {
                    if (offered) {
                        status("Checking what the other phone already has…")
                        var same = false
                        try {
                            val first = open(ctx, f); input = first
                            same = feed(first, theirLen, digest) { cancel.get() } && MessageDigest.isEqual((digest.clone() as MessageDigest).digest(), theirSum)
                        } catch (e: Exception) { if (cancel.get()) throw e }
                        if (same) { offset = theirLen; left -= offset; done += offset }
                        else { digest.reset(); try { input?.close() } catch (e: Exception) { }; input = null }
                        dout.writeByte(if (same) 1 else 0); dout.flush()
                        status("Sending…")
                    }
                    if (input == null) input = try { open(ctx, f) } catch (e: Exception) { null }
                    val inp = input
                    if (inp != null) {
                        if (left >= P2p.BIG) {
                            // big file: a thread reads and hashes the next blocks while this thread encrypts and sends the earlier ones
                            val rd = AtiReader(inp, left, digest, ati) { cancel.get() }
                            try {
                                while (true) {
                                    val b = rd.next() ?: throw IOException("Cancelled")
                                    if (b.len <= 0) { okRead = b.len == 0; break }
                                    if (!ati.gate(b.len, cancel, status)) throw IOException("Cancelled")
                                    block(b.data, b.len, packed)
                                    left -= b.len; done += b.len
                                    rd.release(b)
                                    tick(f, i)
                                }
                            } finally { rd.abort() }
                        } else {
                            while (left > 0) {
                                if (cancel.get()) throw IOException("Cancelled")
                                val want = minOf(ati.chunk.toLong(), left).toInt()
                                val t0 = System.nanoTime()
                                val n = try { inp.read(buf, 0, want) } catch (e: IOException) { -1 }
                                ati.waitedRead(System.nanoTime() - t0)
                                if (n < 0) break
                                if (n == 0) continue
                                if (!ati.gate(n, cancel, status)) throw IOException("Cancelled")
                                block(buf, n, packed); left -= n; done += n
                                digest.update(buf, 0, n)
                                tick(f, i)
                            }
                            okRead = left == 0L
                        }
                    }
                } finally { try { input?.close() } catch (e: Exception) { } }
                if (okRead) {
                    dout.writeInt(0); dout.write(digest.digest())
                    if (pl) pending.add(f.size) else { sent++; sentBytes += f.size }
                } else {
                    dout.writeInt(-1); failed++; done += left
                    if (pl) pending.add(-1L)
                    if (notes.size < 20) notes.add(f.name + ": could not be read completely")
                }
                if (pl && pending.size >= 64) { dout.flush(); drain() }
            }
            dout.writeInt(0); dout.flush()
            drain()   // the answers of the last pipelined files come before the summary
            progress(P2pProgress(done, total, "", items.size, items.size, "", ati.stats))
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
        } finally { ati.end(); try { s.close() } catch (e: Exception) { } }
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

/** While the app is open (any page), answers "who is here?" so the phone is listed as nearby. It accepts no files. */
object P2pPresence {
    const val PORT = 50513
    @Volatile private var sock: DatagramSocket? = null
    private val lastAsk = java.util.concurrent.ConcurrentHashMap<String, Long>()

    /** Phase 7: called on a worker thread when a phone on its Receive screen asks this phone to send (name, address). MainActivity sets it while it is open. */
    @Volatile var onAsk: ((String, String) -> Unit)? = null

    /** Phase 7: asks the phone at [ip] (Move It open on it) to send files to this phone. Returns true when the message was sent. Call it off the main thread. */
    fun ask(ip: String, myName: String): Boolean = try {
        DatagramSocket().use { d ->
            val m = ("MOVEIT-ASK:" + myName.replace(":", " ")).toByteArray(Charsets.UTF_8)
            d.send(DatagramPacket(m, m.size, java.net.InetAddress.getByName(ip), PORT)); true
        }
    } catch (e: Exception) { false }

    @Synchronized fun start(name: String) {
        if (sock != null) return
        val s = try {
            DatagramSocket(null as java.net.SocketAddress?).apply { reuseAddress = true; bind(InetSocketAddress(PORT)) }
        } catch (e: Exception) { return }
        sock = s
        Thread {
            val buf = ByteArray(160)
            val reply = JSONObject().put("app", "moveit-here").put("name", name).toString().toByteArray(Charsets.UTF_8)
            try {
                while (!s.isClosed) {
                    val pk = DatagramPacket(buf, buf.size); s.receive(pk)
                    val msg = String(pk.data, 0, pk.length, Charsets.UTF_8)
                    if (msg == "MOVEIT-HERE?") s.send(DatagramPacket(reply, reply.size, pk.address, pk.port))
                    else if (msg.startsWith("MOVEIT-ASK:") && pk.length <= 120) {
                        // Phase 7: a phone on its Receive screen asks this phone to send. Only a question: the person here decides. One question per address per 10 s.
                        val ip = pk.address.hostAddress ?: ""
                        val now = System.currentTimeMillis()
                        if (ip.isNotEmpty() && now - (lastAsk[ip] ?: 0L) > 10000L) {
                            lastAsk[ip] = now
                            val who = msg.substring("MOVEIT-ASK:".length).filter { !it.isISOControl() }.trim().take(40).ifEmpty { "A phone" }
                            onAsk?.invoke(who, ip)
                        }
                    }
                }
            } catch (e: Exception) { } finally { s.close() }
        }.apply { isDaemon = true }.start()
    }

    @Synchronized fun stop() { sock?.close(); sock = null }
}

object P2pDiscovery {
    /** Asks every phone on the network to answer, for [ms] milliseconds. [stop] = true ends it early. */
    fun find(ms: Int, onFound: (P2pFound) -> Unit, stop: AtomicBoolean, code: String = "") {
        var s: DatagramSocket? = null
        try {
            s = DatagramSocket(null as java.net.SocketAddress?)
            s.reuseAddress = true; s.bind(InetSocketAddress(0)); s.broadcast = true; s.soTimeout = 400
            val q = "MOVEIT-P2P?$code".toByteArray(Charsets.UTF_8)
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
