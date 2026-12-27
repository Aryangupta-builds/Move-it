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
class MaxWidthLinear(c: Context, var maxPx: Int) : LinearLayout(c) {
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

    var onDark = false   // true on the black dim screen: white text, light track
    var mode = PROGRESS
        set(v) { field = v; invalidate() }
    private var target = 0f
    private var shown = 0f
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val blue = 0xFF2563EB.toInt()
    private val green = 0xFF16A34A.toInt()
    private val red = 0xFFDC2626.toInt()
    // made once: nothing is allocated inside onDraw
    private val box = RectF()
    private val fill = RectF()
    private val mark = Path()
    private var light: android.graphics.LinearGradient? = null
    private val lightAt = android.graphics.Matrix()
    private var lastFrame = 0L
    private var label = "0%"; private var labelFor = 0
    private val medium = Typeface.create("sans-serif-medium", Typeface.NORMAL)

    /** 0f..1f. Call on the UI thread. */
    fun setProgress(v: Float) { target = v.coerceIn(0f, 1f); invalidate() }

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val sw = 6 * d
        val size = minOf(width, height).toFloat()
        val cx = width / 2f; val cy = height / 2f; val r = size / 2f - sw * 1.3f
        box.set(cx - r, cy - r, cx + r, cy + r)
        p.style = Paint.Style.STROKE; p.strokeWidth = sw; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND
        p.color = if (onDark) 0x33FFFFFF else Theme.track
        if (mode != PROGRESS) g.drawCircle(cx, cy, r, p)
        when (mode) {
            DONE -> {
                p.color = green; g.drawCircle(cx, cy, r, p)
                val s = r * 0.42f
                mark.rewind(); mark.moveTo(cx - s, cy + s * 0.05f); mark.lineTo(cx - s * 0.3f, cy + s * 0.7f); mark.lineTo(cx + s, cy - s * 0.65f)
                g.drawPath(mark, p)
            }
            ERROR -> {
                p.color = red; g.drawCircle(cx, cy, r, p)
                val s = r * 0.38f
                g.drawLine(cx - s, cy - s, cx + s, cy + s, p); g.drawLine(cx + s, cy - s, cx - s, cy + s, p)
            }
            SPIN -> {
                p.color = 0xFF06B6D4.toInt()
                g.drawArc(box, (SystemClock.uptimeMillis() % 1400) / 1400f * 360f, 110f, false, p)
                p.color = blue
                g.drawArc(box, (SystemClock.uptimeMillis() % 2100) / 2100f * -360f + 180f, 60f, false, p)
                if (isShown) postInvalidateOnAnimation()
            }
            else -> {
                // a large number over a thick bar; a soft light runs along the filled part so a slow file still looks alive
                val now = SystemClock.uptimeMillis()
                val dt = if (lastFrame == 0L) 16f else minOf(now - lastFrame, 50L).toFloat()
                lastFrame = now
                shown += (target - shown) * (1f - Math.pow(0.82, dt / 16.7).toFloat())   // the same glide at 60 and 120 Hz
                if (abs(target - shown) < 0.002f) shown = target
                val h = 16 * d; val left = 4 * d; val right = width - 4 * d; val top = height - h - 8 * d
                p.style = Paint.Style.FILL; p.color = if (onDark) 0x33FFFFFF else Theme.track
                fill.set(left, top, right, top + h); g.drawRoundRect(fill, h / 2, h / 2, p)
                if (shown > 0f) {
                    val end = left + maxOf(h, (right - left) * shown)
                    fill.set(left, top, end, top + h)
                    p.color = blue; g.drawRoundRect(fill, h / 2, h / 2, p)
                    if (shown < 1f) {
                        val w = 80 * d
                        val x = left - w + (SystemClock.uptimeMillis() % 1600) / 1600f * (end - left + w)
                        val shine = light ?: android.graphics.LinearGradient(0f, 0f, w, 0f, intArrayOf(0x00FFFFFF, 0x66FFFFFF, 0x00FFFFFF), null, android.graphics.Shader.TileMode.CLAMP).also { light = it }
                        lightAt.setTranslate(x, 0f); shine.setLocalMatrix(lightAt); p.shader = shine
                        g.drawRoundRect(fill, h / 2, h / 2, p); p.shader = null
                    }
                }
                p.color = if (onDark) 0xFFFFFFFF.toInt() else Theme.ink; p.textAlign = Paint.Align.CENTER
                p.typeface = medium; p.textSize = minOf(56 * d, top * 0.75f)
                val pct = (shown * 100).toInt(); if (pct != labelFor) { labelFor = pct; label = "$pct%" }
                g.drawText(label, cx, top / 2f - (p.descent() + p.ascent()) / 2, p)
                if (shown < 1f && isShown) postInvalidateOnAnimation()
            }
        }
    }
}


