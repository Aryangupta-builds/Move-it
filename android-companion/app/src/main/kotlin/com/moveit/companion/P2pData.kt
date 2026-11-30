package com.moveit.companion

import android.Manifest
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ContentProviderOperation
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.os.Build
import android.os.Environment
import android.provider.CalendarContract
import android.provider.CallLog
import android.provider.ContactsContract
import android.util.Base64
import android.widget.Toast
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.util.concurrent.atomic.AtomicBoolean

/**
 * What a phone-to-phone migration moves: files in shared storage, contacts, call history, calendar events and app packages.
 * Not possible for a normal app (and therefore not moved): SMS, app data and logins, Wi-Fi passwords, system settings.
 * Provider columns are written as plain strings.
 */
object P2pData {
    val FILE_CATS = listOf("photos", "videos", "audio", "documents", "other")
    private val PHOTO = setOf("jpg", "jpeg", "png", "gif", "webp", "heic", "heif", "bmp", "dng", "avif")
    private val VIDEO = setOf("mp4", "mkv", "mov", "avi", "3gp", "webm", "m4v", "ts", "wmv")
    private val AUDIO = setOf("mp3", "m4a", "aac", "wav", "flac", "ogg", "opus", "amr", "wma", "mid")
    private val DOC = setOf("pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv", "rtf", "odt", "ods", "odp", "epub", "md", "html")

    fun title(cat: String) = when (cat) {
        "photos" -> "Photos"; "videos" -> "Videos"; "audio" -> "Audio"; "documents" -> "Documents"; "other" -> "Other files"
        "contacts" -> "Contacts"; "calls" -> "Call history"; "calendar" -> "Calendar events"; "apps" -> "Apps"; else -> "Files"
    }

    fun has(c: Context, p: String) = c.checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED

    /** full access to shared storage */
    fun hasFiles(c: Context): Boolean =
        if (Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager() else has(c, Manifest.permission.WRITE_EXTERNAL_STORAGE)

    /** every file in shared storage (not Android/data or Android/obb: Android keeps those closed), sorted into categories */
    fun scanFiles(cancel: AtomicBoolean, tick: (Int) -> Unit): Map<String, List<P2pItem>> {
        val out = HashMap<String, ArrayList<P2pItem>>()
        for (c in FILE_CATS) out[c] = ArrayList()
        val stack = ArrayList<Pair<File, String>>()
        stack.add(Pair(Environment.getExternalStorageDirectory(), ""))
        var n = 0
        while (stack.isNotEmpty() && !cancel.get() && n < P2p.MAX_ITEMS - 5000) {
            val (dir, rel) = stack.removeAt(stack.size - 1)
            val list = dir.listFiles() ?: continue
            for (f in list) {
                val name = f.name
                if (name.startsWith(".trashed") || name.startsWith(".pending-") || name.endsWith(".moveit-part")) continue
                if (f.isDirectory) {
                    val sub = if (rel.isEmpty()) name else "$rel/$name"
                    if (sub.equals("Android/data", true) || sub.equals("Android/obb", true) || name == ".thumbnails") continue
                    stack.add(Pair(f, sub))
                } else if (f.isFile) {
                    val ext = name.substringAfterLast('.', "").lowercase()
                    val cat = if (ext in PHOTO) "photos" else if (ext in VIDEO) "videos" else if (ext in AUDIO) "audio" else if (ext in DOC) "documents" else "other"
                    out[cat]?.add(P2pItem(cat, name, rel, f.length(), f.lastModified(), file = f))
                    if (++n % 250 == 0) tick(n)
                    if (n >= P2p.MAX_ITEMS - 5000) break
                }
            }
        }
        return out
    }

    // ---------------- apps ----------------
    fun scanApps(c: Context): List<P2pItem> {
        val out = ArrayList<P2pItem>()
        try {
            val pm = c.packageManager
            for (p in pm.getInstalledPackages(0)) {
                val ai = p.applicationInfo ?: continue
                if ((ai.flags and ApplicationInfo.FLAG_SYSTEM) != 0 || p.packageName == c.packageName) continue
                val paths = ArrayList<String>()
                val main = ai.sourceDir ?: continue
                paths.add(main)
                ai.splitSourceDirs?.let { paths.addAll(it) }
                val files = paths.map { File(it) }
                if (files.any { !it.canRead() }) continue
                val label = ai.loadLabel(pm).toString()
                val set = files.joinToString(",") { it.name }
                for (f in files) out.add(P2pItem("apps", f.name, p.packageName, f.length(), file = f, label = label, set = set))
            }
        } catch (e: Exception) { }
        return out
    }

    fun appsDir(c: Context) = File(c.getExternalFilesDir(null) ?: c.filesDir, "apps")

    /** installs one received app. Android asks the person to confirm. Run on a background thread. */
    fun install(c: Context, dir: File) {
        val names = File(dir, "set.txt").readText().split(',').filter { it.isNotEmpty() }
        val files = names.map { File(dir, it) }
        if (files.isEmpty() || files.any { !it.isFile }) throw IOException("Some files of this app did not arrive. Run the transfer again.")
        val installer = c.packageManager.packageInstaller
        val id = installer.createSession(PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL))
        try {
            installer.openSession(id).use { session ->
                for (f in files) {
                    session.openWrite(f.name, 0, f.length()).use { o ->
                        FileInputStream(f).use { i -> i.copyTo(o, P2p.CHUNK) }
                        session.fsync(o)
                    }
                }
                var flags = PendingIntent.FLAG_UPDATE_CURRENT
                if (Build.VERSION.SDK_INT >= 31) flags = flags or PendingIntent.FLAG_MUTABLE
                val pi = PendingIntent.getBroadcast(c, id, Intent(c, InstallReceiver::class.java), flags)
                session.commit(pi.intentSender)
            }
        } catch (e: Exception) {
            try { installer.abandonSession(id) } catch (x: Exception) { }
            throw e
        }
    }

