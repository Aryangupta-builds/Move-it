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
import kotlin.math.sin

/**
 * The same look as the MOVE IT desktop app: near-black background, a soft violet / teal / pink aurora hanging from the top edge,
 * and small glowing particles. IDLE / OK / BAD change the colours smoothly (blue-violet, green, red).
 * While [flow] is true, particles fly in from the top edge towards the middle of the screen (data is moving); otherwise only a few
 * slow particles float around. Drawn with plain Canvas calls (no extra libraries, no image files).
 */
class AuroraView(c: Context) : View(c) {
    companion object { const val IDLE = 0; const val OK = 1; const val BAD = 2 }

    var mode = IDLE
        set(v) { field = v; invalidate() }
    var flow = false
    var focusY = 0.40f   // where the particles fly to, as a fraction of the screen height

    private class Dot { var x = 0f; var y = 0f; var sx = 0f; var sy = 0f; var tx = 0f; var ty = 0f; var vx = 0f; var vy = 0f; var age = 0f; var life = 1f; var size = 1f; var col = 0; var conv = false }

    private val sets = arrayOf(
        intArrayOf(0xFF2563EB.toInt(), 0xFF06B6D4.toInt(), 0xFF60A5FA.toInt()),
        intArrayOf(0xFF16A34A.toInt(), 0xFF22C55E.toInt(), 0xFF14B8A6.toInt()),
        intArrayOf(0xFFDC2626.toInt(), 0xFFF97316.toInt(), 0xFFF43F5E.toInt())
    )
    private val cur = IntArray(3) { sets[0][it] }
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
    private var unit: RadialGradient? = null   // white centre fading to nothing; tinted with a colour filter per blob

    private fun lerp(a: Int, b: Int, k: Float): Int {
        val r = (Color.red(a) + (Color.red(b) - Color.red(a)) * k).toInt()
        val g = (Color.green(a) + (Color.green(b) - Color.green(a)) * k).toInt()
        val bl = (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * k).toInt()
        return Color.rgb(r, g, bl)
    }

    private fun spawn(w: Float, h: Float, d: Float) {
        val o = Dot()
        o.col = lerp(cur[rnd.nextInt(3)], Color.WHITE, 0.45f)
        o.size = (1.3f + rnd.nextFloat() * 2.2f) * d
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

    private fun aura(g: Canvas, i: Int, cx: Float, cy: Float, r: Float, alpha: Float) {
        val u = unit ?: RadialGradient(0f, 0f, 1000f, intArrayOf(Color.WHITE, 0x00FFFFFF), floatArrayOf(0f, 1f), Shader.TileMode.CLAMP).also { unit = it }
        blob.shader = u; blob.colorFilter = tint(i); blob.alpha = (alpha * 255).toInt().coerceIn(0, 255)
        g.save(); g.translate(cx, cy); g.scale(r / 1000f, r / 1000f); g.drawCircle(0f, 0f, 1000f, blob); g.restore()
    }

    override fun onDraw(g: Canvas) {
        val w = width.toFloat(); val h = height.toFloat(); val d = resources.displayMetrics.density
        val now = SystemClock.uptimeMillis()
        val dt = if (last == 0L) 0.016f else minOf((now - last) / 1000f, 0.05f)
        last = now; clock += dt
        g.drawColor(0xFFF4F7FB.toInt())   // soft white-grey; only a very faint tinted glow at the top (blue / green / red)

        // colours glide towards the current mode
        val target = sets[mode]
        var moving = false
        for (i in 0..2) {
            cur[i] = lerp(cur[i], target[i], 0.06f)
            if (cur[i] != target[i]) {
                val diff = Math.abs(Color.red(cur[i]) - Color.red(target[i])) + Math.abs(Color.green(cur[i]) - Color.green(target[i])) + Math.abs(Color.blue(cur[i]) - Color.blue(target[i]))
                if (diff < 24) cur[i] = target[i] else moving = true
            }
        }

        // aurora: three soft blobs on the top edge that drift very slowly + a faint white hot-spot
        val t = clock
        val s = (sin(t * 0.35 * PI / 2).toFloat())
        val s2 = (sin(t * 0.27 * PI / 2 + 1.7).toFloat())
        aura(g, 0, w * (0.22f + 0.05f * s), -h * 0.03f, w * 1.15f, 0.13f)
        aura(g, 1, w * (0.78f + 0.05f * s2), -h * 0.03f, w * 1.05f, 0.10f)
        aura(g, 2, w * (0.50f - 0.06f * s), h * 0.0f, w * 0.80f, if (flow) 0.12f else 0.08f)
        blob.shader = null; blob.colorFilter = null

        // particles
        if (false) {   // no floating particles in the light design
            acc += dt * (if (flow) 26f else 2.5f)
            while (acc >= 1f) { acc -= 1f; if (dots.size < 90) spawn(w, h, d) }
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
                dotPaint.alpha = (a * 70).toInt().coerceIn(0, 255); g.drawCircle(o.x, o.y, o.size * 3.2f, dotPaint)   // soft glow
                dotPaint.alpha = (a * 255).toInt().coerceIn(0, 255); g.drawCircle(o.x, o.y, o.size, dotPaint)         // bright core
            }
        } else dots.clear()

        if (isShown && moving) postInvalidateOnAnimation()
    }
}
