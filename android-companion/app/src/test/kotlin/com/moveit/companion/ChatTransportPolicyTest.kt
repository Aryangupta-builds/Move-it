package com.moveit.companion

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File

/**
 * JVM tests of the pure chat transport policy. They mirror the Windows checks in src/App/SelfTestTransport.cs (same cases, same numbers, same words).
 * Only synthetic values: no real addresses, no devices.
 */
class ChatTransportPolicyTest {
    private val P = ChatTransportPolicy
    private fun res(mode: ChatLinkMode, armed: Boolean = true, allowed: Boolean = true, locked: Boolean = false) = P.resolve(mode, armed, allowed, locked)

    // ---- resolve ----
    @Test fun resolve_global_only_when_armed_allowed_unlocked_and_not_local_mode() {
        for (mode in ChatLinkMode.values()) for (armed in listOf(false, true)) for (allowed in listOf(false, true)) for (locked in listOf(false, true)) {
            val r = P.resolve(mode, armed, allowed, locked)
            val globalOk = armed && allowed && !locked
            assertTrue("local is always allowed", r.allowLocal)
            assertEquals(mode != ChatLinkMode.Local && globalOk, r.allowGlobal)
            assertEquals(mode == ChatLinkMode.Global && globalOk, r.globalFirst)
        }
    }

    @Test fun resolve_auto_never_arms_global_by_itself() {
        val r = res(ChatLinkMode.Auto, armed = false)
        assertFalse(r.allowGlobal); assertTrue(r.allowLocal)
    }

    @Test fun resolve_reasons() {
        assertEquals("Locked: Global stays off.", res(ChatLinkMode.Global, locked = true).reason)
        assertEquals("Global is off.", res(ChatLinkMode.Global, armed = false).reason)
        assertEquals("This device is not allowed for Global.", res(ChatLinkMode.Global, allowed = false).reason)
    }

    // ---- plan (Any) ----
    @Test fun plan_auto_local_first_with_head_start_and_timeouts() {
        val p = P.plan(res(ChatLinkMode.Auto), true, true, true)
        assertEquals(listOf(ChatTransportKind.Local, ChatTransportKind.Remote, ChatTransportKind.Relay), p.map { it.kind })
        assertEquals(listOf(0, 300, 550), p.map { it.startDelayMs })
        assertEquals(listOf(1500, 4000, 8000), p.map { it.timeoutMs })
        assertTrue(p.all { it.startDelayMs + it.timeoutMs <= ChatTransportPolicy.CONNECT_CAP_MS })
    }

    @Test fun plan_global_off_has_no_internet_attempt() {
        val p = P.plan(res(ChatLinkMode.Auto, armed = false), true, true, true)
        assertEquals(listOf(ChatTransportKind.Local), p.map { it.kind })
    }

    @Test fun plan_global_mode_internet_first_local_as_safety_net() {
        val p = P.plan(res(ChatLinkMode.Global), true, true, true)
        assertEquals(ChatTransportKind.Remote, p.first().kind); assertEquals(ChatTransportKind.Local, p.last().kind)
    }

    @Test fun plan_last_winner_starts_first_and_local_mode_has_no_fallback() {
        val p = P.plan(res(ChatLinkMode.Auto), true, true, true, ChatTransportKind.Relay)
        assertEquals(ChatTransportKind.Relay, p.first().kind); assertEquals(0, p.first().startDelayMs)
        assertEquals(0, P.plan(res(ChatLinkMode.Local), false, true, true).size)
    }

    @Test fun plan_any_keeps_the_old_order_which_is_why_a_swap_needs_a_goal() {
        val p = P.plan(res(ChatLinkMode.Global), true, true, true, ChatTransportKind.Local)
        assertEquals(ChatTransportKind.Local, p.first().kind)
    }

    // ---- planForGoal ----
    @Test fun goal_any_is_exactly_plan() {
        val r = res(ChatLinkMode.Auto)
        assertEquals(P.plan(r, true, true, true, ChatTransportKind.Relay), P.planForGoal(ChatConnectGoal.Any, r, true, true, true, ChatTransportKind.Relay))
    }

    @Test fun goal_global_only_never_local_and_remote_first_with_or_without_local_as_last_used() {
        for (last in listOf(ChatTransportKind.Local, ChatTransportKind.None)) {
            val p = P.planForGoal(ChatConnectGoal.GlobalOnly, res(ChatLinkMode.Global), true, true, true, last)
            assertTrue(p.none { it.kind == ChatTransportKind.Local })
            assertEquals(ChatTransportKind.Remote, p[0].kind); assertEquals(0, p[0].startDelayMs)
            assertEquals(ChatTransportKind.Relay, p[1].kind)
        }
    }

