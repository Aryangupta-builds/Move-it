package com.moveit.companion

import android.content.Context
import java.text.Normalizer

/**
 * Local Chat, search (Phase 5B). Searches the saved history of one conversation, or of every conversation on this phone.
 * The history is sealed on disk (ChatVault.kt). Nothing is written here: every conversation is read through the existing stores (ChatStore.history / ChatGroupStore.history),
 * compared in memory, and the hits live only in memory (the search page drops them when it is left). No index file, no plain-text copy, no network. The query and the messages are never logged.
 * Matching: both texts are normalised to Unicode form C first, then compared ignoring case. Not done: accent-insensitive or ss/ß matching (the highlight positions would not be exact).
 */

/** One match. [key] = the conversation (device ID, or "g:" + group ID), [ref] = the message inside it (a one-to-one message ID, or "sender/ID" for a group message). */
data class ChatHit(val key: String, val ref: String, val from: String, val mine: Boolean, val time: Long, val snippet: String)

class ChatSearchResult(val hits: List<ChatHit>, val more: Boolean, val locked: Boolean)

object ChatSearch {
    const val MAX_HITS = 200
    const val MAX_QUERY = 200
    private const val AROUND = 40

    fun nfc(s: String): String = try { Normalizer.normalize(s, Normalizer.Form.NFC) } catch (e: Exception) { s }

    /** the query as it is searched: trimmed, normalised, at most MAX_QUERY characters (the page uses the same function to highlight) */
    fun prepare(raw: String): String {
        val q = nfc(raw.trim())
        return if (q.length > MAX_QUERY) q.substring(0, MAX_QUERY) else q
    }

    fun groupRef(from: String, id: String) = "$from/$id"

    /** where [q] occurs in [text] (both already normalised), without overlaps */
    fun spans(text: String, q: String): List<IntRange> {
        val res = ArrayList<IntRange>()
        if (q.isEmpty()) return res
        var i = 0
        while (i <= text.length - q.length) {
            val at = text.indexOf(q, i, ignoreCase = true)
            if (at < 0) break
            res.add(at until at + q.length)
            i = at + q.length
        }
        return res
    }

    // a half of a surrogate pair, a combining mark or a joiner: a cut must not fall in front of it
    private fun continues(c: Char): Boolean {
        if (Character.isLowSurrogate(c) || c == '\u200d' || c == '\u200c') return true
        val t = Character.getType(c)
        return t == Character.NON_SPACING_MARK.toInt() || t == Character.COMBINING_SPACING_MARK.toInt() || t == Character.ENCLOSING_MARK.toInt()
    }

    /** a short piece of [text] around its first match, on one line */
    private fun snippet(text: String, at: Int, len: Int): String {
        var s = maxOf(0, at - AROUND); var e = minOf(text.length, at + len + AROUND)
        var k = 0
        while (k < 8 && s > 0 && s < at && continues(text[s])) { s--; k++ }
        k = 0
        while (k < 8 && e < text.length && e > at + len && continues(text[e])) { e++; k++ }
        val t = text.substring(s, e).replace("\r\n", " ").replace('\n', ' ').replace('\r', ' ')
        return (if (s > 0) "…" else "") + t + (if (e < text.length) "…" else "")
    }

    /** Call from a background thread. [only] = one conversation key, or null for all of them. [cancelled] is asked often; when it says yes the result is empty and must be dropped. */
    fun run(c: Context, rawQuery: String, only: String?, cancelled: () -> Boolean): ChatSearchResult {
        val none = ChatSearchResult(emptyList(), false, false)
        val q = prepare(rawQuery)
        if (q.isEmpty()) return none
        if (!ChatVault.available) return ChatSearchResult(emptyList(), false, true)   // locked: say so, never show an empty result as if nothing matched
        val keys = if (only != null) listOf(only) else ChatDevices.all(c).map { it.id } + ChatGroups.all(c).map { "g:" + it.id }
        val me = ChatIdentity.deviceId()
        val hits = ArrayList<ChatHit>()
        for (key in keys) {
            if (cancelled()) return none
            try {
                if (key.startsWith("g:")) {
                    for (m in ChatGroupStore.history(c, key.substring(2))) {
                        if (cancelled()) return none
                        if (m.view != 0) continue   // a one-view message is never searched, shown in a result or copied
                        val text = nfc(m.text); val sp = spans(text, q)
                        if (sp.isEmpty()) continue
                        hits.add(ChatHit(key, groupRef(m.from, m.id), m.from, m.from == me, minOf(m.ts, m.at), snippet(text, sp[0].first, q.length)))
                    }
                } else {
                    for (m in ChatStore.history(c, key)) {
                        if (cancelled()) return none
                        if (m.view != 0) continue   // a one-view message is never searched, shown in a result or copied
                        val text = nfc(m.text); val sp = spans(text, q)
                        if (sp.isEmpty()) continue
                        hits.add(ChatHit(key, m.id, if (m.mine) me else key, m.mine, m.ts, snippet(text, sp[0].first, q.length)))
                    }
                }
            } catch (e: Exception) { /* one unreadable conversation is skipped; nothing about it is logged */ }
        }
        val sorted = hits.sortedByDescending { it.time }
        return if (sorted.size > MAX_HITS) ChatSearchResult(sorted.take(MAX_HITS), true, false) else ChatSearchResult(sorted, false, false)   // the newest 200; the page says there are more
    }
}
