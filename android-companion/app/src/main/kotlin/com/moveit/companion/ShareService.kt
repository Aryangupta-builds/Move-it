package com.moveit.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager

/**
 * Keeps "Share with a link" running in the background: the process stays alive and the CPU and Wi-Fi stay awake with the screen off or the app closed.
 * The notification shows files downloaded and time left, with Stop and +15 min buttons, and says that it keeps running in the background.
 * It goes away when the link stops (Stop, time is up, or every file was downloaded). On Android 14+ it uses the "special use" type,
 * because Android 15 limits the "data sync" type to about 6 hours and a link can live for days.
 */
class ShareService : Service() {
    private var wl: PowerManager.WakeLock? = null
    private var wf: WifiManager.WifiLock? = null
    private val h = Handler(Looper.getMainLooper())

    private val tick = object : Runnable {
        override fun run() {
            val s = ShareRun.server
            if (s == null || !s.alive()) return
            try { ShareRun.retryIfNeeded() } catch (e: Exception) { }
            try { wl?.acquire(10L * 60 * 1000) } catch (e: Exception) { }   // refreshed every few seconds, so it can never be left held
            try { channel(this@ShareService).notify(NOTE, build(this@ShareService)) } catch (e: Exception) { }
            h.postDelayed(this, 5000)
        }
    }

    override fun onBind(i: Intent?): IBinder? = null

    override fun onStartCommand(i: Intent?, flags: Int, startId: Int): Int {
        val s = ShareRun.server
        if (i?.action == ACT_STOP) { s?.stop("You stopped sharing"); if (s == null) stopSelf(); return START_NOT_STICKY }
        if (i?.action == ACT_EXTEND) {
            s?.extend(15 * 60_000L)
            try { channel(this).notify(NOTE, build(this)) } catch (e: Exception) { }
            return START_NOT_STICKY
        }
        try {
            channel(this)   // the notification channel must exist BEFORE startForeground, or Android kills the app ("Bad notification for startForeground")
            val n = build(this)
            if (Build.VERSION.SDK_INT >= 34) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
            else if (Build.VERSION.SDK_INT >= 29) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
            else startForeground(NOTE, n)
        } catch (e: Exception) { }
        if (s == null || !s.alive()) { stopSelf(); return START_NOT_STICKY }   // the process was restarted: there is no share to keep
        try {
            if (wl == null) wl = (getSystemService(POWER_SERVICE) as PowerManager).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "moveit:share").also { it.setReferenceCounted(false) }
            wl?.acquire(10L * 60 * 1000)
            if (wf == null) {
                val wm = applicationContext.getSystemService(WIFI_SERVICE) as WifiManager
                @Suppress("DEPRECATION")
                val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
                wf = wm.createWifiLock(mode, "moveit:share").also { it.setReferenceCounted(false) }
            }
            wf?.acquire()
        } catch (e: Exception) { }
        h.removeCallbacks(tick); h.postDelayed(tick, 5000)
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        h.removeCallbacks(tick)
        try { wl?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        try { wf?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        wl = null; wf = null
        super.onDestroy()
    }

    companion object {
        private const val CH = "moveit_share"; private const val NOTE = 5; private const val DONE = 6
        private const val ACT_STOP = "com.moveit.companion.SHARE_STOP"
        private const val ACT_EXTEND = "com.moveit.companion.SHARE_EXTEND"

        fun start(c: Context) {
            try { channel(c) } catch (e: Exception) { }   // create the channel first (see onStartCommand)
            val i = Intent(c, ShareService::class.java)
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i) else c.startService(i)
        }

        /** the link ended: remove the running notification and, if allowed, leave a short "stopped" one with the reason */
        fun stopNow(c: Context, reason: String) {
            try { c.stopService(Intent(c, ShareService::class.java)) } catch (e: Exception) { }
            if (!TransferService.doneNoteOn(c)) return
            try {
                channel(c).notify(DONE, builder(c).setContentTitle("Link sharing stopped").setContentText(reason)
                    .setSmallIcon(android.R.drawable.stat_sys_upload_done).setAutoCancel(true).build())
            } catch (e: Exception) { }
        }

        private fun channel(c: Context): NotificationManager {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(CH, "Link sharing", NotificationManager.IMPORTANCE_LOW))
            return nm
        }

        @Suppress("DEPRECATION")
        private fun builder(c: Context): Notification.Builder {
            val open = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, CH) else Notification.Builder(c)
            return b.setSmallIcon(android.R.drawable.stat_sys_upload).setContentIntent(open)
        }

        private fun left(ms: Long): String {
            val m = (ms + 59_999L) / 60_000L
            return if (m < 1) "under 1 min" else if (m < 60) "$m min" else if (m < 1440) "${m / 60} h ${m % 60} min" else "${m / 1440} d ${(m % 1440) / 60} h"
        }

        @Suppress("DEPRECATION")
        fun build(c: Context): Notification {
            val s = ShareRun.server
            val line = if (s == null) "Sharing a link" else {
                val head = s.filesDone.toString() + " of " + s.files.size + (if (s.files.size == 1) " file" else " files") + " downloaded"
                val stops = if (s.allDoneAt != 0L && s.autoStop) "closing in " + left(s.stopsInMs()) else "stops in " + left(s.stopsInMs())
                "$head  \u2022  $stops"
            }
            val b = builder(c).setContentTitle("Sharing with a link").setContentText(line).setOngoing(true).setOnlyAlertOnce(true)
                .setStyle(Notification.BigTextStyle().bigText(line + "\nRunning in the background. It keeps going if you close the app, and this notification stays until the link stops."))
            val stop = PendingIntent.getService(c, 11, Intent(c, ShareService::class.java).setAction(ACT_STOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val more = PendingIntent.getService(c, 12, Intent(c, ShareService::class.java).setAction(ACT_EXTEND), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            b.addAction(android.R.drawable.ic_menu_close_clear_cancel, "Stop", stop)
            b.addAction(android.R.drawable.ic_input_add, "+15 min", more)
            return b.build()
        }
    }
}
