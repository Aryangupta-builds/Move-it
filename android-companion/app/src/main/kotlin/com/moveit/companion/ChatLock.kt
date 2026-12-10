package com.moveit.companion

import android.app.Activity
import android.app.Dialog
import android.app.KeyguardManager
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.SystemClock

/**
 * Local Chat app lock: the phone's own screen lock (fingerprint, face, PIN, pattern) before the chat pages are shown. Off by default.
 * It asks again after the app was away for more than a minute. It hides the pages; the saved messages are sealed separately (ChatVault).
 */
internal object ChatLock {
    const val REQ = 7341
    private const val GRACE_MS = 60_000L
    private var unlocked = false
    private var leftAt = 0L
    private var next: (() -> Unit)? = null
    private var cover: Dialog? = null

    private fun prefs(c: Context) = c.getSharedPreferences("moveit_chat_lock", Context.MODE_PRIVATE)
    fun on(c: Context) = prefs(c).getBoolean("on", false)

    /** true = go on now. false = the phone asks first and [then] runs after a successful check. */
    fun pass(a: Activity, then: () -> Unit): Boolean {
        if (!on(a) || unlocked) return true
        ask(a, then)
        return false
    }

    private fun ask(a: Activity, then: () -> Unit) {
        val km = a.getSystemService(Context.KEYGUARD_SERVICE) as KeyguardManager
        @Suppress("DEPRECATION")
        val i: Intent? = km.createConfirmDeviceCredentialIntent("Move It Chat", "Unlock to open Chat")
        if (i == null) { android.widget.Toast.makeText(a, "Set a screen lock in the phone's Settings to open Chat.", android.widget.Toast.LENGTH_LONG).show(); return }
        next = then
        a.startActivityForResult(i, REQ)
    }

    fun onResult(ok: Boolean) {
        val then = next; next = null
        if (!ok) return
        unlocked = true; leftAt = 0L
        cover?.dismiss(); cover = null
        then?.invoke()
    }

    /** turning the lock on or off needs the screen lock too */
    fun toggle(a: Activity, done: () -> Unit) {
        val want = !on(a)
        ask(a) { prefs(a).edit().putBoolean("on", want).commit(); hideRecents(a); done() }
    }

    fun hideRecents(a: Activity) { if (Build.VERSION.SDK_INT >= 33) a.setRecentsScreenshotEnabled(!on(a)) }

    fun left() { if (leftAt == 0L) leftAt = SystemClock.elapsedRealtime() }

    fun back(a: Activity, inChat: Boolean) {
        val away = leftAt != 0L && SystemClock.elapsedRealtime() - leftAt > GRACE_MS
        leftAt = 0L
        if (!away) return
        unlocked = false
        if (!on(a) || !inChat || cover != null) return
        val d = Dialog(a, android.R.style.Theme_Black_NoTitleBar_Fullscreen)
        d.setCancelable(false)
        d.setContentView(android.widget.Button(a).apply { text = "Chat is locked. Tap to unlock."; setOnClickListener { ask(a) { } } })
        d.setOnKeyListener { _, key, e -> if (key == android.view.KeyEvent.KEYCODE_BACK && e.action == android.view.KeyEvent.ACTION_UP) { a.moveTaskToBack(true); true } else false }
        cover = d
        d.show()
    }

    /** the activity is going away: its window must not be kept */
    fun gone() { cover?.dismiss(); cover = null; next = null }
}
