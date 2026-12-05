package com.moveit.companion

import android.app.Activity
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.IBinder
import android.provider.Telephony
import android.widget.Toast
import org.xmlpull.v1.XmlPullParser

/**
 * Putting text messages back on a phone (file made by "Save a copy of text messages", or by SMS Backup & Restore).
 * Android lets only the DEFAULT SMS app write messages, so MOVE IT is the default SMS app for the few seconds the restore needs,
 * then the person sets the normal SMS app back (the app opens that screen). The four classes below only exist so that Android
 * accepts MOVE IT as a candidate: new messages that arrive during that time are saved, nothing else is done with them.
 * Messages already on the phone (same number, time and type) are skipped, so a second restore adds nothing twice. Nothing is sent anywhere. MMS are not restored.
 */
object SmsRestore {
    class Result(val added: Int, val skipped: Int, val failed: Int, val error: String)

    private fun key(a: String?, d: Long, t: Int) = (a ?: "") + "|" + d + "|" + t

    /** runs on a background thread; [progress] gets the number done so far (any thread) */
    fun run(ctx: Context, src: Uri, progress: (Int) -> Unit): Result {
        var added = 0; var skipped = 0; var failed = 0
        try {
            val cr = ctx.contentResolver
            val have = HashSet<String>()
            cr.query(Telephony.Sms.CONTENT_URI, arrayOf("address", "date", "type"), null, null, null)?.use { c ->
                while (c.moveToNext()) have.add(key(c.getString(0), c.getLong(1), c.getInt(2)))
            }
            val ins = cr.openInputStream(src) ?: return Result(0, 0, 0, "Could not open the file.")
            ins.use { st ->
                val p = android.util.Xml.newPullParser()
                p.setInput(st, "UTF-8")
                var ev = p.eventType
                var seen = 0
                while (ev != XmlPullParser.END_DOCUMENT) {
                    if (ev == XmlPullParser.START_TAG && p.name == "sms") {
                        seen++
                        val addr = p.getAttributeValue(null, "address")
                        val body = p.getAttributeValue(null, "body") ?: ""
                        val date = p.getAttributeValue(null, "date")?.toLongOrNull() ?: 0L
                        val type = p.getAttributeValue(null, "type")?.toIntOrNull() ?: 1
                        val read = p.getAttributeValue(null, "read")?.toIntOrNull() ?: 1
                        if (addr == null || type < 1 || type > 6) failed++
                        else if (!have.add(key(addr, date, type))) skipped++
                        else {
                            val cv = ContentValues()
                            cv.put("address", addr); cv.put("body", body); cv.put("date", date); cv.put("type", type)
                            cv.put("read", read); cv.put("seen", 1)
                            val u = try { cr.insert(Telephony.Sms.CONTENT_URI, cv) } catch (e: Exception) { null }
                            if (u != null) added++ else failed++
                        }
                        if (seen % 50 == 0) progress(seen)
                    }
                    ev = p.next()
                }
            }
        } catch (e: Exception) { return Result(added, skipped, failed, e.message ?: "The file could not be read.") }
        return Result(added, skipped, failed, "")
    }

    fun isDefault(ctx: Context) = Telephony.Sms.getDefaultSmsPackage(ctx) == ctx.packageName
    fun currentDefault(ctx: Context): String? = Telephony.Sms.getDefaultSmsPackage(ctx)
}

/** a text message arrives while MOVE IT is the default SMS app: keep it, so nothing is lost during the restore */
class SmsDeliverReceiver : BroadcastReceiver() {
    override fun onReceive(ctx: Context, intent: Intent) {
        if (intent.action != Telephony.Sms.Intents.SMS_DELIVER_ACTION) return
        try {
            val parts = Telephony.Sms.Intents.getMessagesFromIntent(intent) ?: return
            if (parts.isEmpty()) return
            val sb = StringBuilder()
            for (m in parts) sb.append(m.messageBody ?: "")
            val cv = ContentValues()
            cv.put("address", parts[0].originatingAddress ?: ""); cv.put("body", sb.toString())
            cv.put("date", System.currentTimeMillis()); cv.put("date_sent", parts[0].timestampMillis)
            cv.put("type", 1); cv.put("read", 0); cv.put("seen", 0)
            ctx.contentResolver.insert(Telephony.Sms.Inbox.CONTENT_URI, cv)
        } catch (e: Exception) { }
    }
}

/** needed only so that Android accepts MOVE IT as a default SMS app candidate */
class MmsDeliverReceiver : BroadcastReceiver() {
    override fun onReceive(ctx: Context, intent: Intent) { }
}

class RespondViaMessageService : Service() {
    override fun onBind(i: Intent?): IBinder? = null
    override fun onStartCommand(i: Intent?, f: Int, id: Int): Int { stopSelf(); return START_NOT_STICKY }
}

/** opens if someone taps a phone number while MOVE IT is the default SMS app: says what to do and closes */
class SmsComposeActivity : Activity() {
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        Toast.makeText(this, "Move It is not a messaging app. Set your normal messaging app as the default again.", Toast.LENGTH_LONG).show()
        finish()
    }
}
