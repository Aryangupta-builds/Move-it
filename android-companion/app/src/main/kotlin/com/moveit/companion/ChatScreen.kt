package com.moveit.companion

import android.app.AlertDialog
import android.widget.EditText
import android.widget.ImageView

/** Chat, first pages: pair devices, name them, remove them. Groups (Phase 2) are in ChatGroupsScreen. One-to-one messages (Phase 3) are in ChatConversationScreen. */
class ChatScreen(private val a: MainActivity) {
    private val myName: String
        get() = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "")
            .ifBlank { android.os.Build.MODEL }.trim().take(40)

    private var waitDlg: AlertDialog? = null
    private var askDlg: AlertDialog? = null
    private var session = 0          // every invitation gets a number: a late "it ended" from an OLD invitation must not close the dialog of a NEW one
    private var open = false         // this page is the one on screen (a pairing that finishes later must not pull the person back here)
    private val groups by lazy { ChatGroupsScreen(a) }
    private val conversation by lazy { ChatConversationScreen(a) }
    private val groupChat by lazy { ChatGroupConversationScreen(a) { show() } }   // a group conversation opened from the list: Back returns to this page
    private var inbox: android.widget.LinearLayout? = null      // the list of conversations (Phase 11B)
    private var inboxPending = false                             // many changes in a short time draw the list once
    private val presence = HashMap<String, android.widget.TextView>()   // so only the label changes when a device connects: nothing typed on the page is lost

    private fun presenceText(id: String) = if (ChatEngine.isOnline(id)) "Connected, encrypted (device identity verified)" + (ChatEngine.linkOf(id)?.let { " · over $it" } ?: "") else "Not connected (messages wait and are sent when it connects, up to 24 hours)"

    private fun closeDialogs() {
        try { waitDlg?.dismiss() } catch (e: Exception) { }
        try { askDlg?.dismiss() } catch (e: Exception) { }
        waitDlg = null; askDlg = null
    }

    /** leaving the pairing pages for another screen: nothing started here may pull the person back later */
    internal fun leave() { open = false; ChatPairNet.stop(); closeDialogs() }

    /** the list of conversations is drawn again, at most about twice a second */
    private fun refreshInbox() {
        val box = inbox ?: return
        if (!open || inboxPending) return
        inboxPending = true
        box.postDelayed({ inboxPending = false; if (open && inbox === box) ChatInbox.fill(a, box) { openConversation(it) } }, 500)
    }

    private fun openConversation(it: ChatListItem) {
        open = false; ChatPairNet.stop(); closeDialogs(); inbox = null
        ChatEngine.onPresence = null
        if (it.group) groupChat.show(it.key.removePrefix("g:")) else conversation.show(it.key)
    }

    fun show() {
        if (!ChatLock.pass(a) { show() }) return
        ChatLock.hideRecents(a)
        ChatPairNet.stop(); ChatGroupSync.stop(); closeDialogs()
        ChatEngine.enterPage()
        ChatEngine.onBackground = { a.runOnUiThread { if (open) show() } }
        ChatEngine.start(a)?.let { android.widget.Toast.makeText(a, "$it This phone cannot receive messages.", android.widget.Toast.LENGTH_LONG).show() }
        open = true
        presence.clear()
        ChatEngine.onPresence = { p -> a.runOnUiThread { presence[p]?.text = presenceText(p); refreshInbox() } }
        ChatEngine.onChange = { _ -> a.runOnUiThread { refreshInbox() } }   // a message arrived or was sent: preview and unread number follow
        a.showPage("Chat", { open = false; ChatPairNet.stop(); closeDialogs(); ChatEngine.onPresence = null; ChatEngine.onChange = null; inbox = null; ChatEngine.onBackground = null; ChatEngine.leavePage(); a.showHome() }) {
            addView(a.label("Pair a device. Both devices need Move It open on the same Wi-Fi, a cable or USB tethering. To add a Windows laptop: on the laptop choose \"Join: show my QR\", then scan it here. To chat, open \"Messages\" on a paired device: both devices need Chat open.", 13f, Theme.grey), a.lp(bottom = 12))
            if (ChatDevices.all(a).isNotEmpty() || ChatGroups.all(a).isNotEmpty()) {   // Phase 11B: the conversations first, newest on top
                addView(a.label("Conversations", 15f, Theme.ink, true).apply { if (android.os.Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true }, a.lp(top = 4))
                val box = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
                inbox = box
                ChatInbox.fill(a, box) { openConversation(it) }
                addView(box, a.lp(top = 8, bottom = 8))
            } else inbox = null
            addView(a.primaryButton("Add a device: show my QR") { showQr() })
            addView(a.ghostButton("Join: scan a QR") { a.scanQr("Point at the chat QR on the other device") { join(it) } })
            addView(a.ghostButton("Join: paste an invitation") { ask("Paste the invitation", "") { join(it) } })
            addView(a.ghostButton("Groups") { open = false; ChatPairNet.stop(); closeDialogs(); groups.show() })
            addView(a.ghostButton(if (ChatLock.on(a)) "App lock: on (turn off)" else "App lock: off (turn on)") { ChatLock.toggle(a) { show() } })
            val bgOn = ChatEngine.backgroundActive
            addView(a.label(if (bgOn) "Receiving in the background " + (if (ChatEngine.backgroundUntil == Long.MAX_VALUE) "until you stop it" else "until " + android.text.format.DateFormat.getTimeFormat(a).format(java.util.Date(ChatEngine.backgroundUntil))) + "." else "Receive when the app is closed: off", 14f, Theme.ink, true), a.lp(top = 16))
            addView(a.label("Without it, this phone only receives messages while the Chat pages are open. When it is on, a notification stays visible with a Stop button, and it uses battery, so it ends by itself. Android can still stop it (battery saver, force stop). Messages travel encrypted. " + ChatSafety.savedText(a), 12f, Theme.grey))
            addView(a.ghostButton(if (bgOn) "Stop receiving in the background" else "Receive in the background…") {
                if (bgOn) { ChatEngine.stopBackground(a); show() } else chooseBackground()
            })
            val list = ChatDevices.all(a)
            addView(a.label(if (list.isEmpty()) "No paired devices yet." else "Paired devices", 15f, Theme.ink, true), a.lp(top = 20))
            for (d in list) {
                addView(a.settingsCard(d.nickname.ifEmpty { d.name }, (if (d.platform == "android") "Android" else "Windows") + "  •  " + d.name + "  •  ID " + d.id.take(12) + "  •  Paired " + java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT).format(java.util.Date(d.lastSeen))) {
                    val pv = a.label(presenceText(d.id), 12f, Theme.grey) as android.widget.TextView
                    presence[d.id] = pv; addView(pv)
                    addView(a.label(ChatSafety.statusText(a, d), 12f, Theme.grey))
                    addView(a.primaryButton("Messages") { open = false; ChatPairNet.stop(); closeDialogs(); conversation.show(d.id) })
                    addView(a.ghostButton("Safety number") { showSafety(d) })
                    addView(a.ghostButton("Nickname") {
                        ask("Nickname (only you see it)", d.nickname) { n ->
                            ChatDevices.save(a, d.copy(nickname = n.trim().take(40))); show()
                        }
                    })
                    addView(a.ghostButton("Remove") {
                        val inGroups = ChatGroups.ownedWith(a, d.id).size
                        val extra = if (inGroups == 0) "" else " It will also be removed from $inGroups of your groups and their key version goes up."
                        AlertDialog.Builder(a).setTitle("Remove this device?")
                            .setMessage("\"" + d.nickname.ifEmpty { d.name } + "\" will no longer be trusted for chat on this phone. It can be paired again later with a new invitation." + extra)
                            .setPositiveButton("Remove") { _, _ -> ChatGroups.revokeEverywhere(a, d.id); ChatDevices.remove(a, d.id); ChatSafety.forget(a, d.id); ChatRelaySecret.forget(a, d.id); ChatReadMarks.forget(a, d.id); ChatEngine.disconnect(d.id); show() }   // its chat session ends with it
                            .setNegativeButton("Cancel", null).show()
                    })
                }, a.lp(top = 12))
            }
        }
    }

    private fun chooseBackground() {
        val labels = arrayOf("15 minutes", "30 minutes", "1 hour", "2 hours", "Until I stop it")
        val minutes = intArrayOf(15, 30, 60, 120, 0)
        AlertDialog.Builder(a).setTitle("How long should this phone keep receiving?")
            .setSingleChoiceItems(labels, a.getSharedPreferences("moveit_chat_bg", 0).getInt("last", 2)) { dialog, which ->
                dialog.dismiss()
                a.getSharedPreferences("moveit_chat_bg", 0).edit().putInt("last", which).apply()
                try {
                    if (android.os.Build.VERSION.SDK_INT >= 33 && a.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED)
                        a.requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 31)   // the notification is the visible sign that it runs
                } catch (e: Exception) { }
                val err = ChatEngine.startBackground(a, minutes[which])
                if (err != null) android.widget.Toast.makeText(a, err, android.widget.Toast.LENGTH_LONG).show()
                show()
            }
            .setNegativeButton("Cancel", null).show()
    }

    /** a moveit://pair#1... or moveit://join#1... link that was opened from outside the app (a tapped link) */
    fun openLink(link: String) { if (!ChatLock.pass(a) { openLink(link) }) return; show(); join(link) }

    /** opens the one-time invitation and the approval question; returns the invitation text (null: no network) */
    private fun startHost(groupId: String? = null, after: () -> Unit = { show() }): String? {
        val mine = ++session
        return try {
            ChatPairNet.host(myName, { p, answer ->
                a.runOnUiThread {
                    if (a.isFinishing || mine != session) answer(false)
                    else askDlg = AlertDialog.Builder(a)
                        .setTitle("Allow " + p.request.name + "?")
                        .setMessage((if (p.request.platform == "android") "Android" else "Windows") + " device  •  ID " + p.deviceId.take(12) +
                            (if (p.request.groupId.isEmpty()) "" else "\n\nIt asks to join the group \"" + (ChatGroups.get(a, p.request.groupId)?.name ?: "?") + "\"" +
                                (if (ChatGroups.get(a, p.request.groupId)?.revoked?.contains(p.deviceId) == true) " (it was removed from this group before)" else "") + ".") +
                            "\n\nApprove only if it shows the same code:\n\n" + p.checkCode)
                        .setCancelable(false)
                        .setPositiveButton("Approve") { _, _ -> answer(true) }
                        .setNegativeButton("Reject") { _, _ -> answer(false) }
                        .show()
                }
            }, { d ->
                a.runOnUiThread {
                    if (mine == session) closeDialogs()
                    ChatDevices.save(a, d); toast("Paired with " + d.name)
                    if (open) after()
                }
            }, {
                a.runOnUiThread { if (mine == session) closeDialogs() }
            }, {
                a.runOnUiThread { toast("Pairing was not completed on the other device. Nothing was added. Try again.") }
            }, groupId, a)
        } catch (e: Exception) { null }
    }

    private fun showQr() {
        val link = startHost()
        if (link == null) { toast("Join Wi-Fi, plug in a cable or turn on USB tethering first."); return }
        a.showPage("Add a device", { show() }) {
            addView(a.label("Scan this on the other device. It works once, for 5 minutes.", 14f, Theme.ink))
            val px = a.dp(240)
            val img = ImageView(a)
            try { img.setImageBitmap(com.journeyapps.barcodescanner.BarcodeEncoder().encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
            addView(img, a.lp(w = 240, h = 240, top = 16).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL })
            addView(a.ghostButton("Copy invitation") {
                val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                cm.setPrimaryClip(android.content.ClipData.newPlainText("Move It invitation", link)); toast("Copied")
            })
            addView(a.ghostButton("Stop invitation") { show() })
        }
    }

    /** Phase 2: a one-time QR that invites a device into ONE group of this phone (the owner approves; the joiner then receives the signed group). */
    internal fun showGroupQr(groupId: String) {
        val g = ChatGroups.get(a, groupId) ?: return
        open = true
        val link = startHost(groupId) { open = false; groups.detail(groupId) }
        if (link == null) { open = false; toast("Join Wi-Fi, plug in a cable or turn on USB tethering first."); return }
        a.showPage("Invite to group", { open = false; ChatPairNet.stop(); closeDialogs(); groups.detail(groupId) }) {
            addView(a.label("Scan this on the other device to add it to \"" + g.name + "\". It works once, for 5 minutes. You approve it here and both screens show the same code.", 14f, Theme.ink))
            val px = a.dp(240)
            val img = ImageView(a)
            try { img.setImageBitmap(com.journeyapps.barcodescanner.BarcodeEncoder().encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
            addView(img, a.lp(w = 240, h = 240, top = 16).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL })
            addView(a.ghostButton("Copy invitation") {
                val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                cm.setPrimaryClip(android.content.ClipData.newPlainText("Move It invitation", link)); toast("Copied")
            })
            addView(a.ghostButton("Stop invitation") { open = false; ChatPairNet.stop(); closeDialogs(); groups.detail(groupId) })
        }
    }

    /** the other device (a laptop) shows a QR: this phone becomes the owner and sends its one-time invitation to it */
    private fun joinOffer(offer: String, groupId: String? = null) {
        val invite = if (groupId == null) startHost() else startHost(groupId) { open = false; groups.detail(groupId) }
        if (invite == null) { toast("Join Wi-Fi, plug in a cable or turn on USB tethering first."); return }
        val mine = session
        waitDlg = AlertDialog.Builder(a).setTitle("Adding a device…").setMessage("Connecting")
            .setNegativeButton("Cancel") { _, _ -> if (mine == session) { ChatPairNet.stop(); waitDlg = null } }.show()
        Thread {
            try {
                ChatPairNet.pushInvite(offer, invite)
                a.runOnUiThread { if (mine == session) waitDlg?.setMessage("Sent. When the other device shows a code, compare it with the code that appears here, then approve.") }
            } catch (e: Exception) {
                if (mine == session) ChatPairNet.stop()
                a.runOnUiThread { if (mine == session) { closeDialogs(); toast(e.message ?: "Could not add the device.") } }
            }
        }.start()
    }

    /** Phase 2: the laptop shows its QR ("Join: show my QR"); this phone, the owner, invites it into ONE group */
    internal fun joinOfferForGroup(groupId: String, offer: String) {
        if (!offer.trim().startsWith("moveit://join#")) { toast("Scan the chat QR that the laptop shows under \"Join: show my QR\"."); return }
        open = true
        joinOffer(offer, groupId)
    }

    private fun join(link: String) {
        if (link.trim().startsWith("moveit://sync#")) { groups.syncFrom(link); return }   // a group update code, not a pairing
        if (link.trim().startsWith("moveit://join#")) { joinOffer(link); return }
        val name = myName
        val wait = AlertDialog.Builder(a).setTitle("Joining…").setMessage("Connecting").setCancelable(false).show()
        Thread {
            try {
                val d = ChatPairNet.join(link, name, { code -> a.runOnUiThread { wait.setMessage("Check that the other device shows:\n\n$code\n\nThen approve there.") } }, { dev -> ChatDevices.save(a, dev) }, a,
                    { g -> a.runOnUiThread { toast(if (g != null) "You joined the group \"" + g.name + "\"" else "Paired, but the group could not be verified. Ask the owner for a new invitation.") } })
                a.runOnUiThread { wait.dismiss(); toast("Paired with " + d.name); if (open) show() }
            } catch (e: Exception) {
                a.runOnUiThread { wait.dismiss(); toast(e.message ?: "Pairing failed.") }
            }
        }.start()
    }

    /** both devices show the same number; the person compares them in person or on a call */
    private fun showSafety(d: ChatDevice) {
        if (!ChatSafety.selfTest()) { toast("The check of the safety-number calculation failed, so no number is shown. Please report this."); return }
        val n = ChatSafety.numberFor(d).split(" ")
        val rows = (0 until 3).joinToString("\n") { r -> n.drop(r * 4).take(4).joinToString("   ") }
        val verified = ChatSafety.isVerified(a, d)
        val name = d.nickname.ifEmpty { d.name }
        val tv = android.widget.TextView(a).apply {
            text = rows + "\n\nOpen the same page on \"" + name + "\" and compare, in person or on a call. If the numbers are identical, nobody sat between the two devices when they were paired. If they differ, remove the device and pair again.\n\nMarking it only saves a note on this phone. Connections are always checked against the key saved at pairing, with or without this note."
            setTextIsSelectable(true); setPadding(48, 24, 48, 0)
        }
        AlertDialog.Builder(a).setTitle("Safety number").setView(tv)
            .setPositiveButton(if (verified) "Remove the mark" else "They match: mark as compared") { _, _ -> ChatSafety.setVerified(a, d, !verified); show() }
            .setNegativeButton("Close", null).show()
    }

    private fun ask(title: String, value: String, done: (String) -> Unit) {
        val input = EditText(a).apply { setText(value); setSingleLine() }
        AlertDialog.Builder(a).setTitle(title).setView(input)
            .setPositiveButton("OK") { _, _ -> done(input.text.toString()) }
            .setNegativeButton("Cancel", null).show()
    }

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()
}
