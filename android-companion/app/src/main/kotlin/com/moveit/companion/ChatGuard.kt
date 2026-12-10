package com.moveit.companion

/**
 * Local Chat, protection of the chat port against one device on the SAME network (Phase 10B). Same rules as ChatGuard.cs. The chat port has only a few shared places for connections that have
 * not finished their handshake (each held up to 10 seconds). For connections from the private ranges:
 *   - one address may hold at most 3 unfinished handshakes at once, so the shared places can never be used up by one address
 *   - an address whose handshakes FAILED 10 times within 5 minutes is not answered for the next 2 minutes (it counts only when it spoke and was not a paired device or not authentic)
 * Connections from outside the private ranges have their own, stricter rules (ChatRemote.sourceOk / failed). Nothing here weakens a check: it only closes connections earlier.
 * Limit: a device that really is on the network can still make the chat slower to reach for a short time, and an address can be faked inside the same network segment.
 */
internal object ChatGuard {
    const val MAX_OPEN_PER_ADDRESS = 3
    private const val FAIL_LIMIT = 10
    private const val FAIL_WINDOW_MS = 5 * 60_000L
    private const val BLOCK_MS = 2 * 60_000L
    private val gate = Any()
    private val open = HashMap<String, Int>()
    private class Fail(val start: Long, val fails: Int, val blockedUntil: Long)
    private val fails = HashMap<String, Fail>()

    private fun key(a: String) = a.substringBefore('%')   // an IPv6 address may carry a scope ("fe80::1%wlan0")

    /** true when this address may start another handshake right now; then [leave] must be called when it ends */
    fun enter(addr: String): Boolean {
        val k = key(addr); val now = System.currentTimeMillis()
        synchronized(gate) {
            val f = fails[k]
            if (f != null && f.blockedUntil > now) return false
            val n = open[k] ?: 0
            if (n >= MAX_OPEN_PER_ADDRESS || open.size > 1000) return false
            open[k] = n + 1
            return true
        }
    }

    fun leave(addr: String) {
        val k = key(addr)
        synchronized(gate) {
            val n = open[k] ?: return
            if (n <= 1) open.remove(k) else open[k] = n - 1
        }
    }

    /** a handshake from this private address failed after it spoke */
    fun failed(addr: String) {
        val k = key(addr); val now = System.currentTimeMillis()
        synchronized(gate) {
            if (fails.size > 500) fails.entries.removeAll { it.value.blockedUntil <= now && now - it.value.start > FAIL_WINDOW_MS }
            val old = fails[k]
            val has = old != null && now - old.start <= FAIL_WINDOW_MS
            val n = (if (has) old!!.fails else 0) + 1
            fails[k] = Fail(if (has) old!!.start else now, n, if (n >= FAIL_LIMIT) now + BLOCK_MS else 0L)
        }
    }

    /** a handshake from this address worked: its failures are forgotten */
    fun succeeded(addr: String) { synchronized(gate) { fails.remove(key(addr)) } }
}
