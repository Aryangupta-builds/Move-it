package com.moveit.companion

import android.app.AlertDialog
import android.widget.EditText

/**
 * Chat, groups (Phase 2): create a group, add paired devices, set roles and permissions, remove devices, rotate the key version (a new group key, ChatGroupKeys.kt).
 * Only the owner (the device that made the group) changes it. Other devices learn about a change when they get a group update (ChatGroupSync).
 */
class ChatGroupsScreen(private val a: MainActivity) {
    private val myName: String
        get() = (a.getSharedPreferences("moveit", android.content.Context.MODE_PRIVATE).getString("device_name", "") ?: "")
            .ifBlank { android.os.Build.MODEL }.trim().take(40)

    private fun roleText(r: String) = when (r) { GroupRole.OWNER -> "Owner"; GroupRole.ADMIN -> "Administrator"; else -> "Member" }
    private fun platformText(p: String) = if (p == "android") "Android" else "Windows"

    private fun deviceLabel(id: String, fallback: String): String {
        val known = ChatDevices.get(a, id)
        return if (known != null && known.nickname.isNotEmpty()) known.nickname else fallback
    }

    private fun summary(g: ChatGroup): String {
        val me = ChatIdentity.deviceId()
        if (!ChatGroups.intact(a, g)) return "Locked: this group was changed outside Move It, or an older copy was put back. Nobody is trusted through it. You can delete it."
        val owner = if (g.ownerId == me) "You are the owner" else "Owner: " + deviceLabel(g.ownerId, GroupRules.find(g, g.ownerId)?.name ?: "another device")
        return g.members.size.toString() + (if (g.members.size == 1) " device" else " devices") + "  •  Key version " + g.epoch + "  •  " + owner
    }

    fun show() {
        ChatGroupSync.stop(); a.chat.leave()
        a.showPage("Groups", { a.chat.show() }) {
            addView(a.label("A group is a private set of your devices. The device that creates it is the owner: only the owner adds or removes devices and decides what each one may do. When the owner changes a group (for example removes a device), the other devices only know after they get a group update: the owner shows a code, they scan or paste it here. Until then a device keeps its old copy. Group messages are encrypted with a group key that the owner makes and hands to each device over its own encrypted connection. The key version goes up when a device is added or removed or the owner rotates it, and then the owner makes a new key: a removed device does not get it.", 13f, Theme.grey), a.lp(bottom = 12))
            addView(a.primaryButton("Create a group") {
                askText("Group name", "") { n ->
                    try { detail(ChatGroups.create(a, n, myName).id) } catch (e: Exception) { toast(e.message ?: "Could not create the group.") }
                }
            })
            addView(a.ghostButton("Get a group update: scan a QR") { a.scanQr("Point at the group update QR on the owner's device") { syncFrom(it) } })
            addView(a.ghostButton("Get a group update: paste a code") { askText("Paste the group update code", "") { syncFrom(it) } })
            val list = ChatGroups.all(a)
            addView(a.label(if (list.isEmpty()) "No groups yet." else "Your groups", 15f, Theme.ink, true), a.lp(top = 20))
            for (g in list) {
                addView(a.settingsCard(g.name, summary(g)) { addView(a.ghostButton("Open") { detail(g.id) }) }, a.lp(top = 12))
            }
        }
    }

    // runs one group change; a refused change shows its reason, then the page is drawn again from what is really stored
    private fun change(id: String, block: () -> Unit) {
        try { block() } catch (e: Exception) { toast(e.message ?: "Could not change the group.") }
        detail(id)
    }

    private val groupChat by lazy { ChatGroupConversationScreen(a) { detail(it) } }