    // ---------------- contacts ----------------
    private val CONTACT_TYPES = listOf("name", "phone_v2", "email_v2", "organization", "postal-address_v2", "note", "website", "contact_event", "nickname", "photo")
        .map { "vnd.android.cursor.item/$it" }

    fun exportContacts(c: Context): P2pItem? {
        val people = LinkedHashMap<Long, LinkedHashMap<String, JSONObject>>()
        val cols = arrayOf("contact_id", "mimetype", "data1", "data2", "data3", "data4", "data5", "data6", "data15")
        c.contentResolver.query(ContactsContract.Data.CONTENT_URI, cols, null, null, "contact_id")?.use { cur ->
            while (cur.moveToNext()) {
                val type = cur.getString(1) ?: continue
                if (type !in CONTACT_TYPES) continue
                try {
                    val row = JSONObject().put("m", type)
                    if (type.endsWith("/photo")) {
                        val b = cur.getBlob(8) ?: continue
                        row.put("p", Base64.encodeToString(b, Base64.NO_WRAP))
                    } else for (i in 1..6) { val v = cur.getString(i + 1); if (v != null) row.put("d$i", v) }
                    people.getOrPut(cur.getLong(0)) { LinkedHashMap() }[row.toString()] = row
                } catch (e: Exception) { }
            }
        }
        if (people.isEmpty()) return null
        val arr = JSONArray()
        for (rows in people.values) arr.put(JSONArray().also { a -> rows.values.forEach { a.put(it) } })
        return dataItem("contacts", arr)
    }

    private fun dataItem(cat: String, arr: JSONArray): P2pItem {
        val b = arr.toString().toByteArray(Charsets.UTF_8)
        return P2pItem(cat, title(cat), "", b.size.toLong(), bytes = b, entries = arr.length())
    }

    private fun contactKey(name: String, phones: Collection<String>) =
        name.trim().lowercase() + "|" + phones.map { p -> p.filter { it.isDigit() }.takeLast(10) }.filter { it.isNotEmpty() }.distinct().sorted().joinToString(",")

