package com.moveit.companion

import android.content.Context
import java.security.MessageDigest

/**
 * Local Chat, safety numbers (Phase 4B). Same rule as the Windows app (ChatSafety.cs), so BOTH devices show the SAME number:
 * SHA-512("moveit-safety-v1" + the two public keys in sorted order), first 60 bytes -> 12 groups of 5 digits (5 bytes mod 100000 each).
 * Marking a device as compared is only a note on this phone: it stores the number that was compared, so a different key never counts as compared.
 * It does not make the connection stronger: connections are always checked against the key saved at pairing.
 */
object ChatSafety {
    private const val FILE = "moveit_chat_verified"

    private fun cmp(a: ByteArray, b: ByteArray): Int {
        val n = minOf(a.size, b.size)
        for (i in 0 until n) { val d = (a[i].toInt() and 0xFF) - (b[i].toInt() and 0xFF); if (d != 0) return d }
        return a.size - b.size
    }

    fun number(keyA: ByteArray, keyB: ByteArray): String {
        val (lo, hi) = if (cmp(keyA, keyB) <= 0) keyA to keyB else keyB to keyA
        val h = MessageDigest.getInstance("SHA-512").digest("moveit-safety-v1".toByteArray(Charsets.UTF_8) + lo + hi)
        return (0 until 12).joinToString(" ") { i ->
            var v = 0L
            for (j in 0 until 5) v = (v shl 8) or (h[i * 5 + j].toLong() and 0xFF)
            (v % 100000L).toString().padStart(5, '0')
        }
    }

    /** the rule against a fixed test: the same two keys and the same expected number are in ChatSafety.cs, so a difference between the two apps is caught here, not by a person. */
    fun selfTest(): Boolean = try {
        val a = ByteArray(91) { it.toByte() }
        val b = ByteArray(91) { ((it * 7 + 3) % 256).toByte() }
        number(a, b) == "67759 74044 55933 69802 06761 13745 73921 76323 73678 14695 47652 84333" && number(b, a) == number(a, b)
    } catch (e: Exception) { false }

    fun numberFor(d: ChatDevice): String = number(ChatIdentity.publicKey(), ChatIdentity.unb64(d.publicKey))

    // Phase 10A+: the note is sealed by ChatVault (Keystore key), so it cannot be added by editing app storage. A note of an earlier version (plain number) still counts and is saved sealed.
    fun isVerified(c: Context, d: ChatDevice): Boolean = try {
        val p = c.getSharedPreferences(FILE, Context.MODE_PRIVATE)
        val stored = p.getString(d.id, null)
        if (stored == null || !selfTest()) false else {
            val lg = BooleanArray(1)
            val n = ChatVault.openFromText("verified", d.id, stored, lg)
            val ok = n == numberFor(d)
            if (ok && lg[0]) { try { p.edit().putString(d.id, ChatVault.sealToText("verified", d.id, n)).apply() } catch (e: Exception) { } }
            ok
        }
    } catch (e: Exception) { false }   // locked, changed or damaged: nothing counts as compared

    fun setVerified(c: Context, d: ChatDevice, on: Boolean) {
        val e = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit()
        if (on) e.putString(d.id, ChatVault.sealToText("verified", d.id, numberFor(d))) else e.remove(d.id)
        e.apply()
    }

    /** called when a device is removed: its note goes with it */
    fun forget(c: Context, id: String) { c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().remove(id).apply() }

    /** the status lines of a device. Each sentence is only said when it is TRUE right now. */
    fun statusText(c: Context, d: ChatDevice): String =
        (if (ChatEngine.isOnline(d.id)) "Connection: encrypted, and this device proved the key saved at pairing." else "Connection: none right now (a message is only sent over an encrypted connection).") + "\n" +
        savedText(c) + "\n" +
        (if (isVerified(c, d)) "Verified: you compared the numbers." else "Not verified yet (Contact info > Verify this device).")

    fun savedText(c: Context): String {
        val t = if (ChatVault.available) "Saved messages are encrypted on this phone (the key stays in the Android Keystore)."
        else "Saved messages are LOCKED: the key of this phone could not be opened, so they are not shown and nothing new is saved."
        val bad = ChatVault.badFiles(c)
        return if (bad == 0) t else "$t $bad saved conversation file(s) could not be opened and were kept as .bad files (nothing was deleted)."
    }
}
