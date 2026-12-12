package com.moveit.companion

import android.widget.LinearLayout
import android.widget.Toast
import java.text.DateFormat
import java.util.Calendar
import java.util.Date

/**
 * Local Chat, small helpers shared by the one-to-one and the group conversation screens (Phase 5B): one wording for the delivery status, times and day lines,
 * folding of long messages, the copy action (native clipboard, marked sensitive on Android 13+) and the long-press menu.
 */
internal object ChatMessageKit {
    const val PAGE = 50   // messages shown per page; "Load earlier messages" adds one more page

    fun toast(a: MainActivity, t: String) = Toast.makeText(a, t, Toast.LENGTH_LONG).show()

    /** the delivery status of a message this phone sent (the same words as on the laptop) */
    fun status(s: String) = when (s) { "sending" -> "sending…"; "sent" -> "sent"; "delivered" -> "delivered"; "failed" -> "not sent"; else -> "" }

    /** an input method may give CR or CRLF; the saved text and every other device use LF */
    fun newlines(t: String) = t.replace("\r\n", "\n").replace('\r', '\n')

    /** a long message is folded to at most 10 lines / 600 characters (never in the middle of an emoji); copying always copies all of it */
    fun folded(t: String): String {
        val n = newlines(t)
        val f = n.lineSequence().take(10).joinToString("\n").take(600)
        if (f.length == n.length) return t
        val b = java.text.BreakIterator.getCharacterInstance().apply { setText(n) }   // whole characters: Hindi vowel signs and joined emoji stay together
        val end = if (b.isBoundary(f.length)) f.length else b.preceding(f.length)
        return n.substring(0, end).trimEnd() + "…"
    }

    /** copies [text]; on Android 13+ it is marked sensitive (the system hides it in its preview), and a private message is not kept anywhere else */
    fun copy(a: MainActivity, text: String) {
        try {
            val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
            val clip = android.content.ClipData.newPlainText("Move It message", text)
            if (android.os.Build.VERSION.SDK_INT >= 33) clip.description.extras = android.os.PersistableBundle().apply { putBoolean("android.content.extra.IS_SENSITIVE", true) }
            cm.setPrimaryClip(clip)
            if (android.os.Build.VERSION.SDK_INT < 33) toast(a, "Message copied.")   // Android 13+ shows its own confirmation
        } catch (e: Exception) { toast(a, "Could not copy the message.") }
    }

    /** the long-press menu of one message */
    fun menu(a: MainActivity, names: List<String>, acts: List<() -> Unit>, icons: List<String?>? = null, danger: Set<Int> = emptySet()) {
        ChatSheet.menu(a, names.mapIndexed { i, n -> ChatSheet.Row(icons?.getOrNull(i) ?: iconFor(n), n, i in danger, acts[i]) })
    }

    /** the line icon of a menu row, chosen by its words (every row of every chat menu has one) */
    private fun iconFor(n: String): String? = when {
        n.startsWith("Copy") -> "copy"
        n.startsWith("Retry") || n.startsWith("Send again") -> "retry"
        n.startsWith("Contact info") -> "person"
        n.startsWith("Group info") -> "info"
        n.contains("isappearing") -> "history"
        n.contains("one-view", true) -> "oneview"
        n.startsWith("Search") -> "search"
        n.startsWith("Remote access") -> "globe"
        n.startsWith("Set address") -> "pencil"
        n.startsWith("Default hosting") -> "sliders"
        n.startsWith("Encryption") -> "lock"
        n.startsWith("Groups") -> "people"
        n.contains("lock", true) -> "lock"
        n.contains("background", true) -> "bell"
        n.startsWith("Remove") || n.startsWith("Delete") -> "trash"
        else -> null
    }

    /** unsent text of each conversation, in memory only (as on the laptop): it is never written to storage */
    val drafts = java.util.concurrent.ConcurrentHashMap<String, String>()

    /** Ctrl+Enter on a hardware keyboard sends; Enter alone still starts a new line */
    fun ctrlEnter(input: android.widget.EditText, send: android.view.View) = input.setOnKeyListener { _, code, e ->
        val hit = code == android.view.KeyEvent.KEYCODE_ENTER && e.isCtrlPressed
        if (hit && e.action == android.view.KeyEvent.ACTION_DOWN && e.repeatCount == 0 && send.isEnabled) send.performClick()
        hit
    }

    // ---- time ----
    private fun dayKey(ms: Long): Int { val c = Calendar.getInstance().apply { timeInMillis = ms }; return c.get(Calendar.YEAR) * 1000 + c.get(Calendar.DAY_OF_YEAR) }

    /** the time for today, the date and the time for an older message */
    fun stamp(ms: Long): String {
        val d = Date(ms)
        return if (dayKey(ms) == dayKey(System.currentTimeMillis())) DateFormat.getTimeInstance(DateFormat.SHORT).format(d)
        else DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT).format(d)
    }

    /** the time of day only (Phase 2a): the date is on the day line between the messages, not inside the bubble */
    fun time(ms: Long): String = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(ms))

    /** a round-less icon button for a header (no background): [kind] is a GlyphIcon name */
    fun iconButton(a: MainActivity, kind: String, desc: String, tap: () -> Unit): android.view.View = android.widget.FrameLayout(a).apply {
        contentDescription = desc; isClickable = true; setOnClickListener { ChatSheet.tapped(this); tap() }
        addView(GlyphIcon(a, kind).apply { tint = Theme.ink; importantForAccessibility = android.view.View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(a.dp(22), a.dp(22), android.view.Gravity.CENTER))
    }

    private fun dayText(ms: Long): String {
        val k = dayKey(ms)
        if (k == dayKey(System.currentTimeMillis())) return "Today"
        val y = Calendar.getInstance().apply { add(Calendar.DAY_OF_YEAR, -1) }
        if (k == dayKey(y.timeInMillis)) return "Yesterday"
        return DateFormat.getDateInstance(DateFormat.FULL).format(Date(ms))
    }

    /** a centred line when the day changes; returns the day of this message */
    fun addDay(a: MainActivity, list: LinearLayout, ms: Long, lastDay: Int): Int {
        val k = dayKey(ms)
        if (k != lastDay) list.addView(a.label(dayText(ms), 12f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 12))
        return k
    }
}
