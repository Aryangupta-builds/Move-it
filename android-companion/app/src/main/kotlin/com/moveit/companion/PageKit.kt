package com.moveit.companion

import android.animation.ValueAnimator
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.provider.Settings
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Building blocks for the Windows-style screens (same tokens as App.xaml: cards 24, big cards 28, buttons 20 / 22, accent #3E91FF).
 * Every page on the phone is made from these, so Settings, the Send / Receive pages and the share page look the same.
 */

/** true when the phone's "remove animations" setting is on: every animation here then jumps straight to its end state */
internal fun reducedMotion(c: Context): Boolean =
    try { Settings.Global.getFloat(c.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f } catch (e: Exception) { false }

/**
 * One motion language for the whole app, the same feel as the Windows app: a Fluent "decelerate" curve (fast start, long soft landing),
 * no rubber-band bounce, no particle dust. [settle] has a tiny overshoot (about 4 percent) for badges and result cards.
 */
internal object Motion {
    val decel: android.view.animation.Interpolator get() = android.view.animation.PathInterpolator(0.1f, 0.9f, 0.2f, 1f)
    val accel: android.view.animation.Interpolator get() = android.view.animation.PathInterpolator(0.7f, 0f, 1f, 0.5f)
    val settle: android.view.animation.Interpolator get() = android.view.animation.PathInterpolator(0.1f, 0.9f, 0.2f, 1f)   // same as decel: no overshoot
    /** a damped spring (about 4 percent over the target, then rest): releases, switch thumbs, the segmented pill */
    val spring: android.animation.TimeInterpolator = android.view.animation.PathInterpolator(0.1f, 0.9f, 0.2f, 1f)   // plain decelerate, no bounce
}

/** press feedback: the view sinks a little under the finger and springs back (nothing with "remove animations") */
internal fun View.pressSpring(down: Float = 0.97f, onPress: ((Boolean) -> Unit)? = null) {
    val still = reducedMotion(context)
    setOnTouchListener { v, e ->
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                onPress?.invoke(true)
                if (!still && v.isEnabled) v.animate().scaleX(down).scaleY(down).setStartDelay(0L).setDuration(90L).setInterpolator(Motion.decel).withLayer().start()
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                onPress?.invoke(false)
                if (!still) v.animate().scaleX(1f).scaleY(1f).setStartDelay(0L).setDuration(150L).setInterpolator(Motion.decel).withLayer().start()
            }
        }
        false   // the click itself is handled as before
    }
}

/** Windows ToggleSwitch: 44 x 24 pill, outlined and grey when off, filled with the accent when on. */
class WinSwitch(c: Context) : View(c) {
    var checked = false
        private set
    var onChange: ((Boolean) -> Unit)? = null
    private var pos = 0f
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val box = RectF()
    private var anim: ValueAnimator? = null
    private val reduced = reducedMotion(c)

    init { isClickable = true; setOnClickListener { setChecked(!checked, true) } }

    fun setChecked(v: Boolean, notify: Boolean) {
        val was = checked
        checked = v
        val to = if (v) 1f else 0f
        anim?.cancel()
        if (reduced || !isAttachedToWindow) { pos = to; invalidate() }
        else anim = ValueAnimator.ofFloat(pos, to).apply { duration = 200L; interpolator = Motion.decel; addUpdateListener { pos = it.animatedValue as Float; invalidate() }; start() }
        if (notify && was != v) onChange?.invoke(v)
    }

    override fun onMeasure(w: Int, h: Int) {
        val d = resources.displayMetrics.density
        setMeasuredDimension((44 * d).toInt(), (24 * d).toInt())
    }

    override fun onDraw(g: Canvas) {
        val d = resources.displayMetrics.density
        val w = width.toFloat(); val h = height.toFloat(); val r = h / 2f
        val off = Theme.hint
        val k = pos.coerceIn(0f, 1f)   // the spring goes a little past the end: colours stop at the end, the thumb does not
        p.style = Paint.Style.FILL; p.color = blend(Theme.field, Theme.acc, k)
        box.set(0f, 0f, w, h); g.drawRoundRect(box, r, r, p)
        p.style = Paint.Style.STROKE; p.strokeWidth = 1.5f * d; p.color = blend(off, Theme.acc, k)
        box.set(0.75f * d, 0.75f * d, w - 0.75f * d, h - 0.75f * d); g.drawRoundRect(box, r, r, p)
        val kr = (6f + 1.5f * k) * d
        val cx = r + (w - 2 * r) * pos
        p.style = Paint.Style.FILL; p.color = blend(off, Theme.onAcc, k)
        g.drawCircle(cx, h / 2f, kr, p)
    }
}

