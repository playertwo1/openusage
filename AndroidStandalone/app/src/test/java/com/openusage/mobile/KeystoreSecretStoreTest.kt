package com.openusage.mobile

import android.util.AtomicFile
import com.openusage.mobile.data.KeystoreSecretStore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.security.InvalidKeyException
import java.security.Key
import java.security.ProviderException
import java.security.SecureRandom
import java.security.spec.AlgorithmParameterSpec
import java.util.concurrent.Callable
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import javax.crypto.Cipher
import javax.crypto.CipherSpi
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class KeystoreSecretStoreTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    private fun generateAesKey(): SecretKey =
        KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()

    @Test
    fun roundTripsEncryptedPayloadAndPreservesIvFormat() {
        val backingFile = File(tempFolder.root, "accounts.bin")
        val key = generateAesKey()
        val store = KeystoreSecretStore(AtomicFile(backingFile), loadKey = { key })

        assertNull(store.read())

        val payload = """{"version":1,"accounts":[{"id":"1","label":"Test"}]}"""
        store.write(payload)

        assertTrue(backingFile.exists())
        assertTrue("Expected 12-byte IV + ciphertext + 16-byte GCM tag", backingFile.length() > 28)
        assertEquals(payload, store.read())
    }

    @Test
    fun cachesSecretKeyAcrossRepeatedAndConcurrentReadsAndWrites() {
        val backingFile = File(tempFolder.root, "accounts.bin")
        val key = generateAesKey()
        val keyLoads = AtomicInteger(0)
        val store = KeystoreSecretStore(
            file = AtomicFile(backingFile),
            loadKey = {
                keyLoads.incrementAndGet()
                key
            },
        )

        repeat(5) { i ->
            val payload = """{"version":1,"seq":$i}"""
            store.write(payload)
            assertEquals(payload, store.read())
        }
        assertEquals(1, keyLoads.get())

        // Also verify thread-safe lazy initialization on a fresh instance under concurrent readers.
        val concurrentLoads = AtomicInteger(0)
        val concurrentStore = KeystoreSecretStore(
            file = AtomicFile(backingFile),
            loadKey = {
                concurrentLoads.incrementAndGet()
                key
            },
        )
        val threads = 8
        val ready = CountDownLatch(threads)
        val start = CountDownLatch(1)
        val executor = Executors.newFixedThreadPool(threads)
        try {
            val futures = (1..threads).map {
                executor.submit(
                    Callable {
                        ready.countDown()
                        assertTrue(start.await(5, TimeUnit.SECONDS))
                        concurrentStore.read()
                    },
                )
            }
            assertTrue(ready.await(5, TimeUnit.SECONDS))
            start.countDown()
            futures.forEach { future ->
                assertEquals("""{"version":1,"seq":4}""", future.get(5, TimeUnit.SECONDS))
            }
        } finally {
            executor.shutdownNow()
        }
        assertEquals(1, concurrentLoads.get())
    }

    @Test
    fun reloadsCachedKeyOnceWhenCipherInitThrowsInvalidKeyException() {
        val backingFile = File(tempFolder.root, "accounts.bin")
        val staleKey = generateAesKey()
        val freshKey = generateAesKey()
        val keyLoads = AtomicInteger(0)
        val store = KeystoreSecretStore(
            file = AtomicFile(backingFile),
            loadKey = {
                if (keyLoads.incrementAndGet() == 1) staleKey else freshKey
            },
            createCipher = {
                RejectingKeyCipher(
                    delegate = Cipher.getInstance("AES/GCM/NoPadding"),
                    rejectedKey = staleKey,
                    errorFactory = { InvalidKeyException("Key permanently invalidated") },
                )
            },
        )

        val payload = """{"version":1,"accounts":[]}"""
        store.write(payload)

        assertEquals(2, keyLoads.get())
        assertEquals(payload, store.read())
        assertEquals("Subsequent reads must reuse reloaded key", 2, keyLoads.get())
    }

    @Test
    fun reloadsCachedKeyOnceWhenCipherInitThrowsProviderException() {
        val backingFile = File(tempFolder.root, "accounts.bin")
        val staleKey = generateAesKey()
        val freshKey = generateAesKey()
        val keyLoads = AtomicInteger(0)
        val store = KeystoreSecretStore(
            file = AtomicFile(backingFile),
            loadKey = {
                if (keyLoads.incrementAndGet() == 1) staleKey else freshKey
            },
            createCipher = {
                RejectingKeyCipher(
                    delegate = Cipher.getInstance("AES/GCM/NoPadding"),
                    rejectedKey = staleKey,
                    errorFactory = { ProviderException("Keystore IPC handle expired") },
                )
            },
        )

        val payload = """{"version":1,"accounts":[]}"""
        store.write(payload)

        assertEquals(2, keyLoads.get())
        assertEquals(payload, store.read())
        assertEquals(2, keyLoads.get())
    }

    @Test
    fun failsAfterSingleReloadRetryWhenKeyRemainsInvalid() {
        val backingFile = File(tempFolder.root, "accounts.bin")
        val keyLoads = AtomicInteger(0)
        val store = KeystoreSecretStore(
            file = AtomicFile(backingFile),
            loadKey = {
                keyLoads.incrementAndGet()
                generateAesKey()
            },
            createCipher = {
                RejectingKeyCipher(
                    delegate = Cipher.getInstance("AES/GCM/NoPadding"),
                    rejectedKey = null,
                    errorFactory = { InvalidKeyException("Always invalid") },
                )
            },
        )

        val error = runCatching { store.write("payload") }.exceptionOrNull()
        assertTrue(error is InvalidKeyException)
        assertEquals("Expected initial load + single reload retry", 2, keyLoads.get())
    }

    /**
     * Test Cipher wrapper that fails [Cipher.init] when initialized with [rejectedKey] (or any key if null),
     * delegating all other operations to a real AES/GCM/NoPadding Cipher.
     */
    private class RejectingKeyCipher(
        delegate: Cipher,
        rejectedKey: Key?,
        errorFactory: () -> Throwable,
    ) : Cipher(RejectingCipherSpi(delegate, rejectedKey, errorFactory), delegate.provider, delegate.algorithm)

    private class RejectingCipherSpi(
        private val delegate: Cipher,
        private val rejectedKey: Key?,
        private val errorFactory: () -> Throwable,
    ) : CipherSpi() {
        private fun checkKey(key: Key?) {
            if (rejectedKey == null || key === rejectedKey) {
                throw errorFactory()
            }
        }

        override fun engineSetMode(mode: String?) = Unit
        override fun engineSetPadding(padding: String?) = Unit
        override fun engineGetBlockSize(): Int = delegate.blockSize
        override fun engineGetOutputSize(inputLen: Int): Int = delegate.getOutputSize(inputLen)
        override fun engineGetIV(): ByteArray? = delegate.iv
        override fun engineGetParameters() = delegate.parameters

        override fun engineInit(opmode: Int, key: Key?, random: SecureRandom?) {
            checkKey(key)
            delegate.init(opmode, key, random)
        }

        override fun engineInit(opmode: Int, key: Key?, params: AlgorithmParameterSpec?, random: SecureRandom?) {
            checkKey(key)
            delegate.init(opmode, key, params, random)
        }

        override fun engineInit(opmode: Int, key: Key?, params: java.security.AlgorithmParameters?, random: SecureRandom?) {
            checkKey(key)
            delegate.init(opmode, key, params, random)
        }

        override fun engineUpdate(input: ByteArray?, inputOffset: Int, inputLen: Int): ByteArray =
            delegate.update(input, inputOffset, inputLen) ?: ByteArray(0)

        override fun engineUpdate(input: ByteArray?, inputOffset: Int, inputLen: Int, output: ByteArray?, outputOffset: Int): Int =
            delegate.update(input, inputOffset, inputLen, output, outputOffset)

        override fun engineDoFinal(input: ByteArray?, inputOffset: Int, inputLen: Int): ByteArray =
            delegate.doFinal(input, inputOffset, inputLen)

        override fun engineDoFinal(input: ByteArray?, inputOffset: Int, inputLen: Int, output: ByteArray?, outputOffset: Int): Int =
            delegate.doFinal(input, inputOffset, inputLen, output, outputOffset)
    }
}
