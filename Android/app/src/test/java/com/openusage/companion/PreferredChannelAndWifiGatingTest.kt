package com.openusage.companion

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import androidx.test.core.app.ApplicationProvider
import androidx.work.ListenableWorker
import androidx.work.testing.TestListenableWorkerBuilder
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.CompanionSnapshotFetcher
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.SnapshotFetchOutcome
import com.openusage.companion.data.SnapshotFetchRequest
import com.openusage.companion.data.TransportMode
import com.openusage.companion.data.isWifiTransportActive
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.LanCompanionProtocol
import com.openusage.companion.network.LanTransport
import com.openusage.companion.security.SecretVault
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowNetworkCapabilities
import java.io.IOException
import java.security.SecureRandom
import java.time.Instant
import java.util.Base64
import java.util.Collections
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class PreferredChannelAndWifiGatingTest {
    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    @After
    fun tearDown() {
        CompanionRefreshWorker.resetDependencyProvider()
    }

    private fun readAsset(path: String): String =
        context.assets
            .open(path)
            .bufferedReader(Charsets.UTF_8)
            .use { it.readText() }

    private class InMemoryVault(
        private var tailscaleToken: String? = "tailscale-token-0123456789",
        private var bluetoothToken: String? = "bluetooth-token-0123456789",
    ) : SecretVault {
        override fun saveToken(token: String) {
            tailscaleToken = token
        }

        override fun readToken(): String? = tailscaleToken

        override fun saveBluetoothToken(token: String) {
            bluetoothToken = token
        }

        override fun readBluetoothToken(): String? = bluetoothToken

        override fun clearBluetoothToken() {
            bluetoothToken = null
        }

        override fun clear() {
            tailscaleToken = null
            bluetoothToken = null
        }
    }

    private fun sealLanReply(
        token: String,
        nonce: String,
        json: String,
    ): ByteArray {
        val key = LanCompanionProtocol.key(token)
        val iv = ByteArray(12).also { SecureRandom().nextBytes(it) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, iv))
        cipher.updateAAD("${LanCompanionProtocol.PROTOCOL}|snapshot|$nonce".toByteArray(Charsets.UTF_8))
        val encrypted = cipher.doFinal(json.toByteArray(Charsets.UTF_8))
        return JSONObject()
            .put("ok", true)
            .put("iv", Base64.getEncoder().encodeToString(iv))
            .put("data", Base64.getEncoder().encodeToString(encrypted))
            .toString()
            .toByteArray(Charsets.UTF_8)
    }

    @Test
    fun sqliteStorePersistsLoadsAndClearsLastReachableChannel() {
        val store = CompanionSqliteStore(context, dbName = "test_last_channel.db").apply { wipeAll() }
        try {
            assertNull(store.load().lastReachableChannel)
            assertNull(store.loadLastReachableChannel())

            for (channel in listOf(ActiveChannel.WIFI, ActiveChannel.BLUETOOTH, ActiveChannel.TAILSCALE)) {
                store.saveLastReachableChannel(channel)
                assertEquals(channel, store.load().lastReachableChannel)
                assertEquals(channel, store.loadLastReachableChannel())
            }

            // saveConfig must preserve lastReachableChannel
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-1",
                favorites = emptyList(),
            )
            assertEquals(ActiveChannel.TAILSCALE, store.load().lastReachableChannel)

            // LAST_READING is never persisted as reachable
            store.saveLastReachableChannel(ActiveChannel.LAST_READING)
            assertNull(store.load().lastReachableChannel)

            // wipeAll clears persisted channel
            store.saveLastReachableChannel(ActiveChannel.WIFI)
            assertEquals(ActiveChannel.WIFI, store.loadLastReachableChannel())
            store.wipeAll()
            assertNull(store.load().lastReachableChannel)
        } finally {
            store.close()
            context.deleteDatabase("test_last_channel.db")
        }
    }

    @Test
    fun autoModePromotesPreferredTailscaleAndSkipsLanAndBleOnSuccess() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val calls = mutableListOf<ActiveChannel>()
            val vault = InMemoryVault()

            val lan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            calls += ActiveChannel.WIFI
                            return null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray {
                            error("LAN should not be called when preferred Tailscale succeeds")
                        }
                    },
                )
            val ble =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            calls += ActiveChannel.BLUETOOTH
                            error("BLE should not be called when preferred Tailscale succeeds")
                        }
                    },
                )
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            calls += ActiveChannel.TAILSCALE
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = api,
                    lanClient = lan,
                    bluetoothClient = ble,
                    isWifiConnected = { true },
                )

            val outcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.TAILSCALE,
                    ),
                )

            assertTrue(outcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (outcome as SnapshotFetchOutcome.Success).channel)
            assertEquals(listOf(ActiveChannel.TAILSCALE), calls)
        }

    @Test
    fun autoModeFallsBackInStandardOrderAndPreservesRevocationPrecedenceWhenPreferredFails() =
        runBlocking {
            val calls = Collections.synchronizedList(mutableListOf<ActiveChannel>())
            val vault = InMemoryVault()

            val lan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            calls += ActiveChannel.WIFI
                            return null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("unreachable")
                    },
                )
            val ble =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            calls += ActiveChannel.BLUETOOTH
                            throw IOException("BLE out of range")
                        }
                    },
                )
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            calls += ActiveChannel.TAILSCALE
                            return HttpResponseData(401, """{"error":"unauthorized"}""")
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = api,
                    lanClient = lan,
                    bluetoothClient = ble,
                    isWifiConnected = { true },
                )

            val outcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.TAILSCALE,
                    ),
                )

            val recordedCalls = synchronized(calls) { calls.toList() }
            assertEquals(ActiveChannel.TAILSCALE, recordedCalls.firstOrNull())
            assertEquals(
                setOf(ActiveChannel.TAILSCALE, ActiveChannel.WIFI, ActiveChannel.BLUETOOTH),
                recordedCalls.toSet(),
            )
            assertEquals(3, recordedCalls.size)
            assertTrue(outcome is SnapshotFetchOutcome.Failure)
            val failure = outcome as SnapshotFetchOutcome.Failure
            assertEquals(ConnectionIssue.Revoked(ActiveChannel.TAILSCALE), failure.issue)
            assertEquals("BLE out of range", failure.bluetoothError)
        }

    @Test
    fun preferredChannelIsIgnoredForExplicitModesLastReadingAndDisallowedBluetooth() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val calls = Collections.synchronizedList(mutableListOf<ActiveChannel>())
            val vault = InMemoryVault()

            val lan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            calls += ActiveChannel.WIFI
                            return null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("unreachable")
                    },
                )
            val ble =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            calls += ActiveChannel.BLUETOOTH
                            throw IOException("BLE fail")
                        }
                    },
                )
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            calls += ActiveChannel.TAILSCALE
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = api,
                    lanClient = lan,
                    bluetoothClient = ble,
                    isWifiConnected = { true },
                )

            // Explicit WIFI mode ignores preferredChannel = TAILSCALE
            calls.clear()
            val wifiOnly =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.WIFI,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.TAILSCALE,
                    ),
                )
            assertTrue(wifiOnly is SnapshotFetchOutcome.Failure)
            assertEquals(listOf(ActiveChannel.WIFI), synchronized(calls) { calls.toList() })

            // LAST_READING preferredChannel starts with WIFI and hedges to BLUETOOTH/TAILSCALE
            calls.clear()
            val lastReadingPref =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.LAST_READING,
                    ),
                )
            assertTrue(lastReadingPref is SnapshotFetchOutcome.Success)
            val lastReadingCalls = synchronized(calls) { calls.toList() }
            assertEquals(ActiveChannel.WIFI, lastReadingCalls.firstOrNull())
            assertTrue(ActiveChannel.TAILSCALE in lastReadingCalls)

            // BLUETOOTH preferredChannel with allowBluetooth = false skips BLE and uses [WIFI, TAILSCALE]
            calls.clear()
            val bgNoBle =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = false,
                        preferredChannel = ActiveChannel.BLUETOOTH,
                    ),
                )
            assertTrue(bgNoBle is SnapshotFetchOutcome.Success)
            assertEquals(listOf(ActiveChannel.WIFI, ActiveChannel.TAILSCALE), synchronized(calls) { calls.toList() })
        }

    @Test
    fun autoModeSkipsLanWhenOffWifiWhileManualWifiModeStillProbesLan() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val calls = mutableListOf<ActiveChannel>()
            val vault = InMemoryVault()

            val lan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            calls += ActiveChannel.WIFI
                            return null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("unreachable")
                    },
                )
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            calls += ActiveChannel.TAILSCALE
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = api,
                    lanClient = lan,
                    bluetoothClient = null,
                    isWifiConnected = { false },
                )

            // AUTO skips WIFI even if preferredChannel was WIFI
            val autoOutcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = false,
                        preferredChannel = ActiveChannel.WIFI,
                    ),
                )
            assertTrue(autoOutcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (autoOutcome as SnapshotFetchOutcome.Success).channel)
            assertEquals(listOf(ActiveChannel.TAILSCALE), calls)

            // Manual WIFI mode still runs LAN for clear diagnostics
            calls.clear()
            val manualWifi =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "",
                        transportMode = TransportMode.WIFI,
                        allowBluetooth = false,
                    ),
                )
            assertTrue(manualWifi is SnapshotFetchOutcome.Failure)
            assertEquals(listOf(ActiveChannel.WIFI), calls)
            assertEquals(
                ConnectionIssue.TransportError(ActiveChannel.WIFI, "PC não encontrado na rede Wi-Fi local."),
                (manualWifi as SnapshotFetchOutcome.Failure).issue,
            )

            // AUTO with LAN-only credentials off Wi-Fi returns WIFI TransportError (not UnpairedTransportMode)
            calls.clear()
            val lanOnlyOutcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = false,
                    ),
                )
            assertTrue(lanOnlyOutcome is SnapshotFetchOutcome.Failure)
            assertTrue(calls.isEmpty())
            val lanOnlyIssue = (lanOnlyOutcome as SnapshotFetchOutcome.Failure).issue
            assertTrue(lanOnlyIssue is ConnectionIssue.TransportError)
            assertEquals(ActiveChannel.WIFI, (lanOnlyIssue as ConnectionIssue.TransportError).channel)
        }

    @Test
    fun connectivityManagerHelperDetectsActiveWifiTransport() {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        assertNotNull(cm)
        val shadowCm = shadowOf(cm)
        val activeNetwork = cm.activeNetwork
        assertNotNull(activeNetwork)

        val wifiCaps = ShadowNetworkCapabilities.newInstance()
        shadowOf(wifiCaps).addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
        shadowCm.setNetworkCapabilities(activeNetwork, wifiCaps)
        assertTrue(isWifiTransportActive(context))

        val cellCaps = ShadowNetworkCapabilities.newInstance()
        shadowOf(cellCaps).addTransportType(NetworkCapabilities.TRANSPORT_CELLULAR)
        shadowCm.setNetworkCapabilities(activeNetwork, cellCaps)
        assertFalse(isWifiTransportActive(context))

        shadowCm.setDefaultNetworkActive(false)
        shadowCm.setActiveNetworkInfo(null)
        shadowCm.setNetworkCapabilities(activeNetwork, null)
        assertFalse(isWifiTransportActive(context))
    }

    @Test
    fun repositoryAndWorkerPersistAndReuseLastReachableChannel() =
        runBlocking {
            val store = CompanionSqliteStore(context, dbName = "test_repo_worker_channel.db").apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val bleToken = "ble-token-0123456789abcdef"
            val tsToken = "ts-token-0123456789abcdef"
            val hostId = "host-dual"

            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = hostId,
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Galaxy Book",
                transportMode = TransportMode.AUTO,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(tailscaleToken = tsToken, bluetoothToken = bleToken)

            var lanCalls = 0
            var bleCalls = 0
            var tsCalls = 0
            var lanOnline = false
            var tsOnline = true

            val lanClient =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            lanCalls++
                            return if (lanOnline) "192.168.1.50" else null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray {
                            val req = JSONObject(String(request, Charsets.UTF_8))
                            return sealLanReply(bleToken, req.getString("nonce"), validJson)
                        }
                    },
                )
            val bleClient =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            bleCalls++
                            throw IOException("out of range")
                        }
                    },
                )
            val apiClient =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            tsCalls++
                            if (!tsOnline) throw IOException("tailscale offline")
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = apiClient,
                    fixtureReader = ::readAsset,
                    bluetoothClient = bleClient,
                    lanClient = lanClient,
                    clock = { Instant.parse("2026-12-01T12:41:00Z") },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                    isWifiConnected = { true },
                )

            try {
                // First refresh: no preferred channel yet -> tries LAN (fail), BLE (fail), Tailscale (success)
                repo.refreshNowForTest()
                assertEquals(ActiveChannel.TAILSCALE, repo.state.value.activeChannel)
                assertEquals(ActiveChannel.TAILSCALE, store.loadLastReachableChannel())
                assertEquals(1, lanCalls)
                assertEquals(1, bleCalls)
                assertEquals(1, tsCalls)

                // Second foreground refresh: Tailscale is preferred -> zero LAN or BLE calls
                repo.refreshNowForTest()
                assertEquals(ActiveChannel.TAILSCALE, repo.state.value.activeChannel)
                assertEquals(1, lanCalls)
                assertEquals(1, bleCalls)
                assertEquals(2, tsCalls)

                // Background worker shares persisted TAILSCALE -> zero LAN calls
                CompanionRefreshWorker.dependencyProvider = { appCtx ->
                    CompanionRefreshWorker.Dependencies(
                        store = CompanionSqliteStore(appCtx, dbName = "test_repo_worker_channel.db"),
                        fetcher =
                            CompanionSnapshotFetcher(
                                vault = vault,
                                api = apiClient,
                                lanClient = lanClient,
                                bluetoothClient = null,
                                isWifiConnected = { true },
                            ),
                        clock = { Instant.parse("2026-12-01T12:42:00Z") },
                        hasNotificationPermission = { false },
                        postAlerts = { _, _ -> },
                        updateWidgets = {},
                    )
                }
                val worker = TestListenableWorkerBuilder<CompanionRefreshWorker>(context).build()
                assertEquals(ListenableWorker.Result.success(), worker.doWork())
                assertEquals(1, lanCalls)
                assertEquals(3, tsCalls)
                assertEquals(ActiveChannel.TAILSCALE, store.loadLastReachableChannel())

                // Returning home: Tailscale fails, LAN succeeds -> worker persists WIFI as new last reachable channel
                tsOnline = false
                lanOnline = true
                val workerHome = TestListenableWorkerBuilder<CompanionRefreshWorker>(context).build()
                assertEquals(ListenableWorker.Result.success(), workerHome.doWork())
                assertEquals(ActiveChannel.WIFI, store.loadLastReachableChannel())
                assertEquals(2, lanCalls)

                // Clearing Bluetooth pairing when BLUETOOTH was persisted clears it
                store.saveLastReachableChannel(ActiveChannel.BLUETOOTH)
                repo.clearBluetoothPairing()
                assertNull(store.loadLastReachableChannel())

                // Unpair clears persisted channel
                store.saveLastReachableChannel(ActiveChannel.WIFI)
                repo.disconnectAndClearLocalData()
                assertNull(store.loadLastReachableChannel())
            } finally {
                repo.close()
                context.deleteDatabase("test_repo_worker_channel.db")
            }
        }

    @Test
    fun timingRegressionPreferredTailscaleAvoidsLanAndBleTimeoutDelay() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val vault = InMemoryVault()

            val slowLan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? {
                            Thread.sleep(250)
                            return null
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("timeout")
                    },
                )
            val slowBle =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            delay(350)
                            throw IOException("BLE timeout")
                        }
                    },
                )
            val fastTailscale =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            Thread.sleep(15)
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = fastTailscale,
                    lanClient = slowLan,
                    bluetoothClient = slowBle,
                    isWifiConnected = { true },
                    hedgeDelayMs = 100L,
                )

            val coldStart = System.nanoTime()
            val coldOutcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = null,
                    ),
                )
            val coldElapsedMs = (System.nanoTime() - coldStart) / 1_000_000L

            val warmStart = System.nanoTime()
            val warmOutcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.TAILSCALE,
                    ),
                )
            val warmElapsedMs = (System.nanoTime() - warmStart) / 1_000_000L

            assertTrue(coldOutcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (coldOutcome as SnapshotFetchOutcome.Success).channel)
            assertTrue(warmOutcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (warmOutcome as SnapshotFetchOutcome.Success).channel)
            assertTrue("Hedged cold failover should beat LAN + BLE sequential timeouts (was ${coldElapsedMs}ms)", coldElapsedMs < 250L)
            assertTrue("Preferred Tailscale should avoid LAN + BLE delays (was ${warmElapsedMs}ms)", warmElapsedMs < 200L)
        }

    @Test
    fun timingRegressionStalledPreferredTailscaleFailsOverToLanViaHedge() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val bleToken = "bluetooth-token-0123456789"
            val vault = InMemoryVault(bluetoothToken = bleToken)

            val fastLan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String {
                            Thread.sleep(15)
                            return "192.168.1.50"
                        }

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray {
                            val req = JSONObject(String(request, Charsets.UTF_8))
                            return sealLanReply(bleToken, req.getString("nonce"), validJson)
                        }
                    },
                )
            val slowBle =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            delay(1_200)
                            throw IOException("BLE timeout")
                        }
                    },
                )
            val stalledTailscale =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            Thread.sleep(1_200)
                            throw IOException("Tailscale timeout")
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = stalledTailscale,
                    lanClient = fastLan,
                    bluetoothClient = slowBle,
                    isWifiConnected = { true },
                    hedgeDelayMs = 100L,
                )

            val start = System.nanoTime()
            val outcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.TAILSCALE,
                    ),
                )
            val elapsedMs = (System.nanoTime() - start) / 1_000_000L

            assertTrue(outcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.WIFI, (outcome as SnapshotFetchOutcome.Success).channel)
            assertTrue(
                "Hedged failover from stalled Tailscale to LAN should complete under 300ms (was ${elapsedMs}ms)",
                elapsedMs < 300L,
            )
        }

    @Test
    fun hedgedFailoverCancelsSlowBluetoothGattWhenTailscaleWins() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val vault = InMemoryVault()
            val bleStarted = CountDownLatch(1)
            val bleCancelled = AtomicBoolean(false)
            val bleCancelledLatch = CountDownLatch(1)

            val failingLan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? = null

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("unreachable")
                    },
                )
            val slowBle =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            bleStarted.countDown()
                            try {
                                delay(5_000)
                                throw IOException("BLE timeout")
                            } catch (e: CancellationException) {
                                bleCancelled.set(true)
                                bleCancelledLatch.countDown()
                                throw e
                            }
                        }
                    },
                )
            val winningTailscale =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            bleStarted.await(1, TimeUnit.SECONDS)
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = winningTailscale,
                    lanClient = failingLan,
                    bluetoothClient = slowBle,
                    isWifiConnected = { true },
                    hedgeDelayMs = 100L,
                )

            val outcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = true,
                        preferredChannel = ActiveChannel.WIFI,
                    ),
                )

            assertTrue(outcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (outcome as SnapshotFetchOutcome.Success).channel)
            assertTrue("BLE GATT exchange should have started before Tailscale won", bleStarted.count == 0L)
            assertTrue(
                "Slow BLE GATT coroutine should receive CancellationException when Tailscale wins",
                bleCancelledLatch.await(1, TimeUnit.SECONDS) && bleCancelled.get(),
            )
        }

    @Test
    fun earlyPrimaryFailureLaunchesFallbacksWithoutWaitingForHedgeDelay() =
        runBlocking {
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val vault = InMemoryVault()

            val immediateFailLan =
                LanCompanionClient(
                    object : LanTransport {
                        override fun discover(
                            hostId: String,
                            timeoutMs: Int,
                        ): String? = null

                        override fun exchange(
                            address: String,
                            request: ByteArray,
                            timeoutMs: Int,
                        ): ByteArray = throw IOException("unreachable")
                    },
                )
            val fastTailscale =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            Thread.sleep(10)
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            val fetcher =
                CompanionSnapshotFetcher(
                    vault = vault,
                    api = fastTailscale,
                    lanClient = immediateFailLan,
                    bluetoothClient = null,
                    isWifiConnected = { true },
                    hedgeDelayMs = 2_000L,
                )

            val start = System.nanoTime()
            val outcome =
                fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = "https://pc.tailnet.ts.net",
                        hostId = "host-1",
                        bluetoothDeviceAddress = "",
                        transportMode = TransportMode.AUTO,
                        allowBluetooth = false,
                        preferredChannel = ActiveChannel.WIFI,
                    ),
                )
            val elapsedMs = (System.nanoTime() - start) / 1_000_000L

            assertTrue(outcome is SnapshotFetchOutcome.Success)
            assertEquals(ActiveChannel.TAILSCALE, (outcome as SnapshotFetchOutcome.Success).channel)
            assertTrue(
                "Early primary failure should launch fallbacks immediately without waiting for 2000ms hedgeDelayMs (was ${elapsedMs}ms)",
                elapsedMs < 300L,
            )
        }
}
