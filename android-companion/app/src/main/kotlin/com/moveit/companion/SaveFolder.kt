package com.moveit.companion

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract as D
import android.webkit.MimeTypeMap

/** The folder the person picked for received files. A finished file is copied there from Downloads/MOVE IT; the original is removed only after a full copy. */
internal object SaveFolder {
    const val REQ = 4711
    private fun prefs(c: Context) = c.getSharedPreferences("moveit", Context.MODE_PRIVATE)
    private fun tree(c: Context): Uri? = prefs(c).getString("saveTree", null)?.let { Uri.parse(it) }

    fun set(c: Context, u: Uri?) {
        if (u != null) c.contentResolver.takePersistableUriPermission(u, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION or android.content.Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
        prefs(c).edit().putString("saveTree", u?.toString()).apply()
    }

    fun label(c: Context): String = tree(c)?.let { D.getTreeDocumentId(it).substringAfter(':').ifEmpty { "Storage root" } } ?: "Downloads/MOVE IT"

    private fun child(c: Context, t: Uri, parent: Uri, name: String): Uri {
        val kids = D.buildChildDocumentsUriUsingTree(t, D.getDocumentId(parent))
        c.contentResolver.query(kids, arrayOf(D.Document.COLUMN_DOCUMENT_ID, D.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use {
            while (it.moveToNext()) if (it.getString(1) == name) return D.buildDocumentUriUsingTree(t, it.getString(0))
        }
        return D.createDocument(c.contentResolver, parent, D.Document.MIME_TYPE_DIR, name)!!
    }

    @Synchronized fun move(c: Context, from: Uri, name: String, rel: String) {
        val t = tree(c) ?: return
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