/** Four-step progress: Connect, Pair Devices, Select Data, Transfer. step = current step 1..4 (5 = everything done). */
class StepsView(c: Context) : View(c) {
    var step = 1
        set(v) { field = v; invalidate() }
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val names = arrayOf("Connect", "Pair Devices", "Select Data", "Transfer")
    private val blue = 0xFF2563EB.toInt()
    private val grey get() = Theme.stepOff
    private val ink get() = Theme.ink
    private val mute get() = Theme.mute
    private val white = 0xFFFFFFFF.toInt()

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val n = 4; val w = width.toFloat(); val r = 12 * d; val cy = r + 4 * d
        for (i in 0 until n) {
            val cx = w * (i + 0.5f) / n
            if (i < n - 1) {
                val nx = w * (i + 1.5f) / n
                p.style = Paint.Style.STROKE; p.strokeWidth = 2 * d; p.strokeCap = Paint.Cap.BUTT; p.color = if (i + 1 < step) blue else grey
                g.drawLine(cx + r + 4 * d, cy, nx - r - 4 * d, cy, p)
            }
            val s = i + 1
            val done = s < step; val cur = s == step
            p.style = Paint.Style.FILL; p.color = if (done) blue else Theme.solid; g.drawCircle(cx, cy, r, p)
            p.style = Paint.Style.STROKE; p.strokeWidth = (if (cur) 2.5f else 1.5f) * d; p.color = if (done || cur) blue else grey; g.drawCircle(cx, cy, r, p)
            if (done) {
                p.color = white; p.strokeWidth = 2.2f * d; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND
                g.drawPath(Path().apply { moveTo(cx - r * 0.38f, cy + r * 0.02f); lineTo(cx - r * 0.1f, cy + r * 0.32f); lineTo(cx + r * 0.42f, cy - r * 0.3f) }, p)
            } else {
                p.style = Paint.Style.FILL; p.color = if (cur) blue else mute; p.textAlign = Paint.Align.CENTER; p.textSize = 12 * d
                p.typeface = Typeface.create("sans-serif-medium", Typeface.BOLD)
                g.drawText(s.toString(), cx, cy - (p.descent() + p.ascent()) / 2, p)
            }
            p.style = Paint.Style.FILL; p.textAlign = Paint.Align.CENTER; p.textSize = 11 * d
            p.typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL); p.color = if (cur) ink else mute
            g.drawText(names[i], cx, cy + r + 16 * d, p)
        }
    }
}

/** Phone ---- laptop picture. state: 0 waiting, 1 connecting (moving dots), 2 connected (green tick), 3 problem (red cross). */
class LinkView(c: Context) : View(c) {
    var state = 0
        set(v) { field = v; invalidate() }
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val w = width.toFloat(); val h = height.toFloat(); val cy = h / 2f
        val col = when (state) { 2 -> 0xFF16A34A.toInt(); 3 -> 0xFFDC2626.toInt(); 1 -> 0xFF2563EB.toInt(); else -> 0xFF8A97AB.toInt() }
        p.color = col; p.strokeCap = Paint.Cap.ROUND; p.strokeJoin = Paint.Join.ROUND
        val px = w * 0.2f
        p.style = Paint.Style.STROKE; p.strokeWidth = 2.2f * d
        g.drawRoundRect(RectF(px - 14 * d, cy - 25 * d, px + 14 * d, cy + 25 * d), 6 * d, 6 * d, p)
        p.style = Paint.Style.FILL; g.drawCircle(px, cy + 19 * d, 1.8f * d, p)
        val lx = w * 0.8f
        p.style = Paint.Style.STROKE
        g.drawRoundRect(RectF(lx - 32 * d, cy - 22 * d, lx + 32 * d, cy + 12 * d), 4 * d, 4 * d, p)
        p.style = Paint.Style.FILL
        g.drawRoundRect(RectF(lx - 42 * d, cy + 16 * d, lx + 42 * d, cy + 20 * d), 2 * d, 2 * d, p)
        val x1 = px + 26 * d; val x2 = lx - 46 * d
        if (state == 2) {
            p.style = Paint.Style.STROKE; p.strokeWidth = 2.5f * d; g.drawLine(x1, cy, x2, cy, p)
        } else {
            val gap = 12 * d
            val shift = if (state == 1) (SystemClock.uptimeMillis() % 900) / 900f * gap else 0f
            var x = x1 + shift
            p.style = Paint.Style.FILL
            while (x < x2) { g.drawCircle(x, cy, 2.2f * d, p); x += gap }
        }
        if (state == 2 || state == 3) {
            val mx = (x1 + x2) / 2f
            p.style = Paint.Style.FILL; p.color = col; g.drawCircle(mx, cy, 12 * d, p)
            p.style = Paint.Style.STROKE; p.strokeWidth = 2.2f * d; p.color = 0xFFFFFFFF.toInt()
            if (state == 2) g.drawPath(Path().apply { moveTo(mx - 5 * d, cy); lineTo(mx - 1.5f * d, cy + 4 * d); lineTo(mx + 5.5f * d, cy - 4 * d) }, p)
            else { g.drawLine(mx - 4.5f * d, cy - 4.5f * d, mx + 4.5f * d, cy + 4.5f * d, p); g.drawLine(mx + 4.5f * d, cy - 4.5f * d, mx - 4.5f * d, cy + 4.5f * d, p) }
        }
        if (state == 1 && isShown) postInvalidateOnAnimation()
    }
}
