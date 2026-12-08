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
 * (same keyframes as LogoAnim.cs, 4 s per round), "link" = two chain links, "wifi" = the Windows Wi-Fi logo (blue), "usb" = the Windows USB cable logo (green).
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
            "link" -> link(g, t)
            "wifi" -> wifi(g)
            else -> usb(g)
        }
        g.restore()
        if (!reduced && (kind == "windows" || kind == "android" || kind == "link") && isShown) postInvalidateDelayed(33L)
    }

    private fun windows(g: Canvas, t: Float) {
        // the whole four-pane logo breathes as ONE piece (same keyframes as LogoAnim.Windows on the laptop)
        val s = 100f / 88f
        val sc = key(t, 0f to 1f, 1.4f to 1.1f, 2.8f to 1f, loop to 1f)
        val op = key(t, 0f to 0.9f, 1.4f to 1f, 2.8f to 0.9f, loop to 0.9f)
        val xs = floatArrayOf(4f, 46f, 4f, 46f); val ys = floatArrayOf(4f, 4f, 46f, 46f)
        g.save(); g.scale(sc, sc, 50f, 50f)
        p.style = Paint.Style.FILL; p.color = 0xFF0078D4.toInt(); p.alpha = (op * 255).toInt()
        for (i in 0..3) g.drawRect(xs[i] * s, ys[i] * s, (xs[i] + 38f) * s, (ys[i] + 38f) * s, p)
        g.restore()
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

    // two chain links with a blue-to-violet gradient and a soft glow; they slide together and apart slowly (a "live" link)
    private fun link(g: Canvas, t: Float) {
        val k = if (reduced) 0f else key(t, 0f to 0f, 1.5f to 1f, 3f to 0f, loop to 0f)
        val dx = 4f - 5f * k
        val sh = android.graphics.LinearGradient(0f, 100f, 100f, 0f, 0xFF3B82F6.toInt(), 0xFF8B5CF6.toInt(), android.graphics.Shader.TileMode.CLAMP)
        g.save(); g.rotate(-45f, 50f, 50f)
        val l1 = RectF(8f - dx, 36f, 58f - dx, 64f); val l2 = RectF(42f + dx, 36f, 92f + dx, 64f)
        p.style = Paint.Style.STROKE; p.strokeCap = Paint.Cap.ROUND; p.shader = null
        for ((w, a) in listOf(20f to 24, 14f to 40)) {   // glow: wider, see-through strokes under the real one
            p.strokeWidth = w; p.color = 0xFF8B5CF6.toInt(); p.alpha = a
            g.drawRoundRect(l1, 14f, 14f, p); g.drawRoundRect(l2, 14f, 14f, p)
        }
        p.shader = sh; p.strokeWidth = 9f; p.alpha = 255
        g.drawRoundRect(l1, 14f, 14f, p); g.drawRoundRect(l2, 14f, 14f, p)
        p.shader = null
        g.restore()
    }

    /** the Wi-Fi logo of the Windows "Wireless or Cable?" cards (LinkChoiceUi.LinkLogo): three arcs and a dot on the same 24 x 24 grid, same blue #0078D4, stroke 2.2, round caps */
    private fun wifi(g: Canvas) {
        val blue = 0xFF0078D4.toInt()
        g.save(); g.scale(100f / 24f, 100f / 24f)
        p.style = Paint.Style.STROKE; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND; p.color = blue; p.strokeWidth = 2.2f
        // the XAML paths are "M x1,y1 A r,r 0 0 1 x2,y2" (small arc, clockwise over the top): the centre lies below the chord
        fun arc(x1: Float, x2: Float, y: Float, r: Float) {
            val half = (x2 - x1) / 2f
            val cx = (x1 + x2) / 2f
            val cy = y + kotlin.math.sqrt(r * r - half * half)
            val a1 = Math.toDegrees(kotlin.math.atan2((y - cy).toDouble(), (x1 - cx).toDouble())).toFloat().let { if (it < 0f) it + 360f else it }
            val a2 = Math.toDegrees(kotlin.math.atan2((y - cy).toDouble(), (x2 - cx).toDouble())).toFloat().let { if (it < 0f) it + 360f else it }
            g.drawArc(RectF(cx - r, cy - r, cx + r, cy + r), a1, a2 - a1, false, p)
        }
        arc(2.5f, 21.5f, 10f, 13.5f); arc(5.6f, 18.4f, 13.1f, 9f); arc(8.8f, 15.2f, 16.3f, 4.5f)
        p.style = Paint.Style.FILL; g.drawCircle(12f, 19.5f, 1.8f, p)
        g.restore()
    }

    /** the USB cable logo of the Windows "Wireless or Cable?" cards (LinkChoiceUi.LinkLogo), same 24 x 24 shapes, same green */
    private fun usb(g: Canvas) {
        val green = 0xFF3DDC84.toInt()
        g.save(); g.scale(100f / 24f, 100f / 24f)
        p.style = Paint.Style.STROKE; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND; p.color = green; p.strokeWidth = 1.8f
        g.drawPath(Path().apply { moveTo(8.5f, 8f); lineTo(8.5f, 2f); lineTo(15.5f, 2f); lineTo(15.5f, 8f) }, p)
        p.style = Paint.Style.FILL; p.color = 0xFF000000.toInt()
        g.drawRect(10f, 4f, 11.4f, 5.8f, p); g.drawRect(12.6f, 4f, 14f, 5.8f, p)
        p.color = green
        g.drawPath(Path().apply { moveTo(6f, 8f); lineTo(18f, 8f); lineTo(18f, 13f); quadTo(18f, 16f, 15f, 16f); lineTo(9f, 16f); quadTo(6f, 16f, 6f, 13f); close() }, p)
        p.style = Paint.Style.STROKE; p.strokeWidth = 2.2f
        g.drawPath(Path().apply { moveTo(12f, 16f); lineTo(12f, 18f); cubicTo(12f, 22.5f, 19f, 22.5f, 21f, 20f) }, p)
        g.restore()
    }
}
