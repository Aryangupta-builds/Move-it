package com.moveit.companion

/**
 * Global Chat: chat with your paired devices over the internet. It uses the remote access that already exists (ChatRemote.kt, same rules):
 * OFF by default, switches itself off after the time the person picks, only devices the person allowed one by one, end-to-end encrypted.
 * Move It has no server of its own: a device is reached through an address the person types (router port-forward, VPN) or a relay the person runs.
 * Phase 11: this page is ONE switch with its countdown, the remembered duration, and one row per paired device with "Use for this chat" (one tap: arm, allow, swap, open the chat).
 * Everything the old page could do is under "Options..." (the detailed remote access sheet: files, router port, relay, address).
 */
internal class ChatGlobalScreen(private val a: MainActivity) {
    fun show() {
        if (!ChatLock.pass(a) { show() }) return
        ChatLock.hideRecents(a)
        ChatEngine.enterPage()
        ChatEngine.start(a)?.let { android.widget.Toast.makeText(a, "$it This phone cannot receive messages.", android.widget.Toast.LENGTH_LONG).show() }
        a.showPage(if (ChatMode.incognito(a)) "Global Chat · Incognito" else "Global Chat", { ChatEngine.leavePage(); a.chooseChat() }) {
            val on = ChatRemote.enabled(a)
            val dur = ChatRemote.durationLabel(ChatRemote.armMinutes(a))
            addView(a.label(if (on) "Global Chat: On (" + ChatRemote.remainingText(a) + ")" else "Global Chat: Off", 24f, Theme.ink, true).apply { accessibilityLiveRegion = android.view.View.ACCESSIBILITY_LIVE_REGION_POLITE }, a.lp(top = 8))
            addView(a.label(if (on) "Allowed devices can chat with this phone over the internet. It switches itself off when the time is over." else "Off: nothing is sent to the internet. Turn it on to chat with a paired device from anywhere. Move It has no server of its own: the other device is reached through an address you type (router port-forward or VPN) or a relay you run.", 13f, Theme.grey), a.lp(top = 4, bottom = 12))
            val sw = android.widget.Switch(a).apply {
                text = if (on) "Global Chat is on" else "Turn on Global Chat ($dur)"
                textSize = 16f; setTextColor(Theme.ink); isChecked = on; minHeight = a.dp(48)
                contentDescription = if (on) "Global Chat is on. Turn off." else "Turn on Global Chat for $dur"
            }
            sw.setOnCheckedChangeListener { v, checked ->
                if (checked == ChatRemote.enabled(a)) return@setOnCheckedChangeListener
                if (checked) { try { ChatRemote.setEnabled(a, true, ChatRemote.armMinutes(a)) } catch (e: Exception) { android.widget.Toast.makeText(a, e.message ?: "Not done.", android.widget.Toast.LENGTH_LONG).show() }; show() }
                else { v.isChecked = true; ChatModeUi.turnOff(a) { show() } }   // turning off is the revoke: it asks first
            }
            addView(sw, a.lp(bottom = 4))
            addView(a.ghostButton("Duration: $dur (change)") { ChatRemoteUi.pickMinutes(a) { show() } })
            addView(a.label("Paired devices", 18f, Theme.ink, true), a.lp(top = 20, bottom = 4))
            val devices = ChatDevices.all(a).filter { it.approved }
            if (devices.isEmpty()) {
                addView(a.label("No paired devices yet. Pair a device in Local Chat first (same Wi-Fi), then come back here.", 13f, Theme.grey), a.lp(bottom = 8))
            }
            for (d in devices) {
                val ep = if (on) ChatRemote.endpoint(a, d.id) else null
                val usingGlobal = on && ep != null && ChatRemote.modeOf(a, d.id) == ChatLinkMode.Global
                val state = if (!on) "Global Chat off" else if (usingGlobal) "using Global" else if (ep == null) "not allowed yet" else if (ep.isEmpty()) "allowed, no address" else "allowed: $ep"
                addView(a.label(ChatProfiles.nameOf(d) + "  -  " + state, 15f, Theme.ink), a.lp(top = 8))
                if (on) addView(a.primaryButton(if (usingGlobal) "Open this chat (Global)" else "Use for this chat") { ChatModeUi.goGlobal(a, d.id) { a.runOnUiThread { a.chat.openPeer(d.id) } } })
            }
            addView(a.ghostButton("Options...") {
                val names = devices.map { ChatProfiles.nameOf(it) + ": remote access" }
                if (names.isEmpty()) android.widget.Toast.makeText(a, "No paired devices yet.", android.widget.Toast.LENGTH_LONG).show()
                else ChatMessageKit.menu(a, names, devices.map { d -> { ChatRemoteUi.show(a, d.id) } })
            }, a.lp(top = 12))
            addView(a.ghostButton("Open my chats") { a.chat.show() })
        }
    }
}
