package com.moveit.companion

import android.Manifest
import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.DashPathEffect
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.animation.LinearInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView

// Upgrade Phase 4: first-launch introduction and permission setup for the Android app.
// Plain Views (no Compose, no new dependency), drawn over the existing screen like the QR scanner layer.
// Written, NOT compiled, NOT run on a device.
//
// What it asks for, and why (nothing else is requested here):
//   - Notifications (Android 13+ only): the transfer progress notification.
//   - Camera: scanning a QR code. Optional: the 6-digit code can be typed instead.
// Files, the hotspot and Wi-Fi Direct are NOT requested here. They are explained, and Android asks at the moment the feature is used.
// No permission is added to the manifest by this phase.

/** Decides, once, whether this launch is a first launch, and remembers the answer. Safe for people who already use the app. */
object OnboardingGate {
    private const val PREFS = "moveit"
    private const val DONE = "onboarding_v"        // the version of the introduction that was completed (or skipped silently for an existing user)
    private const val PENDING = "ob_pending"       // a fresh install was detected and the introduction was not finished yet
    const val VERSION = 1

    /**
     * True only for a fresh install that has not finished the introduction.
     * An existing user (saved settings exist, or the app was updated over an older version) is marked done silently and never sees it.
     * Call it at the very start of onCreate, before anything else writes settings.
     */
    fun shouldShow(c: Context): Boolean = try {
        val sp = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        when {
            sp.getInt(DONE, 0) >= VERSION -> false
            sp.getBoolean(PENDING, false) -> true      // decided earlier on this install: keep going until it is finished
            existingInstall(c, sp) -> { sp.edit().putInt(DONE, VERSION).apply(); false }
            else -> { sp.edit().putBoolean(PENDING, true).apply(); true }
        }
    } catch (e: Exception) { false }                   // when in doubt never block the app

    private fun existingInstall(c: Context, sp: android.content.SharedPreferences): Boolean {
        if (sp.all.isNotEmpty()) return true
        if (c.getSharedPreferences("moveit_ati", Context.MODE_PRIVATE).all.isNotEmpty()) return true
        return try {
            val pi = c.packageManager.getPackageInfo(c.packageName, 0)
            pi.lastUpdateTime - pi.firstInstallTime > 5000L   // replaced by a newer APK: somebody already used it
        } catch (e: Exception) { true }
    }

    /** reached the last page: never show the introduction again. Notification permission was offered, so the old "ask once" prompt stays quiet too. */
    fun complete(c: Context) {
        try {
            c.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putInt(DONE, VERSION).remove(PENDING).putBoolean("askedNotif", true).putBoolean("ob_fresh", true).apply()
        } catch (e: Exception) { }
    }
}

class OnboardingUi private constructor(private val a: MainActivity, private val standalone: Boolean, startAt: Int) {

    companion object {
        const val REQ_NOTIF = 41
        const val REQ_CAMERA = 42
        private const val WELCOME = 0
        private const val CONNECT = 1
        private const val PRIVATE = 2
        private const val PERMS = 3
        private const val READY = 4

        @Volatile var current: OnboardingUi? = null
            private set
        /** true for the rest of the session after the first-launch flow ended: the battery question waits for the next launch */
        @Volatile var justFinished = false
            private set
        /** the battery question is most useful right before a long transfer: on a fresh install it waits for the first finished transfer */
        fun batteryAskAllowed(c: Context): Boolean = try {
            val sp = c.getSharedPreferences("moveit", Context.MODE_PRIVATE)
            !justFinished && (!sp.getBoolean("ob_fresh", false) || sp.getBoolean("has_transferred", false))
        } catch (e: Exception) { true }
        private var resumeIndex = 0   // survives a recreate() (theme change, rotation on tablets)

        /** first launch: the full introduction */
        fun showIntro(a: MainActivity) {
            if (current != null) return
            OnboardingUi(a, false, resumeIndex.coerceIn(0, PERMS)).attach()
        }

        /** Settings > Permission setup: only the permission page, nothing is stored, Done just closes it */
        fun showPermissionSetup(a: MainActivity) {
            if (current != null) return
            OnboardingUi(a, true, PERMS).attach()
        }

        fun onResume() { current?.refresh() }                       // back from the system Settings: read the real state again
        fun onBack(): Boolean = current?.back() ?: false
        fun onResult(requestCode: Int): Boolean {
            val u = current ?: return false
            if (requestCode != REQ_NOTIF && requestCode != REQ_CAMERA) return false
            u.refresh(); return true
        }
        /**
         * Every permission answer in the app (QR scanner, notifications, hotspot, migration) goes through here, so the setup screen can tell
         * "never asked" from "refused, Android will not ask again" whoever asked first.
         */
        fun noteResult(c: Context, perms: Array<out String>, res: IntArray) {
            try {
                val e = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).edit()
                for (i in perms.indices) if (i < res.size && res[i] != PackageManager.PERMISSION_GRANTED) e.putBoolean("ob_asked_" + perms[i], true)
                e.apply()
            } catch (x: Exception) { }
        }

