package com.moveit.companion

import android.content.Context
import org.json.JSONObject
import java.io.File
import java.security.GeneralSecurityException
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

enum class GroupOpen { OK, NO_KEY, BAD }

/** what the screen may say about the group key. [ready] is true only when this device really holds the current key. */
data class GroupKeyStatus(val ready: Boolean, val epoch: Int, val confirmed: Int, val others: Int, val text: String)

/**
 * Local Chat, GROUP KEYS (Phase 4, last task). Same design as the Windows app (ChatGroupKeys.cs). Only standard, reviewed building blocks; nothing is invented here:
 *   group key      32 random bytes (SecureRandom), one per KEY VERSION ("epoch"). Made by the OWNER's device, never derived from anything guessable.
 *   hand-out       the owner sends the key to each member over that member's own encrypted, authenticated connection (ChatCrypto.kt: new keys per connection, both
 *                  devices proved their identity). The key is never put in a QR code, link or group update.
 *   message key    HKDF-SHA256(group key, info = group ID + key version + SENDER ID): every sender has its own key per key version. Android has no HKDF class:
 *                  it is the RFC 5869 recipe on top of the platform's HMAC-SHA256 (one block is enough for 32 bytes); the result equals the Windows HKDF.
 *   encryption     AES-256-GCM. A fresh random 96-bit nonce per message (with one key per sender and version this is far below the limit NIST SP 800-38D sets for random
 *                  nonces). The group, sender, message ID, key version, time and sequence number are authenticated (AAD).
 *   signature      the sender signs the CIPHERTEXT with its device key (ChatEngine.gBytes): the owner, which forwards messages, cannot change or invent one.
 *   storage        keys are kept ONLY in app-private files chat_groupkeys/<group id>.json, sealed by ChatVault (Android Keystore key, AES-GCM). Never in plain text.
 * A new key version is made when a device is ADDED (it gets only the keys from its joining version on, so it cannot read older messages), REMOVED, or the owner ROTATES.
 * A removed device never receives the new key. A device that was offline gets the key when it connects. Old keys stay (at most 16 versions) so that late or resent
 * messages of that version can still be read by the devices that were members then.
 * What this does NOT do: a removed device keeps everything it already received and every old key it held; the OWNER's device passes the messages on and, being a member,
 * can read them; there is no per-message forward secrecy inside a key version (the connections have it); a device that is hacked while it is a member can read what that
 * member could read. If the key store is locked, group messages are neither sent nor read.
 */
object ChatGroupKeys {
    const val MAX_EPOCHS = 16
    const val KEYS_PER_SEND = 4
    private val gate = Any()

    private class Ring(
        val keys: MutableMap<Int, String> = HashMap(),       // key version -> 32-byte key (base64url)
        val since: MutableMap<String, Int> = HashMap(),      // owner only: member ID -> first key version it may get
        val have: MutableMap<String, Int> = HashMap()        // owner only: member ID -> highest key version it confirmed
    )

    private fun file(c: Context, gid: String): File {
        val safe = gid.filter { (it in 'a'..'z') || (it in 'A'..'Z') || (it in '0'..'9') || it == '-' || it == '_' }   // an ID can never point outside the folder
        require(safe.isNotEmpty() && safe.length <= 64) { "Not a valid group ID." }
        return File(File(c.filesDir, "chat_groupkeys").also { it.mkdirs() }, "$safe.json")
    }

    /** (the ring, locked). locked = the Keystore key cannot be opened: nothing is read and nothing may be written. */
    private fun load(c: Context, gid: String): Pair<Ring, Boolean> {
        val f = file(c, gid)
        return try {
            val legacy = BooleanArray(1)
            val json = ChatVault.readText(f, "gkeys", f.name.removeSuffix(".json"), legacy) ?: return Pair(Ring(), false)
            if (legacy[0]) throw GeneralSecurityException("keys must be sealed")   // a key file that is not sealed is never trusted
            val o = JSONObject(json)
            val r = Ring()
            o.optJSONObject("keys")?.let { j -> for (k in j.keys()) { val e = k.toIntOrNull() ?: continue; if (e > 0) r.keys[e] = j.getString(k) } }
            o.optJSONObject("since")?.let { j -> for (k in j.keys()) r.since[k] = j.getInt(k) }
            o.optJSONObject("have")?.let { j -> for (k in j.keys()) r.have[k] = j.getInt(k) }
            Pair(r, false)
        } catch (e: ChatVaultLockedException) {
            Pair(Ring(), true)
        } catch (e: Exception) {
            try { f.renameTo(File(f.path + ".bad")) } catch (x: Exception) { }   // damaged or changed: kept, never deleted, never used
            Pair(Ring(), false)
        }
    }

