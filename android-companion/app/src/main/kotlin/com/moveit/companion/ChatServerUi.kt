package com.moveit.companion

import android.widget.EditText
import android.widget.ImageView

/**
 * Local Chat servers, the screens (Phase 8B), same as ChatServerUi.cs on Windows: create a Local server, show / reset its join code, and join one.
 * They only drive ChatGroups, ServerCodes and ChatServerJoin. Changing the host is in ChatHost.kt (Groups, then the server, then Server host). Global servers use the relay (ChatServerRelay.kt).
 * [home] draws the chat list again.
 */
internal class ChatServerScreen(private val a: MainActivity, private val showMyQr: () -> Unit, private val scanDevice: (String, String) -> Unit, private val joinDevice: (String) -> Unit, private val home: () -> Unit) {
    private val myName: String
        get() = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "")
            .ifBlank { android.os.Build.MODEL }.trim().take(40)

    private val lifeNames: Array<CharSequence> = arrayOf("1 hour", "24 hours", "7 days", "Never expires")   // same order as ServerCodes.LIFE_OPTIONS_MS

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()

    private fun mine(): List<ChatGroup> = ChatGroups.all(a).filter { it.server != null && ChatGroups.ownsIntact(a, it.id) }

    /** keeps this phone reachable after the chat pages are left, until the person presses Stop */
    private fun keepOn() {
        if (ChatEngine.backgroundActive && ChatEngine.backgroundUntil == Long.MAX_VALUE) return
        try {
            if (android.os.Build.VERSION.SDK_INT >= 33 && a.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED)
                a.requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 31)
        } catch (e: Exception) { }
        ChatEngine.startBackground(a, 0)?.let { toast(it) }
    }

    fun create() {
        val input = EditText(a).apply { setSingleLine(); hint = "Server name" }
        ChatSheet.Builder(a).setTitle("Create server")
            .setMessage("This is a Local server: members must be on the same network. This device is the admin. It keeps running as the server in the background, with a notification and a Stop button. This uses battery.")
            .setView(input)
            .setPositiveButton("Create") { _, _ ->
                try {
                    val g = ChatGroups.create(a, input.text.toString(), myName, ServerInfo("local", 1, "", emptyList()))
                    ServerCodes.create(a, g.id)
                    listen()
                    keepOn()   // before show(): a change of background receiving redraws the chat list
                    show(g.id)
                } catch (e: Exception) { toast(e.message ?: "Could not create the server.") }
            }
            .setNegativeButton("Cancel", null).show()
    }

    fun list() {
        val servers = mine()
        if (servers.isEmpty()) { toast("This device has no server of its own yet."); return }
        ChatSheet.Builder(a).setTitle("My servers").setItems(servers.map { it.name as CharSequence }.toTypedArray()) { _, n -> show(servers[n].id) }.show()
    }

    /** the server page: join code, QR, joining on or off */
    private fun show(groupId: String) {
        val g = ChatGroups.get(a, groupId) ?: return home()
        val code = try { ServerCodes.get(a, groupId) ?: ServerCodes.create(a, groupId) }
        catch (e: Exception) { toast(e.message ?: "The join code is not available."); return home() }
        val why = ServerCodes.unusable(code)
        val link = ServerCodes.link(code, "")
        a.showPage(g.name, { home() }) {
            addView(a.label(
                when {
                    why == "expired" -> "This code has expired. Make a new one."
                    why == "used" -> "This code has reached its limit. Make a new one."
                    why == "locked" -> "This code was switched off after too many wrong tries. Start it again."
                    ChatServerJoin.running -> "Joining is on. Type this code on the other device, or scan the QR."
                    else -> "Joining is off. Switch it on to let devices join."
                }, 14f, Theme.ink))
            val hub = ChatHost.hubOf(a, g)
            if (hub != ChatIdentity.deviceId()) addView(a.label("Hosting now: " + ChatHost.nameOf(a, g, hub) + ". You are still the admin: new devices join through you. Groups, then this server, then Server host, lets you take hosting back.", 13f, Theme.grey), a.lp(top = 8))
            addView(a.label(ChatJoinCode.format(ServerCodes.secretOf(code)), 22f, Theme.ink, true).apply {
                typeface = android.graphics.Typeface.MONOSPACE; setTextIsSelectable(true); gravity = android.view.Gravity.CENTER
            }, a.lp(top = 14))
            if (why == null) {
                val px = a.dp(220)
                val img = ImageView(a)
                try { img.setImageBitmap(LogoQr(a).encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
                img.contentDescription = "QR code to join the server"
                addView(img, a.lp(w = 220, h = 220, top = 16).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL })
            }
            if (why == "locked") addView(a.ghostButton("Start again") {
                try { ServerCodes.resume(a, groupId); listen() } catch (e: Exception) { toast(e.message ?: "Could not start again.") }
                show(groupId)
            })
            else addView(a.ghostButton(if (ChatServerJoin.running) "Stop joining" else "Switch joining on") {
                if (ChatServerJoin.running) { ChatServerJoin.stop(); ChatPairNet.stop() }
                else try { listen() } catch (e: Exception) { toast(e.message ?: "Could not switch joining on.") }
                show(groupId)
            })
            addView(a.ghostButton("Add a laptop: scan its QR") { a.scanQr("Point at the chat QR on the laptop (Join server > Show my QR)") { scanDevice(groupId, it) } })
            addView(a.ghostButton("Copy link") {
                val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                cm.setPrimaryClip(android.content.ClipData.newPlainText("Move It server link", link)); toast("Copied")
            })
            addView(a.ghostButton("New code") {
                ChatSheet.Builder(a).setTitle("A new code stays valid for").setItems(lifeNames) { _, n ->
                    try { ServerCodes.create(a, groupId, ServerCodes.LIFE_OPTIONS_MS[n]); ChatPairNet.stop() }   // a request made with the old code is cancelled
                    catch (e: Exception) { toast(e.message ?: "Could not make a new code.") }
                    show(groupId)
                }.show()
            })
            val running = ChatEngine.backgroundActive && ChatEngine.backgroundUntil == Long.MAX_VALUE
            addView(a.ghostButton(if (running) "Keep server running: on" else "Keep server running: off") {
                if (running) ChatEngine.stopBackground(a) else keepOn()
                show(groupId)
            })
            addView(a.ghostButton(if (g.server?.mode == GroupRules.MODE_GLOBAL) "Internet access: on" else "Internet access: off") { internet(groupId) })
        }
    }

    /** "Global": members who already joined reach this device from other networks, through a relay the admin runs */
    private fun internet(groupId: String) {
        val g = ChatGroups.get(a, groupId) ?: return
        val global = g.server?.mode == GroupRules.MODE_GLOBAL
        val input = EditText(a).apply { setSingleLine(); hint = "relay.example.com:50622"; setText(g.server?.relay ?: "") }
        fun apply(mode: String, relay: String) {
            try { ChatGroups.setServerMode(a, groupId, mode, relay) } catch (e: Exception) { toast(e.message ?: "Could not change the server.") }
            show(groupId)
        }
        val d = ChatSheet.Builder(a).setTitle("Internet access")
            .setMessage(if (global) "On. Members who have the latest server details can chat from other networks. New members still join on the same Wi-Fi."
            else "You need your own relay (tools/relay/moveit-relay.js). Members who already joined must then take a group update once.")
            .setView(input)
            .setPositiveButton(if (global) "Save" else "Switch on") { _, _ ->
                val addr = input.text.toString().trim()
                if (ChatRemote.parseRelay(addr) == null) toast("Enter an address like relay.example.com:50622.") else apply(GroupRules.MODE_GLOBAL, addr)
            }
            .setNegativeButton("Cancel", null)
        if (global) d.setNeutralButton("Switch off") { _, _ -> apply(GroupRules.MODE_LOCAL, "") }
        else d.setNeutralButton("Test relay") { _, _ ->
            val addr = input.text.toString().trim()
            Thread { val r = ChatEngine.testRelay(addr); a.runOnUiThread { toast(r) } }.start()
        }
        d.show()
    }

    /** answers join requests for this device's servers; every request still needs the admin's approval */
    private fun listen() {
        var dlg: ChatSheet.Dlg? = null
        ChatServerJoin.start(a, myName, { p, answer ->
            a.runOnUiThread {
                if (a.isFinishing) answer(false)
                else {
                    val g = ChatGroups.get(a, p.request.groupId)
                    dlg = ChatSheet.Builder(a)
                        .setTitle("Let this device join \"" + (g?.name ?: "?") + "\"?")
                        .setMessage(p.request.name + " (" + (if (p.request.platform == "android") "Android" else "Windows") + ")\n\nCode: " + p.checkCode +
                            "\n\nApprove only if the other device shows the same code." +
                            (if (g?.revoked?.contains(p.deviceId) == true) "\n\nThis device was removed from the server before." else ""))
                        .setCancelable(false)
                        .setPositiveButton("Approve") { _, _ -> answer(true) }
                        .setNegativeButton("Reject") { _, _ -> answer(false) }
                        .show()
                }
            }
        }, { d -> a.runOnUiThread { dlg?.dismiss(); ChatDevices.save(a, d); toast("Paired with " + d.name) } },
            { a.runOnUiThread { dlg?.dismiss() } },
            { a.runOnUiThread { toast("Joining was not completed on the other device. Nothing was added.") } })
    }

    fun join() {
        val input = EditText(a).apply { setSingleLine(); hint = "XXXX-XXXX-XXXX-XXXX" }
        var dlg: ChatSheet.Dlg? = null
        val box = android.widget.LinearLayout(a).apply {
            orientation = android.widget.LinearLayout.VERTICAL
            addView(input)
            addView(a.ghostButton("Show my QR") { dlg?.dismiss(); showMyQr() }, a.lp(top = 8))
        }
        dlg = ChatSheet.Builder(a).setTitle("Join server")
            .setMessage("Type the join code, or paste or scan a server or device invitation. Use the same Wi-Fi.")
            .setView(box)
            .setPositiveButton("Join") { _, _ -> joinNow(input.text.toString()) }
            .setNeutralButton("Scan QR") { _, _ -> a.scanQr("Point at the server QR on the admin's device") { joinNow(it) } }
            .setNegativeButton("Cancel", null).show()
    }

    fun joinNow(text: String) {
        if (ChatServerJoin.parseInput(text) == null && text.trim().startsWith("moveit://")) { joinDevice(text.trim()); return }   // a device QR or invitation: pair directly
        if (ChatServerJoin.parseInput(text) == null) { toast("This is not a server code. It looks like XXXX-XXXX-XXXX-XXXX."); return }
        val name = myName
        val wait = ChatSheet.Builder(a).setTitle("Joining server…").setMessage("Looking for the server").setCancelable(false).show()
        Thread {
            try {
                ChatServerJoin.join(a, text, name,
                    { code -> a.runOnUiThread { wait.setMessage("Check that the admin's device shows:\n\n$code\n\nThen approve there.") } },
                    { dev -> ChatDevices.save(a, dev) },
                    { g -> a.runOnUiThread { toast(if (g != null) "You joined the server \"" + g.name + "\"" + (if (g.server?.mode == GroupRules.MODE_GLOBAL) ". It is also reached over the internet, through the admin's relay." else "") else "Paired, but the server could not be verified. Ask the admin for a new code.") } })
                a.runOnUiThread { wait.dismiss(); keepOn(); home() }   // both sides must be running at the same time
            } catch (e: Exception) {
                a.runOnUiThread { wait.dismiss(); toast(e.message ?: "Could not join the server.") }
            }
        }.start()
    }
}
