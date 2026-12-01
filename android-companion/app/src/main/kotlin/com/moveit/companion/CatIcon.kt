package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.view.View

/** Rounded colour tile with a simple white glyph for one data category (photos, videos, audio, documents, other, contacts, calls, calendar, apps). Drawn in code, no image files. */
class CatIcon(c: Context, private val cat: String) : View(c) {
    private val bg = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL; color = 0xFFFFFFFF.toInt() }
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND; color = 0xFFFFFFFF.toInt() }

    private fun tint(): Int = when (cat) {
        "photos" -> 0xFF2F80ED.toInt(); "videos" -> 0xFF8B5CF6.toInt(); "audio" -> 0xFFEC4899.toInt()
        "documents" -> 0xFFF59E0B.toInt(); "contacts" -> 0xFF10B981.toInt(); "calls" -> 0xFF14B8A6.toInt()
        "calendar" -> 0xFFEF4444.toInt(); "apps" -> 0xFF6366F1.toInt(); else -> 0xFF64748B.toInt()
    }

    override fun onDraw(g: Canvas) {
        super.onDraw(g)
        val s = minOf(width, height).toFloat()
        if (s <= 0f) return
        val u = s / 24f
        bg.color = tint()
        g.drawRoundRect(RectF(0f, 0f, s, s), 7f * u, 7f * u, bg)
        line.strokeWidth = 1.7f * u
        when (cat) {
            "photos" -> {
                g.drawRoundRect(RectF(5f * u, 6f * u, 19f * u, 18f * u), 2.5f * u, 2.5f * u, line)
                g.drawCircle(9.5f * u, 10.5f * u, 1.4f * u, fill)
                val p = Path().apply { moveTo(5.5f * u, 16.5f * u); lineTo(10f * u, 12.5f * u); lineTo(13f * u, 15f * u); lineTo(15.5f * u, 13f * u); lineTo(18.5f * u, 16f * u) }
                g.drawPath(p, line)
            }
            "videos" -> {
                g.drawRoundRect(RectF(5f * u, 6.5f * u, 19f * u, 17.5f * u), 2.5f * u, 2.5f * u, line)
                val p = Path().apply { moveTo(10.5f * u, 9.5f * u); lineTo(15f * u, 12f * u); lineTo(10.5f * u, 14.5f * u); close() }
                g.drawPath(p, fill)
            }
            "audio" -> {
                g.drawCircle(9f * u, 16.5f * u, 2.3f * u, fill)
                g.drawLine(11.3f * u, 16.5f * u, 11.3f * u, 6.5f * u, line)
                g.drawLine(11.3f * u, 6.5f * u, 16.5f * u, 8.5f * u, line)
            }
            "documents" -> {
                g.drawRoundRect(RectF(7f * u, 5f * u, 17f * u, 19f * u), 2f * u, 2f * u, line)
                g.drawLine(9.5f * u, 10f * u, 14.5f * u, 10f * u, line)
                g.drawLine(9.5f * u, 13f * u, 14.5f * u, 13f * u, line)
                g.drawLine(9.5f * u, 16f * u, 12.5f * u, 16f * u, line)
            }
            "contacts" -> {
                g.drawCircle(12f * u, 9.5f * u, 3f * u, fill)
                val p = Path().apply { moveTo(6f * u, 18.5f * u); cubicTo(6f * u, 14.5f * u, 18f * u, 14.5f * u, 18f * u, 18.5f * u); close() }
                g.drawPath(p, fill)
            }
            "calls" -> {   // history: clock face
                g.drawCircle(12f * u, 12f * u, 6.5f * u, line)
                g.drawLine(12f * u, 8.5f * u, 12f * u, 12f * u, line)
                g.drawLine(12f * u, 12f * u, 14.5f * u, 13.5f * u, line)
            }
            "calendar" -> {
                g.drawRoundRect(RectF(5.5f * u, 6.5f * u, 18.5f * u, 18.5f * u), 2.5f * u, 2.5f * u, line)
                g.drawLine(5.5f * u, 10.5f * u, 18.5f * u, 10.5f * u, line)
                g.drawLine(9f * u, 5f * u, 9f * u, 8f * u, line)
                g.drawLine(15f * u, 5f * u, 15f * u, 8f * u, line)
                g.drawCircle(9.5f * u, 14f * u, 1f * u, fill); g.drawCircle(14.5f * u, 14f * u, 1f * u, fill)
            }
            "apps" -> {
                val r = 1.6f * u
                g.drawRoundRect(RectF(6f * u, 6f * u, 11f * u, 11f * u), r, r, fill); g.drawRoundRect(RectF(13f * u, 6f * u, 18f * u, 11f * u), r, r, fill)
                g.drawRoundRect(RectF(6f * u, 13f * u, 11f * u, 18f * u), r, r, fill); g.drawRoundRect(RectF(13f * u, 13f * u, 18f * u, 18f * u), r, r, fill)
            }
            else -> {   // other files: folder
                val p = Path().apply {
                    moveTo(5f * u, 8f * u); lineTo(5f * u, 17f * u); lineTo(19f * u, 17f * u); lineTo(19f * u, 9.5f * u)
                    lineTo(12f * u, 9.5f * u); lineTo(10.5f * u, 7f * u); lineTo(6f * u, 7f * u); close()
                }
                g.drawPath(p, line)
            }
        }
    }
}
