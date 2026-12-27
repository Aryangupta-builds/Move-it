package com.moveit.companion

import android.content.Context
import android.content.res.Configuration
import android.os.Build
import android.view.WindowManager

/** Light / dark colours (same palette as the PC app: App.xaml). [init] reads the phone's system setting; every view reads these values when it draws. */
object Theme {
    // Windows app tokens (App.xaml): card radius 24, big card 28, primary button 22, normal button 20, version chip 8
    const val R_CARD = 24
    const val R_BIG = 28
    const val R_PRIMARY = 22
    const val R_BTN = 20
    const val R_CHIP = 8
    const val VERSION = "2.0.0"
    @Volatile var dark = false
    @Volatile var oled = false
    @Volatile var glass = true
    fun systemDark(c: Context) = (c.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
    /** 0 = follow the phone, 1 = light, 2 = dark (Settings > Appearance) */
    fun pref(c: Context): Int = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getInt("theme", 0)
    fun want(c: Context): Boolean = when (pref(c)) { 1 -> false; 2 -> true; else -> systemDark(c) }
    fun init(c: Context) { dark = want(c); oled = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("oled", false)
        glass = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("glass", true)
        canBlur = glass && Build.VERSION.SDK_INT >= 31 && (c.getSystemService(Context.WINDOW_SERVICE) as WindowManager).isCrossWindowBlurEnabled }
    val acc: Int get() = if (dark) 0xFF3E91FF.toInt() else 0xFF1A73E8.toInt()
    val ink: Int get() = if (dark) 0xFFFFFFFF.toInt() else 0xFF1B1B1B.toInt()
    val grey: Int get() = if (dark) 0xFFAEB0B5.toInt() else 0xFF626466.toInt()
    // Liquid Glass ON: cards, fields and sheets are see-through (the Aurora and the blur show) and carry a rim (Glass.kt).
    // OFF: solid surfaces with a hairline. OLED keeps the screen behind them pure black in both cases.
    val line: Int get() = if (!dark) 0x1F000000 else if (oled) (if (glass) 0x24FFFFFF else 0xFF1F232B.toInt()) else 0x33FFFFFF
    val bg: Int get() = if (dark) (if (oled) 0xFF000000.toInt() else 0xFF101114.toInt()) else 0xFFF3F5F9.toInt()
    val card: Int get() = if (dark) {
        if (oled) (if (glass) 0x80121418.toInt() else 0xFF000000.toInt()) else if (glass) 0x8C2A2E37.toInt() else 0xFF1C1E23.toInt()
    } else if (glass) 0xB3FFFFFF.toInt() else 0xFFFFFFFF.toInt()
    /** the same surface, opaque: for shapes that must hide what is drawn under them */
    val solid: Int get() = if (dark) (if (oled) 0xFF000000.toInt() else 0xFF1C1E23.toInt()) else 0xFFFFFFFF.toInt()
    /** dialogs and bottom sheets: more see-through only when the phone really blurs behind them, else nearly opaque so text stays readable */
    val sheet: Int get() = if (dark) {
        if (oled) (if (!glass) 0xFF050507.toInt() else if (canBlur) 0x99121418.toInt() else 0xE6121418.toInt())
        else if (!glass) 0xFF22252C.toInt() else if (canBlur) 0xB822252C.toInt() else 0xF222252C.toInt()
    } else if (!glass) 0xFFFFFFFF.toInt() else if (canBlur) 0xC7FFFFFF.toInt() else 0xF5FFFFFF.toInt()
    @Volatile var canBlur = false
    /** blurs the app behind a dialog window (Android 12+) */
    fun blur(w: android.view.Window?) {
        if (w == null || !canBlur || Build.VERSION.SDK_INT < 31) return
        w.addFlags(WindowManager.LayoutParams.FLAG_BLUR_BEHIND)
        w.attributes = w.attributes.also { it.blurBehindRadius = (24 * w.context.resources.displayMetrics.density).toInt() }
        w.setDimAmount(0.35f)
    }
    val field: Int get() = if (dark) {
        if (oled) (if (glass) 0x66262930 else 0xFF0B0B0D.toInt()) else if (glass) 0x99383D49.toInt() else 0xFF2A2E37.toInt()
    } else if (glass) 0xB3E6EAF2.toInt() else 0xFFE6EAF2.toInt()
    val hint: Int get() = if (dark) 0xFF7C7F86.toInt() else 0xFF8C9097.toInt()
    val mute: Int get() = if (dark) 0xFF9A9CA3.toInt() else 0xFF6E7176.toInt()
    val stepOff: Int get() = if (dark) 0xFF3A3D44.toInt() else 0xFFC4C8D0.toInt()
    /** text colour on an accent-filled button (Windows: TextOnAccentFillColorPrimaryBrush) */
    val onAcc: Int get() = if (dark) 0xFF0B1220.toInt() else 0xFFFFFFFF.toInt()
    val ok: Int get() = 0xFF10B981.toInt()
    val warn: Int get() = 0xFFF59E0B.toInt()
    val err: Int get() = 0xFFEF4444.toInt()
    // tile colours (TileBlue, TileViolet, TileTeal, TilePink, TileGreen, TileAmber in App.xaml)
    val TILE_BLUE = 0xFF2F7BF5.toInt()
    val TILE_VIOLET = 0xFF8B5CF6.toInt()
    val TILE_TEAL = 0xFF14B8A6.toInt()
    val TILE_PINK = 0xFFEC4899.toInt()
    val TILE_GREEN = 0xFF16A34A.toInt()
    val TILE_AMBER = 0xFFF59E0B.toInt()
    val track: Int get() = if (dark) 0x33FFFFFF else 0x1F000000
}
