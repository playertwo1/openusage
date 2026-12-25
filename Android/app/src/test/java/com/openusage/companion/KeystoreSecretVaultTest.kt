package com.openusage.companion

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.security.SecretVault
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.security.KeyStoreException
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class KeystoreSecretVaultTest {
    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    @Test
    fun saveTokenAndBluetoothTokenFailClosedWithoutWritingPlaintext() {
        val prefs = context.getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
        prefs.edit().clear().commit()
        val vault = KeystoreSecretVault(context)

        try {
            vault.saveToken("plain-tailscale-secret-token")
            fail("Expected saveToken to fail closed when AndroidKeyStore is unavailable")
        } catch (_: Exception) {
            // Expected in Robolectric JVM where AndroidKeyStore is unavailable.
        }

        try {
            vault.saveBluetoothToken("plain-ble-secret-token")
            fail("Expected saveBluetoothToken to fail closed when AndroidKeyStore is unavailable")
        } catch (_: Exception) {
            // Expected in Robolectric JVM where AndroidKeyStore is unavailable.
        }

        assertFalse(prefs.contains("fallback_token"))
        assertFalse(prefs.contains("fallback_ble_token"))
        assertFalse(prefs.contains("cipher_token"))
        assertFalse(prefs.contains("cipher_ble_token"))
        assertTrue(prefs.all.isEmpty())
    }

    @Test
    fun readPurgesLegacyPlaintextFallbackKeysAndReturnsNull() {
        val prefs = context.getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
        prefs
            .edit()
            .clear()
            .putString("fallback_token", "legacy-plain-tailscale-token")
            .putString("fallback_ble_token", "legacy-plain-ble-token")
            .commit()

        val vault = KeystoreSecretVault(context)

        assertNull(vault.readToken())
        assertFalse(prefs.contains("fallback_token"))
        assertTrue(prefs.contains("fallback_ble_token"))

        assertNull(vault.readBluetoothToken())
        assertFalse(prefs.contains("fallback_ble_token"))
    }

    @Test
    fun pairWithHostReportsErrorAndPreservesStateWhenVaultSaveFails() {
        val store = CompanionSqliteStore(context, dbName = "vault_fail_host_test.db").apply { wipeAll() }
        val failingVault =
            object : SecretVault {
                override fun saveToken(token: String): Unit = throw KeyStoreException("AndroidKeyStore unavailable")

                override fun readToken(): String? = null

                override fun clear() {}
            }
        val fakeHttp =
            CompanionApiClient(
                object : CompanionTransport {
                    override fun execute(
                        method: String,
                        url: String,
                        bearerToken: String?,
                        jsonBody: String?,
                    ): HttpResponseData =
                        HttpResponseData(
                            200,
                            """{"token":"https-token-0123456789abcdef","deviceId":"dev-1","hostId":"host-1"}""",
                        )
                },
            )
        var scheduled = false
        var succeeded = false
        val repo =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = failingVault,
                api = fakeHttp,
                fixtureReader = { "" },
                ioDispatcher = Dispatchers.Unconfined,
                mainDispatcher = Dispatchers.Unconfined,
                scheduleWork = { scheduled = true },
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

        repo.pairWithHost("https://pc.tailnet.ts.net", "123456") { succeeded = true }

        val ui = repo.state.value
        assertFalse(ui.isRefreshing)
        assertFalse(ui.isPaired)
        assertEquals("", ui.hostUrl)
        assertEquals("", ui.hostId)
        assertNotNull(ui.pairingError)
        assertFalse(succeeded)
        assertFalse(scheduled)

        val persisted = store.load()
        assertFalse(persisted.isPaired)
        assertEquals("", persisted.hostUrl)
        assertEquals("", persisted.hostId)
        repo.close()
    }

    @Test
    fun pairWithBluetoothReportsErrorAndPreservesStateWhenVaultSaveFails() {
        val store = CompanionSqliteStore(context, dbName = "vault_fail_ble_test.db").apply { wipeAll() }
        val failingVault =
            object : SecretVault {
                override fun saveToken(token: String) {}

                override fun readToken(): String? = null

                override fun saveBluetoothToken(token: String): Unit = throw KeyStoreException("AndroidKeyStore unavailable")

                override fun clear() {}
            }
        val fakeBle =
            BluetoothCompanionClient(
                object : BluetoothGattTransport {
                    override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                    override suspend fun exchange(
                        deviceAddress: String,
                        controlWrite: ByteArray,
                        timeoutMs: Long,
                    ): BluetoothControlExchange =
                        BluetoothControlExchange(
                            """{"ok":true,"op":"pair","hostId":"host-ble-1","deviceId":"dev-ble","token":"ble-token-0123456789abcdef"}"""
                                .toByteArray(),
                        )
                },
            )
        var succeeded = false
        val repo =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = failingVault,
                api = CompanionApiClient(),
                fixtureReader = { "" },
                bluetoothClient = fakeBle,
                ioDispatcher = Dispatchers.Unconfined,
                mainDispatcher = Dispatchers.Unconfined,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

        repo.pairWithBluetooth("11:22:33:44:55:66", "Galaxy Book", "654321") { succeeded = true }

        val ui = repo.state.value
        assertFalse(ui.isRefreshing)
        assertFalse(ui.isPaired)
        assertEquals("", ui.hostId)
        assertEquals("", ui.bluetoothDeviceAddress)
        assertEquals("", ui.bluetoothHostLabel)
        assertNotNull(ui.bluetoothError)
        assertFalse(succeeded)

        val persisted = store.load()
        assertFalse(persisted.isPaired)
        assertEquals("", persisted.bluetoothDeviceAddress)
        assertEquals("", persisted.hostId)
        repo.close()
    }

    @Test
    fun concurrentSavesAcrossInstancesGenerateSingleKeyWithoutCorruptingToken() {
        context
            .getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
            .edit()
            .clear()
            .commit()
        val keyStore = InMemoryKeyStore(createDelayMs = 25L)
        val vaultA = keyStore.newVault(context)
        val vaultB = keyStore.newVault(context)

        val workerCount = 8
        val expectedTokens = (0 until workerCount).map { "token-concurrent-$it" }.toSet()
        val startLatch = CountDownLatch(1)
        val doneLatch = CountDownLatch(workerCount)
        val errors = CopyOnWriteArrayList<Throwable>()
        val pool = Executors.newFixedThreadPool(workerCount)

        try {
            for (i in 0 until workerCount) {
                val vault = if (i % 2 == 0) vaultA else vaultB
                val token = "token-concurrent-$i"
                pool.execute {
                    try {
                        assertTrue(startLatch.await(5, TimeUnit.SECONDS))
                        vault.saveToken(token)
                    } catch (t: Throwable) {
                        errors.add(t)
                    } finally {
                        doneLatch.countDown()
                    }
                }
            }
            startLatch.countDown()
            assertTrue("Timed out waiting for concurrent saves", doneLatch.await(15, TimeUnit.SECONDS))
        } finally {
            pool.shutdownNow()
        }

        assertTrue("Unexpected errors during concurrent saves: $errors", errors.isEmpty())
        assertEquals(1, keyStore.createCount.get())
        assertEquals(1, keyStore.maxConcurrentOps.get())

        val tokenFromA = vaultA.readToken()
        val tokenFromB = vaultB.readToken()
        assertNotNull(tokenFromA)
        assertEquals(tokenFromA, tokenFromB)
        assertTrue("Unexpected token value: $tokenFromA", tokenFromA in expectedTokens)
    }

    @Test
    fun concurrentSaveReadAndClearAcrossInstancesStaySerializedAndConsistent() {
        context
            .getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
            .edit()
            .clear()
            .commit()
        val keyStore = InMemoryKeyStore(createDelayMs = 2L)
        val vaultA = keyStore.newVault(context)
        val vaultB = keyStore.newVault(context)

        val validTokens = (0 until 40).map { "token-mix-$it" }.toSet()
        val startLatch = CountDownLatch(1)
        val doneLatch = CountDownLatch(6)
        val errors = CopyOnWriteArrayList<Throwable>()
        val observedTokens = CopyOnWriteArrayList<String>()
        val pool = Executors.newFixedThreadPool(6)

        try {
            // Two writers across two separate KeystoreSecretVault instances
            for (writer in 0 until 2) {
                val vault = if (writer == 0) vaultA else vaultB
                pool.execute {
                    try {
                        assertTrue(startLatch.await(5, TimeUnit.SECONDS))
                        for (i in 0 until 20) {
                            vault.saveToken("token-mix-${writer * 20 + i}")
                        }
                    } catch (t: Throwable) {
                        errors.add(t)
                    } finally {
                        doneLatch.countDown()
                    }
                }
            }
            // Two readers across two separate KeystoreSecretVault instances
            for (reader in 0 until 2) {
                val vault = if (reader == 0) vaultA else vaultB
                pool.execute {
                    try {
                        assertTrue(startLatch.await(5, TimeUnit.SECONDS))
                        repeat(40) {
                            vault.readToken()?.let { observedTokens.add(it) }
                        }
                    } catch (t: Throwable) {
                        errors.add(t)
                    } finally {
                        doneLatch.countDown()
                    }
                }
            }
            // Two clearers across two separate KeystoreSecretVault instances
            for (clearer in 0 until 2) {
                val vault = if (clearer == 0) vaultA else vaultB
                pool.execute {
                    try {
                        assertTrue(startLatch.await(5, TimeUnit.SECONDS))
                        repeat(15) {
                            vault.clear()
                        }
                    } catch (t: Throwable) {
                        errors.add(t)
                    } finally {
                        doneLatch.countDown()
                    }
                }
            }

            startLatch.countDown()
            assertTrue("Timed out waiting for concurrent operations", doneLatch.await(20, TimeUnit.SECONDS))
        } finally {
            pool.shutdownNow()
        }

        assertTrue("Unexpected errors during concurrent operations: $errors", errors.isEmpty())
        assertEquals(1, keyStore.maxConcurrentOps.get())
        assertTrue(
            "Observed corrupted token(s): ${observedTokens.filterNot { it in validTokens }}",
            observedTokens.all { it in validTokens },
        )

        // Vault remains fully consistent across both instances after concurrent stress
        vaultA.saveToken("final-consistent-token")
        assertEquals("final-consistent-token", vaultB.readToken())
        vaultB.clear()
        assertNull(vaultA.readToken())
    }

    @Test
    fun readReturnsNullWhenKeystoreEntryIsInvalidated() {
        context
            .getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
            .edit()
            .clear()
            .commit()
        val keyStore = InMemoryKeyStore()
        val vault = keyStore.newVault(context)

        vault.saveToken("secret-before-invalidation")
        assertEquals("secret-before-invalidation", vault.readToken())

        // Simulate OS invalidating / rotating the keystore key
        keyStore.invalidateKey()
        assertNull(vault.readToken())

        val prefs = context.getSharedPreferences("companion_vault", Context.MODE_PRIVATE)
        assertFalse(prefs.contains("fallback_token"))
    }

    private class InMemoryKeyStore(
        private val createDelayMs: Long = 0L,
    ) {
        private val currentKey = AtomicReference<SecretKey?>(null)
        private val activeOps = AtomicInteger(0)
        val maxConcurrentOps = AtomicInteger(0)
        val createCount = AtomicInteger(0)

        fun newVault(context: Context): KeystoreSecretVault =
            KeystoreSecretVault(
                context = context,
                lookupKey = { trackConcurrency { currentKey.get() } },
                createKey = {
                    trackConcurrency {
                        if (createDelayMs > 0L) {
                            Thread.sleep(createDelayMs)
                        }
                        createCount.incrementAndGet()
                        generateAesKey().also { currentKey.set(it) }
                    }
                },
                deleteKey = { trackConcurrency { currentKey.set(null) } },
            )

        fun invalidateKey() {
            currentKey.set(generateAesKey())
        }

        private fun <T> trackConcurrency(block: () -> T): T {
            val active = activeOps.incrementAndGet()
            maxConcurrentOps.accumulateAndGet(active, ::maxOf)
            try {
                return block()
            } finally {
                activeOps.decrementAndGet()
            }
        }

        private fun generateAesKey(): SecretKey = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
    }
}
