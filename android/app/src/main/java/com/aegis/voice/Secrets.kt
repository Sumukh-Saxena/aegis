package com.aegis.voice

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Encrypts local secrets (LLM API key, Google client secret/tokens, sync passphrase) at rest with a
 * non-exportable AES-256/GCM key held by the Android Keystore. The sealed file layout is:
 * [1 version byte][1 IV length byte][IV][ciphertext + GCM tag].
 */
class AndroidSecretBox(context: Context) : SecretBox {
    private val alias = "aegis_local_secrets_v1"
    private val keyStore: KeyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

    private fun key(): SecretKey {
        val existing = (keyStore.getEntry(alias, null) as? KeyStore.SecretKeyEntry)?.secretKey
        if (existing != null) return existing
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        val spec = KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .setRandomizedEncryptionRequired(true)
            .build()
        generator.init(spec)
        return generator.generateKey()
    }

    override fun seal(plain: ByteArray): ByteArray {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val iv = cipher.iv
        val encrypted = cipher.doFinal(plain)
        if (iv.size > 255) throw IllegalStateException("Unexpected IV length.")
        return byteArrayOf(1, iv.size.toByte()) + iv + encrypted
    }

    override fun open(sealed: ByteArray): ByteArray {
        if (sealed.size < 3 || sealed[0].toInt() != 1) throw IllegalStateException("Unsupported secrets format.")
        val ivLength = sealed[1].toInt() and 0xFF
        if (ivLength < 12 || sealed.size < 2 + ivLength + 16) throw IllegalStateException("Secrets file is truncated.")
        val iv = sealed.copyOfRange(2, 2 + ivLength)
        val data = sealed.copyOfRange(2 + ivLength, sealed.size)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, iv))
        return cipher.doFinal(data)
    }
}
