package com.moveit.companion

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import java.security.MessageDigest
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

// ===== PARALLEL STREAMS (extension "pc"), phone -> phone, big files of a migration =====
// The file is cut into 2..4 ranges; every range has its own TCP connection and its own AES-GCM key (so a key and nonce pair is never used twice).
// Extra connection: "MIPC" + int file number + int range number (plain), then encrypted: (int n + n bytes)... int 0 + SHA-256 of the range, or int -1 = abandoned.
// Main connection afterwards: int 0 + SHA-256 of the joined range hashes, or int -1. Code-reviewed (ranges, SHA-256 per range and joined, socket cleanup); NOT compiled here (no Android SDK), so run the Gradle tests on CI.

object P2pParallel {
    const val MIN_SIZE = 64L shl 20
    const val MAX_STREAMS = 4
    private const val MAX_WAITING = 16
    val MAGIC = byteArrayOf(0x4D, 0x49, 0x50, 0x43)   // "MIPC"

    /** receiver: an extra connection that the accept thread of P2pReceiver recognised ("MIPC" and the two numbers are already read) */
    private class Extra(val sock: Socket, val file: Int, val range: Int)
    private val extras = java.util.concurrent.LinkedBlockingQueue<Extra>()

    /** receiver: hands over an extra connection. Takes over the socket (it is closed by [receive], or here when nobody takes it). */
    fun offer(s: Socket, file: Int, range: Int) {
        extras.offer(Extra(s, file, range))
        while (extras.size > MAX_WAITING) { try { extras.poll()?.sock?.close() } catch (e: Exception) { } }   // nobody took the oldest: close it instead of leaking the socket
    }

    private fun key(base: ByteArray, file: Int, stream: Int): ByteArray {
        val d = MessageDigest.getInstance("SHA-256")
        d.update("MOVEIT-MIP4 pc".toByteArray(Charsets.UTF_8)); d.update(base)
        d.update(ByteBuffer.allocate(8).putInt(file).putInt(stream).array())
        return d.digest()
    }

    private fun start(size: Long, k: Int, i: Int): Long = size * i / k

    private fun closeAll(l: List<Socket>) { for (s in l) try { s.close() } catch (e: Exception) { } }

    /** sender: the extra connections, or null when they cannot be made (the file then goes over the one connection) */
    fun connect(ip: String, port: Int, file: Int, k: Int): List<Socket>? {
        val l = ArrayList<Socket>()
        return try {
            for (i in 0 until k) {
                val s = Socket(); l.add(s)
                s.sendBufferSize = 1 shl 20
                s.connect(InetSocketAddress(ip, port), 4000); s.tcpNoDelay = true
                val o = DataOutputStream(s.getOutputStream())
                o.write(MAGIC); o.writeInt(file); o.writeInt(i); o.flush()
            }
            l
        } catch (e: Exception) { closeAll(l); null }
    }

    /** sender: sends all ranges. Returns the joined hash, or null when the file could not be read completely. */
    fun send(
        source: File, size: Long, socks: List<Socket>, base: ByteArray, file: Int, ati: AtiSession,
        stopped: () -> Boolean, tick: (Long) -> Unit
    ): ByteArray? {
        val k = socks.size
        val sent = AtomicLong(0)
        val error = AtomicReference<Throwable?>(null)
        val sums = arrayOfNulls<ByteArray>(k)
        val threads = (0 until k).map { i ->
            Thread {
                try {
                    val out = DataOutputStream(SecureOut(socks[i].getOutputStream().buffered(ati.ioBuf), key(base, file, i)))
                    val d = MessageDigest.getInstance("SHA-256")
                    val buf = ByteArray(P2p.CHUNK)
                    var left = start(size, k, i + 1) - start(size, k, i)
                    RandomAccessFile(source, "r").use { raf ->
                        raf.seek(start(size, k, i))
                        while (left > 0) {
                            val n = try { raf.read(buf, 0, minOf(minOf(ati.chunk, buf.size).toLong(), left).toInt()) } catch (e: IOException) { -1 }
                            if (n <= 0) break
                            if (!ati.gate(n, stopped, { })) throw IOException("Cancelled")
                            out.writeInt(n); out.write(buf, 0, n); d.update(buf, 0, n); left -= n
                            sent.addAndGet(n.toLong())
                        }
                    }
                    if (left == 0L) { val h = d.digest(); sums[i] = h; out.writeInt(0); out.write(h) } else out.writeInt(-1)
                    out.flush()
                } catch (e: Throwable) { error.compareAndSet(null, e) }
            }.also { it.isDaemon = true; it.start() }
        }
        try {
            while (threads.any { it.isAlive }) {
                if (stopped() || error.get() != null) closeAll(socks)
                Thread.sleep(100)
                tick(sent.get())
            }
        } finally { closeAll(socks) }
        tick(sent.get())
        if (stopped()) throw IOException("Cancelled")
        error.get()?.let { throw IOException(it.message ?: "The connection was interrupted.") }
        if (sums.any { it == null }) return null
        val all = MessageDigest.getInstance("SHA-256")
        for (h in sums) all.update(h!!)
        return all.digest()
    }

