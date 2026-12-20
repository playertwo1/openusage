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
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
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

    private fun validLowRemainingSnapshotJson(): String = """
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

    private fun fixtureReader(): (String) -> String = { path ->
        context.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() }
    }

    @Test
    fun viewModelOnClearedCallsRepositoryClose() {
        val closeCalls = AtomicInteger(0)
        val fakeRepo = object : CompanionRepository {
            override val state: StateFlow<CompanionUiState> = MutableStateFlow(CompanionUiState())
            override fun selectScenario(scenario: SimulationScenario) {}
            override fun pairWithHost(rawUrl: String, rawCode: String, onSuccess: () -> Unit): Boolean = false
            override fun disconnectAndClearLocalData() {}
            override fun retryConnection() {}
            override fun refreshOnForeground() {}
            override fun updateAlertsEnabled(enabled: Boolean) {}
            override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {}
            override fun updateAlertBand(band: AlertBand, enabled: Boolean) {}
            override fun updateNotificationPermission(granted: Boolean) {}
            override fun addOrReplaceFavorite(candidate: FavoriteMetricRef, replaceIndex: Int?) {}
            override fun removeFavorite(target: FavoriteMetricRef) {}
            override fun moveFavorite(fromIndex: Int, toIndex: Int) {}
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
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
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
    fun disconnectDuringRefreshSuccessDoesNotMutateStateStoreOrAlerts() = runBlocking {
        val sqliteStore = newCleanStore("companion_disconnect_refresh_success.db")
        seedPairedTailscaleConfig(sqliteStore)
        val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
        val fetchStarted = CountDownLatch(1)
        val releaseFetch = CountDownLatch(1)
        val notifiedAlerts = CopyOnWriteArrayList<LocalAlertRecord>()

        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData {
                fetchStarted.countDown()
                assertTrue(releaseFetch.await(5, TimeUnit.SECONDS))
                return HttpResponseData(200, validLowRemainingSnapshotJson())
            }
        })

        val repo = LiveCompanionRepository(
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
            repo.awaitPendingPersistenceForTest()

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
    fun disconnectDuringRefreshFailureDoesNotWriteErrorOrTokenFlags() = runBlocking {
        val sqliteStore = newCleanStore("companion_disconnect_refresh_failure.db")
        seedPairedTailscaleConfig(sqliteStore)
        val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
        val fetchStarted = CountDownLatch(1)
        val releaseFetch = CountDownLatch(1)
        val fetchCompleted = CountDownLatch(1)

        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData {
                fetchStarted.countDown()
                assertTrue(releaseFetch.await(5, TimeUnit.SECONDS))
                fetchCompleted.countDown()
                return HttpResponseData(401, "")
            }
        })

        val repo = LiveCompanionRepository(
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
    fun disconnectDuringTailscalePairingDoesNotCommitTokenStateWorkOrCallback() = runBlocking {
        val sqliteStore = newCleanStore("companion_disconnect_tailscale_pair.db")
        val vault = InMemoryVault()
        val pairStarted = CountDownLatch(1)
        val releasePair = CountDownLatch(1)
        val pairCompleted = CountDownLatch(1)
        val scheduleWorkCalls = AtomicInteger(0)
        val onSuccessCalls = AtomicInteger(0)

        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData {
                pairStarted.countDown()
                assertTrue(releasePair.await(5, TimeUnit.SECONDS))
                pairCompleted.countDown()
                return HttpResponseData(
                    200,
                    """{"token":"tailscale-late-token-1234567890","hostId":"host-late-1"}""",
                )
            }
        })

        val repo = LiveCompanionRepository(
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
    fun disconnectDuringBluetoothPairingCancelsJobAndDoesNotCommitState() = runBlocking {
        val sqliteStore = newCleanStore("companion_disconnect_ble_pair.db")
        val vault = InMemoryVault()
        val pairStarted = CountDownLatch(1)
        val pairCancelled = CountDownLatch(1)
        val wasCancelled = AtomicBoolean(false)
        val releasePair = CompletableDeferred<Unit>()
        val scheduleWorkCalls = AtomicInteger(0)
        val onSuccessCalls = AtomicInteger(0)

        val bleTransport = object : BluetoothGattTransport {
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
                val payload = """{"ok":true,"token":"ble-late-token-1234567890","hostId":"host-ble-1","deviceId":"dev-1"}"""
                    .toByteArray(Charsets.UTF_8)
                return BluetoothControlExchange(controlPayload = payload, isEncryptedAndAuthenticated = true)
            }
        }

        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })

        val repo = LiveCompanionRepository(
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
    fun constructorAndUiEventsRunVaultAndSqliteOffCallingThreadInOrder() = runBlocking {
        val callerThread = Thread.currentThread().name
        val sqliteStore = newCleanStore("companion_offload_ordering.db")
        seedPairedTailscaleConfig(sqliteStore)

        val ioThreads = CopyOnWriteArrayList<String>()
        val blockHydration = CountDownLatch(1)
        val hydrationStarted = CountDownLatch(1)
        val vault = object : SecretVault {
            @Volatile private var token: String? = "tailscale-token-1234567890"
            @Volatile private var bleToken: String? = "ble-token-1234567890"

            override fun saveToken(token: String) {
                ioThreads.add(Thread.currentThread().name)
                this.token = token
            }

            override fun readToken(): String? {
                ioThreads.add(Thread.currentThread().name)
                hydrationStarted.countDown()
                blockHydration.await(5, TimeUnit.SECONDS)
                return token
            }

            override fun saveBluetoothToken(token: String) {
                ioThreads.add(Thread.currentThread().name)
                bleToken = token
            }

            override fun readBluetoothToken(): String? {
                ioThreads.add(Thread.currentThread().name)
                return bleToken
            }

            override fun clearBluetoothToken() {
                ioThreads.add(Thread.currentThread().name)
                bleToken = null
            }

            override fun clear() {
                ioThreads.add(Thread.currentThread().name)
                token = null
                bleToken = null
            }
        }

        val executor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "companion-test-io")
        }
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(200, validLowRemainingSnapshotJson())
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = { path ->
                ioThreads.add(Thread.currentThread().name)
                fixtureReader()(path)
            },
            ioDispatcher = executor.asCoroutineDispatcher(),
            mainDispatcher = Dispatchers.Unconfined,
            scheduleWork = {},
            cancelWork = { ioThreads.add(Thread.currentThread().name) },
            notifyAlerts = {},
            updateWidgets = {},
        )

        try {
            // Constructor returned immediately without blocking on the single-threaded ioDispatcher.
            assertFalse(repo.state.value.isHydrated)
            assertTrue(hydrationStarted.await(5, TimeUnit.SECONDS))
            blockHydration.countDown()
            repo.awaitPendingPersistenceForTest()
            assertTrue(repo.state.value.isHydrated)
            assertTrue(repo.state.value.isPaired)

            // Rapidly toggle alerts, favorites, and transport mode; in-memory state updates immediately
            // and persisted config reflects the final state in exact order.
            val favA = FavoriteMetricRef("cl-1", "session")
            val favB = FavoriteMetricRef("co-1", "5h")
            repo.updateAlertsEnabled(false)
            repo.updateAlertsEnabled(true)
            repo.updateAlertWindow(AlertWindow.FIVE_HOURS, false)
            repo.updateAlertBand(AlertBand.REM_20, false)
            repo.addOrReplaceFavorite(favA)
            repo.addOrReplaceFavorite(favB)
            repo.moveFavorite(0, 1)
            repo.setTransportMode(TransportMode.AUTO)

            assertEquals(listOf(favB, favA), repo.state.value.favorites)
            assertTrue(repo.state.value.alertPrefs.alertsEnabled)
            assertFalse(repo.state.value.alertPrefs.enable5hWindow)
            assertFalse(AlertBand.REM_20 in repo.state.value.alertPrefs.enabledRemainingBands)
            assertEquals(TransportMode.AUTO, repo.state.value.transportMode)

            repo.awaitPendingPersistenceForTest()
            val persisted = sqliteStore.load(includeWindowStates = false)
            assertEquals(listOf(favB, favA), persisted.favorites)
            assertTrue(persisted.alertsEnabled)
            assertFalse(persisted.enable5hWindow)
            assertFalse(AlertBand.REM_20 in persisted.enabledRemainingBands)
            assertEquals(TransportMode.AUTO, persisted.transportMode)

            // Offload clearBluetoothPairing, selectScenario, and disconnectAndClearLocalData off caller thread.
            repo.clearBluetoothPairing()
            repo.selectScenario(SimulationScenario.VALID)
            repo.awaitPendingPersistenceForTest()
            assertTrue(repo.state.value.demoMode)

            repo.disconnectAndClearLocalData()
            assertFalse(repo.state.value.isPaired)
            assertFalse(repo.state.value.demoMode)
            repo.awaitPendingPersistenceForTest()
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)

            assertTrue(ioThreads.isNotEmpty())
            ioThreads.forEach { threadName ->
                assertTrue("Expected companion-test-io thread, got $threadName", threadName.startsWith("companion-test-io"))
                assertNotEquals(callerThread, threadName)
            }
        } finally {
            blockHydration.countDown()
            repo.close()
            executor.shutdownNow()
        }
    }

    @Test
    fun disconnectInvalidatesInFlightHydrationAndQueuedConfigWrites() = runBlocking {
        val sqliteStore = newCleanStore("companion_disconnect_hydration_race.db")
        seedPairedTailscaleConfig(sqliteStore)

        val hydrationStarted = CountDownLatch(1)
        val releaseHydration = CountDownLatch(1)
        val vault = object : SecretVault {
            @Volatile private var token: String? = "tailscale-token-1234567890"
            override fun saveToken(token: String) { this.token = token }
            override fun readToken(): String? {
                hydrationStarted.countDown()
                releaseHydration.await(5, TimeUnit.SECONDS)
                return token
            }
            override fun clear() { token = null }
        }
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = fixtureReader(),
            ioDispatcher = Dispatchers.IO,
            mainDispatcher = Dispatchers.Unconfined,
            scheduleWork = {},
            cancelWork = {},
            notifyAlerts = {},
            updateWidgets = {},
        )

        try {
            assertTrue(hydrationStarted.await(5, TimeUnit.SECONDS))
            // Queue a config write while hydration is still in flight, then disconnect.
            repo.updateAlertsEnabled(false)
            repo.disconnectAndClearLocalData()
            assertTrue(repo.state.value.isHydrated)
            assertFalse(repo.state.value.isPaired)

            releaseHydration.countDown()
            repo.awaitPendingPersistenceForTest()

            assertFalse(repo.state.value.isPaired)
            assertNull(vault.readToken())
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)
        } finally {
            releaseHydration.countDown()
            repo.close()
        }
    }

    @Test
    fun refreshOnForegroundAwaitsInitialHydrationBeforeCheckingPairedState() = runBlocking {
        val sqliteStore = newCleanStore("companion_foreground_awaits_hydration.db")
        seedPairedTailscaleConfig(sqliteStore)

        val hydrationStarted = CountDownLatch(1)
        val releaseHydration = CountDownLatch(1)
        val fetchCalled = CountDownLatch(1)
        val vault = object : SecretVault {
            @Volatile private var token: String? = "tailscale-token-1234567890"
            private val firstRead = AtomicBoolean(true)
            override fun saveToken(token: String) { this.token = token }
            override fun readToken(): String? {
                if (firstRead.compareAndSet(true, false)) {
                    hydrationStarted.countDown()
                    releaseHydration.await(5, TimeUnit.SECONDS)
                }
                return token
            }
            override fun clear() { token = null }
        }
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData {
                fetchCalled.countDown()
                return HttpResponseData(200, validLowRemainingSnapshotJson())
            }
        })
        val repo = LiveCompanionRepository(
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
            assertTrue(hydrationStarted.await(5, TimeUnit.SECONDS))
            assertFalse(repo.state.value.isHydrated)
            assertFalse(repo.state.value.isPaired)

            // Called before hydration finishes; must await hydration and then fetch.
            repo.refreshOnForeground()
            releaseHydration.countDown()

            assertTrue("Expected foreground refresh to fetch after hydration", fetchCalled.await(5, TimeUnit.SECONDS))
            val deadline = System.currentTimeMillis() + 5_000L
            while (System.currentTimeMillis() < deadline && repo.state.value.snapshot == null) {
                Thread.sleep(10)
            }
            assertNotNull(repo.state.value.snapshot)
            assertTrue(repo.state.value.isPaired)
            assertTrue(repo.state.value.isHydrated)
        } finally {
            releaseHydration.countDown()
            repo.close()
        }
    }

    @Test
    fun saveConfigFailureDoesNotKillPersistenceConsumerAndSubsequentWipeClearsVaultAndStore() = runBlocking {
        val sqliteStore = newCleanStore("companion_save_config_failure_recovery.db")
        seedPairedTailscaleConfig(sqliteStore)
        val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = fixtureReader(),
            ioDispatcher = Dispatchers.IO,
            mainDispatcher = Dispatchers.Unconfined,
            scheduleWork = {},
            cancelWork = {},
            notifyAlerts = {},
            updateWidgets = {},
        )

        try {
            repo.awaitPendingPersistenceForTest()
            assertTrue(repo.state.value.isPaired)

            // Force sqliteStore.saveConfig(...) to throw on INSERT into kv_state.
            sqliteStore.writableDatabase.execSQL(
                "CREATE TRIGGER fail_save_config BEFORE INSERT ON kv_state BEGIN SELECT RAISE(ABORT, 'simulated saveConfig failure'); END",
            )

            // Enqueue SaveConfig (throws) and wait for a barrier to prove it ran and the consumer survived.
            repo.updateAlertsEnabled(false)
            repo.awaitPendingPersistenceForTest()
            assertTrue(sqliteStore.load(includeWindowStates = false).alertsEnabled)

            // Subsequent WipeAll must still be consumed and clear both vault and SQLite store.
            repo.disconnectAndClearLocalData()
            repo.awaitPendingPersistenceForTest()

            assertFalse(repo.state.value.isPaired)
            assertNull(vault.readToken())
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)
        } finally {
            repo.close()
        }
    }

    @Test
    fun wipeAllFailureDoesNotKillPersistenceConsumerAndStillCleansRemainingSteps() = runBlocking {
        val sqliteStore = newCleanStore("companion_wipe_failure_recovery.db")
        seedPairedTailscaleConfig(sqliteStore)

        val clearAttempts = AtomicInteger(0)
        val cancelAttempts = AtomicInteger(0)
        val vault = object : SecretVault {
            @Volatile private var token: String? = "tailscale-token-1234567890"
            override fun saveToken(token: String) { this.token = token }
            override fun readToken(): String? = token
            override fun clear() {
                if (clearAttempts.incrementAndGet() == 1) {
                    throw RuntimeException("simulated keystore clear failure")
                }
                token = null
            }
        }
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = fixtureReader(),
            ioDispatcher = Dispatchers.IO,
            mainDispatcher = Dispatchers.Unconfined,
            scheduleWork = {},
            cancelWork = {
                if (cancelAttempts.incrementAndGet() == 1) {
                    throw RuntimeException("simulated cancelWork failure")
                }
            },
            notifyAlerts = {},
            updateWidgets = {},
        )

        try {
            repo.awaitPendingPersistenceForTest()
            assertTrue(repo.state.value.isPaired)

            // First WipeAll fails in cancelWork() and vault.clear(), but must still wipe SQLite
            // and keep the persistence consumer alive.
            repo.disconnectAndClearLocalData()
            repo.awaitPendingPersistenceForTest()

            assertEquals(1, cancelAttempts.get())
            assertEquals(1, clearAttempts.get())
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)
            assertNotNull(vault.readToken())

            // Subsequent WipeAll must still be consumed and clear the vault.
            repo.disconnectAndClearLocalData()
            repo.awaitPendingPersistenceForTest()

            assertEquals(2, cancelAttempts.get())
            assertEquals(2, clearAttempts.get())
            assertNull(vault.readToken())
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)
        } finally {
            repo.close()
        }
    }

    @Test
    fun updateWidgetsFailureDoesNotKillPersistenceConsumer() = runBlocking {
        val sqliteStore = newCleanStore("companion_widget_failure_recovery.db")
        seedPairedTailscaleConfig(sqliteStore)
        val vault = InMemoryVault(initialToken = "tailscale-token-1234567890")
        val widgetCalls = AtomicInteger(0)
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = fixtureReader(),
            ioDispatcher = Dispatchers.IO,
            mainDispatcher = Dispatchers.Unconfined,
            scheduleWork = {},
            cancelWork = {},
            notifyAlerts = {},
            updateWidgets = {
                if (widgetCalls.incrementAndGet() == 1) {
                    throw RuntimeException("simulated widget update failure")
                }
            },
        )

        try {
            repo.awaitPendingPersistenceForTest()

            // Triggers SaveConfig + UpdateWidgets (which throws on first call).
            repo.addOrReplaceFavorite(FavoriteMetricRef("cl-1", "session"))
            repo.awaitPendingPersistenceForTest()
            assertEquals(1, widgetCalls.get())

            // Subsequent WipeAll must still be consumed and clear both vault and SQLite store.
            repo.disconnectAndClearLocalData()
            repo.awaitPendingPersistenceForTest()

            assertEquals(2, widgetCalls.get())
            assertNull(vault.readToken())
            assertFalse(sqliteStore.load(includeWindowStates = false).isPaired)
        } finally {
            repo.close()
        }
    }
}
