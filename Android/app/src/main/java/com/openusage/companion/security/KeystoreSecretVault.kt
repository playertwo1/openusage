package com.openusage.companion.security

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import androidx.core.content.edit
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

interface SecretVault {
    fun saveToken(token: String)

    fun readToken(): String?

    fun saveBluetoothToken(token: String) {}

    fun readBluetoothToken(): String? = null

    fun clearBluetoothToken() {}

    fun clear()
}

/**
 * Stores the companion Bearer token encrypted with AES-256-GCM backed by AndroidKeyStore.
 * Never stores provider credentials or plaintext fallback tokens; fails closed when
 * AndroidKeyStore encryption is unavailable.
 */
class KeystoreSecretVault internal constructor(
    context: Context,
    private val lookupKey: () -> SecretKey?,
    private val createKey: () -> SecretKey,
    private val deleteKey: () -> Unit,
) : SecretVault {
    constructor(context: Context) : this(
        context = context,
        lookupKey = ::defaultLookupKey,
        createKey = ::defaultCreateKey,
        deleteKey = ::defaultDeleteKey,
    )

    private val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    override fun saveToken(token: String) = saveSecret(KEY_CIPHER_TOKEN, KEY_FALLBACK_TOKEN, token)

    override fun readToken(): String? = readSecret(KEY_CIPHER_TOKEN, KEY_FALLBACK_TOKEN)

    override fun saveBluetoothToken(token: String) = saveSecret(KEY_CIPHER_BLE_TOKEN, KEY_FALLBACK_BLE_TOKEN, token)

    override fun readBluetoothToken(): String? = readSecret(KEY_CIPHER_BLE_TOKEN, KEY_FALLBACK_BLE_TOKEN)

    override fun clearBluetoothToken() {
        synchronized(VAULT_LOCK) {
            prefs.edit {
                remove(KEY_CIPHER_BLE_TOKEN)
                remove(KEY_FALLBACK_BLE_TOKEN)
            }
        }
    }

    private fun saveSecret(
        cipherKey: String,
        fallbackKey: String,
        token: String,
    ) {
        synchronized(VAULT_LOCK) {
            val encoded = encryptWithKeystore(token)
            prefs.edit {
                putString(cipherKey, encoded)
                remove(fallbackKey)
            }
        }
    }

    private fun readSecret(
        cipherKey: String,
        fallbackKey: String,
    ): String? =
        synchronized(VAULT_LOCK) {
            if (prefs.contains(fallbackKey)) {
                prefs.edit { remove(fallbackKey) }
            }
            val cipherText = prefs.getString(cipherKey, null) ?: return@synchronized null
            runCatching { decryptWithKeystore(cipherText) }.getOrNull()
        }

    override fun clear() {
        synchronized(VAULT_LOCK) {
            prefs.edit { clear() }
            runCatching { deleteKey() }
        }
    }

    private fun getOrCreateKey(): SecretKey = lookupKey() ?: createKey()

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
        val key = lookupKey() ?: return null
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
        return String(cipher.doFinal(data), Charsets.UTF_8)
    }

    companion object {
        private val VAULT_LOCK = Any()
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val KEY_ALIAS = "openusage_companion_bearer_v1"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val PREFS_NAME = "companion_vault"
        private const val KEY_CIPHER_TOKEN = "cipher_token"
        private const val KEY_FALLBACK_TOKEN = "fallback_token"
        private const val KEY_CIPHER_BLE_TOKEN = "cipher_ble_token"
        private const val KEY_FALLBACK_BLE_TOKEN = "fallback_ble_token"

        private fun defaultLookupKey(): SecretKey? {
            val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
            return ks.getKey(KEY_ALIAS, null) as? SecretKey
        }

        private fun defaultCreateKey(): SecretKey {
            val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
            val spec =
                KeyGenParameterSpec
                    .Builder(
                        KEY_ALIAS,
                        KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
                    ).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .build()
            generator.init(spec)
            return generator.generateKey()
        }

        private fun defaultDeleteKey() {
            val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
            if (ks.containsAlias(KEY_ALIAS)) {
                ks.deleteEntry(KEY_ALIAS)
            }
        }
    }
}
