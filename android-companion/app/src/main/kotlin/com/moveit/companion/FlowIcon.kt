package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.View

/** Small line drawing for the home cards: [from] device, an arrow, [to] device. Kind 0 = phone, 1 = laptop. Drawn in code, no image files. */
class FlowIcon(c: Context, private val from: Int, private val to: Int) : View(c) {
    private val dens = c.resources.displayMetrics.density
    private val p = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE; strokeWidth = 2.5f * dens; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND
    }

    override fun onDraw(c: Canvas) {
        super.onDraw(c)
        p.color = Theme.acc
        val w = width.toFloat(); val h = height.toFloat()
        val size = h * 0.78f
        device(c, from, w * 0.24f, h / 2f, size)
        device(c, to, w * 0.76f, h / 2f, size)
        val x1 = w * 0.42f; val x2 = w * 0.58f; val a = h * 0.12f
        c.drawLine(x1, h / 2f, x2, h / 2f, p)
        c.drawLine(x2 - a, h / 2f - a, x2, h / 2f, p)
        c.drawLine(x2 - a, h / 2f + a, x2, h / 2f, p)
    }

    private fun device(c: Canvas, kind: Int, cx: Float, cy: Float, size: Float) {
        if (kind == 0) {
            val pw = size * 0.52f
            c.drawRoundRect(RectF(cx - pw / 2f, cy - size / 2f, cx + pw / 2f, cy + size / 2f), 5f * dens, 5f * dens, p)
            c.drawLine(cx - pw * 0.15f, cy + size / 2f - 4f * dens, cx + pw * 0.15f, cy + size / 2f - 4f * dens, p)
        } else {
            val lw = size * 1.0f; val lh = size * 0.64f
            val top = cy - size * 0.38f
            c.drawRoundRect(RectF(cx - lw / 2f, top, cx + lw / 2f, top + lh), 4f * dens, 4f * dens, p)
            c.drawLine(cx - lw * 0.62f, top + lh + 5f * dens, cx + lw * 0.62f, top + lh + 5f * dens, p)
        }
    }
}
