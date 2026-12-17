package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract as D
import android.webkit.MimeTypeMap

/** Where received files end up: Download (default), Download/MOVE IT, or a picked folder. They arrive in Download/MOVE IT and are moved once complete. */
internal object SaveFolder {
    const val REQ = 4711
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

    private fun child(c: Context, t: Uri, parent: Uri, name: String): Uri {
        val kids = D.buildChildDocumentsUriUsingTree(t, D.getDocumentId(parent))
        c.contentResolver.query(kids, arrayOf(D.Document.COLUMN_DOCUMENT_ID, D.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use {
            while (it.moveToNext()) if (it.getString(1) == name) return D.buildDocumentUriUsingTree(t, it.getString(0))
        }
        return D.createDocument(c.contentResolver, parent, D.Document.MIME_TYPE_DIR, name)!!
    }

    /** Download itself needs no picker: the app renames its own finished file. A taken name gets (1), (2)… */
    private fun toDownload(c: Context, from: Uri, rel: String) {
        try {
            val own = if (from.scheme == "file") java.io.File(from.path!!).name
                else c.contentResolver.query(from, arrayOf(android.provider.MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null } ?: return
            val dot = own.lastIndexOf('.')
            fun numbered(n: Int) = if (n == 0) own else if (dot > 0) own.substring(0, dot) + " ($n)" + own.substring(dot) else "$own ($n)"
            if (from.scheme == "file") {
                @Suppress("DEPRECATION") val dir = java.io.File(android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DOWNLOADS), rel)
                dir.mkdirs()
                var n = 0
                while (java.io.File(dir, numbered(n)).exists()) n++
                java.io.File(from.path!!).renameTo(java.io.File(dir, numbered(n)))
            } else for (n in 0..99) {
                val v = android.content.ContentValues()
                v.put(android.provider.MediaStore.MediaColumns.RELATIVE_PATH, "Download/" + if (rel.isEmpty()) "" else "$rel/")
                v.put(android.provider.MediaStore.MediaColumns.DISPLAY_NAME, numbered(n))
                try { if (c.contentResolver.update(from, v, null, null) > 0) return } catch (e: Exception) { }
            }
        } catch (e: Exception) { }   // the file stays in Download/MOVE IT
    }

    @Synchronized fun move(c: Context, from: Uri, name: String, rel: String) {
        val t = tree(c) ?: run { if (!keepInMoveIt(c)) toDownload(c, from, rel); return }
        var made: Uri? = null
        try {
            var dir = D.buildDocumentUriUsingTree(t, D.getTreeDocumentId(t))
            for (p in rel.split('/').filter { it.isNotEmpty() }) dir = child(c, t, dir, p)
            val mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"
            val to = D.createDocument(c.contentResolver, dir, mime, name) ?: return
            made = to
            c.contentResolver.openInputStream(from)!!.use { i -> c.contentResolver.openOutputStream(to)!!.use { o -> i.copyTo(o, 1 shl 18) } }
            if (from.scheme == "file") java.io.File(from.path!!).delete() else c.contentResolver.delete(from, null, null)
        } catch (e: Exception) {   // the file stays in Downloads/MOVE IT
            made?.let { try { D.deleteDocument(c.contentResolver, it) } catch (x: Exception) { } }
        }
    }
}
