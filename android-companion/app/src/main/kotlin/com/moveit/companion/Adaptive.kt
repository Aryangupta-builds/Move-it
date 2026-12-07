package com.moveit.companion

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Build
import android.os.PowerManager
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicBoolean

// ===== ANDROID ADAPTIVE TRANSFER INTELLIGENCE (ATI), Task 9 part 1 =====
// Same idea as Adaptive.cs on the laptop: one place that decides HOW a transfer runs on this phone.
// Inputs are real system facts (free RAM, battery, power saver, thermal status, CPU core count) and real measurements
// (bytes per second, time spent waiting for storage or for the network). No phone model names, no invented benchmark numbers.
// Changes are slow on purpose: one step at a time, at most every 5 s, a rise only after two good checks in a row,
// a fall after two bad checks (memory, heat and power saver fall at once), and 30 s of quiet after every fall.
// It changes NOTHING on the wire: chunk sizes stay at or below P2p.CHUNK, which every receiver (old and new) accepts.
// Used by P2p.kt (sender and receiver). Written, NOT compiled, NOT tested.

enum class PerfProfile { ADAPTIVE, EFFICIENCY, BALANCED, TURBO }
enum class Bottleneck { UNKNOWN, NETWORK, SOURCE_STORAGE, DEST_STORAGE, MEMORY, HEAT, BATTERY }

/** What the transfer code uses right now. Immutable: a new object is published when something changes. maxBps 0 = no limit. pauseForHeat = wait until the phone has cooled down. */
class AtiPlan(val tier: Int, val chunk: Int, val depth: Int, val ioBuf: Int, val maxBps: Long, val pauseForHeat: Boolean)

/** A read-only picture for the screen (Task 10). Speeds are bytes on the wire per second. */
class AtiStats(
    val selected: PerfProfile, val tier: Int, val speedBps: Double, val averageBps: Double, val peakBps: Double,
    val bottleneck: Bottleneck, val explanation: String, val streams: Int, val rttMs: Long = -1L
)

class AtiDevice(
    val cores: Int, val totalMem: Long, val availMem: Long, val lowMem: Boolean, val lowRamDevice: Boolean,
    val battery: Int, val charging: Boolean, val saver: Boolean, val thermal: Int
) {
    val memPressure: Boolean get() = lowMem || (totalMem > 0 && availMem in 1 until (400L shl 20))
    val lowBattery: Boolean get() = battery in 0..19 && !charging
}

object AtiProbe {
    /** cheap; the session calls it at most every 3 s. Every value falls back to "unknown" when the phone does not say. */
    fun read(ctx: Context): AtiDevice {
        var total = 0L; var avail = 0L; var low = false; var lowRam = false
        try {
            val am = ctx.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
            val mi = ActivityManager.MemoryInfo(); am.getMemoryInfo(mi)
            total = mi.totalMem; avail = mi.availMem; low = mi.lowMemory; lowRam = am.isLowRamDevice
        } catch (e: Exception) { }
        var bat = -1; var chg = false
        try {
            val i = ctx.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))   // sticky broadcast: no receiver is registered
            if (i != null) {
                val l = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1); val s = i.getIntExtra(BatteryManager.EXTRA_SCALE, -1)
                if (l >= 0 && s > 0) bat = l * 100 / s
                chg = i.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) != 0
            }
        } catch (e: Exception) { }
        var saver = false; var thermal = -1   // thermal: 0 none, 1 light, 2 moderate, 3 severe, 4 critical, 5 emergency, 6 shutdown; -1 = this Android does not tell (before Android 10)
        try {
            val pm = ctx.getSystemService(Context.POWER_SERVICE) as PowerManager
            saver = pm.isPowerSaveMode
            if (Build.VERSION.SDK_INT >= 29) thermal = pm.currentThermalStatus
        } catch (e: Exception) { }
        return AtiDevice(Runtime.getRuntime().availableProcessors(), total, avail, low, lowRam, bat, chg, saver, thermal)
    }
}

object Ati {
    const val MIN_CHUNK = 64 shl 10   // same floor as the laptop
    @Volatile var latest: AtiStats? = null