    @Test fun goal_global_only_relay_leads_only_when_it_won_last_time() {
        val p = P.planForGoal(ChatConnectGoal.GlobalOnly, res(ChatLinkMode.Global), true, true, true, ChatTransportKind.Relay)
        assertEquals(listOf(ChatTransportKind.Relay, ChatTransportKind.Remote), p.map { it.kind }); assertEquals(0, p[0].startDelayMs)
    }

    @Test fun goal_global_only_not_allowed_or_no_candidate_is_an_empty_plan() {
        val off = res(ChatLinkMode.Global, armed = false)
        assertTrue(P.planForGoal(ChatConnectGoal.GlobalOnly, off, true, false, false).isEmpty())
        assertTrue(P.planForGoal(ChatConnectGoal.GlobalOnly, off, true, true, true, ChatTransportKind.Remote).isEmpty())
        assertTrue(P.planForGoal(ChatConnectGoal.GlobalOnly, res(ChatLinkMode.Global, allowed = false), true, true, true).isEmpty())
        assertTrue(P.planForGoal(ChatConnectGoal.GlobalOnly, res(ChatLinkMode.Global), true, false, false, ChatTransportKind.Local).isEmpty())
    }

    @Test fun goal_local_only_is_only_local_even_when_global_is_armed() {
        for (r in listOf(res(ChatLinkMode.Global), res(ChatLinkMode.Auto), res(ChatLinkMode.Global, armed = false))) for (last in listOf(ChatTransportKind.None, ChatTransportKind.Remote, ChatTransportKind.Relay)) {
            val p = P.planForGoal(ChatConnectGoal.LocalOnly, r, true, true, true, last)
            assertEquals(listOf(ChatTransportKind.Local), p.map { it.kind }); assertEquals(0, p[0].startDelayMs); assertEquals(1500, p[0].timeoutMs)
        }
        assertTrue(P.planForGoal(ChatConnectGoal.LocalOnly, res(ChatLinkMode.Global), false, true, true).isEmpty())
    }

    // ---- race ----
    @Test fun pickWinner_earliest_authenticated_and_ties_go_to_local() {
        val w = P.pickWinner(listOf(ChatRaceResult(ChatTransportKind.Remote, 900, true), ChatRaceResult(ChatTransportKind.Local, 1200, true), ChatRaceResult(ChatTransportKind.Relay, 400, false)))
        assertEquals(ChatTransportKind.Remote, w?.kind)
        assertEquals(ChatTransportKind.Local, P.pickWinner(listOf(ChatRaceResult(ChatTransportKind.Relay, 500, true), ChatRaceResult(ChatTransportKind.Local, 500, true)))?.kind)
        assertEquals(ChatTransportKind.Remote, P.pickWinner(listOf(ChatRaceResult(ChatTransportKind.Relay, 500, true), ChatRaceResult(ChatTransportKind.Remote, 500, true)))?.kind)
        assertNull(P.pickWinner(listOf(ChatRaceResult(ChatTransportKind.Local, 1, false))))
    }

    @Test fun return_to_local_rules() {
        assertTrue(P.shouldReturnToLocal(ChatLinkMode.Auto, ChatTransportKind.Relay, true))
        assertFalse(P.shouldReturnToLocal(ChatLinkMode.Global, ChatTransportKind.Relay, true))
        assertEquals(ChatLinkMode.Local, P.swapTarget(ChatLinkMode.Auto, ChatTransportKind.Remote))
        assertEquals(ChatLinkMode.Global, P.swapTarget(ChatLinkMode.Auto, ChatTransportKind.Local))
    }

    // ---- reconnect delay bounds ----
    @Test fun reconnect_schedule_open_and_closed() {
        assertEquals(listOf(1000, 2000, 4000, 8000, 15_000, 30_000, 30_000, 30_000), listOf(1, 2, 3, 4, 5, 6, 7, 20).map { P.reconnectDelayMs(it, true, 0.5) })
        assertEquals(listOf(15_000, 30_000, 60_000, 300_000), listOf(1, 2, 3, 8).map { P.reconnectDelayMs(it, false, 0.5) })
    }

    @Test fun reconnect_jitter_is_ten_percent_and_clamped() {
        assertEquals(900, P.reconnectDelayMs(1, true, 0.0)); assertEquals(1100, P.reconnectDelayMs(1, true, 1.0))
        assertEquals(900, P.reconnectDelayMs(1, true, -5.0)); assertEquals(1100, P.reconnectDelayMs(1, true, 7.0))
        for (f in 0..30) for (open in listOf(true, false)) { val d = P.reconnectDelayMs(f, open, 0.5); assertTrue(d in 900..330_000) }
    }