    fun detail(id: String) {
        val g = ChatGroups.get(a, id)
        if (g == null) { show(); return }
        val me = ChatIdentity.deviceId()
        val intact = ChatGroups.intact(a, g)
        val mine = intact && g.ownerId == me
        a.showPage(g.name, { show() }) {
            addView(a.label(summary(g), 13f, Theme.grey), a.lp(bottom = 8))
            if (intact && !mine) addView(a.label("Only the owner of this group can change it.", 13f, Theme.grey), a.lp(bottom = 8))
            if (intact) addView(a.primaryButton("Messages") { groupChat.show(g.id) })

            if (intact) {
                val sorted = g.members.sortedWith(compareBy<GroupMember>({ if (it.role == GroupRole.OWNER) 0 else if (it.role == GroupRole.ADMIN) 1 else 2 }, { it.name.lowercase() }))
                for (m in sorted) {
                    val who = deviceLabel(m.id, m.name) + (if (m.id == me) " (this phone)" else "")
                    addView(a.settingsCard(who, roleText(m.role) + "  •  " + platformText(m.platform) + "  •  ID " + m.id.take(12)) {
                        if (mine && m.role != GroupRole.OWNER) {
                            addView(a.ghostButton("Permissions") { choosePerms(g, m) })
                            if (m.role == GroupRole.ADMIN || g.adminsEnabled) {
                                addView(a.ghostButton(if (m.role == GroupRole.ADMIN) "Make member" else "Make administrator") {
                                    change(g.id) { ChatGroups.setRole(a, g.id, m.id, if (m.role == GroupRole.ADMIN) GroupRole.MEMBER else GroupRole.ADMIN) }
                                })
                            }
                            addView(a.ghostButton("Remove") {
                                AlertDialog.Builder(a).setTitle("Remove this device from the group?")
                                    .setMessage("\"" + deviceLabel(m.id, m.name) + "\" loses its place in \"" + g.name + "\" and a new group key is made that it does not get, so it cannot read messages sent after this. The device itself only learns about the removal after it gets a group update (use \"Send the group update\"). Anything it already received, and the old keys it held, stay on that device: Move It cannot delete them from there.")
                                    .setPositiveButton("Remove") { _, _ -> change(g.id) { ChatGroups.removeMember(a, g.id, m.id) } }
                                    .setNegativeButton("Cancel", null).show()
                            })
                        } else if (m.role != GroupRole.OWNER) {
                            addView(a.label(permsText(m.perms), 12f, Theme.grey), a.lp(top = 8))
                        }
                    }, a.lp(top = 12))
                }
            }

            if (mine) {
                addView(a.ghostButton("Add a paired device") { chooseDevice(g) }, a.lp(top = 16))
                addView(a.ghostButton("Invite a device to this group (QR)") { a.chat.showGroupQr(g.id) })
                addView(a.ghostButton("Add a laptop: scan its QR") { a.scanQr("Point at the chat QR on the laptop (Join: show my QR)") { a.chat.joinOfferForGroup(g.id, it) } })
                addView(a.ghostButton("Send the group update (QR)") { syncQr(g.id) })
                addView(a.ghostButton(if (g.adminsEnabled) "Administrators: on (tap to turn off)" else "Administrators: off (tap to turn on)") {
                    change(g.id) { ChatGroups.setAdminsEnabled(a, g.id, !g.adminsEnabled) }
                })
                addView(a.ghostButton("Allowed timers for disappearing messages") { chooseTimers(g) })
                addView(a.label("Disappearing messages in this group: " + ChatGroupConversationScreen.timerPolicyText(g) + " Send the group update afterwards so the other devices apply it.", 12f, Theme.grey))
                addView(a.ghostButton("Rename") { askText("Group name", g.name) { n -> change(g.id) { ChatGroups.rename(a, g.id, n) } } })
                addView(a.ghostButton("Rotate key version") {
                    AlertDialog.Builder(a).setTitle("Rotate the key version?")
                        .setMessage("The group moves to a new key version and you make a new group key. Each device gets it when it connects to this phone; until then it cannot read new messages. Use it after you lose a device or doubt one. Messages already sent keep their old key.")
                        .setPositiveButton("Rotate") { _, _ -> change(g.id) { ChatGroups.rotateKey(a, g.id) } }
                        .setNegativeButton("Cancel", null).show()
                })
            }
            addView(a.dangerButton("Delete group on this phone") {
                AlertDialog.Builder(a).setTitle("Delete this group?")
                    .setMessage("\"" + g.name + "\" is deleted from this phone. Messages are not built yet, so nothing else is affected. Paired devices stay paired.")
                    .setPositiveButton("Delete") { _, _ -> ChatGroups.delete(a, g.id); show() }
                    .setNegativeButton("Cancel", null).show()
            }, a.lp(top = 8))
        }
    }

    private val permLabels = listOf(
        GroupPerm.SEND_MESSAGES to "Send messages", GroupPerm.SEND_FILES to "Send files", GroupPerm.CREATE_INVITES to "Create invitations",
        GroupPerm.APPROVE_DEVICES to "Approve new devices", GroupPerm.REMOVE_MEMBERS to "Remove members"
    )

    private fun permsText(p: Int): String {
        val on = permLabels.filter { (p and it.first) != 0 }.map { it.second }
        return if (on.isEmpty()) "May not send or manage anything" else "May: " + on.joinToString(", ")
    }

