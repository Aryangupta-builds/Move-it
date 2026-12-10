package com.moveit.companion

import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.security.MessageDigest

/**
 * Local Chat, file sharing core (Phase 6A): safe names, a resumable partial file, SHA-256 check, saving without overwrite (same rules as ChatFiles.cs).
 * A file is streamed in blocks and never held whole in memory. Received files are untrusted and are never opened or run here.
 */
internal object ChatFiles {
    const val CHUNK = 32 * 1024
    private const val MAX_NAME_BYTES = 200

    fun safeName(name: String?): String {
        val raw = (name ?: "").replace('\\', '/').substringAfterLast('/')
        var n = raw.filterNot { Character.isISOControl(it) || it == '\u061C' || it == '\u200E' || it == '\u200F' || it in '\u202A'..'\u202E' || it in '\u2066'..'\u2069' }
            .map { if (it in "<>:\"|?*") '_' else it }.joinToString("").trim().trimEnd('.', ' ')
        if (n.isEmpty()) return "file"
        if (n.substringBefore('.').trimEnd().uppercase(java.util.Locale.ROOT).matches(Regex("CON|PRN|AUX|NUL|(COM|LPT)[0-9]"))) n = "_$n"
        var (body, ext) = split(n)
        while (body.isNotEmpty() && (body + ext).toByteArray().size > MAX_NAME_BYTES)
            body = body.dropLast(if (body.length > 1 && Character.isLowSurrogate(body.last())) 2 else 1)
        return body + ext
    }

    private fun split(n: String): Pair<String, String> {
        val dot = n.lastIndexOf('.')
        return if (dot >= 0 && n.length - dot <= 20) n.substring(0, dot) to n.substring(dot) else n to ""
    }

    private fun part(dir: File, id: String): File {
        if (!id.matches(Regex("[A-Za-z0-9-]{1,64}"))) throw IOException("Bad transfer id.")
        return File(dir, "$id.part")
    }

    fun offset(dir: File, id: String): Long = part(dir, id).length()   // 0 when there is none

    @Synchronized fun append(dir: File, id: String, offset: Long, size: Long, block: ByteArray, count: Int) {
        dir.mkdirs()
        RandomAccessFile(part(dir, id), "rw").use { f ->
            if (count < 0 || count > CHUNK || count > block.size || offset != f.length() || count > size - offset) throw IOException("Unexpected file block.")
            f.seek(offset)
            f.write(block, 0, count)
        }
    }

    fun sha256(file: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { s ->
            val buf = ByteArray(CHUNK)
            while (true) { val r = s.read(buf); if (r < 0) break; md.update(buf, 0, r) }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    /** checks size and hash, then moves the file into [folder] (same storage as [dir]) under a free name. A damaged file is removed. */
    @Synchronized fun finish(dir: File, id: String, size: Long, sha256: String, name: String?, folder: File): File {
        val part = part(dir, id)
        if (!part.isFile || part.length() != size) throw IOException("The file is not complete yet.")
        if (!sha256(part).equals(sha256, ignoreCase = true)) { part.delete(); throw IOException("The file arrived damaged. Send it again.") }
        folder.mkdirs()
        val safe = safeName(name)
        val (body, ext) = split(safe)
        for (i in 1 until 1000) {
            val to = File(folder, if (i == 1) safe else "$body ($i)$ext")
            if (!to.createNewFile()) continue              // reserves a free name: an existing file is never replaced
            if (part.renameTo(to)) return to
            to.delete()
            throw IOException("Could not save the file.")
        }
        throw IOException("Too many files have this name.")
    }

    fun cancel(dir: File, id: String) { part(dir, id).delete() }

    /** a one-view picture: the same size and hash check as [finish], but the bytes are returned (at most [max]) and nothing is moved into a folder. The partial copy stays until [discardPart]. */
    @Synchronized fun readChecked(dir: File, id: String, size: Long, sha256: String, max: Long): ByteArray {
        val part = part(dir, id)
        if (size <= 0 || size > max) throw IOException("The picture is too large.")
        if (!part.isFile || part.length() != size) throw IOException("The file is not complete yet.")
        if (!sha256(part).equals(sha256, ignoreCase = true)) { part.delete(); throw IOException("The file arrived damaged. Send it again.") }
        return part.readBytes()
    }

    /** overwrites the partial copy with zeros (best effort), then deletes it */
    fun discardPart(dir: File, id: String) {
        val p = part(dir, id)
        try {
            if (p.isFile) RandomAccessFile(p, "rws").use { w ->
                val zeros = ByteArray(64 * 1024); var left = w.length(); w.seek(0)
                while (left > 0) { val n = minOf(left, zeros.size.toLong()).toInt(); w.write(zeros, 0, n); left -= n }
            }
        } catch (e: Exception) { }
        p.delete()
    }
}
