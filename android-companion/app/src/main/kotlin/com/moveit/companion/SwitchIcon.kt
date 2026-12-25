package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.View

/** Home card icon: a filled phone with an arrow. [out] = true: the arrow leaves the phone (send). false: the arrow goes into the phone (receive). Drawn in code. */
class SwitchIcon(c: Context, private val out: Boolean) : View(c) {
    private val dens = c.resources.displayMetrics.density
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND; strokeWidth = 3f * dens }

    override fun onDraw(c: Canvas) {
        super.onDraw(c)
        val w = width.toFloat(); val h = height.toFloat()
        fill.color = Theme.acc; line.color = Theme.acc
        val pw = w * 0.34f; val ph = h * 0.92f
        val cx = if (out) w * 0.27f else w * 0.73f
        val r = RectF(cx - pw / 2f, (h - ph) / 2f, cx + pw / 2f, (h + ph) / 2f)
        c.drawRoundRect(r, 6f * dens, 6f * dens, fill)
        // screen + speaker line inside the filled phone, in the card colour
        fill.color = Theme.solid
        c.drawRoundRect(RectF(r.left + pw * 0.14f, r.top + ph * 0.12f, r.right - pw * 0.14f, r.bottom - ph * 0.14f), 3f * dens, 3f * dens, fill)
        fill.color = Theme.acc
        val x1: Float; val x2: Float
        if (out) { x1 = r.right + w * 0.08f; x2 = w * 0.97f } else { x1 = w * 0.03f; x2 = r.left - w * 0.08f }
        val y = h / 2f; val a = h * 0.14f
        c.drawLine(x1, y, x2, y, line)
        c.drawLine(x2 - a, y - a, x2, y, line)
        c.drawLine(x2 - a, y + a, x2, y, line)
    }
}
