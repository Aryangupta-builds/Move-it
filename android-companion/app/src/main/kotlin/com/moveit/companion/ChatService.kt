package com.moveit.companion

import android.app.ActivityManager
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
 * Keeps Local Chat receiving when its pages are closed (opt-in, with an end time the person chose, see ChatEngine.startBackground).
 * A notification stays visible the whole time, with a Stop button. The CPU and Wi-Fi are kept awake while it runs, which uses battery:
 * that is why it ends by itself. Android can still stop it (battery saver, "force stop", a phone that is switched off): nothing here tries to get around that.
 * It also posts "New chat message" notifications (who it is from, never the text).
 */
class ChatService : Service() {
    private var wl: PowerManager.WakeLock? = null
    private var wf: WifiManager.WifiLock? = null
    private val h = Handler(Looper.getMainLooper())

    private val shown = HashSet<String>()
    private fun noteId(peer: String) = ("xfer$peer").hashCode()

    /** one notification per device with its own progress and Cancel */
    private fun transferNotes() {
        val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
        val now = ChatFileTransfer.busyPeers()
        for (p in now) {
            val (done, total) = ChatFileTransfer.progress(p)
            val name = ChatDevices.get(this, p)?.let { ChatProfiles.nameOf(it) } ?: "a device"
            val cancel = PendingIntent.getService(this, noteId(p), Intent(this, ChatService::class.java).setAction(ACT_CANCEL).putExtra("peer", p), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            nm.notify(noteId(p), builder(this, CH).setContentTitle("Files with $name").setOngoing(true).setOnlyAlertOnce(true)
                .setProgress(100, if (total > 0) (100.0 * done / total).toInt() else 0, total == 0L)
                .addAction(android.R.drawable.ic_delete, "Cancel files", cancel).build())
        }
        for (p in shown - now) nm.cancel(noteId(p))
        shown.clear(); shown.addAll(now)
    }

    private val tick = object : Runnable {
        override fun run() {
            if (!ChatEngine.backgroundActive) { stopSelf(); return }
            try { wl?.acquire(10L * 60 * 1000) } catch (e: Exception) { }   // refreshed every minute, so it can never be left held
            try { transferNotes() } catch (e: Exception) { }
            h.postDelayed(this, 3_000)
        }
    }

    override fun onBind(i: Intent?): IBinder? = null

    override fun onStartCommand(i: Intent?, flags: Int, startId: Int): Int {
        if (i?.action == ACT_STOP) { ChatEngine.stopBackground(this); if (!ChatEngine.backgroundActive) stopSelf(); return START_NOT_STICKY }
        if (i?.action == ACT_CANCEL) {
            val root = ChatMode.filesRoot(this)
            val peer = i?.getStringExtra("peer") ?: return START_NOT_STICKY
            Thread { ChatFileTransfer.cancelActive(peer, root) { p, f -> ChatEngine.sendFileFrame(p, f) } }.start()
            return START_NOT_STICKY
        }
        if (i?.action == ACT_MORE) {
            (getSystemService(NOTIFICATION_SERVICE) as NotificationManager).cancel(INFO)
            if (ChatEngine.backgroundActive) ChatEngine.startBackground(this, 60) else stopSelf()
            return START_NOT_STICKY
        }
        try {
            channel(this, CH, "Chat receiving", NotificationManager.IMPORTANCE_LOW)   // the channel must exist BEFORE startForeground
            val n = build(this)
            if (Build.VERSION.SDK_INT >= 34) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
            else if (Build.VERSION.SDK_INT >= 29) startForeground(NOTE, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
            else startForeground(NOTE, n)
        } catch (e: Exception) { }
        if (!ChatEngine.backgroundActive) { stopSelf(); return START_NOT_STICKY }   // the process was restarted: nothing was authorized for now
        try {
            if (wl == null) wl = (getSystemService(POWER_SERVICE) as PowerManager).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "moveit:chat").also { it.setReferenceCounted(false) }
            wl?.acquire(10L * 60 * 1000)
            if (wf == null) {
                val wm = applicationContext.getSystemService(WIFI_SERVICE) as WifiManager
                wf = wm.createWifiLock(WifiManager.WIFI_MODE_FULL, "moveit:chat").also { it.setReferenceCounted(false) }
            }
            wf?.acquire()
        } catch (e: Exception) { }
        h.removeCallbacks(tick); h.postDelayed(tick, 3_000)
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        h.removeCallbacks(tick)
        for (p in shown) (getSystemService(NOTIFICATION_SERVICE) as NotificationManager).cancel(noteId(p))
        shown.clear()
        try { wl?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        try { wf?.let { if (it.isHeld) it.release() } } catch (e: Exception) { }
        wl = null; wf = null
        super.onDestroy()
    }

    companion object {
        private const val CH = "moveit_chat"; private const val CH_MSG = "moveit_chat_msg"; private const val CH_INFO = "moveit_chat_info"
        private const val NOTE = 7; private const val INFO = 8
        private const val ACT_STOP = "com.moveit.companion.CHAT_STOP"
        private const val ACT_CANCEL = "com.moveit.companion.CHAT_CANCEL_FILES"
        private const val ACT_MORE = "com.moveit.companion.CHAT_MORE"

        private fun action(c: Context, code: Int, act: String) = PendingIntent.getService(c, code, Intent(c, ChatService::class.java).setAction(act), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

        private val messageNotes = java.util.concurrent.ConcurrentHashMap.newKeySet<Int>()
        fun clearMessageNotes(c: Context) {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            for (id in messageNotes) nm.cancel(id)
            messageNotes.clear(); nm.cancel(INFO)
        }

        fun start(c: Context) {
            try { channel(c, CH, "Chat receiving", NotificationManager.IMPORTANCE_LOW) } catch (e: Exception) { }
            val i = Intent(c, ChatService::class.java)
            if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i) else c.startService(i)
        }

        fun stop(c: Context) { try { c.stopService(Intent(c, ChatService::class.java)) } catch (e: Exception) { } }

        private fun channel(c: Context, id: String, name: String, importance: Int): NotificationManager {
            val nm = c.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(id, name, importance))
            return nm
        }

        @Suppress("DEPRECATION")
        private fun builder(c: Context, ch: String): Notification.Builder {
            val open = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, ch) else Notification.Builder(c)
            return b.setSmallIcon(android.R.drawable.stat_notify_chat).setContentIntent(open)
        }

        @Suppress("DEPRECATION")
        private fun build(c: Context): Notification {
            val u = ChatEngine.backgroundUntil
            val text = (if (u == 1L) "Until the file transfer finishes" else if (u == Long.MAX_VALUE) "Until you stop it" else "Until " + android.text.format.DateFormat.getTimeFormat(c).format(java.util.Date(u))) + ". Messages travel encrypted."
            val stop = PendingIntent.getService(c, 1, Intent(c, ChatService::class.java).setAction(ACT_STOP), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
            val b = builder(c, CH).setContentTitle("Chat is receiving messages").setContentText(text).setOngoing(true).setOnlyAlertOnce(true)
                .addAction(android.R.drawable.ic_menu_close_clear_cancel, "Stop", stop)
            return b.build()
        }

        private fun foreground(c: Context): Boolean = try {
            val info = ActivityManager.RunningAppProcessInfo(); ActivityManager.getMyMemoryState(info)
            info.importance == ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND   // a screen of this app is open (a foreground service alone does not count)
        } catch (e: Exception) { false }

        /** a new chat message: who it is from, never what it says. Not posted while that conversation is on screen. */
        fun messageNote(c: Context, peer: String) {
            try {
                if (ChatEngine.visiblePeer == peer && foreground(c)) return
                if (ChatStore.muted(c, peer)) return   // Mute (Phase 5)
                val nm = channel(c, CH_MSG, "Chat messages", NotificationManager.IMPORTANCE_DEFAULT)
                if (!nm.areNotificationsEnabled()) return
                val name = if (peer.startsWith("g:")) "group \"" + (ChatGroups.get(c, peer.substring(2))?.name ?: "?") + "\"" else ChatDevices.get(c, peer)?.let { ChatProfiles.nameOf(it) } ?: "a device"
                messageNotes.add(("chat" + peer).hashCode())
                nm.notify(("chat" + peer).hashCode(), builder(c, CH_MSG).setContentTitle("New chat message").setContentText(if (ChatMode.incognito(c)) "Incognito chat" else "From $name").setAutoCancel(true).build())
            } catch (e: Exception) { }
        }

        /** a clipboard item from a paired device: who and what kind, never the content. With an id it has a Copy button (opens Move It, which then copies: Android only lets the app in front use the clipboard reliably). */
        fun clipNote(c: Context, title: String, text: String, id: String?) {
            try {
                val nm = channel(c, "moveit_chat_clip", "Clipboard from paired devices", NotificationManager.IMPORTANCE_DEFAULT)
                if (!nm.areNotificationsEnabled()) return
                val b = builder(c, "moveit_chat_clip").setContentTitle(title).setContentText(text).setAutoCancel(true)
                if (id != null) {
                    val copy = PendingIntent.getActivity(c, id.hashCode(), Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_NEW_TASK).putExtra("clip_copy", id), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                    b.addAction(android.R.drawable.ic_menu_edit, "Copy", copy)
                }
                nm.notify(("clip" + (id ?: "done")).hashCode(), b.build())
            } catch (e: Exception) { }
        }

        /** a short notice (the end is near, or the time is over) */
        fun info(c: Context, title: String, text: String, extend: Boolean = false) {
            try {
                val nm = channel(c, CH_INFO, "Chat notices", NotificationManager.IMPORTANCE_DEFAULT)
                if (!nm.areNotificationsEnabled()) return
                val b = builder(c, CH_INFO).setContentTitle(title).setContentText(text).setAutoCancel(true)
                if (extend) b.addAction(android.R.drawable.ic_menu_recent_history, "Keep 1 more hour", action(c, 3, ACT_MORE))
                nm.notify(INFO, b.build())
            } catch (e: Exception) { }
        }
    }
}