// colour between a and b without boxed numbers (ArgbEvaluator allocates on every frame)
private fun blend(a: Int, b: Int, k: Float): Int {
    fun mix(x: Int, y: Int) = (x + (y - x) * k).toInt()
    return Color.argb(mix(Color.alpha(a), Color.alpha(b)), mix(Color.red(a), Color.red(b)), mix(Color.green(a), Color.green(b)), mix(Color.blue(a), Color.blue(b)))
}

/** Windows RadioButtons in one row (System / Light / Dark): a rounded track, the chosen item is filled with the accent. */
class Segmented(c: Context, private val items: List<String>, private var sel: Int, private val onPick: (Int) -> Unit) : LinearLayout(c) {
    private var pill = sel.toFloat()   // where the accent pill is now, in items
    private val pillPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val pillBox = RectF()
    private var slide: ValueAnimator? = null

    // the pill is drawn under the labels, so it can slide from one to the other
    override fun dispatchDraw(canvas: Canvas) {
        val first = getChildAt(0)
        if (first != null) {
            val d = resources.displayMetrics.density
            val left = first.left + pill * first.width
            pillBox.set(left, first.top.toFloat(), left + first.width, first.bottom.toFloat())
            pillPaint.color = Theme.acc
            canvas.drawRoundRect(pillBox, 15 * d, 15 * d, pillPaint)
        }
        super.dispatchDraw(canvas)
    }

    private fun choose(i: Int) {
        sel = i
        for (n in 0 until childCount) (getChildAt(n) as TextView).let { t ->
            t.setTextColor(if (n == i) Theme.onAcc else Theme.ink); t.setTypeface(null, if (n == i) Typeface.BOLD else Typeface.NORMAL); t.isSelected = n == i
        }
        slide?.cancel()
        if (reducedMotion(context)) { pill = i.toFloat(); invalidate(); onPick(i); return }
        slide = ValueAnimator.ofFloat(pill, i.toFloat()).apply { duration = 200L; interpolator = Motion.decel; addUpdateListener { pill = it.animatedValue as Float; invalidate() }; start() }
        postDelayed({ if (sel == i) onPick(i) }, 200L)   // the pick may rebuild the screen (theme): let the pill arrive first
    }

    init {
        orientation = HORIZONTAL
        val d = resources.displayMetrics.density
        background = GradientDrawable().apply { cornerRadius = 18 * d; setColor(Theme.field); setStroke(d.toInt().coerceAtLeast(1), Theme.line) }
        setPadding((3 * d).toInt(), (3 * d).toInt(), (3 * d).toInt(), (3 * d).toInt())
        build()
    }

