package com.moveit.companion

import java.nio.ByteBuffer
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Local Chat, secure channel (Phase 4, task 1). Same protocol as the Windows app (ChatCrypto.cs). Only standard building blocks of the platform; nothing is invented here:
 *   key agreement  ECDH on NIST P-256 with a NEW key pair for every connection (forward secrecy: a stolen device key cannot open recorded sessions)
 *   key derivation HKDF-SHA256 (RFC 5869), bound to both device IDs, both nonces and both ephemeral public keys. Android has no HKDF class: it is the two-step
 *                  RFC 5869 recipe on top of the platform's HMAC-SHA256 (the primitive is not written here, only the standard recipe around it)
 *   encryption     AES-256-GCM, one key per direction, 96-bit nonce = a counter that starts at 0 and goes up by one per frame, never repeated for a key
 *   identity       the handshake is signed with the long-term device keys (ChatEngine), so the other end is the PAIRED device, not just "somebody"
 * A frame that fails authentication, repeats, is replayed, skipped or reordered makes the counter wrong and the AEAD check fail: the connection is closed.
 * Protocol version 2 is the only one. A version is part of the signed handshake, so it cannot be changed on the way (no downgrade), and there is NO plain-text fallback.
 * Saved messages are sealed by ChatVault.kt and safety numbers are in ChatSafety.kt (Phase 4B). Group keys, their hand-out and their change when the group changes are in ChatGroupKeys.kt.
 * Limits that remain: the group key itself has no per-message forward secrecy (the connections have it); the owner's device is a member and passes group messages on, so it can read them.
 * Phase 10A+: when a session ends its two keys are zeroed (Channel.wipe). Copies that the Java crypto classes or the garbage collector made earlier cannot be reached from here, so this
 * narrows the time the keys sit in memory, it is not a guarantee.
 */
object ChatCrypto {
    const val VERSION = 2

    /** a key pair used for ONE connection */
    class Eph {
        private val kp: KeyPair = KeyPairGenerator.getInstance("EC").also { it.initialize(ECGenParameterSpec("secp256r1")) }.generateKeyPair()
        val publicText: String = ChatIdentity.b64(kp.public.encoded)   // X.509 SubjectPublicKeyInfo: the same bytes as the Windows side

        /** the shared secret with the other side's ephemeral public key. Throws if it is not a valid P-256 key. */
        fun agree(peerPublic: String): ByteArray {
            val spki = ChatIdentity.unb64(peerPublic)
            require(spki.size == 91) { "not a P-256 key" }   // the size of a P-256 SubjectPublicKeyInfo: no other curve gets through
            val pub = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(spki))   // the provider rejects a point that is not on the curve
            val ka = KeyAgreement.getInstance("ECDH")
            ka.init(kp.private); ka.doPhase(pub, true)
            return ka.generateSecret()
        }
    }

    private fun hmac(key: ByteArray, data: ByteArray): ByteArray {
        val m = Mac.getInstance("HmacSHA256"); m.init(SecretKeySpec(key, "HmacSHA256")); return m.doFinal(data)
    }

    /** (client to server key, server to client key), 32 bytes each. The shared secret is wiped. */
    fun deriveKeys(shared: ByteArray, clientId: String, serverId: String, n1: String, n2: String, ec: String, es: String): Pair<ByteArray, ByteArray> {
        try {
            val salt = MessageDigest.getInstance("SHA-256").digest((n1 + "\n" + n2).toByteArray(Charsets.UTF_8))
            val info = listOf("moveit-chat-v2-keys", clientId, serverId, ec, es).joinToString("\n").toByteArray(Charsets.UTF_8)
            val prk = hmac(salt, shared)                               // HKDF-Extract
            val t1 = hmac(prk, info + byteArrayOf(1))                  // HKDF-Expand, block 1
            val t2 = hmac(prk, t1 + info + byteArrayOf(2))             // HKDF-Expand, block 2
            prk.fill(0)
            return Pair(t1, t2)
        } finally { shared.fill(0) }
    }

    /** one direction pair of a session. seal is called under the session's write lock, open by the single reader. */
    class Channel(private val sendKey: ByteArray, private val recvKey: ByteArray, client: Boolean) {
        private val sendDir: Byte = if (client) 1 else 2   // the direction is part of what is authenticated: a frame cannot be sent back to its sender
        private val recvDir: Byte = if (client) 2 else 1
        private var cs = 0L
        private var cr = 0L
        private var wiped = false

        /** the keys of an ended session are overwritten with zeros; after this the channel refuses every frame, so a zeroed key can never be used by mistake */
        @Synchronized fun wipe() { wiped = true; sendKey.fill(0); recvKey.fill(0) }

        private fun nonce(c: Long): ByteArray = ByteBuffer.allocate(12).putInt(0).putLong(c).array()
        private fun aad(d: Byte): ByteArray = "moveit-frame-v2".toByteArray(Charsets.UTF_8) + d

        /** text for one line: base64 of ciphertext followed by the 16-byte tag */
        @Synchronized fun seal(plain: ByteArray): String {
            check(!wiped) { "The secure connection is closed." }
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.ENCRYPT_MODE, SecretKeySpec(sendKey, "AES"), GCMParameterSpec(128, nonce(cs)))
            c.updateAAD(aad(sendDir))
            val out = c.doFinal(plain)
            cs++
            return ChatIdentity.b64(out)
        }

        /** throws when the frame is not authentic or not the next one: the session must end then */
        @Synchronized fun open(text: String): ByteArray {
            check(!wiped) { "The secure connection is closed." }
            val all = ChatIdentity.unb64(text)
            require(all.size >= 16) { "short frame" }
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.DECRYPT_MODE, SecretKeySpec(recvKey, "AES"), GCMParameterSpec(128, nonce(cr)))
            c.updateAAD(aad(recvDir))
            val plain = c.doFinal(all)   // throws AEADBadTagException unless authentic
            cr++
            return plain
        }
    }
}
