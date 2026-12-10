package com.moveit.companion

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.io.File
import java.security.GeneralSecurityException
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** The Keystore key could not be opened. Nothing is replaced and nothing is written, so no saved message is lost. */
class ChatVaultLockedException : Exception("Saved messages are locked: the key of this phone could not be opened. Nothing was changed.")

/**
 * Local Chat, protection of SAVED messages (Phase 4B). Same idea as the Windows app (ChatVault.cs); only platform building blocks, nothing is invented here:
 *   key         AES-256, made and kept by the Android Keystore (hardware backed where the phone has it). It can encrypt and decrypt but can never be read out, and it is never in a file.
 *   encryption  AES-256-GCM, a new random 96-bit IV from the Keystore for every write; the file context (kind + id) is authenticated, so a file copied over another
 *               conversation's file fails the check instead of showing wrong messages
 *   file format "MIV1" + IV (12) + ciphertext + tag (16)
 * An existing key is only ever opened; a new one is made only when there is none. If it cannot be opened (for example the phone's lock settings were reset) the messages stay locked and
 * unchanged: writing is refused. The app has allowBackup=false, so the files are not copied to a cloud backup without their key.
 * Not protected: somebody who unlocks this phone and opens Move It, messages while they are shown on the screen, and plain-text files that earlier versions left in free storage or in *.bad files.
 */
object ChatVault {
    private const val ALIAS = "moveit.chat.vault.v1"
    private val MAGIC = byteArrayOf('M'.code.toByte(), 'I'.code.toByte(), 'V'.code.toByte(), '1'.code.toByte())
    private val gate = Any()

    @Volatile private var cachedKey: SecretKey? = null   // only the Keystore HANDLE (no key material is in this app): the device and group lists are opened often (Phase 10A+)

