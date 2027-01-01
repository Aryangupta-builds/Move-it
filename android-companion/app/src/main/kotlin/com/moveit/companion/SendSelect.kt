package com.moveit.companion

import android.app.Activity
import android.content.ContentResolver
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.text.TextUtils
import android.util.Size
import android.view.DragEvent
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Phase B2: the files and folders chosen on the Send screen. ONE list for the whole Send flow (Windows and Android),
 * so nothing has to be chosen twice when the person goes forward and back. Memory only: it is cleared on Cancel,
 * when the person goes Home, and when a transfer has finished. It does not touch any transfer code.
 */
object SendSelection {
    val items = ArrayList<P2pItem>()

    fun clear() { items.clear() }
    fun totalBytes(): Long = items.sumOf { it.size }

    /** names of the folders that were chosen (a file that came from a folder has rel = "Folder" or "Folder/sub") */
    fun folders(): List<String> = items.filter { it.rel.isNotEmpty() }.map { it.rel.substringBefore('/') }.distinct()

    fun removeFolder(root: String) { items.removeAll { it.rel.isNotEmpty() && it.rel.substringBefore('/') == root } }

    /** "Photo", "Video", "Audio", "Document", "Archive", "App" or "File" - from the file name only */
    fun kindOf(name: String): String = when (name.substringAfterLast('.', "").lowercase()) {
        "jpg", "jpeg", "png", "gif", "webp", "heic", "heif", "bmp", "svg" -> "Photo"
        "mp4", "mkv", "mov", "avi", "webm", "3gp", "m4v" -> "Video"
        "mp3", "m4a", "wav", "flac", "aac", "ogg", "opus" -> "Audio"
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "odt", "csv", "rtf" -> "Document"
        "zip", "rar", "7z", "tar", "gz" -> "Archive"
        "apk" -> "App"
        else -> "File"
    }

    fun kindColour(kind: String): Int = when (kind) {
        "Photo" -> Theme.TILE_PINK
        "Video" -> Theme.TILE_VIOLET
        "Audio" -> Theme.TILE_TEAL
        "Document" -> Theme.TILE_BLUE
        "Archive" -> Theme.TILE_AMBER
        "App" -> Theme.TILE_GREEN
        else -> Theme.stepOff
    }

    /** reads name and size of every uri (can be slow for many files: call it on a worker thread). Second value = files that could not be read. */
    fun readUris(cr: ContentResolver, uris: List<Uri>): Pair<List<P2pItem>, Int> {
        val found = ArrayList<P2pItem>(); var skipped = 0
        for (u in uris) {
            var name = if (u.scheme == "file") u.lastPathSegment ?: "file" else "file"; var size = -1L
            try {
                cr.query(u, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        if (!c.isNull(0)) name = c.getString(0)
                        if (!c.isNull(1)) size = c.getLong(1)
                    }
                }
            } catch (e: Exception) { }
            if (size < 0) { try { cr.openFileDescriptor(u, "r")?.use { size = it.statSize } } catch (e: Exception) { } }
            if (size < 0) { skipped++; continue }
            found.add(P2pItem("other", P2p.cleanName(name), "", size, uri = u))
        }
        return Pair(found, skipped)
    }

    /** every file inside a folder chosen with the system folder chooser (also in sub-folders), with its folder path. Worker thread. */
    fun readTree(cr: ContentResolver, tree: Uri): Pair<List<P2pItem>, Int> {
        val found = ArrayList<P2pItem>(); var skipped = 0
        fun walk(docId: String, rel: String) {
            val kids = DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
            try {
                cr.query(kids, arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME, DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED), null, null, null)?.use { c ->
                    while (c.moveToNext()) {
                        val id = c.getString(0) ?: continue
                        val nm = c.getString(1) ?: "file"
                        if (c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR) { walk(id, if (rel.isEmpty()) nm else "$rel/$nm"); continue }
                        val size = if (c.isNull(3)) -1L else c.getLong(3)
                        if (size < 0 || found.size >= P2p.MAX_ITEMS) { skipped++; continue }
                        found.add(P2pItem("other", P2p.cleanName(nm), rel, size, if (c.isNull(4)) 0L else c.getLong(4), uri = DocumentsContract.buildDocumentUriUsingTree(tree, id)))
                    }
                }
            } catch (e: Exception) { skipped++ }
        }
        try {
            val rootId = DocumentsContract.getTreeDocumentId(tree)
            var rootName = "Folder"
            cr.query(DocumentsContract.buildDocumentUriUsingTree(tree, rootId), arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst() && !c.isNull(0)) rootName = P2p.cleanName(c.getString(0))
            }
            walk(rootId, rootName)
        } catch (e: Exception) { skipped++ }
        return Pair(found, skipped)
    }

    /** adds items that are not in the list yet (same uri = same file). Returns how many were left out because of the item limit. Main thread. */
    fun merge(found: List<P2pItem>): Int {
        val have = HashSet<String>()
        for (i in items) i.uri?.let { have.add(it.toString()) }
        var over = 0
        for (f in found) {
            val key = f.uri?.toString()
            if (key != null && !have.add(key)) continue
            if (items.size >= P2p.MAX_ITEMS) { over++; continue }
            items.add(f)
        }
        return over
    }
}

