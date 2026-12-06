package com.moveit.companion

import android.content.Context
import org.json.JSONArray

/** Phones this phone was paired with in Phone to Phone (both people accepted the same 4-digit check code). Kept on this phone only, by the other phone's name, newest first, last 20. */
object PairedPhones {
    private const val KEY = "paired_phones"

    fun list(c: Context): List<String> {
        val res = ArrayList<String>()
        try {
            val arr = JSONArray(c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getString(KEY, "[]") ?: "[]")
            for (i in 0 until arr.length()) res.add(arr.getString(i))
        } catch (e: Exception) { }
        return res
    }

    fun has(c: Context, name: String): Boolean = list(c).contains(name)

    fun add(c: Context, name: String) {
        try {
            val keep = list(c).filter { it != name }.take(19)
            val arr = JSONArray(); arr.put(name); for (n in keep) arr.put(n)
            c.getSharedPreferences("moveit", Context.MODE_PRIVATE).edit().putString(KEY, arr.toString()).apply()
        } catch (e: Exception) { }
    }
}
