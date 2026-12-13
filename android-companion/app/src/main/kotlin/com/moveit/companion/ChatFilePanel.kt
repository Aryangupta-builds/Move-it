package com.moveit.companion

import android.app.Activity
import android.content.ClipData
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.Outline
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.view.DragEvent
import android.view.Gravity
import android.view.View
import android.view.ViewOutlineProvider
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import java.io.File

/**
 * Local Chat, files on Android (Phase 6D, bubbles in Phase 4a): document picker, drag and drop, progress, accept, cancel, retry, Open and Save. The list lives in memory.
 * Every file is a bubble aligned by sender: a picture shows as a thumbnail (tap = full screen), any other file as a card with a type icon, name and size.
 * A one-view picture is never shown as a thumbnail.
 */
internal object ChatFilePanel {
    const val REQ_PICK = 4601
    const val REQ_SAVE = 4602
    const val REQ_FOLDER = 4603
    const val REQ_PICK_OV = 4604
    private var cleaned = false
    private class Row(val peer: String, val id: String, val incoming: Boolean) {
        var name = ""; var state = ""; var done = 0L; var size = 0L
        var file: File? = null   // outgoing: our private copy of the chosen document
        var oneView = false      // Phase 8E: a picture that is kept sealed and shown once inside Move It
        var bar: ProgressBar? = null
        val ts = System.currentTimeMillis()   // when this device first heard of the file: the time under the bubble
        var thumb: Bitmap? = null             // a small picture for the bubble (never for a one-view picture)
        var thumbTried = false
        var preview: Bitmap? = null           // first page of a PDF or a frame of a video (never for a one-view picture)
        var pages = 0                         // page count of a PDF
        var previewTried = false
    }
    private val rows = LinkedHashMap<String, Row>()   // main thread only
    private val main = Handler(Looper.getMainLooper())
    private var box: LinearLayout? = null
    private var act: MainActivity? = null
    private var peer = ""
    private var saving: File? = null

    fun listen() {
        if (ChatFileTransfer.onChange == null) ChatFileTransfer.onChange = { p, id, n, d, s, st -> main.post { changed(p, id, n, d, s, st) } }
    }

    private fun changed(p: String, id: String, name: String, done: Long, size: Long, state: String) {
        val fresh = rows["$p/$id"] == null
        val r = rows["$p/$id"] ?: if (state == "offered" || state == "waiting") Row(p, id, state == "offered").also { it.oneView = ChatFileTransfer.isOneView(p, id); rows["$p/$id"] = it } else return
        val redraw = r.state != state
        if (name.isNotEmpty()) r.name = name
        if (state != "cancelled" && state != "failed") { r.done = done; r.size = size }
        r.state = state
        // a photo is fetched at once (up to 25 MB); saving it to the phone stays the person's choice
        if (fresh && state == "offered" && isImage(r.name) && size in 1L..25L * 1024 * 1024) act?.let { fetch(it, r) }
        if (state == "sent" && !(isImage(r.name) && !r.oneView)) r.file?.delete()   // only our copy, never the original; a sent picture keeps it (app cache, removed after a day) for its thumbnail and full view
        if (redraw) draw() else r.bar?.progress = percent(r)
    }

    private fun fetch(a: MainActivity, r: Row) {
        Thread {
            val ok = try { ChatFileTransfer.accept(r.peer, r.id, root(a))?.let { a.runOnUiThread { ChatEngine.holdForFiles(a) }; ChatEngine.sendFileFrame(r.peer, it) } == true } catch (e: Exception) { false }
            if (!ok) toast(a, "Not received: check the connection and the free space.")
        }.start()
    }

    private fun percent(r: Row) = if (r.size > 0) (100.0 * r.done / r.size).toInt() else 0
    private fun root(a: Activity) = ChatMode.filesRoot(a)
    fun forgetAll() { main.post { rows.clear(); box?.removeAllViews() } }
    private fun toast(a: Activity, t: String) = a.runOnUiThread { Toast.makeText(a, t, Toast.LENGTH_LONG).show() }

