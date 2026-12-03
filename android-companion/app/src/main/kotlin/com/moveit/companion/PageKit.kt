package com.moveit.companion

import android.animation.ArgbEvaluator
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

/** Windows ToggleSwitch: 44 x 24 pill, outlined and grey when off, filled with the accent when on. */
class WinSwitch(c: Context) : View(c) {
    var checked = false
        private set
    var onChange: ((Boolean) -> Unit)? = null
    private var pos = 0f
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val ev = ArgbEvaluator()
    private val reduced = reducedMotion(c)

    init { isClickable = true; setOnClickListener { setChecked(!checked, true) } }

    fun setChecked(v: Boolean, notify: Boolean) {
        val was = checked
        checked = v
        val to = if (v) 1f else 0f
        if (reduced) { pos = to; invalidate() }
        else ValueAnimator.ofFloat(pos, to).apply { duration = 160L; addUpdateListener { pos = it.animatedValue as Float; invalidate() }; start() }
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
        p.style = Paint.Style.FILL; p.color = ev.evaluate(pos, Theme.field, Theme.acc) as Int
        g.drawRoundRect(RectF(0f, 0f, w, h), r, r, p)
        p.style = Paint.Style.STROKE; p.strokeWidth = 1.5f * d; p.color = ev.evaluate(pos, off, Theme.acc) as Int
        g.drawRoundRect(RectF(0.75f * d, 0.75f * d, w - 0.75f * d, h - 0.75f * d), r, r, p)
        val kr = (6f + 1.5f * pos) * d
        val cx = r + (w - 2 * r) * pos
        p.style = Paint.Style.FILL; p.color = ev.evaluate(pos, off, Theme.onAcc) as Int
        g.drawCircle(cx, h / 2f, kr, p)
    }
}

/** Windows RadioButtons in one row (System / Light / Dark): a rounded track, the chosen item is filled with the accent. */
class Segmented(c: Context, private val items: List<String>, private var sel: Int, private val onPick: (Int) -> Unit) : LinearLayout(c) {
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
                background = GradientDrawable().apply { cornerRadius = 15 * d; setColor(if (on) Theme.acc else Color.TRANSPARENT) }
                isClickable = true; contentDescription = t
                setOnClickListener { if (sel != i) { sel = i; build(); onPick(i) } }
            }, LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
        }
    }
}

internal fun MainActivity.rip(d: Drawable): Drawable = RippleDrawable(ColorStateList.valueOf(0x223E91FF), d, null)

internal fun MainActivity.box(fill: Int, radius: Int, stroke: Int = Theme.line): GradientDrawable =
    GradientDrawable().apply { cornerRadius = dp(radius).toFloat(); setColor(fill); if (stroke != 0) setStroke(dp(1), stroke) }

/** layout params: w and h are dp when positive (or -1 / -2 for match / wrap), margins are dp */
internal fun MainActivity.lp(w: Int = -1, h: Int = -2, top: Int = 0, bottom: Int = 0, start: Int = 0, end: Int = 0) =
    LinearLayout.LayoutParams(if (w > 0) dp(w) else w, if (h > 0) dp(h) else h).also { it.topMargin = dp(top); it.bottomMargin = dp(bottom); it.marginStart = dp(start); it.marginEnd = dp(end) }

internal fun MainActivity.label(t: String, size: Float, color: Int, bold: Boolean = false): TextView =
    TextView(this).apply { text = t; textSize = ts(size); setTextColor(color); if (bold) setTypeface(null, Typeface.BOLD) }

/** Windows GlassCard: title (Subhead 15), caption (12), then the rows with 8 dp between them. */
internal fun MainActivity.settingsCard(title: String, caption: String, fill: LinearLayout.() -> Unit): LinearLayout {
    val c = section()
    c.addView(label(title, 15f, Theme.ink, true))
    if (caption.isNotEmpty()) c.addView(label(caption, 12f, Theme.grey), lp(top = 2))
    c.fill()
    return c
}

/** Windows ActionRow: icon, bold title, small caption, arrow. */
internal fun MainActivity.actionRow(kind: String, title: String, caption: String, click: () -> Unit): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(14), dp(11), dp(12), dp(11))
    background = rip(box(Theme.field, Theme.R_BTN))
    addView(GlyphIcon(this@actionRow, kind).apply { tint = Theme.acc }, lp(20, 20, end = 12))
    val col = LinearLayout(this@actionRow).apply { orientation = LinearLayout.VERTICAL }
    col.addView(label(title, 14f, Theme.ink, true))
    if (caption.isNotEmpty()) col.addView(label(caption, 12f, Theme.grey), lp(top = 1))
    addView(col, LinearLayout.LayoutParams(0, -2, 1f))
    addView(GlyphIcon(this@actionRow, "chevron").apply { tint = Theme.hint }, lp(14, 14, start = 8))
    isClickable = true; contentDescription = title
    setOnClickListener { click() }
}

