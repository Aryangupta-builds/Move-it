package com.moveit.companion

import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * MIP4 secure channel (used by P2p.kt, and by PhoneSend.cs on the laptop which has the same code).
 * 1. Both sides send one frame {pub: base64 X.509 public key, P-256}.   2. ECDH gives a shared secret, a fresh key pair is made for every connection.
 * 3. Keys: SHA-256(label + secret + senderPub + receiverPub) for "MOVEIT-MIP4 s2r", "r2s" and "code".
 * 4. After that every byte is inside AES-256-GCM records: int length (big-endian) + ciphertext + 16 byte tag. Nonce = 4 zero bytes + 8 byte record counter (one key per direction).
 * 5. The 4-digit check code = first 4 bytes of the "code" hash (big-endian, unsigned) % 9000 + 1000. Both screens show it: if a third device sits in the middle, the codes differ.
 */
object P2pCrypto {
    const val RECORD = 16384

    class Keys(val send: ByteArray, val recv: ByteArray, val code: String)

    fun newPair(): KeyPair {
        val g = KeyPairGenerator.getInstance("EC")
        g.initialize(ECGenParameterSpec("secp256r1"))
        return g.generateKeyPair()
    }

    fun derive(mine: KeyPair, theirPub: ByteArray, iAmSender: Boolean): Keys {
        val pub = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(theirPub))
        val ka = KeyAgreement.getInstance("ECDH")
        ka.init(mine.private); ka.doPhase(pub, true)
        val secret = ka.generateSecret()
        val mineEnc = mine.public.encoded
        val senderPub = if (iAmSender) mineEnc else theirPub
        val receiverPub = if (iAmSender) theirPub else mineEnc
        fun h(label: String): ByteArray {
            val d = MessageDigest.getInstance("SHA-256")
            d.update(label.toByteArray(Charsets.UTF_8)); d.update(secret); d.update(senderPub); d.update(receiverPub)
            return d.digest()
        }
        val s2r = h("MOVEIT-MIP4 s2r"); val r2s = h("MOVEIT-MIP4 r2s"); val sas = h("MOVEIT-MIP4 code")
        val n = ((sas[0].toLong() and 0xFF) shl 24) or ((sas[1].toLong() and 0xFF) shl 16) or ((sas[2].toLong() and 0xFF) shl 8) or (sas[3].toLong() and 0xFF)
        val code = (n % 9000 + 1000).toString()
        return if (iAmSender) Keys(s2r, r2s, code) else Keys(r2s, s2r, code)
    }

    private fun nonce(counter: Long): ByteArray {
        val n = ByteArray(12)
        for (i in 0 until 8) n[11 - i] = (counter ushr (8 * i)).toByte()
        return n
    }
}

/**
 * everything written is cut into encrypted records; [flush] sends the part record that is waiting.
 * The bytes are exactly the same as before, but the arrays for the record, the nonce and the length are made once per stream (before: three new arrays for every 16 KB record).
 */
class SecureOut(private val out: OutputStream, key: ByteArray) : OutputStream() {
    private val k = SecretKeySpec(key, "AES")
    private val buf = ByteArray(P2pCrypto.RECORD)
    private val rec = ByteArray(4 + P2pCrypto.RECORD + 16)   // one finished record: length + ciphertext + tag
    private val nonce = ByteArray(12)
    private var n = 0
    private var counter = 0L
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")

    override fun write(b: Int) { if (n == buf.size) seal(); buf[n++] = b.toByte() }

    override fun write(b: ByteArray, off: Int, len: Int) {
        var o = off; var l = len
        while (l > 0) {
            if (n == buf.size) seal()
            val c = minOf(l, buf.size - n)
            System.arraycopy(b, o, buf, n, c)
            n += c; o += c; l -= c
        }
    }

    override fun flush() { if (n > 0) seal(); out.flush() }

    private fun seal() {
        // every record has its own nonce (the next counter value), so a nonce is never used twice with this key; GCMParameterSpec copies the nonce, so the array can be reused
        for (i in 0 until 8) nonce[11 - i] = (counter ushr (8 * i)).toByte()
        counter++
        cipher.init(Cipher.ENCRYPT_MODE, k, GCMParameterSpec(128, nonce))
        val len = cipher.doFinal(buf, 0, n, rec, 4)
        n = 0
        rec[0] = (len ushr 24).toByte(); rec[1] = (len ushr 16).toByte(); rec[2] = (len ushr 8).toByte(); rec[3] = len.toByte()
        out.write(rec, 0, 4 + len)
    }

    override fun close() { try { flush() } catch (e: Exception) { }; out.close() }
}

