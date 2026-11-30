package com.moveit.companion

import android.content.Context
import android.content.res.Configuration

/** Light / dark colours. [init] reads the phone's system setting; every view reads these values when it draws. */
object Theme {
    @Volatile var dark = false
    fun systemDark(c: Context) = (c.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
    /** 0 = follow the phone, 1 = light, 2 = dark (Settings > Appearance) */
    fun pref(c: Context): Int = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getInt("theme", 0)
    fun want(c: Context): Boolean = when (pref(c)) { 1 -> false; 2 -> true; else -> systemDark(c) }
    fun init(c: Context) { dark = want(c) }
    val acc: Int get() = if (dark) 0xFF60A5FA.toInt() else 0xFF2563EB.toInt()
    val ink: Int get() = if (dark) 0xFFEAF0F9.toInt() else 0xFF0F1B2D.toInt()
    val grey: Int get() = if (dark) 0xFF9AA8BD.toInt() else 0xFF5F6F85.toInt()
    val line: Int get() = if (dark) 0xFF2A3A52.toInt() else 0xFFD5DEEA.toInt()
    val bg: Int get() = if (dark) 0xFF0B1220.toInt() else 0xFFF4F7FB.toInt()
    val card: Int get() = if (dark) 0xFF16213A.toInt() else 0xFFFFFFFF.toInt()
    val field: Int get() = if (dark) 0xFF1B2740.toInt() else 0xFFF3F6FB.toInt()
    val hint: Int get() = if (dark) 0xFF7F8EA6.toInt() else 0xFF8A97AB.toInt()
    val mute: Int get() = if (dark) 0xFF9AA8BD.toInt() else 0xFF6B7A90.toInt()
    val stepOff: Int get() = if (dark) 0xFF3A4A63.toInt() else 0xFFB4C0D0.toInt()
    val track: Int get() = if (dark) 0x33FFFFFF else 0x1F0F1B2D
}
