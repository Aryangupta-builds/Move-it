package com.moveit.companion

import android.graphics.Rect
import android.text.InputType
import android.view.View
import android.widget.EditText
import android.widget.LinearLayout

/**
 * Local Chat, the conversation of a group (Phase 3, part 2B). Messages go to the owner of the group, which forwards them to the others, so the owner's device must be on
 * with chat open (or receiving in the background). Each message is signed by its sender: the owner cannot change it. Since Phase 4 the text is encrypted with a group key that only
 * the group's devices hold (ChatGroupKeys.kt). Phase 5A: a long message is folded ("Show the whole message"), long-press a message to copy it (native clipboard, marked sensitive on Android 13+), the length is counted and a message that is too long is never cut. The owner's device passes the messages on and, as a member, can read them: the page says so, and says whether this phone really holds the key.
 * Phase 5B: search (ChatSearchScreen.kt), earlier messages in pages of 50, a day line between days (time = the earlier of the sender's time and the arrival time), and "Send again" stays, is switched off while it sends and shows why it failed. Helpers shared with the one-to-one screen are in ChatMessageKit.kt.
 */
class ChatGroupConversationScreen(private val a: MainActivity, private val back: (String) -> Unit) {
    companion object {
        /** what the group's timer policy allows, in words */
        fun timerPolicyText(g: ChatGroup): String =
            if (g.ttlMask == 0) "every timer is allowed." else "allowed: " + GroupTtl.LABELS.filterIndexed { i, _ -> (g.ttlMask and (1 shl i)) != 0 }.joinToString(", ") { it.lowercase() } + "."

        /** when a disappearing group message is erased on this phone */
        fun deletes(m: GMsg): String {
            if (m.view != 0 || (m.ttl <= 0 && m.exp <= 0)) return ""
            if (m.text.isEmpty()) return "  •  disappeared"
            if (m.exp <= 0) return ""
            if (m.mine && m.to.any { !m.acked.contains(it) }) return "  •  deletes " + GroupTtl.LABELS[maxOf(0, GroupTtl.OPTIONS.indexOf(m.ttl))].lowercase() + " after everybody has it"
            return "  •  deletes at " + java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.SHORT, java.text.DateFormat.SHORT).format(java.util.Date(m.exp))
        }
    }

    private var group: String? = null
    private var stateFor: String? = null               // the group the draft / page state below belongs to (kept while the search page is open)
    private var draft: String
        get() = stateFor?.let { ChatMessageKit.drafts[it] } ?: ""
        set(v) { val k = stateFor ?: return; if (v.isEmpty()) ChatMessageKit.drafts.remove(k) else ChatMessageKit.drafts[k] = v }
    private var listView: LinearLayout? = null
    private var caption: android.widget.TextView? = null
    private var sendBtn: android.view.View? = null
    private val kit by lazy { ChatConversationScreen(a) }   // the same bubbles and buttons as a one-to-one chat
    private var hintView: android.widget.TextView? = null
    private val opened = HashSet<String>()           // long messages the person unfolded (this page only)
    private val retrying = HashSet<String>()         // messages that are being sent again right now (the button stays, switched off)
    private val failReason = HashMap<String, String>() // message ID -> why the last attempt failed (memory only)
    private var tooLong = false                       // the box holds more than the limit: Send stays off and the line under the box says by how much
    private var shown = ChatMessageKit.PAGE           // how many of the newest messages are drawn
    private var focusRef: String? = null              // a message to show in context (used once): "sender/ID"
    private val search by lazy { ChatSearchScreen(a) }

    private fun captionText(g: ChatGroup) =
        "Messages go to the owner of the group, which forwards them to the others, so the owner's device must be on with Chat open (or receiving in the background). " +
            "Each message is signed by its sender, so the owner cannot change it or write one in another device's name. " + ChatGroupKeys.status(a, g).text +
            " The owner's device passes the messages on and, as a member of the group, can read them; a device that is not in the group cannot. " + ChatSafety.savedText(a)

    private fun toast(t: String) = ChatMessageKit.toast(a, t)

    private fun leave() {   // the page is replaced (by Back or by the search page): nothing of it keeps listening
        group = null; ChatEngine.visiblePeer = null; listView = null; caption = null; sendBtn = null; hintView = null
        ChatEngine.onChange = null
    }

    private fun refresh() { val l = listView; val g = group; if (l == null || g == null) return; val s = kit.scroller; val atEnd = s != null && !s.canScrollVertically(1); fill(l, g); if (atEnd) s?.post { s.scrollTo(0, 1_000_000) } }

    // long-press menu of one message
    private fun messageMenu(gid: String, m: GMsg, canSendAgain: Boolean) {
        val names = ArrayList<String>(); val acts = ArrayList<() -> Unit>()
        names.add("Copy message"); acts.add { ChatMessageKit.copy(a, m.text) }
        if (canSendAgain) { names.add("Send again"); acts.add { sendAgain(gid, m.id) } }
        ChatMessageKit.menu(a, names, acts)
    }

    // hands the message to everybody who has not confirmed it: the button stays, is switched off while it sends, and the reason (if it fails again) is shown once under the message
    private fun sendAgain(gid: String, id: String) {
        if (!retrying.add(id)) return
        failReason.remove(id)
        refresh()
        Thread {
            val err = ChatEngine.retryGroup(a, gid, id)
            a.runOnUiThread { retrying.remove(id); if (err != null) failReason[id] = err; refresh() }
        }.start()
    }

    /** a one-view message in a group: only a note and (for a received, unopened one) the Open button. Its text is not in the list, not copyable, not searched and not in a notification. */
    private fun oneViewCard(g: ChatGroup, m: GMsg, who: String, at: Long, mine: Boolean, canSendAgain: Boolean, busy: Boolean): View {
        val title = if (mine) (if (m.view == 1) "One-view message: sent, this phone keeps the text only until everybody has it" else "One-view message: sent, the text is erased on this phone")
            else when (m.view) { 1 -> "One-view message"; 2 -> "One-view message: opened, the text is erased"; else -> "One-view message: erased, it was never opened" }
        return kit.bubble(mine) {
            addView(kit.text(if (mine) title else "$who\n$title", mine, 16f))
            var extra = statusPart(g, m, mine)
            if (!mine && m.view == 1) extra += "  •  erased unopened on " + java.text.DateFormat.getDateTimeInstance().format(java.util.Date(m.at + 7L * 86_400_000))
            addView(kit.meta(mine, ChatMessageKit.time(at), extra, if (mine) tickOf(m) else null), a.lp(-2).also { it.gravity = android.view.Gravity.END })
            val why = failReason[m.id]
            if (mine && why != null && m.to.any { !m.acked.contains(it) }) addView(kit.text("Not delivered to everybody yet: $why", mine, 12f))
            if (!mine && m.view == 1) addView(a.primaryButton("Open…") {
                OneViewUi.open(a, "You can see it only once. When it opens, the text is erased from this phone. Every member opens their own copy, and the sender is not told who opened it. Nobody can open it again in Move It.",
                    { ChatGroupStore.consume(a, g.id, m.from, m.id) }, { }, { refresh() })
            })
            if (canSendAgain) addView(a.ghostButton("Send again") { sendAgain(g.id, m.id) }.also { if (busy) { it.isEnabled = false; it.alpha = 0.4f } })
        }
    }

    /** one tick = at least one member has it, two = everybody has it (the words "delivered to 2 of 3" stay next to the time) */
    private fun tickOf(m: GMsg): String? = if (m.to.isEmpty()) null else if (m.to.all { m.acked.contains(it) }) "delivered" else if (m.to.any { m.acked.contains(it) }) "sent" else null
    private fun statusPart(g: ChatGroup, m: GMsg, mine: Boolean): String = if (!mine) "" else status(g, m).let { if (it.isEmpty()) "" else "  •  $it" }

    private fun status(g: ChatGroup, m: GMsg): String {
        if (m.to.isEmpty()) return ""
        val hub = ChatHost.hubOf(a, g)
        val who = if (hub == g.ownerId) "owner" else "host"   // the owner, or the device the server's hosting was handed to
        if (hub == ChatIdentity.deviceId()) return "delivered to " + m.acked.count { m.to.contains(it) } + " of " + m.to.size
        if (!m.acked.contains(hub)) return "waiting for the $who"
        val others = g.members.filter { it.id != ChatIdentity.deviceId() && it.id != hub }.map { it.id }
        if (others.isEmpty()) return "delivered to the $who"
        return "delivered to the $who and to " + others.count { m.rcpt.containsKey(it) } + " of " + others.size + " other members"
    }

    fun show(gid: String, focus: String? = null) {
        val g = ChatGroups.get(a, gid) ?: return
        if (stateFor != gid) { stateFor = gid; shown = ChatMessageKit.PAGE; opened.clear(); retrying.clear(); failReason.clear() }
        focusRef = focus
        group = gid
        ChatEngine.visiblePeer = "g:$gid"
        tooLong = draft.length > ChatEngine.MAX_TEXT
        ChatEngine.onChange = { p -> a.runOnUiThread { if (p == "g:$gid") refresh(); a.chat.fillSide() } }
        a.showPage(g.name, { leave(); stateFor = null; focusRef = null; tooLong = false; back(gid) }, a.chat.wide(), a.chat.wide()) {
            val cur = GroupTtl.effective(g.ttlMask, ChatGroupStore.timer(a, gid))
            val root = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            val input = EditText(a).apply {
                hint = "Type a message"; setText(draft); maxLines = 5; background = null; setTextColor(Theme.ink); setHintTextColor(Theme.hint)
                inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                addTextChangedListener(object : android.text.TextWatcher {
                    override fun afterTextChanged(s: android.text.Editable?) {
                        draft = s?.toString() ?: ""
                        val n = draft.length; tooLong = n > ChatEngine.MAX_TEXT
                        hintView?.text = if (tooLong) "This message is ${n - ChatEngine.MAX_TEXT} characters too long (limit ${ChatEngine.MAX_TEXT}). Shorten it to send it."
                            else if (n > ChatEngine.MAX_TEXT * 8 / 10) "$n of ${ChatEngine.MAX_TEXT} characters." else ""
                        sendBtn?.isEnabled = !tooLong && ChatGroups.get(a, gid)?.let { ChatGroupKeys.status(a, it).ready } == true
                    }
                    override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
                    override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
                })
            }
            fun sendOne() {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isNotBlank() && t.length <= ChatEngine.MAX_TEXT) {
                    input.setText(""); draft = ""
                    Thread {
                        val res = ChatEngine.sendGroupOneView(a, gid, t)
                        val err = res.error
                        if (err != null) a.runOnUiThread {
                            if (!res.stored) { input.setText(t); draft = t; toast("$err Your text is back in the box.") }   // nothing was stored: the text is not lost
                            else toast("$err It is sent again by itself while Chat is open (up to 24 hours), or use \"Send again\".")
                        }
                    }.start()
                } else toast("Write the message first (within the limit), then choose Send as one-view.")
            }
            fun timer() {
                val idx = GroupTtl.OPTIONS.indices.filter { it > 0 && GroupTtl.allowed(g.ttlMask, GroupTtl.OPTIONS[it]) }
                ChatSheet.Builder(a).setTitle("New messages disappear after everybody has them")
                    .setSingleChoiceItems(idx.map { GroupTtl.LABELS[it] }.toTypedArray(), maxOf(0, idx.indexOfFirst { GroupTtl.OPTIONS[it] == cur })) { d, i ->
                        ChatGroupStore.setTimer(a, gid, GroupTtl.OPTIONS[idx[i]]); d.dismiss(); show(gid)
                    }
                    .setNegativeButton("Cancel", null).show()
            }
            fun openSearch() { leave(); search.show("g:$gid") { show(gid) } }
            fun info() {
                ChatSheet.Builder(a).setTitle("Group info").setMessage(g.members.joinToString("\n") { it.name } + "\n\n" + captionText(g) +
                    "\n\nNew messages: " + (if (cur == 0L) "do not disappear" else "disappear " + GroupTtl.LABELS[GroupTtl.OPTIONS.indexOf(cur)].lowercase()) + ". " + timerPolicyText(g) +
                    "\n\nOne-view: each member can open it once; an unopened one is erased after 7 days.").setPositiveButton("Close", null).show()
            }
            fun deleteGroup() {   // the same removal as "Delete group on this phone" on the group page
                ChatSheet.Builder(a).setTitle("Delete this group?")
                    .setMessage("\"" + g.name + "\" is removed from this device only. The other devices keep their own copy of the group. Paired devices stay paired.")
                    .setDanger(true).setPositiveButton("Delete") { _, _ ->
                        ChatGroups.delete(a, gid); ChatMessageKit.drafts.remove(gid)
                        leave(); stateFor = null; focusRef = null; tooLong = false; back(gid)
                    }
                    .setNegativeButton("Cancel", null).show()
            }
            val head = LinearLayout(a).apply { gravity = android.view.Gravity.CENTER_VERTICAL }
            head.addView(ChatInbox.avatar(a, g.name, 40, group = true), a.lp(40, 40, end = 8))
            val cap = a.label("", 13f, Theme.grey)
            caption = cap
            val names = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            names.addView(a.label(g.name, 18f, Theme.ink, true).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END })
            names.addView(cap)
            head.addView(names, LinearLayout.LayoutParams(0, -2, 1f))
            head.addView(kit.round("search", "Search messages", Theme.field, Theme.ink) { openSearch() }, a.lp(48, 48, end = 4))
            head.addView(kit.round("more", "More options", Theme.field, Theme.ink) {
                ChatMessageKit.menu(a, listOf("Group info", "Disappearing messages", "Send as one-view", "Delete group"), listOf({ info() }, { timer() }, { sendOne() }, { deleteGroup() }), danger = setOf(3))
            }, a.lp(48, 48))
            root.addView(head)
            val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            listView = list
            val sv = android.widget.ScrollView(a).apply { addView(list) }
            kit.scroller = sv
            root.addView(sv, LinearLayout.LayoutParams(-1, 0, 1f))
            val hv = a.label("", 12f, Theme.grey)
            hintView = hv
            if (tooLong) hv.text = "This message is ${draft.length - ChatEngine.MAX_TEXT} characters too long."
            root.addView(hv)
            val send = kit.round("send", "Send. Long press to send as one-view", 0xFF2B7FFF.toInt(), -1) {
                val t = ChatMessageKit.newlines(input.text.toString())
                if (t.isNotBlank() && t.length <= ChatEngine.MAX_TEXT) {
                    input.setText(""); draft = ""
                    Thread {
                        val res = ChatEngine.sendGroupMessage(a, gid, t)
                        val err = res.error
                        if (err != null) a.runOnUiThread {
                            if (!res.stored) { input.setText(t); draft = t; toast("$err Your text is back in the box.") }   // nothing was stored: the text is not lost
                            else toast("$err It is sent again by itself while Chat is open (up to 24 hours), or use \"Send again\".")
                        }
                    }.start()
                }
            }
            send.setOnLongClickListener { if (send.isEnabled) sendOne(); true }
            sendBtn = send
            ChatMessageKit.ctrlEnter(input, send)
            val bar = LinearLayout(a).apply { gravity = android.view.Gravity.BOTTOM; background = a.box(Theme.card, 28); setPadding(a.dp(12), a.dp(4), a.dp(4), a.dp(4)) }
            bar.addView(input, LinearLayout.LayoutParams(0, -2, 1f))
            bar.addView(send, a.lp(48, 48))
            root.addView(bar, a.lp(top = 4))
            val whole = a.chat.panes(root)
            addView(whole, a.lp(h = 480))
            fill(list, gid)
            kit.fitHeight(whole)
            if (focus == null) sv.post { sv.scrollTo(0, 1_000_000) }
        }
    }

    private fun fill(list: LinearLayout, gid: String) {
        list.removeAllViews()
        val g = ChatGroups.get(a, gid) ?: return
        caption?.text = if (ChatGroupKeys.status(a, g).ready) "${g.members.size} " + (if (g.members.size == 1) "member" else "members") else captionText(g)   // the key may have arrived since the page was opened
        sendBtn?.isEnabled = ChatGroupKeys.status(a, g).ready && !tooLong
        val me = ChatIdentity.deviceId()
        val all = ChatGroupStore.history(a, gid)
        ChatReadMarks.markRead(a, "g:" + gid, all.lastOrNull()?.id)   // what is on screen counts as read (Phase 11B list)
        val fr = focusRef
        if (fr != null) {
            val i = all.indexOfFirst { ChatSearch.groupRef(it.from, it.id) == fr }
            if (i >= 0) shown = maxOf(shown, (all.size - i + 10 + ChatMessageKit.PAGE - 1) / ChatMessageKit.PAGE * ChatMessageKit.PAGE)   // enough pages to reach it
        }
        val first = maxOf(0, all.size - shown)
        if (all.isEmpty()) list.addView(a.label("No messages yet.", 13f, Theme.grey))
        if (first > 0) list.addView(a.ghostButton("Load earlier messages") { shown += ChatMessageKit.PAGE; refresh() })
        val now = System.currentTimeMillis()
        var lastDay = -1
        var focusCard: View? = null
        for (i in first until all.size) {
            val m = all[i]
            val mine = m.from == me
            val at = minOf(m.ts, m.at)   // the earlier of the sender's time and the time it arrived here
            lastDay = ChatMessageKit.addDay(a, list, at, lastDay)
            val who = if (mine) "You" else (ChatDevices.get(a, m.from)?.let { ChatProfiles.nameOf(it) } ?: GroupRules.find(g, m.from)?.name ?: "A device that left the group")
            if (m.view != 0) {   // one-view: the text is never drawn in the list
                val open1 = mine && m.to.any { !m.acked.contains(it) }
                if (!open1) failReason.remove(m.id)
                val busy1 = retrying.contains(m.id)
                list.addView(oneViewCard(g, m, who, at, mine, mine && ((open1 && now - m.at > 10_000) || busy1), busy1), a.lp(-2, top = 8).also { it.gravity = if (mine) android.view.Gravity.END else android.view.Gravity.START })
                continue
            }
            val isLong = ChatMessageKit.folded(m.text) != m.text
            val full = !isLong || opened.contains(m.id)
            val busy = retrying.contains(m.id)
            val open = mine && m.to.any { !m.acked.contains(it) } && !(m.exp > 0 && m.text.isEmpty())   // an erased disappearing message is not sent again
            if (!open) failReason.remove(m.id)
            val canSendAgain = mine && ((open && now - m.at > 10_000) || busy)
            val card = kit.bubble(mine) {
                if (!mine) addView(kit.text(who, mine, 13f))
                addView(kit.text(if (full) m.text else ChatMessageKit.folded(m.text), mine, 16f))
                addView(kit.meta(mine, ChatMessageKit.time(at), statusPart(g, m, mine) + deletes(m), if (mine) tickOf(m) else null), a.lp(-2).also { it.gravity = android.view.Gravity.END })
                val why = failReason[m.id]
                if (open && why != null) addView(kit.text("Not delivered to everybody yet: $why", mine, 12f))
                if (isLong) addView(a.ghostButton(if (full) "Show less" else "Show the whole message") { if (full) opened.remove(m.id) else opened.add(m.id); refresh() })
                if (canSendAgain) addView(a.ghostButton("Send again") { sendAgain(gid, m.id) }.also { if (busy) { it.isEnabled = false; it.alpha = 0.4f } })
            }
            card.setOnLongClickListener { ChatSheet.tapped(card); messageMenu(gid, m, canSendAgain && !busy); true }   // long-press: copy / send again
            if (ChatSearch.groupRef(m.from, m.id) == fr) { card.background = a.box(if (mine) 0xFF2B6FEA.toInt() else Theme.field, 16, Theme.acc); focusCard = card }   // the message opened from a search
            list.addView(card, a.lp(-2, top = 8).also { it.gravity = if (mine) android.view.Gravity.END else android.view.Gravity.START })
        }
        if (fr != null) {
            focusRef = null   // once: a later redraw (a new message arrives) does not jump back
            focusCard?.let { c -> c.post { c.requestRectangleOnScreen(Rect(0, 0, c.width, c.height), true) } }
        }
    }
}