    fun importContacts(c: Context, data: ByteArray): String {
        if (!has(c, Manifest.permission.WRITE_CONTACTS) || !has(c, Manifest.permission.READ_CONTACTS)) throw IOException("Contacts access is off on this phone.")
        val names = HashMap<Long, String>(); val phones = HashMap<Long, ArrayList<String>>()
        c.contentResolver.query(ContactsContract.Data.CONTENT_URI, arrayOf("contact_id", "mimetype", "data1"), null, null, null)?.use { cur ->
            while (cur.moveToNext()) {
                val type = cur.getString(1) ?: continue
                if (type.endsWith("/name")) names[cur.getLong(0)] = cur.getString(2) ?: ""
                else if (type.endsWith("/phone_v2")) phones.getOrPut(cur.getLong(0)) { ArrayList() }.add(cur.getString(2) ?: "")
            }
        }
        val have = HashSet<String>()
        for (id in names.keys + phones.keys) have.add(contactKey(names[id] ?: "", phones[id] ?: emptyList<String>()))
        val arr = JSONArray(String(data, Charsets.UTF_8))
        var added = 0; var same = 0; var bad = 0
        for (i in 0 until arr.length()) {
            val rows = arr.getJSONArray(i)
            var name = ""; val tel = ArrayList<String>()
            for (k in 0 until rows.length()) {
                val r = rows.getJSONObject(k); val type = r.optString("m")
                if (type.endsWith("/name")) name = r.optString("d1") else if (type.endsWith("/phone_v2")) tel.add(r.optString("d1"))
            }
            if (!have.add(contactKey(name, tel))) { same++; continue }
            try {
                val ops = ArrayList<ContentProviderOperation>()
                ops.add(ContentProviderOperation.newInsert(ContactsContract.RawContacts.CONTENT_URI).withValue("account_type", null).withValue("account_name", null).build())
                for (k in 0 until rows.length()) {
                    val r = rows.getJSONObject(k); val type = r.optString("m")
                    if (type !in CONTACT_TYPES) continue
                    val b = ContentProviderOperation.newInsert(ContactsContract.Data.CONTENT_URI).withValueBackReference("raw_contact_id", 0).withValue("mimetype", type)
                    if (r.has("p")) {
                        b.withValue("data15", Base64.decode(r.getString("p"), Base64.NO_WRAP))
                    } else {
                        for (d in 1..6) { if (r.has("d$d")) b.withValue("data$d", r.getString("d$d")) }
                    }
                    ops.add(b.build())
                }
                c.contentResolver.applyBatch(ContactsContract.AUTHORITY, ops)
                added++
            } catch (e: Exception) { bad++ }
        }
        return "Contacts: $added added, $same already there" + (if (bad > 0) ", $bad failed" else "")
    }

    // ---------------- call history ----------------
    fun exportCalls(c: Context): P2pItem? {
        val arr = JSONArray()
        c.contentResolver.query(CallLog.Calls.CONTENT_URI, arrayOf("number", "date", "duration", "type"), null, null, null)?.use { cur ->
            while (cur.moveToNext() && arr.length() < 20000)
                arr.put(JSONObject().put("n", cur.getString(0) ?: "").put("t", cur.getLong(1)).put("d", cur.getLong(2)).put("y", cur.getInt(3)))
        }
        return if (arr.length() == 0) null else dataItem("calls", arr)
    }

