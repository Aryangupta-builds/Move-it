package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.os.SystemClock
import android.view.View
import android.widget.LinearLayout
import kotlin.math.abs

/** A vertical column that is never wider than [maxPx]. On a tablet it stays a neat centred column (the parent centres it). */
class MaxWidthLinear(c: Context, private val maxPx: Int) : LinearLayout(c) {
    override fun onMeasure(w: Int, h: Int) {
        val size = MeasureSpec.getSize(w)
        super.onMeasure(if (size > maxPx) MeasureSpec.makeMeasureSpec(maxPx, MeasureSpec.EXACTLY) else w, h)
    }
}

/**
 * Progress ring with the percent in the middle.
 * PROGRESS = blue arc that follows setProgress, DONE = green ring with a tick, ERROR = red ring with a cross, SPIN = waiting (turning arc).
 */
class RingView(c: Context) : View(c) {
    companion object { const val PROGRESS = 0; const val DONE = 1; const val ERROR = 2; const val SPIN = 3 }

    var mode = PROGRESS
        set(v) { field = v; invalidate() }
    private var target = 0f
    private var shown = 0f
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val blue = 0xFF2DD4BF.toInt()
    private val green = 0xFF34D399.toInt()
    private val red = 0xFFF87171.toInt()

    /** 0f..1f. Call on the UI thread. */
    fun setProgress(v: Float) { target = v.coerceIn(0f, 1f); invalidate() }

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val sw = 6 * d
        val size = minOf(width, height).toFloat()
        val cx = width / 2f; val cy = height / 2f; val r = size / 2f - sw * 1.3f
        val box = RectF(cx - r, cy - r, cx + r, cy + r)
        p.style = Paint.Style.STROKE; p.strokeWidth = sw; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND
        p.color = 0x22FFFFFF; g.drawCircle(cx, cy, r, p)
        when (mode) {
            DONE -> {
                p.color = green; g.drawCircle(cx, cy, r, p)
                val s = r * 0.42f
                g.drawPath(Path().apply { moveTo(cx - s, cy + s * 0.05f); lineTo(cx - s * 0.3f, cy + s * 0.7f); lineTo(cx + s, cy - s * 0.65f) }, p)
            }
            ERROR -> {
                p.color = red; g.drawCircle(cx, cy, r, p)
                val s = r * 0.38f
                g.drawLine(cx - s, cy - s, cx + s, cy + s, p); g.drawLine(cx + s, cy - s, cx - s, cy + s, p)
            }
            SPIN -> {
                p.color = 0xFF8B5CF6.toInt()
                g.drawArc(box, (SystemClock.uptimeMillis() % 1400) / 1400f * 360f, 110f, false, p)
                p.color = blue
                g.drawArc(box, (SystemClock.uptimeMillis() % 2100) / 2100f * -360f + 180f, 60f, false, p)
                if (isShown) postInvalidateOnAnimation()
            }
            else -> {
                shown += (target - shown) * 0.18f
                if (abs(target - shown) < 0.002f) shown = target
                p.color = blue
                if (shown > 0f) {
                    p.alpha = 45; p.strokeWidth = sw * 2.2f; g.drawArc(box, -90f, 360f * shown, false, p)   // soft glow
                    p.alpha = 255; p.strokeWidth = sw; g.drawArc(box, -90f, 360f * shown, false, p)
                }
                p.style = Paint.Style.FILL; p.color = 0xFFFFFFFF.toInt(); p.textAlign = Paint.Align.CENTER; p.typeface = Typeface.create("sans-serif-light", Typeface.NORMAL); p.textSize = size * 0.24f
                g.drawText("${(shown * 100).toInt()}%", cx, cy - (p.descent() + p.ascent()) / 2, p)
                if (shown != target && isShown) postInvalidateOnAnimation()
            }
        }
    }
}