    private fun prefs(c: Context) = c.getSharedPreferences("moveit_ati", Context.MODE_PRIVATE)
    fun selected(c: Context): PerfProfile = try { PerfProfile.values()[prefs(c).getInt("profile", 0).coerceIn(0, 3)] } catch (e: Exception) { PerfProfile.ADAPTIVE }
    fun setSelected(c: Context, p: PerfProfile) { try { prefs(c).edit().putInt("profile", p.ordinal).apply() } catch (e: Exception) { } }

    /** role: "send" or "receive". protoMax: the biggest block the other side accepts (P2p.CHUNK). */
    fun begin(ctx: Context, role: String, protoMax: Int): AtiSession = AtiSession(ctx.applicationContext, role, protoMax)
}

class AtiSession(private val ctx: Context, private val role: String, private val protoMax: Int) {
    private val sel = Ati.selected(ctx)
    private val lock = Any()
    private var dev: AtiDevice = AtiProbe.read(ctx)
    private var devAt = now()
    private var tier = 2
    @Volatile var plan: AtiPlan
        private set
    private val buckets = DoubleArray(8); private var nb = 0
    private var peak = 0.0
    private var good = 0; private var bad = 0
    private var startAt = now(); private var lastEval = startAt; private var lastChange = 0L
    private var lastBytes = 0L; private var lastBucketAt = startAt
    private var totalBytes = 0L
    private var waitRead = 0L; private var waitNet = 0L; private var waitDisk = 0L   // nanoseconds spent blocked, since the last check
    private var windowAt = startAt
    private var paceAt = 0L; private var paceBytes = 0L
    private var explanation = "Starting"
    /** the last picture published for the screen (also in Ati.latest) */
    @Volatile var stats: AtiStats? = null
        private set
    private var bottleneck = Bottleneck.UNKNOWN
    /** TCP connect time in ms (sender only); -1 = not measured */
    @Volatile var rttMs = -1L
    /** TCP connections carrying the current file */
    @Volatile var streams = 1
    private val gateLock = Any()

    init {
        tier = clampSafe(if (sel == PerfProfile.ADAPTIVE) startTier(dev) else manualTier(sel), dev)
        plan = makePlan(tier, dev)
        publish(0.0)
    }

    private fun now() = System.currentTimeMillis()

    private fun manualTier(p: PerfProfile) = when (p) { PerfProfile.EFFICIENCY -> 1; PerfProfile.TURBO -> 3; else -> 2 }

    private fun startTier(d: AtiDevice): Int = if (d.memPressure || d.saver || d.lowBattery || d.thermal >= 2) 1 else 2   // a transfer never starts at Turbo: it has to be earned by measured speed

    /** safety limits that even a manual choice cannot pass: memory pressure, serious heat */
    private fun clampSafe(t: Int, d: AtiDevice): Int {
        var r = t
        if (d.lowRamDevice) r = minOf(r, 2)
        if (d.thermal >= 3 || d.memPressure) r = 1
        else if (d.thermal == 2) r = minOf(r, 2)
        return r.coerceIn(1, 3)
    }

    private fun wanted(d: AtiDevice, measured: Double): Int {
        if (d.memPressure || d.saver || d.lowBattery || d.thermal >= 2) return 1
        var cap = 3
        if (d.lowRamDevice || d.cores < 4) cap = 2
        if (d.thermal == 1 || (d.battery in 0..39 && !d.charging)) cap = minOf(cap, 2)
        val up = if (cap >= 3 && d.cores >= 6 && measured >= 15e6) 3 else 2   // 15 MB/s measured on the wire, sustained over the check window
        return minOf(up, cap)
    }

    private fun makePlan(t: Int, d: AtiDevice): AtiPlan {
        val chunk = (when (t) { 1 -> 64 shl 10; 2 -> 128 shl 10; else -> 256 shl 10 }).coerceIn(Ati.MIN_CHUNK, maxOf(Ati.MIN_CHUNK, protoMax))
        var depth = when (t) { 1 -> 2; 2 -> 4; else -> 8 }
        val budget = when (t) { 1 -> 1L shl 20; 2 -> 2L shl 20; else -> 4L shl 20 }   // the most memory the block queue may hold
        while (depth > 2 && depth.toLong() * chunk > budget) depth--
        if (d.memPressure) depth = 2
        val io = when (t) { 1 -> 64 shl 10; 2 -> 128 shl 10; else -> 256 shl 10 }
        val cap = if (d.thermal == 3) (4L shl 20) else 0L   // severe heat: at most 4 MB/s (a safety limit, not a measurement)
        return AtiPlan(t, chunk, depth, io, cap, d.thermal >= 4)
    }

