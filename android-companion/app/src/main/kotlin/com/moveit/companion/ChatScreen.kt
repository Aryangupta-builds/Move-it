package com.moveit.companion

import java.io.File
import android.widget.EditText
import android.widget.ImageView

/** Chat, first pages: pair devices, name them, remove them. Groups (Phase 2) are in ChatGroupsScreen. One-to-one messages (Phase 3) are in ChatConversationScreen. */
class ChatScreen(private val a: MainActivity) {
    private val myName: String
        get() = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "")
            .ifBlank { android.os.Build.MODEL }.trim().take(40)

    private var waitDlg: ChatSheet.Dlg? = null
    private var askDlg: ChatSheet.Dlg? = null
    private var session = 0          // every invitation gets a number: a late "it ended" from an OLD invitation must not close the dialog of a NEW one
    private var open = false         // this page is the one on screen (a pairing that finishes later must not pull the person back here)
    private val groups by lazy { ChatGroupsScreen(a) }
    private val servers by lazy { ChatServerScreen(a) { show() } }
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

    internal fun openConversation(it: ChatListItem) {
        open = false; ChatPairNet.stop(); closeDialogs(); inbox = null
        ChatEngine.onPresence = null
        if (it.group) groupChat.show(it.key.removePrefix("g:")) else conversation.show(it.key)
    }

    fun show() {
        if (!ChatMode.enabled(a)) { a.showHome(); return }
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
        a.showPage(if (ChatMode.incognito(a)) "Local Chat · Incognito" else "Local Chat", { open = false; ChatPairNet.stop(); ChatServerJoin.stop(); closeDialogs(); ChatEngine.onPresence = null; ChatEngine.onChange = null; inbox = null; ChatEngine.onBackground = null; ChatEngine.leavePage(); a.chooseChat() }, wide(), wide()) {
            val column = listPane()
            val whole = if (!wide()) column else android.widget.LinearLayout(a).apply {
                column.background = a.box(Theme.card, 20); column.setPadding(a.dp(10), a.dp(8), a.dp(10), a.dp(8))
                addView(column, android.widget.LinearLayout.LayoutParams(a.dp(360), -1))
                addView(a.label("Select a chat to start messaging", 14f, Theme.grey).apply { gravity = android.view.Gravity.CENTER; background = a.box(Theme.field, 20, 0) }, android.widget.LinearLayout.LayoutParams(0, -1, 1f).also { it.marginStart = a.dp(12) })
            }
            addView(whole, a.lp(h = 480))
            conversation.fitHeight(whole)
        }
    }

    /** the left pane: its own header (Chats, search, more), the list and the New chat button. Used by the chat list page and, on a tablet, beside an open conversation. */
    private fun listPane(): android.widget.LinearLayout {
        ChatInbox.query = ""
        val column = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
        val top = android.widget.LinearLayout(a).apply { gravity = android.view.Gravity.CENTER_VERTICAL }
        top.addView(a.label("Chats", 20f, Theme.ink, true), a.lp(-2, end = 10))
        val bgOn = ChatEngine.backgroundActive
        top.addView(a.label(if (bgOn) "  Receiving in the background" else "", 12f, Theme.grey), android.widget.LinearLayout.LayoutParams(0, -2, 1f))
        top.addView(ChatMessageKit.iconButton(a, "more", "More options") {
            run {
                ChatMessageKit.menu(a, listOf("Groups", "Global Chat (internet)", if (ChatLock.on(a)) "Turn app lock off" else "Turn app lock on", if (bgOn) "Stop receiving in the background" else "Receive in the background"), listOf(
                    { open = false; ChatPairNet.stop(); closeDialogs(); groups.show() }, { open = false; ChatPairNet.stop(); closeDialogs(); a.globalChat.show() }, { ChatLock.toggle(a) { show() } },
                    { if (bgOn) { ChatEngine.stopBackground(a); show() } else ChatSheet.Builder(a).setTitle("Receive in the background").setMessage("Without it, this phone only receives messages while the Chat pages are open. When it is on, a notification stays visible with a Stop button, and it uses battery, so it ends by itself. Android can still stop it (battery saver, force stop). Messages travel encrypted. " + ChatSafety.savedText(a))
                        .setPositiveButton("Choose time") { _, _ -> chooseBackground() }.setNegativeButton("Cancel", null).show(); Unit }), listOf("people", "globe", "lock", "bell"))
            }
        }, a.lp(48, 48))
        val find = android.widget.EditText(a).apply {
            hint = "Search chats"; setSingleLine(); visibility = android.view.View.GONE; setTextColor(Theme.ink); setHintTextColor(Theme.hint)
        }
        top.addView(ChatMessageKit.iconButton(a, "search", "Search chats") { if (find.visibility == android.view.View.GONE) { find.visibility = android.view.View.VISIBLE; find.requestFocus() } else { find.setText(""); find.visibility = android.view.View.GONE } }, top.childCount - 1, a.lp(48, 48))
        column.addView(top)
        column.addView(find)
        // nothing is paired yet: the chat list would be empty, so this page asks for a paired device first
        if (ChatDevices.all(a).isEmpty() && ChatGroups.all(a).none { ChatGroups.intact(a, it) }) {
            inbox = null
            val pair = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL; gravity = android.view.Gravity.CENTER_HORIZONTAL }
            pair.addView(a.label("Pair a device first", 24f, Theme.ink, true).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 28))
            pair.addView(a.label("A chat opens only with a paired device. Keep Move It open on both devices, on the same Wi-Fi. You can also create a server for a group of devices, or join one with its code.", 14f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 8))
            pair.addView(a.primaryButton("Show my QR") { showQr() }, a.lp(top = 20))
            pair.addView(a.ghostButton("Scan a QR") { a.scanQr("Point at the chat QR on the other device") { join(it) } }, a.lp(top = 8))
            pair.addView(a.ghostButton("Paste an invitation") { ask("Paste the invitation", "") { join(it) } }, a.lp(top = 8))
            pair.addView(a.label("Group of devices", 13f, Theme.grey).apply { gravity = android.view.Gravity.CENTER }, a.lp(top = 20))
            pair.addView(a.ghostButton("Create a server") { ChatPairNet.stop(); closeDialogs(); servers.create() }, a.lp(top = 8))
            pair.addView(a.ghostButton("Join a server") { servers.join() }, a.lp(top = 8))
            column.addView(android.widget.ScrollView(a).apply { addView(pair) }, android.widget.LinearLayout.LayoutParams(-1, 0, 1f))
            return column
        }
        val box = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
        inbox = box
        find.addTextChangedListener(object : android.text.TextWatcher {
            override fun afterTextChanged(s: android.text.Editable?) { ChatInbox.query = s?.toString()?.trim() ?: ""; ChatInbox.fill(a, box) { openConversation(it) } }
            override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
            override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
        })
        ChatInbox.fill(a, box) { openConversation(it) }
        val frame = android.widget.FrameLayout(a)
        frame.addView(android.widget.ScrollView(a).apply { addView(box); clipToPadding = false; setPadding(0, 0, 0, a.dp(80)) })
        frame.addView(android.widget.FrameLayout(a).apply {
            addView(GlyphIcon(a, "plus").apply { tint = -1; importantForAccessibility = android.view.View.IMPORTANT_FOR_ACCESSIBILITY_NO }, android.widget.FrameLayout.LayoutParams(a.dp(26), a.dp(26), android.view.Gravity.CENTER))
            contentDescription = "New chat"; background = a.box(0xFF2B7FFF.toInt(), 28, 0); elevation = a.dp(4).toFloat()
            setOnClickListener {
                ChatSheet.Builder(a).setTitle("New chat").setItems(arrayOf("Add a device: show my QR", "Join: scan a QR", "Join: paste an invitation", "Create server", "Join server", "My servers", "How pairing works")) { _, n ->
                    when (n) {
                        0 -> showQr()
                        1 -> a.scanQr("Point at the chat QR on the other device") { join(it) }
                        2 -> ask("Paste the invitation", "") { join(it) }
                        3 -> { ChatPairNet.stop(); closeDialogs(); servers.create() }
                        4 -> servers.join()
                        5 -> { closeDialogs(); servers.list() }
                        else -> ChatSheet.Builder(a).setMessage("Pair a device. Both devices need Move It open on the same Wi-Fi, a cable or USB tethering. To add a Windows laptop: on the laptop choose \"Join: show my QR\", then scan it here. To chat, open \"Messages\" on a paired device: both devices need Chat open.").setPositiveButton("Close", null).show()
                    }
                }.show()
            }
        }, android.widget.FrameLayout.LayoutParams(a.dp(56), a.dp(56), android.view.Gravity.BOTTOM or android.view.Gravity.END).also { it.setMargins(0, 0, a.dp(8), a.dp(8)) })
        column.addView(frame, android.widget.LinearLayout.LayoutParams(-1, 0, 1f))
        return column
    }

    internal fun wide() = a.resources.configuration.screenWidthDp >= 720

    /** tablet: the chat list (with its own header) stays on the left of an open conversation, each pane a rounded card */
    internal fun panes(content: android.view.View): android.view.View {
        if (!wide()) return content
        val left = listPane().apply { background = a.box(Theme.card, 20); setPadding(a.dp(10), a.dp(8), a.dp(10), a.dp(8)) }
        left.post { fillSide() }   // after the conversation has marked its messages as read
        content.background = a.box(Theme.field, 20, 0)
        (content as? android.widget.LinearLayout)?.setPadding(a.dp(14), a.dp(10), a.dp(14), a.dp(10))
        return android.widget.LinearLayout(a).apply {
            addView(left, android.widget.LinearLayout.LayoutParams(a.dp(360), -1))
            addView(content, android.widget.LinearLayout.LayoutParams(0, -1, 1f).also { it.marginStart = a.dp(12) })
        }
    }

    internal fun fillSide() { val box = inbox ?: return; ChatInbox.fill(a, box) { item -> openConversation(item) } }

    internal fun nickname(d: ChatDevice, done: () -> Unit) = ask("Nickname (only you see it)", d.nickname) { n -> ChatDevices.save(a, d.copy(nickname = n.trim().take(40))); done() }

    /** Remove device (Phase 5): says what is deleted, asks first, then deletes exactly that */
    internal fun removeDevice(d: ChatDevice) {
        val inGroups = ChatGroups.ownedWith(a, d.id).size
        val who = ChatProfiles.nameOf(d)
        val groups = if (inGroups == 0) "" else "\n\u2022 It is removed from $inGroups of your groups, and their key version goes up."
        ChatSheet.Builder(a).setTitle("Remove this device?")
            .setMessage("\"$who\" is removed from this phone.\n\nDeleted from this phone:\n" +
                "\u2022 The pairing: it can no longer connect or be trusted for chat.\n" +
                "\u2022 Your chat with it: all messages, waiting one-view pictures and file bubbles.$groups\n\n" +
                "Not deleted: files you already saved, and the chat on \"$who\" itself. You can pair again later with a new invitation.")
            .setDanger(true).setPositiveButton("Remove") { _, _ ->
                ChatGroups.revokeEverywhere(a, d.id); ChatDevices.remove(a, d.id); ChatProfiles.forgetPeer(a, d.id); ChatSafety.forget(a, d.id); ChatRelaySecret.forget(a, d.id); ChatReadMarks.forget(a, d.id); ChatEngine.disconnect(d.id)   // its chat session ends with it
                val roots = listOf(File(a.filesDir, "chat-files"), ChatMode.filesRoot(a)).distinct()
                Thread { for (keep in roots) try { for (m in ChatOneViewFiles.list(keep, d.id)) ChatOneViewFiles.delete(keep, d.id, m.id) } catch (e: Exception) { } }.start()
                ChatStore.removeAll(a, d.id); ChatStore.setMuted(a, d.id, false); ChatStore.setTimer(a, d.id, 0)
                ChatFilePanel.forget(d.id)
                show()
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun chooseBackground() {
        val labels = arrayOf("15 minutes", "30 minutes", "1 hour", "2 hours", "Until I stop it")
        val minutes = intArrayOf(15, 30, 60, 120, 0)
        ChatSheet.Builder(a).setTitle("How long should this phone keep receiving?")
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
    fun openLink(link: String) {
        if (!ChatMode.enabled(a)) { android.widget.Toast.makeText(a, "Local Chat is off. Turn it on in Settings, then open the link again.", android.widget.Toast.LENGTH_LONG).show(); return }
        if (!ChatLock.pass(a) { openLink(link) }) return; show(); join(link)
    }

    /** opens the one-time invitation and the approval question; returns the invitation text (null: no network) */
    private fun startHost(groupId: String? = null, after: () -> Unit = { show() }): String? {
        val mine = ++session
        return try {
            ChatPairNet.host(myName, { p, answer ->
                a.runOnUiThread {
                    if (a.isFinishing || mine != session) answer(false)
                    else askDlg = ChatSheet.Builder(a)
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
            img.contentDescription = "QR code to scan with the other device"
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
            img.contentDescription = "QR code to scan with the other device"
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
        waitDlg = ChatSheet.Builder(a).setTitle("Adding a device…").setMessage("Connecting")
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
        if (link.trim().startsWith("moveit://server#")) { servers.joinNow(link); return }   // a server QR or link
        if (link.trim().startsWith("moveit://sync#")) { groups.syncFrom(link); return }   // a group update code, not a pairing
        if (link.trim().startsWith("moveit://join#")) { joinOffer(link); return }
        val name = myName
        val wait = ChatSheet.Builder(a).setTitle("Joining…").setMessage("Connecting").setCancelable(false).show()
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
    internal fun showSafety(d: ChatDevice) {
        if (!ChatSafety.selfTest()) { toast("The check of the safety-number calculation failed, so no number is shown. Please report this."); return }
        val n = ChatSafety.numberFor(d).split(" ")
        val rows = (0 until 3).joinToString("\n") { r -> n.drop(r * 4).take(4).joinToString("   ") }
        val verified = ChatSafety.isVerified(a, d)
        val name = ChatProfiles.nameOf(d)
        val tv = android.widget.TextView(a).apply {
            text = "Both devices must show the same number.\n\n" + rows + "\n\nOpen Verify this device on \"" + name + "\" and compare, in person or on a call. If the numbers are identical, nobody sat between the two devices when they were paired. If they differ, remove the device and pair again.\n\nMarking it only saves a note on this phone. Connections are always checked against the key saved at pairing, with or without this note."
            setTextIsSelectable(true); setPadding(48, 24, 48, 0)
        }
        ChatSheet.Builder(a).setTitle("Verify this device").setView(tv)
            .setPositiveButton(if (verified) "Remove the mark" else "They match: mark as compared") { _, _ -> ChatSafety.setVerified(a, d, !verified); show() }
            .setNegativeButton("Close", null).show()
    }

    private fun ask(title: String, value: String, done: (String) -> Unit) {
        val input = EditText(a).apply { setText(value); setSingleLine() }
        ChatSheet.Builder(a).setTitle(title).setView(input)
            .setPositiveButton("OK") { _, _ -> done(input.text.toString()) }
            .setNegativeButton("Cancel", null).show()
    }

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()
}
