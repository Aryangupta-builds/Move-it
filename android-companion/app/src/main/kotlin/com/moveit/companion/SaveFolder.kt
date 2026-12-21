package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract as D
import android.webkit.MimeTypeMap

/** Where received files end up: Download (default), Download/MOVE IT, or a picked folder. They arrive in Download/MOVE IT and are moved once complete. */
internal object SaveFolder {
    const val REQ = 4711
    private const val TAG = "SaveFolder"
    /** Why the last move failed (null after a success). The file itself stays in Download/MOVE IT, so nothing is lost. */
    @Volatile var lastError: String? = null
    private fun fail(what: String, e: Throwable? = null) { lastError = what; android.util.Log.w(TAG, what, e) }
    private const val MOVEIT = "moveit"
    private fun prefs(c: Context) = c.getSharedPreferences("moveit", Context.MODE_PRIVATE)
    private fun tree(c: Context): Uri? = prefs(c).getString("saveTree", null)?.takeIf { it != MOVEIT }?.let { Uri.parse(it) }
    private fun keepInMoveIt(c: Context) = prefs(c).getString("saveTree", null) == MOVEIT

    fun set(c: Context, u: Uri?) {
        if (u != null) c.contentResolver.takePersistableUriPermission(u, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION or android.content.Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
        prefs(c).edit().putString("saveTree", u?.toString()).apply()
    }

    fun useMoveIt(c: Context) { prefs(c).edit().putString("saveTree", MOVEIT).apply() }

    fun label(c: Context): String = tree(c)?.let { D.getTreeDocumentId(it).substringAfter(':').ifEmpty { "Storage root" } } ?: if (keepInMoveIt(c)) "Download/MOVE IT" else "Download"

    /** Same rules as Net.CleanSegment on Windows: no path or control characters, no trailing dots or spaces, never empty, at most 150 characters. */
    internal fun cleanSegment(p: String): String {
        val t = p.map { if (it in "\\/:*?\"<>|" || it < ' ') '_' else it }.joinToString("").trim().trimEnd('.', ' ')
        return if (t.isEmpty()) "file" else t.take(150)
    }

    /** The sender's folder ("x-rel") as clean path parts: split on / and \, "", "." and ".." are dropped, so it can never climb out of the target folder. */
    internal fun cleanRel(rel: String): List<String> =
        rel.split('/', '\\').filter { it.isNotEmpty() && it != "." && it != ".." }.map { cleanSegment(it) }

    private fun child(c: Context, t: Uri, parent: Uri, name: String): Uri {
        val kids = D.buildChildDocumentsUriUsingTree(t, D.getDocumentId(parent))
        c.contentResolver.query(kids, arrayOf(D.Document.COLUMN_DOCUMENT_ID, D.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use {
            while (it.moveToNext()) if (it.getString(1) == name) return D.buildDocumentUriUsingTree(t, it.getString(0))
        }
        return D.createDocument(c.contentResolver, parent, D.Document.MIME_TYPE_DIR, name)!!
    }

    /** Download itself needs no picker: the app renames its own finished file. A taken name gets (1), (2)… */
    private fun toDownload(c: Context, from: Uri, relRaw: String) {
        val parts = cleanRel(relRaw); val rel = parts.joinToString("/")
        try {
            val own = if (from.scheme == "file") java.io.File(from.path!!).name
                else c.contentResolver.query(from, arrayOf(android.provider.MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null } ?: return
            val dot = own.lastIndexOf('.')
            fun numbered(n: Int) = if (n == 0) own else if (dot > 0) own.substring(0, dot) + " ($n)" + own.substring(dot) else "$own ($n)"
            if (from.scheme == "file") {
                @Suppress("DEPRECATION") val dir = java.io.File(android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DOWNLOADS), rel)
                if (!dir.isDirectory && !dir.mkdirs()) { fail("Could not create " + dir.path); return }
                var n = 0
                while (java.io.File(dir, numbered(n)).exists()) n++
                val src = java.io.File(from.path!!); val dst = java.io.File(dir, numbered(n))
                if (!src.renameTo(dst)) {   // a different volume or a refused rename: copy, then remove the original
                    try { src.copyTo(dst, overwrite = false); src.delete() }
                    catch (e: Exception) { dst.delete(); fail("Could not move " + src.name + " to " + dir.path, e); return }
                }
                lastError = null
            } else for (n in 0..99) {
                val v = android.content.ContentValues()
                v.put(android.provider.MediaStore.MediaColumns.RELATIVE_PATH, "Download/" + if (rel.isEmpty()) "" else "$rel/")
                v.put(android.provider.MediaStore.MediaColumns.DISPLAY_NAME, numbered(n))
                try { if (c.contentResolver.update(from, v, null, null) > 0) { lastError = null; return } } catch (e: Exception) { if (n == 99) fail("Could not move " + own + " to Download", e) }
            }
        } catch (e: Exception) { fail("Could not move the received file to Download", e) }   // the file stays in Download/MOVE IT
    }

    @Synchronized fun move(c: Context, from: Uri, name: String, rel: String) {
        val t = tree(c) ?: run { if (!keepInMoveIt(c)) toDownload(c, from, rel); return }
        var made: Uri? = null
        try {
            var dir = D.buildDocumentUriUsingTree(t, D.getTreeDocumentId(t))
            for (p in cleanRel(rel)) dir = child(c, t, dir, p)
            val safe = cleanSegment(name)
            val mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(safe.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"
            val to = D.createDocument(c.contentResolver, dir, mime, safe) ?: run { fail("The chosen folder refused " + safe); return }
            made = to
            c.contentResolver.openInputStream(from)!!.use { i -> c.contentResolver.openOutputStream(to)!!.use { o -> i.copyTo(o, 1 shl 18) } }
            made = null   // the copy is complete: from here on it is kept, whatever happens to the original
            val gone = if (from.scheme == "file") java.io.File(from.path!!).delete() else c.contentResolver.delete(from, null, null) > 0
            if (!gone) android.util.Log.w(TAG, "Copied " + safe + " but could not remove the original")
            lastError = null
        } catch (e: Exception) {   // the file stays in Downloads/MOVE IT
            fail("Could not save " + name + " to the chosen folder", e)
            made?.let { try { D.deleteDocument(c.contentResolver, it) } catch (x: Exception) { } }
        }
    }
}