    private fun save(c: Context, gid: String, r: Ring): Boolean = try {
        val f = file(c, gid)
        val keys = JSONObject(); for ((e, k) in r.keys) keys.put(e.toString(), k)
        val since = JSONObject(); for ((m, v) in r.since) since.put(m, v)
        val have = JSONObject(); for ((m, v) in r.have) have.put(m, v)
        val o = JSONObject().put("keys", keys).put("since", since).put("have", have)
        ChatVault.writeText(f, "gkeys", f.name.removeSuffix(".json"), o.toString())
        true
    } catch (e: Exception) { false }

    private fun latestOf(r: Ring): Int = r.keys.keys.maxOrNull() ?: 0

    private fun get(r: Ring, epoch: Int): ByteArray? {
        val s = r.keys[epoch] ?: return null
        return try { ChatIdentity.unb64(s).takeIf { it.size == 32 } } catch (e: Exception) { null }
    }

    private fun trim(r: Ring) {
        val all = r.keys.keys.sorted()
        for (e in all.take(maxOf(0, all.size - MAX_EPOCHS))) r.keys.remove(e)
    }

    private fun newKey(r: Ring, epoch: Int): Boolean {
        if (get(r, epoch) != null) return false
        r.keys[epoch] = ChatIdentity.b64(ByteArray(32).also { SecureRandom().nextBytes(it) })
        return true
    }

    // ---- owner

    /**
     * owner: makes sure there is a key for the group's current key version and records who joined or left since [before]. Returns false when the key store is locked
     * or could not be written: the caller must then NOT go on (a removal without a new key would leave the removed device able to read).
     */
    fun ownerSync(c: Context, after: ChatGroup, before: ChatGroup?): Boolean = synchronized(gate) {
        val (r, locked) = load(c, after.id)
        if (locked) return@synchronized false
        var changed = newKey(r, after.epoch)
        if (before != null)
            for (m in after.members) if (before.members.none { it.id == m.id }) { r.since[m.id] = after.epoch; r.have.remove(m.id); changed = true }   // a new device: only keys from NOW on
        for (k in r.since.keys.filter { k -> after.members.none { it.id == k } }) { r.since.remove(k); changed = true }   // a removed device is forgotten
        for (k in r.have.keys.filter { k -> after.members.none { it.id == k } }) { r.have.remove(k); changed = true }
        if (!changed) return@synchronized true
        trim(r)
        save(c, after.id, r)
    }

    /** owner: the keys [peer] still has to get, oldest first (at most KEYS_PER_SEND). The caller wipes the arrays after use. */
    fun pending(c: Context, g: ChatGroup, peer: String): List<Pair<Int, ByteArray>> {
        if (g.ownerId != ChatIdentity.deviceId() || peer == g.ownerId || GroupRules.find(g, peer) == null) return emptyList()
        synchronized(gate) {
            val (r, locked) = load(c, g.id)
            if (locked) return emptyList()
            val since = r.since[peer] ?: 1
            val have = r.have[peer] ?: 0
            val res = ArrayList<Pair<Int, ByteArray>>()
            for (e in r.keys.keys.filter { it >= since && it > have && it <= g.epoch }.sorted().takeLast(KEYS_PER_SEND)) get(r, e)?.let { res.add(Pair(e, it)) }
            return res
        }
    }

    /** owner: [peer] confirmed that it stored the key of version [epoch] */
    fun confirmed(c: Context, gid: String, peer: String, epoch: Int) {
        synchronized(gate) {
            val (r, locked) = load(c, gid)
            if (locked || get(r, epoch) == null) return
            if ((r.have[peer] ?: 0) >= epoch) return
            r.have[peer] = epoch
            save(c, gid, r)
        }
    }

    /** owner: devices that still have to get a key (makes sure the current key exists first) */
    fun pendingPeers(c: Context): Set<String> {
        val res = HashSet<String>()
        try {
            val me = ChatIdentity.deviceId()
            for (g in ChatGroups.all(c).filter { it.ownerId == me }) {
                if (!ChatGroups.intact(c, g) || !ownerSync(c, g, null)) continue
                for (m in g.members) if (m.id != me) {
                    val p = pending(c, g, m.id)
                    if (p.isNotEmpty()) res.add(m.id)
                    p.forEach { it.second.fill(0) }
                }
            }
        } catch (e: Exception) { }
        return res
    }

    // ---- member

