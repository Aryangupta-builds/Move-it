package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.DashPathEffect
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.view.View

/** Simple line icons for the bottom tabs and list rows (home, transfers, devices = laptop, phone, history, settings, up = sent, down = received, right). Drawn in code, colour set with [tint]. */
class GlyphIcon(c: Context, private val kind: String) : View(c) {
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }

    /** colour of the Android robot's eyes: set it to the colour of the surface behind the icon */
    var eyeColor: Int = 0xFF000000.toInt()
    var tint: Int = 0xFF888888.toInt()
        set(v) { field = v; invalidate() }

    override fun onDraw(g: Canvas) {
        super.onDraw(g)
        val s = minOf(width, height).toFloat()
        if (s <= 0f) return
        val u = s / 24f
        line.color = tint; fill.color = tint; line.strokeWidth = 1.8f * u
        fun ln(x1: Float, y1: Float, x2: Float, y2: Float) = g.drawLine(x1 * u, y1 * u, x2 * u, y2 * u, line)
        when (kind) {
            "home" -> {
                val p = Path().apply { moveTo(4f * u, 11f * u); lineTo(12f * u, 4.5f * u); lineTo(20f * u, 11f * u) }
                g.drawPath(p, line)
                val w = Path().apply { moveTo(6.5f * u, 9.5f * u); lineTo(6.5f * u, 19f * u); lineTo(17.5f * u, 19f * u); lineTo(17.5f * u, 9.5f * u) }
                g.drawPath(w, line)
            }
            "transfers" -> {
                ln(8f, 18f, 8f, 6f); ln(8f, 6f, 5f, 9f); ln(8f, 6f, 11f, 9f)
                ln(16f, 6f, 16f, 18f); ln(16f, 18f, 13f, 15f); ln(16f, 18f, 19f, 15f)
            }
            "chat" -> {
                // a speech bubble with its tail and two text lines
                g.drawRoundRect(RectF(4f * u, 5f * u, 20f * u, 16.5f * u), 3.5f * u, 3.5f * u, line)
                ln(8f, 16.5f, 7f, 20f); ln(7f, 20f, 12f, 16.5f)
                ln(8f, 9.5f, 16f, 9.5f); ln(8f, 12.5f, 13f, 12.5f)
            }
            "devices", "laptop" -> {
                g.drawRoundRect(RectF(5f * u, 5.5f * u, 19f * u, 15.5f * u), 2f * u, 2f * u, line)
                val base = Path().apply { moveTo(3f * u, 18.5f * u); lineTo(21f * u, 18.5f * u); lineTo(19.5f * u, 15.5f * u); lineTo(4.5f * u, 15.5f * u); close() }
                g.drawPath(base, line)
            }
            "history" -> {
                g.drawCircle(12f * u, 12f * u, 8f * u, line)
                ln(12f, 7.5f, 12f, 12f); ln(12f, 12f, 15.5f, 14f)
            }
            "settings", "gear" -> {
                // a clean gear (like the laptop app's Settings icon): 8 flat teeth with soft corners around a ring, round hole in the middle
                val gp = Path()
                val steps = 288
                for (k in 0..steps) {
                    val t = Math.PI * 2 * k / steps
                    val wave = Math.max(-1.0, Math.min(1.0, Math.sin(8 * t) * 2.2))   // flat top and flat valley, soft sides
                    val rr = (8.3 + 1.6 * wave).toFloat()
                    val x = 12f * u + rr * u * Math.cos(t).toFloat(); val y = 12f * u + rr * u * Math.sin(t).toFloat()
                    if (k == 0) gp.moveTo(x, y) else gp.lineTo(x, y)
                }
                gp.close()
                g.drawPath(gp, line)
                g.drawCircle(12f * u, 12f * u, 3.2f * u, line)
            }
            "sliders" -> {
                ln(5f, 7f, 19f, 7f); ln(5f, 12f, 19f, 12f); ln(5f, 17f, 19f, 17f)
                g.drawCircle(9f * u, 7f * u, 2f * u, fill); g.drawCircle(15f * u, 12f * u, 2f * u, fill); g.drawCircle(11f * u, 17f * u, 2f * u, fill)
            }
            "sync" -> {
                val r = RectF(5.5f * u, 5.5f * u, 18.5f * u, 18.5f * u)
                g.drawArc(r, 200f, 130f, false, line); g.drawArc(r, 20f, 130f, false, line)
                ln(17.6f, 8.8f, 17.6f, 5.4f); ln(17.6f, 8.8f, 14.2f, 8.8f)
                ln(6.4f, 15.2f, 6.4f, 18.6f); ln(6.4f, 15.2f, 9.8f, 15.2f)
            }
            "usb" -> {
                g.drawRoundRect(RectF(6.5f * u, 9f * u, 17.5f * u, 20.5f * u), 2.2f * u, 2.2f * u, line)
                g.drawRect(9f * u, 3.5f * u, 15f * u, 9f * u, line)
                g.drawCircle(10.2f * u, 5.9f * u, 0.7f * u, fill); g.drawCircle(13.8f * u, 5.9f * u, 0.7f * u, fill)
                ln(9.5f, 14f, 14.5f, 14f)
            }
            "windows" -> {
                // the Windows logo: four panes
                // four equal squares
                for ((x, y) in listOf(3.5f to 3.5f, 12.5f to 3.5f, 3.5f to 12.5f, 12.5f to 12.5f))
                    g.drawRect(x * u, y * u, (x + 8f) * u, (y + 8f) * u, fill)
            }
            "android" -> {
                // the Android robot: dome head, two antennas, body
                val head = Path().apply { addArc(RectF(5f * u, 7f * u, 19f * u, 21f * u), 180f, 180f); close() }
                g.drawPath(head, fill)
                line.strokeWidth = 1.4f * u
                ln(8.2f, 4.6f, 9.6f, 7.2f); ln(15.8f, 4.6f, 14.4f, 7.2f)
                line.strokeWidth = 1.8f * u
                // eyes are drawn as small transparent-looking dots in the surface colour
                val eye = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = eyeColor; style = Paint.Style.FILL }
                g.drawCircle(9.6f * u, 11.2f * u, 0.95f * u, eye); g.drawCircle(14.4f * u, 11.2f * u, 0.95f * u, eye)
                g.drawRoundRect(RectF(5f * u, 14.2f * u, 19f * u, 20.5f * u), 1.5f * u, 1.5f * u, fill)
                g.drawRoundRect(RectF(2.5f * u, 8f * u, 4.3f * u, 14.5f * u), 0.9f * u, 0.9f * u, fill)
                g.drawRoundRect(RectF(19.7f * u, 8f * u, 21.5f * u, 14.5f * u), 0.9f * u, 0.9f * u, fill)
            }
            "wifi" -> {
                // Share locally: three Wi-Fi arcs and a dot
                for (r in floatArrayOf(4.5f, 8.5f, 12.5f)) g.drawArc(RectF((12f - r) * u, (18.5f - r) * u, (12f + r) * u, (18.5f + r) * u), 225f, 90f, false, line)
                g.drawCircle(12f * u, 18.5f * u, 1.3f * u, fill)
            }
            "globe" -> {
                // Share globally: a globe (circle, meridian, equator and two parallels)
                g.drawCircle(12f * u, 12f * u, 8.5f * u, line)
                g.drawOval(RectF(8f * u, 3.5f * u, 16f * u, 20.5f * u), line)
                ln(3.5f, 12f, 20.5f, 12f); ln(4.6f, 8f, 19.4f, 8f); ln(4.6f, 16f, 19.4f, 16f)
            }
            "pencil" -> { ln(5f, 19f, 5.8f, 15.2f); ln(5.8f, 15.2f, 15.5f, 5.5f); ln(15.5f, 5.5f, 18.5f, 8.5f); ln(18.5f, 8.5f, 8.8f, 18.2f); ln(8.8f, 18.2f, 5f, 19f) }
            "chevron" -> { ln(9f, 6f, 15f, 12f); ln(15f, 12f, 9f, 18f) }
            "bell" -> {
                // a round bell: flared body, small top knob, clapper arc below (same line style as the other icons)
                val b = Path().apply {
                    moveTo(5.5f * u, 17.5f * u)
                    cubicTo(6.9f * u, 16.3f * u, 7f * u, 14.6f * u, 7f * u, 11f * u)
                    cubicTo(7f * u, 8.2f * u, 9.2f * u, 6.2f * u, 12f * u, 6.2f * u)
                    cubicTo(14.8f * u, 6.2f * u, 17f * u, 8.2f * u, 17f * u, 11f * u)
                    cubicTo(17f * u, 14.6f * u, 17.1f * u, 16.3f * u, 18.5f * u, 17.5f * u)
                    close()
                }
                g.drawPath(b, line); ln(12f, 3.8f, 12f, 6.2f)
                g.drawArc(RectF(9.8f * u, 17.6f * u, 14.2f * u, 21.4f * u), 0f, 180f, false, line)
            }
            "bellOff" -> {   // the bell with a slash: notifications are off
                val b = Path().apply {
                    moveTo(5.5f * u, 17.5f * u)
                    cubicTo(6.9f * u, 16.3f * u, 7f * u, 14.6f * u, 7f * u, 11f * u)
                    cubicTo(7f * u, 8.2f * u, 9.2f * u, 6.2f * u, 12f * u, 6.2f * u)
                    cubicTo(14.8f * u, 6.2f * u, 17f * u, 8.2f * u, 17f * u, 11f * u)
                    cubicTo(17f * u, 14.6f * u, 17.1f * u, 16.3f * u, 18.5f * u, 17.5f * u)
                    close()
                }
                g.drawPath(b, line); ln(12f, 3.8f, 12f, 6.2f); ln(4.5f, 4.5f, 19.5f, 19.5f)
            }
            "clear" -> { g.drawCircle(12f * u, 12f * u, 8.5f * u, line); ln(9f, 9f, 15f, 15f); ln(15f, 9f, 9f, 15f) }
            "folder" -> {
                val f = Path().apply { moveTo(3.5f * u, 7f * u); lineTo(9.5f * u, 7f * u); lineTo(11.5f * u, 9.2f * u); lineTo(20.5f * u, 9.2f * u); lineTo(20.5f * u, 18.5f * u); lineTo(3.5f * u, 18.5f * u); close() }
                g.drawPath(f, line)
            }
            "shield" -> {
                val sh = Path().apply { moveTo(12f * u, 3.5f * u); lineTo(19f * u, 6.5f * u); lineTo(19f * u, 12f * u); cubicTo(19f * u, 16.5f * u, 15.5f * u, 19.5f * u, 12f * u, 20.8f * u); cubicTo(8.5f * u, 19.5f * u, 5f * u, 16.5f * u, 5f * u, 12f * u); lineTo(5f * u, 6.5f * u); close() }
                g.drawPath(sh, line); ln(8.8f, 12f, 11f, 14.2f); ln(11f, 14.2f, 15.4f, 9.6f)
            }
            "info" -> { g.drawCircle(12f * u, 12f * u, 8.5f * u, line); ln(12f, 11f, 12f, 16.5f); g.drawCircle(12f * u, 7.9f * u, 1f * u, fill) }
            "trash" -> { ln(5f, 7f, 19f, 7f); ln(9.5f, 7f, 9.5f, 4.8f); ln(9.5f, 4.8f, 14.5f, 4.8f); ln(14.5f, 4.8f, 14.5f, 7f); ln(6.8f, 7f, 7.8f, 19.5f); ln(7.8f, 19.5f, 16.2f, 19.5f); ln(16.2f, 19.5f, 17.2f, 7f); ln(10.3f, 10.5f, 10.3f, 16.5f); ln(13.7f, 10.5f, 13.7f, 16.5f) }
            "sun" -> {
                g.drawCircle(12f * u, 12f * u, 4f * u, line)
                for (k in 0 until 8) { val a = Math.toRadians(k * 45.0); val c = Math.cos(a).toFloat(); val sn = Math.sin(a).toFloat(); ln(12f + c * 6.8f, 12f + sn * 6.8f, 12f + c * 9f, 12f + sn * 9f) }
            }
            "check" -> { ln(5f, 12.5f, 10f, 17.5f); ln(10f, 17.5f, 19f, 7f) }
            "phone" -> {
                g.drawRoundRect(RectF(7f * u, 3.5f * u, 17f * u, 20.5f * u), 2.5f * u, 2.5f * u, line)
                ln(10.5f, 17.5f, 13.5f, 17.5f)
            }
            "tablet" -> {
                g.drawRoundRect(RectF(4f * u, 5f * u, 20f * u, 19f * u), 2.5f * u, 2.5f * u, line)
                ln(10.8f, 16.3f, 13.2f, 16.3f)
            }
            "right" -> { ln(5f, 12f, 18.5f, 12f); ln(19f, 12f, 14f, 7f); ln(19f, 12f, 14f, 17f) }
            // same arrows as the laptop app's Send (up) and Receive (down) cards: arrow + a base line
            "upload" -> { ln(12f, 16f, 12f, 4.5f); ln(12f, 4.5f, 7f, 9.5f); ln(12f, 4.5f, 17f, 9.5f); ln(5f, 20f, 19f, 20f) }
            "download" -> { ln(12f, 3.5f, 12f, 15f); ln(12f, 15f, 7f, 10f); ln(12f, 15f, 17f, 10f); ln(5f, 20f, 19f, 20f) }
            "up" -> { ln(12f, 19f, 12f, 6f); ln(12f, 5.5f, 7f, 10.5f); ln(12f, 5.5f, 17f, 10.5f) }
            "down" -> { ln(12f, 5f, 12f, 18f); ln(12f, 18.5f, 7f, 13.5f); ln(12f, 18.5f, 17f, 13.5f) }
            // ---- Local Chat icons (Phase 2a): line icons that follow the Segoe Fluent ones of the laptop app ----
            "search" -> { g.drawCircle(10.5f * u, 10.5f * u, 6.2f * u, line); ln(15.2f, 15.2f, 19.8f, 19.8f) }
            "more" -> { for (y in floatArrayOf(5.5f, 12f, 18.5f)) g.drawCircle(12f * u, y * u, 1.7f * u, fill) }
            "plus" -> { ln(12f, 5f, 12f, 19f); ln(5f, 12f, 19f, 12f) }
            "close" -> { ln(6f, 6f, 18f, 18f); ln(18f, 6f, 6f, 18f) }
            "send" -> {
                // a paper plane: outline plus the fold line
                val pl = Path().apply { moveTo(4.5f * u, 11.2f * u); lineTo(19.5f * u, 4.5f * u); lineTo(14.8f * u, 19.5f * u); lineTo(11.4f * u, 13.2f * u); close() }
                g.drawPath(pl, line); ln(11.4f, 13.2f, 19.5f, 4.5f)
            }
            "attach" -> {
                // a paperclip, leaning to the right
                g.save(); g.rotate(40f, 12f * u, 12f * u)
                val pc = Path().apply {
                    moveTo(15.5f * u, 7f * u); lineTo(15.5f * u, 16f * u)
                    arcTo(RectF(8.5f * u, 12.5f * u, 15.5f * u, 19.5f * u), 0f, 180f)
                    lineTo(8.5f * u, 6.5f * u)
                    arcTo(RectF(8.5f * u, 4.5f * u, 12.5f * u, 8.5f * u), 180f, 180f)
                    lineTo(12.5f * u, 15.5f * u)
                    arcTo(RectF(10.5f * u, 14.5f * u, 12.5f * u, 16.5f * u), 0f, 180f)
                    lineTo(10.5f * u, 8.5f * u)
                }
                g.drawPath(pc, line); g.restore()
            }
            "lock" -> {
                g.drawRoundRect(RectF(6f * u, 10.5f * u, 18f * u, 20f * u), 2f * u, 2f * u, line)
                val sh = Path().apply { moveTo(8.5f * u, 10.5f * u); lineTo(8.5f * u, 8f * u); arcTo(RectF(8.5f * u, 4.5f * u, 15.5f * u, 11.5f * u), 180f, 180f); lineTo(15.5f * u, 10.5f * u) }
                g.drawPath(sh, line); g.drawCircle(12f * u, 15.2f * u, 1.2f * u, fill)
            }
            "file" -> {
                val d = Path().apply { moveTo(7f * u, 3.5f * u); lineTo(13.5f * u, 3.5f * u); lineTo(18f * u, 8f * u); lineTo(18f * u, 20.5f * u); lineTo(7f * u, 20.5f * u); close() }
                g.drawPath(d, line); ln(13.5f, 3.5f, 13.5f, 8f); ln(13.5f, 8f, 18f, 8f)
            }
            "image" -> {
                g.drawRoundRect(RectF(4f * u, 5f * u, 20f * u, 19f * u), 2f * u, 2f * u, line)
                g.drawCircle(9f * u, 10f * u, 1.4f * u, fill)
                val m = Path().apply { moveTo(4.5f * u, 17f * u); lineTo(9.5f * u, 12.5f * u); lineTo(13f * u, 16f * u); lineTo(15.5f * u, 13.5f * u); lineTo(19.5f * u, 17.5f * u) }
                g.drawPath(m, line)
            }
            "video" -> {
                g.drawRoundRect(RectF(3.5f * u, 6.5f * u, 15.5f * u, 17.5f * u), 2.5f * u, 2.5f * u, line)
                val t = Path().apply { moveTo(15.5f * u, 10.5f * u); lineTo(20.5f * u, 7.5f * u); lineTo(20.5f * u, 16.5f * u); lineTo(15.5f * u, 13.5f * u) }
                g.drawPath(t, line)
            }
            "audio" -> {
                ln(9f, 17.5f, 9f, 6f); ln(9f, 6f, 18f, 4.5f); ln(18f, 4.5f, 18f, 15f)
                g.drawCircle(6.7f * u, 17.5f * u, 2.3f * u, line); g.drawCircle(15.7f * u, 15f * u, 2.3f * u, line)
            }
            "eye" -> {
                val e = Path().apply { moveTo(3f * u, 12f * u); cubicTo(6f * u, 6.5f * u, 18f * u, 6.5f * u, 21f * u, 12f * u); cubicTo(18f * u, 17.5f * u, 6f * u, 17.5f * u, 3f * u, 12f * u); close() }
                g.drawPath(e, line); g.drawCircle(12f * u, 12f * u, 2.8f * u, line)
            }
            "copy" -> {
                g.drawRoundRect(RectF(8.5f * u, 8.5f * u, 19f * u, 19f * u), 2f * u, 2f * u, line)
                val back = Path().apply { moveTo(5.5f * u, 15.5f * u); lineTo(5.5f * u, 7f * u); quadTo(5.5f * u, 5f * u, 7.5f * u, 5f * u); lineTo(15.5f * u, 5f * u) }
                g.drawPath(back, line)
            }
            "retry" -> {
                g.drawArc(RectF(5.5f * u, 5.5f * u, 18.5f * u, 18.5f * u), 30f, 290f, false, line)
                ln(17.2f, 3.8f, 17.2f, 8.2f); ln(17.2f, 8.2f, 12.8f, 8.2f)
            }
            "person" -> {
                g.drawCircle(12f * u, 8.5f * u, 3.6f * u, line)
                g.drawArc(RectF(5.5f * u, 14.5f * u, 18.5f * u, 27.5f * u), 180f, 180f, false, line)
            }
            "people" -> {
                g.drawCircle(9f * u, 8.5f * u, 3f * u, line); g.drawArc(RectF(3f * u, 14f * u, 15f * u, 26f * u), 180f, 180f, false, line)
                g.drawCircle(16.5f * u, 9f * u, 2.6f * u, line); g.drawArc(RectF(13f * u, 14.2f * u, 21f * u, 22f * u), 200f, 140f, false, line)
            }
            "oneview" -> {
                // a dashed circle with a 1: "open once"
                line.pathEffect = DashPathEffect(floatArrayOf(2.6f * u, 2.3f * u), 0f)
                g.drawCircle(12f * u, 12f * u, 8.5f * u, line)
                line.pathEffect = null
                ln(10.2f, 10.4f, 12.4f, 8.8f); ln(12.4f, 8.8f, 12.4f, 15.6f)
            }
            else -> g.drawCircle(12f * u, 12f * u, 3f * u, fill)
        }
    }
}
