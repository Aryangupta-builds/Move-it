package com.moveit.companion

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import android.webkit.MimeTypeMap
import java.io.File
import java.io.FileNotFoundException

/**
 * Phase 4a: lets ONE other app (a PDF reader, the gallery) read a received chat file while the user presses Open.
 * Read only, and only files in the "received" folder of Local Chat: no other file of Move It can be reached through it.
 */
class ChatFileProvider : ContentProvider() {
    companion object {
        const val AUTHORITY = "com.moveit.companion.chatfiles"
        fun clipUri(f: File): Uri = Uri.Builder().scheme("content").authority(AUTHORITY).appendPath("clip").appendPath(f.name).build()   // Phase 5: a received clipboard picture (read only)
        fun uriFor(f: File): Uri = Uri.Builder().scheme("content").authority(AUTHORITY).appendPath("received").appendPath(f.name).build()
        fun mime(name: String): String = MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"
    }

    private fun fileOf(uri: Uri): File? {
        val seg = uri.pathSegments
        if (seg.size != 2 || (seg[0] != "received" && seg[0] != "clip")) return null
        val name = seg[1]
        if (name.isEmpty() || name.contains('/') || name.contains("..")) return null
        val dir = if (seg[0] == "clip") File(context!!.cacheDir, "clip") else File(ChatMode.filesRoot(context!!), "received")
        val f = File(dir, name)
        return if (f.isFile && f.canonicalFile.parentFile == dir.canonicalFile) f else null
    }

    // runs at every process start, before any screen or service: leftovers of an incognito session that Android killed are removed here
    override fun onCreate(): Boolean { ChatMode.wipeFiles(context!!); return true }

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        if (mode != "r") throw FileNotFoundException("read only")
        val f = fileOf(uri) ?: throw FileNotFoundException("not found")
        return ParcelFileDescriptor.open(f, ParcelFileDescriptor.MODE_READ_ONLY)
    }

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor? {
        val f = fileOf(uri) ?: return null
        val cols = (projection ?: arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE)).map { it }.toTypedArray()
        val c = MatrixCursor(cols)
        c.addRow(cols.map<String, Any?> { if (it == OpenableColumns.DISPLAY_NAME) f.name else if (it == OpenableColumns.SIZE) f.length() else null })
        return c
    }

    override fun getType(uri: Uri): String? = fileOf(uri)?.let { mime(it.name) }
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?) = 0
    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0
}
