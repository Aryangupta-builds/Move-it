package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.view.View

/**
 * Delivery ticks of a sent message, drawn as vectors (Phase 2a). The same shape is drawn on the laptop (ChatTickShape.cs).
 *  "sent"      one tick
 *  "delivered" two overlapping ticks, same colour
 *  "read"      two overlapping ticks in the "read" colour (Move It does not send read receipts yet, so nothing sets this state today)
 * The colours are made for the blue bubble of a sent message: soft white for sent / delivered, mint for read.
 */
class TickMarks(c: Context, state: String) : View(c) {
    companion object {
        const val IDLE = 0xB3FFFFFF.toInt()      // white at 70 %
        const val READ = 0xFF6EF0B4.toInt()      // mint: clearly different from white on #2B6FEA
        const val W = 16f; const val H = 11f     // design box in units; the view is 16 x 11 dp
    }
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
    private val one = Path()
    var state: String = state
        set(v) { field = v; contentDescription = describe(v); invalidate() }

    init { contentDescription = describe(state); importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_YES }

    private fun describe(s: String) = when (s) { "read" -> "Read"; "delivered" -> "Delivered"; else -> "Sent" }

    override fun onMeasure(w: Int, h: Int) {
        val d = resources.displayMetrics.density
        setMeasuredDimension((W * d).toInt(), (H * d).toInt())
    }

    override fun onDraw(g: Canvas) {
        super.onDraw(g)
        val s = height / H
        paint.strokeWidth = 1.5f * s
        paint.color = if (state == "read") READ else IDLE
        // one check mark, 9 x 7 units, drawn at x offsets 0 and 4.4 (the second one overlaps the first)
        fun check(dx: Float) {
            one.reset()
            one.moveTo((1f + dx) * s, 6f * s); one.lineTo((4f + dx) * s, 9f * s); one.lineTo((9.2f + dx) * s, 2.2f * s)
            g.drawPath(one, paint)
        }
        if (state == "sent") check(4.4f) else { check(0f); check(4.4f) }
    }
}