    /**
     * receiver: takes the k extra connections that [offer] handed over (a full migration runs alone, so they all belong to this file) and writes every range at its place.
     * Returns the joined hash, or null when a range was abandoned or did not match. On a broken connection the file is cut to the part that is complete from the start, and the error is thrown.
     */
    fun receive(
        out: FileChannel, size: Long, k: Int, base: ByteArray, file: Int, ati: AtiSession,
        stopped: () -> Boolean, tick: (Long) -> Unit
    ): ByteArray? {
        val socks = arrayOfNulls<Socket>(k)
        val done = Array(k) { AtomicLong(0) }
        val sums = arrayOfNulls<ByteArray>(k)
        val error = AtomicReference<Throwable?>(null)
        fun open() = socks.filterNotNull()
        try {
            val until = System.currentTimeMillis() + 20000
            while (open().size < k) {
                if (stopped() || System.currentTimeMillis() > until) throw IOException("The extra connections did not arrive.")
                val x = extras.poll(1, java.util.concurrent.TimeUnit.SECONDS) ?: continue
                var keep = false
                try {
                    if (x.file == file && x.range in 0 until k && socks[x.range] == null) { x.sock.soTimeout = 90000; socks[x.range] = x.sock; keep = true }
                } catch (e: Exception) { }
                if (!keep) try { x.sock.close() } catch (e: Exception) { }
            }
            val threads = (0 until k).map { i ->
                Thread {
                    try {
                        val inp = DataInputStream(SecureIn(socks[i]!!.getInputStream().buffered(ati.ioBuf), key(base, file, i)))
                        val d = MessageDigest.getInstance("SHA-256")
                        val buf = ByteArray(P2p.CHUNK)
                        val from = start(size, k, i); val len = start(size, k, i + 1) - from
                        var pos = 0L
                        while (true) {
                            val n = inp.readInt()
                            if (n == 0) {
                                val sum = ByteArray(32); inp.readFully(sum)
                                if (pos == len && MessageDigest.isEqual(sum, d.digest())) sums[i] = sum
                                break
                            }
                            if (n < 0) break
                            if (n > buf.size || pos + n > len) throw IOException("Bad data from the other device.")
                            if (!ati.gate(n, stopped, { })) throw IOException("Receiving was stopped.")
                            inp.readFully(buf, 0, n); d.update(buf, 0, n)
                            val bb = ByteBuffer.wrap(buf, 0, n)
                            val t0 = System.nanoTime()
                            while (bb.hasRemaining()) out.write(bb, from + pos + bb.position())
                            ati.waitedDisk(System.nanoTime() - t0)
                            pos += n; done[i].set(pos)
                        }
                    } catch (e: Throwable) { error.compareAndSet(null, e) }
                }.also { it.isDaemon = true; it.start() }
            }
            while (threads.any { it.isAlive }) {
                if (stopped() || error.get() != null) closeAll(open())
                Thread.sleep(100)
                tick(done.sumOf { it.get() })
            }
            tick(done.sumOf { it.get() })
            val e = error.get()
            if (e != null || stopped()) throw IOException(e?.message ?: "Receiving was stopped.")
        } catch (e: Exception) {
            var prefix = 0L
            for (i in 0 until k) { prefix += done[i].get(); if (done[i].get() < start(size, k, i + 1) - start(size, k, i)) break }
            try { out.truncate(prefix); out.position(prefix) } catch (x: Exception) { }
            throw e
        } finally { closeAll(open()) }
        if (sums.any { it == null }) return null
        val all = MessageDigest.getInstance("SHA-256")
        for (h in sums) all.update(h!!)
        return all.digest()
    }
}
