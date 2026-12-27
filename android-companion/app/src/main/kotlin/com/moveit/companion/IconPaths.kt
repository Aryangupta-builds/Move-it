package com.moveit.companion

import android.graphics.Path
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

/**
 * The line icons of Settings (and wherever the same names are used), on a 24 x 24 grid, 1.75 stroke, round caps and joins.
 * Commands: M x y (move), L x y (line), Q (quadratic, 4 numbers), C (cubic, 6), Z (close), O cx cy r (circle),
 * R left top right bottom radius (rounded box), D cx cy r (filled dot).
 */
internal object IconPaths {
    private val defs = mapOf(
        "home" to "M 3.25 10.75 L 12 3.5 L 20.75 10.75 M 5.5 9.25 L 5.5 18.5 Q 5.5 20.25 7.25 20.25 L 16.75 20.25 Q 18.5 20.25 18.5 18.5 L 18.5 9.25 M 9.75 20.25 L 9.75 15.5 Q 9.75 14.25 11 14.25 L 13 14.25 Q 14.25 14.25 14.25 15.5 L 14.25 20.25",
        "phone" to "R 6.25 2.75 17.75 21.25 3 M 10.5 5.5 L 13.5 5.5 M 10.25 18.25 L 13.75 18.25",
        "usb" to "R 6.25 9.25 17.75 21.25 2.75 M 8.5 9.25 L 8.5 4 Q 8.5 2.75 9.75 2.75 L 14.25 2.75 Q 15.5 2.75 15.5 4 L 15.5 9.25 D 10.6 6 0.85 D 13.4 6 0.85 M 10 15.25 L 14 15.25",
        "globe" to "O 12 12 9 M 12 3 C 9.4 5.4 8 8.5 8 12 C 8 15.5 9.4 18.6 12 21 C 14.6 18.6 16 15.5 16 12 C 16 8.5 14.6 5.4 12 3 M 3 12 L 21 12",
        "up" to "O 12 12 9 M 12 16.5 L 12 7.75 M 8.25 11.5 L 12 7.75 L 15.75 11.5",
        "sun" to "O 12 12 4 M 12 2.75 L 12 5 M 12 19 L 12 21.25 M 2.75 12 L 5 12 M 19 12 L 21.25 12 M 5.45 5.45 L 7.05 7.05 M 16.95 16.95 L 18.55 18.55 M 5.45 18.55 L 7.05 16.95 M 16.95 7.05 L 18.55 5.45",
        "sliders" to "M 3.5 6 L 13.25 6 O 15.5 6 2.25 M 17.75 6 L 20.5 6 M 3.5 12 L 6.25 12 O 8.5 12 2.25 M 10.75 12 L 20.5 12 M 3.5 18 L 12.25 18 O 14.5 18 2.25 M 16.75 18 L 20.5 18",
        "download" to "M 12 3.25 L 12 14.75 M 7.5 10.25 L 12 14.75 L 16.5 10.25 M 3.75 15 L 3.75 18 Q 3.75 20.5 6.25 20.5 L 17.75 20.5 Q 20.25 20.5 20.25 18 L 20.25 15",
        "upload" to "M 12 14.75 L 12 3.25 M 7.5 7.75 L 12 3.25 L 16.5 7.75 M 3.75 15 L 3.75 18 Q 3.75 20.5 6.25 20.5 L 17.75 20.5 Q 20.25 20.5 20.25 18 L 20.25 15",
        "bell" to "M 4.25 17 Q 6.25 15.5 6.25 12.75 L 6.25 10 C 6.25 6.75 8.75 4.25 12 4.25 C 15.25 4.25 17.75 6.75 17.75 10 L 17.75 12.75 Q 17.75 15.5 19.75 17 Q 20.25 17.75 19.25 17.75 L 4.75 17.75 Q 3.75 17.75 4.25 17 Z M 12 2.5 L 12 4.25 M 9.75 20 C 10.75 21.75 13.25 21.75 14.25 20",
        "transfers" to "M 8 19.75 L 8 4.75 M 4 8.75 L 8 4.75 L 12 8.75 M 16 4.25 L 16 19.25 M 12 15.25 L 16 19.25 L 20 15.25",
        "shield" to "M 12 2.75 C 14.4 4.5 16.9 5.5 19.5 5.75 L 19.5 11.5 C 19.5 16.25 16.5 19.6 12 21.25 C 7.5 19.6 4.5 16.25 4.5 11.5 L 4.5 5.75 C 7.1 5.5 9.6 4.5 12 2.75 Z M 8.5 11.75 L 11 14.25 L 15.75 9.5",
        "devices" to "M 12.5 15.75 L 6 15.75 Q 4.25 15.75 4.25 14 L 4.25 6.25 Q 4.25 4.5 6 4.5 L 17 4.5 Q 18.75 4.5 18.75 6.25 L 18.75 7.5 M 2.75 19.25 L 12.5 19.25 R 15 10.25 21.25 20.5 1.75 M 17.5 17.75 L 18.75 17.75",
        "laptop" to "R 4.5 4.75 19.5 15.5 2 M 2.5 19 L 21.5 19",
        "info" to "O 12 12 9 M 12 11 L 12 16.5 D 12 7.75 1.15",
        "folder" to "M 3 7 Q 3 4.75 5.25 4.75 L 8.75 4.75 Q 9.75 4.75 10.4 5.5 L 11.75 7 L 18.75 7 Q 21 7 21 9.25 L 21 17 Q 21 19.25 18.75 19.25 L 5.25 19.25 Q 3 19.25 3 17 Z",
        "trash" to "M 3.75 6.25 L 20.25 6.25 M 9 6.25 L 9 4.75 Q 9 3.25 10.5 3.25 L 13.5 3.25 Q 15 3.25 15 4.75 L 15 6.25 M 5.75 6.25 L 6.75 18.75 Q 6.9 20.75 8.9 20.75 L 15.1 20.75 Q 17.1 20.75 17.25 18.75 L 18.25 6.25 M 10 10.5 L 10 16.5 M 14 10.5 L 14 16.5",
        "chevron" to "M 9.25 5.5 L 15.75 12 L 9.25 18.5"
    )

