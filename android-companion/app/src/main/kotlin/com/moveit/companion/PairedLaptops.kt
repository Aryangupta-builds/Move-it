package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/** Sleeps the current (background) thread. Used by the scan and status loops in MainActivity. */
fun nap(ms: Long) { Thread.sleep(ms) }

/** Laptops this phone connected to before, kept on this phone only (last 10, newest first). */
object PairedLaptops {
    private const val KEY = "paired_laptops"

    class Entry(val name: String, val ip: String, val port: Int, val time: Long)

    fun list(c: Context): List<Entry> {
        val res = ArrayList<Entry>()
        try {
            val arr = JSONArray(c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getString(KEY, "[]") ?: "[]")
            for (i in 0 until arr.length()) {
                val o = arr.getJSONObject(i)
                res.add(Entry(o.optString("n"), o.optString("ip"), o.optInt("p", 50507), o.optLong("t")))
            }
        } catch (e: Exception) { }
        return res.sortedByDescending { it.time }
    }

    fun add(c: Context, name: String, ip: String, port: Int) {
        try {
            val keep = list(c).filter { it.name != name }
            val out = JSONArray()
            out.put(JSONObject().put("n", name).put("ip", ip).put("p", port).put("t", System.currentTimeMillis()))
            for (e in keep) {
                if (out.length() >= 10) break
                out.put(JSONObject().put("n", e.name).put("ip", e.ip).put("p", e.port).put("t", e.time))
            }
            c.getSharedPreferences("moveit", Context.MODE_PRIVATE).edit().putString(KEY, out.toString()).apply()
        } catch (e: Exception) { }
    }

    fun remove(c: Context, name: String) {
        try {
            val out = JSONArray()
            for (e in list(c)) if (e.name != name) out.put(JSONObject().put("n", e.name).put("ip", e.ip).put("p", e.port).put("t", e.time))
            c.getSharedPreferences("moveit", Context.MODE_PRIVATE).edit().putString(KEY, out.toString()).apply()
        } catch (e: Exception) { }
    }
}
