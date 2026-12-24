package com.moveit.companion

/**
 * The state of the Web Chat internet link, kept apart from Android so a plain JVM test can run it (GlobalLinkStateTest).
 * 0 off, 1 starting, 2 ready, 3 failed. After a failure it tries again by itself after 5, 10, 20, 40, then every 60 seconds;
 * the Retry button skips the wait.
 */
internal class GlobalLinkState(private val now: () -> Long = { System.currentTimeMillis() }) {
    companion object {
        const val OFF = 0
        const val STARTING = 1
        const val READY = 2
        const val FAILED = 3

        /** the wait before try number [failures] + 1: 5, 10, 20, 40, 60, 60... seconds */
        fun backoffMs(failures: Int): Long = minOf(60_000L, 5_000L shl minOf(maxOf(failures, 1) - 1, 4))
    }

    @Volatile var wanted = false; private set
    @Volatile var state = OFF; private set
    @Volatile var note: String? = null; private set
    @Volatile var failures = 0; private set
    @Volatile var retryAt = 0L; private set

    /** false = it is already starting or ready: a second tap must not kill the tunnel that is being made */
    fun begin(): Boolean {
        if (wanted && (state == STARTING || state == READY)) return false
        wanted = true; state = STARTING; note = null
        return true
    }

    /** the tunnel answered: an address (ready) or a plain reason (failed) */
    fun onResult(url: String?, reason: String?) {
        note = reason
        if (url != null) { state = READY; failures = 0 }
        else { state = FAILED; failures++; retryAt = now() + backoffMs(failures) }
    }

    /** true once the wait after a failure is over */
    fun retryDue(): Boolean = wanted && state == FAILED && now() >= retryAt

    /** the Retry button: the wait is skipped (the caller then starts again) */
    fun retryNow() { if (wanted && state == FAILED) retryAt = 0L }

    fun reset() { wanted = false; state = OFF; note = null; failures = 0; retryAt = 0L }
}