    /**
     * a key from the owner (the caller checked that it came on the owner's authenticated connection). A key for a version this device already has is replaced: only the
     * owner can send one, and it is the owner who decides which key is the right one (it may have lost its own key store).
     */
    fun accept(c: Context, gid: String, epoch: Int, key: ByteArray): Boolean {
        if (key.size != 32 || epoch < 1) return false
        synchronized(gate) {
            val (r, locked) = load(c, gid)
            if (locked) return false
            r.keys[epoch] = ChatIdentity.b64(key)
            trim(r)
            return save(c, gid, r)
        }
    }

    /** this device leaves the group, or the group is deleted here: its keys go too */
    fun delete(c: Context, gid: String) {
        try { synchronized(gate) { val f = file(c, gid); if (f.exists()) f.delete() } } catch (e: Exception) { }
    }

    // ---- messages

    private fun hmac(key: ByteArray, data: ByteArray): ByteArray {
        val m = Mac.getInstance("HmacSHA256"); m.init(SecretKeySpec(key, "HmacSHA256")); return m.doFinal(data)
    }

    // HKDF-SHA256 with no salt (RFC 5869: a string of 32 zero bytes), one output block of 32 bytes: the same value the Windows HKDF.DeriveKey gives
    private fun msgKey(groupKey: ByteArray, gid: String, epoch: Int, sender: String): ByteArray {
        val prk = hmac(ByteArray(32), groupKey)
        val info = "moveit-gmsg-key-v2\n$gid\n$epoch\n$sender".toByteArray(Charsets.UTF_8)
        val okm = hmac(prk, info + byteArrayOf(1))
        prk.fill(0)
        return okm
    }

    private fun aad(gid: String, epoch: Int, from: String, id: String, ts: Long, seq: Long) =
        "moveit-gmsg-aad-v2\n$gid\n$epoch\n$from\n$id\n$ts\n$seq".toByteArray(Charsets.UTF_8)

    /** [error] = null: [ct] holds the encrypted text and [epoch] the key version used. Otherwise a readable reason (nothing is sent then). */
    class Encrypted(val epoch: Int, val ct: String, val error: String?)

    /**
     * The owner uses the group's current key version; any other device must hold the current key already (otherwise it would write with a key that a removed device may still have).
     */
    fun encrypt(c: Context, g: ChatGroup, from: String, id: String, ts: Long, seq: Long, text: String): Encrypted {
        if (!selfTest()) return Encrypted(0, "", "The check of the group encryption failed on this phone, so group messages are switched off. Nothing was sent. Please report this.")
        var epoch: Int
        var gk: ByteArray?
        synchronized(gate) {
            val (r, locked) = load(c, g.id)
            if (locked) return Encrypted(0, "", "The key of this phone could not be opened, so the group key cannot be read. Nothing was sent.")
            if (g.ownerId == ChatIdentity.deviceId()) {
                if (newKey(r, g.epoch)) { trim(r); if (!save(c, g.id, r)) return Encrypted(0, "", "The group key could not be saved. Nothing was sent.") }
                epoch = g.epoch
            } else {
                val latest = latestOf(r)
                if (latest < g.epoch) return Encrypted(0, "", "This phone does not have the current group key yet. The owner's device sends it when the two are connected, then you can send.")
                epoch = latest
            }
            gk = get(r, epoch)
        }
        val groupKey = gk ?: return Encrypted(0, "", "The group key is not available. Nothing was sent.")
        try {
            return Encrypted(epoch, seal(groupKey, g.id, epoch, from, id, ts, seq, text, ByteArray(12).also { SecureRandom().nextBytes(it) }), null)
        } finally { groupKey.fill(0) }
    }