    fun has(kind: String) = kind in defs || kind == "settings" || kind == "gear"

    /** adds the outline to [line] and the filled parts to [dot], scaled by [u] (= size / 24) */
    fun build(kind: String, u: Float, line: Path, dot: Path) {
        if (kind == "settings" || kind == "gear") { gear(u, line); return }
        val t = defs[kind]?.split(' ') ?: return
        var i = 0
        fun n() = t[++i].toFloat() * u
        while (i < t.size) {
            when (t[i]) {
                "M" -> line.moveTo(n(), n())
                "L" -> line.lineTo(n(), n())
                "Q" -> line.quadTo(n(), n(), n(), n())
                "C" -> line.cubicTo(n(), n(), n(), n(), n(), n())
                "Z" -> line.close()
                "O" -> line.addCircle(n(), n(), n(), Path.Direction.CW)
                "D" -> dot.addCircle(n(), n(), n(), Path.Direction.CW)
                "R" -> { val l = n(); val top = n(); val r = n(); val b = n(); val c = n(); line.addRoundRect(l, top, r, b, c, c, Path.Direction.CW) }
            }
            i++
        }
    }

    // eight flat teeth around a ring with a round hole (the corners are softened by the paint's CornerPathEffect)
    private fun gear(u: Float, line: Path) {
        for (k in 0 until 8) {
            val a = k * PI / 4
            val pts = arrayOf(a - 0.29 to 7.1, a - 0.17 to 9.4, a + 0.17 to 9.4, a + 0.29 to 7.1)
            for ((j, p) in pts.withIndex()) {
                val x = ((12 + p.second * cos(p.first)) * u).toFloat(); val y = ((12 + p.second * sin(p.first)) * u).toFloat()
                if (k == 0 && j == 0) line.moveTo(x, y) else line.lineTo(x, y)
            }
        }
        line.close()
        line.addCircle(12 * u, 12 * u, 3.1f * u, Path.Direction.CW)
    }
}
