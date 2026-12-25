package com.moveit.companion

import android.app.Dialog
import android.content.DialogInterface
import android.content.Context
import android.graphics.drawable.GradientDrawable
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.Window
import android.view.WindowManager
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import java.lang.ref.WeakReference

/**
 * Local Chat dialogs and menus in the Move It look (Phase 2b): a rounded card in the app colours, light and dark.
 * Phone: a sheet that slides up from the bottom. Tablet (width 720 dp or more): a menu is a popup anchored under the button that opened it;
 * a question or a form is a centred card. Every menu row has a line icon (GlyphIcon).
 *
 * [Builder] has the same calls as android.app.AlertDialog.Builder (setTitle, setMessage, setView, setItems, setSingleChoiceItems, setMultiChoiceItems,
 * setPositiveButton, setNegativeButton, setNeutralButton, setCancelable, setOnCancelListener, create, show), so the chat pages only changed the class name.
 * Nothing about what the dialogs say or do was changed here.
 */
internal object ChatSheet {
    private val RED = 0xFFE5484D.toInt()

    /** the corner radius of every Android dialog and sheet (the same card look as the Windows flyouts); solid colours, no see-through glass */
    const val RADIUS_DP = 24

    /** one row of a menu: [icon] is a GlyphIcon name (or null), [danger] draws it red */
    class Row(val icon: String?, val label: String, val danger: Boolean = false, val run: () -> Unit) {
        var note: String? = null   // one grey line of explanation under the label
        fun note(t: String): Row { note = t; return this }
    }

    // the button that was tapped last: a tablet menu opens right under it
    private var tapRef: WeakReference<View>? = null
    fun tapped(v: View) { tapRef = WeakReference(v) }
    private fun anchor(): View? = tapRef?.get()?.takeIf { it.isAttachedToWindow }

    fun wide(a: MainActivity) = a.resources.configuration.screenWidthDp >= 720

    /** a menu with an icon on each row: a popup under the tapped button on a tablet, a bottom sheet on a phone */
    fun menu(a: MainActivity, rows: List<Row>, title: String? = null) {
        Builder(a).apply { if (title != null) setTitle(title); setRows(rows); popup = true }.show()
    }

    private fun ripple(a: MainActivity, radius: Int): android.graphics.drawable.Drawable = a.rip(GradientDrawable().apply { cornerRadius = a.dp(radius).toFloat(); setColor(0x00000000) })

    /** scroll view that never grows taller than [maxPx] */
    private class CappedScroll(c: Context, val maxPx: Int) : ScrollView(c) {
        override fun onMeasure(w: Int, h: Int) = super.onMeasure(w, View.MeasureSpec.makeMeasureSpec(maxPx, View.MeasureSpec.AT_MOST))
    }

    class Builder(private val a: MainActivity) {
        internal var title: CharSequence? = null
        internal var message: CharSequence? = null
        internal var view: View? = null
        internal var header: View? = null
        internal var rows: List<Row> = emptyList()
        internal var advTitle: String? = null
        internal var advNote: String? = null
        internal var adv: List<Row> = emptyList()      // a collapsed section after [rows]
        internal var footer: List<Row> = emptyList()   // rows after the collapsed section
        internal var items: Array<out CharSequence>? = null
        internal var onItem: ((DialogInterface, Int) -> Unit)? = null
        internal var single = false
        internal var checkedIndex = -1
        internal var multi: BooleanArray? = null
        internal var onMulti: ((DialogInterface, Int, Boolean) -> Unit)? = null
        internal var pos: Pair<CharSequence, ((DialogInterface, Int) -> Unit)?>? = null
        internal var neg: Pair<CharSequence, ((DialogInterface, Int) -> Unit)?>? = null
        internal var neu: Pair<CharSequence, ((DialogInterface, Int) -> Unit)?>? = null
        internal var cancelable = true
        internal var onCancel: ((DialogInterface) -> Unit)? = null
        internal var popup = false
        internal var danger = false
        internal var negKeepsOpen = false
        internal var onDismiss: (() -> Unit)? = null

