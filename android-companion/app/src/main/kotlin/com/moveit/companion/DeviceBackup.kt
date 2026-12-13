package com.moveit.companion

import android.Manifest
import android.app.Activity
import android.content.ContentResolver
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.provider.Settings
import android.widget.LinearLayout
import android.widget.ProgressBar
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

private const val DIR_MIME = DocumentsContract.Document.MIME_TYPE_DIR

/** where a backup is written: a folder on the phone / a USB drive (plain path) or any folder picked with Android's chooser */
private interface Sink {
    /** free bytes at the destination, -1 when unknown */
    val free: Long
    fun begin(name: String)
    fun open(rel: String): OutputStream
}

private class FileSink(private val parent: File) : Sink {
    private var base: File? = null
    override val free: Long get() = try { parent.mkdirs(); parent.usableSpace } catch (e: Exception) { -1L }
    override fun begin(name: String) {
        parent.mkdirs()
        val b = File(parent, name)
        if (!b.isDirectory && !b.mkdirs()) throw IOException("Could not create a folder at ${parent.path}. Choose \"Another folder\" instead.")
        base = b
    }
    override fun open(rel: String): OutputStream {
        val f = File(base ?: throw IllegalStateException("no folder"), rel)
        f.parentFile?.mkdirs()
        return FileOutputStream(f)
    }
}

private class SafSink(private val cr: ContentResolver, private val tree: Uri) : Sink {
    private var dir: Uri? = null
    private val cache = HashMap<String, Uri>()
    override val free: Long get() = -1L
    override fun begin(name: String) {
        val root = DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))
        dir = DocumentsContract.createDocument(cr, root, DIR_MIME, name) ?: throw IOException("This folder does not allow new folders (it may be read-only).")
    }
    private fun folder(rel: String): Uri {
        if (rel.isEmpty()) return dir ?: throw IllegalStateException("no folder")
        cache[rel]?.let { return it }
        val parent = folder(rel.substringBeforeLast('/', ""))
        val d = DocumentsContract.createDocument(cr, parent, DIR_MIME, P2p.cleanName(rel.substringAfterLast('/'))) ?: throw IOException("Could not create a folder at the destination.")
        cache[rel] = d
        return d
    }
    override fun open(rel: String): OutputStream {
        val f = folder(rel.substringBeforeLast('/', ""))
        val d = DocumentsContract.createDocument(cr, f, "application/octet-stream", P2p.cleanName(rel.substringAfterLast('/'))) ?: throw IOException("Could not create a file at the destination.")
        return cr.openOutputStream(d) ?: throw IOException("Could not write the file.")
    }
}

private class Doc(val id: String, val name: String, val isDir: Boolean, val size: Long)

/** where a backup is read from */
private interface Src {
    val root: String
    fun list(id: String): List<Doc>
    fun open(id: String): InputStream?
    fun uri(id: String): Uri
}

private class FileSrc(rootPath: String) : Src {
    override val root = rootPath
    override fun list(id: String): List<Doc> = File(id).listFiles()?.map { Doc(it.path, it.name, it.isDirectory, it.length()) } ?: emptyList()
    override fun open(id: String): InputStream? = FileInputStream(File(id))
    override fun uri(id: String): Uri = Uri.fromFile(File(id))
}

private class SafSrc(private val cr: ContentResolver, private val tree: Uri) : Src {
    override val root: String = DocumentsContract.getTreeDocumentId(tree)
    override fun list(id: String): List<Doc> {
        val out = ArrayList<Doc>()
        val u = DocumentsContract.buildChildDocumentsUriUsingTree(tree, id)
        cr.query(u, arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE), null, null, null)?.use { c ->
            while (c.moveToNext()) out.add(Doc(c.getString(0), c.getString(1) ?: "", (c.getString(2) ?: "") == DIR_MIME, if (c.isNull(3)) 0L else c.getLong(3)))
        }
        return out
    }
    override fun open(id: String): InputStream? = cr.openInputStream(uri(id))
    override fun uri(id: String): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, id)
}

