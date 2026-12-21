package com.moveit.companion

import android.app.Dialog
import android.graphics.Rect
import android.text.InputFilter
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.Window
import android.view.WindowManager
import android.widget.EditText
import android.widget.GridLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView

/**
 * Local Chat, messages (Phase 3 part 1): the conversation with ONE paired device. Both devices need the chat pages open (the listener only runs then).
 * Messages travel encrypted (ChatCrypto.kt) and are saved encrypted (ChatVault.kt): the page says both, and only while it is true.
 * Phase 5B: the same level as the group screen (long-press menu with copy and retry, sensitive clipboard, length counter without a silent cut, folded long messages, LF newlines),
 * search (ChatSearchScreen.kt), earlier messages in pages of 50, a day line between days, and a Retry button that stays, is switched off while it sends and shows why it failed.
 */
class ChatConversationScreen(private val a: MainActivity) {
    private val ACCENT = 0xFF2B7FFF.toInt()
    private val SENT = 0xFF2B6FEA.toInt()
    private var peer: String? = null
    private var stateFor: String? = null               // the conversation the draft / page state below belongs to (kept while the search page is open)
    private var name = ""
    private var draft: String
        get() = stateFor?.let { ChatMessageKit.drafts[it] } ?: ""
        set(v) { val k = stateFor ?: return; if (v.isEmpty()) ChatMessageKit.drafts.remove(k) else ChatMessageKit.drafts[k] = v }
    private var listView: LinearLayout? = null
    private var sendBtn: View? = null
    internal var scroller: ScrollView? = null
    private var hintView: android.widget.TextView? = null
    private var tooLong = false                          // the box holds more than the limit: Send stays off and the line under the box says by how much
    private val opened = HashSet<String>()               // long messages the person unfolded (this page only)
    private val retrying = HashSet<String>()             // messages that are being sent again right now (the button stays, switched off)
    private val failReason = HashMap<String, String>()   // message ID -> why the last attempt to send it again failed (memory only)
    private var shown = ChatMessageKit.PAGE              // how many of the newest messages are drawn
    private var focusRef: String? = null                 // a message to show in context (used once)
    private var returnTo: (() -> Unit)? = null           // where Back goes (the search page, when the message was opened from a search)
    private val search by lazy { ChatSearchScreen(a) }

    private fun toast(t: String) = ChatMessageKit.toast(a, t)

    private fun leave() {   // the page is replaced (by Back or by the search page): nothing of it keeps listening
        peer = null; ChatEngine.visiblePeer = null; listView = null; sendBtn = null; hintView = null
        ChatEngine.onChange = null; ChatEngine.onPresence = null
    }

    /** when this device will erase the message (its own stored time; the other device is not needed) */
    private fun deletes(m: ChatMsg): String {
        if (m.ttl <= 0) return ""
        val after = if (m.ttl < 60) "${m.ttl} sec" else if (m.ttl < 3600) "${m.ttl / 60} min" else if (m.ttl < 86400) "${m.ttl / 3600} hour" else "${m.ttl / 86400} day"
        if (m.expires <= 0) return "  •  deletes $after after delivery"
        val date = java.util.Date(m.expires)
        val format = if (android.text.format.DateUtils.isToday(m.expires)) java.text.DateFormat.getTimeInstance() else java.text.DateFormat.getDateTimeInstance()
        return "  •  deletes at ${format.format(date)} ($after)"
    }

    private fun refresh() { val l = listView; val p = peer; if (l == null || p == null) return; val s = scroller; val atEnd = s != null && !s.canScrollVertically(1); fill(l, p); if (atEnd) s?.post { s.scrollTo(0, 1_000_000) } }