        fun setTitle(t: CharSequence?): Builder { title = t; return this }
        fun setMessage(t: CharSequence?): Builder { message = t; return this }
        fun setView(v: View?): Builder { view = v; return this }
        fun setHeader(v: View?): Builder { header = v; return this }
        fun setRows(r: List<Row>): Builder { rows = r; return this }
        /** a section that is closed until the person taps its row (Phase 5: Advanced) */
        fun setCollapsed(title: String, note: String, r: List<Row>): Builder { advTitle = title; advNote = note; adv = r; return this }
        fun setFooterRows(r: List<Row>): Builder { footer = r; return this }
        fun setItems(i: Array<out CharSequence>, l: (DialogInterface, Int) -> Unit): Builder { items = i; onItem = l; single = false; return this }
        fun setSingleChoiceItems(i: Array<out CharSequence>, checked: Int, l: (DialogInterface, Int) -> Unit): Builder { items = i; checkedIndex = checked; onItem = l; single = true; return this }
        fun setMultiChoiceItems(i: Array<out CharSequence>, checked: BooleanArray?, l: (DialogInterface, Int, Boolean) -> Unit): Builder { items = i; multi = checked ?: BooleanArray(i.size); onMulti = l; return this }
        fun setPositiveButton(t: CharSequence, l: ((DialogInterface, Int) -> Unit)?): Builder { pos = t to l; return this }
        fun setNegativeButton(t: CharSequence, l: ((DialogInterface, Int) -> Unit)?): Builder { neg = t to l; return this }
        fun setNeutralButton(t: CharSequence, l: ((DialogInterface, Int) -> Unit)?): Builder { neu = t to l; return this }
        fun setCancelable(c: Boolean): Builder { cancelable = c; return this }
        fun setOnCancelListener(l: (DialogInterface) -> Unit): Builder { onCancel = l; return this }
        fun setOnDismissListener(l: () -> Unit): Builder { onDismiss = l; return this }
        /** the main button is red (removing or deleting something) */
        fun setDanger(d: Boolean): Builder { danger = d; return this }
        /** the negative button runs its action but the window stays (a progress window whose Stop button must not close it) */
        fun setNegativeKeepsOpen(k: Boolean): Builder { negKeepsOpen = k; return this }
        fun create(): Dlg = Dlg(a, this)
        fun show(): Dlg = create().also { it.show() }
    }

    class Dlg internal constructor(private val a: MainActivity, private val b: Builder) : DialogInterface {
        private val dialog = Dialog(a).apply { requestWindowFeature(Window.FEATURE_NO_TITLE) }
        private var msgView: TextView? = null
        private var msgText: CharSequence? = b.message
        val window: Window? get() = dialog.window

        fun setMessage(t: CharSequence?) { msgText = t; msgView?.text = t }
        fun setOnDismissListener(l: () -> Unit) { dialog.setOnDismissListener { l() } }
        fun isShowing(): Boolean = dialog.isShowing
        override fun dismiss() { try { dialog.dismiss() } catch (e: Exception) { } }
        override fun cancel() { try { dialog.cancel() } catch (e: Exception) { } }

