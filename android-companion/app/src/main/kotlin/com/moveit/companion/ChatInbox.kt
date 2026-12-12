package com.moveit.companion

import android.content.Context
import android.graphics.Typeface
import android.view.Gravity
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Local Chat conversation list (Phase 11B): every paired device and every healthy group as one row, newest conversation first, with a short preview, the time,
 * an unread number and a connected dot. Tapping a row opens that conversation.
 * Nothing here sends, stores or decrypts anything: the preview is the newest message that is already saved on this phone, drawn only on the Chat page (which the app lock covers).
 * The "read" marks are only the ID of the newest message that was on screen. They stay on this phone and are never sent to the other device.
 * Limit: a message that disappeared before it was read is not counted as unread.
 */
internal data class ChatListItem(val key: String, val title: String, val preview: String, val ts: Long, val unread: Int, val online: Boolean, val group: Boolean, val platform: String = "")

internal object ChatReadMarks {
    private val gate = Any()
    private val mem = java.util.concurrent.ConcurrentHashMap<String, String>()   // Incognito
    private fun read(c: Context, key: String): String? = if (ChatMode.incognito(c)) mem[key] else prefs(c).getString(key, null)
    private fun write(c: Context, key: String, v: String) { if (ChatMode.incognito(c)) mem[key] = v else prefs(c).edit().putString(key, v).apply() }
    fun forgetMemory() { mem.clear() }
    private fun prefs(c: Context) = c.getSharedPreferences("moveit_chat_read", Context.MODE_PRIVATE)

    /** how many messages from the other side came after the last one that was on screen. A conversation seen for the first time counts what is already there as read. */
    fun unread(c: Context, key: String, msgs: List<Pair<String, Boolean>>): Int = synchronized(gate) {
        val last = read(c, key)
        if (last == null) {
            write(c, key, if (msgs.isNotEmpty()) msgs.last().first else "")   // "" = nothing was there yet: the first message that arrives is unread
            return 0
        }
        var from = 0
        if (last.isNotEmpty()) {
            val i = msgs.indexOfLast { it.first == last }
            if (i < 0) return 0   // that message is gone (disappeared): we cannot tell, so nothing is called unread
            from = i + 1
        }
        var n = 0
        for (k in from until msgs.size) if (!msgs[k].second) n++
        n
    }

    fun markRead(c: Context, key: String, newestId: String?) {
        if (newestId.isNullOrEmpty()) return
        synchronized(gate) { if (read(c, key) != newestId) write(c, key, newestId) }
    }

    fun forget(c: Context, key: String) { synchronized(gate) { mem.remove(key); prefs(c).edit().remove(key).apply() } }
}

internal object ChatInbox {
    private fun oneLine(t: String): String { val s = t.replace('\r', ' ').replace('\n', ' ').trim(); return if (s.length > 70) s.take(70) + "…" else s }

    fun items(a: MainActivity): List<ChatListItem> {
        val out = ArrayList<ChatListItem>()
        for (d in ChatDevices.all(a)) {
            val h = ChatStore.history(a, d.id)
            val last = h.lastOrNull()
            val preview = when {
                last == null -> if (d.platform == "android") "Android" else "Windows"
                last.view != 0 -> "One-view message"
                else -> (if (last.mine) "You: " else "") + oneLine(last.text)
            }
            out.add(ChatListItem(d.id, ChatProfiles.nameOf(d), preview, last?.ts ?: 0L, ChatReadMarks.unread(a, d.id, h.map { it.id to it.mine }), ChatEngine.isOnline(d.id), false, d.platform))
        }
        for (g in ChatGroups.all(a)) {
            if (!ChatGroups.intact(a, g)) continue
            val key = "g:" + g.id
            val h = ChatGroupStore.history(a, g.id)
            val last = h.lastOrNull()
            val preview = when {
                last == null -> "Group  •  " + g.members.size + (if (g.members.size == 1) " device" else " devices")
                last.view != 0 -> "One-view message"
                else -> (if (last.mine) "You" else (ChatDevices.get(a, last.from)?.let { ChatProfiles.nameOf(it) } ?: "Member")) + ": " + oneLine(last.text)
            }
            out.add(ChatListItem(key, g.name, preview, if (last == null) 0L else (if (last.at > 0) last.at else last.ts), ChatReadMarks.unread(a, key, h.map { it.id to it.mine }), false, true))
        }
        return out.sortedWith(compareByDescending<ChatListItem> { it.ts }.thenBy { it.title.lowercase() })
    }

    private fun time(a: MainActivity, ms: Long): String {
        if (ms <= 0) return ""
        val now = System.currentTimeMillis()
        val day = 86_400_000L
        val sameDay = java.text.SimpleDateFormat("yyyyDDD", java.util.Locale.US).let { it.format(java.util.Date(ms)) == it.format(java.util.Date(now)) }
        return when {
            sameDay -> android.text.format.DateFormat.getTimeFormat(a).format(java.util.Date(ms))
            now - ms < 6 * day -> java.text.SimpleDateFormat("EEE", java.util.Locale.getDefault()).format(java.util.Date(ms))
            else -> android.text.format.DateFormat.getDateFormat(a).format(java.util.Date(ms))
        }
    }

