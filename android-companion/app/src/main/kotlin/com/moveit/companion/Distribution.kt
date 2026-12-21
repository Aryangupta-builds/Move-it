package com.moveit.companion

/**
 * Which build of Move It this is.
 *  full  = the sideloaded APK: complete phone-to-phone / phone-to-PC migration (texts, call history, app list, all-files access, installing apps).
 *  store = the Google Play build: Play does not allow those permissions, so it moves files with Android's pickers only.
 * Every screen that needs a restricted permission checks [FULL] first, so the store build never asks for (or even mentions asking for) one.
 */
object Distribution {
    val FULL: Boolean get() = BuildConfig.FULL_MIGRATION

    /**
     * The screen that asks to leave battery optimisation (so a long transfer is not stopped when the screen is off).
     * full  = the one-tap system dialog (needs REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).
     * store = Google Play only allows that permission for apps whose core job needs it, so the store build opens the plain battery settings list (no permission).
     */
    fun batteryIntent(pkg: String): android.content.Intent =
        if (FULL) android.content.Intent(android.provider.Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, android.net.Uri.parse("package:$pkg"))
        else android.content.Intent(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)

    /** one explanation, used everywhere a full-build feature is tapped in the store build */
    fun storeNote(feature: String) =
        "$feature needs the full version of Move It. The Google Play version only moves the files you choose with Android's file chooser, " +
        "because Google Play does not allow apps to read text messages, call history or the app list, or to open all files.\n\n" +
        "To move a whole phone, install the full version (the APK from github.com/Aryangupta-builds/Move-it/releases) on both phones."
}