    fun importCalls(c: Context, data: ByteArray): String {
        if (!has(c, Manifest.permission.WRITE_CALL_LOG) || !has(c, Manifest.permission.READ_CALL_LOG)) throw IOException("Call history access is off on this phone.")
        val have = HashSet<String>()
        c.contentResolver.query(CallLog.Calls.CONTENT_URI, arrayOf("number", "date"), null, null, null)?.use { cur ->
            while (cur.moveToNext()) have.add((cur.getString(0) ?: "") + "|" + cur.getLong(1))
        }
        val arr = JSONArray(String(data, Charsets.UTF_8))
        val batch = ArrayList<ContentValues>()
        var added = 0; var same = 0
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            if (!have.add(o.optString("n") + "|" + o.optLong("t"))) { same++; continue }
            batch.add(ContentValues().apply { put("number", o.optString("n")); put("date", o.optLong("t")); put("duration", o.optLong("d")); put("type", o.optInt("y")); put("new", 0) })
            if (batch.size >= 200) { added += c.contentResolver.bulkInsert(CallLog.Calls.CONTENT_URI, batch.toTypedArray()); batch.clear() }
        }
        if (batch.isNotEmpty()) added += c.contentResolver.bulkInsert(CallLog.Calls.CONTENT_URI, batch.toTypedArray())
        return "Call history: $added added, $same already there"
    }

    // ---------------- calendar ----------------
    private val EVENT_TEXT = listOf("title", "description", "eventLocation", "eventTimezone", "rrule", "exdate", "duration")

    fun exportCalendar(c: Context): P2pItem? {
        val mine = ArrayList<Long>()   // only calendars the person can write to (holiday calendars and the like stay)
        c.contentResolver.query(CalendarContract.Calendars.CONTENT_URI, arrayOf("_id", "calendar_access_level"), null, null, null)?.use { cur ->
            while (cur.moveToNext()) if (cur.getInt(1) >= 500) mine.add(cur.getLong(0))
        }
        if (mine.isEmpty()) return null
        val arr = JSONArray()
        val cols = (EVENT_TEXT + listOf("dtstart", "dtend", "allDay", "original_id")).toTypedArray()
        c.contentResolver.query(CalendarContract.Events.CONTENT_URI, cols, "calendar_id IN (" + mine.joinToString(",") + ") AND deleted=0", null, null)?.use { cur ->
            while (cur.moveToNext() && arr.length() < 20000) {
                if (!cur.isNull(10) || cur.isNull(7)) continue   // changed single dates of a repeating event are left out
                val o = JSONObject()
                for ((i, k) in EVENT_TEXT.withIndex()) cur.getString(i)?.let { o.put(k, it) }
                o.put("dtstart", cur.getLong(7)); if (!cur.isNull(8)) o.put("dtend", cur.getLong(8)); o.put("allDay", cur.getInt(9))
                arr.put(o)
            }
        }
        return if (arr.length() == 0) null else dataItem("calendar", arr)
    }

    /** events go into a local calendar of their own, so nothing is pushed into an online account */
    private fun ownCalendar(c: Context): Long {
        c.contentResolver.query(CalendarContract.Calendars.CONTENT_URI, arrayOf("_id"), "account_name=? AND account_type=?", arrayOf("MOVE IT", "LOCAL"), null)?.use { cur ->
            if (cur.moveToFirst()) return cur.getLong(0)
        }
        val uri = CalendarContract.Calendars.CONTENT_URI.buildUpon().appendQueryParameter("caller_is_syncadapter", "true")
            .appendQueryParameter("account_name", "MOVE IT").appendQueryParameter("account_type", "LOCAL").build()
        val v = ContentValues().apply {
            put("account_name", "MOVE IT"); put("account_type", "LOCAL"); put("name", "moveit"); put("calendar_displayName", "From old phone")
            put("calendar_color", 0xFF2563EB.toInt()); put("calendar_access_level", 700); put("ownerAccount", "MOVE IT"); put("visible", 1); put("sync_events", 1)
        }
        val made = c.contentResolver.insert(uri, v) ?: throw IOException("Could not create a calendar.")
        return made.lastPathSegment?.toLongOrNull() ?: throw IOException("Could not create a calendar.")
    }

    fun importCalendar(c: Context, data: ByteArray): String {
        if (!has(c, Manifest.permission.WRITE_CALENDAR) || !has(c, Manifest.permission.READ_CALENDAR)) throw IOException("Calendar access is off on this phone.")
        val have = HashSet<String>()
        c.contentResolver.query(CalendarContract.Events.CONTENT_URI, arrayOf("title", "dtstart"), "deleted=0", null, null)?.use { cur ->
            while (cur.moveToNext()) have.add((cur.getString(0) ?: "") + "|" + cur.getLong(1))
        }
        val cal = ownCalendar(c)
        val arr = JSONArray(String(data, Charsets.UTF_8))
        var added = 0; var same = 0; var bad = 0
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            val start = o.optLong("dtstart")
            if (!have.add(o.optString("title") + "|" + start)) { same++; continue }
            try {
                val v = ContentValues()
                v.put("calendar_id", cal); v.put("dtstart", start); v.put("allDay", o.optInt("allDay"))
                for (k in listOf("title", "description", "eventLocation", "exdate")) if (o.has(k)) v.put(k, o.getString(k))
                v.put("eventTimezone", o.optString("eventTimezone", java.util.TimeZone.getDefault().id))
                if (o.optString("rrule").isNotEmpty()) {
                    v.put("rrule", o.getString("rrule"))
                    v.put("duration", o.optString("duration").ifEmpty { "P" + maxOf(0L, (o.optLong("dtend", start + 3600000L) - start) / 1000) + "S" })
                } else v.put("dtend", o.optLong("dtend", start + 3600000L))
                if (c.contentResolver.insert(CalendarContract.Events.CONTENT_URI, v) != null) added++ else bad++
            } catch (e: Exception) { bad++ }
        }
        return "Calendar: $added added, $same already there" + (if (bad > 0) ", $bad failed" else "")
    }
}

/** Android reports here what happens with an app install started by [P2pData.install]. */
class InstallReceiver : BroadcastReceiver() {
    @Suppress("DEPRECATION")
    override fun onReceive(context: Context, intent: Intent) {
        val status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, -999)
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            val confirm = intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT) ?: return
            try { context.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (e: Exception) { }
            return
        }
        val text = if (status == PackageInstaller.STATUS_SUCCESS) "App installed."
            else "Not installed: " + (intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "this app may not fit this phone.")
        Toast.makeText(context, text, Toast.LENGTH_LONG).show()
    }
}
