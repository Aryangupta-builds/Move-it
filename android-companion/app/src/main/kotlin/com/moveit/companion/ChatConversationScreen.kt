package com.moveit.companion

import android.app.AlertDialog
import android.graphics.Rect
import android.text.InputFilter
import android.text.InputType
import android.view.View
import android.widget.EditText
import android.widget.LinearLayout

/**
 * Local Chat, messages (Phase 3 part 1): the conversation with ONE paired device. Both devices need the chat pages open (the listener only runs then).
 * Messages travel encrypted (ChatCrypto.kt) and are saved encrypted (ChatVault.kt): the page says both, and only while it is true.
 * Phase 5B: the same level as the group screen (long-press menu with copy and retry, sensitive clipboard, length counter without a silent cut, folded long messages, LF newlines),
 * search (ChatSearchScreen.kt), earlier messages in pages of 50, a day line between days, and a Retry button that stays, is switched off while it sends and shows why it failed.
 */
class ChatConversationScreen(private val a: MainActivity) {
    private var peer: String? = null
    private var stateFor: String? = null               // the conversation the draft / page state below belongs to (kept while the search page is open)
    private var name = ""
    private var draft: String
        get() = stateFor?.let { ChatMessageKit.drafts[it] } ?: ""
        set(v) { val k = stateFor ?: return; if (v.isEmpty()) ChatMessageKit.drafts.remove(k) else ChatMessageKit.drafts[k] = v }
    private var listView: LinearLayout? = null
    private var sendBtn: android.widget.Button? = null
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

    private fun refresh() { val l = listView; val p = peer; if (l != null && p != null) fill(l, p) }

