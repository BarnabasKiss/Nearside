package dev.nearside.direct

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.MessageDigest
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import javax.security.auth.x500.X500Principal

/**
 * The phone's identity for the setup without Wireless debugging: an EC key in the Android
 * Keystore (it never leaves the phone's secure hardware), and the computers paired with it, by
 * the SHA-256 of their public keys (as the computer pins the phone's).
 */
object DirectKeys {
    const val ALIAS = "nearside-direct"

    fun keyStore(): KeyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

    /** Makes the key once. */
    @Synchronized
    fun ensure() {
        if (keyStore().containsAlias(ALIAS)) return
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").apply {
            initialize(
                KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                    .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256)
                    .setCertificateSubject(X500Principal("CN=Nearside"))
                    .setCertificateNotBefore(Date(0))
                    .setCertificateNotAfter(Date(4102444800000)) // 2100
                    .build(),
            )
        }.generateKeyPair()
    }

    /** SHA-256 of the phone's public key, hex: what a computer pins. */
    fun fingerprint(): String {
        ensure()
        return sha256Hex(keyStore().getCertificate(ALIAS).publicKey.encoded)
    }

    fun sha256Hex(bytes: ByteArray): String = MessageDigest.getInstance("SHA-256").digest(bytes).toHex()

    fun hmacHex(secretHex: String, message: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(secretHex.fromHex(), "HmacSHA256"))
        return mac.doFinal(message.toByteArray()).toHex()
    }

    fun ByteArray.toHex() = joinToString("") { "%02x".format(it) }
    fun String.fromHex(): ByteArray = chunked(2).map { it.toInt(16).toByte() }.toByteArray()

    // --- Paired computers ----------------------------------------------------------------

    private fun prefs(context: Context) = context.getSharedPreferences("direct", Context.MODE_PRIVATE)

    /** Fingerprint → the computer's name. */
    fun paired(context: Context): Map<String, String> =
        prefs(context).getStringSet("paired", emptySet()).orEmpty().mapNotNull { entry ->
            entry.split("|", limit = 2).takeIf { it.size == 2 && it[0].length == 64 }?.let { it[0] to it[1] }
        }.toMap()

    fun pair(context: Context, fingerprint: String, name: String) {
        val all = paired(context) + (fingerprint to name.replace("|", " ").take(100))
        prefs(context).edit().putStringSet("paired", all.map { "${it.key}|${it.value}" }.toSet()).apply()
    }

    fun forget(context: Context, fingerprint: String) {
        val all = paired(context) - fingerprint
        prefs(context).edit().putStringSet("paired", all.map { "${it.key}|${it.value}" }.toSet()).apply()
    }

    /** The setup without Wireless debugging is in use: the server runs. */
    fun isOn(context: Context) = prefs(context).getBoolean("on", false)

    fun setOn(context: Context, on: Boolean) = prefs(context).edit().putBoolean("on", on).apply()
}

/** What a pairing link carried, for the next minutes: which computer, and the secret both prove. */
data class PendingPairing(val secretHex: String, val computerFingerprint: String, val name: String, val until: Long) {
    val expired get() = System.currentTimeMillis() > until

    companion object {
        @Volatile var current: PendingPairing? = null

        /** From the computer's pairing link: s = 128-bit secret, c = computer key SHA-256, n = name. */
        fun from(secret: String?, computer: String?, name: String?): PendingPairing? {
            val hex = Regex("^[0-9a-f]+$")
            if (secret == null || secret.length != 32 || !hex.matches(secret)) return null
            if (computer == null || computer.length != 64 || !hex.matches(computer)) return null
            return PendingPairing(secret, computer, (name ?: "computer").take(100), System.currentTimeMillis() + 10 * 60_000)
        }
    }
}
