package com.moveit.companion

import android.graphics.Typeface
import android.os.Handler
import android.os.Looper
import android.text.Editable
import android.text.InputFilter
import android.text.InputType
import android.text.SpannableString
import android.text.Spanned
import android.text.TextWatcher
import android.text.style.ForegroundColorSpan
import android.text.style.StyleSpan
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Local Chat, search page (Phase 5B): search the saved messages of the conversation it was opened from, or of all conversations on this phone (ChatSearch.kt).
 * Typing is debounced, the history is read on a background thread, at most 200 matches are shown, and a locked key store says so instead of showing an empty list.
 * The query and the matches are kept only in memory, and only while this page (or a message opened from it) is on screen: leaving the page drops them. Nothing is logged.
 */
class ChatSearchScreen(private val a: MainActivity) {
    private var scopeKey: String? = null          // the conversation the search was opened from ("g:" + id for a group)
    private var all = false                        // false: that conversation only
    private var query = ""
    private var result: ChatSearchResult? = null
    private var busy = false
    private var failed = false
    private var backFn: () -> Unit = {}
    private val ui = Handler(Looper.getMainLooper())
    private var pending: Runnable? = null
    @Volatile private var gen = 0                  // every new query makes the older searches stale
    private var resultsView: LinearLayout? = null
    private var statusView: TextView? = null

    /** [key] = the conversation to search in; [back] shows that conversation again */
    fun show(key: String, back: () -> Unit) {
        if (scopeKey != key) { query = ""; result = null; all = false; busy = false; failed = false }
        scopeKey = key; backFn = back
        build()
        if (query.isNotBlank() && result == null && !busy) start(0L)
    }

    /** drops the query and the matches */
    private fun clear() {
        gen++; pending?.let { ui.removeCallbacks(it) }; pending = null
        scopeKey = null; query = ""; result = null; busy = false; failed = false; all = false
        resultsView = null; statusView = null
    }

    private fun build() {
        val key = scopeKey ?: return
        a.showPage("Search messages", { val b = backFn; clear(); b() }) {
            addView(a.label("Searches the messages saved on this phone. Nothing is sent anywhere and no search list is kept: the results are dropped when you leave this page.", 12f, Theme.grey), a.lp(bottom = 4))
            val input = a.field(this, if (all) "Search all conversations" else "Search this conversation", InputType.TYPE_CLASS_TEXT)
            input.filters = arrayOf(InputFilter.LengthFilter(ChatSearch.MAX_QUERY))
            input.setText(query)
            input.addTextChangedListener(object : TextWatcher {
                override fun afterTextChanged(s: Editable?) {
                    query = s?.toString() ?: ""
                    gen++; pending?.let { ui.removeCallbacks(it) }; pending = null
                    failed = false
                    if (query.isBlank()) { result = null; busy = false; render() } else { busy = true; render(); start(300L) }   // 300 ms: typing goes on, nothing is searched yet
                }
                override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
                override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
            })
            addView(a.ghostButton(if (all) "Search only this conversation" else "Search all conversations") {
                all = !all; result = null; busy = false; failed = false; gen++
                pending?.let { ui.removeCallbacks(it) }; pending = null
                build()
                if (query.isNotBlank()) { busy = true; render(); start(0L) }
            })
            val st = a.label("", 12f, Theme.grey)
            statusView = st
            addView(st, a.lp(top = 12))
            val rv = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            resultsView = rv
            addView(rv)
            render()
        }
    }

    // reads the history on a background thread; a result that is not the newest query any more is dropped
    private fun start(delay: Long) {
        val q = query; val g = gen; val only = if (all) null else scopeKey
        val r = Runnable {
            Thread {
                val res = try { ChatSearch.run(a, q, only) { g != gen } } catch (e: Exception) { null }   // no detail is kept: the query and the messages are never logged
                a.runOnUiThread { if (g == gen) { busy = false; if (res == null) failed = true else result = res; render() } }
            }.start()
        }
        pending = r
        ui.postDelayed(r, delay)
    }

    private fun render() {
        val rv = resultsView ?: return
        val st = statusView ?: return
        rv.removeAllViews()
        val r = result
        if (query.isBlank()) { st.text = ""; return }
        if (failed) { st.text = "The search did not work. Try again."; return }
        if (r == null) { st.text = if (busy) "Searching…" else ""; return }
        if (r.locked) { st.text = "Saved messages are LOCKED: the key of this phone could not be opened, so nothing can be searched. Nothing was changed."; return }
        if (r.hits.isEmpty()) { st.text = if (busy) "Searching…" else "No message found."; return }
        st.text = (if (r.more) "Showing the newest ${r.hits.size} matches. Type more to narrow it down." else "${r.hits.size} " + (if (r.hits.size == 1) "match" else "matches")) + (if (busy) "  (searching…)" else "")
        val q = ChatSearch.prepare(query)
        for (h in r.hits) rv.addView(row(h, q), a.lp(top = 8))
    }

    private fun row(h: ChatHit, q: String): View {
        val g = if (h.key.startsWith("g:")) ChatGroups.get(a, h.key.substring(2)) else null
        val dev = if (g == null) ChatDevices.get(a, h.key) else null
        val devName = dev?.let { it.nickname.ifEmpty { it.name } } ?: "a device"
        val who = if (h.mine) "You" else if (g != null) (ChatDevices.get(a, h.from)?.let { it.nickname.ifEmpty { it.name } } ?: GroupRules.find(g, h.from)?.name ?: "A device that left the group") else devName
        val head = who + (if (all) "  •  " + (if (g != null) "group \"${g.name}\"" else devName) else "") + "  •  " + ChatMessageKit.stamp(h.time)
        return a.settingsCard(head, "") {
            val sp = SpannableString(h.snippet)
            for (m in ChatSearch.spans(h.snippet, q)) {
                sp.setSpan(StyleSpan(Typeface.BOLD), m.first, m.last + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
                sp.setSpan(ForegroundColorSpan(Theme.acc), m.first, m.last + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
            }
            val tv = a.label("", 14f, Theme.ink)
            tv.text = sp
            addView(tv, a.lp(top = 6))
            addView(a.ghostButton("Open in context") { open(h) })
        }
    }

    // the message is opened in its conversation (the right page of 50 is loaded and the message is marked); going back returns here, with the matches still in memory
    private fun open(h: ChatHit) {
        val key = scopeKey ?: return
        val again = { show(key, backFn) }
        if (h.key.startsWith("g:")) ChatGroupConversationScreen(a) { _ -> again() }.show(h.key.substring(2), h.ref)
        else ChatConversationScreen(a).show(h.key, h.ref, again)
    }
}
