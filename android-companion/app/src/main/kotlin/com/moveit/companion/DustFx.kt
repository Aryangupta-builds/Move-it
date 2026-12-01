package com.moveit.companion

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.os.SystemClock
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import java.util.Random
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.sqrt

/**
 * "Dust" hand-over between two screens (motion taken from the 60fps reference shots):
 *  - RISE  = a finished amount turns to dust that floats up and thins out at the top edge (transfer completed)
 *  - SWEEP = the card crumbles to dust from left to right (transfer cancelled / pocket closed)
 * The target view is copied once into a bitmap, cut into small cells, and every cell flies on its own path.
 * Plain Canvas, no libraries, no image files. At most about 3200 cells, so weak phones stay smooth.
 */
object DustFx {
    const val SWEEP = 0
    const val RISE = 1
    const val GATHER = 2   // reverse: loose dust flies in from above and forms the card (files arrived)

    /** Files arrived: the dust gathers into [target] (the opposite of [dissolve]). The caller keeps the target invisible (alpha 0) until onEnd. */
    fun gather(host: FrameLayout, target: View, onEnd: () -> Unit): Boolean = dissolve(host, target, GATHER, 1f, onEnd)

    /** Returns false when it could not start (view too small, no memory): the caller then just shows the next screen. */
    fun dissolve(host: FrameLayout, target: View, mode: Int, startScale: Float = 1f, onEnd: () -> Unit): Boolean {
        val w = target.width; val h = target.height
        if (w < 8 || h < 8 || host.width < 8) return false
        val bmp = try { Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888) } catch (e: Throwable) { return false }
        try { target.draw(Canvas(bmp)) } catch (e: Throwable) { bmp.recycle(); return false }
        val a = IntArray(2); val b = IntArray(2)
        target.getLocationInWindow(a); host.getLocationInWindow(b)
        var src = bmp; var ox = (a[0] - b[0]).toFloat(); var oy = (a[1] - b[1]).toFloat()
        if (startScale < 0.99f) {   // the card was shrunk first (cancel): the dust starts from the smaller card, around its centre
            val nw = (w * startScale).toInt().coerceAtLeast(8); val nh = (h * startScale).toInt().coerceAtLeast(8)
            try { src = Bitmap.createScaledBitmap(bmp, nw, nh, true); ox += (w - nw) / 2f; oy += (h - nh) / 2f } catch (e: Throwable) { src = bmp }
        }
        val v = DustView(host.context, src, ox, oy, mode, host.width.toFloat(), onEnd)
        if (src !== bmp) src.recycle()
        bmp.recycle()
        host.addView(v, FrameLayout.LayoutParams(-1, -1))
        return true
    }
}

private class DustView(c: Context, bmp: Bitmap, private val ox: Float, private val oy: Float, private val mode: Int, hostW: Float, private val done: () -> Unit) : View(c) {
    private val n: Int
    private val px: FloatArray
    private val py: FloatArray
    private val col: IntArray
    private val delay: FloatArray
    private val life: FloatArray
    private val dx: FloatArray      // total sideways travel (px)
    private val dy: FloatArray      // total vertical travel (px)
    private val cell: Float
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private var t0 = 0L
    private var finished = false

    init {
        val d = c.resources.displayMetrics.density
        val w = bmp.width; val h = bmp.height
        val step = max(2, ceil(sqrt(w.toDouble() * h / 3200.0)).toInt())
        val gx = (w + step - 1) / step; val gy = (h + step - 1) / step
        val cap = gx * gy
        val x = FloatArray(cap); val y = FloatArray(cap); val cl = IntArray(cap)
        val dl = FloatArray(cap); val lf = FloatArray(cap); val tx = FloatArray(cap); val ty = FloatArray(cap)
        val r = Random()
        var k = 0
        for (j in 0 until gy) for (i in 0 until gx) {
            val sx = minOf(w - 1, i * step + step / 2); val sy = minOf(h - 1, j * step + step / 2)
            val p = bmp.getPixel(sx, sy)
            if (Color.alpha(p) < 24) continue
            x[k] = sx.toFloat(); y[k] = sy.toFloat(); cl[k] = p
            lf[k] = 0.75f + r.nextFloat() * 0.35f
            if (mode == DustFx.SWEEP) {
                dl[k] = (sx.toFloat() / w) * 0.5f + r.nextFloat() * 0.12f           // the front moves from left to right
                tx[k] = (50f + r.nextFloat() * 190f) * d; ty[k] = (r.nextFloat() - 0.75f) * 150f * d
            } else if (mode == DustFx.GATHER) {
                dl[k] = r.nextFloat() * 0.35f + (1f - sy.toFloat() / h) * 0.1f
                tx[k] = (r.nextFloat() - 0.5f) * 150f * d; ty[k] = -(140f + r.nextFloat() * 380f) * d   // start offset: above the card
            } else {
                dl[k] = r.nextFloat() * 0.4f + (sy.toFloat() / h) * 0.12f            // loose, a little earlier at the top
                val toMid = (hostW / 2f - (ox + sx)) * 0.35f                        // drifts slightly towards the middle, like the shot
                tx[k] = toMid + (r.nextFloat() - 0.5f) * 120f * d; ty[k] = -(150f + r.nextFloat() * 430f) * d
            }
            k++
        }
        n = k; px = x; py = y; col = cl; delay = dl; life = lf; dx = tx; dy = ty; cell = step.toFloat()
    }

    override fun onDraw(g: Canvas) {
        if (t0 == 0L) t0 = SystemClock.uptimeMillis()
        val el = (SystemClock.uptimeMillis() - t0) / 1000f
        var alive = false
        for (i in 0 until n) {
            if (mode == DustFx.GATHER) {
                val gp = el - delay[i]
                if (gp < 0f) { alive = true; continue }
                val gu = gp / life[i]
                if (gu >= 1f) { paint.color = col[i]; g.drawRect(ox + px[i], oy + py[i], ox + px[i] + cell, oy + py[i] + cell, paint); continue }
                alive = true
                val ge = 1f - (1f - gu) * (1f - gu) * (1f - gu)
                val gs = cell * (0.55f + 0.45f * gu)
                paint.color = (col[i] and 0x00FFFFFF) or ((Color.alpha(col[i]) * minOf(1f, gu * 2f)).toInt().coerceIn(0, 255) shl 24)
                val gx = ox + px[i] + dx[i] * (1f - ge); val gy = oy + py[i] + dy[i] * (1f - ge)
                g.drawRect(gx, gy, gx + gs, gy + gs, paint)
                continue
            }
            val p = el - delay[i]
            if (p < 0f) {   // not moving yet: still part of the picture
                paint.color = col[i]
                g.drawRect(ox + px[i], oy + py[i], ox + px[i] + cell, oy + py[i] + cell, paint)
                alive = true; continue
            }
            val u = p / life[i]
            if (u >= 1f) continue
            alive = true
            val e = 1f - (1f - u) * (1f - u)    // ease-out: fast start, floats to a stop
            val a = Math.pow((1f - u).toDouble(), 1.4).toFloat()
            val s = cell * (1f - 0.5f * u)
            paint.color = (col[i] and 0x00FFFFFF) or ((Color.alpha(col[i]) * a).toInt().coerceIn(0, 255) shl 24)
            val cx = ox + px[i] + dx[i] * e; val cy = oy + py[i] + dy[i] * e
            g.drawRect(cx, cy, cx + s, cy + s, paint)
        }
        if (alive) postInvalidateOnAnimation() else finish()
    }

    private fun finish() {
        if (finished) return
        finished = true
        (parent as? ViewGroup)?.removeView(this)
        done()
    }
}