    private fun key(): SecretKey = synchronized(gate) {
        val hit = cachedKey
        if (hit != null) return@synchronized hit
        try {
            val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
            if (!ks.containsAlias(ALIAS)) {
                val g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
                g.init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .build())
                g.generateKey()
            }
            (ks.getKey(ALIAS, null) as? SecretKey ?: throw ChatVaultLockedException()).also { cachedKey = it }
        } catch (e: ChatVaultLockedException) { throw e
        } catch (e: Exception) { throw ChatVaultLockedException() }
    }

    private fun aad(kind: String, id: String) = "moveit-vault-file-v1|$kind|$id".toByteArray(Charsets.UTF_8)

    fun isSealed(d: ByteArray) = d.size >= 4 + 12 + 16 && d[0] == MAGIC[0] && d[1] == MAGIC[1] && d[2] == MAGIC[2] && d[3] == MAGIC[3]

    fun seal(kind: String, id: String, plain: ByteArray): ByteArray {
        val k = key()
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, k)   // the Keystore makes the IV: it can never be repeated by this code
        c.updateAAD(aad(kind, id))
        val ct = c.doFinal(plain)
        val iv = c.iv
        check(iv.size == 12)
        return MAGIC + iv + ct
    }

    /** like [seal], but writes MIV1 + IV + ciphertext straight into [f]: for a large picture this saves one more full copy in memory (Phase 8F) */
    fun sealTo(f: File, kind: String, id: String, plain: ByteArray) {
        val k = key()
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, k)
        c.updateAAD(aad(kind, id))
        val ct = c.doFinal(plain)
        val iv = c.iv
        check(iv.size == 12)
        f.outputStream().use { o -> o.write(MAGIC); o.write(iv); o.write(ct); o.flush() }
    }

    /** throws GeneralSecurityException when the file was changed, damaged or belongs to another conversation */
    fun open(kind: String, id: String, data: ByteArray): ByteArray {
        if (!isSealed(data)) throw GeneralSecurityException("not a sealed file")
        val k = key()
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, k, GCMParameterSpec(128, data.copyOfRange(4, 16)))
        c.updateAAD(aad(kind, id))
        return c.doFinal(data, 16, data.size - 16)
    }

    /** the JSON text of a saved conversation, or null when there is no file. [legacy] is true when it was still plain text from an earlier version (the caller saves it sealed). */
    fun readText(f: File, kind: String, id: String, legacy: BooleanArray): String? {
        legacy[0] = false
        if (!f.exists()) return null
        val raw = f.readBytes()
        if (isSealed(raw)) return String(open(kind, id, raw), Charsets.UTF_8)
        legacy[0] = true
        return String(raw, Charsets.UTF_8)
    }

    /**
     * writes sealed, through a temporary file (a crash cannot leave half a file). A plain-text file of an earlier version is overwritten with zeros right before it is
     * replaced, so its text does not stay behind (best effort: flash storage may keep old copies that it moved by itself).
     */
    fun writeText(f: File, kind: String, id: String, json: String) {
        val sealed = seal(kind, id, json.toByteArray(Charsets.UTF_8))
        val tmp = File(f.path + ".tmp")
        tmp.writeBytes(sealed)   // the sealed copy is complete BEFORE anything old is touched
        wipeIfPlain(f)
        if (!tmp.renameTo(f)) { f.delete(); if (!tmp.renameTo(f)) throw java.io.IOException("could not save") }   // the new file stays safe in [tmp] if this fails
    }

    private fun wipeIfPlain(f: File) {
        try {
            if (!f.exists()) return
            val head = ByteArray(4)
            val n = f.inputStream().use { it.read(head) }
            if (n == 4 && head.contentEquals(MAGIC)) return   // already sealed
            java.io.RandomAccessFile(f, "rws").use { w ->
                val zeros = ByteArray(65536); var left = w.length(); w.seek(0)
                while (left > 0) { val k = minOf(left, zeros.size.toLong()).toInt(); w.write(zeros, 0, k); left -= k }
            }
        } catch (e: Exception) { }   // best effort: failing to wipe must never block saving
    }

    // ---- Phase 10A+: small records kept in SharedPreferences (device list, group list, remote addresses, "compared" notes) are sealed the same way ----
    private const val PREF_TAG = "s1:"

    /** [plain] sealed, as text that can be stored in SharedPreferences: "s1:" + Base64 of MIV1 + IV + ciphertext. Throws [ChatVaultLockedException] when the key cannot be opened (nothing is then written). */
    fun sealToText(kind: String, id: String, plain: String): String =
        PREF_TAG + android.util.Base64.encodeToString(seal(kind, id, plain.toByteArray(Charsets.UTF_8)), android.util.Base64.NO_WRAP)

    /**
     * the text of a stored value. [legacy][0] is true when it was still plain text from an earlier version (the caller saves it sealed).
     * Throws [ChatVaultLockedException] when the key cannot be opened, and GeneralSecurityException / IllegalArgumentException when the value was changed, damaged or belongs to another record.
     */
    fun openFromText(kind: String, id: String, stored: String, legacy: BooleanArray): String {
        legacy[0] = !stored.startsWith(PREF_TAG)
        if (legacy[0]) return stored
        val raw = android.util.Base64.decode(stored.substring(PREF_TAG.length), android.util.Base64.NO_WRAP)
        return String(open(kind, id, raw), Charsets.UTF_8)
    }

    /** conversation files that could not be opened (damaged, changed, or their key is gone) and were kept as *.bad. Never deleted: the person is told. */
    fun badFiles(c: android.content.Context): Int = try {
        listOf("chat_history", "chat_groups", "chat_groupkeys").sumOf { d -> File(c.filesDir, d).listFiles { x -> x.name.endsWith(".bad") }?.size ?: 0 }
    } catch (e: Exception) { 0 }

    /**
     * leftovers of an interrupted save (*.tmp) older than one hour are removed (Phase 10B). A leftover is only removed when the real file next to it exists and is sealed, so a
     * temporary file that still holds the only new copy is never deleted. .bad files and real data are never touched.
     */
    fun cleanTemp(c: android.content.Context) {
        try {
            val limit = System.currentTimeMillis() - 3_600_000L
            for (d in listOf("chat_history", "chat_groups", "chat_groupkeys")) {
                File(c.filesDir, d).listFiles { x -> x.name.endsWith(".tmp") }?.forEach { tmp ->
                    try {
                        if (tmp.lastModified() >= limit) return@forEach
                        val target = File(tmp.path.removeSuffix(".tmp"))
                        if (!target.exists()) return@forEach
                        val head = ByteArray(4)
                        val n = target.inputStream().use { it.read(head) }
                        if (n == 4 && head.contentEquals(MAGIC)) tmp.delete()
                    } catch (e: Exception) { }
                }
            }
        } catch (e: Exception) { }
    }

    /** true when the key can be opened (or made) right now */
    val available: Boolean get() = try { key(); true } catch (e: Exception) { false }
}
