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
 * Keeps Web Chat running in the background: the process stays alive and the CPU and Wi-Fi stay awake with the screen off or the app closed,
 * so a link can be shared through another app without the chat closing. A notification stays visible the whole time, with Stop and +15 min.
 * It ends when the chat ends (Stop, or the time the person chose is up). Android can still stop it (battery saver, "force stop"): nothing here tries to get around that.
 */
class WebChatService : Service() {
    private var wl: PowerManager.WakeLock? = null
    private var wf: WifiManager.WifiLock? = null
    private val h = Handler(Looper.getMainLooper())

    private val tick = object : Runnable {
        override fun run() {
            try { WebChat.tick() } catch (e: Exception) { }
            if (!WebChat.running) { stopSelf(); return }
            try { wl?.acquire(10L * 60 * 1000) } catch (e: Exception) { }   // refreshed every few seconds, so it can never be left held
            try { channel(this@WebChatService).notify(NOTE, build(this@WebChatService)) } catch (e: Exception) { }
            h.postDelayed(this, 5000)
        }
    }

    override fun onBind(i: Intent?): IBinder? = null

    override fun onStartCommand(i: Intent?, flags: Int, startId: Int): Int {
        if (i?.action == ACT_STOP) { WebChat.stop(); stopSelf(); return START_NOT_STICKY }
        if (i?.action == ACT_EXTEND) {
            WebChat.extend(15 * 60_000L)
            try { channel(this).notify(NOTE, build(this)) } catch (e: Exception) { }
            return START_NOT_STICKY
        }
        try {
            channel(this)   // the notification channel must exist BEFORE startForeground
            val n = build(this)
            if (Build.VERSION.SDK_INT >= 34) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
            else if (Build.VERSION.SDK_INT >= 29) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
            else startForeground(NOTE, n)
        } catch (e: Exception) { }
        if (!WebChat.running) { stopSelf(); return START_NOT_STICKY }   // the process was restarted: there is no chat to keep
        try {
            if (wl == null) wl = (getSystemService(POWER_SERVICE) as PowerManager).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "moveit:webchat").also { it.setReferenceCounted(false) }
            wl?.acquire(10L * 60 * 1000)
            if (wf == null) {
                val wm = applicationContext.getSystemService(WIFI_SERVICE) as WifiManager
                @Suppress("DEPRECATION")
                val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
                wf = wm.createWifiLock(mode, "moveit:webchat").also { it.setReferenceCounted(false) }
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
        private const val CH = "moveit_webchat"; private const val NOTE = 7
        private const val ACT_STOP = "com.moveit.companion.WEBCHAT_STOP"
        private const val ACT_EXTEND = "com.moveit.companion.WEBCHAT_EXTEND"

        fun start(c: Context) {
            try { channel(c) } catch (e: Exception) { }
            val i = Intent(c, WebChatService::class.java)
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i) else c.startService(i)
        }

        fun stopNow(c: Context) { try { c.stopService(Intent(c, WebChatService::class.java)) } catch (e: Exception) { } }

        /** draws the notification again (the time left changed) */
        fun refresh(c: Context) { try { channel(c).notify(NOTE, build(c)) } catch (e: Exception) { } }

        private fun channel(c: Context): NotificationManager {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(CH, "Web Chat", NotificationManager.IMPORTANCE_LOW))
            return nm
        }

        @Suppress("DEPRECATION")
        private fun builder(c: Context): Notification.Builder {
            val open = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, CH) else Notification.Builder(c)
            return b.setSmallIcon(android.R.drawable.stat_notify_chat).setContentIntent(open)
        }

        private fun left(ms: Long): String {
            val m = (ms + 59_999L) / 60_000L
            return if (m < 1) "under 1 min" else if (m < 60) "$m min" else "${m / 60} h ${m % 60} min"
        }

        @Suppress("DEPRECATION")
        fun build(c: Context): Notification {
            val ms = WebChat.timeLeftMs()
            val where = if (WebChat.globalWanted) "Internet link on" else "This Wi-Fi"
            val line = where + "  \u2022  " + (if (ms == Long.MAX_VALUE) "stays on until you stop it" else "stops in " + left(ms))
            val b = builder(c).setContentTitle("Web Chat is on").setContentText(line).setOngoing(true).setOnlyAlertOnce(true)
                .setStyle(Notification.BigTextStyle().bigText(line + "\nRunning in the background. It keeps going if you close the app, and this notification stays until the chat ends."))
            val stop = PendingIntent.getService(c, 21, Intent(c, WebChatService::class.java).setAction(ACT_STOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            b.addAction(android.R.drawable.ic_menu_close_clear_cancel, "Stop", stop)
            if (WebChat.stopAt != 0L) {
                val more = PendingIntent.getService(c, 22, Intent(c, WebChatService::class.java).setAction(ACT_EXTEND), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                b.addAction(android.R.drawable.ic_input_add, "+15 min", more)
            }
            return b.build()
        }
    }
}
