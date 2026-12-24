package com.moveit.companion

/**
 * Move It for Android is ONE build: the APK from github.com/Aryangupta-builds/Move-it/releases.
 * It has every migration feature (texts, call history, app list, all-files access, installing apps), so there is nothing to switch.
 */
object Distribution {
    /** the one-tap system dialog that asks to leave battery optimisation, so a long transfer is not stopped when the screen is off */
    fun batteryIntent(pkg: String): android.content.Intent =
        android.content.Intent(android.provider.Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, android.net.Uri.parse("package:$pkg"))
}