    private fun build() {
        removeAllViews()
        val d = resources.displayMetrics.density
        for ((i, t) in items.withIndex()) {
            val on = i == sel
            addView(TextView(context).apply {
                text = t; gravity = Gravity.CENTER; textSize = 13.5f; maxLines = 1
                setTextColor(if (on) Theme.onAcc else Theme.ink); setTypeface(null, if (on) Typeface.BOLD else Typeface.NORMAL)
                setPadding((8 * d).toInt(), (9 * d).toInt(), (8 * d).toInt(), (9 * d).toInt())
                isClickable = true; isSelected = on; contentDescription = t
                setOnClickListener { if (sel != i) choose(i) }
            }, LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
        }
    }
}

internal fun MainActivity.rip(d: Drawable): Drawable = RippleDrawable(ColorStateList.valueOf(0x223E91FF), d, null)

internal fun MainActivity.box(fill: Int, radius: Int, stroke: Int = Theme.line): GradientDrawable =
    if (Theme.glass && stroke != 0 && stroke == Theme.line) Theme.surface(this, fill, radius)
    else GradientDrawable().apply { cornerRadius = dp(radius).toFloat(); setColor(fill); if (stroke != 0) setStroke(dp(1), stroke) }

/** layout params: w and h are dp when positive (or -1 / -2 for match / wrap), margins are dp */
internal fun MainActivity.lp(w: Int = -1, h: Int = -2, top: Int = 0, bottom: Int = 0, start: Int = 0, end: Int = 0) =
    LinearLayout.LayoutParams(if (w > 0) dp(w) else w, if (h > 0) dp(h) else h).also { it.topMargin = dp(top); it.bottomMargin = dp(bottom); it.marginStart = dp(start); it.marginEnd = dp(end) }

internal fun MainActivity.label(t: String, size: Float, color: Int, bold: Boolean = false): TextView =
    TextView(this).apply { text = t; textSize = ts(size); setTextColor(color); if (bold) setTypeface(null, Typeface.BOLD) }

/** Windows GlassCard: title (Subhead 15), caption (12), then the rows with 8 dp between them. */
internal fun MainActivity.settingsCard(title: String, caption: String, fill: LinearLayout.() -> Unit): LinearLayout {
    val c = section()
    c.addView(label(title, 15f, Theme.ink, true))
    if (caption.isNotEmpty()) c.addView(label(caption, 12f, Theme.grey), lp(top = 4))
    c.fill()
    return c
}

/** Windows ActionRow: icon, bold title, small caption, arrow. */
internal fun MainActivity.actionRow(kind: String, title: String, caption: String, click: () -> Unit): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16), dp(12), dp(16), dp(12))
    background = rip(box(Theme.field, Theme.R_BTN))
    addView(GlyphIcon(this@actionRow, kind).apply { tint = Theme.acc }, lp(20, 20, end = 12))
    val col = LinearLayout(this@actionRow).apply { orientation = LinearLayout.VERTICAL }
    col.addView(label(title, 14f, Theme.ink, true))
    if (caption.isNotEmpty()) col.addView(label(caption, 12f, Theme.grey), lp(top = 4))
    addView(col, LinearLayout.LayoutParams(0, -2, 1f))
    addView(GlyphIcon(this@actionRow, "chevron").apply { tint = Theme.hint }, lp(14, 14, start = 8))
    isClickable = true; contentDescription = title
    setOnClickListener { click() }
    pressSpring(0.98f)
}

/** Windows ToggleSwitch row: title and caption on the left, the switch on the right. The whole row is tappable. */
internal fun MainActivity.switchRow(title: String, caption: String, on: Boolean, change: (Boolean) -> Unit): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(2), dp(8), dp(2), dp(8))
    val col = LinearLayout(this@switchRow).apply { orientation = LinearLayout.VERTICAL }
    col.addView(label(title, 14f, Theme.ink))
    if (caption.isNotEmpty()) col.addView(label(caption, 12f, Theme.grey), lp(top = 4))
    val sw = WinSwitch(this@switchRow).also { it.setChecked(on, false); it.onChange = change; it.contentDescription = title }
    addView(col, LinearLayout.LayoutParams(0, -2, 1f))
    addView(sw, lp(-2, -2, start = 12))
    isClickable = true
    setOnClickListener { sw.setChecked(!sw.checked, true) }
}

/** Big tappable card (the Windows CardButton): coloured icon tile, title, caption, arrow. Shrinks a little while pressed. */
internal fun MainActivity.optionCard(kind: String, tile: Int, title: String, caption: String, click: () -> Unit): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(18), dp(16), dp(16), dp(16))
    minimumHeight = dp(88)
    background = rip(box(Theme.card, Theme.R_BIG))
    val t = dp(52)
    val tileV = FrameLayout(this@optionCard).apply { background = GradientDrawable().apply { cornerRadius = t * 0.29f; setColor(tile) } }
    tileV.addView(GlyphIcon(this@optionCard, kind).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(26), dp(26), Gravity.CENTER))
    addView(tileV, LinearLayout.LayoutParams(t, t).also { it.marginEnd = dp(16) })
    val col = LinearLayout(this@optionCard).apply { orientation = LinearLayout.VERTICAL }
    col.addView(label(title, 17f, Theme.ink, true))
    if (caption.isNotEmpty()) col.addView(label(caption, 13f, Theme.grey), lp(top = 4))
    addView(col, LinearLayout.LayoutParams(0, -2, 1f))
    addView(GlyphIcon(this@optionCard, "chevron").apply { tint = Theme.hint }, lp(16, 16, start = 8))
    isClickable = true; contentDescription = title
    setOnClickListener { click() }
    pressSpring()
}

/** Round icon button of the header (history, settings, more): 40 x 36, radius 18, like the Windows header buttons. */
internal fun MainActivity.headerIconButton(kind: String, desc: String, click: () -> Unit): View = FrameLayout(this).apply {
    background = rip(box(Theme.card, 18))
    contentDescription = desc; isClickable = true
    addView(GlyphIcon(this@headerIconButton, kind).apply { tint = Theme.ink }, FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER))
    setOnClickListener { click() }
    pressSpring(0.92f)
}

