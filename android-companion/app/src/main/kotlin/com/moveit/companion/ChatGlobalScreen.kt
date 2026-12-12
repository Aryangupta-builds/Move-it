package com.moveit.companion

/**
 * Global Chat: chat with your paired devices over the internet. It uses the remote access that already exists (ChatRemote.kt, same rules):
 * OFF by default, switches itself off after the time the person picks, only devices the person allowed one by one, end-to-end encrypted.
 * Move It has no server of its own: a device is reached through an address the person types (router port-forward, VPN) or a relay the person runs.
 * This page is the front door: the switch, and one row per paired device. A tap on a device opens the full remote-access sheet (files, router port, relay, address).
 */
internal class ChatGlobalScreen(private val a: MainActivity) {
    fun show() {
        if (!ChatLock.pass(a) { show() }) return
        ChatLock.hideRecents(a)
        ChatEngine.enterPage()
        ChatEngine.start(a)?.let { android.widget.Toast.makeText(a, "$it This phone cannot receive messages.", android.widget.Toast.LENGTH_LONG).show() }
        a.showPage(if (ChatMode.incognito(a)) "Global Chat · Incognito" else "Global Chat", { ChatEngine.leavePage(); a.chooseChat() }) {
            val on = ChatRemote.enabled(a)
            addView(a.label("Chat over the internet", 24f, Theme.ink, true), a.lp(top = 8))
            addView(a.label("Only devices you paired and allowed. Everything stays end-to-end encrypted. Move It has no server of its own: the other device is reached through an address you type (router port-forward or VPN) or a relay you run.", 13f, Theme.grey), a.lp(top = 4, bottom = 12))
            addView(a.label(if (on) "Global access is ON (" + ChatRemote.remainingText(a) + ")" else "Global access is OFF. Nothing is sent to the internet.", 15f, if (on) Theme.acc else Theme.grey, true), a.lp(bottom = 8))
            if (on) addView(a.dangerButton("Turn global access off") { ChatRemote.setEnabled(a, false); show() })
            else addView(a.primaryButton("Turn global access on...") { ChatRemoteUi.pickDuration(a) { show() } })
            addView(a.label("Paired devices", 18f, Theme.ink, true), a.lp(top = 20, bottom = 4))
            val devices = ChatDevices.all(a)
            if (devices.isEmpty()) {
                addView(a.label("No paired devices yet. Pair a device in Local Chat first (same Wi-Fi), then come back here.", 13f, Theme.grey), a.lp(bottom = 8))
            }
            for (d in devices) {
                val ep = if (on) ChatRemote.endpoint(a, d.id) else null
                val state = if (!on) "global access off" else if (ep == null) "not allowed" else if (ep.isEmpty()) "allowed, no address" else "allowed: $ep"
                addView(a.ghostButton(ChatProfiles.nameOf(d) + "  -  " + state) { ChatRemoteUi.show(a, d.id) })
            }
            addView(a.ghostButton("Open my chats") { a.chat.show() }, a.lp(top = 12))
        }
    }
}
