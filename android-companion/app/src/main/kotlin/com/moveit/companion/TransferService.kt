package com.moveit.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager

/** Runs while a migration is connected / sending: keeps the process and the CPU awake so the transfer goes on with the screen off.
 *  Its notification has a real progress bar (update() is called while files are sent) and a "finished" notification is posted at the end. */
class TransferService : Service() {
    private var wl: PowerManager.WakeLock? = null

    override fun onBind(i: Intent?): IBinder? = null

    override fun onStartCommand(i: Intent?, flags: Int, startId: Int): Int {
        try {
            val n = build(this, "Move It is working. Files keep moving with the screen off.", -1)
            if (Build.VERSION.SDK_INT >= 29) startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC) else startForeground(1, n)
            if (wl?.isHeld != true) {
                val pm = getSystemService(POWER_SERVICE) as PowerManager
                wl = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "moveit:transfer").also { it.setReferenceCounted(false); it.acquire(6L * 60 * 60 * 1000) }
            }
        } catch (e: Exception) { }
        return START_NOT_STICKY
    }

    /** Android 15 ends a dataSync foreground service after about 6 hours and calls this: the service must stop itself, otherwise the system stops the app.
     *  (No "override": the project compiles against Android 14, where this method does not exist yet. The system still finds it by name. With compileSdk 35 or higher add "override".) */
    fun onTimeout(startId: Int, fgsType: Int) {
        release()
        try {
            channel(this).notify(3, builder(this).setContentText("Android stopped background transfer. Open Move It to check it.").setAutoCancel(true).build())
        } catch (e: Exception) { }
        try { stopSelf() } catch (e: Exception) { }
    }

    override fun onDestroy() {
        release()
        lastNoteAt = 0L
        super.onDestroy()
    }

    private fun release() {
        try { wl?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        wl = null
    }

    companion object {
        private const val CH = "moveit_transfer"
        @Volatile private var lastNoteAt = 0L

        private fun channel(c: Context): NotificationManager {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(CH, "Transfer", NotificationManager.IMPORTANCE_LOW))
            return nm
        }

        @Suppress("DEPRECATION")
        private fun builder(c: Context): Notification.Builder {
            val pi = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, CH) else Notification.Builder(c)
            return b.setContentTitle("Move It").setSmallIcon(android.R.drawable.stat_sys_upload).setContentIntent(pi)
        }

        /** pct 0..100 shows a progress bar, -1 shows none */
        fun build(c: Context, text: String, pct: Int): Notification {
            channel(c)
            val b = builder(c).setContentText(text).setOngoing(true).setOnlyAlertOnce(true)
            if (pct >= 0) b.setProgress(100, pct.coerceIn(0, 100), false).setContentTitle("Move It  •  $pct%")
            return b.build()
        }

        /** updates the running notification (same id as the foreground one) */
        fun update(c: Context, file: String, pct: Int) {
            val now = android.os.SystemClock.elapsedRealtime()
            if (pct < 100 && now - lastNoteAt < 700) return   // Android drops notifications that come too fast
            lastNoteAt = now
            try { channel(c).notify(1, build(c, if (showFile(c)) file else "", pct)) } catch (e: Exception) { }
        }

        /**
         * Phase 9: several transfers at once. ONE notification (same id as the foreground one) with the total bar and one line per device
         * ("Receiving from" or "Sending to", name and percent). items: name and percent of every device that is still running.
         */
        fun updateAll(c: Context, items: List<Pair<String, Int>>, pct: Int, sending: Boolean) {
            val now = android.os.SystemClock.elapsedRealtime()
            if (pct < 100 && now - lastNoteAt < 700) return   // Android drops notifications that come too fast
            lastNoteAt = now
            try {
                val title = "Move It  \u2022  " + items.size + (if (items.size == 1) " transfer" else " transfers") + "  \u2022  " + pct.coerceIn(0, 100) + "%"
                val inbox = Notification.InboxStyle().setBigContentTitle(title)
                for (it in items.take(6)) inbox.addLine(it.first + "  " + it.second + "%")
                if (items.size > 6) inbox.addLine("and " + (items.size - 6) + " more")
                val text = (if (sending) "Sending to " else "Receiving from ") + items.joinToString(", ") { it.first }
                val b = builder(c).setContentTitle(title).setContentText(text).setOngoing(true).setOnlyAlertOnce(true)
                    .setProgress(100, pct.coerceIn(0, 100), false).setStyle(inbox)
                channel(c).notify(1, b.build())
            } catch (e: Exception) { }
        }

        /** Settings: the progress notification shows the percentage only (false) or the percentage and the file name (true, default) */
        fun showFile(c: Context): Boolean = try { c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("note_file", true) } catch (e: Exception) { true }

        /** a normal notification when the transfer is over */
        fun doneNoteOn(c: Context): Boolean = try { c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("note_done", true) } catch (e: Exception) { true }

        fun finished(c: Context, title: String, text: String) {
            if (!doneNoteOn(c)) return
            try {
                val nm = channel(c)
                nm.notify(2, builder(c).setContentTitle(title).setContentText(text).setSmallIcon(android.R.drawable.stat_sys_upload_done).setAutoCancel(true).build())
            } catch (e: Exception) { }
        }
    }
}