    fun show(deviceId: String, focus: String? = null, backTo: (() -> Unit)? = null) {
        val d = ChatDevices.get(a, deviceId) ?: return
        if (stateFor != deviceId) { stateFor = deviceId; shown = ChatMessageKit.PAGE; opened.clear(); retrying.clear(); failReason.clear(); returnTo = null }
        if (backTo != null) returnTo = backTo
        focusRef = focus
        peer = deviceId
        ChatEngine.visiblePeer = deviceId
        name = ChatProfiles.nameOf(d)
        tooLong = draft.length > ChatEngine.MAX_TEXT
        ChatEngine.onChange = { p -> a.runOnUiThread { if (peer == p) refresh(); a.chat.fillSide() } }
        a.showPage("Local Chat", { val r = returnTo; leave(); stateFor = null; focusRef = null; if (r != null) r() else a.chat.show() }, a.chat.wide(), a.chat.wide()) {
            fun status(p: String) = if (ChatEngine.isOnline(p)) "Connected, encrypted" else "Offline. Messages wait on this device"
            val pv = a.label(status(deviceId), 13f, Theme.grey)
            ChatEngine.onPresence = { p -> a.runOnUiThread { if (peer == p) { pv.text = status(p); ChatModeUi.refreshPeer(p) } } }
            val ips = ChatPeers.ips(a, deviceId)
            val root = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            val input = EditText(a)
            fun sendOne() {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isBlank() || t.length > ChatEngine.MAX_TEXT) { toast("Write the message first (within the limit), then send it as one-view."); return }
                input.setText("")
                Thread {
                    val res = ChatEngine.sendOneView(a, deviceId, t)
                    val err = res.error
                    if (err != null) a.runOnUiThread {
                        if (!res.stored) { input.setText(t); draft = t; toast("$err Your text is back in the box.") }
                        else toast("$err It stays in the list: use Retry.")
                    }
                }.start()
            }
            fun details() {
                ChatSheet.Builder(a).setTitle("Encryption and privacy").setMessage(
                    "Messages are sent only over an encrypted connection to this device (its identity is verified first). Saved messages are encrypted on this phone.\n\n" +
                    "One-view: the other person can open it once, then it is erased on both devices (an unopened one is erased after 7 days).\n\n" +
                    (if (ips.isEmpty()) "Address: not known yet." else "Address: " + ips.joinToString(", ")))
                    .setPositiveButton("Close", null).show()
            }
            val head = LinearLayout(a).apply { gravity = Gravity.CENTER_VERTICAL }
            head.addView(ChatInbox.avatar(a, name, 40, ChatDevices.get(a, deviceId)?.platform ?: "", peerId = deviceId), a.lp(40, 40, end = 8))
            val who = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            who.addView(a.label(name, 18f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END })
            who.addView(pv)
            who.addView(ChatModeUi.bar(a, deviceId) { refresh() }.view)   // the live link chip, the one-tap swap and the notice (Phase 11)
            who.setOnClickListener { contactInfo(deviceId) { leave(); search.show(deviceId) { show(deviceId) } } }
            head.addView(who, LinearLayout.LayoutParams(0, -2, 1f))
            fun openSearch() { leave(); search.show(deviceId) { show(deviceId) } }
            fun info() = contactInfo(deviceId, ::openSearch)
            pv.setOnClickListener { info() }
            head.getChildAt(0).setOnClickListener { info() }
            head.addView(round("search", "Search messages", Theme.field, Theme.ink) { openSearch() }, a.lp(48, 48, end = 4))
            head.addView(round("more", "More options", Theme.field, Theme.ink) {
                val muted = ChatStore.muted(a, deviceId)   // the menu has only what is used every day; the rest is under Advanced in Contact info
                ChatMessageKit.menu(a, listOf("Contact info", "Search", if (muted) "Unmute notifications" else "Mute notifications", "Disappearing messages", "Send clipboard", "Clear chat", "Remove device"), listOf(
                    { info() }, { openSearch() }, { toggleMute(deviceId) }, { disappearing(deviceId) }, { sendClipboard(deviceId) }, { clearChat(deviceId) }, { ChatDevices.get(a, deviceId)?.let { a.chat.removeDevice(it) } }),
                    icons = listOf("person", "search", if (muted) "bell" else "bellOff", "history", "copy", "clear", "trash"), danger = setOf(6))
            }, a.lp(48, 48))
            root.addView(head)

            val inner = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            inner.addView(chip("End-to-end encrypted. Tap for details", "lock").apply { setOnClickListener { details() } }, centered())
            val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            listView = list
            inner.addView(list)
            ChatFilePanel.add(a, inner, deviceId)
            val sv = ScrollView(a).apply { addView(inner) }
            scroller = sv
            root.addView(sv, LinearLayout.LayoutParams(-1, 0, 1f))

            val hv = a.label("", 12f, Theme.grey)
            hintView = hv
            root.addView(hv)
            input.apply {
                hint = "Type a message"; setText(draft); maxLines = 5; textSize = 16f; background = null
                setTextColor(Theme.ink); setHintTextColor(Theme.hint)
                inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                addTextChangedListener(object : android.text.TextWatcher {
                    override fun afterTextChanged(s: android.text.Editable?) { draft = s?.toString() ?: ""; updateCount() }
                    override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
                    override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
                })
            }
            val send = round("send", "Send. Long press to send as one-view", ACCENT, -1) {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isNotBlank() && t.length <= ChatEngine.MAX_TEXT) {
                    input.setText("")
                    Thread { val err = ChatEngine.sendText(a, deviceId, t); if (err != null) a.runOnUiThread { toast("$err It stays in the list: use Retry.") } }.start()
                }
            }
            send.setOnLongClickListener { sendOne(); true }
            sendBtn = send
            ChatMessageKit.ctrlEnter(input, send)
            val bar = LinearLayout(a).apply { gravity = Gravity.BOTTOM; background = a.box(Theme.card, 28); setPadding(a.dp(4), a.dp(4), a.dp(4), a.dp(4)) }
            bar.addView(round("attach", "Attach", Theme.field, Theme.ink) { attach { sendOne() } }, a.lp(48, 48))
            bar.addView(input, LinearLayout.LayoutParams(0, -2, 1f))
            bar.addView(send, a.lp(48, 48))
            root.addView(bar, a.lp(top = 4))
            val whole = a.chat.panes(root)
            addView(whole, a.lp(h = 480))
            fill(list, deviceId)
            updateCount()
            fitHeight(whole)
            if (focus == null) sv.post { sv.scrollTo(0, 1_000_000) }
        }
    }

    /** the contact card: avatar, name and details on top, one row with an icon for each action (a sheet on a phone, a centred card on a tablet) */
    private fun contactInfo(deviceId: String, openSearch: () -> Unit) {
        val d = ChatDevices.get(a, deviceId) ?: return
        val head = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; setPadding(a.dp(8), a.dp(8), a.dp(8), a.dp(12)) }
        head.addView(ChatInbox.avatar(a, name, 80, d.platform, peerId = deviceId), a.lp(80, 80).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        head.addView(a.label(name, 20f, Theme.ink, true).apply { gravity = Gravity.CENTER }, a.lp(top = 10))
        val ips = ChatPeers.ips(a, deviceId)
        head.addView(a.label((if (d.platform == "android") "Android" else "Windows") + "\n" + (if (ips.isEmpty()) "Address not known yet" else ips.joinToString(", ")) + "\n" + ChatSafety.statusText(a, d), 13f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 4))
        val muted = ChatStore.muted(a, deviceId)
        ChatSheet.Builder(a).setHeader(head).setRows(listOf(
            ChatSheet.Row("pencil", "Nickname") { a.chat.nickname(d) { show(deviceId) } }.note("Only you see it."),
            ChatSheet.Row("search", "Search in chat") { openSearch() },
            ChatSheet.Row(if (muted) "bell" else "bellOff", if (muted) "Unmute notifications" else "Mute notifications") { toggleMute(deviceId) }
                .note(if (muted) "Notifications for this device are off." else "No notification for new messages from this device."),
            ChatSheet.Row("history", "Disappearing messages") { disappearing(deviceId) },
            ChatSheet.Row("shield", "Verify this device") { a.chat.showSafety(d) }.note("Compare a number with the other device to be sure nobody sat between you."),
            ChatSheet.Row("clear", "Clear chat") { clearChat(deviceId) }.note("Erases the messages on this phone only.")
        )).setCollapsed("Advanced", "Address, remote access and hosting time", listOf(
            ChatSheet.Row("wifi", "Set address") { setAddress(deviceId) }.note("Type the other device's IP address when it is not found by itself."),
            ChatSheet.Row("globe", "Remote access") { ChatRemoteUi.show(a, deviceId) }.note("Chat with this device over the internet, only while you allow it."),
            ChatSheet.Row("sliders", "Default hosting time") { ChatFilePanel.hostingTime(a) }.note("How long this phone keeps receiving after you send a file.")
        )).setFooterRows(listOf(
            ChatSheet.Row("trash", "Remove device", true) { a.chat.removeDevice(d) }.note("Deletes the pairing and this chat from this phone. It asks first.")
        )).setNegativeButton("Close", null).show()
    }

    private fun toggleMute(deviceId: String) {
        val on = !ChatStore.muted(a, deviceId)
        ChatStore.setMuted(a, deviceId, on)
        toast(if (on) "Notifications for this device are off." else "Notifications for this device are on.")
    }

    private fun clearChat(deviceId: String) {
        ChatSheet.Builder(a).setTitle("Clear this chat?")
            .setMessage("All messages with \"$name\" are erased from this phone, including messages that were not sent yet.\n\nNot deleted: \"$name\" keeps its own copy, and files you already saved stay.")
            .setDanger(true).setPositiveButton("Clear chat") { _, _ ->
                ChatStore.clear(a, deviceId); ChatFilePanel.forget(deviceId)
                refresh(); a.chat.fillSide()
            }
            .setNegativeButton("Cancel", null).show()
    }

    /** a round button with a line icon ([icon] is a GlyphIcon name; no emoji anywhere) */
    internal fun round(icon: String, desc: String, fill: Int, ink: Int, tap: () -> Unit): View = android.widget.FrameLayout(a).apply {
        contentDescription = desc; background = a.box(fill, 24, 0); isClickable = true; setOnClickListener { ChatSheet.tapped(this); tap() }
        addView(GlyphIcon(a, icon).apply { tint = ink; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(a.dp(22), a.dp(22), Gravity.CENTER))
    }

    internal fun chip(t: String, icon: String? = null): View = LinearLayout(a).apply {
        gravity = Gravity.CENTER_VERTICAL; background = a.box(Theme.field, 16, 0); setPadding(a.dp(12), a.dp(6), a.dp(12), a.dp(6))
        if (icon != null) addView(GlyphIcon(a, icon).apply { tint = Theme.grey }, a.lp(14, 14, end = 6))
        addView(a.label(t, 12f, Theme.grey))
    }

    /** the line under a message: the time only (the day is on the day line), then the delivery ticks of a sent message ([tick]: sent / delivered / read, or null) */
    internal fun meta(mine: Boolean, time: String, extra: String, tick: String?): View = LinearLayout(a).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL or Gravity.END
        addView(text(time + extra, mine, 11f))
        if (tick != null) addView(TickMarks(a, tick), a.lp(16, 11, start = 6))
    }
    private fun centered() = a.lp(-2, top = 8).also { it.gravity = Gravity.CENTER_HORIZONTAL }

    /** the page lives in a scroll view: give the conversation exactly the visible height, again whenever the keyboard or rotation changes it */
    internal fun fitHeight(root: View) {
        a.window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
        root.post {
            var p = root.parent
            while (p != null && p !is ScrollView) p = p.parent
            val page = p as? ScrollView ?: return@post
            fun fit() {
                if (!root.isAttachedToWindow) return
                val r = Rect(); page.offsetDescendantRectToMyCoords(root, r)
                val h = maxOf(a.dp(240), page.height - (r.top + page.scrollY) - page.paddingBottom - a.dp(8))
                if (root.layoutParams.height != h) { root.layoutParams.height = h; root.post { root.requestLayout() } }
            }
            val watch = View.OnLayoutChangeListener { _, _, t, _, b, _, ot, _, ob ->
                if (b - t != ob - ot) root.post { fit(); scroller?.scrollTo(0, 1_000_000) }
            }
            page.addOnLayoutChangeListener(watch)
            root.addOnAttachStateChangeListener(object : View.OnAttachStateChangeListener {
                override fun onViewAttachedToWindow(v: View) {}
                override fun onViewDetachedFromWindow(v: View) { page.removeOnLayoutChangeListener(watch) }
            })
            fit()
        }
    }

    /** the paperclip menu: a popup over the button on a tablet, a sheet on a phone */
    private fun attach(oneViewText: () -> Unit) {
        ChatMessageKit.menu(a, listOf("Files", "Folder", "Gallery", "One-view picture", "One-view message"), listOf(
            { ChatFilePanel.pickFiles(a) }, { ChatFilePanel.pickFolder(a) }, { ChatFilePanel.pickFiles(a, "image/*") }, { ChatFilePanel.pickOneView(a) }, oneViewText),
            listOf("file", "folder", "image", "oneview", "eye"))
    }

    /** sends what is on the clipboard NOW, only because the person tapped this: text up to 32 KB or a PNG/JPEG up to 5 MB, encrypted, only to a device that understands it */
    private fun sendClipboard(deviceId: String) {
        val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
        val item = try { cm.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0) } catch (e: Exception) { null }
        if (item == null) { toast("The clipboard is empty."); return }
        var kind = "text"; var data: ByteArray? = null
        val txt = item.text?.toString()
        if (!txt.isNullOrEmpty()) data = txt.toByteArray(Charsets.UTF_8)
        else item.uri?.let { u ->
            val mt = try { a.contentResolver.getType(u) } catch (e: Exception) { null }
            kind = if (mt == "image/png") "png" else if (mt == "image/jpeg") "jpg" else ""
            if (kind.isNotEmpty()) data = try {
                a.contentResolver.openInputStream(u)?.use { ins ->
                    val out = java.io.ByteArrayOutputStream(); val b = ByteArray(16384); var total = 0
                    while (true) { val n = ins.read(b); if (n < 0) break; total += n; if (total > ClipWire.MAX_IMAGE) { out.reset(); break }; out.write(b, 0, n) }
                    out.toByteArray().takeIf { it.isNotEmpty() }
                }
            } catch (e: Exception) { null }
        }
        val d = data
        if (d == null) { toast("Only copied text or a PNG or JPEG picture (up to 5 MB) can be sent this way."); return }
        Thread {
            val err = ChatEngine.sendClip(a, deviceId, kind, d)
            a.runOnUiThread { toast(err ?: "Clipboard sent, encrypted.") }
        }.start()
    }

    private fun disappearing(deviceId: String) {
                val secs = longArrayOf(30, 60, 300, 3600, 86400, 604800)
                ChatSheet.Builder(a).setTitle("New messages disappear after delivery")
                    .setSingleChoiceItems(arrayOf("30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days"), maxOf(0, secs.indexOf(ChatStore.timer(a, deviceId)))) { d, i -> ChatStore.setTimer(a, deviceId, secs[i]); d.dismiss() }
                    .setNegativeButton("Cancel", null).show()
    }

    private fun setAddress(deviceId: String) {
                val ips = ChatPeers.ips(a, deviceId)
                val e = EditText(a).apply { setText(ips.firstOrNull() ?: ""); hint = "192.168.1.20"; filters = arrayOf(InputFilter.LengthFilter(40)) }
                ChatSheet.Builder(a).setTitle("Address of this device").setView(e)
                    .setPositiveButton("Save") { _, _ ->
                        try { ChatPeers.set(a, deviceId, e.text.toString()); show(deviceId) } catch (x: Exception) { toast(x.message ?: "Not saved.") }
                    }.setNegativeButton("Cancel", null).show()
    }

    // the length is counted in the unit the limit uses (UTF-16 units, as String.length); a message over the limit is never cut: Send stays off and the line says by how much
    private fun updateCount() {
        val n = draft.length
        tooLong = n > ChatEngine.MAX_TEXT
        hintView?.text = if (tooLong) "This message is ${n - ChatEngine.MAX_TEXT} characters too long (limit ${ChatEngine.MAX_TEXT}). Shorten it to send it."
            else if (n > ChatEngine.MAX_TEXT * 8 / 10) "$n of ${ChatEngine.MAX_TEXT} characters." else ""
        sendBtn?.let { it.isEnabled = !tooLong; it.alpha = if (tooLong || draft.isBlank()) 0.4f else 1f }
    }

    // sends a failed message again: the button stays, is switched off while it sends, and the reason (if it fails again) is shown once under the message
    private fun retry(deviceId: String, id: String) {
        if (!retrying.add(id)) return
        failReason.remove(id)
        refresh()
        Thread {
            val err = ChatEngine.retry(a, deviceId, id)
            a.runOnUiThread { retrying.remove(id); if (err != null) failReason[id] = err; refresh() }
        }.start()
    }

    // long-press menu of one message
    private fun messageMenu(deviceId: String, m: ChatMsg, canRetry: Boolean) {
        val names = ArrayList<String>(); val acts = ArrayList<() -> Unit>()
        names.add("Copy message"); acts.add { ChatMessageKit.copy(a, m.text) }
        if (canRetry) { names.add("Retry"); acts.add { retry(deviceId, m.id) } }
        ChatMessageKit.menu(a, names, acts)
    }

    // ---- one-view messages (Phase 8B) ----
    /** a one-view message in the list: only a note and (for a received, unopened one) the Open button. Its text is not in the list, not copyable, not searched and not in a notification. */
    private fun oneViewCard(deviceId: String, m: ChatMsg, canRetry: Boolean, busy: Boolean): View {
        val title = when (m.view) {
            1 -> if (m.mine) "One-view message: not opened yet" else "One-view message"
            2 -> "One-view message: opened, the text is erased"
            else -> "One-view message: erased, it was never opened"
        }
        return bubble(m.mine) {
            addView(LinearLayout(a).apply {
                gravity = Gravity.CENTER_VERTICAL
                addView(GlyphIcon(a, "oneview").apply { tint = if (m.mine) -1 else Theme.ink }, a.lp(20, 20, end = 8))
                addView(text(title, m.mine, 16f))
            })
            var extra = statusText(m)
            if (m.view == 1 && m.expires > 0) extra += "  •  erased unopened on " + java.text.DateFormat.getDateTimeInstance().format(java.util.Date(m.expires))
            addView(meta(m.mine, ChatMessageKit.time(m.ts), extra, tickOf(m)), a.lp(-2).also { it.gravity = Gravity.END })
            val why = failReason[m.id]
            if (m.mine && m.status == "failed" && why != null) addView(text("Not sent: $why", m.mine, 12f))
            if (m.view == 1 && !m.mine) addView(a.primaryButton("Open…") { openOneView(deviceId, m.id) })
            if (canRetry) addView(a.ghostButton("Retry") { retry(deviceId, m.id) }.also { if (busy) { it.isEnabled = false; it.alpha = 0.4f } })
        }
    }

    /** asks, erases the stored text (ChatStore.consume: saved BEFORE it is shown, so it cannot be opened twice), tells the sender, shows the text once */
    private fun openOneView(deviceId: String, id: String) {
        OneViewUi.open(a, "You can see it only once. When it opens, the text is erased from this phone and the sender's copy is erased too. Nobody can open it again in Move It.",
            { ChatStore.consume(a, deviceId, id) },
            { ChatEngine.notifyViewed(a, deviceId, id) },   // if the sender cannot be reached now, it is told when the device connects
            { refresh() })
    }

    internal fun bubble(mine: Boolean, build: LinearLayout.() -> Unit) = LinearLayout(a).apply {
        orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(6))
        background = a.box(if (mine) SENT else if (Theme.dark) 0xFF252B38.toInt() else -1, 16, 0).apply {
            val r = a.dp(16).toFloat(); val t = a.dp(4).toFloat()
            cornerRadii = floatArrayOf(r, r, r, r, if (mine) t else r, if (mine) t else r, if (mine) r else t, if (mine) r else t)
        }
        build()
    }

    internal fun text(t: String, mine: Boolean, size: Float) = a.label(t, size, if (mine) -1 else if (size < 14f) Theme.grey else Theme.ink).apply {
        maxWidth = minOf(a.dp(536), ((a.resources.displayMetrics.widthPixels - if (a.chat.wide()) a.dp(376) else 0) * 0.78f).toInt())
    }

    private fun side(mine: Boolean, before: ChatMsg?) = a.lp(-2, top = if (before?.mine == mine) 3 else 10).also { it.gravity = if (mine) Gravity.END else Gravity.START }

    /** one tick = sent, two = delivered, two in the read colour = read. A message that is still sending, or failed, shows the word instead. */
    private fun tickOf(m: ChatMsg): String? = if (m.mine && (m.status == "sent" || m.status == "delivered" || m.status == "read")) m.status else null
    private fun statusText(m: ChatMsg): String = if (m.mine && tickOf(m) == null) ChatMessageKit.status(m.status).let { if (it.isEmpty()) "" else "  •  $it" } else ""

    // draws one page of messages into [list] (only this list: what is typed in the box stays). Earlier messages come with "Load earlier messages", 50 at a time.
    private fun fill(list: LinearLayout, deviceId: String) {
        list.removeAllViews()
        val all = ChatStore.history(a, deviceId)
        ChatReadMarks.markRead(a, deviceId, all.lastOrNull()?.id)   // what is on screen counts as read (Phase 11B list)
        val fr = focusRef
        if (fr != null) {
            val i = all.indexOfFirst { it.id == fr }
            if (i >= 0) shown = maxOf(shown, (all.size - i + 10 + ChatMessageKit.PAGE - 1) / ChatMessageKit.PAGE * ChatMessageKit.PAGE)   // enough pages to reach it
        }
        val first = maxOf(0, all.size - shown)
        if (all.isEmpty()) list.addView(a.label("No messages yet.", 13f, Theme.grey))
        if (first > 0) list.addView(a.ghostButton("Load earlier messages") { shown += ChatMessageKit.PAGE; refresh() })
        var lastDay = -1
        var focusCard: View? = null
        val notes = ChatEngine.transportNotes(deviceId); var ni = 0   // "Switched to Global" / "Switched to Local": drawn in time order, local only, never sent to the device
        fun note(t: String) = list.addView(chip(t).apply { contentDescription = "$t. Note on this device only." }, centered())
        for (i in first until all.size) {
            val m = all[i]
            while (ni < notes.size && notes[ni].first <= m.ts) note(notes[ni++].second)
            lastDay = ChatMessageKit.addDay(a, list, m.ts, lastDay)
            val isLong = ChatMessageKit.folded(m.text) != m.text
            val full = !isLong || opened.contains(m.id)
            val busy = retrying.contains(m.id)
            if (m.status != "failed") failReason.remove(m.id)
            val canRetry = m.mine && (m.status == "failed" || busy)
            if (m.view != 0) { list.addView(oneViewCard(deviceId, m, canRetry, busy), side(m.mine, all.getOrNull(i - 1))); continue }   // one-view: the text is never drawn in the list
            val card = bubble(m.mine) {
                addView(text(if (full) m.text else ChatMessageKit.folded(m.text), m.mine, 16f))
                addView(meta(m.mine, ChatMessageKit.time(m.ts), statusText(m) + deletes(m), tickOf(m)), a.lp(-2).also { it.gravity = Gravity.END })
                val why = failReason[m.id]
                if (m.mine && m.status == "failed" && why != null) addView(text("Not sent: $why", m.mine, 12f))
                if (isLong) addView(a.ghostButton(if (full) "Show less" else "Show the whole message") { if (full) opened.remove(m.id) else opened.add(m.id); refresh() })
                if (canRetry) addView(a.ghostButton("Retry") { retry(deviceId, m.id) }.also { if (busy) { it.isEnabled = false; it.alpha = 0.4f } })
            }
            card.setOnLongClickListener { ChatSheet.tapped(card); messageMenu(deviceId, m, canRetry && !busy); true }   // long-press: copy / retry
            if (m.id == fr && !m.mine) { card.background = a.box(Theme.field, 16, Theme.acc); focusCard = card }
            if (m.id == fr) focusCard = card   // the message opened from a search
            list.addView(card, side(m.mine, all.getOrNull(i - 1)))
        }
        while (ni < notes.size) note(notes[ni++].second)
        if (fr != null) {
            focusRef = null   // once: a later redraw (a new message arrives) does not jump back
            focusCard?.let { c -> c.post { c.requestRectangleOnScreen(Rect(0, 0, c.width, c.height), true) } }
        }
    }
}