/**
 * Windows CardButton as a big centred card (WinBigCard): glass fill, 1 dp stroke that turns accent-blue while pressed, radius 28,
 * big [icon] on top, bold [title], small grey [caption]. Shrinks to 0.97 while pressed. Heights are set by the [AdaptiveRow] it sits in.
 */
internal fun MainActivity.winBigCard(icon: View, iconDp: Int, title: String, caption: String, titleSp: Float = 18f, click: () -> Unit): LinearLayout {
    val bg = box(Theme.card, Theme.R_BIG)
    // at rest: the glass rim, or a hairline without glass (on OLED too: the rim / hairline is what separates the card from black)
    fun restStroke() { if (bg is GlassRect) { bg.setStroke(0, 0); bg.rim = true } else bg.setStroke(dp(1), Theme.line) }
    restStroke()
    val big = tablet                                   // tablets: icon about 1.5x (max 112 dp), title 22 sp, caption 15 sp, padding 28 dp
    val ic = if (big) minOf((iconDp * 1.5f).toInt(), 112) else iconDp
    val pad = if (big) 28 else 18
    return LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(dp(pad), dp(if (big) 28 else 20), dp(pad), dp(if (big) 28 else 20))
        background = rip(bg)
        addView(icon, lp(ic, ic, bottom = if (big) 20 else 14).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        addView(label(title, if (big) maxOf(titleSp * 1.2f, 22f) else titleSp, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp())
        if (caption.isNotEmpty()) addView(label(caption, if (big) 15f else 12f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = if (big) 8 else 6))
        isClickable = true; contentDescription = title
        setOnClickListener { click() }
        pressSpring { down -> if (down) bg.setStroke(dp(1), Theme.acc) else restStroke() }
    }
}

/** the coloured rounded tile with a white glyph (Windows: 56 x 56, radius 16) used by the Home cards */
internal fun MainActivity.tileIcon(kind: String, tile: Int): View = FrameLayout(this).apply {
    background = GradientDrawable().apply { cornerRadius = dp(if (tablet) 24 else 16).toFloat(); setColor(tile) }
    addView(GlyphIcon(this@tileIcon, kind).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(if (tablet) 40 else 28), dp(if (tablet) 40 else 28), Gravity.CENTER))
}

/** the cards grow in one after the other (skipped with "remove animations") */
internal fun MainActivity.popIn(views: List<View>) {
    if (reducedMotion(this)) return
    for ((i, c) in views.withIndex()) {
        c.alpha = 0f; c.translationY = dp(22).toFloat(); c.scaleX = 0.98f; c.scaleY = 0.98f
        // like the Windows entrance: a smooth decelerate (no bounce), only fade + slide, drawn from one hardware layer so it stays light on weak phones
        c.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f).setStartDelay(70L * i).setDuration(480L).setInterpolator(Motion.decel).withLayer().start()
    }
}

/**
 * A row of cards that works like the Windows Grid. The layout is decided by the WIDTH THIS ROW GETS (not by the screen width), so a tablet in
 * portrait or in split-screen is handled too:
 *  - 2 children: side by side when the row is at least [breakDp] wide, otherwise stacked;
 *  - 3 or more children: one row when at least [breakDp] wide, a 2-column grid from 600 dp, stacked below that.
 * [minWide] / [minNarrow] = minimum card height in dp when side by side / stacked; [onMode] is told which layout is used (true = more than one column).
 */
class AdaptiveRow(c: Context, private val breakDp: Int = 840, private val gapDp: Int = 20, private val minWide: Int = 0, private val minNarrow: Int = 0) : ViewGroup(c) {
    var onMode: ((Boolean) -> Unit)? = null
    private var cols = 0
    private var count = -1
    private var rowH = IntArray(0)

    private fun colsFor(wDp: Float, n: Int): Int = when {
        n <= 1 -> 1
        n == 2 -> if (wDp >= breakDp) 2 else 1
        wDp >= breakDp -> n
        wDp >= 600f -> 2
        else -> 1
    }

    override fun generateDefaultLayoutParams(): LayoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
    override fun generateLayoutParams(p: LayoutParams): LayoutParams = LinearLayout.LayoutParams(p.width, p.height)
    override fun generateLayoutParams(a: android.util.AttributeSet?): LayoutParams = LinearLayout.LayoutParams(context, a)
    override fun checkLayoutParams(p: LayoutParams?): Boolean = p is LinearLayout.LayoutParams

