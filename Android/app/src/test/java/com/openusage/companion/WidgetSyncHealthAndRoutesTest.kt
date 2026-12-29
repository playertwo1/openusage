package com.openusage.companion

import android.content.Context
import android.content.Intent
import androidx.compose.ui.test.assertContentDescriptionEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.glance.GlanceId
import androidx.glance.action.actionParametersOf
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.ListenableWorker
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.TestListenableWorkerBuilder
import androidx.work.testing.WorkManagerTestInitHelper
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.CompanionSnapshotFetcher
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.TransportMode
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.SecretVault
import com.openusage.companion.widget.CompanionWidgetIntents
import com.openusage.companion.widget.CompanionWidgetStateMapper
import com.openusage.companion.widget.RefreshWidgetAction
import com.openusage.companion.widget.WidgetStatusBadge
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.IOException
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class WidgetSyncHealthAndRoutesTest {
    @get:Rule
    val composeRule = createEmptyComposeRule()

    private val appContext: Context
        get() = ApplicationProvider.getApplicationContext()

    @After
    fun tearDown() {
        CompanionRefreshWorker.resetDependencyProvider()
    }

    private fun readAsset(path: String): String =
        appContext.assets
            .open(path)
            .bufferedReader(Charsets.UTF_8)
            .use { it.readText() }

    private class InMemoryVault(
        private var tailscaleToken: String? = null,
        private var bluetoothToken: String? = null,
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

    private fun seedDemoSnapshot() {
        val store = CompanionSqliteStore(appContext)
        store.wipeAll()
        store.saveConfig(
            isPaired = true,
            demoMode = true,
            hostUrl = "https://seu-pc.sua-rede.ts.net",
            favorites = listOf(FavoriteMetricRef("test-anti-2", "claude")),
        )
        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        store.evaluateAndCommitSnapshot(
            host = "https://seu-pc.sua-rede.ts.net",
            incomingSnapshot = snap,
            now = Instant.parse("2026-12-01T12:41:00Z"),
            connectionOnline = true,
            notificationsPermissionGranted = false,
        )
        store.close()
    }

    @Test
    fun sqliteStorePersistsRoundTripsAndClearsSyncHealthMetadata() {
        val store = CompanionSqliteStore(appContext).apply { wipeAll() }
        val initial = store.load(includeWindowStates = false, includeAlertHistory = false)
        assertTrue(initial.lastSyncOnline)
        assertNull(initial.lastSyncAt)
        assertNull(initial.lastConnectionIssue)

        val issues =
            listOf(
                ConnectionIssue.MissingCredentials,
                ConnectionIssue.Revoked(ActiveChannel.TAILSCALE),
                ConnectionIssue.UnpairedTransportMode(TransportMode.BLUETOOTH),
                ConnectionIssue.TransportError(ActiveChannel.WIFI, "PC não encontrado na rede Wi-Fi local."),
            )
        val baseTime = Instant.parse("2026-12-01T13:00:00Z")
        issues.forEachIndexed { idx, issue ->
            val syncedAt = baseTime.plusSeconds(idx.toLong() * 60L)
            store.saveSyncHealth(online = false, syncedAt = syncedAt, issue = issue)
            val loaded = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertFalse(loaded.lastSyncOnline)
            assertEquals(syncedAt, loaded.lastSyncAt)
            assertEquals(issue, loaded.lastConnectionIssue)
        }

        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        val commitAt = Instant.parse("2026-12-01T13:15:00Z")
        store.evaluateAndCommitSnapshot(
            host = "host-sync",
            incomingSnapshot = snap,
            now = commitAt,
            connectionOnline = true,
            notificationsPermissionGranted = false,
        )

        val afterCommit = store.load(includeWindowStates = false, includeAlertHistory = false)
        assertTrue(afterCommit.lastSyncOnline)
        assertEquals(commitAt, afterCommit.lastSyncAt)
        assertNull(afterCommit.lastConnectionIssue)

        store.saveSyncHealth(
            online = false,
            syncedAt = commitAt.plusSeconds(30),
            issue = ConnectionIssue.Revoked(ActiveChannel.TAILSCALE),
        )
        store.wipeAll()
        val afterWipe = store.load(includeWindowStates = false, includeAlertHistory = false)
        assertTrue(afterWipe.lastSyncOnline)
        assertNull(afterWipe.lastSyncAt)
        assertNull(afterWipe.lastConnectionIssue)
        store.close()
    }

    @Test
    fun widgetMapperMarksOfflineEntriesStaleEvenWithUnlimitedTtlAndFlagsRemovedEntries() {
        val unlimitedJson =
            """
            {
              "schemaVersion": 1,
              "generatedAt": "2026-12-01T12:41:00Z",
              "staleTtlSeconds": null,
              "accounts": [
                {
                  "accountId": "acc-1",
                  "provider": "codex",
                  "label": "Principal",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 42,
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": "2026-12-01T17:00:00Z",
                      "windowId": "w-1",
                      "status": "current"
                    },
                    {
                      "metricId": "weekly",
                      "kind": "weekly",
                      "label": "Semanal",
                      "usedPercent": null,
                      "observedAt": null,
                      "resetsAt": null,
                      "windowId": null,
                      "status": "unavailable"
                    }
                  ]
                }
              ]
            }
            """.trimIndent()
        val snap = (SnapshotParser.parse(unlimitedJson) as SnapshotParseResult.Success).snapshot
        val favorites =
            listOf(
                FavoriteMetricRef("acc-1", "5h"),
                FavoriteMetricRef("acc-1", "weekly"),
                FavoriteMetricRef("removed-acc", "5h"),
            )
        val muchLater = Instant.parse("2026-12-01T20:00:00Z")

        val onlineEntries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites = favorites,
                now = muchLater,
                connectionOnline = true,
            )
        assertFalse(onlineEntries[0].isStale)
        assertFalse(onlineEntries[0].isRemoved)
        assertTrue(onlineEntries[1].isUnavailable)
        assertFalse(onlineEntries[1].isRemoved)
        assertTrue(onlineEntries[2].isUnavailable)
        assertTrue(onlineEntries[2].isRemoved)

        val offlineEntries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites = favorites,
                now = muchLater,
                connectionOnline = false,
            )
        assertTrue("Offline sync must mark entries stale even with Unlimited TTL", offlineEntries[0].isStale)
        assertFalse(offlineEntries[0].isRemoved)
        assertTrue(offlineEntries[2].isRemoved)

        // Verify status badge precedence.
        assertEquals(
            WidgetStatusBadge.RECONNECT,
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = true,
                connectionOnline = false,
                connectionIssue = ConnectionIssue.Revoked(ActiveChannel.TAILSCALE),
                isAnyStale = true,
            ),
        )
        assertEquals(
            WidgetStatusBadge.RECONNECT,
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = true,
                connectionOnline = false,
                connectionIssue = ConnectionIssue.MissingCredentials,
                isAnyStale = false,
            ),
        )
        assertEquals(
            WidgetStatusBadge.OFFLINE,
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = true,
                connectionOnline = false,
                connectionIssue = ConnectionIssue.TransportError(ActiveChannel.TAILSCALE, "timeout"),
                isAnyStale = true,
            ),
        )
        assertEquals(
            WidgetStatusBadge.STALE,
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = true,
                connectionOnline = true,
                connectionIssue = null,
                isAnyStale = true,
            ),
        )
        assertNull(
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = true,
                connectionOnline = true,
                connectionIssue = null,
                isAnyStale = false,
            ),
        )
        assertNull(
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = false,
                connectionOnline = false,
                connectionIssue = ConnectionIssue.MissingCredentials,
                isAnyStale = true,
            ),
        )
    }

    @Test
    fun refreshWorkerPersistsFailureHealthAndClearsItOnSubsequentSuccess() =
        runBlocking {
            val store = CompanionSqliteStore(appContext).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-worker",
                transportMode = TransportMode.TAILSCALE,
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
            )
            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890")
            var failNext = true
            var observedOnlineDuringWidgetUpdate: Boolean? = null
            var observedIssueDuringWidgetUpdate: ConnectionIssue? = null
            var currentNow = Instant.parse("2026-12-01T13:10:00Z")

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData =
                            if (failNext) {
                                HttpResponseData(401, """{"error":"unauthorized"}""")
                            } else {
                                HttpResponseData(200, validJson)
                            }
                    },
                )

            CompanionRefreshWorker.dependencyProvider = { ctx ->
                CompanionRefreshWorker.Dependencies(
                    store = CompanionSqliteStore(ctx),
                    fetcher = CompanionSnapshotFetcher(vault = vault, api = api),
                    clock = { currentNow },
                    hasNotificationPermission = { false },
                    postAlerts = { _, _ -> },
                    updateWidgets = {
                        val verifyStore = CompanionSqliteStore(ctx)
                        val loaded = verifyStore.load(includeWindowStates = false, includeAlertHistory = false)
                        observedOnlineDuringWidgetUpdate = loaded.lastSyncOnline
                        observedIssueDuringWidgetUpdate = loaded.lastConnectionIssue
                        verifyStore.close()
                    },
                )
            }

            val failingWorker = TestListenableWorkerBuilder<CompanionRefreshWorker>(appContext).build()
            assertEquals(ListenableWorker.Result.success(), failingWorker.doWork())

            assertEquals(false, observedOnlineDuringWidgetUpdate)
            assertEquals(ConnectionIssue.Revoked(ActiveChannel.TAILSCALE), observedIssueDuringWidgetUpdate)

            val persistedAfterFail = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertFalse(persistedAfterFail.lastSyncOnline)
            assertEquals(currentNow, persistedAfterFail.lastSyncAt)
            assertEquals(ConnectionIssue.Revoked(ActiveChannel.TAILSCALE), persistedAfterFail.lastConnectionIssue)

            // Subsequent success clears lastConnectionIssue and sets lastSyncOnline = true.
            failNext = false
            currentNow = Instant.parse("2026-12-01T13:20:00Z")
            val recoveringWorker = TestListenableWorkerBuilder<CompanionRefreshWorker>(appContext).build()
            assertEquals(ListenableWorker.Result.success(), recoveringWorker.doWork())

            assertEquals(true, observedOnlineDuringWidgetUpdate)
            assertNull(observedIssueDuringWidgetUpdate)

            val persistedAfterSuccess = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertTrue(persistedAfterSuccess.lastSyncOnline)
            assertEquals(currentNow, persistedAfterSuccess.lastSyncAt)
            assertNull(persistedAfterSuccess.lastConnectionIssue)
            store.close()
        }

    @Test
    fun repositoryPersistsFailureSyncHealthAndClearsItOnSubsequentSuccess() =
        runBlocking {
            val store = CompanionSqliteStore(appContext).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-repo",
                transportMode = TransportMode.TAILSCALE,
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
            )
            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890")
            var failNext = true
            var currentNow = Instant.parse("2026-12-01T13:30:00Z")

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            if (failNext) throw IOException("Host unreachable")
                            return HttpResponseData(200, validJson)
                        }
                    },
                )

            var observedOnlineOnWidgetUpdate: Boolean? = null
            val repo =
                LiveCompanionRepository(
                    appContext = appContext,
                    sqliteStore = store,
                    vault = vault,
                    api = api,
                    fixtureReader = ::readAsset,
                    clock = { currentNow },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {
                        observedOnlineOnWidgetUpdate = store.load(includeWindowStates = false, includeAlertHistory = false).lastSyncOnline
                    },
                )

            repo.refreshNowForTest()
            assertEquals(false, observedOnlineOnWidgetUpdate)
            val afterFail = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertFalse(afterFail.lastSyncOnline)
            assertEquals(currentNow, afterFail.lastSyncAt)
            assertTrue(afterFail.lastConnectionIssue is ConnectionIssue.TransportError)

            failNext = false
            currentNow = Instant.parse("2026-12-01T13:35:00Z")
            repo.refreshNowForTest()
            assertEquals(true, observedOnlineOnWidgetUpdate)
            val afterSuccess = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertTrue(afterSuccess.lastSyncOnline)
            assertEquals(currentNow, afterSuccess.lastSyncAt)
            assertNull(afterSuccess.lastConnectionIssue)

            repo.close()
        }

    @Test
    fun widgetRefreshActionEnqueuesDeduplicatedImmediateWorkWithKeepPolicy() =
        runBlocking {
            val store = CompanionSqliteStore(appContext).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-dedup",
                transportMode = TransportMode.TAILSCALE,
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
            )
            store.close()

            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890")
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ) = HttpResponseData(200, validJson)
                    },
                )
            val started = kotlinx.coroutines.CompletableDeferred<Unit>()
            val release = kotlinx.coroutines.CompletableDeferred<Unit>()
            var workerRuns = 0

            CompanionRefreshWorker.dependencyProvider = { ctx ->
                CompanionRefreshWorker.Dependencies(
                    store = CompanionSqliteStore(ctx),
                    fetcher = CompanionSnapshotFetcher(vault = vault, api = api),
                    clock = { Instant.parse("2026-12-01T13:40:00Z") },
                    hasNotificationPermission = { false },
                    postAlerts = { _, _ -> },
                    updateWidgets = {
                        workerRuns++
                        started.complete(Unit)
                        release.await()
                    },
                )
            }

            val config =
                Configuration
                    .Builder()
                    .setExecutor(SynchronousExecutor())
                    .build()
            WorkManagerTestInitHelper.initializeTestWorkManager(appContext, config)
            val workManager = WorkManager.getInstance(appContext)
            val fakeGlanceId = object : GlanceId {}

            RefreshWidgetAction().onAction(appContext, fakeGlanceId, actionParametersOf())
            started.await()

            val firstInfos = workManager.getWorkInfosForUniqueWork(CompanionRefreshWorker.IMMEDIATE_WORK_NAME).get()
            assertEquals(1, firstInfos.size)
            val firstId = firstInfos.single().id
            assertEquals(WorkInfo.State.RUNNING, firstInfos.single().state)

            // Second tap while running keeps the existing unique work item instead of stacking duplicates.
            RefreshWidgetAction().onAction(appContext, fakeGlanceId, actionParametersOf())
            val secondInfos = workManager.getWorkInfosForUniqueWork(CompanionRefreshWorker.IMMEDIATE_WORK_NAME).get()
            assertEquals(1, secondInfos.size)
            assertEquals(firstId, secondInfos.single().id)
            assertEquals(1, workerRuns)

            release.complete(Unit)
            Unit
        }

    @Test
    fun widgetIntentsAttachTypedDestinationsForUnpairedEmptyRemovedAndPresentStates() {
        val pairingIntent = CompanionWidgetIntents.pairingIntent(appContext)
        assertEquals(
            MainActivity.DESTINATION_PAIRING,
            pairingIntent.getStringExtra(MainActivity.EXTRA_DESTINATION),
        )
        assertNull(pairingIntent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID))

        val favoritesIntent = CompanionWidgetIntents.favoritesIntent(appContext)
        assertEquals(
            MainActivity.DESTINATION_FAVORITES,
            favoritesIntent.getStringExtra(MainActivity.EXTRA_DESTINATION),
        )
        assertNull(favoritesIntent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID))

        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        val entries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites =
                    listOf(
                        FavoriteMetricRef("test-anti-2", "claude"),
                        FavoriteMetricRef("removed-acc", "5h"),
                    ),
                now = Instant.parse("2026-12-01T12:41:00Z"),
            )

        val presentIntent = CompanionWidgetIntents.entryIntent(appContext, entries[0])
        assertEquals(
            MainActivity.DESTINATION_ACCOUNT_DETAIL,
            presentIntent.getStringExtra(MainActivity.EXTRA_DESTINATION),
        )
        assertEquals(
            "test-anti-2",
            presentIntent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID),
        )

        val removedIntent = CompanionWidgetIntents.entryIntent(appContext, entries[1])
        assertEquals(
            MainActivity.DESTINATION_FAVORITES,
            removedIntent.getStringExtra(MainActivity.EXTRA_DESTINATION),
        )
        assertNull(removedIntent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID))
    }

    @Test
    fun mainActivityRoutesPairingAndFavoritesExtrasWithSettingsBackStackAndNoMissingAccountNotice() {
        seedDemoSnapshot()

        // Cold launch with Pairing destination (unpaired card or auth-revoked badge).
        val pairingIntent = CompanionWidgetIntents.pairingIntent(appContext)
        ActivityScenario.launch<MainActivity>(pairingIntent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

            // Back returns to Settings, then Cotas.
            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }

        // Cold launch with Favorites destination (empty-favorites card or removed-account row).
        val favoritesIntent = CompanionWidgetIntents.favoritesIntent(appContext)
        ActivityScenario.launch<MainActivity>(favoritesIntent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-favorites").assertIsDisplayed()
            composeRule.onNodeWithText("A conta selecionada não está mais compartilhada.").assertDoesNotExist()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

            // On-screen back returns to Settings, then system back returns to Cotas.
            composeRule.onNodeWithTag("back-button").performClick()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
            composeRule.onNodeWithText("A conta selecionada não está mais compartilhada.").assertDoesNotExist()

            // Warm onNewIntent for AccountDetail replaces stack with [Cotas, AccountDetail].
            val warmAccountIntent = CompanionWidgetIntents.accountIntent(appContext, "test-anti-2")
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, warmAccountIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()

            // Warm onNewIntent for Favorites replaces stack with [Cotas, Settings, Favorites].
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, favoritesIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-favorites").assertIsDisplayed()
            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
        }
    }

    @Test
    fun mainActivityRoutesWarmHomeIntentAndRawWidgetHomeUriToCotas() {
        seedDemoSnapshot()
        val warmHomeIntent = CompanionWidgetIntents.homeIntent(appContext)
        val favoritesIntent = CompanionWidgetIntents.favoritesIntent(appContext)
        ActivityScenario.launch<MainActivity>(warmHomeIntent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

            // Navigate to Favorites, then verify warm onNewIntent for widget home resets back stack to Cotas.
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, favoritesIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-favorites").assertIsDisplayed()

            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, warmHomeIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

            // Navigate to Favorites again, then send raw openusage://widget/home without extra.
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, favoritesIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-favorites").assertIsDisplayed()

            val rawHomeIntent =
                Intent(appContext, MainActivity::class.java).apply {
                    data = android.net.Uri.parse("openusage://widget/home")
                }
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, rawHomeIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }

    @Test
    fun widgetMapperPreservesRemovedMetricLabelAndExpandsTalkBackDescriptions() {
        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        val entries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites =
                    listOf(
                        FavoriteMetricRef("test-anti-2", "claude"),
                        FavoriteMetricRef("removed-acc", "weekly"),
                    ),
                now = Instant.parse("2026-12-01T12:41:00Z"),
                connectionOnline = false,
            )

        assertEquals("Conta removida · weekly", CompanionWidgetStateMapper.formatRowTitle(entries[1]))
        val removedDesc = CompanionWidgetStateMapper.describeEntry(entries[1])
        assertTrue(removedDesc.contains("Conta removida"))
        assertTrue(removedDesc.contains("weekly"))
        assertTrue(removedDesc.contains("indisponível"))

        val staleDesc = CompanionWidgetStateMapper.describeEntry(entries[0])
        assertTrue(staleDesc.contains("desatualizado"))
        assertFalse(staleDesc.contains("Indisp."))
    }

    @Test
    fun refreshWorkerRecordsOfflineHealthAndUpdatesWidgetsOnParseErrors() =
        runBlocking {
            val store = CompanionSqliteStore(appContext).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val validSnap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-parse-err",
                transportMode = TransportMode.TAILSCALE,
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
            )
            store.evaluateAndCommitSnapshot(
                host = "host-parse-err",
                incomingSnapshot = validSnap,
                now = Instant.parse("2026-12-01T12:41:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = false,
            )

            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890")
            var payloadToReturn = "not-valid-json"
            var widgetUpdates = 0
            var clearRefreshingCalls = 0
            var postedAlertCount = 0

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData = HttpResponseData(200, payloadToReturn)
                    },
                )

            CompanionRefreshWorker.dependencyProvider = { ctx ->
                CompanionRefreshWorker.Dependencies(
                    store = CompanionSqliteStore(ctx),
                    fetcher = CompanionSnapshotFetcher(vault = vault, api = api),
                    clock = { Instant.parse("2026-12-01T13:50:00Z") },
                    hasNotificationPermission = { true },
                    postAlerts = { alerts, _ -> postedAlertCount += alerts.size },
                    updateWidgets = { widgetUpdates++ },
                    clearWidgetRefreshing = { clearRefreshingCalls++ },
                )
            }

            // Invalid JSON
            val invalidWorker = TestListenableWorkerBuilder<CompanionRefreshWorker>(appContext).build()
            assertEquals(ListenableWorker.Result.success(), invalidWorker.doWork())
            assertEquals(1, widgetUpdates)
            assertEquals(1, clearRefreshingCalls)
            assertEquals(0, postedAlertCount)
            val afterInvalid = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertFalse(afterInvalid.lastSyncOnline)
            assertTrue(afterInvalid.lastConnectionIssue is ConnectionIssue.TransportError)
            assertTrue(afterInvalid.lastSnapshotJson != null)

            // Unsupported major version
            payloadToReturn = """{"schemaVersion":99,"generatedAt":"2026-12-01T13:50:00Z","accounts":[]}"""
            val unsupportedWorker = TestListenableWorkerBuilder<CompanionRefreshWorker>(appContext).build()
            assertEquals(ListenableWorker.Result.success(), unsupportedWorker.doWork())
            assertEquals(2, widgetUpdates)
            assertEquals(2, clearRefreshingCalls)
            assertEquals(0, postedAlertCount)
            val afterUnsupported = store.load(includeWindowStates = false, includeAlertHistory = false)
            assertFalse(afterUnsupported.lastSyncOnline)
            val issue = afterUnsupported.lastConnectionIssue as ConnectionIssue.TransportError
            assertTrue(issue.message.contains("v99"))
            assertTrue(afterUnsupported.lastSnapshotJson != null)
            store.close()
        }
}
