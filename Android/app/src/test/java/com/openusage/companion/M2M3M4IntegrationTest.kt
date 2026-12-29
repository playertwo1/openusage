package com.openusage.companion

import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertContentDescriptionEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.work.ListenableWorker
import androidx.work.testing.TestListenableWorkerBuilder
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.network.PairResult
import com.openusage.companion.network.PairingQrParser
import com.openusage.companion.network.PairingQrPayload
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.network.StrictHttpsTransport
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.theme.CompanionTheme
import com.openusage.companion.widget.CompanionWidgetStateMapper
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class M2M3M4IntegrationTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private val context: Context
        get() = composeRule.activity.applicationContext

    private fun readAsset(path: String): String =
        context.assets
            .open(path)
            .bufferedReader(Charsets.UTF_8)
            .use { it.readText() }

    @Test
    fun strictApiClientRejectsHttpRedirectsAndOversizedPayloads() {
        val client =
            CompanionApiClient(
                object : CompanionTransport {
                    override fun execute(
                        method: String,
                        url: String,
                        bearerToken: String?,
                        jsonBody: String?,
                    ): HttpResponseData {
                        if (url.endsWith("/pair")) {
                            return HttpResponseData(200, """{"token":"abcdefghijklmnopqrstuvwxyz012345"}""")
                        }
                        return HttpResponseData(302, "", redirected = true)
                    }
                },
            )

        assertNull(client.validateHostUrl("http://pc.tailnet.ts.net"))
        assertNull(client.validateHostUrl("https://user:pass@pc.tailnet.ts.net"))
        assertNull(client.validateHostUrl("https://pc.tailnet.ts.net?foo=bar"))
        assertEquals("https://pc.tailnet.ts.net", client.validateHostUrl("https://pc.tailnet.ts.net/"))
        assertEquals(
            "https://bookfael.tail0d87d.ts.net:8444",
            client.validateHostUrl("bookfael.tail0d87d.ts.net:8444/"),
        )

        val parsedUriQr =
            PairingQrParser.parse(
                "openusage://pair?host=https%3A%2F%2Fbookfael.tail0d87d.ts.net%3A8444&code=849201",
                client::validateHostUrl,
            )
        assertEquals(PairingQrPayload("https://bookfael.tail0d87d.ts.net:8444", "849201"), parsedUriQr)
        val parsedJsonQr =
            PairingQrParser.parse(
                """{"host":"bookfael.tail0d87d.ts.net:8444","code":"849201"}""",
                client::validateHostUrl,
            )
        assertEquals(PairingQrPayload("https://bookfael.tail0d87d.ts.net:8444", "849201"), parsedJsonQr)
        assertNull(
            PairingQrParser.parse("openusage://pair?host=http%3A%2F%2Fevil.local&code=849201", client::validateHostUrl),
        )
        assertNull(
            PairingQrParser.parse("openusage://pair?host=https%3A%2F%2Fpc.ts.net&code=12", client::validateHostUrl),
        )

        val paired = client.pair("https://pc.tailnet.ts.net", "123456")
        assertTrue(paired is PairResult.Success)

        val redirected = client.fetchSnapshot("https://pc.tailnet.ts.net", "token")
        assertTrue(redirected is RemoteSnapshotResult.Error)

        val oversizedClient =
            CompanionApiClient(
                object : CompanionTransport {
                    override fun execute(
                        method: String,
                        url: String,
                        bearerToken: String?,
                        jsonBody: String?,
                    ): HttpResponseData = throw StrictHttpsTransport.PayloadTooLargeException()
                },
            )
        assertTrue(oversizedClient.fetchSnapshot("https://pc.tailnet.ts.net", "token") is RemoteSnapshotResult.Error)
    }

    @Test
    fun sqliteStorePersistsDedupAcrossRestartAndWipesCleanly() {
        val store = CompanionSqliteStore(context)
        store.wipeAll()
        val vault =
            object : SecretVault {
                private var token: String? = null
                private var bleToken: String? = null

                override fun saveToken(token: String) {
                    this.token = token
                }

                override fun readToken(): String? = token

                override fun saveBluetoothToken(token: String) {
                    this.bleToken = token
                }

                override fun readBluetoothToken(): String? = bleToken

                override fun clearBluetoothToken() {
                    bleToken = null
                }

                override fun clear() {
                    token = null
                    bleToken = null
                }
            }
        vault.saveToken("companion-secret-token-256bit-test")
        assertEquals("companion-secret-token-256bit-test", vault.readToken())

        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        val host = "https://pc.tailnet.ts.net"
        store.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = host,
            favorites = listOf(FavoriteMetricRef("test-anti-2", "claude")),
        )
        val commit1 =
            store.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = snap,
                now = Instant.parse("2026-12-01T12:41:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertEquals(3, commit1.newAlerts.size)

        // Simulate app restart with fresh SQLite store + fresh AlertEvaluator.
        val reloaded = CompanionSqliteStore(context).load()
        assertTrue(reloaded.isPaired)
        assertFalse(reloaded.demoMode)
        assertEquals(host, reloaded.hostUrl)
        assertEquals(1, reloaded.favorites.size)
        assertEquals(3, reloaded.alertHistory.size)

        val repeatAlerts =
            AlertEvaluator
                .evaluatePure(
                    host = host,
                    snapshot = snap,
                    prefs = AlertPreferences(notificationsPermissionGranted = true),
                    now = Instant.parse("2026-12-01T12:45:00Z"),
                    connectionOnline = true,
                    existingStates = reloaded.windowStates,
                ).emitted
        assertTrue("Persisted dedup key must prevent duplicate alert after restart", repeatAlerts.isEmpty())

        // Disconnect wipes both SQLite and Keystore token.
        val live =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(),
                fixtureReader = ::readAsset,
                ioDispatcher = Dispatchers.Unconfined,
                mainDispatcher = Dispatchers.Unconfined,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
        live.disconnectAndClearLocalData()
        assertNull(vault.readToken())
        val afterWipe = store.load()
        assertFalse(afterWipe.isPaired)
        assertNull(afterWipe.lastSnapshotJson)
        assertTrue(afterWipe.windowStates.isEmpty())
        assertTrue(afterWipe.favorites.isEmpty())
    }

    @Test
    fun sqliteStorePersistsMergedSnapshotPreventingTemporalRetractionAcrossReloads() {
        val dbName = "test_merged_snapshot_persistence.db"
        context.deleteDatabase(dbName)
        val store = CompanionSqliteStore(context, dbName = dbName)
        val host = "https://pc.tailnet.ts.net"

        fun snapshotWithReading(
            generatedAt: String,
            observedAt: String,
            usedPercent: Double,
        ): SnapshotV1 =
            SnapshotV1(
                schemaVersion = 1,
                generatedAt = Instant.parse(generatedAt),
                accounts =
                    listOf(
                        AccountSnapshot(
                            accountId = "cl-1",
                            provider = "claude",
                            label = "Claude Trabalho",
                            limits =
                                listOf(
                                    LimitSnapshot(
                                        metricId = "5h",
                                        kind = LimitKind.SESSION,
                                        label = "Janela de 5 h",
                                        usedPercent = usedPercent,
                                        observedAt = Instant.parse(observedAt),
                                        resetsAt = Instant.parse("2026-12-01T17:00:00Z"),
                                        windowId = "w-5h-1",
                                        status = LimitStatus.CURRENT,
                                    ),
                                ),
                        ),
                    ),
            )

        val newer =
            snapshotWithReading(
                generatedAt = "2026-12-01T12:41:00Z",
                observedAt = "2026-12-01T12:40:00Z",
                usedPercent = 82.0,
            )
        val older =
            snapshotWithReading(
                generatedAt = "2026-12-01T12:42:00Z",
                observedAt = "2026-12-01T12:35:00Z",
                usedPercent = 65.0,
            )
        val evenOlder =
            snapshotWithReading(
                generatedAt = "2026-12-01T12:43:00Z",
                observedAt = "2026-12-01T12:38:00Z",
                usedPercent = 70.0,
            )

        store.evaluateAndCommitSnapshot(
            host = host,
            incomingSnapshot = newer,
            now = Instant.parse("2026-12-01T12:41:00Z"),
            connectionOnline = true,
            notificationsPermissionGranted = true,
        )

        val commitAfterOlder =
            store.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = older,
                now = Instant.parse("2026-12-01T12:42:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertEquals(
            82.0,
            commitAfterOlder.mergedSnapshot.accounts
                .single()
                .limits
                .single()
                .usedPercent,
        )

        // Reload from SQLite (simulating app restart or Glance widget read) and verify merged reading was persisted.
        val reloadedJson = CompanionSqliteStore(context, dbName = dbName).load().lastSnapshotJson
        assertNotNull(reloadedJson)
        val reloaded = SnapshotParser.parse(reloadedJson!!, strictFields = true)
        assertTrue(reloaded is SnapshotParseResult.Success)
        val reloadedLimit =
            (reloaded as SnapshotParseResult.Success)
                .snapshot.accounts
                .single()
                .limits
                .single()
        assertEquals(82.0, reloadedLimit.usedPercent)
        assertEquals(Instant.parse("2026-12-01T12:40:00Z"), reloadedLimit.observedAt)

        // A subsequent commit with another older reading (12:38, still < 12:40) must continue preserving 12:40 (82%).
        val commitAfterEvenOlder =
            store.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = evenOlder,
                now = Instant.parse("2026-12-01T12:43:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        val finalLimit =
            commitAfterEvenOlder.mergedSnapshot.accounts
                .single()
                .limits
                .single()
        assertEquals(82.0, finalLimit.usedPercent)
        assertEquals(Instant.parse("2026-12-01T12:40:00Z"), finalLimit.observedAt)
        store.close()
    }

    @Test
    fun widgetMapperHandlesFavoritesStaleAndRemovedAccount() {
        val validJson = readAsset("fixtures/snapshot-valid.json")
        val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
        val entries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites =
                    listOf(
                        FavoriteMetricRef("test-co-1", "5h"),
                        FavoriteMetricRef("test-anti-2", "claude"),
                        FavoriteMetricRef("removed-acc", "5h"),
                    ),
                now = Instant.parse("2026-12-01T12:41:00Z"),
            )
        assertEquals(3, entries.size)
        assertEquals("Codex", entries[0].providerName)
        assertFalse(entries[0].isStale)
        assertEquals("Antigravity", entries[1].providerName)
        assertFalse(entries[1].isUnavailable)
        assertEquals("Conta removida", entries[2].providerName)
        assertTrue(entries[2].isUnavailable)

        val staleEntries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snap,
                favorites = listOf(FavoriteMetricRef("test-co-1", "5h")),
                now = Instant.parse("2026-12-01T14:00:00Z"),
            )
        assertTrue(staleEntries[0].isStale)
    }

    @Test
    fun workerSkipsSafelyWhenUnpaired() =
        runBlocking {
            CompanionSqliteStore(context).wipeAll()
            val worker = TestListenableWorkerBuilder<CompanionRefreshWorker>(context).build()
            val result = worker.doWork()
            assertEquals(ListenableWorker.Result.success(), result)
        }

    @Test
    fun externalDeepLinkOpensExactAccountOrRedirectsWhenMissing() {
        val repo = SimulatedCompanionRepository.fromContext(context)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(
                    uiState = state,
                    onEvent = vm::onEvent,
                    externalAccountId = "test-anti-2",
                )
            }
        }
        composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
        composeRule.onNodeWithText("Claude no Antigravity").assertIsDisplayed()
    }

    @Test
    fun pairingDeepLinkPrefillsHostAndShowsScanButton() {
        val repo = SimulatedCompanionRepository.fromContext(context)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(
                    uiState = state,
                    onEvent = vm::onEvent,
                    externalPairing = PairingQrPayload("https://bookfael.tail0d87d.ts.net:8444", "654321"),
                )
            }
        }
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.onNodeWithTag("btn-scan-qr").assertIsDisplayed()
        composeRule.onNodeWithText("https://bookfael.tail0d87d.ts.net:8444").assertIsDisplayed()
        composeRule.onNodeWithText("654321").assertIsDisplayed()
    }
}

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class MainActivityDeepLinkTest {
    @get:Rule
    val composeRule = createEmptyComposeRule()

    private val appContext: Context
        get() = ApplicationProvider.getApplicationContext()

    private fun seedDemoSnapshot() {
        val store = CompanionSqliteStore(appContext)
        store.wipeAll()
        store.saveConfig(
            isPaired = true,
            demoMode = true,
            hostUrl = "https://bookfael.tail0d87d.ts.net:8444",
            favorites = emptyList(),
        )
    }

    @Test
    fun coldLaunchPairingDeepLinkRetainsScreenSurvivesRotationAndPopsViaBackButton() {
        seedDemoSnapshot()
        val intent =
            Intent(
                Intent.ACTION_VIEW,
                Uri.parse("openusage://pair?host=https%3A%2F%2Fbookfael.tail0d87d.ts.net%3A8444&code=849201"),
                appContext,
                MainActivity::class.java,
            )

        ActivityScenario.launch<MainActivity>(intent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
            composeRule.onNodeWithText("https://bookfael.tail0d87d.ts.net:8444").assertIsDisplayed()
            composeRule.onNodeWithText("849201").assertIsDisplayed()
            composeRule.onNodeWithText("Ajustes").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

            // Configuration change must preserve both PairingScreen prefill and seeded parent stack.
            scenario.recreate()
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
            composeRule.onNodeWithText("https://bookfael.tail0d87d.ts.net:8444").assertIsDisplayed()
            composeRule.onNodeWithText("849201").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

            // On-screen back pops Pairing -> Settings -> Cotas.
            composeRule.onNodeWithTag("back-button").performClick()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").performClick()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }

    @Test
    fun coldLaunchPairingDeepLinkPopsViaSystemBackToSettingsThenCotas() {
        seedDemoSnapshot()
        val intent =
            Intent(
                Intent.ACTION_VIEW,
                Uri.parse("openusage://pair?host=https%3A%2F%2Fbookfael.tail0d87d.ts.net%3A8444&code=849201"),
                appContext,
                MainActivity::class.java,
            )

        ActivityScenario.launch<MainActivity>(intent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()

            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }

    @Test
    fun coldLaunchAccountNotificationDeepLinkRetainsScreenSurvivesRotationAndPopsToCotas() {
        seedDemoSnapshot()
        val intent =
            Intent(appContext, MainActivity::class.java).apply {
                putExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID, "test-anti-2")
            }

        ActivityScenario.launch<MainActivity>(intent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
            composeRule.onNodeWithText("Claude no Antigravity").assertIsDisplayed()
            composeRule.onNodeWithText("Cotas").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")

            // Configuration change must keep AccountDetail and its Cotas parent.
            scenario.recreate()
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")

            // System back pops to Cotas.
            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }

        // Verify on-screen back parity on a fresh cold launch.
        ActivityScenario.launch<MainActivity>(intent).use {
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").performClick()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }

    @Test
    fun warmDeepLinksViaOnNewIntentReplaceStackWithSyntheticParentHierarchy() {
        seedDemoSnapshot()
        val launchIntent = Intent(appContext, MainActivity::class.java)

        ActivityScenario.launch<MainActivity>(launchIntent).use { scenario ->
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

            // Navigate to Alerts so the stack is [Cotas, Alerts].
            composeRule.onNodeWithTag("btn-open-alerts").performClick()
            composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()

            // Deliver warm pairing deep link -> replaces stack with [Cotas, Settings, Pairing].
            val warmPairIntent =
                Intent(
                    Intent.ACTION_VIEW,
                    Uri.parse("openusage://pair?host=https%3A%2F%2Fbookfael.tail0d87d.ts.net%3A8444&code=112233"),
                    appContext,
                    MainActivity::class.java,
                )
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, warmPairIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
            composeRule.onNodeWithText("112233").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

            // System back pops to Settings (not Alerts).
            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

            // Deliver warm quota alert deep link while on Settings -> replaces stack with [Cotas, AccountDetail].
            val warmAccountIntent =
                Intent(appContext, MainActivity::class.java).apply {
                    putExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID, "test-anti-2")
                }
            scenario.onActivity { activity ->
                val onNewIntent = MainActivity::class.java.getDeclaredMethod("onNewIntent", Intent::class.java)
                onNewIntent.isAccessible = true
                onNewIntent.invoke(activity, warmAccountIntent)
            }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
            composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")

            // System back pops to Cotas (not Settings).
            scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            composeRule.waitForIdle()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }
}