    private fun arrange(cc: Int) {
        val d = resources.displayMetrics.density
        for (i in 0 until childCount) {
            val ch = getChildAt(i)
            val lp = (ch.layoutParams as? LinearLayout.LayoutParams) ?: LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
            lp.setMargins(0, 0, 0, 0)
            ch.layoutParams = lp
            val m = if (cc > 1) minWide else minNarrow
            ch.minimumHeight = if (m > 0) (m * d).toInt() else 0
        }
        onMode?.invoke(cc > 1)
    }

    override fun onMeasure(ws: Int, hs: Int) {
        val d = resources.displayMetrics.density
        val avail = MeasureSpec.getSize(ws)
        val n = childCount
        val cc = colsFor(avail / d, n)
        if (cc != cols || n != count) { cols = cc; count = n; arrange(cc) }
        val gap = (gapDp * d).toInt()
        val vgap = if (cc == 1) (gap * 0.7f).toInt() else gap
        val cw = if (cc > 0) (avail - gap * (cc - 1)) / cc else avail
        val rows = if (n == 0) 0 else (n + cc - 1) / cc
        if (rowH.size != rows) rowH = IntArray(rows)
        var total = 0
        for (r in 0 until rows) {
            var rh = 0
            for (j in 0 until cc) {
                val i = r * cc + j
                if (i >= n) break
                val ch = getChildAt(i); val lp = ch.layoutParams as MarginLayoutParams
                ch.measure(MeasureSpec.makeMeasureSpec((cw - lp.leftMargin - lp.rightMargin).coerceAtLeast(0), MeasureSpec.EXACTLY), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED))
                rh = maxOf(rh, ch.measuredHeight + lp.topMargin + lp.bottomMargin)
            }
            if (cc > 1) for (j in 0 until cc) {   // equal height inside one grid row
                val i = r * cc + j
                if (i >= n) break
                val ch = getChildAt(i); val lp = ch.layoutParams as MarginLayoutParams
                val want = rh - lp.topMargin - lp.bottomMargin
                if (ch.measuredHeight != want) ch.measure(MeasureSpec.makeMeasureSpec((cw - lp.leftMargin - lp.rightMargin).coerceAtLeast(0), MeasureSpec.EXACTLY), MeasureSpec.makeMeasureSpec(want, MeasureSpec.EXACTLY))
            }
            rowH[r] = rh
            total += rh + (if (r > 0) vgap else 0)
        }
        setMeasuredDimension(avail, total)
    }

    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        val d = resources.displayMetrics.density
        val gap = (gapDp * d).toInt()
        val vgap = if (cols == 1) (gap * 0.7f).toInt() else gap
        val cc = maxOf(cols, 1)
        val cw = (width - gap * (cc - 1)) / cc
        var y = 0
        for (row in 0 until rowH.size) {
            for (j in 0 until cc) {
                val i = row * cc + j
                if (i >= childCount) break
                val ch = getChildAt(i); val lp = ch.layoutParams as MarginLayoutParams
                val x = j * (cw + gap) + lp.leftMargin
                ch.layout(x, y + lp.topMargin, x + ch.measuredWidth, y + lp.topMargin + ch.measuredHeight)
            }
            y += rowH[row] + vgap
        }
    }
}

/**
 * Shared tablet layout (like the Windows app): keeps the first [top] views full width, moves the views whose index is in
 * [right] into a right column and all others into a left column. Phones are not changed. Call it after the page is built.
 */
fun android.widget.LinearLayout.tabletSplit(top: Int, right: Set<Int>) {
    if (resources.configuration.smallestScreenWidthDp < 600) return
    val all = (0 until childCount).map { getChildAt(it) }
    val l = android.widget.LinearLayout(context).apply { orientation = android.widget.LinearLayout.VERTICAL }
    val r = android.widget.LinearLayout(context).apply { orientation = android.widget.LinearLayout.VERTICAL }
    for (i in top until all.size) {
        val v = all[i]
        val keep = v.layoutParams
        removeView(v)
        (if (i in right) r else l).addView(v, keep)
    }
    val row = AdaptiveRow(context, 700, 20)
    row.addView(l); row.addView(r)
    addView(row, android.widget.LinearLayout.LayoutParams(-1, -2))
}
