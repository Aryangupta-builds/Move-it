package com.moveit.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import java.util.concurrent.atomic.AtomicBoolean

/** What a finished backup / restore tells the person. [smsUri] is set when a restored backup holds text messages (a button then offers to put them back). */
class BackupResult(val title: String, val msg: String, val smsUri: Uri? = null)

/** handed to the running job: report progress, and ask whether the person pressed Stop */
class Reporter {
    val stopped: Boolean get() = BackupRun.stop.get()
    fun progress(line: String, pct: Int) = BackupRun.report(line, pct, false)
}

/** The one backup / restore that may run at a time. The job runs inside [BackupService], so it goes on when the app is closed or the screen is off. */
object BackupRun {
    @Volatile var active = false
    @Volatile var title = ""
    @Volatile var line = ""
    @Volatile var pct = -1
    val stop = AtomicBoolean(false)
    @Volatile var work: ((Reporter) -> BackupResult)? = null
    @Volatile private var result: BackupResult? = null
    @Volatile private var listener: (() -> Unit)? = null
    @Volatile private var dismiss: (() -> Unit)? = null
    @Volatile var onTick: (() -> Unit)? = null
    @Volatile private var last = 0L

    fun attach(l: () -> Unit, d: () -> Unit) { listener = l; dismiss = d }
    fun detach() { try { dismiss?.invoke() } catch (e: Exception) { }; listener = null; dismiss = null }
    val hasResult: Boolean get() = result != null
    fun takeResult(): BackupResult? { val r = result; result = null; return r }

    @Synchronized fun begin(t: String, w: (Reporter) -> BackupResult): Boolean {
        if (active) return false
        title = t; line = "Starting..."; pct = -1; result = null; work = w; stop.set(false); active = true
        return true
    }

    fun report(l: String, p: Int, force: Boolean) {
        line = l; pct = p
        val now = System.currentTimeMillis()
        if (!force && now - last < 250) return
        last = now
        try { onTick?.invoke() } catch (e: Exception) { }
        try { listener?.invoke() } catch (e: Exception) { }
    }

    /** true when a screen was there to show the result */
    fun finish(r: BackupResult): Boolean {
        result = r; active = false; work = null; onTick = null
        val l = listener
        if (l != null) { try { l() } catch (e: Exception) { } }
        return l != null
    }
}

/** Foreground service that carries a backup / restore: keeps the process and the CPU awake with the screen off, shows progress with a Stop button. */
class BackupService : Service() {
    private var wl: PowerManager.WakeLock? = null
    private var running = false
    @Volatile private var timedOut = false

    override fun onBind(i: Intent?): IBinder? = null

    override fun onStartCommand(i: Intent?, flags: Int, startId: Int): Int {
        if (i?.action == ACT_STOP) { BackupRun.stop.set(true); BackupRun.report("Stopping...", BackupRun.pct, true); return START_NOT_STICKY }
        try {
            val n = build(this)
            if (Build.VERSION.SDK_INT >= 29) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC) else startForeground(NOTE, n)
        } catch (e: Exception) { }
        val w = BackupRun.work
        if (running || w == null || !BackupRun.active) { if (!running) stopSelf(); return START_NOT_STICKY }
        running = true
        try {
            val pm = getSystemService(POWER_SERVICE) as PowerManager
            wl = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "moveit:backup").also { it.setReferenceCounted(false); it.acquire(6L * 60 * 60 * 1000) }
        } catch (e: Exception) { }
        val app = applicationContext
        BackupRun.onTick = { try { channel(app).notify(NOTE, build(app)) } catch (e: Exception) { } }
        // Android 15 lets a data-sync service run about 6 hours a day. Stop cleanly a little before that, so the result says what happened.
        val timer = android.os.Handler(android.os.Looper.getMainLooper())
        val limit = Runnable { timedOut = true; BackupRun.stop.set(true); BackupRun.report("Time limit reached, stopping...", BackupRun.pct, true) }
        if (Build.VERSION.SDK_INT >= 35) timer.postDelayed(limit, 5L * 60 * 60 * 1000 + 40 * 60 * 1000)
        Thread {
            var r = try { w(Reporter()) } catch (e: Throwable) { BackupResult("Backup failed", e.message ?: "Unknown error") }
            timer.removeCallbacks(limit)
            if (timedOut) r = BackupResult("Stopped at Android's time limit", "Android allows a background transfer about 6 hours at a time, so Move It stopped it. Start it again to carry on; nothing already copied is lost.\n\n" + r.msg, r.smsUri)
            val seen = BackupRun.finish(r)
            if (!seen) finished(app, r)
            try { wl?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
            @Suppress("DEPRECATION") stopForeground(true)
            stopSelf()
        }.start()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        try { wl?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        super.onDestroy()
    }

    companion object {
        private const val CH = "moveit_backup"; private const val NOTE = 3; private const val DONE = 4
        private const val ACT_STOP = "com.moveit.companion.BACKUP_STOP"

        fun start(c: Context) {
            val i = Intent(c, BackupService::class.java)
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i) else c.startService(i)
        }

        private fun channel(c: Context): NotificationManager {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(CH, "Backup", NotificationManager.IMPORTANCE_LOW))
            return nm
        }

        @Suppress("DEPRECATION")
        private fun builder(c: Context): Notification.Builder {
            val open = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, CH) else Notification.Builder(c)
            return b.setSmallIcon(android.R.drawable.stat_sys_upload).setContentIntent(open)
        }

        @Suppress("DEPRECATION")
        fun build(c: Context): Notification {
            channel(c)
            val p = BackupRun.pct
            val b = builder(c).setContentTitle(if (p >= 0) BackupRun.title + "  •  " + p + "%" else BackupRun.title)
                .setContentText(BackupRun.line.replace('\n', ' ')).setOngoing(true).setOnlyAlertOnce(true)
            if (p >= 0) b.setProgress(100, p.coerceIn(0, 100), false) else b.setProgress(0, 0, true)
            val stop = PendingIntent.getService(c, 1, Intent(c, BackupService::class.java).setAction(ACT_STOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            b.addAction(android.R.drawable.ic_menu_close_clear_cancel, "Stop", stop)
            return b.build()
        }

        private fun finished(c: Context, r: BackupResult) {
            if (!TransferService.doneNoteOn(c)) return
            try {
                channel(c).notify(DONE, builder(c).setContentTitle(r.title).setContentText(r.msg.substringBefore('\n')).setSmallIcon(android.R.drawable.stat_sys_upload_done).setAutoCancel(true).build())
            } catch (e: Exception) { }
        }
    }
}