    /** the owner picks which disappearing-message timers the group allows (a mask; 0 = no restriction) */
    private fun chooseTimers(g: ChatGroup) {
        val checked = BooleanArray(GroupTtl.OPTIONS.size) { g.ttlMask == 0 || (g.ttlMask and (1 shl it)) != 0 }
        AlertDialog.Builder(a).setTitle("Allowed timers")
            .setMultiChoiceItems(GroupTtl.LABELS, checked) { _, i, on -> checked[i] = on }
            .setPositiveButton("Save") { _, _ ->
                var mask = 0
                for (i in checked.indices) if (checked[i]) mask = mask or (1 shl i)
                if (mask == 0) toast("Tick at least one timer.")
                else {
                    val m = if (mask == GroupTtl.ALL_BITS) 0 else mask
                    if (m != g.ttlMask) change(g.id) { ChatGroups.setTimerPolicy(a, g.id, m) }
                }
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun choosePerms(g: ChatGroup, m: GroupMember) {
        val checked = BooleanArray(permLabels.size) { (m.perms and permLabels[it].first) != 0 }
        AlertDialog.Builder(a).setTitle("What may " + deviceLabel(m.id, m.name) + " do?")
            .setMultiChoiceItems(permLabels.map { it.second }.toTypedArray(), checked) { _, i, on -> checked[i] = on }
            .setPositiveButton("Save") { _, _ ->
                var mask = 0
                for (i in permLabels.indices) if (checked[i]) mask = mask or permLabels[i].first
                change(g.id) { ChatGroups.setPerms(a, g.id, m.id, mask) }
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun chooseDevice(g: ChatGroup) {
        val list = ChatDevices.all(a).filter { d -> d.approved && g.members.none { it.id == d.id } }
        if (list.isEmpty()) { toast("No other paired device. Pair one first."); return }
        val names = list.map { d -> d.nickname.ifEmpty { d.name } + "  (" + platformText(d.platform) + (if (g.revoked.contains(d.id)) ", removed earlier" else "") + ")" }.toTypedArray()
        AlertDialog.Builder(a).setTitle("Add which device?")
            .setItems(names) { _, i ->
                val d = list[i]
                if (g.revoked.contains(d.id)) {
                    AlertDialog.Builder(a).setTitle("Add it again?").setMessage("This device was removed from the group before. Add it again only if you want it back.")
                        .setPositiveButton("Add") { _, _ -> change(g.id) { ChatGroups.addMember(a, g.id, d) } }
                        .setNegativeButton("Cancel", null).show()
                } else change(g.id) { ChatGroups.addMember(a, g.id, d) }
            }
            .setNegativeButton("Cancel", null).show()
    }

    private fun askText(title: String, value: String, done: (String) -> Unit) {
        val input = EditText(a).apply { setText(value); setSingleLine() }
        AlertDialog.Builder(a).setTitle(title).setView(input)
            .setPositiveButton("OK") { _, _ -> val t = input.text.toString().trim(); if (t.isNotEmpty()) done(t) }
            .setNegativeButton("Cancel", null).show()
    }

    // the owner shows a code (QR). Any device of the group (or one that was removed) that opens it gets the current signed state. 5 minutes.
    private fun syncQr(id: String) {
        val g = ChatGroups.get(a, id) ?: return
        val link = try { ChatGroupSync.host(a, id, served = { a.runOnUiThread { toast("A device received the group update.") } }) }
        catch (e: Exception) { toast(e.message ?: "Could not start."); return }
        if (link == null) { toast("Join Wi-Fi, plug in a cable or turn on USB tethering first."); return }
        a.showPage("Send group update", { ChatGroupSync.stop(); detail(id) }) {
            addView(a.label("On the other devices of \"" + g.name + "\" open Chat > Groups > Get a group update and use this code. It works for 5 minutes. A device that was removed gets it too, so it learns about the removal.", 14f, Theme.ink))
            val px = a.dp(240)
            val img = android.widget.ImageView(a)
            try { img.setImageBitmap(com.journeyapps.barcodescanner.BarcodeEncoder().encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px)) } catch (e: Exception) { }
            img.contentDescription = "QR code to scan with the other device"
            addView(img, a.lp(w = 240, h = 240, top = 16).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL })
            addView(a.ghostButton("Copy code") {
                val cm = a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                cm.setPrimaryClip(android.content.ClipData.newPlainText("Move It group update", link)); toast("Copied")
            })
            addView(a.ghostButton("Stop") { ChatGroupSync.stop(); detail(id) })
        }
    }

    /** this phone gets the current signed state from the owner (a code that was scanned or pasted) */
    fun syncFrom(link: String) {
        val wait = AlertDialog.Builder(a).setTitle("Getting the update…").setMessage("Connecting").setCancelable(false).show()
        Thread {
            try {
                val (r, name) = ChatGroupSync.fetch(a, link.trim())
                a.runOnUiThread {
                    wait.dismiss()
                    toast(when (r) {
                        GroupUpdate.UPDATED -> "\"$name\" is up to date now."
                        GroupUpdate.REMOVED -> "You were removed from \"$name\". The copy of this group on this phone was deleted."
                        GroupUpdate.CURRENT -> "\"$name\" was already up to date."
                    })
                    show()
                }
            } catch (e: Exception) { a.runOnUiThread { wait.dismiss(); toast(e.message ?: "Could not get the update.") } }
        }.start()
    }

    private fun toast(t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()
}