/**
 * Phase B2: the Send file-selection screen (native Views, built into [host]). Used by the first Send screen and by the phone-to-phone flow.
 * Shows what is selected (count, total size, folders, every file with type and size), Add files / Add folder, Remove, Clear all, Continue and Cancel.
 * It only edits [SendSelection]; Continue hands the list to [onContinue].
 */
class SendSelectUi(
    private val a: MainActivity,
    private val host: LinearLayout,
    private val onContinue: (List<P2pItem>) -> Unit,
    private val onCancel: () -> Unit,
    private val onMigration: (() -> Unit)? = null
) {
    private var root: LinearLayout? = null
    private var hintV: TextView? = null
    private var loading = false

    fun build() {
        current = this
        val r = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        root = r
        host.addView(r, LinearLayout.LayoutParams(-1, -2))
        host.setOnDragListener { _, ev -> onDrop(ev) }   // drag and drop from another app (split-screen) still works
        draw()
    }

    private fun plural(n: Int, one: String, many: String) = if (n == 1) "$n $one" else "$n $many"

    private fun draw() {
        val r = root ?: return
        r.removeAllViews()
        val items = SendSelection.items
        r.addView(a.label(if (items.isEmpty()) "Choose what to send, then pick the device that receives it." else "These stay selected while you choose the device.", 14f, Theme.grey), a.lp(top = 4, bottom = 16))
        if (items.isEmpty()) drawEmpty(r) else drawSelected(r)
        val hint = a.label("", 13f, Theme.warn).apply { visibility = View.GONE }
        hintV = hint
        r.addView(hint, a.lp(top = 8))
        // the one action: it hands the list to the device search. With files chosen it also says how much goes along.
        val go = if (items.isEmpty()) "Choose device" else "Choose device  \u2022  " + plural(items.size, "file", "files") + ", " + a.fmtBytes(SendSelection.totalBytes())
        r.addView(a.primaryButton(go) {
            if (SendSelection.items.isEmpty()) say("Select at least one file or folder first.") else if (loading) say("Still reading the folder. Wait a moment.") else onContinue(ArrayList(SendSelection.items))
        }.apply { if (items.isEmpty()) alpha = 0.6f })
        if (items.isNotEmpty()) r.addView(a.ghostButton("Clear all") { SendSelection.clear(); draw() })
        r.addView(a.ghostButton("Cancel") {
            if (SendSelection.items.isEmpty()) onCancel()
            else a.showSheet("Discard the chosen files?", "The list of chosen files is cleared and you go back to the start.",
                listOf(Triple("Discard", true, { onCancel() }), Triple("Keep choosing", false, { })), danger = true)
        })
        val mig = onMigration
        if (mig != null) r.addView(a.ghostButton("Complete data migration instead") {
            if (SendSelection.items.isEmpty()) mig()
            else a.showSheet("Move everything instead?", "The files you chose here are cleared.",
                listOf(Triple("Continue", true, { mig() }), Triple("Keep my files", false, { })))
        })
    }

    private fun say(t: String, ok: Boolean = false) {
        val h = hintV ?: return
        h.text = t; h.setTextColor(if (ok) Theme.grey else Theme.warn); h.visibility = if (t.isEmpty()) View.GONE else View.VISIBLE
    }

    /** the dashed drop area: a soft accent fill and a dashed accent outline */
    private fun dashedBox(radiusDp: Int): GradientDrawable = GradientDrawable().apply {
        cornerRadius = a.dp(radiusDp).toFloat()
        setColor((Theme.acc and 0x00FFFFFF) or 0x12000000)
        setStroke(a.dp(2), (Theme.acc and 0x00FFFFFF) or 0x66000000, a.dp(8).toFloat(), a.dp(6).toFloat())
    }

    // nothing chosen yet: one calm hero card with the two ways to choose (files, a folder)
    private fun drawEmpty(r: LinearLayout) {
        val hero = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER
            setPadding(a.dp(22), a.dp(30), a.dp(22), a.dp(24))
            background = dashedBox(Theme.R_BIG)
            contentDescription = "Choose files or a folder to send"
        }
        val badge = FrameLayout(a).apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor((Theme.acc and 0x00FFFFFF) or 0x2A000000) }
            addView(GlyphIcon(a, "upload").apply { tint = Theme.acc }, FrameLayout.LayoutParams(a.dp(34), a.dp(34), Gravity.CENTER))
        }
        hero.addView(badge, a.lp(76, 76, bottom = 14).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        hero.addView(a.label("Pick what to send", 20f, Theme.ink, true).apply { gravity = Gravity.CENTER }, a.lp())
        hero.addView(a.label("Photos, videos, music, documents, or a whole folder.", 13f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 6, bottom = 8))
        val btns = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
        btns.addView(a.primaryButton("Select files") { addFiles() }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
        btns.addView(a.ghostButton("Select folder") { addFolder() }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
        hero.addView(btns, a.lp())
        if (a.tablet) hero.addView(a.label("You can also drag files in from another app in split-screen.", 12f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 12))
        r.addView(hero, a.lp(bottom = 8))
        a.popIn(listOf<View>(hero))
    }

    // something chosen: the summary and the add buttons, then the list (side by side on a wide screen, stacked on a phone)
    private fun drawSelected(r: LinearLayout) {
        val items = SendSelection.items
        val folders = SendSelection.folders()
        val left = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        val right = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }

        val sum = a.section()
        sum.addView(a.label(plural(items.size, "file", "files"), 26f, Theme.ink, true))
        sum.addView(a.label(a.fmtBytes(SendSelection.totalBytes()) + " in total", 14f, Theme.grey), a.lp(top = 2))
        if (folders.isNotEmpty()) sum.addView(a.label("including " + plural(folders.size, "folder", "folders"), 13f, Theme.grey), a.lp(top = 2))
        val add = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
        add.addView(a.ghostButton("Add files") { addFiles() }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
        add.addView(a.ghostButton("Add folder") { addFolder() }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
        sum.addView(add, a.lp(top = 6))
        left.addView(sum, a.lp(bottom = 12))

        val list = a.section()
        list.addView(a.label("Selected", 15f, Theme.ink, true))
        for (f in folders) {
            val inside = items.filter { it.rel.isNotEmpty() && it.rel.substringBefore('/') == f }
            list.addView(entry(a.tileIcon("folder", Theme.TILE_AMBER), f, "Folder  \u2022  " + plural(inside.size, "file", "files") + "  \u2022  " + a.fmtBytes(inside.sumOf { it.size }), "Remove folder $f") {
                SendSelection.removeFolder(f); draw()
            }, a.lp(top = 10))
        }
        val singles = items.filter { it.rel.isEmpty() }
        var shown = 0
        for (item in singles) {
            if (shown >= LIST_MAX) break
            val kind = SendSelection.kindOf(item.name)
            list.addView(entry(fileTile(item, kind, shown < THUMBS), item.name, kind + "  \u2022  " + a.fmtBytes(item.size), "Remove " + item.name) {
                SendSelection.items.remove(item); draw()
            }, a.lp(top = 10))
            shown++
        }
        if (singles.size > LIST_MAX) list.addView(a.label("Showing the first $LIST_MAX files. All " + singles.size + " will be sent.", 12f, Theme.grey), a.lp(top = 12))
        right.addView(list)

        val two = AdaptiveRow(a, 840, 24)
        two.addView(left); two.addView(right)
        r.addView(two, a.lp(bottom = 4))
    }

    /** one rounded row: tile (thumbnail or type), name (middle cut), "Type, size", remove button (48 dp touch target) */
    private fun entry(tile: View, name: String, sub: String, removeDesc: String, remove: () -> Unit): View {
        val row = LinearLayout(a).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            setPadding(a.dp(10), a.dp(8), a.dp(2), a.dp(8))
            background = GradientDrawable().apply { cornerRadius = a.dp(16).toFloat(); setColor(Theme.field) }
        }
        row.addView(tile, LinearLayout.LayoutParams(a.dp(48), a.dp(48)).also { it.marginEnd = a.dp(12) })
        val tx = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        tx.addView(a.label(name, 14f, Theme.ink, true).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.MIDDLE })
        tx.addView(a.label(sub, 12f, Theme.grey).apply { maxLines = 1; ellipsize = TextUtils.TruncateAt.END })
        row.addView(tx, LinearLayout.LayoutParams(0, -2, 1f))
        row.addView(FrameLayout(a).apply {
            contentDescription = removeDesc; isClickable = true; setOnClickListener { remove() }
            addView(GlyphIcon(a, "close").apply { tint = Theme.grey }, FrameLayout.LayoutParams(a.dp(18), a.dp(18), Gravity.CENTER))
        }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
        return row
    }

    /** coloured tile with the file ending; a picture or video frame replaces it when Android can make one (first few rows only) */
    private fun fileTile(item: P2pItem, kind: String, thumb: Boolean): View {
        val ext = item.name.substringAfterLast('.', "").take(4).uppercase()
        val frame = FrameLayout(a).apply { background = GradientDrawable().apply { cornerRadius = a.dp(10).toFloat(); setColor(SendSelection.kindColour(kind)) } }
        val tag = TextView(a).apply { text = if (ext.isEmpty()) "FILE" else ext; textSize = 11f; setTextColor(android.graphics.Color.WHITE); setTypeface(null, Typeface.BOLD); gravity = Gravity.CENTER }
        frame.addView(tag, FrameLayout.LayoutParams(-1, -1))
        val u = item.uri
        if (thumb && u != null && Build.VERSION.SDK_INT >= 29 && (kind == "Photo" || kind == "Video")) {
            val img = ImageView(a).apply { scaleType = ImageView.ScaleType.CENTER_CROP; clipToOutline = true; background = GradientDrawable().apply { cornerRadius = a.dp(10).toFloat() } }
            frame.addView(img, FrameLayout.LayoutParams(-1, -1))
            Thread {
                try {
                    val bmp: Bitmap = a.contentResolver.loadThumbnail(u, Size(144, 144), null)
                    a.runOnUiThread { if (img.isAttachedToWindow) { img.setImageBitmap(bmp); tag.visibility = View.GONE } }
                } catch (e: Exception) { }
            }.also { it.isDaemon = true }.start()
        }
        return frame
    }

    private fun addFiles() {
        try {
            val i = Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*"; putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true) }
            @Suppress("DEPRECATION")
            a.startActivityForResult(i, REQ_FILES)
        } catch (e: Exception) { say("No file chooser was found on this ${a.deviceWord}.") }
    }

    private fun addFolder() {
        try {
            @Suppress("DEPRECATION")
            a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_TREE)
        } catch (e: Exception) { say("No folder chooser was found on this ${a.deviceWord}.") }
    }

    /** called by MainActivity.onActivityResult for REQ_FILES / REQ_TREE */
    fun onResult(rq: Int, rs: Int, data: Intent?) {
        if (rs != Activity.RESULT_OK || data == null) return
        if (rq == REQ_FILES) {
            val uris = ArrayList<Uri>()
            val cd = data.clipData
            if (cd != null) { for (i in 0 until cd.itemCount) uris.add(cd.getItemAt(i).uri) } else { data.data?.let { uris.add(it) } }
            readInBackground("Reading the files\u2026") { SendSelection.readUris(a.contentResolver, uris) }
        } else if (rq == REQ_TREE) {
            val tree = data.data ?: return
            try { a.contentResolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (e: Exception) { }
            readInBackground("Reading the folder\u2026") {
                val res = SendSelection.readTree(a.contentResolver, tree)
                if (res.first.isEmpty() && res.second == 0) Pair(res.first, -1) else res   // -1 = the folder has no files
            }
        }
    }

    private fun readInBackground(msg: String, work: () -> Pair<List<P2pItem>, Int>) {
        loading = true; say(msg, true)
        Thread {
            val res = try { work() } catch (e: Exception) { Pair(emptyList<P2pItem>(), 1) }
            a.runOnUiThread {
                loading = false
                if (current !== this) return@runOnUiThread
                val over = SendSelection.merge(res.first)
                draw()
                val skipped = res.second
                if (skipped < 0) say("That folder has no files.")
                else if (over > 0) say("Only " + P2p.MAX_ITEMS + " items can be sent at once. $over item(s) were left out.")
                else if (skipped > 0) say("$skipped item(s) skipped: unreadable, still in the cloud (not on this ${a.deviceWord}), or empty.")
                else if (res.first.isEmpty()) say("Nothing new was added.")
            }
        }.also { it.isDaemon = true }.start()
    }

    private fun onDrop(ev: DragEvent): Boolean {
        val r = root
        if (r == null || !r.isAttachedToWindow) return false   // another page is on screen now
        when (ev.action) {
            DragEvent.ACTION_DRAG_STARTED -> return ev.clipDescription != null
            DragEvent.ACTION_DROP -> {
                val cd = ev.clipData ?: return false
                try { a.requestDragAndDropPermissions(ev) } catch (e: Exception) { }
                val uris = ArrayList<Uri>()
                for (i in 0 until cd.itemCount) cd.getItemAt(i).uri?.let { uris.add(it) }
                if (uris.isNotEmpty()) readInBackground("Reading the files\u2026") { SendSelection.readUris(a.contentResolver, uris) }
                return true
            }
        }
        return true
    }

    companion object {
        const val REQ_FILES = 8101
        const val REQ_TREE = 8102
        private const val LIST_MAX = 100   // single files drawn in the list (a folder is one line)
        private const val THUMBS = 20      // rows that try to load a picture
        /** the screen that is on show right now (null when none): the picker results go there. Cleared in MainActivity.onDestroy. */
        @Volatile var current: SendSelectUi? = null
    }
}