/** reads and checks the records written by SecureOut (or by the laptop). A changed byte ends the connection. Its arrays are made once per stream. */
class SecureIn(private val inp: InputStream, key: ByteArray) : InputStream() {
    private val k = SecretKeySpec(key, "AES")
    private val head = ByteArray(4)
    private val ct = ByteArray(P2pCrypto.RECORD + 16)   // one incoming record
    private val cur = ByteArray(P2pCrypto.RECORD)       // its plain text
    private val nonce = ByteArray(12)
    private var curLen = 0
    private var pos = 0
    private var counter = 0L
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")

    private fun readFully(b: ByteArray, len: Int): Boolean {
        var got = 0
        while (got < len) {
            val r = inp.read(b, got, len - got)
            if (r < 0) { if (got == 0) return false; throw IOException("The connection was cut.") }
            got += r
        }
        return true
    }

    private fun fill(): Boolean {
        if (!readFully(head, 4)) return false
        val len = ((head[0].toInt() and 0xFF) shl 24) or ((head[1].toInt() and 0xFF) shl 16) or ((head[2].toInt() and 0xFF) shl 8) or (head[3].toInt() and 0xFF)
        if (len < 16 || len > P2pCrypto.RECORD + 16) throw IOException("Bad data from the other device.")
        if (!readFully(ct, len)) throw IOException("The connection was cut.")
        for (i in 0 until 8) nonce[11 - i] = (counter ushr (8 * i)).toByte()
        counter++
        try {
            cipher.init(Cipher.DECRYPT_MODE, k, GCMParameterSpec(128, nonce))
            curLen = cipher.doFinal(ct, 0, len, cur, 0)
        } catch (e: Exception) { curLen = 0; pos = 0; throw IOException("The data was changed on the way. The transfer was stopped.") }
        pos = 0
        return true
    }

    override fun read(): Int {
        while (pos >= curLen) if (!fill()) return -1
        return cur[pos++].toInt() and 0xFF
    }

    override fun read(b: ByteArray, off: Int, len: Int): Int {
        if (len == 0) return 0
        while (pos >= curLen) if (!fill()) return -1
        val c = minOf(len, curLen - pos)
        System.arraycopy(cur, pos, b, off, c)
        pos += c
        return c
    }

    override fun available(): Int = curLen - pos
    override fun close() { inp.close() }
}


/**
 * Encryption for "Phone to PC" (the laptop side is WebEnc.cs / WebShare.cs). Same record format as MIP4 (SecureOut above).
 * /hello?k=<our public key> -> laptop answers {k, sid}. Session key = SHA-256("MOVEIT-WEB s2r" + pairing code + ECDH secret + phone public key + laptop public key).
 * Every upload connection gets its own key: SHA-256(session key + 16 random bytes sent as X-CN), so a key and nonce are never used twice.
 * The pairing code is part of the key. File names, the pairing code and progress texts still travel as plain HTTP headers (honest limit).
 */
object WebEnc {
    class Session(val sid: String, val key: ByteArray)

    fun newPair() = P2pCrypto.newPair()

    fun pubB64(p: KeyPair): String = android.util.Base64.encodeToString(p.public.encoded, android.util.Base64.NO_WRAP)

    fun finish(mine: KeyPair, srvPubB64: String, sid: String, code: String): Session {
        val srvPub = android.util.Base64.decode(srvPubB64, android.util.Base64.DEFAULT)
        val pub = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(srvPub))
        val ka = KeyAgreement.getInstance("ECDH")
        ka.init(mine.private); ka.doPhase(pub, true)
        val d = MessageDigest.getInstance("SHA-256")
        d.update("MOVEIT-WEB s2r".toByteArray(Charsets.UTF_8)); d.update(code.toByteArray(Charsets.UTF_8))
        d.update(ka.generateSecret()); d.update(mine.public.encoded); d.update(srvPub)
        return Session(sid, d.digest())
    }

    /** a fresh random connection id (16 bytes as 32 hex letters) and the key for that one connection */
    fun newConn(s: Session): Pair<String, ByteArray> {
        val cn = ByteArray(16); java.security.SecureRandom().nextBytes(cn)
        val d = MessageDigest.getInstance("SHA-256"); d.update(s.key); d.update(cn)
        return Pair(cn.joinToString("") { "%02x".format(it.toInt() and 0xFF) }, d.digest())
    }

    /** size of the encrypted body for [plain] bytes: every record of up to RECORD bytes gets 4 length bytes + 16 tag bytes */
    fun cipherLen(plain: Long): Long = plain + 20L * ((plain + P2pCrypto.RECORD - 1) / P2pCrypto.RECORD)

    fun sealAll(key: ByteArray, plain: ByteArray): ByteArray {
        val bo = java.io.ByteArrayOutputStream()
        val so = SecureOut(bo, key); so.write(plain, 0, plain.size); so.flush()
        return bo.toByteArray()
    }
}
