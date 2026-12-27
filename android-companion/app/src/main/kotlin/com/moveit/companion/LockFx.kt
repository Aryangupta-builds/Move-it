package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.os.SystemClock
import android.view.View

/**
 * "Making the secure link" animation (same idea as the Windows page): a file drops into an open padlock, the padlock closes,
 * a ring pulses and a hex line scrolls. It is only a picture: the public link is an https address, so the connection is encrypted by TLS.
 * Plain Canvas, no libraries. It only draws while it is visible (the page shows it while the tunnel is being made).
 */
class LockFxView(ctx: Context) : View(ctx) {
    private val t0 = SystemClock.elapsedRealtime()
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val hexP = Paint(Paint.ANTI_ALIAS_FLAG).apply { typeface = Typeface.MONOSPACE; textAlign = Paint.Align.CENTER }
    private val rnd = java.util.Random()
    // made once: the hex lines are taken in turn, so nothing is allocated while drawing
    private val hexLines = Array(24) { val b = ByteArray(8); rnd.nextBytes(b); b.joinToString(" ") { "%02X".format(it) } }
    private val box = RectF()
    private val sh = Path()
    private val still = reducedMotion(ctx)

    private fun ease(x: Float): Float { val v = x.coerceIn(0f, 1f); return 1f - (1f - v) * (1f - v) * (1f - v) }

    override fun onDraw(c: Canvas) {
        super.onDraw(c)
        val now = SystemClock.elapsedRealtime()
        val t = if (still) 2.5f else ((now - t0) % 3600L) / 1000f   // still = the closed padlock
        val d = resources.displayMetrics.density
        val cx = width / 2f
        val cy = height / 2f - 6f * d
        val acc = Theme.acc

        // ring pulse after the padlock has closed
        if (t in 1.1f..2.3f) {
            val k = (t - 1.1f) / 1.2f
            p.style = Paint.Style.STROKE; p.strokeWidth = 3f * d; p.color = acc; p.alpha = ((1f - k) * 200f).toInt().coerceIn(0, 255)
            c.drawCircle(cx, cy + 12f * d, (34f + 46f * ease(k)) * d, p)
        }

        // the file drops in (drawn first, so the padlock body covers it at the end)
        val fileAlpha = when { t < 1.1f -> 1f; t < 1.3f -> 1f - (t - 1.1f) / 0.2f; t < 3.3f -> 0f; else -> (t - 3.3f) / 0.3f }.coerceIn(0f, 1f)
        if (fileAlpha > 0f) {
            val fy = cy + (-64f + 58f * ease(t / 0.9f)) * d
            p.style = Paint.Style.FILL; p.color = 0xFF22D3EE.toInt(); p.alpha = (fileAlpha * 255f).toInt()
            box.set(cx - 13f * d, fy - 16f * d, cx + 13f * d, fy + 16f * d); c.drawRoundRect(box, 5f * d, 5f * d, p)
        }

        // padlock: the shackle starts lifted and comes down when it closes
        val closeP = when { t < 1.1f -> 0f; t < 1.4f -> ease((t - 1.1f) / 0.3f); t < 3.3f -> 1f; else -> 1f - (t - 3.3f) / 0.3f }.coerceIn(0f, 1f)
        val lift = (1f - closeP) * 11f * d
        p.style = Paint.Style.STROKE; p.strokeWidth = 6f * d; p.strokeCap = Paint.Cap.ROUND; p.color = acc; p.alpha = 255
        sh.rewind()
        sh.moveTo(cx - 14f * d, cy - 4f * d - lift)
        sh.lineTo(cx - 14f * d, cy - 14f * d - lift)
        box.set(cx - 14f * d, cy - 28f * d - lift, cx + 14f * d, cy - lift); sh.arcTo(box, 180f, 180f)
        sh.lineTo(cx + 14f * d, cy - 4f * d - lift * 0.2f)
        c.drawPath(sh, p)
        p.style = Paint.Style.FILL
        box.set(cx - 24f * d, cy - 4f * d, cx + 24f * d, cy + 32f * d); c.drawRoundRect(box, 9f * d, 9f * d, p)
        p.color = 0xFFFFFFFF.toInt(); c.drawCircle(cx, cy + 12f * d, 4f * d, p)
        c.drawRect(cx - 1.8f * d, cy + 12f * d, cx + 1.8f * d, cy + 22f * d, p)

        // scrolling hex line (decoration only)
        val hex = hexLines[if (still) 0 else ((now / 110L) % hexLines.size).toInt()]
        hexP.textSize = 11f * d; hexP.color = Theme.grey; hexP.alpha = 150
        c.drawText(hex, cx, height - 4f * d, hexP)

        if (!still && isShown) postInvalidateOnAnimation()
    }
}
