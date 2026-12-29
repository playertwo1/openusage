package com.openusage.mobile

import android.util.AtomicFile
import com.openusage.mobile.data.KeystoreSecretStore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class KeystoreSecretStoreTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun concurrentFirstLaunchAcrossTwoInstancesGeneratesOneKeyAndDecryptsBothFiles() {
        val sharedKey = AtomicReference<SecretKey?>(null)
        val keyCreations = AtomicInteger(0)

        fun lookupKey(): SecretKey? = sharedKey.get()

        fun createKey(): SecretKey {
            keyCreations.incrementAndGet()
            // Widen the race window so an unsynchronized or per-instance lock would generate twice and overwrite.
            Thread.sleep(50)
            val generated = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
            sharedKey.set(generated)
            return generated
        }

        val accountsStore =
            KeystoreSecretStore(
                file = AtomicFile(File(tempFolder.root, "accounts.bin")),
                lookupKey = ::lookupKey,
                createKey = ::createKey,
            )
        val pendingStore =
            KeystoreSecretStore(
                file = AtomicFile(File(tempFolder.root, "pending-sign-in.bin")),
                lookupKey = ::lookupKey,
                createKey = ::createKey,
            )

        val ready = CountDownLatch(2)
        val start = CountDownLatch(1)
        val executor = Executors.newFixedThreadPool(2)
        try {
            val accountsWrite =
                executor.submit<Unit> {
                    ready.countDown()
                    assertTrue(start.await(5, TimeUnit.SECONDS))
                    accountsStore.write("""{"accounts":["one"]}""")
                }
            val pendingWrite =
                executor.submit<Unit> {
                    ready.countDown()
                    assertTrue(start.await(5, TimeUnit.SECONDS))
                    pendingStore.write("""{"pending":"two"}""")
                }

            assertTrue(ready.await(5, TimeUnit.SECONDS))
            start.countDown()
            accountsWrite.get(5, TimeUnit.SECONDS)
            pendingWrite.get(5, TimeUnit.SECONDS)
        } finally {
            executor.shutdownNow()
        }

        assertEquals("Concurrent first-launch calls must generate the shared key once", 1, keyCreations.get())
        assertEquals("""{"accounts":["one"]}""", accountsStore.read())
        assertEquals("""{"pending":"two"}""", pendingStore.read())
    }
}