/**
 * Settings > Backup. Three things:
 *  1. Backup full device: every file in shared storage + contacts, call history, calendar and text messages (when Move It has the permission)
 *     are copied into a new "MOVE IT Backup <date>" folder. Nothing on the phone is changed.
 *  2. Backup one file: the same, for one chosen file.
 *  3. Restore from a backup: reads such a folder and puts everything back (existing files are never overwritten).
 *
 * Where to: this phone (Documents/MOVE IT Backups), a USB drive / SD card (found automatically, plain path, so Android 11's folder-picker limits do not apply),
 * or any other folder chosen with Android's chooser.
 * The work runs in BackupService (foreground service + notification with Stop), so it goes on when the app is closed or the screen is off.
 *
 * Layout of a backup folder:  moveit-backup.json (written last = backup is complete) | files/<original folders>/... | contacts.json | calls.json | calendar.json | messages.xml
 */
class DeviceBackup(private val a: MainActivity) {
    companion object {
        const val REQ_DEST = 7201; const val REQ_ONE = 7202; const val REQ_SRC = 7203
        const val MARK = "moveit-backup.json"; const val PREFIX = "MOVE IT Backup"; const val HOME = "MOVE IT Backups"
    }

    private enum class Job { FULL, ONE }
    private var job = Job.FULL
    private var oneFile: Uri? = null
    private var dlg: ChatSheet.Dlg? = null
    private var bar: ProgressBar? = null
    private var hidden = false
    private var pickSrc: Src? = null
    private var pickRoot = ""

    init { BackupRun.attach({ a.runOnUiThread { onUpdate() } }, { a.runOnUiThread { dropDialog() } }) }

    // ---------------- entry points (the three Settings rows) ----------------
    fun fullStart() {
        if (!Distribution.FULL) { a.showFullBuildOnly("Backing up the whole phone"); return }
        if (busy()) return
        job = Job.FULL
        a.showSheet("Backup full device",
            "Copies all your files (photos, videos, music, documents, downloads) and, if allowed, contacts, call history, calendar and text messages into a new folder.\n\nNothing is deleted or changed on this ${a.deviceWord}. It keeps going if you close Move It or the screen goes off.",
            listOf(Triple("Choose where to save", true, { if (!needFiles()) chooseDest() }), Triple("Cancel", false, { })))
    }

    fun oneStart() {
        if (busy()) return
        job = Job.ONE
        a.showSheet("Backup one file", "Choose the file first. Then choose where the copy goes.",
            listOf(Triple("Choose the file", true, {
                open(Intent(Intent.ACTION_OPEN_DOCUMENT).apply { addCategory(Intent.CATEGORY_OPENABLE); type = "*/*" }, REQ_ONE)
            }), Triple("Cancel", false, { })))
    }

    fun restoreStart() {
        if (!Distribution.FULL) { a.showFullBuildOnly("Restoring a whole-phone backup"); return }
        if (busy() || needFiles()) return
        Thread {
            val places = ArrayList<Pair<String, File>>()
            places.add(Pair("This ${a.deviceWord}", File(Environment.getExternalStorageDirectory(), "Documents/$HOME")))
            for ((l, root) in volumes()) places.add(Pair(l, File(root, HOME)))
            val found = ArrayList<Triple<String, File, String>>()
            for ((l, d) in places) try {
                d.listFiles()?.filter { it.isDirectory && it.name.startsWith(PREFIX) && File(it, MARK).isFile }?.forEach { found.add(Triple(l, it, it.name)) }
            } catch (e: Exception) { }
            found.sortByDescending { it.third }
            a.runOnUiThread {
                val btns = ArrayList<Triple<String, Boolean, () -> Unit>>()
                for ((i, f) in found.take(5).withIndex()) btns.add(Triple(f.first + " · " + f.third.removePrefix(PREFIX).trim(), i == 0, { inspect(FileSrc(f.second.path)) }))
                btns.add(Triple("Another folder…", found.isEmpty(), { open(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_SRC) }))
                btns.add(Triple("Cancel", false, { }))
                a.showSheet("Restore from a backup",
                    if (found.isEmpty()) "No Move It backup was found on this ${a.deviceWord} or on a connected USB drive. Choose another folder to look there."
                    else "Choose the backup to put back. Files go back to their old folders and nothing is overwritten.", btns)
            }
        }.start()
    }