    /** fills [box] with one tappable row per conversation; [open] gets the key ("g:..." = a group) */
    var query = ""   // the name filter of the list

    fun fill(a: MainActivity, box: LinearLayout, open: (ChatListItem) -> Unit) {
        box.removeAllViews()
        val items = try { items(a) } catch (e: Exception) { emptyList() }
        if (items.isEmpty()) { box.addView(a.label("No conversations yet. Pair a device first.", 12f, Theme.grey)); return }
        for (item in items.filter { it.title.contains(query, true) }) box.addView(row(a, item, open), a.lp(bottom = 8))
    }

    /** a round picture: the photo the device sent (or, with [own], our own photo); without one a device icon (laptop for Windows, phone for Android, people for a group). [kind] "tablet", "phone" or "laptop" overrides the platform icon; when [peerId] is given the kind the device told us is used. [name] only picks the colour. */
    fun avatar(a: MainActivity, name: String, size: Int, platform: String = "", group: Boolean = false, kind: String = "", peerId: String? = null, own: Boolean = false): View {
        val colors = intArrayOf(0xFF2B6FEA.toInt(), 0xFF7C4DDB.toInt(), 0xFFC2417A.toInt(), 0xFFB45309.toInt(), 0xFF0E7490.toInt(), 0xFF4F5B93.toInt())
        var photo: android.graphics.Bitmap? = null
        var told = kind
        if (own) { val o = ChatProfiles.own(); photo = ChatProfiles.photoBitmap("own:" + o.ver, o.photo); told = ChatProfiles.ownKind(a) }
        else if (!group && peerId != null) ChatProfiles.peer(peerId)?.let { photo = ChatProfiles.photoBitmap(peerId + ":" + it.ver, it.photo); if (told.isEmpty()) told = it.kind }
        val icon = if (group) "people" else if (told == "tablet" || told == "phone" || told == "laptop") told else if (platform == "android") "phone" else "laptop"
        val px = a.dp((size * 55) / 100)
        return android.widget.FrameLayout(a).apply {
            background = a.box(colors[(name.hashCode() and 0x7fffffff) % colors.size], size / 2, 0)
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            val pic = photo
            if (pic != null) {
                clipToOutline = true   // the round background cuts the picture to a circle
                addView(android.widget.ImageView(a).apply { setImageBitmap(pic); scaleType = android.widget.ImageView.ScaleType.CENTER_CROP; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(-1, -1))
            } else addView(GlyphIcon(a, icon).apply { tint = -1; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(px, px, Gravity.CENTER))
        }
    }

    private fun row(a: MainActivity, item: ChatListItem, open: (ChatListItem) -> Unit): View {
        val outer = LinearLayout(a).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(a.dp(12), a.dp(12), a.dp(16), a.dp(12))
            background = a.rip(a.box(Theme.field, Theme.R_BTN))
            isClickable = true
            minimumHeight = a.dp(56)   // a comfortable touch target
        }
        outer.addView(avatar(a, item.title, 48, item.platform, item.group, peerId = if (item.group) null else item.key), a.lp(48, 48, end = 12))
        val r = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        outer.addView(r, LinearLayout.LayoutParams(0, -2, 1f))
        val top = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val dot = View(a).apply { background = a.box(if (item.online && !item.group) Theme.ok else Theme.stepOff, 5, 0); importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }
        top.addView(dot, a.lp(9, 9, end = 8))
        val title = a.label(item.title, 16f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END; if (item.unread > 0) setTypeface(null, Typeface.BOLD) }
        top.addView(title, LinearLayout.LayoutParams(0, -2, 1f))
        top.addView(a.label(time(a, item.ts), 11f, Theme.grey), a.lp(w = -2, start = 8))
        r.addView(top)
        val bottom = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val sub = a.label(item.preview, 14f, Theme.grey).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END }
        bottom.addView(sub, LinearLayout.LayoutParams(0, -2, 1f))
        if (item.unread > 0) {
            val badge = a.label(if (item.unread > 99) "99+" else item.unread.toString(), 11f, Theme.onAcc, true).apply {
                gravity = Gravity.CENTER; minWidth = a.dp(20); setPadding(a.dp(6), a.dp(1), a.dp(6), a.dp(1))
                background = a.box(Theme.acc, 10, 0); importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            }
            bottom.addView(badge, a.lp(w = -2, start = 8))
        }
        r.addView(bottom, a.lp(top = 4, start = 17))
        val state = if (item.group) "group" else if (item.online) "connected" else "not connected"
        outer.contentDescription = item.title + ", " + state + (if (item.unread > 0) ", " + item.unread + " unread" else "") + (if (item.preview.isNotEmpty()) ", " + item.preview else "")
        outer.setOnClickListener { open(item) }
        return outer
    }
}
