package com.moveit.companion

import android.view.Gravity
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Local Chat and Global Chat, one place (Phase 11, the same rules and words as ChatModeUi.cs). The conversation header shows the LIVE link in one chip ("Local · Wi-Fi", "Global · via relay",
 * "Connecting...", "Offline") and a one-tap swap chip; the first chip opens a small menu (Local / Global / Auto, Go Global, Renew, Turn off Global, Options...). The detailed sheet (ChatRemoteUi) stays as "Options...".
 * Rules (ChatRemote.kt, ChatTransportPolicy.kt, ChatEngine.kt): Global is OFF by default and is only armed by a tap here; it is time-boxed and shows its countdown; Auto never arms it; turning Global off is still
 * the revoke; files over Global and UPnP start OFF after every arm. Every state has words (never colour only), has a content description, and a change is announced to screen readers.
 */
internal object ChatModeUi {
    private val notes = HashMap<String, String>()   // device ID -> the last reason a tap did not work (memory only; shown until the link works)

    class Bar(val view: View, val refresh: () -> Unit)

    private fun toast(a: MainActivity, t: String) = android.widget.Toast.makeText(a, t, android.widget.Toast.LENGTH_LONG).show()

    private fun pill(a: MainActivity): TextView = TextView(a).apply {
        textSize = 12f; setTextColor(Theme.ink); gravity = Gravity.CENTER_VERTICAL
        setPadding(a.dp(12), a.dp(6), a.dp(12), a.dp(6)); minHeight = a.dp(44)
        background = android.graphics.drawable.GradientDrawable().apply { setColor(Theme.field); cornerRadius = a.dp(18).toFloat() }
        isClickable = true; isFocusable = true; maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END
    }

    /** the chip row and the notice line of one conversation. [redraw] draws the conversation again (a note or a message changed). refresh() updates the text only. */
    fun bar(a: MainActivity, peer: String, redraw: () -> Unit): Bar {
        val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
        val row = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        val chip = pill(a); val swap = pill(a)
        row.addView(chip, LinearLayout.LayoutParams(-2, -2)); row.addView(swap, LinearLayout.LayoutParams(-2, -2).apply { marginStart = a.dp(8) })
        val notice = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; visibility = View.GONE }
        col.addView(row); col.addView(notice)
        var lastLink = ""

        fun refresh() {
            val link = ChatEngine.linkText(peer); val kind = ChatEngine.transportOf(peer)
            val mode = ChatRemote.modeOf(a, peer); val armed = ChatRemote.enabled(a); val allowed = ChatRemote.allows(a, peer)
            chip.text = link
            chip.contentDescription = "Connection: $link. Mode: ${ChatTransportPolicy.modeLabel(mode)}. ${ChatRemote.countdownText(a)}. Opens the connection menu."
            val target = ChatTransportPolicy.swapTarget(mode, kind)
            swap.text = if (target == ChatLinkMode.Global) "Switch to Global" else "Switch to Local"
            swap.contentDescription = swap.text
            val free = ChatEngine.switchingTo(peer) == ChatTransportKind.None
            swap.isEnabled = free; swap.alpha = if (free) 1f else 0.5f
            if (lastLink.isNotEmpty() && lastLink != link) chip.announceForAccessibility(link)   // a screen reader says when the link changes
            lastLink = link
            if (kind != ChatTransportKind.None) notes.remove(peer)   // it works now: the old reason is gone
            var msg: String? = null; var label: String? = null; var act: (() -> Unit)? = null
            val busy = ChatEngine.switchingTo(peer) != ChatTransportKind.None || ChatEngine.isConnecting(peer)
            val n = notes[peer]
            if (n != null) msg = n
            else if (mode == ChatLinkMode.Global && !armed) { msg = "Global is off, so this chat uses the local network only."; label = "Renew (" + ChatRemote.durationLabel(ChatRemote.armMinutes(a)) + ")"; act = { goGlobal(a, peer) { refresh2(a, peer, redraw) } } }
            else if (armed && allowed && ChatTransportPolicy.isGlobal(kind) && !ChatRemote.filesAllowed(a)) { msg = ChatTransportPolicy.FILES_OFF_NOTE; label = "Turn on files"; act = { try { ChatRemote.setFiles(a, true) } catch (e: Exception) { toast(a, e.message ?: "Not done.") }; redraw() } }
            else if (kind == ChatTransportKind.None && !busy && mode != ChatLinkMode.Local && (mode == ChatLinkMode.Global || armed)) msg = ChatEngine.queuedReason(a, peer)
            notice.removeAllViews()
            if (msg == null) { notice.visibility = View.GONE; return }
            notice.visibility = View.VISIBLE
            notice.addView(a.label(msg, 12f, Theme.grey).apply { accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE })
            val go = act; val lb = label
            if (lb != null && go != null) notice.addView(a.ghostButton(lb) { go() })
        }
        registry[peer] = ::refresh

