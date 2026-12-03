package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.os.SystemClock
import android.view.View
import kotlin.math.PI
import kotlin.math.sin

/**
 * The big device logos of the Windows "Send to which device?" cards, drawn in code (no image files):
 * "windows" = four panes that pulse one after the other, "android" = the robot with wiggling antennas and blinking eyes
 * (same keyframes as LogoAnim.cs, 4 s per round), "link" = two chain links, "usb" = a USB-C plug on a cable.
 * Animations stop with "remove animations" and while the view is not on screen.
 */
class BigLogoView(c: Context, private val kind: String) : View(c) {
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val reduced = reducedMotion(c)
    private val loop = 4f

    // linear keyframes with a sine ease between them (LogoAnim.Keys)
    private fun key(t: Float, vararg f: Pair<Float, Float>): Float {
        if (t <= f.first().first) return f.first().second
        for (i in 1 until f.size) {
            if (t <= f[i].first) {
                val (t0, v0) = f[i - 1]; val (t1, v1) = f[i]
                val k = ((t - t0) / (t1 - t0)).coerceIn(0f, 1f)
                val e = 0.5f - 0.5f * kotlin.math.cos(PI * k).toFloat()
                return v0 + (v1 - v0) * e
            }
        }
        return f.last().second
    }

    override fun onDraw(g: Canvas) {
        val side = minOf(width, height).toFloat()
        if (side <= 0f) return
        val t = if (reduced) 0f else (SystemClock.uptimeMillis() % (loop * 1000).toLong()) / 1000f
        g.save()
        g.translate((width - side) / 2f, (height - side) / 2f)
        g.scale(side / 100f, side / 100f)
        when (kind) {
            "windows" -> windows(g, t)
            "android" -> android(g, t)
            "link" -> link(g)
            else -> usb(g)
        }
        g.restore()
        if (!reduced && (kind == "windows" || kind == "android") && isShown) postInvalidateDelayed(33L)
    }

    private fun windows(g: Canvas, t: Float) {
        val s = 100f / 88f
        val xs = floatArrayOf(4f, 46f, 4f, 46f); val ys = floatArrayOf(4f, 4f, 46f, 46f)
        for (i in 0..3) {
            val b = 0.3f + i * 0.25f
            val sc = key(t, 0f to 1f, b to 1f, (b + 0.3f) to 0.84f, (b + 0.7f) to 1f, loop to 1f)
            val op = key(t, 0f to 1f, b to 1f, (b + 0.3f) to 0.6f, (b + 0.7f) to 1f, loop to 1f)
            p.style = Paint.Style.FILL; p.color = 0xFF0078D4.toInt(); p.alpha = (op * 255).toInt()
            val cx = (xs[i] + 19f) * s; val cy = (ys[i] + 19f) * s; val hs = 19f * s * sc
            g.drawRect(cx - hs, cy - hs, cx + hs, cy + hs, p)
        }
    }

    private fun android(g: Canvas, t: Float) {
        val green = 0xFF3DDC84.toInt()
        p.style = Paint.Style.STROKE; p.strokeCap = Paint.Cap.ROUND; p.strokeWidth = 4.5f; p.color = green
        val wig = { d: Float -> key(t, 0f to 0f, 0.6f to 0f, 0.85f to d, 1.1f to 0f, 1.35f to d * 0.7f, 1.6f to 0f, loop to 0f) }
        g.save(); g.rotate(wig(-14f), 31f, 36f); g.drawLine(31f, 36f, 22f, 20f, p); g.restore()
        g.save(); g.rotate(wig(14f), 69f, 36f); g.drawLine(69f, 36f, 78f, 20f, p); g.restore()
        p.style = Paint.Style.FILL; p.color = green
        val dome = Path().apply { addArc(RectF(12f, 32f, 88f, 108f), 180f, 180f); close() }
        g.drawPath(dome, p)
        p.color = 0xFFFFFFFF.toInt()
        val blink = key(t, 0f to 1f, 2.6f to 1f, 2.72f to 0.1f, 2.86f to 1f, loop to 1f)
        for (cx in floatArrayOf(36.5f, 63.5f)) g.drawOval(RectF(cx - 4.5f, 56.5f - 4.5f * blink, cx + 4.5f, 56.5f + 4.5f * blink), p)
    }

    private fun link(g: Canvas) {
        p.style = Paint.Style.STROKE; p.strokeWidth = 8f; p.color = Theme.TILE_BLUE; p.strokeCap = Paint.Cap.ROUND
        g.save(); g.rotate(-45f, 50f, 50f)
        g.drawRoundRect(RectF(8f, 37f, 58f, 63f), 13f, 13f, p)
        g.drawRoundRect(RectF(42f, 37f, 92f, 63f), 13f, 13f, p)
        g.restore()
    }

    private fun usb(g: Canvas) {
        p.style = Paint.Style.STROKE; p.strokeWidth = 6f; p.color = Theme.TILE_VIOLET; p.strokeCap = Paint.Cap.ROUND
        g.drawRoundRect(RectF(33f, 8f, 67f, 40f), 9f, 9f, p)
        p.style = Paint.Style.FILL
        g.drawRoundRect(RectF(42f, 17f, 58f, 25f), 3f, 3f, p)
        p.style = Paint.Style.STROKE
        val cord = Path().apply { moveTo(50f, 40f); cubicTo(50f, 62f, 24f, 56f, 24f, 78f); cubicTo(24f, 88f, 40f, 90f, 50f, 90f) }
        g.drawPath(cord, p)
        p.style = Paint.Style.FILL
        g.drawCircle(58f, 90f, 5f, p)
    }
}
