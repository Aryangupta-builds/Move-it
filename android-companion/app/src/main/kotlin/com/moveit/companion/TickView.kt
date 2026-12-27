package com.moveit.companion

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PathMeasure
import android.view.View
import android.view.animation.DecelerateInterpolator

/**
 * The "transfer complete" mark: a plain green circle that draws itself, then a green tick that draws itself.
 * Nothing else: no dust, no particles, no confetti. Plays once when the view is shown.
 */
class TickView(c: Context, private val green: Int = 0xFF22C55E.toInt()) : View(c) {
    private val ring = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; color = green }
    private val tick = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND; color = green }
    private val tickPath = Path()
    private var tickLen = 1f
    private val measure = PathMeasure()
    private var p = 0f   // 0..1 whole animation: first 55% the circle, the rest the tick
    private var anim: ValueAnimator? = null
    private val seg = Path()   // the part of the tick drawn so far, reused every frame

    override fun onSizeChanged(w: Int, h: Int, ow: Int, oh: Int) {
        val s = minOf(w, h).toFloat()
        ring.strokeWidth = s * 0.06f; tick.strokeWidth = s * 0.075f
        tickPath.reset()
        tickPath.moveTo(w / 2f - s * 0.20f, h / 2f + s * 0.01f)
        tickPath.lineTo(w / 2f - s * 0.06f, h / 2f + s * 0.15f)
        tickPath.lineTo(w / 2f + s * 0.22f, h / 2f - s * 0.14f)
        measure.setPath(tickPath, false); tickLen = measure.length
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        anim?.cancel()
        if (reducedMotion(context)) { p = 1f; invalidate(); return }
        anim = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 750L; interpolator = DecelerateInterpolator(1.4f)
            addUpdateListener { p = it.animatedValue as Float; invalidate() }
            start()
        }
    }

    override fun onDetachedFromWindow() { anim?.cancel(); super.onDetachedFromWindow() }

    override fun onDraw(g: Canvas) {
        val s = minOf(width, height).toFloat(); val cx = width / 2f; val cy = height / 2f
        val r = s / 2f - ring.strokeWidth
        val circleP = (p / 0.55f).coerceIn(0f, 1f)
        g.drawArc(cx - r, cy - r, cx + r, cy + r, -90f, 360f * circleP, false, ring)
        val tp = ((p - 0.55f) / 0.45f).coerceIn(0f, 1f)
        if (tp > 0f) {
            seg.rewind()
            measure.getSegment(0f, tickLen * tp, seg, true)
            g.drawPath(seg, tick)
        }
    }
}
