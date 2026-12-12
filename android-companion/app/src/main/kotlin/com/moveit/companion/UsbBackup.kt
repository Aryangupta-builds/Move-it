package com.moveit.companion

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.widget.LinearLayout
import android.widget.ProgressBar
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Settings > "Back up to a USB drive or folder": 1) choose a folder (a USB drive shows up in Android's picker when it is plugged in with an OTG adapter),
 * 2) choose the files (select many), 3) they are copied into a new "MOVE IT Backup" folder there. Nothing is deleted or changed on the phone.
 */
class UsbBackup(private val a: MainActivity) {
    companion object { const val REQ_TREE = 7101; const val REQ_FILES = 7102 }
    private var tree: Uri? = null

    fun start() {
        a.showSheet("Back up to a USB drive or folder", "Plug in the USB drive (OTG adapter or USB-C drive), then choose it in the next screen. Move It only adds a new folder and copies your chosen files into it.",
            listOf(Triple("Choose the drive or folder", true, { open(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_TREE) }), Triple("Cancel", false, { })))
    }

    private fun open(i: Intent, rq: Int) {
        try { @Suppress("DEPRECATION") a.startActivityForResult(i, rq) }
        catch (e: Exception) { a.showSheet("Could not open the chooser", "This phone has no file chooser that can do this.", listOf(Triple("OK", true, { }))) }
    }

    /** true when the result belonged to this feature */
    fun onResult(rq: Int, rs: Int, data: Intent?): Boolean {
        if (rq != REQ_TREE && rq != REQ_FILES) return false
        if (rs != Activity.RESULT_OK || data == null) return true
        if (rq == REQ_TREE) {
            val u = data.data ?: return true
            try { a.contentResolver.takePersistableUriPermission(u, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION) } catch (e: Exception) { }
            tree = u
            a.showSheet("Drive chosen", "Now choose the files to back up. You can select many at once.", listOf(
                Triple("Choose files", true, {
                    open(Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true) }, REQ_FILES)
                }), Triple("Cancel", false, { })))
            return true
        }
        val uris = ArrayList<Uri>()
        val cd = data.clipData
        if (cd != null) { for (i in 0 until cd.itemCount) cd.getItemAt(i).uri?.let { uris.add(it) } } else data.data?.let { uris.add(it) }
        if (uris.isNotEmpty()) copy(uris)
        return true
    }

    private fun copy(uris: List<Uri>) {
        val t = tree ?: return
        val stop = AtomicBoolean(false)
        val bar = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = uris.size; progress = 0 }
        val box = LinearLayout(a).apply { setPadding(a.dp(24), a.dp(8), a.dp(24), 0); addView(bar, LinearLayout.LayoutParams(-1, -2)) }
        val dlg = ChatSheet.Builder(a).setTitle("Backing up").setMessage("Starting...").setView(box).setCancelable(false)
            .setNegativeButton("Stop") { _, _ -> stop.set(true) }.create()
        dlg.show()
        val cr = a.contentResolver
        Thread {
            var ok = 0; var failed = 0; var bytes = 0L
            try {
                val root = DocumentsContract.buildDocumentUriUsingTree(t, DocumentsContract.getTreeDocumentId(t))
                val stamp = SimpleDateFormat("yyyy-MM-dd HHmm", Locale.US).format(Date())
                val dir = DocumentsContract.createDocument(cr, root, DocumentsContract.Document.MIME_TYPE_DIR, "MOVE IT Backup $stamp")
                    ?: throw IllegalStateException("The drive does not allow new folders (it may be read-only).")
                for ((n, u) in uris.withIndex()) {
                    if (stop.get()) break
                    var name = "file"
                    try { cr.query(u, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c -> if (c.moveToFirst() && !c.isNull(0)) name = c.getString(0) } } catch (e: Exception) { }
                    a.runOnUiThread { dlg.setMessage("${n + 1} of ${uris.size}\n$name") }
                    try {
                        val dst = DocumentsContract.createDocument(cr, dir, cr.getType(u) ?: "application/octet-stream", P2p.cleanName(name))
                        if (dst == null) { failed++ } else {
                            cr.openInputStream(u)?.use { ins -> cr.openOutputStream(dst)?.use { outs -> bytes += ins.copyTo(outs) } } ?: run { failed++ }
                            ok++
                        }
                    } catch (e: Exception) { failed++ }
                    a.runOnUiThread { bar.progress = n + 1 }
                }
                a.runOnUiThread { dlg.dismiss(); a.showSheet(if (stop.get()) "Backup stopped" else "Backup finished", "Copied: $ok file(s), ${a.fmtBytes(bytes)}\nFailed: $failed\nFolder on the drive: MOVE IT Backup $stamp", listOf(Triple("Done", true, { }))) }
            } catch (e: Exception) {
                a.runOnUiThread { dlg.dismiss(); a.showSheet("Backup failed", e.message ?: "Unknown error", listOf(Triple("OK", true, { }))) }
            }
        }.start()
    }
}