    /** The transfer itself begins now (after the other phone accepted): time spent waiting for a tap on the other phone must not count as a slow network. */
    fun start() {
        synchronized(lock) {
            val t = now(); startAt = t; lastEval = t; windowAt = t; lastBucketAt = t; lastBytes = 0L; totalBytes = 0L; nb = 0; peak = 0.0
            waitRead = 0; waitNet = 0; waitDisk = 0
        }
    }

    // ---------- measurements (called by the transfer loops) ----------
    /** time this thread was blocked waiting for the source storage (sender) */
    fun waitedRead(ns: Long) { synchronized(lock) { waitRead += ns } }
    /** time blocked in a network write (sender) or a network read (receiver) */
    fun waitedNet(ns: Long) { synchronized(lock) { waitNet += ns } }
    /** time the destination storage was busy writing (receiver) */
    fun waitedDisk(ns: Long) { synchronized(lock) { waitDisk += ns } }

    /** total bytes on the wire so far; call about every 250 ms. Re-checks the plan when it is time. */
    fun observe(wireBytes: Long) {
        synchronized(lock) {
            val t = now(); totalBytes = wireBytes
            if (t - devAt >= 3000) { dev = AtiProbe.read(ctx); devAt = t }
            if (t - lastBucketAt >= 1000) {
                val bps = (wireBytes - lastBytes) * 1000.0 / (t - lastBucketAt)
                buckets[nb % buckets.size] = bps; nb++
                if (bps > peak) peak = bps
                lastBytes = wireBytes; lastBucketAt = t
                publish(bps)
            }
            if (t - lastEval >= 5000) { evaluate(t); lastEval = t }
        }
    }

    private fun measured(): Double {   // median of the last buckets: one noisy second does not move it
        val n = minOf(nb, buckets.size); if (n < 3) return 0.0
        val a = DoubleArray(n) { buckets[(nb - 1 - it).mod(buckets.size)] }
        a.sort(); return a[n / 2]
    }

    private fun evaluate(t: Long) {
        val win = maxOf(1L, t - windowAt) * 1_000_000L
        val d = dev
        bottleneck = when {
            d.thermal >= 2 -> Bottleneck.HEAT
            d.memPressure -> Bottleneck.MEMORY
            role == "send" && waitRead * 100 / win >= 50 -> Bottleneck.SOURCE_STORAGE
            role != "send" && waitDisk * 100 / win >= 50 -> Bottleneck.DEST_STORAGE
            waitNet * 100 / win >= 50 -> Bottleneck.NETWORK
            else -> Bottleneck.UNKNOWN
        }
        waitRead = 0; waitNet = 0; waitDisk = 0; windowAt = t
        val safe = d.memPressure || d.thermal >= 2 || d.saver || d.lowBattery
        val want = if (sel == PerfProfile.ADAPTIVE) wanted(d, measured()) else clampSafe(manualTier(sel), d)
        var next = tier
        if (want < tier) { bad++; good = 0; if (safe || bad >= 2) next = tier - 1 }
        else if (want > tier) { good++; bad = 0; if (good >= 2 && t - lastChange >= 30_000) next = tier + 1 }
        else { good = 0; bad = 0 }
        if (next != tier) {
            if (next < tier) lastChange = t
            tier = next; good = 0; bad = 0
            plan = makePlan(tier, d)
        } else if (plan.maxBps != makePlan(tier, d).maxBps || plan.pauseForHeat != (d.thermal >= 4)) plan = makePlan(tier, d)
        publish(measured())
    }


    private fun explain(): String = when (bottleneck) {
        Bottleneck.HEAT -> "The phone is warm. Slowing down to protect it."
        Bottleneck.MEMORY -> "Reducing memory consumption."
        Bottleneck.SOURCE_STORAGE -> "Reading from storage is limiting transfer speed."
        Bottleneck.DEST_STORAGE -> "Writing to storage is limiting transfer speed."
        Bottleneck.NETWORK -> "The network is limiting transfer speed."
        Bottleneck.BATTERY -> "Saving battery."
        else -> if (tier == 1) "Using low memory and low power." else "Optimizing network usage."
    }