    fun show(deviceId: String, focus: String? = null, backTo: (() -> Unit)? = null) {
        val d = ChatDevices.get(a, deviceId) ?: return
        if (stateFor != deviceId) { stateFor = deviceId; shown = ChatMessageKit.PAGE; opened.clear(); retrying.clear(); failReason.clear(); returnTo = null }
        if (backTo != null) returnTo = backTo
        focusRef = focus
        peer = deviceId
        ChatEngine.visiblePeer = deviceId
        name = d.nickname.ifEmpty { d.name }
        tooLong = draft.length > ChatEngine.MAX_TEXT
        ChatEngine.onChange = { p -> a.runOnUiThread { if (peer == p) refresh() } }
        a.showPage(name, { val r = returnTo; leave(); stateFor = null; focusRef = null; if (r != null) r() else a.chat.show() }) {
            val pv = a.label(if (ChatEngine.isOnline(deviceId)) "Connected, encrypted (device identity verified)" else "Not connected (messages wait and are sent when it connects, up to 24 hours)", 12f, Theme.grey) as android.widget.TextView
            ChatEngine.onPresence = { p -> a.runOnUiThread { if (peer == p) pv.text = if (ChatEngine.isOnline(p)) "Connected, encrypted (device identity verified)" else "Not connected (messages wait and are sent when it connects, up to 24 hours)" } }
            addView(pv, a.lp(bottom = 4))
            val ips = ChatPeers.ips(a, deviceId)
            addView(a.label("Messages are sent only over an encrypted connection to this device (its identity is verified first, and every connection uses new keys). If no such connection can be made, nothing is sent. " + ChatSafety.savedText(a) + " " +
                (if (ips.isEmpty()) "Address: not known yet." else "Address: " + ips.joinToString(", ") + "."), 12f, Theme.grey), a.lp(bottom = 4))
            addView(a.ghostButton("Disappearing messages") {
                val secs = longArrayOf(0, 30, 60, 300, 3600, 86400, 604800)
                android.app.AlertDialog.Builder(a).setTitle("New messages disappear after delivery")
                    .setSingleChoiceItems(arrayOf("Never", "30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days"), maxOf(0, secs.indexOf(ChatStore.timer(a, deviceId)))) { d, i -> ChatStore.setTimer(a, deviceId, secs[i]); d.dismiss() }
                    .setNegativeButton("Cancel", null).show()
            })
            addView(a.ghostButton("Search messages") { leave(); search.show(deviceId) { show(deviceId) } })
            val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            listView = list
            fill(list, deviceId)
            addView(list)
            val input = EditText(a).apply {
                hint = "Write a message"; setText(draft); minLines = 2
                inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                addTextChangedListener(object : android.text.TextWatcher {
                    override fun afterTextChanged(s: android.text.Editable?) { draft = s?.toString() ?: ""; updateCount() }
                    override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
                    override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
                })
            }
            addView(input, a.lp(top = 12))
            val hv = a.label("", 12f, Theme.grey)
            hintView = hv
            addView(hv, a.lp(top = 4))
            val send = a.primaryButton("Send") {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isNotBlank() && t.length <= ChatEngine.MAX_TEXT) {
                    input.setText(""); draft = ""
                    Thread { val err = ChatEngine.sendText(a, deviceId, t); if (err != null) a.runOnUiThread { toast("$err It stays in the list: use Retry.") } }.start()
                }
            }
            sendBtn = send
            ChatMessageKit.ctrlEnter(input, send)
            addView(send)
            addView(a.ghostButton("Send as one-view") {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isNotBlank() && t.length <= ChatEngine.MAX_TEXT) {
                    input.setText(""); draft = ""
                    Thread {
                        val res = ChatEngine.sendOneView(a, deviceId, t)
                        val err = res.error
                        if (err != null) a.runOnUiThread {
                            if (!res.stored) { input.setText(t); draft = t; toast("$err Your text is back in the box.") }   // nothing was stored: the text is not lost
                            else toast("$err It stays in the list: use Retry.")
                        }
                    }.start()
                } else toast("Write the message first (within the limit), then choose Send as one-view.")
            })
            addView(a.label("One-view: the other person can open it once, then the text is erased on both devices (an unopened one is erased after 7 days). It is sent only while the other device is connected and runs a version that supports it. Move It blocks screenshots of the screen that shows it where Android allows it, but it cannot stop someone from photographing the screen or copying what they read.", 12f, Theme.grey), a.lp(top = 4, bottom = 4))
            updateCount()
            ChatFilePanel.add(a, this, deviceId)
            addView(a.ghostButton("Remote access") { ChatRemoteUi.show(a, deviceId) })
            addView(a.ghostButton("Set address") {
                val e = EditText(a).apply { setText(ips.firstOrNull() ?: ""); hint = "192.168.1.20"; filters = arrayOf(InputFilter.LengthFilter(40)) }
                AlertDialog.Builder(a).setTitle("Address of this device").setView(e)
                    .setPositiveButton("Save") { _, _ ->
                        try { ChatPeers.set(a, deviceId, e.text.toString()); show(deviceId) } catch (x: Exception) { toast(x.message ?: "Not saved.") }
                    }.setNegativeButton("Cancel", null).show()
            })
        }
    }

    // the length is counted in the unit the limit uses (UTF-16 units, as String.length); a message over the limit is never cut: Send stays off and the line says by how much
    private fun updateCount() {
        val n = draft.length
        tooLong = n > ChatEngine.MAX_TEXT
        hintView?.text = if (tooLong) "This message is ${n - ChatEngine.MAX_TEXT} characters too long (limit ${ChatEngine.MAX_TEXT}). Shorten it to send it."
            else if (n > ChatEngine.MAX_TEXT * 8 / 10) "$n of ${ChatEngine.MAX_TEXT} characters." else ""
        sendBtn?.isEnabled = !tooLong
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
        return a.settingsCard(if (m.mine) "You" else name, title) {
            var stamp = ChatMessageKit.stamp(m.ts) + (if (m.mine) "  •  " + ChatMessageKit.status(m.status) else "")
            if (m.view == 1 && m.expires > 0) stamp += "  •  erased unopened on " + java.text.DateFormat.getDateTimeInstance().format(java.util.Date(m.expires))
            addView(a.label(stamp, 12f, Theme.grey))
            val why = failReason[m.id]
            if (m.mine && m.status == "failed" && why != null) addView(a.label("Not sent: $why", 12f, Theme.grey))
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
        for (i in first until all.size) {
            val m = all[i]
            lastDay = ChatMessageKit.addDay(a, list, m.ts, lastDay)
            val isLong = ChatMessageKit.folded(m.text) != m.text
            val full = !isLong || opened.contains(m.id)
            val busy = retrying.contains(m.id)
            if (m.status != "failed") failReason.remove(m.id)
            val canRetry = m.mine && (m.status == "failed" || busy)
            if (m.view != 0) { list.addView(oneViewCard(deviceId, m, canRetry, busy), a.lp(top = 8)); continue }   // one-view: the text is never drawn in the list
            val card = a.settingsCard(if (m.mine) "You" else name, if (full) m.text else ChatMessageKit.folded(m.text)) {
                addView(a.label(ChatMessageKit.stamp(m.ts) + (if (m.mine) "  •  " + ChatMessageKit.status(m.status) else "") + deletes(m), 12f, Theme.grey))
                val why = failReason[m.id]
                if (m.mine && m.status == "failed" && why != null) addView(a.label("Not sent: $why", 12f, Theme.grey))
                if (isLong) addView(a.ghostButton(if (full) "Show less" else "Show the whole message") { if (full) opened.remove(m.id) else opened.add(m.id); refresh() })
                if (canRetry) addView(a.ghostButton("Retry") { retry(deviceId, m.id) }.also { if (busy) { it.isEnabled = false; it.alpha = 0.4f } })
            }
            card.setOnLongClickListener { messageMenu(deviceId, m, canRetry && !busy); true }   // long-press: copy / retry
            if (m.id == fr) { card.background = a.box(Theme.card, Theme.R_CARD, Theme.acc); focusCard = card }   // the message opened from a search
            list.addView(card, a.lp(top = 8))
        }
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
        AlertDialog.Builder(a).setTitle("Open this one-view message?").setMessage(explain)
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
        val dlg = AlertDialog.Builder(a).setTitle("One-view message").setView(box).setPositiveButton("Close", null).create()
        dlg.window?.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
        dlg.setOnDismissListener { body.text = "" }
        dlg.show()
    }
}
