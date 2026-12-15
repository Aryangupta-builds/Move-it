package com.moveit.companion

import android.app.Dialog
import android.view.Gravity
import android.view.WindowManager
import android.widget.EditText
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView

/** The full-screen chat of Web Chat on the host: header, bubbles (mine on the right), composer at the bottom. */
internal class WebChatRoom(private val a: MainActivity, private val attach: () -> Unit,
                           private val save: (String) -> Unit, private val corner: () -> Unit) {
    private val dialog = Dialog(a, android.R.style.Theme_DeviceDefault_NoActionBar)
    private val count = a.label("", 12f, Theme.grey)
    private val action = a.label("", 14f, Theme.acc, true)
    private val list = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(8)) }
    private val scroll = ScrollView(a).apply { addView(list) }
    private var drawn = ""
    private val loading = android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { isIndeterminate = true; visibility = android.view.View.GONE }

    private fun showQr() {
        val link = WebChat.globalLink() ?: WebChat.localLink() ?: return
        val img = ImageView(a).apply {
            setImageBitmap(LogoQr(a).encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, a.dp(260), a.dp(260)))
            setPadding(a.dp(16), a.dp(16), a.dp(16), a.dp(16)); setBackgroundColor(android.graphics.Color.WHITE); adjustViewBounds = true
        }
        android.app.AlertDialog.Builder(a).setTitle(if (WebChat.globalLink() != null) "Global link" else "Wi-Fi link").setView(img)
            .setPositiveButton("Share link") { _, _ ->
                val i = android.content.Intent(android.content.Intent.ACTION_SEND).setType("text/plain").putExtra(android.content.Intent.EXTRA_TEXT, link)
                a.startActivity(android.content.Intent.createChooser(i, "Share link"))
            }.setNegativeButton("Close", null).show()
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
            addView(top("QR") { showQr() })
            addView(action.apply { setPadding(a.dp(12), a.dp(10), a.dp(12), a.dp(10)); setOnClickListener { corner() } })
        }
        val input = EditText(a).apply { hint = "Message"; maxLines = 4; setTextColor(Theme.ink); setHintTextColor(Theme.hint); background = a.box(Theme.card, 24, Theme.line); setPadding(a.dp(18), a.dp(10), a.dp(18), a.dp(10)) }
        fun round(t: String, about: String, run: () -> Unit) = a.label(t, 20f, Theme.ink).apply {
            gravity = Gravity.CENTER; background = a.box(Theme.card, 24, Theme.line); contentDescription = about; setOnClickListener { run() }
        }
        val bar = LinearLayout(a).apply {
            gravity = Gravity.BOTTOM; setPadding(a.dp(8), a.dp(6), a.dp(8), a.dp(8))
            addView(round("\uD83D\uDCCE", "Attach a file") { attach() }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
            addView(input, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = a.dp(6); it.marginEnd = a.dp(6) })
            addView(round("\u27A4", "Send") {
                val text = input.text.toString().trim()
                if (text.isNotEmpty()) { WebChat.add("Phone", text); input.setText(""); draw() }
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
        count.text = if (going) "Going global\u2026" else if (WebChat.globalWanted && WebChat.globalState == 3) "Could not go global. Local chat continues." else devices
        action.text = button; if (dialog.isShowing) draw() }

    private fun draw() {
        val msgs = WebChat.live()
        val key = msgs.joinToString { it.n.toString() }
        if (key == drawn) return
        drawn = key; list.removeAllViews()
        for (m in msgs) {
            val mine = m.cid == "app"
            val file = m.text.startsWith(WebChat.FILE_MARK)
            val body = if (file) "\uD83D\uDCCE " + m.text.substringAfter(':') + "\nTap to save" else m.text
            val time = java.text.DateFormat.getTimeInstance(java.text.DateFormat.SHORT).format(java.util.Date(m.at))
            val b = LinearLayout(a).apply {
                orientation = LinearLayout.VERTICAL; setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(6))
                background = a.box(if (mine) 0xFF2B7FFF.toInt() else Theme.card, 16, 0)
                val ink = if (mine) -1 else Theme.ink
                if (!mine) addView(a.label(m.from, 12f, Theme.acc, true))
                addView(a.label(body, 15f, ink).apply { maxWidth = a.resources.displayMetrics.widthPixels * 3 / 4 })
                addView(a.label(time, 10f, if (mine) -1 else Theme.grey).apply { gravity = Gravity.END }, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.END })
                if (file) setOnClickListener { save(m.text) }
            }
            list.addView(b, LinearLayout.LayoutParams(-2, -2).also { it.gravity = if (mine) Gravity.END else Gravity.START; it.topMargin = a.dp(6) })
        }
        scroll.post { scroll.fullScroll(ScrollView.FOCUS_DOWN) }
    }
}
