package com.openusage.mobile

import android.util.AtomicFile
import com.openusage.mobile.data.KeystoreSecretStore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.security.GeneralSecurityException
import java.security.InvalidKeyException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.SecretKeySpec

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class KeystoreSecretStoreTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    private fun generateAes256Bytes(): ByteArray =
        KeyGenerator.getInstance("AES").apply { init(256) }.generateKey().encoded

    private fun revocableKey(validBytes: ByteArray, valid: AtomicBoolean): SecretKey = object : SecretKey {
        override fun getAlgorithm(): String = "AES"
        override fun getFormat(): String = "RAW"
        override fun getEncoded(): ByteArray = if (valid.get()) validBytes.copyOf() else ByteArray(3)
    }

    @Test
    fun cachesSecretKeyAcrossRepeatedReadsAndWrites() {
        val keyBytes = generateAes256Bytes()
        val key = SecretKeySpec(keyBytes, "AES")
        val loads = AtomicInteger(0)
        val store = KeystoreSecretStore(AtomicFile(File(tempFolder.root, "accounts.bin"))) {
            loads.incrementAndGet()
            key
        }

        assertNull(store.read())
        assertEquals(0, loads.get())

        store.write("payload-1")
        assertEquals("payload-1", store.read())
        store.write("payload-2")
        assertEquals("payload-2", store.read())
        assertEquals("payload-2", store.read())

        assertEquals(1, loads.get())
    }

    @Test
    fun clearsCachedKeyAndRetriesOnceOnInvalidKeyExceptionDuringReadAndWrite() {
        val keyBytes = generateAes256Bytes()
        val firstValid = AtomicBoolean(true)
        val secondValid = AtomicBoolean(true)
        val loads = AtomicInteger(0)
        val store = KeystoreSecretStore(AtomicFile(File(tempFolder.root, "accounts.bin"))) {
            when (loads.incrementAndGet()) {
                1 -> revocableKey(keyBytes, firstValid)
                2 -> revocableKey(keyBytes, secondValid)
                else -> SecretKeySpec(keyBytes, "AES")
            }
        }

        store.write("first")
        assertEquals("first", store.read())
        assertEquals(1, loads.get())

        // Invalidate the cached key before read(); read() should clear cache, reload once, and succeed.
        firstValid.set(false)
        assertEquals("first", store.read())
        assertEquals(2, loads.get())
        assertEquals("first", store.read())
        assertEquals(2, loads.get())

        // Invalidate the second cached key before write(); write() should clear cache, reload once, and succeed.
        secondValid.set(false)
        store.write("second")
        assertEquals(3, loads.get())
        assertEquals("second", store.read())
        assertEquals(3, loads.get())
    }

    @Test
    fun clearsCachedKeyWhenDecryptionFailsSoTheNextCallReloadsIt() {
        val keyBytes = generateAes256Bytes()
        val loads = AtomicInteger(0)
        val file = File(tempFolder.root, "accounts.bin")
        val store = KeystoreSecretStore(AtomicFile(file)) {
            loads.incrementAndGet()
            SecretKeySpec(keyBytes, "AES")
        }

        store.write("payload")
        assertEquals(1, loads.get())

        // Flip a bit in the GCM tag so doFinal() fails with AEADBadTagException (a GeneralSecurityException).
        val sealed = file.readBytes()
        sealed[sealed.size - 1] = (sealed[sealed.size - 1].toInt() xor 0x01).toByte()
        file.writeBytes(sealed)
        assertThrows(GeneralSecurityException::class.java) { store.read() }

        store.write("next")
        assertEquals(2, loads.get())
        assertEquals("next", store.read())
    }

    @Test
    fun propagatesInvalidKeyExceptionAfterSingleRetry() {
        val loads = AtomicInteger(0)
        val invalidKey = SecretKeySpec(ByteArray(3), "AES")
        val store = KeystoreSecretStore(AtomicFile(File(tempFolder.root, "accounts.bin"))) {
            loads.incrementAndGet()
            invalidKey
        }

        assertThrows(InvalidKeyException::class.java) {
            store.write("payload")
        }
        assertEquals(2, loads.get())
    }
}
