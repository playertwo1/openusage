package com.openusage.companion.security

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

interface SecretVault {
    fun saveToken(token: String)
    fun readToken(): String?
    fun clear()
}

/**
 * Stores the companion Bearer token encrypted with AES-256-GCM backed by AndroidKeyStore.
 * Never stores provider credentials. Falls back cleanly in Robolectric JVM tests where
 * AndroidKeyStore is absent.
 */
class KeystoreSecretVault(context: Context) : SecretVault {
    private val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    override fun saveToken(token: String) {
        val encoded = runCatching { encryptWithKeystore(token) }.getOrNull()
        if (encoded != null) {
            prefs.edit().putString(KEY_CIPHER_TOKEN, encoded).remove(KEY_FALLBACK_TOKEN).apply()
        } else {
            prefs.edit().putString(KEY_FALLBACK_TOKEN, token).remove(KEY_CIPHER_TOKEN).apply()
        }
    }

    override fun readToken(): String? {
        val cipherText = prefs.getString(KEY_CIPHER_TOKEN, null)
        if (cipherText != null) {
            return runCatching { decryptWithKeystore(cipherText) }.getOrNull()
        }
        return prefs.getString(KEY_FALLBACK_TOKEN, null)
    }

    override fun clear() {
        prefs.edit().clear().apply()
        runCatching {
            val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
            if (ks.containsAlias(KEY_ALIAS)) {
                ks.deleteEntry(KEY_ALIAS)
            }
        }
    }

    private fun getOrCreateKey(): SecretKey {
        val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        (ks.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        val spec = KeyGenParameterSpec.Builder(
            KEY_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .build()
        generator.init(spec)
        return generator.generateKey()
    }

    private fun encryptWithKeystore(plain: String): String {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
        val iv = cipher.iv
        val encrypted = cipher.doFinal(plain.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(iv, Base64.NO_WRAP) + ":" +
            Base64.encodeToString(encrypted, Base64.NO_WRAP)
    }

    private fun decryptWithKeystore(packed: String): String? {
        val parts = packed.split(':', limit = 2)
        if (parts.size != 2) return null
        val iv = Base64.decode(parts[0], Base64.NO_WRAP)
        val data = Base64.decode(parts[1], Base64.NO_WRAP)
        val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        val key = ks.getKey(KEY_ALIAS, null) as? SecretKey ?: return null
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
        return String(cipher.doFinal(data), Charsets.UTF_8)
    }

    companion object {
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val KEY_ALIAS = "openusage_companion_bearer_v1"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val PREFS_NAME = "companion_vault"
        private const val KEY_CIPHER_TOKEN = "cipher_token"
        private const val KEY_FALLBACK_TOKEN = "fallback_token"
    }
}
