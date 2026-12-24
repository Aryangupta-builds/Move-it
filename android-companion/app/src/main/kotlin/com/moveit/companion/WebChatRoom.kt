package com.moveit.companion

import android.app.Dialog
import android.view.Gravity
import android.view.WindowManager
import android.widget.EditText
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView

/** The full-screen chat of Web Chat on the host: header, bubbles (mine on the right), composer at the bottom. */
internal class WebChatRoom(private val a: MainActivity, private val attach: (android.view.View) -> Unit,
                           private val save: (String) -> Unit, private val corner: () -> Unit) {
    private val dialog = Dialog(a, android.R.style.Theme_DeviceDefault_NoActionBar)
    private val count = a.label("", 12f, Theme.grey)
    private val action = a.label("", 14f, Theme.acc, true)
    private val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(8)) }
    private val scroll = ScrollView(a).apply { addView(list) }
    private var drawn = ""
    private val loading = android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { isIndeterminate = true; visibility = android.view.View.GONE }

    /** the QR opens as a small dropdown card under the QR button (not a full-screen dialog) */
    private fun showQr(anchor: android.view.View) {
        val global = WebChat.globalLink()
        val link = global ?: WebChat.localLink() ?: return
        val size = if (a.tablet) 240 else 200
        val img = ImageView(a).apply {
            setImageBitmap(LogoQr(a).encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, a.dp(size), a.dp(size)))
            setPadding(a.dp(10), a.dp(10), a.dp(10), a.dp(10)); background = a.box(android.graphics.Color.WHITE, 16); adjustViewBounds = true
        }
        var pop: android.widget.PopupWindow? = null
        fun btn(t: String, run: () -> Unit) = a.label(t, 14f, Theme.acc, true).apply {
            gravity = Gravity.CENTER; setPadding(a.dp(12), a.dp(10), a.dp(12), a.dp(10)); background = a.box(Theme.field, 14); setOnClickListener { run() }
        }
        val card = LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL
            background = a.box(Theme.card, 20, Theme.line); setPadding(a.dp(16), a.dp(14), a.dp(16), a.dp(14))
            addView(a.label(if (global != null) "Global link" else "Wi-Fi link", 16f, Theme.ink, true).apply { gravity = Gravity.CENTER })
            addView(a.label(if (global != null) "Scan from any network" else "Scan on the same Wi-Fi", 12f, Theme.grey).apply { gravity = Gravity.CENTER }, a.lp(top = 2, bottom = 10))
            addView(img, a.lp(size + 20, size + 20))
            val row = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL }
            row.addView(btn("Copy link") {
                (a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager)
                    .setPrimaryClip(android.content.ClipData.newPlainText("Move It link", link))
                android.widget.Toast.makeText(a, "Link copied", android.widget.Toast.LENGTH_SHORT).show()
            }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginEnd = a.dp(6) })
            row.addView(btn("Share") {
                val i = android.content.Intent(android.content.Intent.ACTION_SEND).setType("text/plain").putExtra(android.content.Intent.EXTRA_TEXT, link)
                a.startActivity(android.content.Intent.createChooser(i, "Share link"))
                pop?.dismiss()
            }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6) })
            addView(row, a.lp(top = 12))
        }
        val w = a.dp(size + 52)
        val popup = android.widget.PopupWindow(card, w, android.view.ViewGroup.LayoutParams.WRAP_CONTENT, true).apply {
            isOutsideTouchable = true; elevation = a.dp(12).toFloat()
            setBackgroundDrawable(android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT))
        }
        // right edge of the card lines up with the right edge of the screen, just below the header
        pop = popup
        popup.showAsDropDown(anchor, -(w - anchor.width) + a.dp(4), a.dp(4))
    }

    init {
        val head = LinearLayout(a).apply {
            gravity = Gravity.CENTER_VERTICAL; setBackgroundColor(Theme.card); setPadding(a.dp(8), a.dp(8), a.dp(8), a.dp(8))
            addView(a.label("\u2039", 30f, Theme.ink).apply { setPadding(a.dp(8), 0, a.dp(12), 0); contentDescription = "Back"; setOnClickListener { dialog.dismiss() } })
            addView(ImageView(a).apply { setImageResource(R.drawable.ic_launcher) }, LinearLayout.LayoutParams(a.dp(36), a.dp(36)))
            val names = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(a.dp(10), 0, 0, 0) }
            names.addView(a.label("Web Chat", 17f, Theme.ink, true)); names.addView(count)
            addView(names, LinearLayout.LayoutParams(0, -2, 1f))
            fun top(t: String, run: () -> Unit) = a.label(t, 14f, Theme.acc, true).apply { setPadding(a.dp(10), a.dp(10), a.dp(10), a.dp(10)); setOnClickListener { run() } }
            addView(top("Go global") {
                WebChat.startGlobal()
                android.widget.Toast.makeText(a, "Preparing the global link. Wi-Fi chat keeps working.", android.widget.Toast.LENGTH_LONG).show()
            })
            val qrBtn = top("QR") { }
            qrBtn.setOnClickListener { showQr(qrBtn) }
            addView(qrBtn)
            addView(action.apply { setPadding(a.dp(12), a.dp(10), a.dp(12), a.dp(10)); setOnClickListener { corner() } })
        }
        val input = EditText(a).apply { hint = "Message"; maxLines = 4; setTextColor(Theme.ink); setHintTextColor(Theme.hint); background = a.box(Theme.card, 24, Theme.line); setPadding(a.dp(18), a.dp(10), a.dp(18), a.dp(10)) }
        fun round(t: String, about: String, run: () -> Unit) = a.label(t, 20f, Theme.ink).apply {
            gravity = Gravity.CENTER; background = a.box(Theme.card, 24, Theme.line); contentDescription = about; setOnClickListener { run() }
        }
        val bar = LinearLayout(a).apply {
            gravity = Gravity.BOTTOM; setPadding(a.dp(8), a.dp(6), a.dp(8), a.dp(8))
            addView(round("\uD83D\uDCCE", "Attach a file") { }.also { v -> v.setOnClickListener { attach(v) } }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
            addView(input, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6); it.marginEnd = a.dp(6) })
            addView(round("\u27A4", "Send") {
                val text = input.text.toString().trim()
                if (text.isNotEmpty()) { WebChat.add(WebChat.hostName, text); input.setText(""); draw() }
            }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
        }
        dialog.setContentView(LinearLayout(a).apply {
            orientation = LinearLayout.VERTICAL; fitsSystemWindows = true; setBackgroundColor(Theme.field)
            addView(head); addView(loading); addView(scroll, LinearLayout.LayoutParams(-1, 0, 1f)); addView(bar)
        })
        dialog.window?.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
    }

    fun show() { if (!a.isFinishing) { dialog.show(); draw() } }
    fun close() { try { dialog.dismiss() } catch (e: Exception) { } }

    fun update(devices: String, button: String) { val going = WebChat.globalWanted && WebChat.globalState == 1
        loading.visibility = if (going) android.view.View.VISIBLE else android.view.View.GONE
        count.text = if (going) "Going global\u2026" else if (WebChat.globalWanted && WebChat.globalState == 3) "Could not go global" + (WebChat.globalNote?.let { ": $it" } ?: "") + ". Local chat continues." else devices
        action.text = button; if (dialog.isShowing) draw() }

    private fun draw() {
        val msgs = WebChat.live()
        val key = msgs.joinToString { it.n.toString() }
        if (key == drawn) return
        drawn = key; list.removeAllViews()
        if (msgs.isEmpty()) {
            list.addView(a.label("No messages yet\nOpen the link or scan the QR on another device to start chatting.", 14f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(a.dp(24), a.dp(48), a.dp(24), 0) }, LinearLayout.LayoutParams(-1, -2))
        }
        var prev: String? = null
        val maxW = minOf(a.dp(520), a.resources.displayMetrics.widthPixels * 3 / 4)
        for (m in msgs) {
            val mine = m.cid == "app"
            val file = m.text.startsWith(WebChat.FILE_MARK)
            val body = if (file) "\uD83D\uDCCE " + m.text.substringAfter(':') + "\nTap to save" else m.text
            val time = java.text.DateFormat.getTimeInstance(java.text.DateFormat.SHORT).format(java.util.Date(m.at))
            val b = LinearLayout(a).apply {
                orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(6))
                val r = a.dp(18).toFloat(); val t = a.dp(4).toFloat()
                // the corner next to the sender is a little sharper, like a speech bubble
                background = android.graphics.drawable.GradientDrawable().apply {
                    setColor(if (mine) 0xFF2B7FFF.toInt() else Theme.card)
                    cornerRadii = if (mine) floatArrayOf(r, r, r, r, t, t, r, r) else floatArrayOf(r, r, r, r, r, r, t, t)
                    if (!mine) setStroke(a.dp(1), Theme.line)
                }
                val ink = if (mine) -1 else Theme.ink
                if (!mine && prev != m.from) addView(a.label(m.from, 12f, Theme.acc, true))
                val copy = android.view.View.OnLongClickListener {
                    (a.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("message", m.text))
                    android.widget.Toast.makeText(a, "Message copied", android.widget.Toast.LENGTH_SHORT).show(); true
                }
                addView(a.label(body, 15f, ink).apply {
                    maxWidth = maxW
                    if (!file) {
                        android.text.util.Linkify.addLinks(this, android.text.util.Linkify.WEB_URLS)
                        setLinkTextColor(if (mine) 0xFFD6EBFF.toInt() else 0xFF4EA1FF.toInt())
                        setOnLongClickListener(copy)
                    }
                })
                if (!file) setOnLongClickListener(copy)
                addView(a.label(time, 10f, if (mine) -1 else Theme.grey).apply { gravity = Gravity.END }, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.END })
                if (file) setOnClickListener { save(m.text) }
            }
            list.addView(b, LinearLayout.LayoutParams(-2, -2).also { it.gravity = if (mine) Gravity.END else Gravity.START; it.topMargin = a.dp(if (prev == m.from) 2 else 10) })
            prev = m.from
        }
        scroll.post { scroll.fullScroll(ScrollView.FOCUS_DOWN) }
    }
}