        fun openAppSettings(c: Context) {
            try { c.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + c.packageName)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (e: Exception) { }
        }

        fun onDestroy(a: MainActivity) { if (current?.a === a) current = null }
        /** the older "ask once" prompts must not appear on top of this screen */
        fun holdsPrompts(): Boolean = current != null
    }

    private enum class St { GRANTED, CAN_ASK, BLOCKED, UNAVAILABLE }

    private val reduced = reducedMotion(a)
    private val sp get() = a.getSharedPreferences("moveit", Context.MODE_PRIVATE)
    private var index = startAt
    private lateinit var root: FrameLayout
    private lateinit var content: FrameLayout
    private lateinit var bottom: LinearLayout
    private lateinit var skip: TextView
    private var hidden: List<Pair<View, Int>> = emptyList()

    private fun dp(v: Int) = a.dp(v)
    private fun tv(t: String, size: Float, color: Int, bold: Boolean = false) = TextView(a).apply {
        text = t; textSize = a.ts(size); setTextColor(color); if (bold) setTypeface(null, Typeface.BOLD)
    }

    // ---------------- frame ----------------
    private fun attach() {
        val host = a.findViewById<ViewGroup>(android.R.id.content) ?: return
        root = FrameLayout(a).apply { setBackgroundColor(Theme.bg); isClickable = true }   // swallows touches so nothing underneath can be tapped
        val column = MaxWidthLinear(a, dp(520)).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(24), dp(12), dp(24), dp(20)) }
        skip = tv("Skip", 14f, Theme.grey, true).apply {
            setPadding(dp(14), dp(10), dp(14), dp(10)); isClickable = true; contentDescription = "Skip the introduction"
            background = a.rip(GradientDrawable().apply { cornerRadius = dp(18).toFloat(); setColor(0x00000000) })
            setOnClickListener { show(PERMS, 1) }   // never skips the permission explanation, only the pictures
        }
        column.addView(skip, LinearLayout.LayoutParams(-2, -2).also { it.gravity = Gravity.END })
        content = FrameLayout(a)
        column.addView(content, LinearLayout.LayoutParams(-1, 0, 1f))
        bottom = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL }
        column.addView(bottom, LinearLayout.LayoutParams(-1, -2))
        root.addView(column, FrameLayout.LayoutParams(-1, -1).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        // TalkBack and other services must not reach the app underneath while this screen is open
        hidden = (0 until host.childCount).map { host.getChildAt(it) }.filter { it !== root }.map { it to it.importantForAccessibility }
        for ((v, _) in hidden) v.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        if (Build.VERSION.SDK_INT >= 28) root.accessibilityPaneTitle = if (standalone) "Permission setup" else "Welcome to Move It"
        host.addView(root, FrameLayout.LayoutParams(-1, -1))
        current = this
        if (!reduced) { root.alpha = 0f; root.animate().alpha(1f).setDuration(260L).setInterpolator(Motion.decel).start() }
        show(index, 0)
    }

    private fun close() {
        current = null
        for ((v, old) in hidden) try { v.importantForAccessibility = old } catch (e: Exception) { }
        hidden = emptyList()
        try { (root.parent as? ViewGroup)?.removeView(root) } catch (e: Exception) { }
    }

    private fun back(): Boolean {
        when {
            standalone -> close()
            index > WELCOME -> show(index - 1, -1)
            else -> a.finish()      // first page: leave the app; the introduction is shown again next time
        }
        return true
    }

    private fun show(i: Int, dir: Int) {
        index = i
        if (!standalone) {
            resumeIndex = i
            if (i == READY) { OnboardingGate.complete(a); justFinished = true }   // saved on arrival: closing the app here does not repeat the introduction
        }
        val page = when (i) { WELCOME -> welcomePage(); CONNECT -> connectPage(); PRIVATE -> privatePage(); PERMS -> permsPage(); else -> readyPage() }
        content.removeAllViews()
        content.addView(page, FrameLayout.LayoutParams(-1, -1))
        if (!reduced && dir != 0) {
            page.alpha = 0f; page.translationX = dir * dp(28).toFloat()
            page.animate().alpha(1f).translationX(0f).setDuration(280L).setInterpolator(Motion.decel).start()
        }
        skip.visibility = if (!standalone && i < PERMS) View.VISIBLE else View.INVISIBLE
        buildBottom(i)
    }

    private fun refresh() {
        if (index != PERMS && index != READY) return
        val y = (content.getChildAt(0) as? ScrollView)?.scrollY ?: 0
        show(index, 0)
        if (y > 0) (content.getChildAt(0) as? ScrollView)?.let { sv -> sv.post { sv.scrollTo(0, y) } }   // same place after coming back from a dialog or Settings
    }

    private fun buildBottom(i: Int) {
        bottom.removeAllViews()
        if (!standalone && i <= PERMS) bottom.addView(dots(i), LinearLayout.LayoutParams(-2, dp(10)).also { it.bottomMargin = dp(10) })
        val label = when { standalone -> "Done"; i == PERMS -> "Continue"; i == READY -> "Open Move It"; else -> "Next" }
        bottom.addView(a.primaryButton(label) {
            when {
                standalone -> close()
                i == READY -> close()
                else -> show(i + 1, 1)
            }
        })
        if (i == PERMS) bottom.addView(tv("You can change any of this later in Settings > Permission setup.", 12f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(0, dp(10), 0, 0) })
    }

    private fun dots(active: Int): View = LinearLayout(a).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER
        for (k in 0..PERMS) addView(View(a).apply {
            background = GradientDrawable().apply { cornerRadius = dp(5).toFloat(); setColor(if (k == active) Theme.acc else Theme.stepOff) }
        }, LinearLayout.LayoutParams(if (k == active) dp(22) else dp(8), dp(8)).also { it.marginStart = dp(3); it.marginEnd = dp(3) })
    }

    private fun page(build: LinearLayout.() -> Unit): View = ScrollView(a).apply {
        isVerticalScrollBarEnabled = false; isFillViewport = true
        addView(LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; setPadding(0, dp(8), 0, dp(12)); build() }, FrameLayout.LayoutParams(-1, -2))
    }

    private fun LinearLayout.heading(title: String, body: String) {
        addView(tv(title, 28f, Theme.ink, true).apply { gravity = Gravity.START; setPadding(0, dp(8), 0, 0); accessibilityHeading() })
        addView(tv(body, 15f, Theme.grey).apply { setPadding(0, dp(10), 0, dp(18)); setLineSpacing(0f, 1.15f) })
    }

    private fun View.accessibilityHeading() { if (Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true }

    private fun iconTile(icon: String, color: Int): View = FrameLayout(a).apply {
        background = GradientDrawable().apply { cornerRadius = dp(14).toFloat(); setColor(color) }
        addView(GlyphIcon(a, icon).apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(22), dp(22)).also { it.gravity = Gravity.CENTER })
    }

    /** a plain information card: icon, title, text. [chip] is an optional small status label on the right. */
    private fun card(icon: String, tile: Int, title: String, body: String, chip: View? = null, action: View? = null): View = LinearLayout(a).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(16), dp(14), dp(16), dp(14))
        background = a.box(Theme.card, Theme.R_CARD)
        val top = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        top.addView(iconTile(icon, tile), LinearLayout.LayoutParams(dp(44), dp(44)).also { it.marginEnd = dp(14) })
        top.addView(tv(title, 16f, Theme.ink, true), LinearLayout.LayoutParams(0, -2, 1f))
        if (chip != null) top.addView(chip, LinearLayout.LayoutParams(-2, -2).also { it.marginStart = dp(8) })
        addView(top)
        addView(tv(body, 13.5f, Theme.grey).apply { setPadding(0, dp(10), 0, 0); setLineSpacing(0f, 1.12f) })
        if (action != null) addView(action)
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(12) }
    }

    private fun chip(text: String, color: Int): View = tv(text, 11.5f, color, true).apply {
        setPadding(dp(10), dp(4), dp(10), dp(4))
        background = GradientDrawable().apply { cornerRadius = dp(Theme.R_CHIP + 6).toFloat(); setStroke(dp(1), color); setColor(0x00000000) }
    }

    // ---------------- pages 1 to 3: the introduction ----------------
    private fun welcomePage(): View = page {
        addView(TransferArt(a, reduced), LinearLayout.LayoutParams(-1, dp(190)).also { it.topMargin = dp(8); it.bottomMargin = dp(20) })
        heading("Welcome to Move It", "Send files between your phone and your computer, or another phone. Fast, private and local-first: your files go straight from one device to the other.")
        addView(card("send", Theme.TILE_BLUE, "Pick files, pick a device", "Choose what to send, choose where it goes. Nothing is sent before you decide."))
    }

    private fun connectPage(): View = page {
        heading("Easy device connection", "Connect in whichever way suits you. Move It supports these:")
        addView(card("eye", Theme.TILE_VIOLET, "Scan a QR code", "Point the camera at the code on the other device."))
        addView(card("wifi", Theme.TILE_TEAL, "Same Wi-Fi", "Move It finds the laptop on your Wi-Fi by itself. If not, type the 6-digit pairing code."))
        addView(card("phone", Theme.TILE_AMBER, "No shared Wi-Fi", "Start a hotspot on this phone, or use Wi-Fi Direct between two Android phones."))
    }

    private fun privatePage(): View = page {
        heading("Fast and private", "Transfers use the connection between your own devices.")
        addView(card("laptop", Theme.TILE_GREEN, "Directly between devices", "Files travel over your Wi-Fi, hotspot or Wi-Fi Direct connection to the other device, not through a Move It server."))
        addView(card("person", Theme.TILE_PINK, "No account needed", "You do not have to sign up or sign in to send or receive files."))
        addView(card("lock", Theme.TILE_BLUE, "You stay in control", "Devices are paired with a code or a QR code, and nothing is sent until you choose files and a device. The optional \"Share with a link\" feature does use the internet, and only when you start it."))
    }

    // ---------------- page 4: permissions ----------------
    private fun permsPage(): View = page {
        heading("A little access", "Move It asks only for what its features need. You can continue without allowing anything, and the parts that need a permission will ask again when you use them.")
        // Notifications: Android 13 and newer only
        addView(permCard("bell", Theme.TILE_AMBER, "Notifications",
            "Shows the progress of a transfer and keeps it running while the screen is off. Without it transfers still work, but you will not see the progress notification.",
            Manifest.permission.POST_NOTIFICATIONS, REQ_NOTIF, Build.VERSION.SDK_INT >= 33, "Not needed on this Android version"))
        // Camera
        addView(permCard("eye", Theme.TILE_VIOLET, "Camera",
            "Used only to scan the QR code on the other device. If you would rather not allow it, type the 6-digit code instead.",
            Manifest.permission.CAMERA, REQ_CAMERA, a.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY), "No camera on this device"))
        // Asked only when the feature is used: explained, never requested from here
        addView(card("file", Theme.TILE_BLUE, "Files", "When you send, Android's own file picker opens, so Move It only sees the files you choose. Phone migration and backups ask for their own access when you start them.", chip("Asked when needed", Theme.grey)))
        addView(card("wifi", Theme.TILE_TEAL, "Hotspot and Wi-Fi Direct", "Only if you start a phone hotspot or a Wi-Fi Direct connection, Android asks for \"Nearby devices\" at that moment (on Android 12 and older it is called Location).", chip("Asked when needed", Theme.grey)))
    }

    private fun state(perm: String, available: Boolean): St {
        if (!available) return St.UNAVAILABLE
        if (a.checkSelfPermission(perm) == PackageManager.PERMISSION_GRANTED) return St.GRANTED
        val asked = sp.getBoolean("ob_asked_$perm", false)
        // Android shows no more dialogs once it says "do not ask again" (or after two refusals): only the system Settings can change it
        return if (asked && !a.shouldShowRequestPermissionRationale(perm)) St.BLOCKED else St.CAN_ASK
    }

    private fun permCard(icon: String, tile: Int, title: String, why: String, perm: String, code: Int, available: Boolean, unavailableText: String): View {
        val st = state(perm, available)
        val asked = sp.getBoolean("ob_asked_$perm", false)
        val badge = when (st) {
            St.GRANTED -> chip("Allowed", Theme.ok)
            St.UNAVAILABLE -> chip("Not needed", Theme.grey)
            else -> chip(if (asked) "Not allowed" else "Not yet allowed", if (asked) Theme.err else Theme.grey)
        }
        val body = if (st == St.UNAVAILABLE) "$why\n\n$unavailableText." else if (st == St.BLOCKED) "$why\n\nAndroid will not show this question again. You can turn it on in the phone's settings." else why
        val action: View? = when (st) {
            St.CAN_ASK -> a.ghostButton(if (asked) "Try again" else "Allow") {
                sp.edit().putBoolean("ob_asked_$perm", true).apply()
                try { a.requestPermissions(arrayOf(perm), code) } catch (e: Exception) { refresh() }
            }
            St.BLOCKED -> a.ghostButton("Open settings") {
                try { a.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + a.packageName))) } catch (e: Exception) { }
            }
            else -> null
        }
        return card(icon, tile, title, body, badge, action)
    }

    // ---------------- page 5: ready ----------------
    private fun readyPage(): View = page {
        gravity = Gravity.CENTER_HORIZONTAL
        val badge = FrameLayout(a).apply {
            background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(Theme.ok) }
            addView(GlyphIcon(a, "check").apply { tint = Color.WHITE }, FrameLayout.LayoutParams(dp(46), dp(46)).also { it.gravity = Gravity.CENTER })
        }
        addView(badge, LinearLayout.LayoutParams(dp(96), dp(96)).also { it.gravity = Gravity.CENTER_HORIZONTAL; it.topMargin = dp(40); it.bottomMargin = dp(24) })
        if (!reduced) { badge.scaleX = 0.6f; badge.scaleY = 0.6f; badge.animate().scaleX(1f).scaleY(1f).setDuration(420L).setInterpolator(Motion.settle).start() }
        addView(tv("Ready to use", 28f, Theme.ink, true).apply { gravity = Gravity.CENTER })
        addView(tv("Move It is set up. Here is what you chose:", 15f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(0, dp(10), 0, dp(18)) })
        if (Build.VERSION.SDK_INT >= 33) addView(summary("Notifications", state(Manifest.permission.POST_NOTIFICATIONS, true) == St.GRANTED, "on", "off: transfers still work, no progress notification"))
        if (a.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)) addView(summary("Camera", state(Manifest.permission.CAMERA, true) == St.GRANTED, "on", "off: type the 6-digit code instead of scanning"))
        addView(tv("Change this any time in Settings > Permission setup.", 12.5f, Theme.grey).apply { gravity = Gravity.CENTER; setPadding(0, dp(10), 0, 0) })
    }

    private fun summary(name: String, on: Boolean, onText: String, offText: String): View = LinearLayout(a).apply {
        orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
        setPadding(dp(16), dp(12), dp(16), dp(12))
        background = a.box(Theme.card, Theme.R_CARD)
        addView(tv(name, 15f, Theme.ink, true), LinearLayout.LayoutParams(-2, -2))
        addView(tv(if (on) onText else offText, 13f, if (on) Theme.ok else Theme.grey).apply { gravity = Gravity.END }, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(12) })
        layoutParams = LinearLayout.LayoutParams(-1, -2).also { it.bottomMargin = dp(10) }
    }

    /** two devices with small file shapes travelling between them; a still picture when the phone has "remove animations" on */
    private class TransferArt(c: Context, private val still: Boolean) : View(c) {
        private val p = Paint(Paint.ANTI_ALIAS_FLAG)
        private val d = c.resources.displayMetrics.density
        private var t = 0.15f
        private var anim: ValueAnimator? = null
        init { importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO }

        override fun onAttachedToWindow() {
            super.onAttachedToWindow()
            if (still) return
            anim = ValueAnimator.ofFloat(0f, 1f).apply {
                duration = 2800L; repeatCount = ValueAnimator.INFINITE; interpolator = LinearInterpolator()
                addUpdateListener { t = it.animatedValue as Float; invalidate() }; start()
            }
        }

        override fun onDetachedFromWindow() { anim?.cancel(); anim = null; super.onDetachedFromWindow() }

        override fun onDraw(cv: Canvas) {
            val w = width.toFloat(); val h = height.toFloat(); val cy = h / 2f
            val devH = minOf(h * 0.72f, w * 0.34f)
            val phoneW = devH * 0.55f; val lapW = devH * 1.05f; val lapH = devH * 0.7f
            val phone = RectF(w * 0.08f, cy - devH / 2f, w * 0.08f + phoneW, cy + devH / 2f)
            val laptop = RectF(w * 0.92f - lapW, cy - lapH / 2f, w * 0.92f, cy + lapH / 2f)
            // track
            p.style = Paint.Style.STROKE; p.strokeWidth = 2f * d; p.color = Theme.line; p.pathEffect = DashPathEffect(floatArrayOf(6f * d, 7f * d), 0f)
            cv.drawLine(phone.right + 10f * d, cy, laptop.left - 10f * d, cy, p)
            p.pathEffect = null
            // devices
            for (r in listOf(phone, laptop)) {
                p.style = Paint.Style.FILL; p.color = Theme.card; cv.drawRoundRect(r, 14f * d, 14f * d, p)
                p.style = Paint.Style.STROKE; p.strokeWidth = 2.5f * d; p.color = Theme.acc; cv.drawRoundRect(r, 14f * d, 14f * d, p)
            }
            p.style = Paint.Style.FILL; p.color = Theme.acc
            cv.drawRoundRect(RectF(laptop.left - 8f * d, laptop.bottom + 5f * d, laptop.right + 8f * d, laptop.bottom + 9f * d), 2f * d, 2f * d, p)
            // files travelling from the phone to the laptop
            val x0 = phone.right + 16f * d; val x1 = laptop.left - 16f * d
            for (k in 0 until 3) {
                val f = (t + k / 3f) % 1f
                val x = x0 + (x1 - x0) * f
                val fade = minOf(f, 1f - f) * 5f
                p.color = Theme.acc; p.alpha = (255 * fade.coerceIn(0f, 1f)).toInt()
                cv.drawRoundRect(RectF(x - 7f * d, cy - 9f * d, x + 7f * d, cy + 9f * d), 3f * d, 3f * d, p)
            }
            p.alpha = 255
        }
    }
}
