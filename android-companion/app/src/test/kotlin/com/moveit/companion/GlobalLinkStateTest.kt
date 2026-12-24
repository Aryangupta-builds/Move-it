package com.moveit.companion

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** JVM tests of the Web Chat internet link state (1 starting, 2 ready, 3 failed) and its retry back-off. No network, no Android. */
class GlobalLinkStateTest {
    private var clock = 1_000L
    private fun machine() = GlobalLinkState { clock }

    @Test fun starts_off_and_begin_moves_to_starting() {
        val g = machine()
        assertEquals(GlobalLinkState.OFF, g.state); assertFalse(g.wanted)
        assertTrue(g.begin())
        assertEquals(GlobalLinkState.STARTING, g.state); assertTrue(g.wanted)
    }

    @Test fun a_second_tap_while_starting_or_ready_changes_nothing() {
        val g = machine(); g.begin()
        assertFalse(g.begin())
        g.onResult("https://example.test", null)
        assertFalse(g.begin()); assertEquals(GlobalLinkState.READY, g.state)
    }

    @Test fun an_address_means_ready_and_clears_the_failures() {
        val g = machine(); g.begin(); g.onResult(null, "no internet"); g.begin(); g.onResult("https://example.test", null)
        assertEquals(GlobalLinkState.READY, g.state); assertEquals(0, g.failures); assertNull(g.note)
    }

    @Test fun a_failure_keeps_the_plain_reason() {
        val g = machine(); g.begin(); g.onResult(null, "timeout")
        assertEquals(GlobalLinkState.FAILED, g.state); assertEquals("timeout", g.note); assertTrue(g.wanted)
    }

    @Test fun the_wait_after_failures_is_5_10_20_40_then_60_seconds() {
        assertEquals(listOf(5_000L, 10_000L, 20_000L, 40_000L, 60_000L, 60_000L), (1..6).map { GlobalLinkState.backoffMs(it) })
        val g = machine()
        for ((i, wait) in listOf(5_000L, 10_000L, 20_000L, 40_000L, 60_000L, 60_000L).withIndex()) {
            g.begin(); g.onResult(null, "x")
            assertEquals(i + 1, g.failures); assertEquals(clock + wait, g.retryAt)
        }
    }

    @Test fun it_tries_again_only_after_the_wait() {
        val g = machine(); g.begin(); g.onResult(null, "x")
        assertFalse(g.retryDue())
        clock += 4_999; assertFalse(g.retryDue())
        clock += 1; assertTrue(g.retryDue())
    }

    @Test fun retry_now_skips_the_wait() {
        val g = machine(); g.begin(); g.onResult(null, "x")
        g.retryNow(); assertTrue(g.retryDue())
        assertTrue(g.begin()); assertEquals(GlobalLinkState.STARTING, g.state)
    }

    @Test fun retry_now_does_nothing_unless_failed() {
        val g = machine(); g.begin(); g.retryNow(); assertFalse(g.retryDue())
    }

    @Test fun reset_forgets_everything() {
        val g = machine(); g.begin(); g.onResult(null, "x"); g.reset()
        assertEquals(GlobalLinkState.OFF, g.state); assertFalse(g.wanted); assertEquals(0, g.failures); assertNull(g.note); assertFalse(g.retryDue())
    }
}
