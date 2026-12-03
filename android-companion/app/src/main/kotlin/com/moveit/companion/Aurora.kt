package com.moveit.companion

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.PorterDuff
import android.graphics.PorterDuffColorFilter
import android.graphics.RadialGradient
import android.graphics.Shader
import android.os.SystemClock
import android.provider.Settings
import android.view.View
import java.util.Random
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

/**
 * The app background, ported from the Windows app (AuroraBg.xaml.cs + ParticleFlow.xaml.cs):
 *  - three very soft colour clouds (real radial gradients with a gaussian fall-off, no hard edges) that drift slowly,
 *    deep blue / violet / cyan in dark mode, pastel in light mode (same colours, positions and speeds as AuroraBg)
 *  - IDLE / OK / BAD change the clouds smoothly (blue-violet, green, red), like ParticleFlow's Blue / Green / Red palettes
 *  - a few tiny glowing dust particles float up slowly; while [flow] is true they fly in from the top edge towards [focusY]
 * Cheap on purpose (old phones): 3 gradient draws, at most ~22 idle dots, redraw about 30 times a second, nothing runs while the
 * view is hidden or the window has no focus, and with "remove animations" on the picture is still (no drift, no dots).
 */
class AuroraView(c: Context) : View(c) {
    companion object { const val IDLE = 0; const val OK = 1; const val BAD = 2 }

    var mode = IDLE
        set(v) { field = v; invalidate() }
    var flow = false
    var focusY = 0.40f   // where the particles fly to, as a fraction of the screen height

    private class Dot { var x = 0f; var y = 0f; var sx = 0f; var sy = 0f; var tx = 0f; var ty = 0f; var vx = 0f; var vy = 0f; var age = 0f; var life = 1f; var size = 1f; var col = 0; var conv = false }

    // one cloud: colour slot, peak opacity (dark / light), anchor x / y and size (fractions), drift in dp, seconds for one round trip (AuroraBg.Build)
    private class Cloud(val slot: Int, val peakDark: Float, val peakLight: Float, val ax: Float, val ay: Float, val size: Float, val dx: Float, val dy: Float, val secs: Float)
    private val clouds = arrayOf(
        Cloud(0, 0.45f, 0.60f, 0.10f, 0.10f, 1.00f, 70f, 40f, 18f),
        Cloud(1, 0.40f, 0.50f, 0.55f, 1.05f, 0.95f, -60f, 50f, 22f),
        Cloud(2, 0.28f, 0.50f, 0.98f, 0.45f, 0.85f, 40f, -50f, 26f)
    )

    // cloud colours per mode: [mode][theme 0 = dark, 1 = light][slot]
    private fun rgb(r: Int, g: Int, b: Int) = Color.rgb(r, g, b)
    private val palette: Array<Array<IntArray>> = arrayOf(
        arrayOf(intArrayOf(rgb(30, 100, 255), rgb(110, 70, 255), rgb(0, 170, 255)), intArrayOf(rgb(120, 170, 255), rgb(190, 160, 255), rgb(130, 220, 255))),
        arrayOf(intArrayOf(rgb(16, 185, 129), rgb(45, 212, 191), rgb(52, 211, 153)), intArrayOf(rgb(110, 220, 170), rgb(130, 230, 210), rgb(150, 230, 190))),
        arrayOf(intArrayOf(rgb(239, 68, 68), rgb(249, 115, 22), rgb(244, 63, 94)), intArrayOf(rgb(250, 150, 150), rgb(252, 190, 130), rgb(250, 160, 180)))
    )
    // dust colours (ParticleFlow.DotCols)
    private val dust: Array<IntArray> = arrayOf(
        intArrayOf(rgb(153, 246, 228), rgb(196, 181, 253), rgb(147, 197, 253), rgb(251, 182, 217)),
        intArrayOf(rgb(52, 211, 153), rgb(110, 231, 183), rgb(125, 211, 252), rgb(167, 243, 208)),
        intArrayOf(rgb(248, 113, 113), rgb(251, 146, 60), rgb(244, 63, 94), rgb(252, 165, 165))
    )

