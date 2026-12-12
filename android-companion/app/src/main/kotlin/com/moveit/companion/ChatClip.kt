package com.moveit.companion

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import org.json.JSONObject
import java.io.File
import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction

/**
 * Phase 5: paired clipboard sync. One encrypted "clip" frame inside the authenticated chat session, only between devices that both say "clip1" (same wire format as ChatClip.cs):
 *   {"t":"clip","id":"..","k":"text"|"png"|"jpg","n":chunks,"i":index,"sz":total bytes,"d":base64 of this chunk}
 * Text: one frame, UTF-8, at most 32 KB. Picture: PNG or JPEG, at most 5 MB, in ordered chunks, magic bytes checked. Answer: {"t":"clipok","id"} or {"t":"clipno","id","r":"size|type|order|off"}.
 */
class ClipItem(val id: String, val peer: String, val kind: String, val data: ByteArray) {
    val isText get() = kind == "text"
    val text: String get() = if (isText) String(data, Charsets.UTF_8) else ""
}

object ClipWire {
    const val MAX_TEXT = 32 * 1024
    const val MAX_IMAGE = 5 * 1024 * 1024
    const val CHUNK_RAW = 48 * 1024
    const val MAX_CHUNKS = (MAX_IMAGE + CHUNK_RAW - 1) / CHUNK_RAW
    const val CAP = "clip1"

    fun isPng(b: ByteArray) = b.size > 8 && b[0] == 0x89.toByte() && b[1] == 0x50.toByte() && b[2] == 0x4E.toByte() && b[3] == 0x47.toByte() && b[4] == 0x0D.toByte() && b[5] == 0x0A.toByte() && b[6] == 0x1A.toByte() && b[7] == 0x0A.toByte()
    fun isJpeg(b: ByteArray) = b.size > 3 && b[0] == 0xFF.toByte() && b[1] == 0xD8.toByte() && b[2] == 0xFF.toByte()
    fun imageKind(b: ByteArray): String? = if (isPng(b)) "png" else if (isJpeg(b)) "jpg" else null

    private fun strictUtf8(b: ByteArray): Boolean = try {
        Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(b)); true
    } catch (e: Exception) { false }

    private fun b64(b: ByteArray, off: Int, len: Int) = android.util.Base64.encodeToString(b, off, len, android.util.Base64.NO_WRAP)

    /** the frames of one item, or (null, reason) when it must not be sent */
    fun frames(id: String, kind: String, data: ByteArray): Pair<List<JSONObject>?, String?> {
        if (data.isEmpty()) return Pair(null, "The clipboard is empty.")
        if (kind == "text") {
            if (data.size > MAX_TEXT) return Pair(null, "That text is too big (limit 32 KB).")
            if (!strictUtf8(data)) return Pair(null, "That text is not valid.")
            return Pair(listOf(JSONObject().put("t", "clip").put("id", id).put("k", "text").put("n", 1).put("i", 0).put("sz", data.size).put("d", b64(data, 0, data.size))), null)
        }
        if (kind != "png" && kind != "jpg") return Pair(null, "Only PNG and JPEG pictures can be sent.")
        if (data.size > MAX_IMAGE) return Pair(null, "That picture is too big (limit 5 MB).")
        if (imageKind(data) != kind) return Pair(null, "That is not a valid " + (if (kind == "png") "PNG" else "JPEG") + " picture.")
        val n = (data.size + CHUNK_RAW - 1) / CHUNK_RAW
        return Pair((0 until n).map { i ->
            val off = i * CHUNK_RAW; val len = minOf(CHUNK_RAW, data.size - off)
            JSONObject().put("t", "clip").put("id", id).put("k", kind).put("n", n).put("i", i).put("sz", data.size).put("d", b64(data, off, len))
        }, null)
    }

    /** reassembles the frames of ONE session; one item at a time. Returns (reason, null) when refused, (null, item) when complete, (null, null) when it waits for more. */
    class Assembler {
        private var id: String? = null; private var kind: String? = null; private var n = 0; private var next = 0; private var sz = 0
        private var buf: java.io.ByteArrayOutputStream? = null
        fun reset() { id = null; kind = null; buf = null; next = 0 }

        fun accept(peer: String, r: JSONObject): Pair<String?, ClipItem?> {
            val k = r.opt("k") as? String; val nid = r.opt("id") as? String; val d = r.opt("d") as? String
            val ln = r.optLong("n", -1); val li = r.optLong("i", -1); val lsz = r.optLong("sz", -1)
            if (nid.isNullOrEmpty() || nid.length > 64 || d == null) { reset(); return Pair("type", null) }
            if (k != "text" && k != "png" && k != "jpg") { reset(); return Pair("type", null) }
            val text = k == "text"
            if (lsz < 1 || lsz > (if (text) MAX_TEXT else MAX_IMAGE)) { reset(); return Pair("size", null) }
            if (ln < 1 || ln > (if (text) 1 else MAX_CHUNKS) || li < 0 || li >= ln) { reset(); return Pair("order", null) }
            if (d.length > ((if (text) MAX_TEXT else CHUNK_RAW) / 3 + 1) * 4 + 8) { reset(); return Pair("size", null) }
            val part = try { android.util.Base64.decode(d, android.util.Base64.DEFAULT) } catch (e: IllegalArgumentException) { reset(); return Pair("type", null) }
            if (part.isEmpty() || part.size > (if (text) MAX_TEXT else CHUNK_RAW)) { reset(); return Pair("size", null) }

            if (li == 0L) { reset(); id = nid; kind = k; n = ln.toInt(); sz = lsz.toInt(); buf = java.io.ByteArrayOutputStream() }
            else if (id != nid || kind != k || n.toLong() != ln || sz.toLong() != lsz || li != next.toLong() || buf == null) { reset(); return Pair("order", null) }
            val b = buf!!
            if (b.size() + part.size > sz) { reset(); return Pair("size", null) }
            b.write(part, 0, part.size); next++
            if (next < n) return Pair(null, null)
            val all = b.toByteArray(); val fid = id!!; val fk = kind!!
            reset()
            if (all.size.toLong() != lsz) return Pair("size", null)
            if (text) { if (!strictUtf8(all)) return Pair("type", null) } else if (imageKind(all) != fk) return Pair("type", null)
            return Pair(null, ClipItem(fid, peer, fk, all))
        }
    }
}

