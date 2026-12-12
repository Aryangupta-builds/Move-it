package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.PorterDuff
import android.graphics.PorterDuffColorFilter
import android.graphics.RadialGradient
import android.graphics.Shader
import android.os.SystemClock
import android.view.View
import kotlin.math.hypot
import kotlin.math.pow

/**
 * Full-screen transfer animation, no box: a soft glow and slow rings spread from the middle of the screen over the whole window.
 * The status text and the buttons sit on top of it (they are drawn by the normal screen). Colour follows [mode]
 * (AuroraView.IDLE blue / OK green / BAD red). While [flow] is true (files are moving) the rings travel faster.
 * With the phone's "remove animations" setting on, it draws one still picture and never invalidates itself.
 */
class ImmersiveView(c: Context) : View(c) {
    var mode = AuroraView.IDLE
        set(v) { field = v; invalidate() }
    var flow = false
    var focusY = 0.42f   // where the rings start, as a fraction of the screen height

    var startDp = 56f   // radius at which a ring appears

    private val reduced = reducedMotion(c)
    private val targets = intArrayOf(0xFF3E91FF.toInt(), 0xFF10B981.toInt(), 0xFFEF4444.toInt())
    private var cur = targets[0]
    private val glow = Paint(Paint.ANTI_ALIAS_FLAG)
    private val ring = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
    private var unit: RadialGradient? = null
    private var filter: PorterDuffColorFilter? = null
    private var filterCol = 0
    private var last = 0L
    private var clock = 0f

    private fun lerp(a: Int, b: Int, k: Float): Int = Color.rgb(
        (Color.red(a) + (Color.red(b) - Color.red(a)) * k).toInt(),
        (Color.green(a) + (Color.green(b) - Color.green(a)) * k).toInt(),
        (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * k).toInt())

    override fun onDraw(g: Canvas) {
        val w = width.toFloat(); val h = height.toFloat(); val d = resources.displayMetrics.density
        val now = SystemClock.uptimeMillis()
        val dt = if (last == 0L) 0.016f else minOf((now - last) / 1000f, 0.05f)
        last = now
        if (!reduced) clock += dt * (if (flow) 1f else 0.45f)

        // the colour glides to the colour of the current mode
        val t = targets[mode]
        var moving = false
        if (cur != t) {
            cur = lerp(cur, t, if (reduced) 1f else 0.07f)
            val diff = Math.abs(Color.red(cur) - Color.red(t)) + Math.abs(Color.green(cur) - Color.green(t)) + Math.abs(Color.blue(cur) - Color.blue(t))
            if (diff < 24) cur = t else moving = true
        }

        val cx = w / 2f; val cy = h * focusY
        val maxR = hypot(w, h) * 0.62f

        // glow: white centre that fades to nothing, tinted with the colour (cheaper than a new gradient on every colour step)
        val u = unit ?: RadialGradient(0f, 0f, 1000f, intArrayOf(Color.WHITE, 0x00FFFFFF), floatArrayOf(0f, 1f), Shader.TileMode.CLAMP).also { unit = it }
        if (filter == null || filterCol != cur) { filter = PorterDuffColorFilter(cur, PorterDuff.Mode.SRC_IN); filterCol = cur }
        glow.shader = u; glow.colorFilter = filter
        val breathe = if (reduced) 0f else (kotlin.math.sin(clock * 1.4f) * 0.04f)
        glow.alpha = ((0.30f + breathe) * 255).toInt().coerceIn(0, 255)
        g.save(); g.translate(cx, cy); g.scale(maxR * 0.9f / 1000f, maxR * 0.9f / 1000f); g.drawCircle(0f, 0f, 1000f, glow); g.restore()
        glow.shader = null; glow.colorFilter = null

        // rings: each one starts small, grows to the screen edge and fades out; five of them, evenly spread in time
        val start = startDp * d
        ring.color = cur
        val n = 5
        for (i in 0 until n) {
            val ph = if (reduced) (i + 1f) / (n + 1f) else ((clock * 0.2f + i.toFloat() / n) % 1f)
            val r = start + ph * (maxR - start)
            val a = (1f - ph).pow(2f) * (if (reduced) 0.20f else 0.34f)
            ring.alpha = (a * 255).toInt().coerceIn(0, 255)
            ring.strokeWidth = (1f + 2.5f * (1f - ph)) * d
            g.drawCircle(cx, cy, r, ring)
        }
        if (isShown && !reduced) postInvalidateOnAnimation() else if (isShown && moving) postInvalidateOnAnimation()
    }
}
