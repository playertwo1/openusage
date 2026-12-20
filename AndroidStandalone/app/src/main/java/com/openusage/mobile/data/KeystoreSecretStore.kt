package com.openusage.mobile.data

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import com.openusage.mobile.core.SecretStore
import java.io.File
import java.io.FileNotFoundException
import java.security.GeneralSecurityException
import java.security.InvalidKeyException
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Keeps the account list (sign-ins included) as one AES-GCM blob. The key lives in the Android Keystore and never
 * leaves it, so the file is useless off this device. Stored in no-backup storage.
 */
class KeystoreSecretStore internal constructor(
    private val file: AtomicFile,
    private val loadKey: () -> SecretKey,
) : SecretStore {
    constructor(context: Context) : this(
        file = AtomicFile(File(context.noBackupFilesDir, "accounts.bin")),
        loadKey = ::loadOrCreateAndroidKey,
    )

    @Volatile
    private var cachedKey: SecretKey? = null

    override fun read(): String? {
        val bytes = try {
            file.readFully()
        } catch (_: FileNotFoundException) {
            return null
        }
        if (bytes.size <= IV_BYTES) return null
        val spec = GCMParameterSpec(128, bytes, 0, IV_BYTES)
        val cipher = initCipher { c, secretKey -> c.init(Cipher.DECRYPT_MODE, secretKey, spec) }
        val plain = try {
            cipher.doFinal(bytes, IV_BYTES, bytes.size - IV_BYTES)
        } catch (error: GeneralSecurityException) {
            clearCachedKey()
            throw error
        }
        return String(plain, Charsets.UTF_8)
    }

    override fun write(text: String) {
        val cipher = initCipher { c, secretKey -> c.init(Cipher.ENCRYPT_MODE, secretKey) }
        val iv = cipher.iv
        require(iv.size == IV_BYTES)
        val sealed = try {
            cipher.doFinal(text.toByteArray(Charsets.UTF_8))
        } catch (error: GeneralSecurityException) {
            clearCachedKey()
            throw error
        }
        val stream = file.startWrite()
        try {
            stream.write(iv)
            stream.write(sealed)
            file.finishWrite(stream)
        } catch (error: Exception) {
            file.failWrite(stream)
            throw error
        }
    }

    private fun initCipher(init: (Cipher, SecretKey) -> Unit): Cipher {
        val currentKey = key()
        val cipher = Cipher.getInstance(TRANSFORMATION)
        return try {
            init(cipher, currentKey)
            cipher
        } catch (error: GeneralSecurityException) {
            invalidateKey(currentKey)
            if (error !is InvalidKeyException) throw error
            val retryCipher = Cipher.getInstance(TRANSFORMATION)
            val retryKey = key()
            try {
                init(retryCipher, retryKey)
            } catch (retryError: GeneralSecurityException) {
                invalidateKey(retryKey)
                throw retryError
            }
            retryCipher
        }
    }

    private fun clearCachedKey() {
        synchronized(this) {
            cachedKey = null
        }
    }

    private fun key(): SecretKey {
        cachedKey?.let { return it }
        return synchronized(this) {
            cachedKey ?: loadKey().also { cachedKey = it }
        }
    }

    private fun invalidateKey(failedKey: SecretKey) {
        synchronized(this) {
            if (cachedKey === failedKey) {
                cachedKey = null
            }
        }
    }

    private companion object {
        const val ANDROID_KEYSTORE = "AndroidKeyStore"
        const val ALIAS = "openusage-mobile-accounts"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val IV_BYTES = 12

        fun loadOrCreateAndroidKey(): SecretKey {
            val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
            (keyStore.getEntry(ALIAS, null) as? KeyStore.SecretKeyEntry)?.let { return it.secretKey }
            val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
            generator.init(
                KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .build(),
            )
            return generator.generateKey()
        }
    }
}
