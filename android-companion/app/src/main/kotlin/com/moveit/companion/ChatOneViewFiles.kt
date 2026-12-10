package com.moveit.companion

import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.security.MessageDigest

/** a one-view picture that waits to be opened (the note kept next to the sealed picture) */
internal class OvFileMeta(val peer: String, val id: String, val name: String, val at: Long, val size: Long)

/**
 * Local Chat, one-view IMAGES (Phase 8E, same rules as ChatOneViewFiles.cs). A picture sent as one-view is never saved as a normal file: it goes into the vault (ChatVault.kt, AES-256-GCM,
 * key in the Android Keystore) under chat-files/oneview/ inside the private app folder, and the only way to see it is the viewer inside Move It. Opening it ONCE removes both sealed files
 * (the picture first, after it was read) and shows it from memory only. Nothing goes to Downloads, to the "received" folder or to a temporary file.
 * Only pictures (JPEG, PNG, GIF, BMP, WebP) up to 20 MB are accepted: other kinds of file cannot be shown safely inside the app, so they cannot be one-view. An unopened picture is erased
 * 7 days after it arrived (a clock set back erases, it never extends). The sender's own original file is never touched.
 * What this cannot do: stop a photo of the screen or a screenshot where Android allows one, stop a copy that was in memory or in free storage before it was erased (the sealed copy is
 * overwritten with zeros before it is deleted, best effort: flash storage may keep old blocks), or erase what the sender already has.
 */
internal object ChatOneViewFiles {
    const val MAX_BYTES = 20L shl 20
    private const val EXPIRE_MS = 7L * 86_400_000
    private val gate = Any()
    private val EXTS = listOf(".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp")
    private var lastSweep = 0L

    private fun dir(root: File) = File(root, "oneview")
    private fun ms() = System.currentTimeMillis()

    fun isImageName(name: String?): Boolean = name != null && name.lowercase(java.util.Locale.ROOT).let { n -> EXTS.any { n.endsWith(it) } }

    /** the first bytes say it really is a picture of a kind the viewer can show (a renamed program or document is refused) */
    fun looksLikeImage(b: ByteArray): Boolean {
        if (b.size < 12) return false
        fun at(i: Int) = b[i].toInt() and 0xFF
        if (at(0) == 0xFF && at(1) == 0xD8 && at(2) == 0xFF) return true                                         // JPEG
        if (at(0) == 0x89 && at(1) == 0x50 && at(2) == 0x4E && at(3) == 0x47) return true                        // PNG
        if (at(0) == 'G'.code && at(1) == 'I'.code && at(2) == 'F'.code && at(3) == '8'.code) return true        // GIF
        if (at(0) == 'B'.code && at(1) == 'M'.code) return true                                                  // BMP
        return at(0) == 'R'.code && at(1) == 'I'.code && at(2) == 'F'.code && at(3) == 'F'.code && at(8) == 'W'.code && at(9) == 'E'.code && at(10) == 'B'.code && at(11) == 'P'.code   // WebP
    }

    private fun key(peer: String, id: String): String =
        MessageDigest.getInstance("SHA-256").digest("$peer|$id".toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }.take(32)
    private fun dataFile(root: File, key: String) = File(dir(root), "$key.miv")
    private fun metaFile(root: File, key: String) = File(dir(root), "$key.mivm")

    private fun writeSealed(root: File, f: File, kind: String, key: String, plain: ByteArray) {
        dir(root).mkdirs()
        val tmp = File(f.path + ".tmp")
        ChatVault.sealTo(tmp, kind, key, plain)
        if (!tmp.renameTo(f)) { f.delete(); if (!tmp.renameTo(f)) { tmp.delete(); throw IOException("could not save") } }
    }

    /** keeps a received picture sealed. Throws when it cannot be saved (the caller then reports the transfer as failed). */
    fun save(root: File, peer: String, id: String, name: String, image: ByteArray) {
        if (image.isEmpty() || image.size > MAX_BYTES || !looksLikeImage(image)) throw IOException("That is not a picture Move It can show.")
        val k = key(peer, id)
        synchronized(gate) {
            val meta = JSONObject().put("peer", peer).put("id", id).put("name", ChatFiles.safeName(name)).put("at", ms()).put("size", image.size.toLong())
            writeSealed(root, dataFile(root, k), "ovimg", k, image)
            try { writeSealed(root, metaFile(root, k), "ovmeta", k, meta.toString().toByteArray(Charsets.UTF_8)) }
            catch (e: Exception) { wipeDelete(dataFile(root, k)); throw e }   // a picture without its note is not usable
        }
    }

