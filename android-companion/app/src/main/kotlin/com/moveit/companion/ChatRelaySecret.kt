package com.moveit.companion

import android.content.Context
import org.json.JSONObject
import java.security.MessageDigest
import java.security.SecureRandom

/**
 * Local Chat, secret relay room (same rules as ChatRelaySecret.cs). The device with the SMALLER ID makes a random secret and sends it over the encrypted chat
 * connection ("rkey"); the other one stores it and answers "rkok". The secret becomes part of the relay room, so knowing the two device IDs is no longer enough.
 */
internal object ChatRelaySecret {
    private const val FILE = "moveit_chat_rooms"
    private val gate = Any()

    private fun load(c: Context): JSONObject {
        val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString("rooms", null) ?: return JSONObject()
        return JSONObject(ChatVault.openFromText("remote", "rooms", raw, BooleanArray(1)))
    }

    private fun store(c: Context, o: JSONObject) {
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString("rooms", ChatVault.sealToText("remote", "rooms", o.toString())).commit()
    }

    private fun leads(peer: String) = ChatIdentity.deviceId() < peer
    private fun proof(k: String) = MessageDigest.getInstance("SHA-256").digest("moveit-room-key\n$k".toByteArray(Charsets.UTF_8)).joinToString("") { "%02X".format(it) }

    /** the secret to put into the room, or "" while the two devices do not both have one */
    fun get(c: Context, peer: String): String = synchronized(gate) {
        try { load(c).optJSONObject(peer)?.let { if (it.optBoolean("ok")) it.optString("k") else "" } ?: "" } catch (e: Exception) { "" }
    }

    /** the key to send on a new connection (only the device with the smaller ID sends one), or null */
    fun toSend(c: Context, peer: String): String? = synchronized(gate) {
        if (!leads(peer)) return@synchronized null
        try {
            val d = load(c)
            d.optJSONObject(peer)?.let { return@synchronized it.getString("k") }
            val k = ByteArray(32).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02X".format(it) }
            d.put(peer, JSONObject().put("k", k).put("ok", false)); store(c, d)
            k
        } catch (e: Exception) { null }
    }

    /** a key from the device that leads: (proof to answer with, the room is a new one now), or null when refused */
    fun accept(c: Context, peer: String, k: String): Pair<String, Boolean>? = synchronized(gate) {
        if (leads(peer) || !k.matches(Regex("[0-9A-Fa-f]{64}"))) return@synchronized null
        try {
            val d = load(c)
            val changed = d.optJSONObject(peer)?.optString("k") != k
            if (changed) { d.put(peer, JSONObject().put("k", k).put("ok", true)); store(c, d) }
            Pair(proof(k), changed)
        } catch (e: Exception) { null }
    }

    /** the other device stored our key. true = the room is a new one now. */
    fun confirm(c: Context, peer: String, h: String): Boolean = synchronized(gate) {
        if (!leads(peer)) return@synchronized false
        try {
            val d = load(c)
            val r = d.optJSONObject(peer)
            if (r == null || r.optBoolean("ok") || h != proof(r.getString("k"))) false
            else { r.put("ok", true); store(c, d); true }
        } catch (e: Exception) { false }
    }

    fun forget(c: Context, peer: String) {
        synchronized(gate) { try { val d = load(c); if (d.has(peer)) { d.remove(peer); store(c, d) } } catch (e: Exception) { } }
    }
}