    // ---------------- small helpers ----------------
    private fun open(i: Intent, rq: Int) {
        try { @Suppress("DEPRECATION") a.startActivityForResult(i, rq) }
        catch (e: Exception) { a.showSheet("Could not open the chooser", "This ${a.deviceWord} has no file chooser that can do this.", listOf(Triple("OK", true, { }))) }
    }

    private fun busy(): Boolean {
        if (!BackupRun.active) return false
        hidden = false; showProgress()
        return true
    }

    /** true = the permission is missing and a sheet explaining it was shown */
    private fun needFiles(): Boolean {
        if (P2pData.hasFiles(a) || (!Distribution.FULL && job == Job.ONE)) return false
        a.showSheet("Allow all files access", "Move It needs \"All files access\" to read your files for a backup, and to put them back. Allow it, then come back and try again.",
            listOf(Triple("Open settings", true, {
                try {
                    if (Build.VERSION.SDK_INT >= 30) a.startActivity(Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + a.packageName)))
                    else a.requestPermissions(arrayOf(Manifest.permission.WRITE_EXTERNAL_STORAGE), 12)
                } catch (e: Exception) { try { a.startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)) } catch (x: Exception) { } }
            }), Triple("Cancel", false, { })))
        return true
    }

    /** mounted USB drives / SD cards: label + root folder */
    private fun volumes(): List<Pair<String, File>> {
        val out = ArrayList<Pair<String, File>>()
        try {
            val sm = a.getSystemService(android.os.storage.StorageManager::class.java)
            for (v in sm.storageVolumes) {
                if (!v.isRemovable || v.state != Environment.MEDIA_MOUNTED) continue
                val dir: File? = if (Build.VERSION.SDK_INT >= 30) v.directory else try { File(v.javaClass.getMethod("getPath").invoke(v) as String) } catch (e: Exception) { null }
                if (dir != null && dir.isDirectory) out.add(Pair(v.getDescription(a) ?: "USB drive", dir))
            }
        } catch (e: Exception) { }
        return out
    }

    private fun chooseDest() {
        val btns = ArrayList<Triple<String, Boolean, () -> Unit>>()
        val phone = File(Environment.getExternalStorageDirectory(), "Documents/$HOME")
        val vols = volumes()
        for ((i, v) in vols.withIndex()) btns.add(Triple("USB drive / SD card: " + v.first, i == 0, { launchUsb(File(v.second, HOME), v.first) }))
        btns.add(Triple("On this ${a.deviceWord} (Documents/$HOME)", vols.isEmpty(), { launchFor(FileSink(phone), "this ${a.deviceWord}, Documents/$HOME") }))
        btns.add(Triple("Another folder…", false, { open(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_DEST) }))
        btns.add(Triple("Cancel", false, { }))
        a.showSheet("Where should the backup go?",
            if (vols.isEmpty()) "Plug in a USB drive (OTG adapter) to save it there, or keep it on this ${a.deviceWord} and copy it later. Android blocks some folders in the chooser, so these two are always allowed."
            else "A USB drive was found. A backup on the same ${a.deviceWord} does not protect you if the ${a.deviceWord} is lost.", btns)
    }

    /** Some phones do not let apps write straight to a USB drive. Try one tiny file first; if it fails, send the person to Android's folder chooser instead of failing in the middle of a backup. */
    private fun launchUsb(dir: File, label: String) {
        Thread {
            val ok = try {
                dir.mkdirs()
                val t = File(dir, ".moveit-write-test")
                t.writeText("ok"); val good = t.isFile; t.delete(); good
            } catch (e: Exception) { false }
            a.runOnUiThread {
                if (ok) launchFor(FileSink(dir), label)
                else a.showSheet("This drive cannot be written directly",
                    "This ${a.deviceWord} does not let Move It save straight to \"" + label + "\". Choose the drive's folder yourself and the backup will go there.",
                    listOf(Triple("Choose a folder", true, { open(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), REQ_DEST) }), Triple("Cancel", false, { })))
            }
        }.start()
    }

    private fun displayName(u: Uri): String {
        var name = "file"
        try { a.contentResolver.query(u, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c -> if (c.moveToFirst() && !c.isNull(0)) name = c.getString(0) } } catch (e: Exception) { }
        return name
    }

    // ---------------- progress window (the real work runs in BackupService) ----------------
    private fun showProgress() {
        a.runOnUiThread {
            if (dlg?.isShowing() == true || a.isFinishing) return@runOnUiThread
            val b = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 100; isIndeterminate = true }
            val box = LinearLayout(a).apply { setPadding(a.dp(24), a.dp(8), a.dp(24), 0); addView(b, LinearLayout.LayoutParams(-1, -2)) }
            val d = ChatSheet.Builder(a).setTitle(BackupRun.title).setMessage((if (BackupRun.pct >= 0) BackupRun.pct.toString() + "%  \u2022  " else "") + BackupRun.line + "\n\nYou can hide this. It keeps going in the background.").setView(box).setCancelable(false)
                .setNegativeButton("Stop") { _, _ -> BackupRun.stop.set(true); dlg?.setMessage("Stopping..."); BackupRun.report("Stopping...", BackupRun.pct, true) }
                .setNegativeKeepsOpen(true)   // Stop does not close the window: it shows "Stopping..." until the service ends
                .setNeutralButton("Hide") { _, _ -> hidden = true }.create()
            d.show()
            dlg = d; bar = b
            render()
        }
    }

    private fun render() {
        val d = dlg ?: return
        if (!d.isShowing()) return
        if (!BackupRun.stop.get()) d.setMessage((if (BackupRun.pct >= 0) BackupRun.pct.toString() + "%  \u2022  " else "") + BackupRun.line + "\n\nYou can hide this. It keeps going in the background.")
        val p = BackupRun.pct
        bar?.let { if (p < 0) it.isIndeterminate = true else { it.isIndeterminate = false; it.progress = p } }
    }

    private fun dropDialog() { try { dlg?.dismiss() } catch (e: Exception) { }; dlg = null; bar = null }

    private fun onUpdate() {
        if (BackupRun.active) { render(); return }
        dropDialog(); showResult()
    }

    private fun showResult() {
        val r = BackupRun.takeResult() ?: return
        val btns = ArrayList<Triple<String, Boolean, () -> Unit>>()
        val sms = r.smsUri
        if (sms != null) { btns.add(Triple("Put text messages back", true, { a.smsRestoreFrom(sms) })); btns.add(Triple("Done", false, { })) }
        else btns.add(Triple("OK", true, { }))
        a.showSheet(r.title, r.msg, btns)
    }

    /** called from the activity's onResume: show the running job again, or the result that came while the app was closed */
    fun onResume() {
        BackupRun.attach({ a.runOnUiThread { onUpdate() } }, { a.runOnUiThread { dropDialog() } })
        if (BackupRun.active) { if (!hidden) showProgress() } else if (BackupRun.hasResult) showResult()
    }

    private var batteryAsked = false

    private fun launch(title: String, work: (Reporter) -> BackupResult) {
        val pm = try { a.getSystemService(android.content.Context.POWER_SERVICE) as android.os.PowerManager } catch (e: Exception) { null }
        val allowed = try { pm?.isIgnoringBatteryOptimizations(a.packageName) ?: true } catch (e: Exception) { true }
        if (!allowed && !batteryAsked) {
            batteryAsked = true
            a.showSheet("Keep the backup running",
                "Battery saving on some phones stops long jobs when the screen is off. Allow Move It to work in the background so the backup is not cut short.",
                listOf(Triple("Allow, then start", true, {
                    try { a.startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + a.packageName))) }
                    catch (e: Exception) { try { a.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) } catch (x: Exception) { } }
                    startNow(title, work)
                }), Triple("Start anyway", false, { startNow(title, work) }), Triple("Cancel", false, { })))
            return
        }
        startNow(title, work)
    }

    private fun startNow(title: String, work: (Reporter) -> BackupResult) {
        hidden = false
        if (BackupRun.begin(title, work)) { BackupService.start(a.applicationContext) }
        showProgress()
    }

    private fun launchFor(sink: Sink, where: String) {
        if (job == Job.FULL) launch("Backing up") { r -> doFull(r, sink, where) }
        else { val f = oneFile ?: return; launch("Backing up") { r -> doOne(r, sink, f, where) } }
    }

    // ---------------- activity results ----------------
    /** true when the result belonged to this feature */
    fun onResult(rq: Int, rs: Int, data: Intent?): Boolean {
        if (rq != REQ_DEST && rq != REQ_ONE && rq != REQ_SRC) return false
        if (rs != Activity.RESULT_OK || data == null) return true
        val u = data.data ?: return true
        when (rq) {
            REQ_ONE -> {
                oneFile = u
                a.showSheet("File chosen", displayName(u) + "\n\nNow choose where the copy goes.",
                    listOf(Triple("Choose where to save", true, { if (!needFiles()) chooseDest() }), Triple("Cancel", false, { })))
            }
            REQ_DEST -> {
                try { a.contentResolver.takePersistableUriPermission(u, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION) } catch (e: Exception) { }
                launchFor(SafSink(a.contentResolver, u), "the chosen folder")
            }
            REQ_SRC -> {
                try { a.contentResolver.takePersistableUriPermission(u, Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (e: Exception) { }
                inspect(SafSrc(a.contentResolver, u))
            }
        }
        return true
    }

    // ---------------- backup ----------------
    private fun mb(n: Long) = a.fmtBytes(n)

    /** every file in shared storage (Android keeps Android/data and Android/obb closed); Move It backup folders on the phone are left out */
    private fun collect(r: Reporter): ArrayList<File> {
        val base = Environment.getExternalStorageDirectory()
        val out = ArrayList<File>(); val stack = ArrayList<File>(); stack.add(base)
        while (stack.isNotEmpty() && !r.stopped) {
            val d = stack.removeAt(stack.size - 1)
            val list = d.listFiles() ?: continue
            for (f in list) {
                val n = f.name
                if (n.startsWith(".trashed") || n.startsWith(".pending-") || n.endsWith(".moveit-part") || n == ".thumbnails") continue
                if (f.isDirectory) {
                    val rel = f.path.removePrefix(base.path).trimStart('/')
                    if (rel.equals("Android/data", true) || rel.equals("Android/obb", true) || n.startsWith(PREFIX)) continue
                    stack.add(f)
                } else if (f.isFile) out.add(f)
            }
            if (out.size % 500 < 50) r.progress("Looking at your files... ${out.size}", -1)
        }
        return out
    }

    private fun stamp() = SimpleDateFormat("yyyy-MM-dd HHmm", Locale.US).format(Date())

    private fun put(sink: Sink, rel: String, data: ByteArray) { sink.open(rel).use { it.write(data) } }

    private fun noSpace(need: Long, free: Long, where: String) = BackupResult("Not enough space",
        "The backup needs about ${mb(need)} but only ${mb(free)} is free at $where.\nFree some space or choose another place. Nothing was copied.")

    private fun doOne(r: Reporter, sink: Sink, src: Uri, where: String): BackupResult {
        val cr = a.contentResolver
        val name = displayName(src)
        var size = -1L
        try { cr.query(src, arrayOf(OpenableColumns.SIZE), null, null, null)?.use { c -> if (c.moveToFirst() && !c.isNull(0)) size = c.getLong(0) } } catch (e: Exception) { }
        val free = sink.free
        if (size >= 0 && free >= 0 && size + 50L * 1024 * 1024 > free) return noSpace(size, free, where)
        val st = stamp()
        sink.begin("$PREFIX $st")
        r.progress(name, -1)
        var bytes = 0L
        val buf = ByteArray(256 * 1024)
        (cr.openInputStream(src) ?: throw IOException("Could not read the file.")).use { ins ->
            sink.open("files/" + P2p.cleanName(name)).use { outs ->
                while (true) {
                    if (r.stopped) break
                    val n = ins.read(buf); if (n < 0) break
                    outs.write(buf, 0, n); bytes += n
                    r.progress(name, if (size > 0) (bytes * 100 / size).toInt() else -1)
                }
            }
        }
        if (r.stopped) return BackupResult("Backup stopped", "The copy of \"$name\" was not finished.")
        put(sink, MARK, JSONObject().put("app", "moveit").put("v", 1).put("mode", "file").put("stamp", st).put("device", Build.MODEL).put("files", 1).put("bytes", bytes).toString().toByteArray(Charsets.UTF_8))
        return BackupResult("Backup finished", "Saved \"$name\" (${mb(bytes)}).\nPlace: $where\nFolder: $PREFIX $st")
    }

    private fun doFull(r: Reporter, sink: Sink, where: String): BackupResult {
        val notes = ArrayList<String>()
        var contacts = 0; var calls = 0; var events = 0; var sms = 0
        r.progress("Looking at your files...", -1)
        val base = Environment.getExternalStorageDirectory()
        val list = collect(r)
        if (r.stopped) return BackupResult("Backup stopped", "Nothing was copied.")
        val total = list.size
        val need = list.sumOf { it.length() }
        val free = sink.free
        if (free >= 0 && need + 50L * 1024 * 1024 > free) return noSpace(need, free, where)
        val st = stamp()
        sink.begin("$PREFIX $st")
        var ok = 0; var failed = 0; var bytes = 0L
        val buf = ByteArray(256 * 1024)
        for ((n, f) in list.withIndex()) {
            if (r.stopped) break
            try {
                val rel = (f.parentFile?.path ?: "").removePrefix(base.path).trim('/')
                val path = if (rel.isEmpty()) "files/" + f.name else "files/$rel/" + f.name
                f.inputStream().use { ins -> sink.open(path).use { outs ->
                    while (true) { val k = ins.read(buf); if (k < 0) break; outs.write(buf, 0, k); bytes += k }
                } }
                ok++
            } catch (e: Exception) { failed++ }
            r.progress("${n + 1} of $total · ${mb(bytes)}\n${f.name}", if (need > 0) (bytes * 100 / need).toInt().coerceIn(0, 99) else ((n + 1) * 100 / total))
        }
        if (!r.stopped) {
            r.progress("Contacts, calls, calendar and texts...", -1)
            fun grab(label: String, perm: String, file: String, get: () -> P2pItem?): Int {
                if (!P2pData.has(a, perm)) { notes.add("$label skipped (permission is off)"); return 0 }
                return try {
                    val item = get(); val b = item?.bytes
                    if (b == null) 0 else { put(sink, file, b); (item?.entries ?: 0) }
                } catch (e: Exception) { notes.add("$label could not be saved"); 0 }
            }
            contacts = grab("Contacts", Manifest.permission.READ_CONTACTS, "contacts.json") { P2pData.exportContacts(a) }
            calls = grab("Call history", Manifest.permission.READ_CALL_LOG, "calls.json") { P2pData.exportCalls(a) }
            events = grab("Calendar", Manifest.permission.READ_CALENDAR, "calendar.json") { P2pData.exportCalendar(a) }
            if (!P2pData.has(a, Manifest.permission.READ_SMS)) notes.add("Text messages skipped (permission is off)")
            else try { val (b, c) = a.buildSmsXml(); sms = c; put(sink, "messages.xml", b) } catch (e: Exception) { notes.add("Text messages could not be saved") }
        }
        put(sink, MARK, JSONObject().put("app", "moveit").put("v", 1).put("mode", "full").put("stamp", st).put("device", Build.MODEL)
            .put("files", ok).put("bytes", bytes).put("contacts", contacts).put("calls", calls).put("calendar", events).put("sms", sms).put("partial", r.stopped).toString().toByteArray(Charsets.UTF_8))
        val sb = StringBuilder("Files: $ok (${mb(bytes)})")
        if (failed > 0) sb.append(", $failed could not be copied")
        sb.append("\nContacts: $contacts · Calls: $calls · Calendar: $events · Texts: $sms")
        for (n in notes) sb.append("\n").append(n)
        sb.append("\nPlace: $where\nFolder: $PREFIX $st")
        return BackupResult(if (r.stopped) "Backup stopped" else "Backup finished", sb.toString())
    }

    // ---------------- restore ----------------
    /** the chosen folder is the backup itself, or holds one or more "MOVE IT Backup ..." folders (the newest is used) */
    private fun findRoot(src: Src): String? {
        val kids = src.list(src.root)
        if (kids.any { it.name == MARK }) return src.root
        for (k in kids.filter { it.isDir && it.name.startsWith(PREFIX) }.sortedByDescending { it.name })
            if (src.list(k.id).any { it.name == MARK }) return k.id
        return null
    }

    private fun inspect(src: Src) {
        Thread {
            var root: String? = null; var m: JSONObject? = null; var err = ""
            try {
                root = findRoot(src)
                if (root != null) {
                    val mark = src.list(root).first { it.name == MARK }
                    m = src.open(mark.id)?.use { JSONObject(it.readBytes().toString(Charsets.UTF_8)) }
                }
            } catch (e: Exception) { err = e.message ?: "Unknown error" }
            val rootId = root; val man = m
            a.runOnUiThread {
                if (rootId == null || man == null) {
                    a.showSheet("No Move It backup here", if (err.isEmpty()) "This folder has no Move It backup. Choose the \"$PREFIX …\" folder, or the folder that holds it." else err, listOf(Triple("OK", true, { })))
                    return@runOnUiThread
                }
                pickSrc = src; pickRoot = rootId
                val full = man.optString("mode") == "full"
                val sb = StringBuilder("Made on ${man.optString("stamp")} on ${man.optString("device")}\n")
                sb.append("Files: ${man.optInt("files")} (${mb(man.optLong("bytes"))})")
                if (full) sb.append("\nContacts: ${man.optInt("contacts")} · Calls: ${man.optInt("calls")} · Calendar: ${man.optInt("calendar")} · Texts: ${man.optInt("sms")}")
                if (man.optBoolean("partial")) sb.append("\nThis backup was stopped early, so it is not complete.")
                sb.append(if (full) "\n\nFiles go back to their old folders. A file that is already there is skipped; a different file with the same name gets (1)."
                          else "\n\nThe file goes to Downloads/MOVE IT.")
                a.showSheet("Restore this backup?", sb.toString(), listOf(Triple("Restore", true, { startRestore(full) }), Triple("Cancel", false, { })))
            }
        }.start()
    }

    private fun startRestore(full: Boolean) {
        val src = pickSrc ?: return; val root = pickRoot
        launch("Restoring") { r -> doRestore(r, src, root, full) }
    }

    private fun uniqueFile(dir: File, name: String): File {
        var f = File(dir, name)
        if (!f.exists()) return f
        val stem = name.substringBeforeLast('.', name); val ext = name.substringAfterLast('.', "")
        var i = 1
        while (f.exists() && i < 1000) { f = File(dir, if (ext.isEmpty() || stem == name) "$name ($i)" else "$stem ($i).$ext"); i++ }
        return f
    }

    private fun doRestore(r: Reporter, src: Src, root: String, full: Boolean): BackupResult {
        val cr = a.contentResolver
        val storage = Environment.getExternalStorageDirectory()
        val top = src.list(root)
        // every file of the backup first, so the progress is a real percentage
        r.progress("Reading the backup...", -1)
        val items = ArrayList<Pair<Doc, String>>()
        top.firstOrNull { it.isDir && it.name == "files" }?.let { filesDoc ->
            val stack = ArrayList<Pair<String, String>>(); stack.add(Pair(filesDoc.id, ""))
            while (stack.isNotEmpty() && !r.stopped) {
                val (id, rel) = stack.removeAt(stack.size - 1)
                for (k in src.list(id)) {
                    if (k.name.isEmpty() || k.name == ".." || k.name == "." || k.name.contains('/')) continue
                    if (k.isDir) stack.add(Pair(k.id, if (rel.isEmpty()) k.name else rel + "/" + k.name)) else items.add(Pair(k, rel))
                }
            }
        }
        val totalBytes = items.sumOf { it.first.size }
        var ok = 0; var skipped = 0; var failed = 0; var done = 0L
        val made = ArrayList<String>(); val notes = ArrayList<String>()
        val buf = ByteArray(256 * 1024)
        for ((n, pair) in items.withIndex()) {
            if (r.stopped) break
            val (k, rel) = pair
            try {
                val destDir = if (full) (if (rel.isEmpty()) storage else File(storage, rel)) else File(storage, "Download/MOVE IT")
                destDir.mkdirs()
                val same = File(destDir, k.name)
                if (same.isFile && same.length() == k.size) { skipped++ }
                else {
                    val target = uniqueFile(destDir, k.name)
                    val part = File(destDir, target.name + ".moveit-part")
                    (src.open(k.id) ?: throw IOException("read")).use { ins -> FileOutputStream(part).use { outs ->
                        while (true) { val c = ins.read(buf); if (c < 0) break; outs.write(buf, 0, c) }
                    } }
                    if (part.renameTo(target)) { ok++; made.add(target.path) } else { part.delete(); failed++ }
                }
            } catch (e: Exception) { failed++ }
            done += k.size
            r.progress("Put back: $ok" + (if (skipped > 0) " · already there: $skipped" else "") + "\n${k.name}",
                if (totalBytes > 0) (done * 100 / totalBytes).toInt().coerceIn(0, 99) else ((n + 1) * 100 / items.size))
        }
        var smsUri: Uri? = null
        if (!r.stopped && full) {
            r.progress("Contacts, calls and calendar...", -1)
            fun putBack(label: String, file: String, apply: (ByteArray) -> String) {
                val d = top.firstOrNull { !it.isDir && it.name == file } ?: return
                try {
                    val b = src.open(d.id)?.use { s -> s.readBytes() } ?: return
                    notes.add("$label: " + apply(b))
                } catch (e: Exception) { notes.add("$label: " + (e.message ?: "could not be put back")) }
            }
            putBack("Contacts", "contacts.json") { P2pData.importContacts(a, it) }
            putBack("Call history", "calls.json") { P2pData.importCalls(a, it) }
            putBack("Calendar", "calendar.json") { P2pData.importCalendar(a, it) }
            top.firstOrNull { !it.isDir && it.name == "messages.xml" }?.let { smsUri = src.uri(it.id) }
        }
        if (made.isNotEmpty()) try { android.media.MediaScannerConnection.scanFile(a, made.toTypedArray(), null, null) } catch (e: Exception) { }
        val sb = StringBuilder("Files put back: $ok")
        if (skipped > 0) sb.append("\nAlready there (skipped): $skipped")
        if (failed > 0) sb.append("\nCould not be put back: $failed")
        for (n in notes) sb.append("\n").append(n)
        return BackupResult(if (r.stopped) "Restore stopped" else "Restore finished", sb.toString(), smsUri)
    }
}