        private fun rowView(icon: String?, label: CharSequence, danger: Boolean, checked: Boolean?, note: String? = null, click: () -> Unit): View = LinearLayout(a).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            setPadding(a.dp(12), a.dp(12), a.dp(12), a.dp(12)); background = ripple(a, 14); isClickable = true
            val ink = if (danger) RED else Theme.ink
            if (icon != null) addView(GlyphIcon(a, icon).apply { tint = ink; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, a.lp(22, 22, end = 14))
            addView(LinearLayout(a).apply {
                orientation = LinearLayout.VERTICAL
                addView(a.label(label.toString(), 16f, ink))
                if (note != null) addView(a.label(note, 13f, Theme.grey), a.lp(top = 2))
            }, LinearLayout.LayoutParams(0, -2, 1f))
            if (checked != null) addView(GlyphIcon(a, "check").apply { tint = Theme.acc; visibility = if (checked) View.VISIBLE else View.INVISIBLE; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, a.lp(20, 20, start = 8))
            setOnClickListener { click() }
        }

        private fun button(text: CharSequence, primary: Boolean, danger: Boolean, click: () -> Unit): View = TextView(a).apply {
            this.text = text; textSize = 15f; setTypeface(null, android.graphics.Typeface.BOLD); gravity = Gravity.CENTER; maxLines = 2
            setPadding(a.dp(18), a.dp(10), a.dp(18), a.dp(10)); minHeight = a.dp(44); isClickable = true
            if (primary) { setTextColor(if (danger) -1 else Theme.onAcc); background = a.rip(a.box(if (danger) RED else Theme.acc, Theme.R_BTN, 0)) }
            else { setTextColor(if (danger) RED else Theme.acc); background = ripple(a, Theme.R_BTN) }
            setOnClickListener { click() }
        }

        /** text and fields of a custom view get the dialog colours (the views were made for the system dialog, which had its own) */
        private fun paint(v: View) {
            when (v) {
                is EditText -> { v.setTextColor(Theme.ink); v.setHintTextColor(Theme.hint); v.background = a.box(Theme.field, 12, 0); v.setPadding(a.dp(12), a.dp(10), a.dp(12), a.dp(10)) }
                is CheckBox -> v.setTextColor(Theme.ink)
                is TextView -> if (v.tag != "keep" && v !is android.widget.Button) v.setTextColor(if (v.textSize / v.resources.displayMetrics.scaledDensity <= 13.5f) Theme.grey else Theme.ink)
            }
            if (v is ViewGroup) for (i in 0 until v.childCount) paint(v.getChildAt(i))
        }

        fun show() {
            b.onDismiss?.let { l -> dialog.setOnDismissListener { l() } }
            val wide = wide(a)
            val dm = a.resources.displayMetrics
            val anchorView = if (b.popup && wide) anchor() else null
            val shape = GradientDrawable().apply {
                setColor(Theme.sheet)
                val r = a.dp(RADIUS_DP).toFloat()
                // one radius for all four corners on a tablet, so the shadow takes exactly the same round shape
                if (wide) cornerRadius = r else cornerRadii = floatArrayOf(r, r, r, r, 0f, 0f, 0f, 0f)
                if (wide) setStroke(a.dp(1), Theme.line)
            }
            val card = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; background = shape; setPadding(a.dp(10), a.dp(if (wide) 10 else 8), a.dp(10), a.dp(10)); elevation = if (wide) a.dp(8).toFloat() else 0f; isClickable = true }
            if (!wide) card.addView(View(a).apply { background = a.box(Theme.stepOff, 3, 0) }, a.lp(36, 4).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.bottomMargin = a.dp(6) })
            b.title?.let { card.addView(a.label(it.toString(), 18f, Theme.ink, true), a.lp(top = 6, bottom = 6).also { p -> p.marginStart = a.dp(8); p.marginEnd = a.dp(8) }) }

            val body = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            b.header?.let { body.addView(it) }
            msgText?.let { m -> body.addView(a.label(m.toString(), 15f, Theme.ink).also { msgView = it }, a.lp(top = 2, bottom = 8).also { p -> p.marginStart = a.dp(8); p.marginEnd = a.dp(8) }) }
            b.view?.let { v -> paint(v); (v.parent as? ViewGroup)?.removeView(v); body.addView(v, LinearLayout.LayoutParams(-1, -2).also { p -> p.bottomMargin = a.dp(6) }) }
            for (r in b.rows) body.addView(rowView(r.icon, r.label, r.danger, null, r.note) { dismiss(); r.run() })
            if (b.adv.isNotEmpty()) {
                val inside = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE; setPadding(a.dp(22), 0, 0, 0) }
                for (r in b.adv) inside.addView(rowView(r.icon, r.label, r.danger, null, r.note) { dismiss(); r.run() })
                val chevron = GlyphIcon(a, "chevron").apply { tint = Theme.grey; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }
                val title = b.advTitle ?: "Advanced"
                val head = rowView("sliders", title, false, null, b.advNote) {}
                (head as LinearLayout).addView(chevron, a.lp(18, 18, start = 8))
                head.contentDescription = "$title, closed"
                head.setOnClickListener {
                    val open = inside.visibility != View.VISIBLE
                    inside.visibility = if (open) View.VISIBLE else View.GONE
                    chevron.rotation = if (open) 90f else 0f
                    head.contentDescription = "$title, " + if (open) "open" else "closed"
                }
                body.addView(head); body.addView(inside)
            }
            for (r in b.footer) body.addView(rowView(r.icon, r.label, r.danger, null, r.note) { dismiss(); r.run() })
            val items = b.items
            if (items != null) {
                val multi = b.multi
                var picked = b.checkedIndex
                val views = ArrayList<View>()
                for ((i, t) in items.withIndex()) {
                    val v = rowView(null, t, false, if (multi != null) multi[i] else if (b.single) i == picked else null) {
                        when {
                            multi != null -> { multi[i] = !multi[i]; (views[i] as ViewGroup).let { g -> g.getChildAt(g.childCount - 1).visibility = if (multi[i]) View.VISIBLE else View.INVISIBLE }; b.onMulti?.invoke(this, i, multi[i]) }
                            b.single -> { picked = i; for ((k, w) in views.withIndex()) (w as ViewGroup).let { g -> g.getChildAt(g.childCount - 1).visibility = if (k == i) View.VISIBLE else View.INVISIBLE }; b.onItem?.invoke(this, i) }
                            else -> { dismiss(); b.onItem?.invoke(this, i) }
                        }
                    }
                    views.add(v); body.addView(v)
                }
            }
            val scroll = CappedScroll(a, (dm.heightPixels * 0.62f).toInt()).apply { addView(body); isVerticalScrollBarEnabled = false }
            card.addView(scroll, LinearLayout.LayoutParams(-1, -2))