    private fun publish(speed: Double) {
        val el = maxOf(1L, now() - startAt)
        explanation = explain()
        val st = AtiStats(sel, tier, speed, totalBytes * 1000.0 / el, peak, bottleneck, explanation, streams, rttMs)
        stats = st; Ati.latest = st
    }

    /**
     * Called before every block. While the phone is critically hot it waits (and says why), at most 60 s per block so the other phone's 90 s read timeout never fires;
     * when the phone is severely hot it keeps the speed under the safety limit. Returns false when the transfer was stopped.
     */
    fun gate(bytes: Int, stopped: () -> Boolean, say: (String) -> Unit): Boolean {
        val p = plan
        if (p.pauseForHeat && dev.thermal >= 4) {
            say("The phone is very hot. Waiting for it to cool down…")
            var waited = 0
            while (!stopped() && waited < 60) {
                try { Thread.sleep(1000) } catch (e: InterruptedException) { }
                waited++
                val d = AtiProbe.read(ctx)
                synchronized(lock) { dev = d; devAt = now() }
                if (d.thermal < 4) break
            }
        }
        if (p.maxBps > 0) synchronized(gateLock) {   // one limit for all streams together
            val t = now()
            if (paceAt == 0L || t - paceAt > 2000) { paceAt = t; paceBytes = 0L }
            paceBytes += bytes
            val ahead = paceBytes * 1000 / p.maxBps - (t - paceAt)   // ms this block is ahead of the allowed speed
            if (ahead > 0) { try { Thread.sleep(minOf(ahead, 500L)) } catch (e: InterruptedException) { } }
        }
        return !stopped()
    }

    fun gate(bytes: Int, cancel: AtomicBoolean, say: (String) -> Unit): Boolean = gate(bytes, { cancel.get() }, say)

    val chunk: Int get() = plan.chunk
    val depth: Int get() = plan.depth
    val ioBuf: Int get() = plan.ioBuf
    fun end() { Ati.latest = null }
}

// ===== bounded block pipes (read-ahead on the sender, write-behind on the receiver) =====

/** one block of file data; len > 0 data, 0 = the file ended well, -1 = the file ended badly (only used for the end mark) */
class AtiBlock(@JvmField val data: ByteArray) { @JvmField var len = 0 }

/**
 * A bounded queue of blocks between two threads. At most MAX blocks ever exist (MAX x 256 KB = 2 MB), and at most plan.depth of them are in use at the same time:
 * when the queue is full the producer waits (back-pressure), so memory never grows. [abort] or [stopped] ends both sides.
 */
class BlockPipe(private val ati: AtiSession, private val size: Int, private val stopped: () -> Boolean) {
    private val free = ArrayBlockingQueue<AtiBlock>(MAX)
    private val full = ArrayBlockingQueue<AtiBlock>(MAX + 1)   // one place more for the end mark, so end() never waits
    private val out = AtomicInteger(0)                          // blocks taken by the producer and not given back yet
    private var made = 0
    @Volatile private var aborted = false

    /** an empty block, or null when the pipe was aborted or the transfer stopped */
    fun take(): AtiBlock? {
        while (!aborted && !stopped()) {
            if (out.get() < minOf(ati.depth, MAX)) {
                var b = free.poll()
                if (b == null && made < MAX) { made++; b = AtiBlock(ByteArray(size)) }
                if (b != null) { out.incrementAndGet(); return b }
            }
            try { Thread.sleep(2) } catch (e: InterruptedException) { }
        }
        return null
    }

    fun put(b: AtiBlock) { full.put(b) }
    fun end(len: Int) { val e = AtiBlock(ByteArray(0)); e.len = len; full.put(e) }

    /** the next full block (or the end mark), or null when the pipe was aborted or the transfer stopped */
    fun next(): AtiBlock? {
        while (!aborted && !stopped()) {
            val b = full.poll(100, TimeUnit.MILLISECONDS)
            if (b != null) return b
        }
        return null
    }

    /** gives a data block back (never the end mark) */
    fun release(b: AtiBlock) { out.decrementAndGet(); free.offer(b) }
    fun abort() { aborted = true }