    fun add(a: MainActivity, parent: LinearLayout, deviceId: String) {
        listen()
        if (!cleaned) {   // our own temporary files only
            cleaned = true
            val day = 86_400_000L; val now = System.currentTimeMillis()
            ChatMode.sendDir(a).listFiles()?.filter { now - it.lastModified() > day }?.forEach { it.deleteRecursively() }
            File(root(a), "parts").listFiles()?.filter { now - it.lastModified() > 7 * day }?.forEach { it.delete() }
        }
        act = a; peer = deviceId
        val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        box = list
        parent.addView(list, a.lp(top = 12))
        parent.setOnDragListener { _, e ->
            if (e.action == DragEvent.ACTION_DROP) e.clipData?.let { clip ->
                val permission = a.requestDragAndDropPermissions(e)
                send(a, deviceId, uris(clip).filter { it.scheme == "content" }) { permission?.release() }
            }
            true
        }
        draw()
        val dir = root(a)
        Thread {   // one-view pictures that arrived earlier and were not opened yet (the list is read from the sealed notes)
            val waiting = ChatOneViewFiles.list(dir, deviceId)
            main.post {
                for (m in waiting) rows.getOrPut("$deviceId/${m.id}") {
                    Row(deviceId, m.id, true).also { it.name = m.name; it.state = "received"; it.done = m.size; it.size = m.size; it.oneView = true }
                }
                if (peer == deviceId) draw()
            }
        }.start()
    }

    /** a cleared or removed chat: its file bubbles go too (the files already saved stay) */
    fun forget(deviceId: String) { rows.keys.removeAll { it.startsWith("$deviceId/") }; if (peer == deviceId) draw() }

