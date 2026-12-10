package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/** Local Chat, a device the user has approved. Public information only (no private key, no secret). */
data class ChatDevice(
    val id: String, val name: String, val type: String, val platform: String, val publicKey: String,
    val approved: Boolean, val lastSeen: Long, val nickname: String = ""
)

/**
 * The approved devices, kept in this app's private storage. Nothing here can be used to impersonate anyone.
 * Phase 10A+: the list is sealed by ChatVault (AES-256-GCM, Android Keystore key), so a copied or edited value fails the check. A changed or damaged value is kept as "list.bad" and nobody is trusted
 * from it; if the key is locked the list is empty and nothing is written. A list of an earlier version is plain text until it is read once, then it is saved sealed.
 */
object ChatDevices {
    private const val FILE = "moveit_chat_devices"
    private const val KEY = "list"
    private val gate = Any()

    private fun load(c: Context): MutableList<ChatDevice> {
        val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(KEY, null) ?: return mutableListOf()
        return try {
            val lg = BooleanArray(1)
            val a = JSONArray(ChatVault.openFromText("devices", "list", raw, lg))
            val l = MutableList(a.length()) { i ->
                val o = a.getJSONObject(i)
                ChatDevice(o.getString("id"), o.getString("name"), o.optString("type", "device"), o.getString("platform"), o.getString("publicKey"),
                    o.optBoolean("approved", false), o.optLong("lastSeen", 0L), o.optString("nickname", ""))
            }
            if (lg[0]) { try { store(c, l) } catch (e: Exception) { } }   // plain text from an earlier version: saved again, sealed
            l
        } catch (e: ChatVaultLockedException) { mutableListOf()   // locked: nobody is trusted, nothing is written, the value stays as it is
        } catch (e: Exception) {
            c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY + ".bad", raw).commit()   // changed or damaged: kept, never used
            mutableListOf()
        }
    }

    private fun store(c: Context, list: List<ChatDevice>) {
        val a = JSONArray()
        for (d in list) a.put(JSONObject().put("id", d.id).put("name", d.name).put("type", d.type).put("platform", d.platform)
            .put("publicKey", d.publicKey).put("approved", d.approved).put("lastSeen", d.lastSeen).put("nickname", d.nickname))
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY, ChatVault.sealToText("devices", "list", a.toString())).commit()   // sealed. commit: the entry is on disk before the screen says "paired"
    }

    fun all(c: Context): List<ChatDevice> = synchronized(gate) { load(c).filter { it.approved }.sortedBy { (it.nickname.ifEmpty { it.name }).lowercase() } }
    fun get(c: Context, id: String): ChatDevice? = synchronized(gate) { load(c).firstOrNull { it.id == id } }

    fun save(c: Context, d: ChatDevice) {
        // the ID must really be the hash of the public key, so a stored entry cannot claim somebody else's ID
        require(ChatIdentity.idOf(ChatIdentity.unb64(d.publicKey)) == d.id) { "Device ID does not match its key." }
        synchronized(gate) { val l = load(c); l.removeAll { it.id == d.id }; l.add(d); store(c, l) }
    }

    fun remove(c: Context, id: String) { synchronized(gate) { val l = load(c); if (l.removeAll { it.id == id }) store(c, l) } }
}
