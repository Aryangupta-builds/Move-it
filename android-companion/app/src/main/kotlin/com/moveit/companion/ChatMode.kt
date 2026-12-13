package com.moveit.companion

import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.IBinder
import java.io.File

/**
 * Chat mode: Normal or Incognito. Only the CHOICE is saved.
 * Incognito: messages and read marks live in memory only; files (too big for memory) go to cacheDir/incognito and are deleted when the app is closed,
 * and again at the next process start in case Android killed the app without warning. The Normal history stays on disk, untouched and hidden.
 * Pairings, names and settings are not part of this: they stay saved.
 */
object ChatMode {
    private fun prefs(c: Context) = c.getSharedPreferences("moveit_chat_mode", Context.MODE_PRIVATE)
    fun incognito(c: Context): Boolean = prefs(c).getBoolean("incognito", false)

    /** the Local Chat switch in Settings. ON by default; the person can turn it off (then: no Chat card, no listener, no open port). */
    fun enabled(c: Context): Boolean = prefs(c).getBoolean("enabled", true)

    fun setEnabled(c: Context, on: Boolean) {
        prefs(c).edit().putBoolean("enabled", on).commit()
        if (on) return
        if (ChatRemote.enabled(c)) ChatRemote.setEnabled(c, false)   // internet access does not stay on behind a switched-off chat
        WebChat.stop()
        ChatServerJoin.stop()
        ChatGroupSync.stop()
        ChatPairNet.stop()
        ChatEngine.shutdown(c)   // background receiving, its notification, the listener and every connection
        ChatService.clearMessageNotes(c)
    }

    private fun temp(c: Context) = File(c.cacheDir, "incognito")
    fun filesRoot(c: Context) = if (incognito(c)) File(temp(c), "files") else File(c.filesDir, "chat-files")
    fun sendDir(c: Context) = if (incognito(c)) File(temp(c), "send") else File(c.cacheDir, "chat-send")

    /** false = a file is being transferred, the mode was not changed */
    fun set(c: Context, on: Boolean): Boolean {
        if (on == incognito(c)) return true
        if (ChatFileTransfer.busy) return false
        ChatEngine.shutdown(c)
        wipe(c)
        prefs(c).edit().putBoolean("incognito", on).commit()
        if (on) watchClose(c)
        return true
    }

    /** so that swiping the app away from Recents is noticed (IncognitoService.onTaskRemoved) */
    fun watchClose(c: Context) { if (incognito(c)) try { c.startService(Intent(c, IncognitoService::class.java)) } catch (e: Exception) { } }

    /** the app was closed */
    fun closed(c: Context) {
        if (!incognito(c)) return
        ChatEngine.shutdown(c)
        wipe(c)
    }

    /** erases everything of the incognito session. Never touches the Normal history. */
    fun wipe(c: Context) {
        ChatStore.forgetMemory()
        ChatGroupStore.forgetMemory()
        ChatReadMarks.forgetMemory()
        ChatFileTransfer.forgetAll()
        ChatFilePanel.forgetAll()
        ChatService.clearMessageNotes(c)
        wipeFiles(c)
    }

    fun wipeFiles(c: Context) { try { temp(c).deleteRecursively() } catch (e: Exception) { } }
}

class IncognitoService : Service() {
    override fun onBind(i: Intent?): IBinder? = null
    override fun onStartCommand(i: Intent?, flags: Int, startId: Int) = START_NOT_STICKY
    override fun onTaskRemoved(rootIntent: Intent?) { ChatMode.closed(this); stopSelf() }
}