/** the open-once flow shared by the one-to-one and the group screen (Phase 8B / 8C) */
internal object OneViewUi {
    /** asks first; then [consume] runs on a background thread (it erases the stored text BEFORE returning it), [afterOpen] runs on that thread too, and the text is shown once */
    fun open(a: MainActivity, explain: String, consume: () -> String?, afterOpen: () -> Unit, refresh: () -> Unit) {
        ChatSheet.Builder(a).setTitle("Open this one-view message?").setMessage(explain)
            .setPositiveButton("Open") { _, _ ->
                Thread {
                    val text = consume()
                    a.runOnUiThread {
                        if (text == null) ChatMessageKit.toast(a, "Cannot open it: it was already opened, it has expired, or this phone could not save the change (then nothing was erased: try again).")
                        else show(a, text)
                        refresh()
                    }
                    if (text != null) afterOpen()
                }.start()
            }.setNegativeButton("Not now", null).show()
    }

    // the text is shown once. The dialog window is marked secure: Android then blocks screenshots, screen recording and the preview of it in the recent apps list (not on every device or with every tool).
    // The text view is emptied when the dialog goes away; a String cannot be wiped from memory (see the notes).
    private fun show(a: MainActivity, text: String) {
        val body = android.widget.TextView(a).apply { this.text = text; textSize = 16f; setTextIsSelectable(false); setPadding(a.dp(20), a.dp(8), a.dp(20), a.dp(4)) }
        val note = android.widget.TextView(a).apply { this.text = "Screenshots of this screen are blocked where Android allows it. Someone can still photograph the screen."; textSize = 12f; setPadding(a.dp(20), a.dp(4), a.dp(20), a.dp(8)) }
        val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; addView(body); addView(note) }
        val dlg = ChatSheet.Builder(a).setTitle("One-view message").setView(box).setPositiveButton("Close", null).create()
        dlg.window?.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
        dlg.setOnDismissListener { body.text = "" }
        dlg.show()
    }
}
