package com.moveit.companion

import android.util.Base64
import org.json.JSONObject
import java.io.File
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

/**
 * Local Chat, one-to-one file transfer (Phase 6B), same frames as ChatEngineFiles.cs. The frames travel only inside the encrypted session.
 * The receiver pulls: nothing is saved until [accept] is called. [root] is a private app folder. Do not call [offer] on the main thread.
 */
internal object ChatFileTransfer {
    private class Out(val peer: String, val file: File, val size: Long, val oneView: Boolean = false) { @Volatile var next = 0L; @Volatile var busyUntil = System.currentTimeMillis() + 600_000 }   // an unanswered offer holds for 10 minutes
    private class In(val peer: String, val name: String, val sha: String, val size: Long, val oneView: Boolean = false) { @Volatile var accepted = false; @Volatile var finishing = false; @Volatile var done = 0L }
    private val outs = ConcurrentHashMap<String, Out>()
    private val ins = ConcurrentHashMap<String, In>()   // key: peer/id
    private val ovIds = ConcurrentHashMap.newKeySet<String>()   // peer/id of a one-view picture (Phase 8E): the page draws it differently

    /** is this transfer a one-view picture? */
    fun isOneView(peer: String, id: String) = ovIds.contains("$peer/$id")

    /** device, transfer id, name, bytes done, size, state (the same words as on the laptop) */
    @Volatile var onChange: ((String, String, String, Long, Long, String) -> Unit)? = null
    private fun tell(p: String, id: String, name: String, done: Long, size: Long, state: String) { onChange?.invoke(p, id, name, done, size, state) }

    private fun parts(root: File) = File(root, "parts")
    private fun key(peer: String, sha: String) = MessageDigest.getInstance("SHA-256").digest((peer + sha).toByteArray()).joinToString("") { "%02X".format(it) }.take(32)
    private fun msg(t: String, id: String) = JSONObject().put("t", t).put("id", id)

    fun forgetAll() { ins.clear(); outs.clear(); ovIds.clear() }

    val busy: Boolean get() = ins.values.any { it.accepted || it.finishing } || outs.values.any { it.busyUntil > System.currentTimeMillis() }

    /** bytes done and total of the transfers that are moving now */
    fun progress(peer: String): Pair<Long, Long> {
        val i = ins.values.filter { it.peer == peer && it.accepted }; val o = outs.values.filter { it.peer == peer && it.busyUntil == Long.MAX_VALUE }
        return Pair(i.sumOf { it.done } + o.sumOf { it.next }, i.sumOf { it.size } + o.sumOf { it.size })
    }

    fun busyPeers(): Set<String> = (ins.values.filter { it.accepted }.map { it.peer } + outs.values.filter { it.busyUntil > System.currentTimeMillis() }.map { it.peer }).toSet()

    /** cancels one device's moving and waiting transfers (not offers that were never accepted here). A file already being checked is left to finish. */
    fun cancelActive(only: String, root: File, send: (String, JSONObject) -> Unit) {
        val list = ins.filter { it.value.accepted && !it.value.finishing }.map { it.value.peer to it.key.substringAfter('/') } +
            outs.filter { it.value.busyUntil > System.currentTimeMillis() }.map { it.value.peer to it.key }
        for ((peer, id) in list.filter { it.first == only }) send(peer, cancel(peer, id, root))
    }

    /** returns the frame to send. [oneView] = a picture the other device keeps sealed and shows once (only after the other device said it understands it: "fov1"). */
    fun offer(peer: String, file: File, oneView: Boolean = false): JSONObject {
        val id = java.util.UUID.randomUUID().toString().replace("-", "")
        val size = file.length()
        val sha = ChatFiles.sha256(file)
        outs[id] = Out(peer, file, size, oneView)
        if (oneView) ovIds.add("$peer/$id")
        val frame = msg("foffer", id).put("name", file.name).put("size", size).put("sha", sha)
        return if (oneView) frame.put("ov", 1) else frame
    }

    /** returns the frame to send, or null when the offer is gone or there is no room. Calling it again resumes. */
    fun accept(peer: String, id: String, root: File): JSONObject? {
        val f = ins["$peer/$id"] ?: return null
        if (f.finishing) return JSONObject().put("t", "ping")   // the received file is being checked
        val k = key(peer, f.sha)
        val off = ChatFiles.offset(parts(root), k)
        parts(root).mkdirs()
        if (parts(root).usableSpace < f.size - off) return null
        f.accepted = true
        return if (off == f.size && off > 0) complete(peer, id, f, k, root) else msg("fget", id).put("off", off)
    }

    fun cancel(peer: String, id: String, root: File): JSONObject {
        ins.remove("$peer/$id")?.let { ChatFiles.cancel(parts(root), key(peer, it.sha)) }
        if (outs[id]?.peer == peer) outs.remove(id)
        ovIds.remove("$peer/$id")
        tell(peer, id, "", 0, 0, "cancelled")
        return msg("fcancel", id)
    }