    private fun seal(gk: ByteArray, gid: String, epoch: Int, from: String, id: String, ts: Long, seq: Long, text: String, nonce: ByteArray): String {
        val key = msgKey(gk, gid, epoch, from)
        try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
            cipher.updateAAD(aad(gid, epoch, from, id, ts, seq))
            val ct = cipher.doFinal(text.toByteArray(Charsets.UTF_8))   // ciphertext followed by the 16-byte tag, like the Windows side
            return ChatIdentity.b64(nonce + ct)
        } finally { key.fill(0) }
    }

    /**
     * OK = decrypted and authentic. NO_KEY = this device does not hold that key version (yet): the message is not acknowledged, so it is sent again later.
     * BAD = the data was changed or is not valid: dropped.
     */
    fun open(c: Context, gid: String, epoch: Int, from: String, id: String, ts: Long, seq: Long, ct: String): Pair<GroupOpen, String> {
        if (!selfTest()) return Pair(GroupOpen.NO_KEY, "")
        var gk: ByteArray?
        synchronized(gate) {
            val (r, locked) = load(c, gid)
            if (locked) return Pair(GroupOpen.NO_KEY, "")
            gk = get(r, epoch)
        }
        val groupKey = gk ?: return Pair(GroupOpen.NO_KEY, "")
        try { return openWith(groupKey, gid, epoch, from, id, ts, seq, ct) } finally { groupKey.fill(0) }
    }

    private fun openWith(gk: ByteArray, gid: String, epoch: Int, from: String, id: String, ts: Long, seq: Long, ct: String): Pair<GroupOpen, String> {
        var key: ByteArray? = null
        try {
            val all = try { ChatIdentity.unb64(ct) } catch (e: IllegalArgumentException) { return Pair(GroupOpen.BAD, "") }
            if (all.size < 12 + 16 + 1) return Pair(GroupOpen.BAD, "")
            key = msgKey(gk, gid, epoch, from)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, all.copyOfRange(0, 12)))
            cipher.updateAAD(aad(gid, epoch, from, id, ts, seq))
            val plain = cipher.doFinal(all, 12, all.size - 12)   // throws unless authentic
            val text = String(plain, Charsets.UTF_8)
            plain.fill(0)
            return Pair(GroupOpen.OK, text)
        } catch (e: GeneralSecurityException) {
            return Pair(GroupOpen.BAD, "")
        } finally { key?.fill(0) }
    }

    // A fixed test, computed independently of this code with a reviewed library (HKDF-SHA256 + AES-256-GCM) and the SAME on Windows. If the encryption of this phone
    // does not give exactly this result, or a changed message is not refused, group messages are switched off and the screen says so: it never claims encryption that was not checked.
    private const val TEST_VECTOR = "oKGio6Slpqeoqaqrh_AlP2UfRX899GToMwp9Y_9TExqM64eCDD1DhjfDQIWYY5yFAez5fxG5EC-9"
    private var selfTestResult: Boolean? = null

    fun selfTest(): Boolean = synchronized(gate) {
        selfTestResult?.let { return@synchronized it }
        val ok = try {
            val gk = ByteArray(32) { it.toByte() }
            val nonce = ByteArray(12) { (0xA0 + it).toByte() }
            val text = "Hello \u0928\u092e\u0938\u094d\u0924\u0947 \uD83D\uDE00"
            val ct = seal(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 5L, text, nonce)
            ct == TEST_VECTOR &&
                openWith(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 5L, ct) == Pair(GroupOpen.OK, text) &&
                openWith(gk, "G1", 3, "dev-A", "msg1", 1700000000000L, 6L, ct).first == GroupOpen.BAD &&     // another sequence number: refused
                openWith(gk, "G1", 3, "dev-B", "msg1", 1700000000000L, 5L, ct).first == GroupOpen.BAD        // another sender: refused
        } catch (e: Exception) { false }
        selfTestResult = ok
        ok
    }

    // ---- what the screen says. A sentence is only said when it is true right now.

    fun status(c: Context, g: ChatGroup): GroupKeyStatus {
        val me = ChatIdentity.deviceId()
        if (!selfTest()) return GroupKeyStatus(false, g.epoch, 0, 0, "The check of the group encryption failed on this phone, so group messages are switched off. Please report this.")
        synchronized(gate) {
            val (r, locked) = load(c, g.id)
            if (locked) return GroupKeyStatus(false, g.epoch, 0, 0, "Group messages cannot be sent or read: the key of this phone could not be opened.")
            if (g.ownerId == me) {
                val others = g.members.filter { it.id != me }.map { it.id }
                if (get(r, g.epoch) == null) return GroupKeyStatus(false, g.epoch, 0, others.size, "There is no group key yet. It is made when you send the first message in this group.")
                val conf = others.count { (r.have[it] ?: 0) >= g.epoch }
                val t = "Group messages are encrypted with a group key (key version ${g.epoch}) that only the devices of this group hold. " +
                    (if (others.isEmpty()) "No other device is in this group yet." else "$conf of ${others.size} other devices confirmed the current key; the rest get it when they connect, and messages wait for them.")
                return GroupKeyStatus(true, g.epoch, conf, others.size, t)
            }
            val latest = latestOf(r)
            if (latest >= g.epoch) return GroupKeyStatus(true, latest, 0, 0, "Group messages are encrypted with the group key (key version $latest) that the owner's device gave this phone.")
            return GroupKeyStatus(false, g.epoch, 0, 0, "This phone does not have the current group key yet, so it cannot send or read new group messages. The owner's device sends it when the two are connected.")
        }
    }
}