    // ---- arm / expire / revoke ----
    @Test fun arm_countdown_expiry_revoke_renew() {
        val now = 1_000_000L
        val a = P.arm(now, 60)
        assertTrue(P.isArmed(a, now)); assertEquals(60, P.minutesLeft(a, now))
        assertEquals("Global on · 58 min left", P.countdownText(a, now + 2 * 60_000))
        assertEquals("Global on · 2 h left", P.countdownText(P.arm(now, 120), now))
        assertEquals("Global off", P.countdownText(P.revoke(), now))
        assertFalse(P.isArmed(a, now + 60 * 60_000))
        assertEquals(P.revoke(), P.expire(a, now + 61 * 60_000))
        assertEquals(a, P.expire(a, now + 1))
        assertTrue(P.REVOKE_FORGETS_PEERS); assertFalse(P.EXPIRY_FORGETS_PEERS)
        assertTrue(P.isArmed(P.renew(now + 61 * 60_000, 60), now + 62 * 60_000))
        assertEquals(60, ChatTransportPolicy.DEFAULT_ARM_MINUTES)
    }

    // ---- notes and wording ----
    @Test fun changeNote_only_for_local_global_changes() {
        assertNull(P.changeNote(ChatTransportKind.None, ChatTransportKind.Local))
        assertNull(P.changeNote(ChatTransportKind.Local, ChatTransportKind.None))
        assertNull(P.changeNote(ChatTransportKind.Local, ChatTransportKind.Local))
        assertNull(P.changeNote(ChatTransportKind.Remote, ChatTransportKind.Relay))
        assertEquals("Switched to Global", P.changeNote(ChatTransportKind.Local, ChatTransportKind.Remote))
        assertEquals("Switched to Local", P.changeNote(ChatTransportKind.Relay, ChatTransportKind.Local))
    }

    // the exact strings of ChatTransportPolicy.cs
    private val wording = listOf(
        P.statusText(true, false, ChatTransportKind.Local, "Wi-Fi", false) to "Local · Wi-Fi",
        P.statusText(true, false, ChatTransportKind.Local, "", false) to "Local · network",
        P.statusText(true, false, ChatTransportKind.Remote, "", false) to "Global · direct",
        P.statusText(true, false, ChatTransportKind.Remote, "", true) to "Global · via relay",
        P.statusText(true, false, ChatTransportKind.Relay, "", false) to "Global · via relay",
        P.statusText(false, true, ChatTransportKind.None, "", false) to "Connecting...",
        P.statusText(false, false, ChatTransportKind.None, "", false) to "Offline",
        P.switchText(ChatTransportKind.Local) to "Switching to Local...",
        P.switchText(ChatTransportKind.Remote) to "Switching to Global...",
        P.switchedNote(ChatTransportKind.Local) to "Switched to Local",
        P.switchedNote(ChatTransportKind.Remote) to "Switched to Global",
        P.queuedReason(true, true, true, true) to "Locked: Global stays off.",
        P.queuedReason(false, true, false, true) to "Global is off. Messages wait.",
        P.queuedReason(true, false, false, true) to "This device is not allowed for Global.",
        P.queuedReason(true, true, false, false) to "No address or relay is saved for this device.",
        P.queuedReason(true, true, false, true) to "Waiting for the device.",
        ChatTransportPolicy.FILES_OFF_NOTE to "Files over Global are off. Turn them on to send files."
    )

    @Test fun wording_matches_the_expected_strings() { for ((got, want) in wording) assertEquals(want, got) }

    @Test fun wording_parity_with_the_windows_source() {
        val cs = listOf("../../src/Chat/ChatTransportPolicy.cs", "../src/Chat/ChatTransportPolicy.cs", "src/Chat/ChatTransportPolicy.cs").map { File(it) }.firstOrNull { it.exists() }
        assumeTrue("Windows source not next to the Android project", cs != null)
        val text = cs!!.readText()
        assertNotNull(text)
        // "Local · Wi-Fi" and "Local · network" are built at run time ("Local · " + link), so only their literal parts exist in the .cs source
        val composed = setOf("Local · Wi-Fi", "Local · network")
        assertTrue("missing in ChatTransportPolicy.cs: Local · ", text.contains("Local · "))
        assertTrue("missing in ChatTransportPolicy.cs: network", text.contains("network"))
        for ((_, want) in wording) if (want !in composed) assertTrue("missing in ChatTransportPolicy.cs: $want", text.contains(want))
        for (m in listOf("Local only.", "Global.", "Local first, Global as a fallback.", "Local only: Global is off.")) assertTrue(text.contains(m))
        // the same numbers
        for (n in listOf("1500", "4000", "8000", "10_000", "300", "250", "12_000", "30_000", "60")) assertTrue("number $n", text.contains(n))
    }
}