    private fun complete(peer: String, id: String, f: In, k: String, root: File): JSONObject {
        if (f.oneView) {
            // a one-view picture goes into the vault, never into a folder; the partial copy is overwritten with zeros afterwards
            val image = ChatFiles.readChecked(parts(root), k, f.size, f.sha, ChatOneViewFiles.MAX_BYTES)
            try { ChatOneViewFiles.save(root, peer, id, f.name, image) } finally { java.util.Arrays.fill(image, 0) }
            ChatFiles.discardPart(parts(root), k)
        } else ChatFiles.finish(parts(root), k, f.size, f.sha, f.name, File(root, "received"))
        ins.remove("$peer/$id")
        tell(peer, id, f.name, f.size, f.size, "received")
        return msg("fdone", id)
    }

    class Result(val reply: JSONObject?, val free: Boolean, val finish: (() -> JSONObject)? = null)

    /** the connection ended: moving or waiting transfers become "failed", so Resume / Retry appears. Offers and partial files are kept. */
    fun interrupted(peer: String) {
        for ((k, f) in ins) if (f.peer == peer && f.accepted && !f.finishing) { f.accepted = false; tell(peer, k.substringAfter('/'), f.name, 0, f.size, "failed") }
        for ((id, o) in outs) if (o.peer == peer) { o.busyUntil = 0; tell(peer, id, o.file.name, 0, o.size, "failed") }
    }

    /** null = not a file frame. free = an expected block, which does not count towards the flood limit. */
    fun handle(peer: String, r: JSONObject, root: File, blocked: Boolean = false): Result? {
        val t = r.optString("t")
        if (t !in listOf("foffer", "fget", "fchunk", "fdone", "fcancel")) return null
        val id = r.optString("id")
        var reply: JSONObject? = null
        var free = false
        var finish: (() -> JSONObject)? = null
        if (id.isEmpty() || id.length > 64) return Result(null, false)
        if (blocked && (t == "foffer" || t == "fget" || t == "fchunk"))   // files over remote are off (or were switched off): refuse, and stop one that was moving (Phase 9B+)
            return Result(if (t == "fchunk") cancel(peer, id, root) else msg("fcancel", id), false)
        try {
            val f = ins["$peer/$id"]
            val o = outs[id]?.takeIf { it.peer == peer }
            if (t == "foffer" && f == null && ins.values.count { it.peer == peer } < 20) {
                val name = r.optString("name"); val sha = r.optString("sha"); val size = r.getLong("size")
                val ov = r.optInt("ov") == 1   // a one-view picture (Phase 8E): only a picture up to 20 MB is taken, otherwise the offer is refused
                if (ov && (size <= 0 || size > ChatOneViewFiles.MAX_BYTES || !ChatOneViewFiles.isImageName(name))) {
                    reply = msg("fcancel", id)
                } else if (size >= 0 && sha.matches(Regex("[0-9a-fA-F]{64}")) && name.length <= 512) {
                    if (ov) ovIds.add("$peer/$id")
                    ins["$peer/$id"] = In(peer, ChatFiles.safeName(name), sha, size, ov)
                    tell(peer, id, ChatFiles.safeName(name), 0, size, "offered")
                }
            } else if (t == "fget" && o != null) {
                val off = r.getLong("off")
                if (off >= 0 && off <= o.size) {
                    val buf = ByteArray(minOf(ChatFiles.CHUNK.toLong(), o.size - off).toInt())
                    RandomAccessFile(o.file, "r").use { it.seek(off); it.readFully(buf) }
                    o.busyUntil = Long.MAX_VALUE
                    free = off == o.next; o.next = off + buf.size
                    reply = msg("fchunk", id).put("off", off).put("data", Base64.encodeToString(buf, Base64.URL_SAFE or Base64.NO_WRAP))
                    tell(peer, id, o.file.name, o.next, o.size, "sending")
                }
            } else if (t == "fchunk" && f != null && f.accepted) {
                val k = key(peer, f.sha); val off = r.getLong("off")
                val data = Base64.decode(r.optString("data"), Base64.URL_SAFE)
                if (off == ChatFiles.offset(parts(root), k) && (data.isNotEmpty() || f.size == 0L)) {
                    ChatFiles.append(parts(root), k, off, f.size, data, data.size)
                    free = true
                    val done = off + data.size
                    f.done = done
                    if (done == f.size) {   // checked on another thread: hashing a large file must not stop the read loop
                        f.finishing = true
                        finish = {
                            try { complete(peer, id, f, k, root) }
                            catch (e: Exception) { tell(peer, id, f.name, 0, f.size, "failed"); throw e }
                            finally { f.finishing = false }
                        }
                    } else {
                        tell(peer, id, f.name, done, f.size, "receiving"); reply = msg("fget", id).put("off", done)
                    }
                }
            } else if (t == "fdone" && o != null) {
                outs.remove(id); ovIds.remove("$peer/$id"); tell(peer, id, o.file.name, o.size, o.size, "sent")
            } else if (t == "fcancel") {
                ins.remove("$peer/$id"); if (o != null) outs.remove(id); ovIds.remove("$peer/$id"); tell(peer, id, f?.name ?: "", 0, 0, "cancelled")
            }
        } catch (e: Exception) {
            tell(peer, id, "", 0, 0, "failed")
            ins["$peer/$id"]?.accepted = false; outs[id]?.takeIf { it.peer == peer }?.busyUntil = 0
            if (t == "fget") reply = msg("fcancel", id)   // our file cannot be read: do not leave the receiver waiting
        }
        return Result(reply, free, finish)
    }
}