/** received clipboard items: kept in memory only (at most 5) until the person presses Copy. The clipboard is changed by itself ONLY if the person turned that on (off by default). */
object ClipInbox {
    private fun prefs(c: Context) = c.getSharedPreferences("moveit_clip", Context.MODE_PRIVATE)
    fun auto(c: Context): Boolean = prefs(c).getBoolean("auto_receive", false)
    fun setAuto(c: Context, on: Boolean) { prefs(c).edit().putBoolean("auto_receive", on).apply() }

    private val pending = LinkedHashMap<String, ClipItem>()

    fun arrived(c: Context, item: ClipItem) {
        val name = ChatDevices.get(c, item.peer)?.let { ChatProfiles.nameOf(it) } ?: "a paired device"
        val what = if (item.isText) "Text, ${item.text.length} characters" else "Picture"
        if (auto(c) && setClipboard(c, item)) { ChatService.clipNote(c, "Copied from $name", "$what is now on your clipboard.", null); return }
        synchronized(pending) {
            pending[item.id] = item
            while (pending.size > 5) { val k = pending.keys.first(); pending.remove(k)?.data?.fill(0) }
        }
        ChatService.clipNote(c, "Clipboard from $name", "$what. Your clipboard was not changed.", item.id)   // never the content
    }

    /** called by the Copy button of the notification (the app is in front: Android allows the clipboard) */
    fun copy(c: Context, id: String): Boolean {
        val item = synchronized(pending) { pending.remove(id) } ?: return false
        val ok = setClipboard(c, item); item.data.fill(0); return ok
    }

    fun setClipboard(c: Context, item: ClipItem): Boolean = try {
        val cm = c.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        if (item.isText) cm.setPrimaryClip(ClipData.newPlainText("Move It", item.text))
        else {
            val dir = File(c.cacheDir, "clip"); dir.mkdirs(); dir.listFiles()?.forEach { it.delete() }   // one picture at a time
            val f = File(dir, "clip-" + System.currentTimeMillis() + "." + item.kind)
            f.writeBytes(item.data)
            cm.setPrimaryClip(ClipData.newUri(c.contentResolver, "Move It picture", ChatFileProvider.clipUri(f)))
        }
        true
    } catch (e: Exception) { false }
}
