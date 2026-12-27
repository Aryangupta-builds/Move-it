package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.drawable.GradientDrawable

/**
 * A Liquid Glass surface: the translucent fill of a GradientDrawable plus the Windows "GlassRim" (App.xaml), a 1 dp border
 * that fades from a bright top edge to a faint bottom edge. Calling [setStroke] replaces the rim with a plain border;
 * set [rim] = true to get the rim back.
 */
internal class GlassRect(density: Float, radiusPx: Float, private val topOnly: Boolean, private val top: Int, private val bottom: Int) : GradientDrawable() {
    var rim = true
        set(v) { field = v; invalidateSelf() }
    private val radius = radiusPx
    private val line = density.toInt().coerceAtLeast(1).toFloat()
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = line }
    private val path = Path()
    private val rect = RectF()

    init {
        if (topOnly) cornerRadii = floatArrayOf(radiusPx, radiusPx, radiusPx, radiusPx, 0f, 0f, 0f, 0f) else cornerRadius = radiusPx
    }

    override fun setStroke(width: Int, color: Int) { rim = false; super.setStroke(width, color) }

    // the path and the gradient are made when the size changes, never inside draw()
    override fun onBoundsChange(r: Rect) {
        super.onBoundsChange(r)
        rect.set(r); rect.inset(line / 2f, line / 2f)
        path.reset()
        val b = if (topOnly) 0f else radius
        path.addRoundRect(rect, floatArrayOf(radius, radius, radius, radius, b, b, b, b), Path.Direction.CW)
        paint.shader = LinearGradient(0f, r.top.toFloat(), 0f, r.bottom.toFloat(), top, bottom, Shader.TileMode.CLAMP)
    }

    override fun draw(canvas: Canvas) {
        super.draw(canvas)
        if (rim) canvas.drawPath(path, paint)
    }
}

/** a card / sheet surface: glass with the rim when Liquid Glass is on, otherwise a solid fill with a 1 dp hairline */
internal fun Theme.surface(c: Context, fill: Int, radiusDp: Int, topOnly: Boolean = false): GradientDrawable {
    val d = c.resources.displayMetrics.density
    val r = (radiusDp * d).toInt().toFloat()
    val g: GradientDrawable =
        if (glass) GlassRect(d, r, topOnly, if (dark) 0x40FFFFFF else 0x99FFFFFF.toInt(), if (dark) 0x12FFFFFF else 0x1F000000)
        else GradientDrawable().apply {
            if (topOnly) cornerRadii = floatArrayOf(r, r, r, r, 0f, 0f, 0f, 0f) else cornerRadius = r
            setStroke(d.toInt().coerceAtLeast(1), line)
        }
    g.setColor(fill)
    return g
}
