package com.moveit.companion

import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.SystemClock
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView

/**
 * Phase 9: several devices at once. One row per device: name (and address, so two devices with the same name can be told apart), percent, bar,
 * speed, file i of n, time left, and its OWN Cancel. Used by the receive screen (several senders) and by "send to several phones".
 * Main thread only. Every value shown comes from the real P2pProgress / P2pResult of that device; nothing is invented.
 */
class TransferRows(private val a: MainActivity, private val onCancel: (String) -> Unit) {

    private class Row(
        val id: String, val name: String, val box: LinearLayout, val pct: TextView, val bar: ProgressBar,
        val info: TextView, val file: TextView, val cancel: TextView
    ) {
        var done = 0L; var total = 0L
        var at = 0L; var atDone = 0L; var speed = 0L   // smoothed speed (same smoothing as the single transfer screen)
        var live = true                                  // false once this device has ended (done, failed or cancelled)
    }

    val view = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
    private val rows = LinkedHashMap<String, Row>()

    fun has(id: String) = rows.containsKey(id)

    /** adds the row of one device. [windows]: the other device is a Windows laptop (logo), otherwise an Android phone. */
    fun add(id: String, name: String, sub: String, windows: Boolean, text: String) {
        if (rows.containsKey(id)) return
        val colour = if (windows) Theme.TILE_BLUE else Theme.TILE_GREEN
        val tile = FrameLayout(a).apply { background = GradientDrawable().apply { cornerRadius = a.dp(12).toFloat(); setColor(colour) } }
        tile.addView(GlyphIcon(a, if (windows) "windows" else "android").apply { tint = Color.WHITE; eyeColor = colour }, FrameLayout.LayoutParams(a.dp(22), a.dp(22), Gravity.CENTER))
        val title = a.label(name, 15f, Theme.ink, true).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END }
        val subV = a.label(sub, 11f, Theme.grey).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END; visibility = if (sub.isEmpty()) View.GONE else View.VISIBLE }
        val names = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; addView(title); addView(subV) }
        val pct = a.label("0%", 15f, Theme.acc, true)
        val head = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        head.addView(tile, LinearLayout.LayoutParams(a.dp(40), a.dp(40)).also { it.marginEnd = a.dp(12) })
        head.addView(names, LinearLayout.LayoutParams(0, -2, 1f))
        head.addView(pct)
        val bar = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 1000 }
        val info = a.label(text, 12f, Theme.grey)
        val file = a.label("", 12f, Theme.grey).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE; visibility = View.GONE }
        val cancel = TextView(a).apply {
            this.text = "Cancel"; textSize = a.ts(13f); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER; setTextColor(Theme.err)
            setPadding(a.dp(16), a.dp(10), a.dp(16), a.dp(10)); minimumHeight = a.dp(40)
            background = a.rip(GradientDrawable().apply { cornerRadius = a.dp(Theme.R_BTN).toFloat(); setColor(Theme.field); setStroke(a.dp(1), 0x88EF4444.toInt()) })
            isClickable = true; contentDescription = "Cancel the transfer with $name"
            setOnClickListener { onCancel(id) }
        }
        val box = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; setPadding(a.dp(14), a.dp(12), a.dp(14), a.dp(12))
            background = GradientDrawable().apply { cornerRadius = a.dp(16).toFloat(); setColor(Theme.field); setStroke(a.dp(1), Theme.line) }
            addView(head)
            addView(bar, LinearLayout.LayoutParams(-1, a.dp(10)).also { it.topMargin = a.dp(10) })
            addView(info, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(6) })
            addView(file, LinearLayout.LayoutParams(-1, -2).also { it.topMargin = a.dp(2) })
            addView(cancel, LinearLayout.LayoutParams(-2, -2).also { it.topMargin = a.dp(8); it.gravity = Gravity.END })
        }
        view.addView(box, LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = a.dp(10) })
        rows[id] = Row(id, name, box, pct, bar, info, file, cancel)
    }

    fun remove(id: String) {
        val r = rows.remove(id) ?: return
        view.removeView(r.box)
    }

    /** a status line of the device (for example "Waiting for ... to accept") */
    fun status(id: String, text: String) {
        val r = rows[id] ?: return
        if (r.live) r.info.text = text
    }

    /** the connection of this device was cut and may come back: the row waits, its Cancel stays */
    fun pause(id: String, text: String) {
        val r = rows[id] ?: return
        r.live = true; r.speed = 0L; r.at = 0L
        r.info.text = text; r.pct.setTextColor(Theme.warn)
    }

    /** this device runs again after a pause */
    fun resume(id: String, text: String) {
        val r = rows[id] ?: return
        r.live = true; r.pct.setTextColor(Theme.acc); r.info.text = text; r.cancel.visibility = View.VISIBLE
    }

    fun progress(p: P2pProgress) {
        val r = rows[p.id] ?: return
        if (!r.live) return
        val now = SystemClock.elapsedRealtime()
        r.done = p.done; r.total = p.total
        if (r.at == 0L) { r.at = now; r.atDone = p.done }
        if (now - r.at >= 400) {
            val inst = maxOf(0L, p.done - r.atDone) * 1000 / (now - r.at)
            r.speed = if (r.speed <= 0L) inst else (r.speed * 7 + inst * 3) / 10
            r.at = now; r.atDone = p.done
        }
        val pm = if (p.total > 0) (p.done * 1000 / p.total).toInt().coerceIn(0, 1000) else 0
        r.bar.progress = pm; r.pct.text = "${pm / 10}%"; r.pct.setTextColor(Theme.acc)
        val parts = ArrayList<String>()
        if (r.speed > 0L) parts.add(a.fmtBytes(r.speed) + "/s")
        if (p.count > 0 && p.file.isNotEmpty()) parts.add("file ${p.index} of ${p.count}")
        parts.add(a.fmtBytes(p.done) + " of " + a.fmtBytes(p.total))
        if (r.speed > 0L && p.total > p.done) parts.add(a.fmtTime((p.total - p.done) / r.speed) + " left")
        r.info.text = parts.joinToString("  \u2022  ")
        if (p.file.isEmpty()) r.file.visibility = View.GONE else { r.file.text = p.file.replace('\\', '/').substringAfterLast('/'); r.file.visibility = View.VISIBLE }
    }

    /** this device is finished. tone: 1 done, 2 stopped (cancelled / declined), 3 failed. Only this row changes. */
    fun end(id: String, label: String, tone: Int, text: String) {
        val r = rows[id] ?: return
        r.live = false
        val col = when (tone) { 1 -> Theme.ok; 2 -> Theme.warn; else -> Theme.err }
        r.pct.text = label; r.pct.setTextColor(col)
        if (tone == 1) { r.bar.progress = 1000; if (r.total > 0) r.done = r.total }
        r.info.text = text; r.file.visibility = View.GONE; r.cancel.visibility = View.GONE
    }

    /** name and percent of every device that is still running (for the one notification) */
    fun lines(): List<Pair<String, Int>> = rows.values.filter { it.live }.map { Pair(it.name, if (it.total > 0) (it.done * 100 / it.total).toInt().coerceIn(0, 100) else 0) }

    /** bytes done and bytes in all (all rows, so the total bar does not jump back when one device finishes) */
    fun totals(): Pair<Long, Long> {
        var d = 0L; var t = 0L
        for (r in rows.values) { d += r.done; t += r.total }
        return Pair(d, t)
    }
}
