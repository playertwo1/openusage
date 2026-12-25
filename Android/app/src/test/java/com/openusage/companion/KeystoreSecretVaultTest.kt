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
}