    private val cur = IntArray(3) { palette[0][if (Theme.dark) 0 else 1][it] }
    private val filters = arrayOfNulls<PorterDuffColorFilter>(3)
    private val filterCol = IntArray(3)
    private val blob = Paint(Paint.ANTI_ALIAS_FLAG)
    private val dotPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val dots = ArrayList<Dot>()
    private val rnd = Random()
    private val reduced = try { Settings.Global.getFloat(c.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f } catch (e: Exception) { false }
    private var last = 0L
    private var acc = 0f
    private var clock = 0f
    private var unit: RadialGradient? = null   // white centre fading out with a gaussian-like fall-off; tinted per cloud with a colour filter

    private fun lerp(a: Int, b: Int, k: Float): Int {
        val r = (Color.red(a) + (Color.red(b) - Color.red(a)) * k).toInt()
        val g = (Color.green(a) + (Color.green(b) - Color.green(a)) * k).toInt()
        val bl = (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * k).toInt()
        return Color.rgb(r, g, bl)
    }

    private fun spawn(w: Float, h: Float, d: Float) {
        val o = Dot()
        val set = dust[mode]
        o.col = if (Theme.dark) set[rnd.nextInt(set.size)] else lerp(set[rnd.nextInt(set.size)], cur[rnd.nextInt(3)], 0.55f)
        o.size = (1.1f + rnd.nextFloat() * 1.9f) * d
        if (flow) {
            o.conv = true
            o.sx = rnd.nextFloat() * w; o.sy = -8f * d
            o.tx = w / 2f + (rnd.nextFloat() - 0.5f) * w * 0.18f; o.ty = h * focusY + (rnd.nextFloat() - 0.5f) * h * 0.06f
            o.life = 1.5f + rnd.nextFloat() * 1.1f
        } else {
            o.x = rnd.nextFloat() * w; o.y = h * (0.15f + rnd.nextFloat() * 0.85f)
            o.vx = (rnd.nextFloat() - 0.5f) * 10f * d; o.vy = -(6f + rnd.nextFloat() * 14f) * d
            o.life = 5f + rnd.nextFloat() * 4f
        }
        dots.add(o)
    }

    private fun tint(i: Int): PorterDuffColorFilter {
        if (filters[i] == null || filterCol[i] != cur[i]) { filters[i] = PorterDuffColorFilter(cur[i], PorterDuff.Mode.SRC_IN); filterCol[i] = cur[i] }
        return filters[i]!!
    }

    // gaussian-like fall-off, same stops as Fx.Blob on Windows: 1, .62, .30, .09, 0 at 0, .25, .5, .75, 1
    private fun unitGradient(): RadialGradient = unit ?: RadialGradient(
        0f, 0f, 1000f,
        intArrayOf(0xFFFFFFFF.toInt(), 0x9EFFFFFF.toInt(), 0x4DFFFFFF, 0x17FFFFFF, 0x00FFFFFF),
        floatArrayOf(0f, 0.25f, 0.5f, 0.75f, 1f), Shader.TileMode.CLAMP
    ).also { unit = it }

    private fun cloud(g: Canvas, i: Int, cx: Float, cy: Float, radius: Float, alpha: Float) {
        blob.shader = unitGradient(); blob.colorFilter = tint(i); blob.alpha = (alpha * 255).toInt().coerceIn(0, 255)
        g.save(); g.translate(cx, cy); g.scale(radius / 1000f, radius / 1000f); g.drawCircle(0f, 0f, 1000f, blob); g.restore()
    }

    override fun onDraw(g: Canvas) {
        val w = width.toFloat(); val h = height.toFloat(); val d = resources.displayMetrics.density
        val now = SystemClock.uptimeMillis()
        val dt = if (last == 0L) 0.016f else minOf((now - last) / 1000f, 0.05f)
        last = now
        if (!reduced) clock += dt
        g.drawColor(Theme.bg)

        // colours glide towards the current mode (and theme)
        val target = palette[mode][if (Theme.dark) 0 else 1]
        var moving = false
        for (i in 0..2) {
            cur[i] = lerp(cur[i], target[i], 0.06f)
            if (cur[i] != target[i]) {
                val diff = Math.abs(Color.red(cur[i]) - Color.red(target[i])) + Math.abs(Color.green(cur[i]) - Color.green(target[i])) + Math.abs(Color.blue(cur[i]) - Color.blue(target[i]))
                if (diff < 24) cur[i] = target[i] else moving = true
            }
        }

        // the three clouds: size = fraction * 1.1 * the longer screen side, drifting 0 -> (dx, dy) -> 0 with an ease (AuroraBg.Layout)
        val m = maxOf(w, h)
        for (c in clouds) {
            val k = 0.5f - 0.5f * cos(2.0 * PI * clock / c.secs).toFloat()
            val cx = c.ax * w + c.dx * d * k
            val cy = c.ay * h + c.dy * d * k
            val peak = if (Theme.dark) c.peakDark else c.peakLight
            cloud(g, c.slot, cx, cy, c.size * m * 1.1f / 2f, peak * (if (flow) 1.1f else 1f))
        }
        blob.shader = null; blob.colorFilter = null

        // dust
        if (!reduced) {
            acc += dt * (if (flow) 26f else 2.2f)
            val cap = if (flow) 90 else 22
            while (acc >= 1f) { acc -= 1f; if (dots.size < cap) spawn(w, h, d) }
            val strength = if (Theme.dark) 1f else 0.8f
            val iter = dots.iterator()
            while (iter.hasNext()) {
                val o = iter.next()
                o.age += dt
                if (o.age >= o.life) { iter.remove(); continue }
                val k = o.age / o.life
                val a: Float
                if (o.conv) {
                    val e = k * k * (3f - 2f * k)
                    o.x = o.sx + (o.tx - o.sx) * e; o.y = o.sy + (o.ty - o.sy) * e
                    a = (if (k < 0.15f) k / 0.15f else if (k > 0.8f) (1f - k) / 0.2f else 1f) * 0.85f
                } else {
                    o.x += o.vx * dt; o.y += o.vy * dt
                    a = sin(k * PI).toFloat() * 0.55f
                }
                dotPaint.color = o.col
                dotPaint.alpha = (a * 70 * strength).toInt().coerceIn(0, 255); g.drawCircle(o.x, o.y, o.size * 3.2f, dotPaint)   // soft glow
                dotPaint.alpha = (a * 255 * strength).toInt().coerceIn(0, 255); g.drawCircle(o.x, o.y, o.size, dotPaint)          // bright core
            }
        } else dots.clear()

        // about 30 frames a second is plenty for slow clouds; nothing is scheduled while hidden, without window focus or with animations off
        if (isShown && hasWindowFocus()) {
            if (!reduced) postInvalidateDelayed(33L) else if (moving) postInvalidateOnAnimation()
        }
    }

    override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
        super.onWindowFocusChanged(hasWindowFocus)
        if (hasWindowFocus) { last = 0L; invalidate() }
    }
    override fun onVisibilityAggregated(isVisible: Boolean) {
        super.onVisibilityAggregated(isVisible)
        if (isVisible) { last = 0L; invalidate() }
    }
}
