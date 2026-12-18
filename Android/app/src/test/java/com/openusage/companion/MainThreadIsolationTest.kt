package com.openusage.companion

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.AtomicSnapshotCommitResult
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.PersistedCompanionState
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionViewModel
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Duration
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class MainThreadIsolationTest {

    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    private fun readAsset(path: String): String =
        context.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() }

    private class ThreadAssertingSqliteStore(
        context: Context,
        dbName: String,
        private val forbiddenThread: Thread,
        private val artificialLoadDelayMs: Long = 0L,
        private val artificialSaveDelayMs: Long = 0L,
        private val onLoadStarted: (() -> Unit)? = null,
        private val onSaveStarted: (() -> Unit)? = null,
        private val onCommitStarted: (() -> Unit)? = null,
    ) : CompanionSqliteStore(context, dbName) {
        val violations = CopyOnWriteArrayList<String>()
        val loadCount = AtomicInteger(0)
        val saveCount = AtomicInteger(0)
        val commitCount = AtomicInteger(0)
        val wipeCount = AtomicInteger(0)
        val clearWindowCount = AtomicInteger(0)

        private fun checkThread(op: String) {
            if (Thread.currentThread() === forbiddenThread) {
                violations.add("CompanionSqliteStore.$op invoked on forbidden main thread (${forbiddenThread.name})")
            }
        }

        @Synchronized
        override fun load(
            includeWindowStates: Boolean,
            includeAlertHistory: Boolean,
        ): PersistedCompanionState {
            checkThread("load")
            loadCount.incrementAndGet()
            onLoadStarted?.invoke()
            if (artificialLoadDelayMs > 0) Thread.sleep(artificialLoadDelayMs)
            return super.load(
                includeWindowStates = includeWindowStates,
                includeAlertHistory = includeAlertHistory,
            )
        }

        @Synchronized
        override fun saveConfig(
            isPaired: Boolean,
            demoMode: Boolean,
            hostUrl: String,
            alertsEnabled: Boolean,
            enable5hWindow: Boolean,
            enableWeeklyWindow: Boolean,
            enabledRemainingBands: Set<AlertBand>,
            favorites: List<FavoriteMetricRef>,
            hostId: String,
            bluetoothDeviceAddress: String,
            bluetoothHostLabel: String,
            transportMode: TransportMode,
        ) {
            checkThread("saveConfig")
            saveCount.incrementAndGet()
            onSaveStarted?.invoke()
            if (artificialSaveDelayMs > 0) Thread.sleep(artificialSaveDelayMs)
            super.saveConfig(
                isPaired = isPaired,
                demoMode = demoMode,
                hostUrl = hostUrl,
                alertsEnabled = alertsEnabled,
                enable5hWindow = enable5hWindow,
                enableWeeklyWindow = enableWeeklyWindow,
                enabledRemainingBands = enabledRemainingBands,
                favorites = favorites,
                hostId = hostId,
                bluetoothDeviceAddress = bluetoothDeviceAddress,
                bluetoothHostLabel = bluetoothHostLabel,
                transportMode = transportMode,
            )
        }

        @Synchronized
        override fun evaluateAndCommitSnapshot(
            host: String,
            snapshotJson: String,
            incomingSnapshot: SnapshotV1,
            now: Instant,
            connectionOnline: Boolean,
            ttl: Duration,
            notificationsPermissionGranted: Boolean,
        ): AtomicSnapshotCommitResult {
            checkThread("evaluateAndCommitSnapshot")
            commitCount.incrementAndGet()
            onCommitStarted?.invoke()
            return super.evaluateAndCommitSnapshot(
                host = host,
                snapshotJson = snapshotJson,
                incomingSnapshot = incomingSnapshot,
                now = now,
                connectionOnline = connectionOnline,
                ttl = ttl,
                notificationsPermissionGranted = notificationsPermissionGranted,
            )
        }

        @Synchronized
        override fun loadLastReachableChannel(): ActiveChannel? {
            checkThread("loadLastReachableChannel")
            return super.loadLastReachableChannel()
        }

        @Synchronized
        override fun saveLastReachableChannel(channel: ActiveChannel?) {
            checkThread("saveLastReachableChannel")
            super.saveLastReachableChannel(channel)
        }

        @Synchronized
        override fun clearWindowStatesForHost(host: String) {
            checkThread("clearWindowStatesForHost")
            clearWindowCount.incrementAndGet()
            super.clearWindowStatesForHost(host)
        }

        @Synchronized
        override fun wipeAll() {
            checkThread("wipeAll")
            wipeCount.incrementAndGet()
            super.wipeAll()
        }
    }

    private class ThreadAssertingVault(
        private val forbiddenThread: Thread,
        @Volatile var tailscaleToken: String? = null,
        @Volatile var bluetoothToken: String? = null,
        private val artificialReadDelayMs: Long = 0L,
    ) : SecretVault {
        val violations = CopyOnWriteArrayList<String>()
        val readCount = AtomicInteger(0)
        val clearBluetoothCount = AtomicInteger(0)
        val clearCount = AtomicInteger(0)

        private fun checkThread(op: String) {
            if (Thread.currentThread() === forbiddenThread) {
                violations.add("SecretVault.$op invoked on forbidden main thread (${forbiddenThread.name})")
            }
        }

        override fun saveToken(token: String) {
            checkThread("saveToken")
            tailscaleToken = token
        }

        override fun readToken(): String? {
            checkThread("readToken")
            readCount.incrementAndGet()
            if (artificialReadDelayMs > 0) Thread.sleep(artificialReadDelayMs)
            return tailscaleToken
        }

        override fun saveBluetoothToken(token: String) {
            checkThread("saveBluetoothToken")
            bluetoothToken = token
        }

        override fun readBluetoothToken(): String? {
            checkThread("readBluetoothToken")
            readCount.incrementAndGet()
            if (artificialReadDelayMs > 0) Thread.sleep(artificialReadDelayMs)
            return bluetoothToken
        }

        override fun clearBluetoothToken() {
            checkThread("clearBluetoothToken")
            clearBluetoothCount.incrementAndGet()
            bluetoothToken = null
        }

        override fun clear() {
            checkThread("clear")
            clearCount.incrementAndGet()
            tailscaleToken = null
            bluetoothToken = null
        }
    }

    @Test
    fun coldStartHydrationRunsOffCallerThreadAndKeepsInitFast() = runBlocking {
        val dbName = "main_thread_isolation_cold_start.db"
        context.deleteDatabase(dbName)

        // Seed persisted state before constructing the repository.
        val validJson = readAsset("fixtures/snapshot-valid.json")
        val parsed = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        CompanionSqliteStore(context, dbName).use { seed ->
            seed.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-cold",
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Notebook",
                transportMode = TransportMode.AUTO,
                alertsEnabled = true,
                enable5hWindow = true,
                enableWeeklyWindow = false,
                enabledRemainingBands = setOf(AlertBand.REM_20, AlertBand.REM_10),
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
            )
            seed.evaluateAndCommitSnapshot(
                host = "host-cold",
                snapshotJson = validJson,
                incomingSnapshot = parsed,
                now = Instant.parse("2026-12-01T12:41:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        }

        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(2)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            artificialLoadDelayMs = 80L,
        )
        val vault = ThreadAssertingVault(
            forbiddenThread = mainThread,
            tailscaleToken = "ts-token-1234567890",
            bluetoothToken = "ble-token-1234567890",
            artificialReadDelayMs = 40L,
        )

        try {
            val initStartNs = System.nanoTime()
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(),
                fixtureReader = ::readAsset,
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
            val initDurationMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - initStartNs)

            // Even with 80ms SQLite load + 80ms Keystore decryption, init must return immediately on caller thread.
            assertTrue(
                "Cold-start constructor blocked caller thread for ${initDurationMs}ms (expected < 50ms)",
                initDurationMs < 50L,
            )
            assertTrue("SQLite violations during init: ${store.violations}", store.violations.isEmpty())
            assertTrue("Vault violations during init: ${vault.violations}", vault.violations.isEmpty())

            repo.awaitIdleForTest()

            assertTrue("Expected SQLite load to execute on background thread", store.loadCount.get() >= 1)
            assertTrue("Expected SecretVault reads to execute on background thread", vault.readCount.get() >= 2)
            assertTrue("SQLite violations after hydration: ${store.violations}", store.violations.isEmpty())
            assertTrue("Vault violations after hydration: ${vault.violations}", vault.violations.isEmpty())

            val ui = repo.state.value
            assertTrue(ui.isPaired)
            assertEquals("https://pc.tailnet.ts.net", ui.hostUrl)
            assertEquals("host-cold", ui.hostId)
            assertEquals(true, ui.hasTailscaleToken)
            assertEquals(true, ui.hasBluetoothToken)
            assertNotNull(ui.snapshot)
            assertEquals(listOf(FavoriteMetricRef("test-co-1", "5h")), ui.favorites)
            assertFalse(ui.alertPrefs.enableWeeklyWindow)
            assertEquals(setOf(AlertBand.REM_20, AlertBand.REM_10), ui.alertPrefs.enabledRemainingBands)

            repo.close()
        } finally {
            ioExecutor.shutdownNow()
        }
    }

    @Test
    fun coldStartDemoModeDefersSelectScenarioOffCallerThread() = runBlocking {
        val dbName = "main_thread_isolation_demo_cold_start.db"
        context.deleteDatabase(dbName)

        CompanionSqliteStore(context, dbName).use { seed ->
            seed.saveConfig(
                isPaired = true,
                demoMode = true,
                hostUrl = "https://simulado.openusage.local",
                favorites = emptyList(),
            )
        }

        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(2)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val fixtureViolations = CopyOnWriteArrayList<String>()
        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            artificialLoadDelayMs = 40L,
        )
        val vault = ThreadAssertingVault(forbiddenThread = mainThread)

        try {
            val initStartNs = System.nanoTime()
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(),
                fixtureReader = { path ->
                    if (Thread.currentThread() === mainThread) {
                        fixtureViolations.add("fixtureReader($path) invoked on main thread")
                    }
                    readAsset(path)
                },
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
            val initDurationMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - initStartNs)

            assertTrue("Demo cold-start init blocked main thread for ${initDurationMs}ms", initDurationMs < 50L)
            assertTrue("SQLite violations: ${store.violations}", store.violations.isEmpty())
            assertTrue("Vault violations: ${vault.violations}", vault.violations.isEmpty())
            assertTrue("Fixture violations: $fixtureViolations", fixtureViolations.isEmpty())

            repo.awaitIdleForTest()

            assertTrue(repo.state.value.demoMode)
            assertEquals(SimulationScenario.VALID, repo.state.value.activeScenario)
            assertNotNull(repo.state.value.snapshot)
            assertTrue("Expected demo clearWindowStatesForHost on background thread", store.clearWindowCount.get() >= 1)
            assertTrue("SQLite violations after hydration: ${store.violations}", store.violations.isEmpty())
            assertTrue("Fixture violations after hydration: $fixtureViolations", fixtureViolations.isEmpty())

            repo.close()
        } finally {
            ioExecutor.shutdownNow()
        }
    }

    @Test
    fun interactiveMutationsAndDisconnectNeverRunIoOnMainThreadAndPersistInOrder() = runBlocking {
        val dbName = "main_thread_isolation_mutations.db"
        context.deleteDatabase(dbName)

        CompanionSqliteStore(context, dbName).use { seed ->
            seed.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-mut",
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Notebook",
                transportMode = TransportMode.BLUETOOTH,
                favorites = emptyList(),
            )
        }

        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(2)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val fixtureViolations = CopyOnWriteArrayList<String>()
        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            artificialSaveDelayMs = 25L,
        )
        val vault = ThreadAssertingVault(
            forbiddenThread = mainThread,
            tailscaleToken = "ts-token-1234567890",
            bluetoothToken = "ble-token-1234567890",
        )

        try {
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(object : CompanionTransport {
                    override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?) =
                        HttpResponseData(503, "")
                }),
                fixtureReader = { path ->
                    if (Thread.currentThread() === mainThread) {
                        fixtureViolations.add("fixtureReader($path) invoked on main thread")
                    }
                    readAsset(path)
                },
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
            val viewModel = CompanionViewModel(repo)
            repo.awaitIdleForTest()

            val fav1 = FavoriteMetricRef("test-co-1", "5h")
            val fav2 = FavoriteMetricRef("test-cl-1", "5h")
            val fav3 = FavoriteMetricRef("test-anti-2", "claude")

            val tapStartNs = System.nanoTime()
            viewModel.onEvent(CompanionEvent.SetAlertsEnabled(false))
            viewModel.onEvent(CompanionEvent.SetAlertWindow(AlertWindow.FIVE_HOURS, false))
            viewModel.onEvent(CompanionEvent.SetAlertBand(AlertBand.REM_50, false))
            viewModel.onEvent(CompanionEvent.AddOrReplaceFavorite(fav1))
            viewModel.onEvent(CompanionEvent.AddOrReplaceFavorite(fav2))
            viewModel.onEvent(CompanionEvent.AddOrReplaceFavorite(fav3))
            viewModel.onEvent(CompanionEvent.MoveFavorite(fromIndex = 2, toIndex = 0))
            viewModel.onEvent(CompanionEvent.RemoveFavorite(fav2))
            viewModel.onEvent(CompanionEvent.SetTransportMode(TransportMode.TAILSCALE))
            viewModel.onEvent(CompanionEvent.ClearBluetoothPairing)
            val tapDurationMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - tapStartNs)

            // 10 interactive taps with 25ms simulated SQLite save each (250ms total I/O) must not block caller thread.
            assertTrue("Interactive taps blocked caller thread for ${tapDurationMs}ms", tapDurationMs < 100L)

            // Optimistic UI state must already reflect all taps immediately.
            val optimistic = repo.state.value
            assertFalse(optimistic.alertPrefs.alertsEnabled)
            assertFalse(optimistic.alertPrefs.enable5hWindow)
            assertFalse(AlertBand.REM_50 in optimistic.alertPrefs.enabledRemainingBands)
            assertEquals(listOf(fav3, fav1), optimistic.favorites)
            assertEquals(TransportMode.TAILSCALE, optimistic.transportMode)
            assertEquals("", optimistic.bluetoothDeviceAddress)
            assertEquals(false, optimistic.hasBluetoothToken)

            repo.awaitIdleForTest()

            // Verify exact final order persisted to SQLite.
            val persisted = CompanionSqliteStore(context, dbName).use { it.load() }
            assertFalse(persisted.alertsEnabled)
            assertFalse(persisted.enable5hWindow)
            assertFalse(AlertBand.REM_50 in persisted.enabledRemainingBands)
            assertEquals(listOf(fav3, fav1), persisted.favorites)
            assertEquals(TransportMode.TAILSCALE, persisted.transportMode)
            assertEquals("", persisted.bluetoothDeviceAddress)
            assertNull(vault.bluetoothToken)
            assertTrue(vault.clearBluetoothCount.get() >= 1)

            // Now exercise selectScenario and disconnectAndClearLocalData off main thread.
            viewModel.onEvent(CompanionEvent.SelectScenario(SimulationScenario.OFFLINE_STALE))
            assertTrue(repo.state.value.demoMode)
            assertEquals(SimulationScenario.OFFLINE_STALE, repo.state.value.activeScenario)
            repo.awaitIdleForTest()
            assertNotNull(repo.state.value.snapshot)

            viewModel.onEvent(CompanionEvent.DisconnectAndWipe)
            assertFalse(repo.state.value.isPaired)
            assertFalse(repo.state.value.demoMode)
            assertNull(repo.state.value.snapshot)
            assertTrue(repo.state.value.favorites.isEmpty())
            repo.awaitIdleForTest()

            assertNull(vault.tailscaleToken)
            assertTrue(vault.clearCount.get() >= 1)
            assertTrue(store.wipeCount.get() >= 1)
            val wiped = CompanionSqliteStore(context, dbName).use { it.load() }
            assertFalse(wiped.isPaired)
            assertTrue(wiped.favorites.isEmpty())
            assertNull(wiped.lastSnapshotJson)

            assertTrue("SQLite main-thread violations: ${store.violations}", store.violations.isEmpty())
            assertTrue("Vault main-thread violations: ${vault.violations}", vault.violations.isEmpty())
            assertTrue("Fixture main-thread violations: $fixtureViolations", fixtureViolations.isEmpty())

            repo.close()
        } finally {
            ioExecutor.shutdownNow()
        }
    }

    @Test
    fun rapidSettingsTapsDoNotBlockBehindConcurrentRefreshCommitLock() = runBlocking {
        val dbName = "main_thread_isolation_concurrent_commit.db"
        context.deleteDatabase(dbName)

        CompanionSqliteStore(context, dbName).use { seed ->
            seed.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-lock",
                transportMode = TransportMode.TAILSCALE,
                favorites = emptyList(),
            )
        }

        val validJson = readAsset("fixtures/snapshot-valid.json")
        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(3)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val commitEntered = CountDownLatch(1)
        val releaseCommit = CountDownLatch(1)

        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            onCommitStarted = {
                commitEntered.countDown()
                releaseCommit.await(5, TimeUnit.SECONDS)
            },
        )
        val vault = ThreadAssertingVault(
            forbiddenThread = mainThread,
            tailscaleToken = "ts-token-1234567890",
        )
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?) =
                HttpResponseData(200, validJson)
        })

        try {
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = api,
                fixtureReader = ::readAsset,
                clock = { Instant.parse("2026-12-01T12:41:00Z") },
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
            repo.awaitIdleForTest()

            // Start foreground refresh and wait until it holds CompanionSqliteStore's @Synchronized monitor.
            repo.refreshOnForeground()
            assertTrue("Expected refresh commit to enter SQLite monitor", commitEntered.await(5, TimeUnit.SECONDS))

            // While the @Synchronized lock is held by refreshOnForeground(), rapid UI taps must return immediately.
            val favA = FavoriteMetricRef("test-co-1", "5h")
            val favB = FavoriteMetricRef("test-cl-1", "5h")
            val startNs = System.nanoTime()
            repo.updateAlertsEnabled(false)
            repo.updateAlertBand(AlertBand.REM_40, false)
            repo.addOrReplaceFavorite(favA)
            repo.addOrReplaceFavorite(favB)
            repo.moveFavorite(1, 0)
            val elapsedMs = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startNs)

            assertTrue(
                "Main thread blocked on @Synchronized SQLite lock for ${elapsedMs}ms during refresh commit",
                elapsedMs < 50L,
            )

            // Release the commit lock and verify both snapshot and final config persisted consistently.
            releaseCommit.countDown()
            repo.awaitIdleForTest()

            val persisted = CompanionSqliteStore(context, dbName).use { it.load() }
            assertNotNull("Committed snapshot must be persisted", persisted.lastSnapshotJson)
            assertFalse(persisted.alertsEnabled)
            assertFalse(AlertBand.REM_40 in persisted.enabledRemainingBands)
            assertEquals(listOf(favB, favA), persisted.favorites)
            assertTrue("SQLite main-thread violations: ${store.violations}", store.violations.isEmpty())
            assertTrue("Vault main-thread violations: ${vault.violations}", vault.violations.isEmpty())

            repo.close()
        } finally {
            releaseCommit.countDown()
            ioExecutor.shutdownNow()
        }
    }

    @Test
    fun earlyUserActionsAndRefreshOnForegroundGateBehindInitialHydration() = runBlocking {
        val dbName = "main_thread_isolation_early_gate.db"
        context.deleteDatabase(dbName)

        val existingFav = FavoriteMetricRef("test-co-1", "5h")
        val addedFav = FavoriteMetricRef("test-cl-1", "5h")
        CompanionSqliteStore(context, dbName).use { seed ->
            seed.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-gate",
                transportMode = TransportMode.TAILSCALE,
                alertsEnabled = true,
                favorites = listOf(existingFav),
            )
        }

        val validJson = readAsset("fixtures/snapshot-valid.json")
        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(2)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val loadStarted = CountDownLatch(1)
        val releaseLoad = CountDownLatch(1)
        val fetchCalled = CountDownLatch(1)

        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            onLoadStarted = {
                loadStarted.countDown()
                releaseLoad.await(5, TimeUnit.SECONDS)
            },
        )
        val vault = ThreadAssertingVault(
            forbiddenThread = mainThread,
            tailscaleToken = "ts-token-1234567890",
        )
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData {
                fetchCalled.countDown()
                return HttpResponseData(200, validJson)
            }
        })

        try {
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = api,
                fixtureReader = ::readAsset,
                clock = { Instant.parse("2026-12-01T12:41:00Z") },
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

            assertTrue("Expected initial hydration load to start", loadStarted.await(5, TimeUnit.SECONDS))

            // Invoke refreshOnForeground and user mutations BEFORE initial hydration finishes.
            repo.refreshOnForeground()
            repo.updateAlertsEnabled(false)
            repo.addOrReplaceFavorite(addedFav)

            // Now let hydration finish.
            releaseLoad.countDown()
            assertTrue("Expected gated refreshOnForeground to fetch after hydration", fetchCalled.await(5, TimeUnit.SECONDS))
            repo.awaitIdleForTest()

            val persisted = CompanionSqliteStore(context, dbName).use { it.load() }
            assertTrue("Persisted pairing state must not be overwritten by pre-hydration default", persisted.isPaired)
            assertEquals("https://pc.tailnet.ts.net", persisted.hostUrl)
            assertEquals("host-gate", persisted.hostId)
            assertFalse("Early user mutation must be preserved after hydration", persisted.alertsEnabled)
            assertEquals(listOf(existingFav, addedFav), persisted.favorites)
            assertTrue("SQLite main-thread violations: ${store.violations}", store.violations.isEmpty())

            repo.close()
        } finally {
            releaseLoad.countDown()
            ioExecutor.shutdownNow()
        }
    }

    @Test
    fun closeDuringInFlightBackgroundWritesCompletesWithoutUseAfterClose() = runBlocking {
        val dbName = "main_thread_isolation_close_inflight.db"
        context.deleteDatabase(dbName)

        val mainThread = Thread.currentThread()
        val ioExecutor = Executors.newFixedThreadPool(2)
        val ioDispatcher = ioExecutor.asCoroutineDispatcher()
        val saveEntered = CountDownLatch(1)
        val releaseSave = CountDownLatch(1)
        val firstSave = AtomicBoolean(true)
        val uncaughtError = AtomicReference<Throwable?>(null)

        val store = ThreadAssertingSqliteStore(
            context = context,
            dbName = dbName,
            forbiddenThread = mainThread,
            onSaveStarted = {
                if (firstSave.compareAndSet(true, false)) {
                    saveEntered.countDown()
                    releaseSave.await(5, TimeUnit.SECONDS)
                }
            },
        )
        val openDb = store.writableDatabase
        assertTrue(openDb.isOpen)

        val vault = ThreadAssertingVault(forbiddenThread = mainThread)

        try {
            val repo = LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(),
                fixtureReader = ::readAsset,
                ioDispatcher = ioDispatcher,
                mainDispatcher = ioDispatcher,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
            repo.awaitIdleForTest()

            // Enqueue multiple writes; first write blocks inside saveConfig.
            repo.updateAlertsEnabled(false)
            repo.updateAlertWindow(AlertWindow.WEEKLY, false)
            repo.updateAlertBand(AlertBand.REM_10, false)
            assertTrue("Expected first background write to enter saveConfig", saveEntered.await(5, TimeUnit.SECONDS))

            // Release the in-flight write shortly after close() begins so close() waits cleanly for it.
            val releaser = Thread {
                Thread.sleep(30L)
                releaseSave.countDown()
            }
            releaser.setUncaughtExceptionHandler { _, e -> uncaughtError.compareAndSet(null, e) }
            releaser.start()

            repo.close()
            releaser.join(5_000L)

            assertFalse(repo.isScopeActive)
            assertFalse(openDb.isOpen)
            assertNull("Unexpected error during close(): ${uncaughtError.get()}", uncaughtError.get())

            // Idempotent second close and post-close mutations must not throw or reopen DB.
            repo.close()
            repo.updateAlertsEnabled(true)
            assertFalse(openDb.isOpen)
        } finally {
            releaseSave.countDown()
            ioExecutor.shutdownNow()
        }
    }
}
