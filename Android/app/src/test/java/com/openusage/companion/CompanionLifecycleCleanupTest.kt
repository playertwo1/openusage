package com.openusage.companion

import android.content.Context
import androidx.lifecycle.ViewModelStore
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.CompanionRepository
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionViewModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class CompanionLifecycleCleanupTest {
    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    private class InMemoryVault(
        initialToken: String? = null,
        initialBluetoothToken: String? = null,
    ) : SecretVault {
        @Volatile
        private var token: String? = initialToken

        @Volatile
        private var bluetoothToken: String? = initialBluetoothToken

        override fun saveToken(token: String) {
            this.token = token
        }

        override fun readToken(): String? = token

        override fun saveBluetoothToken(token: String) {
            this.bluetoothToken = token
        }

        override fun readBluetoothToken(): String? = bluetoothToken

        override fun clearBluetoothToken() {
            bluetoothToken = null
        }

        override fun clear() {
            token = null
            bluetoothToken = null
        }
    }

    private fun validLowRemainingSnapshotJson(): String =
        """
        {
          "schemaVersion": 1,
          "generatedAt": "2026-12-01T12:41:00Z",
          "accounts": [
            {
              "accountId": "cl-1",
              "provider": "claude",
              "label": "Conta 1",
              "limits": [
                {
                  "metricId": "session",
                  "kind": "session",
                  "label": "Session",
                  "usedPercent": 85,
                  "observedAt": "2026-12-01T12:40:00Z",
                  "resetsAt": "2026-12-01T15:00:00Z",
                  "windowId": "session:20261201T1500Z",
                  "status": "current"
                }
              ]
            }
          ]
        }
        """.trimIndent()

    private fun newCleanStore(dbName: String): CompanionSqliteStore {
        context.deleteDatabase(dbName)
        return CompanionSqliteStore(context, dbName = dbName)
    }

    private fun seedPairedTailscaleConfig(store: CompanionSqliteStore) {
        store.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = "https://pc.tailnet.ts.net",
            hostId = "host-1",
            bluetoothDeviceAddress = "",
            bluetoothHostLabel = "",
            transportMode = TransportMode.TAILSCALE,
            alertsEnabled = true,
            enable5hWindow = true,
            enableWeeklyWindow = true,
            enabledRemainingBands = AlertBand.entries.toSet(),
            favorites = emptyList(),
        )
    }

    private fun fixtureReader(): (String) -> String =
        { path ->
            context.assets
                .open(path)
                .bufferedReader(Charsets.UTF_8)
                .use { it.readText() }
        }

    @Test
    fun viewModelOnClearedCallsRepositoryClose() {
        val closeCalls = AtomicInteger(0)
        val fakeRepo =
            object : CompanionRepository {
                override val state: StateFlow<CompanionUiState> = MutableStateFlow(CompanionUiState())

                override fun selectScenario(scenario: SimulationScenario) {}

                override fun pairWithHost(
                    rawUrl: String,
                    rawCode: String,
                    onSuccess: () -> Unit,
                ): Boolean = false

                override fun disconnectAndClearLocalData() {}

                override fun retryConnection() {}

                override fun refreshOnForeground() {}

                override fun updateAlertsEnabled(enabled: Boolean) {}

                override fun updateAlertWindow(
                    window: AlertWindow,
                    enabled: Boolean,
                ) {}

                override fun updateAlertBand(
                    band: AlertBand,
                    enabled: Boolean,
                ) {}

                override fun updateNotificationPermission(granted: Boolean) {}

                override fun addOrReplaceFavorite(
                    candidate: FavoriteMetricRef,
                    replaceIndex: Int?,
                ) {}

                override fun removeFavorite(target: FavoriteMetricRef) {}

                override fun moveFavorite(
                    fromIndex: Int,
                    toIndex: Int,
                ) {}

                override fun notifyMissingAccountRedirect() {}

                override fun clearNotice() {}

                override fun close() {
                    closeCalls.incrementAndGet()
                }
            }

        val viewModel = CompanionViewModel(fakeRepo)
        val store = ViewModelStore()
        store.put("companion", viewModel)
        assertEquals(0, closeCalls.get())

        store.clear()
        assertEquals(1, closeCalls.get())
    }

    @Test
    fun liveRepositoryCloseCancelsScopeClosesSqliteStoreAndIsIdempotent() {
        val sqliteStore = newCleanStore("companion_lifecycle_cleanup_test.db")
        val openDb = sqliteStore.writableDatabase
        assertTrue(openDb.isOpen)

        val vault = InMemoryVault()
        val api =
            CompanionApiClient(
                object : CompanionTransport {
                    override fun execute(
                        method: String,
                        url: String,
                        bearerToken: String?,
                        jsonBody: String?,
                    ): HttpResponseData = HttpResponseData(503, "")
                },
            )
        val repo =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = sqliteStore,
                vault = vault,
                api = api,
                fixtureReader = fixtureReader(),
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

        assertTrue(repo.isScopeActive)
        assertTrue(openDb.isOpen)

        repo.close()
        assertFalse(repo.isScopeActive)
        assertFalse(openDb.isOpen)

        // Calling close() a second time must be safe and idempotent.
        repo.close()
        assertFalse(repo.isScopeActive)
        assertFalse(openDb.isOpen)
    }

    @Test
    fun disconnectDuringRefreshSuccessDoesNotMutateStateStoreOrAlerts() =
        runBlocking {
            val sqliteStore = newCleanStore("companion_disconnect_refresh_success.db")
            seedPairedTailscaleConfig(sqliteStore)
            val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
            val fetchStarted = CountDownLatch(1)
            val releaseFetch = CountDownLatch(1)
            val notifiedAlerts = CopyOnWriteArrayList<LocalAlertRecord>()

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            fetchStarted.countDown()
                            assertTrue(releaseFetch.await(5, TimeUnit.SECONDS))
                            return HttpResponseData(200, validLowRemainingSnapshotJson())
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = sqliteStore,
                    vault = vault,
                    api = api,
                    fixtureReader = fixtureReader(),
                    clock = { Instant.parse("2026-12-01T12:41:30Z") },
                    ioDispatcher = Dispatchers.IO,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = { notifiedAlerts.addAll(it) },
                    updateWidgets = {},
                )

            try {
                val refreshJob = async(Dispatchers.IO) { repo.refreshNowForTest() }
                assertTrue(fetchStarted.await(5, TimeUnit.SECONDS))
                assertTrue(repo.state.value.isRefreshing)

                repo.disconnectAndClearLocalData()
                assertTrue(repo.isScopeActive)
                assertFalse(repo.state.value.isPaired)
                assertFalse(repo.state.value.isRefreshing)

                releaseFetch.countDown()
                refreshJob.await()

                val state = repo.state.value
                assertTrue(repo.isScopeActive)
                assertFalse(state.isPaired)
                assertFalse(state.connectionOnline)
                assertNull(state.snapshot)
                assertEquals(false, state.hasTailscaleToken)
                assertTrue(state.alertHistory.isEmpty())
                assertTrue(notifiedAlerts.isEmpty())
                assertNull(vault.readToken())

                val persisted = sqliteStore.load()
                assertFalse(persisted.isPaired)
                assertNull(persisted.lastSnapshotJson)
                assertTrue(persisted.alertHistory.isEmpty())
                assertTrue(persisted.windowStates.isEmpty())
            } finally {
                releaseFetch.countDown()
                repo.close()
            }
        }

    @Test
    fun disconnectDuringRefreshFailureDoesNotWriteErrorOrTokenFlags() =
        runBlocking {
            val sqliteStore = newCleanStore("companion_disconnect_refresh_failure.db")
            seedPairedTailscaleConfig(sqliteStore)
            val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
            val fetchStarted = CountDownLatch(1)
            val releaseFetch = CountDownLatch(1)
            val fetchCompleted = CountDownLatch(1)

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            fetchStarted.countDown()
                            assertTrue(releaseFetch.await(5, TimeUnit.SECONDS))
                            fetchCompleted.countDown()
                            return HttpResponseData(401, "")
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = sqliteStore,
                    vault = vault,
                    api = api,
                    fixtureReader = fixtureReader(),
                    clock = { Instant.parse("2026-12-01T12:41:30Z") },
                    ioDispatcher = Dispatchers.IO,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            try {
                repo.retryConnection()
                assertTrue(fetchStarted.await(5, TimeUnit.SECONDS))

                repo.disconnectAndClearLocalData()
                releaseFetch.countDown()
                assertTrue(fetchCompleted.await(5, TimeUnit.SECONDS))
                // Allow post-transport cleanup on ioDispatcher to settle.
                Thread.sleep(100)

                val state = repo.state.value
                assertTrue(repo.isScopeActive)
                assertFalse(state.isPaired)
                assertFalse(state.isRefreshing)
                assertNull(state.connectionIssue)
                assertNull(state.bluetoothError)
                assertEquals(false, state.hasTailscaleToken)
                assertEquals(false, state.hasBluetoothToken)
                assertEquals(false, state.hasLanToken)
                assertNull(vault.readToken())
            } finally {
                releaseFetch.countDown()
                repo.close()
            }
        }

    @Test
    fun disconnectDuringTailscalePairingDoesNotCommitTokenStateWorkOrCallback() =
        runBlocking {
            val sqliteStore = newCleanStore("companion_disconnect_tailscale_pair.db")
            val vault = InMemoryVault()
            val pairStarted = CountDownLatch(1)
            val releasePair = CountDownLatch(1)
            val pairCompleted = CountDownLatch(1)
            val scheduleWorkCalls = AtomicInteger(0)
            val onSuccessCalls = AtomicInteger(0)

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            pairStarted.countDown()
                            assertTrue(releasePair.await(5, TimeUnit.SECONDS))
                            pairCompleted.countDown()
                            return HttpResponseData(
                                200,
                                """{"token":"tailscale-late-token-1234567890","hostId":"host-late-1"}""",
                            )
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = sqliteStore,
                    vault = vault,
                    api = api,
                    fixtureReader = fixtureReader(),
                    ioDispatcher = Dispatchers.IO,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = { scheduleWorkCalls.incrementAndGet() },
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            try {
                repo.pairWithHost("https://pc.tailnet.ts.net", "ABCD-1234") {
                    onSuccessCalls.incrementAndGet()
                }
                assertTrue(pairStarted.await(5, TimeUnit.SECONDS))

                repo.disconnectAndClearLocalData()
                releasePair.countDown()
                assertTrue(pairCompleted.await(5, TimeUnit.SECONDS))
                Thread.sleep(100)

                val state = repo.state.value
                assertTrue(repo.isScopeActive)
                assertFalse(state.isPaired)
                assertFalse(state.isRefreshing)
                assertEquals("", state.hostUrl)
                assertEquals("", state.hostId)
                assertEquals(false, state.hasTailscaleToken)
                assertNull(vault.readToken())
                assertFalse(sqliteStore.load().isPaired)
                assertEquals(0, scheduleWorkCalls.get())
                assertEquals(0, onSuccessCalls.get())
            } finally {
                releasePair.countDown()
                repo.close()
            }
        }

    @Test
    fun disconnectDuringBluetoothPairingCancelsJobAndDoesNotCommitState() =
        runBlocking {
            val sqliteStore = newCleanStore("companion_disconnect_ble_pair.db")
            val vault = InMemoryVault()
            val pairStarted = CountDownLatch(1)
            val pairCancelled = CountDownLatch(1)
            val wasCancelled = AtomicBoolean(false)
            val releasePair = CompletableDeferred<Unit>()
            val scheduleWorkCalls = AtomicInteger(0)
            val onSuccessCalls = AtomicInteger(0)

            val bleTransport =
                object : BluetoothGattTransport {
                    override suspend fun scanForHosts(timeoutMs: Long): List<DiscoveredBluetoothHost> = emptyList()

                    override suspend fun exchange(
                        deviceAddress: String,
                        controlWrite: ByteArray,
                        timeoutMs: Long,
                    ): BluetoothControlExchange {
                        pairStarted.countDown()
                        try {
                            releasePair.await()
                        } catch (e: CancellationException) {
                            wasCancelled.set(true)
                            pairCancelled.countDown()
                            throw e
                        }
                        val payload =
                            """{"ok":true,"token":"ble-late-token-1234567890","hostId":"host-ble-1","deviceId":"dev-1"}"""
                                .toByteArray(Charsets.UTF_8)
                        return BluetoothControlExchange(controlPayload = payload, isEncryptedAndAuthenticated = true)
                    }
                }

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData = HttpResponseData(503, "")
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = sqliteStore,
                    vault = vault,
                    api = api,
                    bluetoothClient = BluetoothCompanionClient(bleTransport),
                    fixtureReader = fixtureReader(),
                    ioDispatcher = Dispatchers.IO,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = { scheduleWorkCalls.incrementAndGet() },
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            try {
                repo.pairWithBluetooth(
                    deviceAddress = "AA:BB:CC:DD:EE:FF",
                    hostLabel = "Notebook Windows",
                    rawCode = "ABCD-1234",
                ) {
                    onSuccessCalls.incrementAndGet()
                }
                assertTrue(pairStarted.await(5, TimeUnit.SECONDS))

                repo.disconnectAndClearLocalData()
                assertTrue(pairCancelled.await(5, TimeUnit.SECONDS))
                assertTrue(wasCancelled.get())

                val state = repo.state.value
                assertTrue(repo.isScopeActive)
                assertFalse(state.isPaired)
                assertFalse(state.isRefreshing)
                assertEquals("", state.bluetoothDeviceAddress)
                assertEquals("", state.hostId)
                assertEquals(false, state.hasBluetoothToken)
                assertNull(vault.readBluetoothToken())
                assertFalse(sqliteStore.load().isPaired)
                assertEquals(0, scheduleWorkCalls.get())
                assertEquals(0, onSuccessCalls.get())
            } finally {
                releasePair.complete(Unit)
                repo.close()
            }
        }

    @Test
    fun sqliteStorePostCloseCallsAreSafeNoOpsAndDoNotReopenDatabase() {
        val sqliteStore = newCleanStore("companion_post_close_guard.db")
        val openDb = sqliteStore.writableDatabase
        assertTrue(openDb.isOpen)

        sqliteStore.saveLastLanHostAddress("host-1", "192.168.1.50")
        assertEquals("192.168.1.50", sqliteStore.loadLastLanHostAddress("host-1"))

        sqliteStore.close()
        assertFalse(openDb.isOpen)

        // Post-close calls must not throw or reopen SQLite.
        sqliteStore.saveLastLanHostAddress("host-1", "192.168.1.99")
        assertNull(sqliteStore.loadLastLanHostAddress("host-1"))
        sqliteStore.saveSyncHealth(online = false, syncedAt = Instant.parse("2026-12-01T12:00:00Z"))
        assertFalse(sqliteStore.load().isPaired)
        assertFalse(openDb.isOpen)
    }

    @Test
    fun strictHttpsTransportReusesKeepAliveAndAbortsImmediatelyOnCancellation() {
        val acceptedConnections = AtomicInteger(0)
        val stallEntered = CountDownLatch(1)
        val releaseServer = CountDownLatch(1)
        val server = java.net.ServerSocket(0, 5, java.net.InetAddress.getByName("127.0.0.1"))
        val serverThread =
            Thread {
                try {
                    val socket = server.accept()
                    acceptedConnections.incrementAndGet()
                    socket.use { s ->
                        val reader = s.getInputStream().bufferedReader(Charsets.UTF_8)
                        val out = s.getOutputStream()
                        // Handle 2 keep-alive requests on the same TCP connection.
                        repeat(2) {
                            while (true) {
                                val line = reader.readLine() ?: return@use
                                if (line.isEmpty()) break
                            }
                            val body = """{"ok":true}"""
                            val response =
                                "HTTP/1.1 200 OK\r\nContent-Length: ${body.length}\r\nConnection: keep-alive\r\n\r\n$body"
                            out.write(response.toByteArray(Charsets.UTF_8))
                            out.flush()
                        }
                        // 3rd request stalls until test completes.
                        while (true) {
                            val line = reader.readLine() ?: return@use
                            if (line.isEmpty()) break
                        }
                        stallEntered.countDown()
                        releaseServer.await(10, TimeUnit.SECONDS)
                    }
                } catch (_: Exception) {
                    // Expected when test closes server.
                }
            }.apply { start() }

        try {
            val transport =
                com.openusage.companion.network.StrictHttpsTransport(
                    connectTimeoutMs = 5_000,
                    readTimeoutMs = 5_000,
                    allowLoopbackHttpForTests = true,
                )
            val url = "http://127.0.0.1:${server.localPort}/companion/v1/snapshot"

            val r1 = transport.execute("GET", url)
            val r2 = transport.execute("GET", url)
            assertEquals(200, r1.statusCode)
            assertEquals(200, r2.statusCode)
            assertEquals(1, acceptedConnections.get())

            // 3rd request stalls; cancel it immediately via CompanionCallCancellation.
            val cancellation =
                com.openusage.companion.network
                    .CompanionCallCancellation()
            val canceller =
                Thread {
                    if (stallEntered.await(3, TimeUnit.SECONDS)) {
                        cancellation.cancel()
                    }
                }.apply { start() }

            val startNs = System.nanoTime()
            var cancelled = false
            try {
                transport.execute("GET", url, cancellation = cancellation)
            } catch (_: CancellationException) {
                cancelled = true
            }
            val elapsedMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs)
            canceller.join(2_000)

            assertTrue("Expected CancellationException on aborted HTTPS request", cancelled)
            assertTrue("Expected fast cancel (< 2000ms), took ${elapsedMs}ms", elapsedMs < 2_000L)
        } finally {
            releaseServer.countDown()
            runCatching { server.close() }
            serverThread.join(2_000)
        }
    }

    @Test
    fun hedgedFetchCancelsAndJoinsLosingLanProbeBeforeReturning() =
        runBlocking {
            val lanProbeEntered = CountDownLatch(1)
            val lanProbeCancelled = AtomicBoolean(false)
            val lanProbeExited = AtomicBoolean(false)
            val saveAfterReturn = AtomicInteger(0)
            val fetchReturned = AtomicBoolean(false)

            val lanTransport =
                object : com.openusage.companion.network.LanTransport {
                    override fun discover(
                        hostId: String,
                        timeoutMs: Int,
                    ): String? = null

                    override fun discover(
                        hostId: String,
                        timeoutMs: Int,
                        cancellation: com.openusage.companion.network.CompanionCallCancellation?,
                    ): String? {
                        lanProbeEntered.countDown()
                        val gate = CountDownLatch(1)
                        val unregister =
                            cancellation?.onCancel {
                                lanProbeCancelled.set(true)
                                gate.countDown()
                            }
                        try {
                            gate.await(5, TimeUnit.SECONDS)
                            cancellation?.throwIfCancelled()
                            return null
                        } finally {
                            unregister?.invoke()
                            lanProbeExited.set(true)
                        }
                    }

                    override fun exchange(
                        address: String,
                        request: ByteArray,
                        timeoutMs: Int,
                    ): ByteArray = ByteArray(0)
                }

            val lanClient =
                com.openusage.companion.network.LanCompanionClient(
                    transport = lanTransport,
                    saveCachedAddress = { _, _ ->
                        if (fetchReturned.get()) saveAfterReturn.incrementAndGet()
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
                        ): HttpResponseData = HttpResponseData(200, validLowRemainingSnapshotJson())
                    },
                )
            val fetcher =
                com.openusage.companion.data.CompanionSnapshotFetcher(
                    vault = InMemoryVault(initialToken = "tailscale-token-1234567890"),
                    api = api,
                    lanClient = lanClient,
                    isWifiConnected = { true },
                    hedgeDelayMs = 20L,
                )

            try {
                val outcome =
                    fetcher.fetch(
                        com.openusage.companion.data.SnapshotFetchRequest(
                            hostUrl = "https://pc.tailnet.ts.net",
                            hostId = "host-1",
                            bluetoothDeviceAddress = "",
                            transportMode = TransportMode.AUTO,
                            allowBluetooth = false,
                        ),
                    )
                fetchReturned.set(true)

                assertTrue(outcome is com.openusage.companion.data.SnapshotFetchOutcome.Success)
                assertTrue("LAN probe should have been cancelled", lanProbeCancelled.get())
                assertTrue("LAN probe must exit before fetch returns", lanProbeExited.get())
                assertEquals(0, saveAfterReturn.get())
            } finally {
                fetcher.close()
            }
        }
}
