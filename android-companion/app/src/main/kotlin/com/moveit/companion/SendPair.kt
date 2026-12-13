package com.moveit.companion

import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Phase B4: the pairing screen of SEND > Windows laptop. It replaces the old "Waiting for ..." status line with real steps:
 *  0 contacting the laptop (the wake message), 1 waiting for Allow on the laptop, 2 connecting with the code the laptop hands over.
 * A step only moves when MainActivity.autoPair really reached it. Nothing is faked: the laptop gives no check code in this path, so none is shown.
 * Problems (not allowed, no answer, wrong code, connection failed) get their own message with Try again / Enter the code / Back to devices.
 * The pairing itself (wake, Allow / Deny, code, encryption, acceptance) is the existing one.
 */
class SendPairUi(private val a: MainActivity, private val host: LinearLayout, private val name: String,
                 private val onDevices: () -> Unit, private val onRetry: () -> Unit, private val onCode: () -> Unit) {

    private var root: LinearLayout? = null
    private var stepsBox: LinearLayout? = null
    private var headV: TextView? = null
    private var msgV: TextView? = null
    private var btnBox: LinearLayout? = null
    private var cur = 0
    private var failed = false

    private val labels = listOf("Reaching $name", "Waiting for $name to allow this ${a.deviceWord}", "Connecting")

    fun alive(): Boolean { val r = root ?: return false; return current === this && r.isAttachedToWindow && r.isShown }

    fun build() {
        current = this
        val r = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        host.addView(r, LinearLayout.LayoutParams(-1, -2))
        root = r
        val head = a.label("Connecting to $name", 26f, Theme.ink, true).apply { gravity = Gravity.CENTER }
        headV = head
        r.addView(head, a.lp(top = 8))
        val n = SendSelection.items.size
        r.addView(a.label((if (n == 1) "1 file" else "$n files") + "  •  " + a.fmtBytes(SendSelection.totalBytes()) + " will be sent after you connect", 14f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 4, bottom = 20))
        val card = a.section()
        val sb = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        stepsBox = sb
        card.addView(sb)
        val mv = a.label("", 14f, Theme.grey)
        msgV = mv
        card.addView(mv, a.lp(top = 16))
        r.addView(card, a.lp(bottom = 4))
        val bb = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        btnBox = bb
        r.addView(bb)
        step(0)
    }

    /** called by MainActivity.autoPair when it really reaches a step */
    fun step(i: Int) {
        if (failed) return
        cur = i
        draw()
        msgV?.text = when (i) {
            0 -> "Contacting $name…"
            1 -> "Press Allow on $name. It is asking to let this ${a.deviceWord} send files."
            else -> "Allowed. Connecting…"
        }
        msgV?.setTextColor(Theme.grey)
        btnBox?.let { b ->
            b.removeAllViews()
            b.addView(a.ghostButton("Cancel") { onDevices() })
        }
    }

    /** something went wrong at the current step */
    fun fail(title: String, text: String, canCode: Boolean) {
        failed = true
        draw()
        headV?.text = title
        msgV?.text = text; msgV?.setTextColor(Theme.warn)
        btnBox?.let { b ->
            b.removeAllViews()
            b.addView(a.primaryButton("Try again") { onRetry() })
            if (canCode) b.addView(a.ghostButton("Enter the code instead") { onCode() })
            b.addView(a.ghostButton("Back to devices") { onDevices() })
        }
    }

    private fun draw() {
        val sb = stepsBox ?: return
        sb.removeAllViews()
        for ((i, l) in labels.withIndex()) {
            // 0 waiting, 1 now, 2 done, 3 problem
            val st = when { failed && i == cur -> 3; i < cur -> 2; i == cur -> 1; else -> 0 }
            val colour = when (st) { 2 -> Theme.ok; 1 -> Theme.acc; 3 -> Theme.err; else -> Theme.stepOff }
            val dot = FrameLayout(a).apply { background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(colour) } }
            val glyph = when (st) { 2 -> "check"; 3 -> "close"; 1 -> "right"; else -> "" }
            if (glyph.isNotEmpty()) dot.addView(GlyphIcon(a, glyph).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(a.dp(14), a.dp(14), Gravity.CENTER))
            val row = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
            row.addView(dot, LinearLayout.LayoutParams(a.dp(26), a.dp(26)).also { it.marginEnd = a.dp(14) })
            row.addView(a.label(l, 15f, if (st == 0) Theme.grey else Theme.ink, st == 1 || st == 3), LinearLayout.LayoutParams(0, -2, 1f))
            sb.addView(row, a.lp(top = if (i == 0) 0 else 14))
        }
    }

    companion object {
        /** the pairing screen on show (null when none): late results of an old pairing are ignored when it is not this one */
        @Volatile var current: SendPairUi? = null
    }
}
