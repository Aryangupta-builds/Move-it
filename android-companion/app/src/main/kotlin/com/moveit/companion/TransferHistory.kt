package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/** Real transfer records, kept on this phone only (last 50). Nothing is ever added by hand or faked. */
object TransferHistory {
    private const val KEY = "history"

    class Item(val time: Long, val status: String, val title: String, val device: String, val details: String, val dir: String)

    fun add(c: Context, status: String, title: String, device: String, details: String, dir: String = "Sent to PC") {
        try {
            val sp = c.getSharedPreferences("moveit", Context.MODE_PRIVATE)
            val old = JSONArray(sp.getString(KEY, "[]") ?: "[]")
            val out = JSONArray()
            out.put(JSONObject().put("t", System.currentTimeMillis()).put("s", status).put("title", title).put("dev", device).put("d", details).put("dir", dir))
            var i = 0
            while (i < old.length() && out.length() < 50) { out.put(old.get(i)); i++ }
            val ed = sp.edit().putString(KEY, out.toString())
            if (status == "Completed" || status == "Partial") ed.putBoolean("has_transferred", true)   // the home "More features" card becomes a small link after the first real transfer
            ed.apply()
        } catch (e: Exception) { }
    }

    fun list(c: Context): List<Item> {
        val res = ArrayList<Item>()
        try {
            val arr = JSONArray(c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getString(KEY, "[]") ?: "[]")
            for (i in 0 until arr.length()) {
                val o = arr.getJSONObject(i)
                res.add(Item(o.optLong("t"), o.optString("s"), o.optString("title"), o.optString("dev"), o.optString("d"), o.optString("dir", "Sent to PC")))
            }
        } catch (e: Exception) { }
        return res
    }

    fun clear(c: Context) {
        try { c.getSharedPreferences("moveit", Context.MODE_PRIVATE).edit().remove(KEY).apply() } catch (e: Exception) { }
    }
}
