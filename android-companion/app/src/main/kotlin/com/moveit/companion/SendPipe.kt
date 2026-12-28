package com.moveit.companion

import android.os.SystemClock
import java.io.BufferedInputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentLinkedDeque
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

// Parts of the phone-to-laptop upload: pooled blocks, a read-ahead thread, kept-alive connections and a resizable gate.

/** 512 KB upload blocks, reused across files and worker threads (no new 2 MB of arrays for every photo) */
internal object Blocks {
    const val SIZE = 512 * 1024
    private const val KEEP = 16
    private val pool = ConcurrentLinkedQueue<ByteArray>()
    private val held = AtomicInteger()
    fun take(): ByteArray = pool.poll()?.also { held.decrementAndGet() } ?: ByteArray(SIZE)
    fun give(b: ByteArray) { if (held.incrementAndGet() <= KEEP) pool.add(b) else held.decrementAndGet() }
    fun clear() { while (pool.poll() != null) held.decrementAndGet() }
}

/**
 * READ-AHEAD: one thread reads the phone storage into four pooled blocks while the calling thread pushes the previous block
 * into Wi-Fi, so neither waits for the other. Use once.
 */
internal class ReadAhead(private val cancelled: () -> Boolean) {
    private class Blk(val b: ByteArray) { var n = 0; var mark = 0L }
    private class Stop : RuntimeException()
    private val full = ArrayBlockingQueue<Blk>(5)
    private val free = ArrayBlockingQueue<Blk>(4)
    @Volatile private var stop = false
    private var cur: Blk? = null
    private var fileBytes = 0L   // file data put into blocks so far (names and lengths of a pack are not counted)

    private fun block(): Blk {
        cur?.let { if (it.n < it.b.size) return it; emit() }
        while (true) {
            if (stop || cancelled()) throw Stop()
            val b = free.poll(200, TimeUnit.MILLISECONDS) ?: continue
            b.n = 0; cur = b; return b
        }
    }

    private fun emit() {
        val b = cur ?: return
        cur = null; b.mark = fileBytes
        while (!full.offer(b, 200, TimeUnit.MILLISECONDS)) if (stop || cancelled()) throw Stop()
    }

    /** producer side: adds bytes that are already in memory */
    fun put(src: ByteArray, isFile: Boolean) {
        var off = 0
        while (off < src.size) {
            val b = block(); val c = minOf(src.size - off, b.b.size - b.n)
            System.arraycopy(src, off, b.b, b.n, c); b.n += c; off += c
            if (isFile) fileBytes += c
        }
    }

    /** producer side: reads exactly [len] bytes of [ins]; false when the file ends early */
    fun copy(ins: InputStream, len: Long, onRead: (Int, Long) -> Unit): Boolean {
        var left = len
        while (left > 0) {
            val b = block()
            val t = System.nanoTime()
            val r = ins.read(b.b, b.n, minOf((b.b.size - b.n).toLong(), left).toInt())
            if (r < 0) return false
            onRead(r, System.nanoTime() - t)
            b.n += r; left -= r; fileBytes += r
        }
        return true
    }

    /**
     * Runs [produce] on its own thread and hands every block to [consume] (block, length, file bytes up to the end of it) on this one.
     * true = everything was produced and consumed.
     */
    fun run(produce: (ReadAhead) -> Boolean, consume: (ByteArray, Int, Long) -> Unit): Boolean {
        val all = List(4) { Blk(Blocks.take()) }
        free.addAll(all)
        val end = Blk(ByteArray(0))
        var ok = false
        val reader = Thread {
            try { if (produce(this)) { emit(); ok = true } } catch (ignored: Throwable) { }   // Throwable: a memory error here must end this upload, not the whole app
            // always tell the sender that the reading is over (normal end or error)
            try { while (!stop && !full.offer(end, 200, TimeUnit.MILLISECONDS)) { } } catch (ignored: InterruptedException) { }
        }
        reader.isDaemon = true; reader.start()
        var finished = false
        try {
            while (!cancelled()) {
                val b = full.poll(200, TimeUnit.MILLISECONDS) ?: continue
                if (b === end) { finished = true; break }
                consume(b.b, b.n, b.mark)
                free.offer(b)
            }
        } finally {
            stop = true
            try { reader.join(2000) } catch (ignored: InterruptedException) { }
            if (!reader.isAlive) for (b in all) Blocks.give(b.b)   // a reader that is stuck keeps its blocks: they are not reused under its feet
        }
        return finished && ok
    }
}

