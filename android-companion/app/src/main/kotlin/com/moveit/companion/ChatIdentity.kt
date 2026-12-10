package com.moveit.companion

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.AlgorithmParameters
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.Signature
import java.security.interfaces.ECPublicKey
import java.security.spec.ECGenParameterSpec
import java.security.spec.ECParameterSpec
import java.security.spec.X509EncodedKeySpec

/**
 * Local Chat, device identity. One EC P-256 key per installation, made and kept by the Android Keystore: the private key can sign
 * but can never be read out of the phone, and it is never written to a file. Same formats as the Windows app:
 * Device ID = SHA-256 of the public key (X.509 SubjectPublicKeyInfo) as base64url without padding; signatures are DER ECDSA P-256 / SHA-256.
 */
object ChatIdentity {
    private const val ALIAS = "moveit.chat.identity.v1"
    private val gate = Any()

    fun b64(b: ByteArray): String = android.util.Base64.encodeToString(b, android.util.Base64.URL_SAFE or android.util.Base64.NO_PADDING or android.util.Base64.NO_WRAP)
    fun unb64(s: String): ByteArray = android.util.Base64.decode(s.padEnd(s.length + (4 - s.length % 4) % 4, '='), android.util.Base64.URL_SAFE)

    private fun store(): KeyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

    /** an existing key is only ever opened. A new one is made only when there is none: a silent replacement would change this phone's identity. */
    private fun privateKey(): PrivateKey = synchronized(gate) {
        val ks = store()
        if (!ks.containsAlias(ALIAS)) {
            val kpg = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore")
            kpg.initialize(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256)
                .build())
            kpg.generateKeyPair()
        }
        ks.getKey(ALIAS, null) as PrivateKey
    }

    fun publicKey(): ByteArray = synchronized(gate) {
        privateKey()   // makes the key when it does not exist yet
        store().getCertificate(ALIAS).publicKey.encoded
    }

    fun idOf(publicKey: ByteArray): String = b64(MessageDigest.getInstance("SHA-256").digest(publicKey))
    fun deviceId(): String = idOf(publicKey())

    fun sign(data: ByteArray): ByteArray = Signature.getInstance("SHA256withECDSA").run { initSign(privateKey()); update(data); sign() }

    private val p256: ECParameterSpec by lazy {
        AlgorithmParameters.getInstance("EC").apply { init(ECGenParameterSpec("secp256r1")) }.getParameterSpec(ECParameterSpec::class.java)
    }

    fun verify(publicKey: ByteArray, data: ByteArray, signature: ByteArray): Boolean = try {
        val pub = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(publicKey))
        val ec = pub as? ECPublicKey
        // P-256 only: any other curve is refused
        if (ec == null || ec.params.order != p256.order || ec.params.curve.field.fieldSize != 256 || ec.params.curve.b != p256.curve.b) false
        else Signature.getInstance("SHA256withECDSA").run { initVerify(pub); update(data); verify(signature) }
    } catch (e: Exception) { false }
}
