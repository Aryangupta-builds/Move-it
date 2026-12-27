package com.moveit.companion

import android.content.Context
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Shader
import android.os.SystemClock
import android.view.View
import kotlin.math.min

/** Animated "scanning this device" picture: pulsing rings, a phone or tablet outline and a moving scan line. */
class ScanView(c: Context) : View(c) {
    private val tablet = resources.configuration.smallestScreenWidthDp >= 600
    private val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val logo = BitmapFactory.decodeResource(resources, R.drawable.ic_launcher)
    private val blue = 0xFF2563EB.toInt()      // blue
    private val violet = 0xFF06B6D4.toInt()   // cyan
    private val r = RectF()
    private val logoBox = RectF()
    private var beam: LinearGradient? = null   // made once, moved with a matrix
    private val beamAt = android.graphics.Matrix()
    private val still = reducedMotion(c)

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val now = if (still) 600L else SystemClock.uptimeMillis()
        val cx = width / 2f; val cy = height / 2f; val size = min(width, height).toFloat()

        p.style = Paint.Style.STROKE; p.strokeWidth = 2 * d
        for (i in 0..2) {
            val k = ((now % 2400) / 2400f + i / 3f) % 1f
            p.color = if (i == 1) violet else blue; p.alpha = ((1 - k) * 120).toInt()
            g.drawCircle(cx, cy, size * (0.28f + 0.21f * k), p)
        }

        val h = size * 0.66f; val w = h * (if (tablet) 0.74f else 0.5f)
        r.set(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2)
        val corner = (if (tablet) 14 else 22) * d
        p.style = Paint.Style.FILL; p.color = Theme.card; g.drawRoundRect(r, corner, corner, p)

        if (logo != null) {
            val lw = w * 0.46f
            p.style = Paint.Style.FILL; p.shader = null; p.alpha = 255
            logoBox.set(cx - lw / 2, cy - lw / 2, cx + lw / 2, cy + lw / 2)
            g.drawBitmap(logo, null, logoBox, p)
        }
        val s = (now % 2400) / 1200f
        val f = if (s < 1) s else 2 - s
        val y = r.top + 14 * d + f * (h - 28 * d)
        val top = maxOf(r.top + 6 * d, y - 36 * d)
        val shine = beam ?: LinearGradient(0f, 0f, 0f, 36 * d, 0x002563EB, 0x992563EB.toInt(), Shader.TileMode.CLAMP).also { beam = it }
        beamAt.setTranslate(0f, y - 36 * d); shine.setLocalMatrix(beamAt); p.shader = shine
        g.drawRect(r.left + 6 * d, top, r.right - 6 * d, y, p)
        p.shader = null; p.color = blue
        g.drawRect(r.left + 6 * d, y, r.right - 6 * d, y + 2 * d, p)

        p.style = Paint.Style.STROKE; p.strokeWidth = 2 * d; p.color = 0xFF2563EB.toInt(); g.drawRoundRect(r, corner, corner, p)
        p.strokeWidth = 4 * d; p.strokeCap = Paint.Cap.ROUND
        g.drawLine(cx - 12 * d, r.top + 9 * d, cx + 12 * d, r.top + 9 * d, p)

        if (isShown && !still) postInvalidateOnAnimation()
    }
}