    private fun readMeta(root: File, k: String): OvFileMeta? = try {
        val f = metaFile(root, k)
        if (!f.isFile) null else {
            val j = JSONObject(String(ChatVault.open("ovmeta", k, f.readBytes()), Charsets.UTF_8))
            OvFileMeta(j.getString("peer"), j.getString("id"), j.getString("name"), j.getLong("at"), j.getLong("size"))
        }
    } catch (e: Exception) { null }

    fun exists(root: File, peer: String, id: String): Boolean = synchronized(gate) { val k = key(peer, id); dataFile(root, k).isFile && metaFile(root, k).isFile }

    /** the pictures from [peer] that wait to be opened (oldest first). Not for the main thread: it opens the Keystore. */
    fun list(root: File, peer: String): List<OvFileMeta> {
        val res = ArrayList<OvFileMeta>()
        synchronized(gate) {
            try {
                dir(root).listFiles { x -> x.name.endsWith(".mivm") }?.forEach { f ->
                    val k = f.name.removeSuffix(".mivm")
                    val m = readMeta(root, k)
                    if (m != null && m.peer == peer && dataFile(root, k).isFile) res.add(m)
                }
            } catch (e: Exception) { }
        }
        return res.sortedBy { it.at }
    }

    private fun wipeDelete(f: File) {
        try {
            if (!f.exists()) return
            RandomAccessFile(f, "rws").use { w ->
                val zeros = ByteArray(64 * 1024); var left = w.length(); w.seek(0)
                while (left > 0) { val n = minOf(left, zeros.size.toLong()).toInt(); w.write(zeros, 0, n); left -= n }
            }
        } catch (e: Exception) { }   // best effort: the delete below still runs
        f.delete()
    }

    /**
     * Opens a picture ONCE. The sealed copy is read, then erased BEFORE the bytes are returned; when it cannot be erased nothing is returned (so it can never be opened twice).
     * null = it cannot be opened (already opened, expired, damaged, or the copy could not be erased: then try again). Not for the main thread.
     */
    fun take(root: File, peer: String, id: String): Pair<ByteArray, String>? = synchronized(gate) {
        val k = key(peer, id)
        try {
            val meta = readMeta(root, k)
            if (meta == null || meta.peer != peer || meta.id != id || !dataFile(root, k).isFile) return@synchronized null
            val now = ms()
            if (now - meta.at >= EXPIRE_MS || meta.at - now > 300_000) { erase(root, k); return@synchronized null }
            val image = ChatVault.open("ovimg", k, dataFile(root, k).readBytes())
            if (!looksLikeImage(image)) { erase(root, k); return@synchronized null }
            wipeDelete(dataFile(root, k))
            if (dataFile(root, k).exists()) { java.util.Arrays.fill(image, 0); return@synchronized null }   // could not be erased: it is not shown
            wipeDelete(metaFile(root, k))
            Pair(image, meta.name)
        } catch (e: Exception) { null }
    }

    private fun erase(root: File, k: String) { wipeDelete(dataFile(root, k)); wipeDelete(metaFile(root, k)) }

    /** erases the picture without opening it */
    fun delete(root: File, peer: String, id: String) { synchronized(gate) { erase(root, key(peer, id)) } }

    /** erases pictures that were not opened within 7 days (and any left-over half-written file). About once a minute. Returns the devices that had one erased. */
    fun sweep(root: File): List<String> {
        val hit = HashSet<String>()
        val now = ms()
        synchronized(gate) {
            if (now >= lastSweep && now - lastSweep < 60_000) return emptyList()
            lastSweep = now
            try {
                val d = dir(root)
                if (!d.isDirectory) return emptyList()
                d.listFiles { x -> x.name.endsWith(".tmp") }?.forEach { if (now - it.lastModified() > 3_600_000) it.delete() }
                d.listFiles { x -> x.name.endsWith(".miv") }?.forEach { f ->   // data without its note, or the other way round, is not usable: erased
                    val k = f.name.removeSuffix(".miv")
                    if (!metaFile(root, k).isFile) erase(root, k)
                }
                d.listFiles { x -> x.name.endsWith(".mivm") }?.forEach { f ->
                    val k = f.name.removeSuffix(".mivm")
                    val m = readMeta(root, k)
                    if (m == null || !dataFile(root, k).isFile) { erase(root, k); return@forEach }
                    if (now - m.at >= EXPIRE_MS || m.at - now > 300_000) { erase(root, k); hit.add(m.peer) }
                }
            } catch (e: Exception) { }
        }
        return hit.toList()
    }
}