    fun pickFiles(a: MainActivity, type: String = "*/*") = a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType(type).putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true), REQ_PICK)
    fun pickFolder(a: MainActivity) = a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_FOLDER)
    fun pickOneView(a: MainActivity) = a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("image/*"), REQ_PICK_OV)
    fun hostingTime(a: MainActivity) = chooseDefault(a)

    private val times = arrayOf("Until this transfer finishes", "15 minutes", "30 minutes", "1 hour", "2 hours", "Until I stop it")
    private val minutes = intArrayOf(-1, 15, 30, 60, 120, 0)
    private fun prefs(a: Activity) = a.getSharedPreferences("moveit_chat_bg", 0)

    /** asks (or uses the default) how long to keep hosting, then runs [go]. A hosting time that is already running is never changed here. */
    private fun withTime(a: MainActivity, cancel: () -> Unit, go: () -> Unit) {
        fun use(i: Int) {
            if (minutes[i] >= 0) ChatEngine.startBackground(a, minutes[i])?.let { toast(a, it) }
            go()
        }
        val saved = prefs(a).getInt("send", -1)
        if (ChatEngine.backgroundActive && ChatEngine.backgroundUntil != 1L) go()
        else if (saved in times.indices) use(saved)
        else ChatSheet.Builder(a).setTitle("Keep hosting for how long?").setItems(times) { _, i -> use(i) }
            .setNegativeButton("Cancel") { d, _ -> d.cancel() }.setOnCancelListener { cancel() }.show()
    }

    private fun chooseDefault(a: MainActivity) {
        ChatSheet.Builder(a).setTitle("When I send files")
            .setSingleChoiceItems(arrayOf("Ask every time") + times, prefs(a).getInt("send", -1) + 1) { d, i -> prefs(a).edit().putInt("send", i - 1).apply(); d.dismiss() }
            .setNeutralButton("Battery settings") { _, _ ->   // the person decides there; some phones stop background work without it
                try { a.startActivity(Intent(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (e: Exception) { toast(a, "Open the phone's battery settings for Move It.") }
            }
            .setNegativeButton("Close", null).show()
    }

    private fun uris(clip: ClipData) = (0 until clip.itemCount).mapNotNull { clip.getItemAt(it).uri }

    fun onResult(a: MainActivity, rq: Int, rs: Int, data: Intent?) {
        val ok = rs == Activity.RESULT_OK && data != null
        if (rq == REQ_PICK && ok) send(a, peer, data!!.clipData?.let { uris(it) } ?: listOfNotNull(data.data)) {}
        if (rq == REQ_FOLDER && ok) data!!.data?.let { tree -> val to = peer; withTime(a, {}) { sendFolder(a, to, tree) } }
        if (rq == REQ_PICK_OV && ok) data!!.data?.let { pic -> val to = peer; withTime(a, {}) { sendOneView(a, to, pic) } }
        if (rq == REQ_SAVE) {
            val from = saving; saving = null
            val to = data?.data
            if (!ok || from == null || to == null) return
            Thread {
                try { a.contentResolver.openOutputStream(to)!!.use { out -> from.inputStream().use { it.copyTo(out) } }; toast(a, "Saved.") }
                catch (e: Exception) { toast(a, "Could not save the file.") }
            }.start()
        }
    }

    private fun send(a: MainActivity, to: String, list: List<Uri>, after: () -> Unit) {
        withTime(a, after) { Thread {
            for (u in list) {
                try {
                    var name = "file"
                    a.contentResolver.query(u, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) name = it.getString(0) ?: name }
                    val dir = File(ChatMode.sendDir(a), java.util.UUID.randomUUID().toString()).apply { mkdirs() }
                    val copy = File(dir, ChatFiles.safeName(name))
                    a.contentResolver.openInputStream(u)!!.use { s -> copy.outputStream().use { s.copyTo(it) } }
                    offer(a, to, copy)
                } catch (e: Exception) { toast(a, "Could not read a file (is there enough free space?).") }
            }
            after()
        }.start() }
    }

    /**
     * a picture sent as ONE-VIEW (Phase 8E): the other device keeps it sealed and shows it once inside Move It. Only a picture (JPEG, PNG, GIF, BMP, WebP) up to 20 MB, and only to a device that
     * understands it (an older version would save it as a normal file, so it is not offered one). The original picture on this phone is never changed or deleted: only a private copy is sent.
     */
    private fun sendOneView(a: MainActivity, to: String, u: Uri) {
        Thread {
            var dir: File? = null
            try {
                var name = "picture"
                a.contentResolver.query(u, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) name = it.getString(0) ?: name }
                if (!ChatOneViewFiles.isImageName(name)) { toast(a, "Only pictures (JPG, PNG, GIF, BMP, WebP) can be sent as one-view."); return@Thread }
                dir = File(ChatMode.sendDir(a), java.util.UUID.randomUUID().toString()).apply { mkdirs() }
                val copy = File(dir, ChatFiles.safeName(name))
                var total = 0L
                a.contentResolver.openInputStream(u)!!.use { s -> copy.outputStream().use { o ->
                    val buf = ByteArray(ChatFiles.CHUNK)
                    while (total <= ChatOneViewFiles.MAX_BYTES) { val n = s.read(buf); if (n < 0) break; o.write(buf, 0, n); total += n }
                } }
                if (total == 0L) { toast(a, "That picture cannot be read."); dir.deleteRecursively(); return@Thread }
                if (total > ChatOneViewFiles.MAX_BYTES) { toast(a, "A one-view picture can be at most 20 MB."); dir.deleteRecursively(); return@Thread }
                val head = ByteArray(16)
                val got = copy.inputStream().use { it.read(head) }
                if (got < 12 || !ChatOneViewFiles.looksLikeImage(head)) { toast(a, "That is not a picture Move It can show."); dir.deleteRecursively(); return@Thread }
                if (!ChatEngine.peerHasCap(to, "fov1")) {
                    toast(a, "That device is not connected, or it runs an older Move It that cannot keep a picture as one-view (it would save it as a normal file). Update Move It on it, then try again. Nothing was sent.")
                    dir.deleteRecursively(); return@Thread
                }
                offer(a, to, copy, true)
            } catch (e: Exception) { dir?.deleteRecursively(); toast(a, "Could not read the picture (is there enough free space?).") }
        }.start()
    }

    /** packs the chosen folder into a temporary .zip and offers it */
    private fun sendFolder(a: MainActivity, to: String, tree: Uri) {
        Thread {
            try {
                val dc = android.provider.DocumentsContract.Document.COLUMN_DOCUMENT_ID
                val nameCol = android.provider.DocumentsContract.Document.COLUMN_DISPLAY_NAME
                val typeCol = android.provider.DocumentsContract.Document.COLUMN_MIME_TYPE
                val rootId = android.provider.DocumentsContract.getTreeDocumentId(tree)
                val name = ChatFiles.safeName(rootId.substringAfterLast('/').substringAfterLast(':').ifEmpty { "folder" } + ".zip")
                val dir = File(ChatMode.sendDir(a), java.util.UUID.randomUUID().toString()).apply { mkdirs() }
                val copy = File(dir, name)
                java.util.zip.ZipOutputStream(copy.outputStream().buffered()).use { zip ->
                    fun walk(id: String, prefix: String, depth: Int) {
                        if (depth > 64) throw java.io.IOException("Too deep")
                        val kids = android.provider.DocumentsContract.buildChildDocumentsUriUsingTree(tree, id)
                        a.contentResolver.query(kids, arrayOf(dc, nameCol, typeCol), null, null, null)!!.use { q ->
                            while (q.moveToNext()) {
                                val child = q.getString(0); val entry = prefix + ChatFiles.safeName(q.getString(1))
                                if (q.getString(2) == android.provider.DocumentsContract.Document.MIME_TYPE_DIR) walk(child, "$entry/", depth + 1)
                                else {
                                    zip.putNextEntry(java.util.zip.ZipEntry(entry))
                                    a.contentResolver.openInputStream(android.provider.DocumentsContract.buildDocumentUriUsingTree(tree, child))!!.use { it.copyTo(zip) }
                                    zip.closeEntry()
                                }
                            }
                        }
                    }
                    walk(rootId, "", 0)
                }
                offer(a, to, copy)
            } catch (e: Exception) { toast(a, "Could not pack the folder (check the free space).") }
        }.start()
    }

    /** off the main thread */
    private fun offer(a: MainActivity, to: String, copy: File, oneView: Boolean = false) {
        if (ChatEngine.filesBlocked(a, to)) {   // over remote access with files off (Phase 9B+): nothing is offered
            toast(a, "Files are not sent over remote access (it is slow and uses internet data). Turn on \"Allow files over remote access\" in Remote access, or use the same local network. Nothing was sent.")
            return
        }
        val frame = ChatFileTransfer.offer(to, copy, oneView)
        val id = frame.getString("id")
        main.post {
            if (android.os.Build.VERSION.SDK_INT >= 33 && a.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED)
                a.requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 31)   // progress and Cancel are in the notification
            ChatEngine.holdForFiles(a)
        }
        main.post { changed(to, id, copy.name, 0, copy.length(), "waiting"); rows["$to/$id"]?.file = copy }
        if (!ChatEngine.sendFileFrame(to, frame)) {
            main.post { changed(to, id, "", 0, 0, "failed") }
            toast(a, "The device is not connected. Open the chat on both devices.")
        }
    }

    /** a one-view PICTURE: asks, then [ChatOneViewFiles.take] erases the sealed copy BEFORE the picture is shown from memory. It is never written to a folder or a temporary file. */
    private fun openOnce(a: MainActivity, r: Row) {
        ChatSheet.Builder(a).setTitle("Open this one-view picture?")
            .setMessage("You can see this picture only once. When it opens, the sealed copy is erased from this phone, so nobody can open it again in Move It. It is shown from memory only: nothing is saved as a file.\n\nScreenshots are blocked where Android allows it. Someone can still photograph the screen.")
            .setPositiveButton("Open") { _, _ ->
                Thread {
                    val taken = ChatOneViewFiles.take(root(a), r.peer, r.id)
                    var bmp: android.graphics.Bitmap? = null
                    var anim: android.graphics.drawable.Drawable? = null
                    var keep: ByteArray? = null
                    if (taken != null) {
                        val bytes = taken.first
                        if (isAnimatedKind(bytes)) anim = decodeAnimated(bytes)
                        if (anim != null) keep = bytes   // an animation reads its frames from these bytes while it plays: they are zeroed when the window closes
                        else { bmp = decode(bytes); java.util.Arrays.fill(bytes, 0) }   // the encoded bytes are dropped; only what is on screen is left
                    }
                    a.runOnUiThread {
                        if (taken == null) toast(a, "This picture was already opened, it has expired, or this phone could not erase it (then nothing is shown: try again).")
                        else if (bmp == null && anim == null) toast(a, "The picture could not be shown. It has been erased from this phone, so ask the sender to send it again.")
                        else showPicture(a, bmp, anim, keep)
                        draw()
                    }
                }.start()
            }.setNegativeButton("Not now", null).show()
    }

    private fun isAnimatedKind(b: ByteArray) = b.size >= 12 && ((b[0] == 'G'.code.toByte() && b[1] == 'I'.code.toByte() && b[2] == 'F'.code.toByte()) ||
        (b[0] == 'R'.code.toByte() && b[8] == 'W'.code.toByte() && b[9] == 'E'.code.toByte() && b[10] == 'B'.code.toByte() && b[11] == 'P'.code.toByte()))

    /** Android 9 and newer play an animated GIF or WebP; older phones show the first frame (null here). Reduced like [decode] so it cannot use up the memory of the phone. */
    private fun decodeAnimated(bytes: ByteArray): android.graphics.drawable.Drawable? = try {
        if (android.os.Build.VERSION.SDK_INT < 28) null else {
            val src = android.graphics.ImageDecoder.createSource(java.nio.ByteBuffer.wrap(bytes))
            android.graphics.ImageDecoder.decodeDrawable(src) { dec, info, _ ->
                var sample = 1
                while (info.size.width / sample > 1536 || info.size.height / sample > 1536) sample *= 2
                if (sample > 1) dec.setTargetSampleSize(sample)
            }
        }
    } catch (e: Exception) { null } catch (e: OutOfMemoryError) { null }

    /** decodes at a screen-friendly size (a very large picture is reduced) so it cannot use up the memory of the phone; null when it cannot be decoded */
    private fun decode(bytes: ByteArray): android.graphics.Bitmap? = try {
        val bounds = android.graphics.BitmapFactory.Options().apply { inJustDecodeBounds = true }
        android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) null else {
            var sample = 1
            while (bounds.outWidth / sample > 2048 || bounds.outHeight / sample > 2048) sample *= 2
            android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size, android.graphics.BitmapFactory.Options().apply { inSampleSize = sample })
        }
    } catch (e: Exception) { null } catch (e: OutOfMemoryError) { null }

    // the window of the dialog is marked secure: Android then blocks screenshots, screen recording and the preview in the recent apps list (not on every device or with every tool).
    // The picture (and the bytes an animation needs) are released when the dialog goes away.
    private fun showPicture(a: MainActivity, bmp: android.graphics.Bitmap?, anim: android.graphics.drawable.Drawable?, keep: ByteArray?) {
        val img = android.widget.ImageView(a).apply {
            if (anim != null) setImageDrawable(anim) else setImageBitmap(bmp)
            adjustViewBounds = true; scaleType = android.widget.ImageView.ScaleType.FIT_CENTER; maxHeight = a.dp(420)
            contentDescription = "One-view picture"
        }
        val note = TextView(a).apply { text = "Screenshots of this screen are blocked where Android allows it. Someone can still photograph the screen."; textSize = 12f; setPadding(a.dp(20), a.dp(8), a.dp(20), a.dp(8)) }
        val body = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; addView(img); addView(note) }
        val dlg = ChatSheet.Builder(a).setTitle("One-view picture").setView(body).setPositiveButton("Close", null).create()
        dlg.window?.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
        dlg.setOnDismissListener {
            if (android.os.Build.VERSION.SDK_INT >= 28 && anim is android.graphics.drawable.AnimatedImageDrawable) anim.stop()
            img.setImageDrawable(null); bmp?.recycle()
            if (keep != null) java.util.Arrays.fill(keep, 0)
        }
        dlg.show()
        if (android.os.Build.VERSION.SDK_INT >= 28 && anim is android.graphics.drawable.AnimatedImageDrawable) anim.start()
    }

    // ---------- bubbles (Phase 4a) ----------
    private val SENT = 0xFF2B6FEA.toInt()
    private val pictureKinds = setOf("jpg", "jpeg", "png", "gif", "webp", "bmp", "heic", "heif")
    private val riskyKinds = setOf("apk", "exe", "bat", "cmd", "msi", "scr", "vbs", "js", "ps1", "jar", "com", "lnk")
    private fun isImage(name: String) = name.substringAfterLast('.', "").lowercase() in pictureKinds

    private fun maxBubble(a: MainActivity) = minOf(a.dp(536), ((a.resources.displayMetrics.widthPixels - if (a.chat.wide()) a.dp(376) else 0) * 0.78f).toInt())

    /** the newest received file with this name (a repeat is saved as "name (2)") */
    private fun receivedFile(a: Activity, r: Row): File? {
        val dot = r.name.lastIndexOf('.').let { if (it < 0) r.name.length else it }
        val same = Regex(Regex.escape(r.name.substring(0, dot)) + "( \\(\\d+\\))?" + Regex.escape(r.name.substring(dot)))
        return File(root(a), "received").listFiles()?.filter { same.matches(it.name) && it.length() == r.size }?.maxByOrNull { it.lastModified() }
    }

    /** the picture of a bubble on this phone: the received file, or our own private copy of what we sent */
    private fun pictureFile(a: Activity, r: Row): File? = (if (r.incoming) (if (r.state == "received") receivedFile(a, r) else null) else r.file)?.takeIf { it.isFile }

    private fun loadThumb(a: MainActivity, r: Row) {
        val f = pictureFile(a, r) ?: return
        r.thumbTried = true
        Thread {
            val bmp = ChatFileViewer.decode(f, 640)
            main.post { r.thumb = bmp; if (peer == r.peer) draw() }
        }.start()
    }

    private val videoKinds = setOf("mp4", "mov", "mkv", "webm", "3gp", "m4v", "avi")
    private fun previewable(name: String) = name.substringAfterLast('.', "").lowercase().let { it == "pdf" || it in videoKinds }

    /**
     * first page of a PDF (Android's own PdfRenderer, with the page count) or a frame of a video (MediaMetadataRetriever). Only these kinds, files up to 300 MB, off the main thread;
     * a password-protected or damaged file simply gets no preview. The picture is cut to the shape of the card (260 x 150) from the top.
     */
    private fun loadPreview(a: MainActivity, r: Row) {
        val f = (if (r.incoming) (if (r.state == "received") receivedFile(a, r) else null) else r.file)?.takeIf { it.isFile && it.length() < 300_000_000L } ?: return
        r.previewTried = true
        Thread {
            var bmp: Bitmap? = null
            var count = 0
            try {
                if (f.extension.equals("pdf", true)) {
                    val pfd = android.os.ParcelFileDescriptor.open(f, android.os.ParcelFileDescriptor.MODE_READ_ONLY)
                    try {
                        val pr = android.graphics.pdf.PdfRenderer(pfd)
                        try {
                            count = pr.pageCount
                            if (count > 0) {
                                val pg = pr.openPage(0)
                                try {
                                    val w = 640; val h = (w.toFloat() * pg.height / pg.width).toInt().coerceIn(1, 4000)
                                    val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
                                    b.eraseColor(-1)   // a PDF page has no background of its own
                                    pg.render(b, null, null, android.graphics.pdf.PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                                    bmp = b
                                } finally { pg.close() }
                            }
                        } finally { pr.close() }
                    } finally { pfd.close() }
                } else {
                    val mr = android.media.MediaMetadataRetriever()
                    try {
                        mr.setDataSource(f.path)
                        val fr = mr.getFrameAtTime(1_000_000L, android.media.MediaMetadataRetriever.OPTION_CLOSEST_SYNC) ?: mr.getFrameAtTime(0L)
                        bmp = if (fr != null && fr.width > 640) Bitmap.createScaledBitmap(fr, 640, (640f * fr.height / fr.width).toInt().coerceAtLeast(1), true).also { fr.recycle() } else fr
                    } finally { try { mr.release() } catch (e: Exception) { } }
                }
            } catch (e: Throwable) { bmp = null }
            val whole = bmp
            val cut = if (whole == null) null else {
                val ch = (whole.width * 150f / 260f).toInt().coerceAtLeast(1)
                if (ch < whole.height) Bitmap.createBitmap(whole, 0, 0, whole.width, ch).also { whole.recycle() } else whole
            }
            val total = count
            main.post { r.preview = cut; r.pages = total; if (peer == r.peer) draw() }
        }.start()
    }

    private fun saveCopy(a: MainActivity, r: Row) {
        saving = receivedFile(a, r)
        if (saving != null) a.startActivityForResult(Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType(ChatFileProvider.mime(r.name)).putExtra(Intent.EXTRA_TITLE, r.name), REQ_SAVE)
        else toast(a, "The file is not on this phone any more.")
    }

    private fun openFile(a: MainActivity, r: Row) {
        if (r.name.substringAfterLast('.', "").lowercase() in riskyKinds) { toast(a, "For safety Move It does not open this kind of file. Use Save, and open it yourself if you trust it."); return }
        val f = receivedFile(a, r)
        if (f == null) { toast(a, "The file is not on this phone any more."); return }
        val i = Intent(Intent.ACTION_VIEW).setDataAndType(ChatFileProvider.uriFor(f), ChatFileProvider.mime(f.name)).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        try { a.startActivity(i) } catch (e: Exception) { toast(a, "No app on this phone can open this kind of file. Use Save instead.") }
    }

    private fun openPicture(a: MainActivity, r: Row) {
        val f = pictureFile(a, r)
        if (f == null) { toast(a, "The picture is not on this phone any more."); return }
        ChatFileViewer.show(a, f, r.name, if (r.incoming) ({ saveCopy(a, r) }) else null)
    }

    private fun bubble(a: MainActivity, mine: Boolean, pad: Int, build: LinearLayout.() -> Unit) = LinearLayout(a).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(a.dp(pad), a.dp(if (pad < 12) pad else 8), a.dp(pad), a.dp(if (pad < 12) pad else 6))
        background = a.box(if (mine) SENT else if (Theme.dark) 0xFF252B38.toInt() else -1, 16, 0).apply {
            val rr = a.dp(16).toFloat(); val t = a.dp(4).toFloat()
            cornerRadii = floatArrayOf(rr, rr, rr, rr, if (mine) t else rr, if (mine) t else rr, if (mine) rr else t, if (mine) rr else t)
        }
        build()
    }

    /** a small action inside the bubble (not a full-width button) */
    private fun chip(a: MainActivity, t: String, mine: Boolean, run: () -> Unit) = TextView(a).apply {
        text = t; textSize = 13f; typeface = android.graphics.Typeface.DEFAULT_BOLD
        setTextColor(if (mine) -1 else Theme.acc)
        setPadding(a.dp(12), a.dp(7), a.dp(12), a.dp(7))
        background = a.box(if (mine) 0x33FFFFFF else Theme.field, 14, 0)
        isClickable = true; contentDescription = t
        setOnClickListener { ChatSheet.tapped(this); run() }
    }

    private fun tile(a: MainActivity, glyph: String, mine: Boolean) = FrameLayout(a).apply {
        background = a.box(if (mine) 0x33FFFFFF else Theme.field, 12, 0)
        addView(GlyphIcon(a, glyph).apply { tint = if (mine) -1 else Theme.ink; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, FrameLayout.LayoutParams(a.dp(22), a.dp(22), Gravity.CENTER))
    }

    private fun wordsOf(r: Row, waitingToOpen: Boolean): String = when (r.state) {
        "offered" -> "not downloaded yet"
        "waiting" -> "waiting for the other device"
        "sending" -> "sending ${percent(r)}%"
        "receiving" -> "receiving ${percent(r)}%"
        "sent" -> ""   // the ticks say it: the other device has the whole file
        "received" -> if (r.oneView) (if (waitingToOpen) "sealed, waiting to be opened" else "opened or expired: erased") else ""
        "cancelled" -> "cancelled"
        "failed" -> "not completed"
        else -> r.state
    }

    private fun rowView(a: MainActivity, r: Row): View {
        val mine = !r.incoming
        val moving = r.state == "receiving" || r.state == "sending"
        val waitingToOpen = r.oneView && r.incoming && r.state == "received" && ChatOneViewFiles.exists(root(a), r.peer, r.id)
        val fg = if (mine) -1 else Theme.ink
        val sub = if (mine) 0xCCFFFFFF.toInt() else Theme.grey
        val thumb = if (!r.oneView && isImage(r.name)) r.thumb else null   // a one-view picture never gets a thumbnail
        val size = android.text.format.Formatter.formatFileSize(a, r.size)
        val ext = r.name.substringAfterLast('.', "").uppercase()
        val box = bubble(a, mine, if (thumb != null) 4 else 12) {
            if (thumb != null) {
                val w = minOf(a.dp(260), maxBubble(a) - a.dp(8))
                val h = (w.toFloat() * thumb.height / thumb.width).toInt().coerceIn(a.dp(110), a.dp(340))
                addView(ImageView(a).apply {
                    setImageBitmap(thumb); scaleType = ImageView.ScaleType.CENTER_CROP
                    contentDescription = "Picture ${r.name}. Tap to open."
                    clipToOutline = true
                    outlineProvider = object : ViewOutlineProvider() { override fun getOutline(v: View, o: Outline) { o.setRoundRect(0, 0, v.width, v.height, a.dp(12).toFloat()) } }
                    setOnClickListener { openPicture(a, r) }
                }, LinearLayout.LayoutParams(w, h))
            } else {
                val title = if (r.oneView) "One-view picture" else r.name
                val doc = if (!r.oneView) r.preview else null   // a PDF or video: the first page or frame above the name
                if (doc != null) {
                    val w = minOf(a.dp(260), maxBubble(a) - a.dp(24)); val h = (w * 150f / 260f).toInt()
                    addView(ImageView(a).apply {
                        setImageBitmap(doc); scaleType = ImageView.ScaleType.CENTER_CROP
                        contentDescription = "Preview of ${r.name}"
                        clipToOutline = true
                        outlineProvider = object : ViewOutlineProvider() { override fun getOutline(v: View, o: Outline) { o.setRoundRect(0, 0, v.width, v.height, a.dp(10).toFloat()) } }
                        if (r.incoming && r.state == "received") { contentDescription = "Preview of ${r.name}. Tap to open the file."; setOnClickListener { openFile(a, r) } }
                    }, LinearLayout.LayoutParams(w, h).also { it.bottomMargin = a.dp(8) })
                }
                val line2 = if (r.oneView) size else (if (r.pages > 0) "${r.pages} ${if (r.pages == 1) "page" else "pages"} · " else "") + (if (ext.isEmpty()) "FILE" else ext) + " · " + size
                addView(LinearLayout(a).apply {
                    gravity = Gravity.CENTER_VERTICAL
                    addView(tile(a, if (r.oneView) "oneview" else if (isImage(r.name)) "image" else "file", mine), a.lp(44, 44, end = 12))
                    addView(LinearLayout(a).apply {
                        orientation = LinearLayout.VERTICAL
                        addView(a.label(title, 15f, fg).apply { maxWidth = maxBubble(a) - a.dp(24 + 44 + 12); maxLines = 2; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE })
                        addView(a.label(line2, 12f, sub))
                    })
                })
            }
            if (moving) {
                val pb = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply {
                    max = 100; progress = percent(r)
                    progressTintList = ColorStateList.valueOf(if (mine) -1 else Theme.acc)
                    progressBackgroundTintList = ColorStateList.valueOf(if (mine) 0x55FFFFFF else Theme.line)
                }
                r.bar = pb
                addView(pb, LinearLayout.LayoutParams(minOf(a.dp(240), maxBubble(a) - a.dp(24)), a.dp(8)).also { it.topMargin = a.dp(8) })   // pixels here, not dp
            } else r.bar = null
            val words = wordsOf(r, waitingToOpen)
            val tick = if (mine && r.state == "sent") "delivered" else null   // "sent" for a file arrives when the other device has all of it: two ticks
            addView(LinearLayout(a).apply {
                orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
                if (thumb != null) setPadding(a.dp(8), a.dp(4), a.dp(8), a.dp(2))
                addView(a.label(ChatMessageKit.time(r.ts) + (if (words.isEmpty()) "" else "  •  $words"), 11f, sub))
                if (tick != null) addView(TickMarks(a, tick), a.lp(16, 11, start = 6))
            }, a.lp(-2, top = 4).also { it.gravity = Gravity.END })

            val actions = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
            fun act(t: String, run: () -> Unit) = actions.addView(chip(a, t, mine, run), a.lp(-2, end = 8))
            if (r.incoming && (r.state == "offered" || r.state == "receiving" || r.state == "failed")) act(if (r.state == "offered") "Download" else "Resume") { fetch(a, r) }
            if (r.state == "waiting" || moving) act("Cancel") {
                Thread { ChatEngine.sendFileFrame(r.peer, ChatFileTransfer.cancel(r.peer, r.id, root(a))) }.start()
            }
            val copy = r.file
            if ((r.state == "cancelled" || r.state == "failed") && copy != null && copy.isFile) act("Retry") {
                rows.remove("${r.peer}/${r.id}"); draw()
                Thread { try { ChatEngine.sendFileFrame(r.peer, ChatFileTransfer.cancel(r.peer, r.id, root(a))); offer(a, r.peer, copy, r.oneView) } catch (e: Exception) { toast(a, "Could not send the file.") } }.start()
            }
            if (waitingToOpen) {
                act("Open (once)") { openOnce(a, r) }
                act("Erase without opening") {
                    Thread { ChatOneViewFiles.delete(root(a), r.peer, r.id); main.post { draw() } }.start()
                }
            }
            if (r.incoming && r.state == "received" && !r.oneView) {
                if (thumb == null) act("Open") { if (isImage(r.name)) openPicture(a, r) else openFile(a, r) }
                act("Save") { saveCopy(a, r) }
            }
            if (actions.childCount > 0) addView(actions, a.lp(-2, top = 8).also { it.gravity = if (thumb != null) Gravity.START else Gravity.END }.also { if (thumb != null) it.setMargins(a.dp(8), a.dp(8), a.dp(8), a.dp(4)) })
        }
        return box
    }

    private fun draw() {
        val a = act ?: return
        val list = box ?: return
        list.removeAllViews()
        for (r in rows.values.filter { it.peer == peer }) {
            if (!r.oneView && isImage(r.name) && r.thumb == null && !r.thumbTried && pictureFile(a, r) != null) loadThumb(a, r)
            if (!r.oneView && !isImage(r.name) && r.preview == null && !r.previewTried && previewable(r.name)) loadPreview(a, r)
            val mine = !r.incoming
            list.addView(rowView(a, r), a.lp(-2, top = 8).also { it.gravity = if (mine) Gravity.END else Gravity.START })
        }
    }
}