            if (b.pos != null || b.neg != null || b.neu != null) {
                val bar = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
                b.neu?.let { n -> bar.addView(button(n.first, false, false) { n.second?.invoke(this, DialogInterface.BUTTON_NEUTRAL); dismiss() }) }
                bar.addView(View(a), LinearLayout.LayoutParams(0, 1, 1f))
                b.neg?.let { n -> bar.addView(button(n.first, false, false) { n.second?.invoke(this, DialogInterface.BUTTON_NEGATIVE); if (!b.negKeepsOpen) dismiss() }) }
                b.pos?.let { p -> bar.addView(button(p.first, true, b.danger) { p.second?.invoke(this, DialogInterface.BUTTON_POSITIVE); dismiss() }, a.lp(-2, start = 6)) }
                card.addView(bar, a.lp(top = 8))
            }

            dialog.setCancelable(b.cancelable)
            dialog.setOnCancelListener { b.onCancel?.invoke(this) }
            // tablet: clear room around the card inside the window, else the window edge cuts the shadow into a square behind the round corners
            val pad = if (wide) a.dp(16) else 0
            val holder = FrameLayout(a).apply {
                setPadding(pad, pad, pad, pad); clipToPadding = false; clipChildren = false
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
                setOnClickListener { if (b.cancelable) cancel() }   // a tap in the clear room is a tap outside the card
                addView(card, FrameLayout.LayoutParams(-1, -2))
            }
            holder.isFocusable = false
            dialog.setContentView(holder, ViewGroup.LayoutParams(-1, -2))
            val win = dialog.window ?: return dialog.show()
            win.setBackgroundDrawableResource(android.R.color.transparent)
            win.setElevation(0f)   // the square shadow of the system dialog window is off: only the round card has one
            win.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
            win.setDimAmount(if (anchorView != null) 0.10f else 0.40f)
            if (!wide) { win.setGravity(Gravity.BOTTOM); win.setWindowAnimations(android.R.style.Animation_InputMethod) }
            val width = if (!wide) -1 else if (anchorView != null) a.dp(300) else minOf(a.dp(440), dm.widthPixels - a.dp(32))
            if (anchorView != null) {
                // under the button, its right edge on the button's right edge; above it when there is no room below
                val loc = IntArray(2); anchorView.getLocationOnScreen(loc)
                card.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(dm.heightPixels, View.MeasureSpec.AT_MOST))
                val h = card.measuredHeight
                val px = (loc[0] + anchorView.width - width).coerceIn(a.dp(8), maxOf(a.dp(8), dm.widthPixels - width - a.dp(8)))
                var py = loc[1] + anchorView.height + a.dp(4)
                if (py + h > dm.heightPixels - a.dp(8)) py = (loc[1] - h - a.dp(4)).coerceAtLeast(a.dp(8))
                win.setGravity(Gravity.TOP or Gravity.START)
                win.attributes = win.attributes.apply { x = maxOf(0, px - pad); y = maxOf(0, py - pad) }
            } else if (wide) win.setGravity(Gravity.CENTER)
            dialog.show()
            Theme.blur(dialog.window)
            win.setLayout(if (width < 0) width else minOf(width + 2 * pad, dm.widthPixels), WindowManager.LayoutParams.WRAP_CONTENT)
        }
    }
}