        chip.setOnClickListener { menu(a, peer, redraw) }
        swap.setOnClickListener {
            val target = ChatTransportPolicy.swapTarget(ChatRemote.modeOf(a, peer), ChatEngine.transportOf(peer))
            if (target == ChatLinkMode.Global) goGlobal(a, peer) { refresh2(a, peer, redraw) } else choose(a, peer, ChatLinkMode.Local) { refresh2(a, peer, redraw) }
        }
        refresh()
        // the countdown counts down and an expiry shows within 15 s even when nothing else happens
        val tick = object : Runnable { override fun run() { if (!col.isAttachedToWindow) return; try { refresh() } catch (e: Exception) { }; col.postDelayed(this, 15_000) } }
        col.post(tick)
        return Bar(col) { refresh() }
    }

    private val registry = HashMap<String, () -> Unit>()

    /** a connection or the remote setup changed: the chip of that conversation (if it is open) draws its text again */
    fun refreshPeer(peer: String) { try { registry[peer]?.invoke() } catch (e: Exception) { } }
    private fun refresh2(a: MainActivity, peer: String, redraw: () -> Unit) { a.runOnUiThread { try { registry[peer]?.invoke() } catch (e: Exception) { } } }

    private fun menu(a: MainActivity, peer: String, redraw: () -> Unit) {
        val mode = ChatRemote.modeOf(a, peer); val armed = ChatRemote.enabled(a); val allowed = ChatRemote.allows(a, peer)
        val dur = ChatRemote.durationLabel(ChatRemote.armMinutes(a))
        val names = ArrayList<String>(); val acts = ArrayList<() -> Unit>()
        fun add(n: String, f: () -> Unit) { names.add(n); acts.add(f) }
        fun mark(m: ChatLinkMode, t: String) = (if (mode == m) "✓ " else "") + t
        add(mark(ChatLinkMode.Local, "Local (this network only)")) { choose(a, peer, ChatLinkMode.Local) { refresh2(a, peer, redraw) } }
        add(mark(ChatLinkMode.Global, "Global (over the internet)")) { goGlobal(a, peer) { refresh2(a, peer, redraw) } }
        add(mark(ChatLinkMode.Auto, "Auto (Local first, Global as a fallback)")) { choose(a, peer, ChatLinkMode.Auto) { refresh2(a, peer, redraw) } }
        val expired = !armed && ChatRemote.endpoint(a, peer) != null   // the time ran out and this device is still remembered: Renew
        if (expired) add("Renew ($dur)") { goGlobal(a, peer) { refresh2(a, peer, redraw) } }
        else if (!(armed && allowed)) add("Go Global ($dur)") { goGlobal(a, peer) { refresh2(a, peer, redraw) } }
        if (armed) add("Turn off Global") { turnOff(a) { refresh2(a, peer, redraw) } }
        add("Options...") { ChatRemoteUi.show(a, peer) }
        ChatMessageKit.menu(a, names, acts, danger = if (armed) setOf(names.indexOf("Turn off Global")) else emptySet())
    }

    private fun choose(a: MainActivity, peer: String, m: ChatLinkMode, then: () -> Unit) {
        notes.remove(peer); then()
        Thread {
            val err = try { ChatEngine.swapTo(a, peer, m) } catch (e: Exception) { e.message ?: "Not done." }
            if (err != null) notes[peer] = err
            then()
        }.start()
    }

    /** ONE tap: arm Global (when off) for the remembered duration and allow this device with the address or relay already known, then swap to it. With nothing known ONE plain sentence is shown and the sheet opens only from its Options... button. A failed connect says why under the header. */
    fun goGlobal(a: MainActivity, peer: String, then: () -> Unit) {
        notes.remove(peer)
        Thread {
            var res: ChatRemote.GoGlobalResult? = null; var err: String? = null
            try { res = ChatRemote.goGlobal(a, peer) } catch (e: Exception) { err = e.message ?: "Not done." }
            a.runOnUiThread {
                if (err != null) toast(a, err)
                else if (res == ChatRemote.GoGlobalResult.NeedsSetup) {
                    // no form in the normal flow: ONE plain sentence; the address sheet is only behind Options...
                    val d = ChatDevices.get(a, peer)
                    ChatSheet.Builder(a).setTitle("Go Global")
                        .setMessage("Move It does not know yet how to reach ${if (d != null) ChatProfiles.nameOf(d) else "this device"} over the internet. Open Options... to add a way.")
                        .setPositiveButton("Options...") { _, _ -> sheet(a, peer, "", "") { swapAfter(a, peer, then) } }
                        .setNegativeButton("OK", null).show()
                }
                else swapAfter(a, peer, then)
            }
        }.start()
    }

    private fun swapAfter(a: MainActivity, peer: String, then: () -> Unit) {
        then()
        Thread {
            val err = try { ChatEngine.swapTo(a, peer, ChatLinkMode.Global) } catch (e: Exception) { e.message ?: "Not done." }
            if (err != null) notes[peer] = err
            then()
        }.start()
    }

    fun turnOff(a: MainActivity, then: () -> Unit) {
        ChatSheet.Builder(a).setTitle("Turn off Global Chat?")
            .setMessage("Chats over the internet close now and the allowed devices and the relay are forgotten on this phone. A remembered address stays only if you chose \"Remember this address\".")
            .setDanger(true).setPositiveButton("Turn off") { _, _ -> try { ChatRemote.setEnabled(a, false) } catch (e: Exception) { toast(a, e.message ?: "Not done.") }; then() }
            .setNegativeButton("Cancel", null).show()
    }

    /** the ONE compact sheet, shown only when nothing is known for this device: address (prefilled), relay, Test, Remember, Save. [done] runs when Global is armed and the device allowed. */
    fun sheet(a: MainActivity, peer: String, addr0: String, relay0: String, done: () -> Unit) {
        val d = ChatDevices.get(a, peer) ?: return
        val known = ChatRemote.knownSetup(a, peer)
        val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(a.dp(20), a.dp(4), a.dp(20), 0) }
        val e = android.widget.EditText(a).apply { setText(addr0.ifEmpty { known.first }); hint = "name.example.com:50621 or 203.0.113.5:50621"; contentDescription = "Address of this device"; filters = arrayOf(android.text.InputFilter.LengthFilter(253)) }
        val r = android.widget.EditText(a).apply { setText(relay0.ifEmpty { known.second }); hint = "relay.example.com:${ChatRemote.DEFAULT_RELAY_PORT} (optional)"; contentDescription = "Relay address, optional"; filters = arrayOf(android.text.InputFilter.LengthFilter(253)) }
        val res = TextView(a).apply { accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE }
        val test = android.widget.Button(a).apply {
            text = "Test"
            setOnClickListener {
                isEnabled = false; res.text = "Testing..."
                val ad = e.text.toString(); val rl = r.text.toString()
                Thread {
                    val m = try { if (ad.isNotBlank()) ChatRemote.test(ad) else if (rl.isNotBlank()) ChatEngine.testRelay(rl) else "Type an address or a relay first." } catch (x: Exception) { "The test could not run." }
                    a.runOnUiThread { res.text = m; isEnabled = true }
                }.start()
            }
        }
        val remember = android.widget.CheckBox(a).apply { text = "Remember this address (sealed on this phone, even after Global is turned off)"; isChecked = ChatRemote.rememberSetup(a) }
        box.addView(e); box.addView(r); box.addView(test); box.addView(res); box.addView(remember)
        ChatSheet.Builder(a).setTitle("Go Global")
            .setMessage("Chat with ${ChatProfiles.nameOf(d)} over the internet for ${ChatRemote.durationLabel(ChatRemote.armMinutes(a))}. Type the address of that device (a router port-forward to port ${ChatRemote.DEFAULT_PORT}, or a VPN address) or a relay you run. Move It has no server of its own.")
            .setView(box)
            .setPositiveButton("Turn on and save") { _, _ ->
                val ad = e.text.toString(); val rl = r.text.toString(); val rem = remember.isChecked
                Thread {
                    val err = try { ChatRemote.armWithSetup(a, peer, ad, rl, rem); null } catch (x: Exception) { x.message ?: "Not saved." }
                    a.runOnUiThread { if (err == null) done() else { toast(a, err); sheet(a, peer, ad, rl, done) } }   // the sheet opens again with the reason
                }.start()
            }.setNegativeButton("Cancel", null).show()
    }
}