    companion object { const val MAX = 8 }
}

/** Sender: a thread reads the next blocks of one file (and hashes them in order) while the sending thread encrypts and writes the earlier ones. */
class AtiReader(private val input: InputStream, private val size: Long, private val digest: MessageDigest, private val ati: AtiSession, stopped: () -> Boolean) {
    private val pipe = BlockPipe(ati, P2p.CHUNK, stopped)
    private val t = Thread { run() }.also { it.isDaemon = true; it.start() }

    private fun run() {
        var left = size
        try {
            while (left > 0) {
                val b = pipe.take() ?: return   // aborted: nobody waits for an end mark
                val want = minOf(ati.chunk.toLong(), left).toInt()
                val t0 = System.nanoTime()
                val n = try { input.read(b.data, 0, want) } catch (e: IOException) { -1 }
                ati.waitedRead(System.nanoTime() - t0)
                if (n < 0) { pipe.release(b); pipe.end(-1); return }
                if (n == 0) { pipe.release(b); continue }
                digest.update(b.data, 0, n); b.len = n; left -= n
                pipe.put(b)
            }
            pipe.end(0)
        } catch (e: Throwable) { try { pipe.end(-1) } catch (x: Throwable) { } }
    }

    fun next(): AtiBlock? = pipe.next()
    fun release(b: AtiBlock) = pipe.release(b)
    /** stops the thread; call before the input is closed */
    fun abort() { pipe.abort(); try { t.join(2000) } catch (e: InterruptedException) { } }
}

/** Receiver: the receiving thread hands full blocks over and goes on reading from the network while this thread writes them to storage, in order. */
class AtiWriter(private val out: OutputStream, private val ati: AtiSession, stopped: () -> Boolean) {
    private val pipe = BlockPipe(ati, P2p.CHUNK, stopped)
    @Volatile var error: Exception? = null
    private var handed = 0L
    @Volatile private var written = 0L
    private val t = Thread { run() }.also { it.isDaemon = true; it.start() }

    private fun run() {
        try {
            while (true) {
                val b = pipe.next() ?: break
                if (b.len <= 0) break
                if (error == null) {
                    val t0 = System.nanoTime()
                    try { out.write(b.data, 0, b.len); written += b.len } catch (e: Exception) { error = e }
                    ati.waitedDisk(System.nanoTime() - t0)
                }
                pipe.release(b)
            }
        } catch (e: Throwable) { if (error == null) error = IOException(e.message) }
    }

    /** an empty block to read the next data into (waits while the queue is full) */
    fun take(): AtiBlock? = pipe.take()
    fun put(b: AtiBlock, n: Int) { b.len = n; handed += n; pipe.put(b) }
    /** waits until everything handed over is written; when the transfer was stopped first and blocks were left out, [error] says so (the file must not count as complete) */
    fun finish() {
        pipe.end(0); try { t.join() } catch (e: InterruptedException) { }
        if (error == null && written != handed) error = IOException("Stopped before everything was written.")
    }
    fun abort() { pipe.abort(); try { t.join(2000) } catch (e: InterruptedException) { } }
}

/** times every write that reaches the network (so the time is the network, not the encryption) */
class TimedOut(private val o: OutputStream, private val ati: AtiSession) : OutputStream() {
    override fun write(b: Int) { val t = System.nanoTime(); o.write(b); ati.waitedNet(System.nanoTime() - t) }
    override fun write(b: ByteArray, off: Int, len: Int) { val t = System.nanoTime(); o.write(b, off, len); ati.waitedNet(System.nanoTime() - t) }
    override fun flush() { val t = System.nanoTime(); o.flush(); ati.waitedNet(System.nanoTime() - t) }
    override fun close() { o.close() }
}

/** times every read from the network (the time the thread waits for the other phone) */
class TimedIn(private val i: InputStream, private val ati: AtiSession) : InputStream() {
    override fun read(): Int { val t = System.nanoTime(); val r = i.read(); ati.waitedNet(System.nanoTime() - t); return r }
    override fun read(b: ByteArray, off: Int, len: Int): Int { val t = System.nanoTime(); val r = i.read(b, off, len); ati.waitedNet(System.nanoTime() - t); return r }
    override fun available(): Int = i.available()
    override fun close() { i.close() }
}