/** Windows ToggleSwitch row: title and caption on the left, the switch on the right. The whole row is tappable. */
internal fun MainActivity.switchRow(title: String, caption: String, on: Boolean, change: (Boolean) -> Unit): View = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; setPadding(dp(2), dp(6), dp(2), dp(6))
    val col = LinearLayout(this@switchRow).apply { orientation = LinearLayout.VERTICAL }
    col.addView(label(title, 14f, Theme.ink))
    if (caption.isNotEmpty()) col.addView(label(caption, 12f, Theme.grey), lp(top = 1))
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
    if (caption.isNotEmpty()) col.addView(label(caption, 13f, Theme.grey), lp(top = 3))
    addView(col, LinearLayout.LayoutParams(0, -2, 1f))
    addView(GlyphIcon(this@optionCard, "chevron").apply { tint = Theme.hint }, lp(16, 16, start = 8))
    isClickable = true; contentDescription = title
    setOnClickListener { click() }
    if (!reducedMotion(this@optionCard)) setOnTouchListener { v, e ->
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> v.animate().scaleX(0.97f).scaleY(0.97f).setDuration(90L).start()
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> v.animate().scaleX(1f).scaleY(1f).setDuration(140L).start()
        }
        false
    }
}

/** Round icon button of the header (history, settings, more): 40 x 36, radius 18, like the Windows header buttons. */
internal fun MainActivity.headerIconButton(kind: String, desc: String, click: () -> Unit): View = FrameLayout(this).apply {
    background = rip(box(Theme.card, 18))
    contentDescription = desc; isClickable = true
    if (kind == "more") addView(TextView(this@headerIconButton).apply { text = "\u22EE"; textSize = ts(18f); setTextColor(Theme.ink); gravity = Gravity.CENTER }, FrameLayout.LayoutParams(-1, -1))
    else addView(GlyphIcon(this@headerIconButton, kind).apply { tint = Theme.ink }, FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER))
    setOnClickListener { click() }
}

/**
 * Windows CardButton as a big centred card (WinBigCard): glass fill, 1 dp stroke that turns accent-blue while pressed, radius 28,
 * big [icon] on top, bold [title], small grey [caption]. Shrinks to 0.97 while pressed. Heights are set by the [AdaptiveRow] it sits in.
 */
internal fun MainActivity.winBigCard(icon: View, iconDp: Int, title: String, caption: String, titleSp: Float = 18f, click: () -> Unit): LinearLayout {
    val bg = box(Theme.card, Theme.R_BIG)
    return LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER; setPadding(dp(18), dp(20), dp(18), dp(20))
        background = rip(bg)
        addView(icon, lp(iconDp, iconDp, bottom = 14).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        addView(label(title, titleSp, Theme.ink, true).apply { gravity = Gravity.CENTER }, lp())
        if (caption.isNotEmpty()) addView(label(caption, 12f, Theme.grey).apply { gravity = Gravity.CENTER }, lp(top = 6))
        isClickable = true; contentDescription = title
        setOnClickListener { click() }
        val reduced = reducedMotion(this@winBigCard)
        setOnTouchListener { v, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { bg.setStroke(dp(1), Theme.acc); if (!reduced) v.animate().scaleX(0.97f).scaleY(0.97f).setDuration(90L).start() }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> { bg.setStroke(dp(1), Theme.line); if (!reduced) v.animate().scaleX(1f).scaleY(1f).setDuration(140L).start() }
            }
            false
        }
    }
}

/** the coloured rounded tile with a white glyph (Windows: 56 x 56, radius 16) used by the Home cards */
internal fun MainActivity.tileIcon(kind: String, tile: Int): View = FrameLayout(this).apply {
    background = GradientDrawable().apply { cornerRadius = dp(16).toFloat(); setColor(tile) }
    addView(GlyphIcon(this@tileIcon, kind).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(28), dp(28), Gravity.CENTER))
}

/** the cards grow in one after the other (skipped with "remove animations") */
internal fun MainActivity.popIn(views: List<View>) {
    if (reducedMotion(this)) return
    for ((i, c) in views.withIndex()) {
        c.alpha = 0f; c.translationY = dp(16).toFloat()
        c.animate().alpha(1f).translationY(0f).setStartDelay(70L * i).setDuration(360L).setInterpolator(android.view.animation.DecelerateInterpolator(1.4f)).start()
    }
}

/**
 * A row of cards that works like the Windows Grid: when the screen is at least [breakDp] wide (tablet on its side) the children stand
 * side by side with equal width, otherwise they are stacked full width. Decided while measuring, so turning the tablet re-arranges it.
 * [minWide] / [minNarrow] = minimum card height in dp in each case; [onMode] is told which layout is used (true = side by side).
 */
class AdaptiveRow(c: Context, private val breakDp: Int = 840, private val gapDp: Int = 20, private val minWide: Int = 0, private val minNarrow: Int = 0) : LinearLayout(c) {
    var onMode: ((Boolean) -> Unit)? = null
    private var horiz: Boolean? = null
    private var count = -1

    override fun onMeasure(w: Int, h: Int) {
        val want = resources.configuration.screenWidthDp >= breakDp
        if (horiz != want || count != childCount) { horiz = want; count = childCount; arrange(want) }
        super.onMeasure(w, h)
    }

    private fun arrange(hz: Boolean) {
        val d = resources.displayMetrics.density
        val gap = (gapDp * d).toInt()
        orientation = if (hz) HORIZONTAL else VERTICAL
        for (i in 0 until childCount) {
            val ch = getChildAt(i); val last = i == childCount - 1
            val lp = if (hz) LayoutParams(0, LayoutParams.MATCH_PARENT, 1f).also { it.marginEnd = if (last) 0 else gap }
                     else LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).also { it.bottomMargin = if (last) 0 else (gap * 0.7f).toInt() }
            ch.layoutParams = lp
            val m = if (hz) minWide else minNarrow
            if (m > 0) ch.minimumHeight = (m * d).toInt()
        }
        onMode?.invoke(hz)
    }
}