/** one connection to the laptop that can carry several uploads one after the other (HTTP keep-alive) */
internal class KaConn(val socket: Socket) {
    private val inp = BufferedInputStream(socket.getInputStream(), 4096)
    val out: OutputStream = socket.getOutputStream()
    var lastUsed = 0L
    var reused = false
    var keep = false   // set by readReply: the laptop said it keeps the line open

    class Reply(val status: Int, val body: String)

    private fun line(): String? {
        val sb = StringBuilder()
        while (true) {
            val c = inp.read()
            if (c < 0) return null
            if (c == '\n'.code) return sb.toString().trimEnd('\r')
            sb.append(c.toChar())
            if (sb.length > 8192) return null
        }
    }

    /** status 0 = the line broke before an answer. Reads exactly this answer, so the next one can follow on the same line. */
    fun readReply(): Reply {
        keep = false
        val first = line() ?: return Reply(0, "")
        val status = first.split(" ").getOrNull(1)?.toIntOrNull() ?: 0
        var len = -1; var alive = false
        while (true) {
            val l = line() ?: return Reply(status, "")
            if (l.isEmpty()) break
            val name = l.substringBefore(':').trim().lowercase(); val v = l.substringAfter(':').trim()
            if (name == "content-length") len = v.toIntOrNull() ?: -1
            if (name == "connection") alive = v.equals("keep-alive", ignoreCase = true)
        }
        val bytes: ByteArray
        if (len in 0..4_000_000) {
            val b = ByteArray(len); var got = 0
            while (got < len) { val r = inp.read(b, got, len - got); if (r < 0) break; got += r }
            if (got < len) alive = false
            bytes = if (got == len) b else b.copyOf(got)
        } else { bytes = inp.readBytes(); alive = false }
        keep = alive
        return Reply(status, String(bytes, Charsets.UTF_8))
    }
}

/** idle connections of one upload run. [open] holds every live socket, so Cancel can close them all at once. */
internal class ConnPool(private val open: MutableSet<Socket>) {
    private val idle = ConcurrentLinkedDeque<KaConn>()

    /** [fresh] = never an old connection (used to repeat a request that died on a reused one) */
    fun take(host: String, port: Int, fresh: Boolean): KaConn {
        while (!fresh) {
            val c = idle.pollLast() ?: break
            if (SystemClock.elapsedRealtime() - c.lastUsed < IDLE_MS && !c.socket.isClosed) { c.reused = true; c.keep = false; return c }
            close(c)
        }
        val s = Socket(); open.add(s)
        try {
            s.tcpNoDelay = true
            try { s.trafficClass = 0x08 } catch (ignored: Exception) { }   // "I want throughput"
            s.sendBufferSize = 1 shl 21          // must be set before connect() so that a big TCP window is negotiated (the system may cap it)
            s.connect(InetSocketAddress(host, port), 6000)
            s.soTimeout = 60000
            return KaConn(s)
        } catch (e: Exception) { try { s.close() } catch (ignored: Exception) { }; open.remove(s); throw e }
    }

    fun done(c: KaConn) {
        if (c.keep && !c.socket.isClosed) { c.lastUsed = SystemClock.elapsedRealtime(); idle.addLast(c) } else close(c)
    }

    private fun close(c: KaConn) { try { c.socket.close() } catch (ignored: Exception) { }; open.remove(c.socket) }

    fun closeAll() { while (true) close(idle.pollLast() ?: break) }

    private companion object { const val IDLE_MS = 15_000L }   // the laptop closes an idle line after 65 s; we stop reusing long before that
}

/** a semaphore whose number of permits can also be lowered while threads use it */
internal class Gate(permits: Int) : Semaphore(permits) {
    fun shrink(n: Int) = reducePermits(n)
}
