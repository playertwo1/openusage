package com.openusage.companion

import android.content.Context
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.work.ListenableWorker
import androidx.work.testing.TestListenableWorkerBuilder
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.CompanionSnapshotFetcher
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.data.TransportMode
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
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
import com.openusage.companion.network.StrictHttpsTransport
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.settings.SettingsScreen
import com.openusage.companion.ui.theme.CompanionTheme
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.After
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
import java.security.SecureRandom
import java.time.Instant
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class ConnectionIssueAndUnifiedSyncTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private val context: Context
        get() = composeRule.activity.applicationContext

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
    fun missingCredentialsEmitsTypedIssueAndRoutesDirectlyToPairing() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val snap = (SnapshotParser.parse(validJson) as SnapshotParseResult.Success).snapshot
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-missing",
                favorites = emptyList(),
            )
            store.evaluateAndCommitSnapshot(
                host = "host-missing",
                incomingSnapshot = snap,
                now = Instant.parse("2026-12-01T12:41:00Z"),
                connectionOnline = true,
                notificationsPermissionGranted = false,
            )

            val emptyVault = InMemoryVault(tailscaleToken = null, bluetoothToken = null)
            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = emptyVault,
                    api = CompanionApiClient(),
                    fixtureReader = ::readAsset,
                    clock = { Instant.parse("2026-12-01T13:41:00Z") },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            repo.refreshNowForTest()

            val ui = repo.state.value
            assertEquals(ConnectionIssue.MissingCredentials, ui.connectionIssue)
            assertNull(ui.schemaWarning)
            assertFalse(ui.connectionOnline)
            assertNotNull("Cached snapshot must be preserved", ui.snapshot)

            composeRule.setContent {
                CompanionTheme {
                    CompanionApp(uiState = ui, onEvent = {})
                }
            }
            composeRule.onNodeWithText("Reconexão necessária").assertIsDisplayed()
            composeRule.onNodeWithTag("btn-repair-connection").assertIsDisplayed().performClick()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()

            repo.close()
        }

    @Test
    fun http401RevocationRoutesDirectlyToTailscalePairing() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-401",
                transportMode = TransportMode.TAILSCALE,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(tailscaleToken = "revoked-token-1234567890")
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ) = HttpResponseData(401, """{"error":"unauthorized"}""")
                    },
                )
            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = api,
                    fixtureReader = ::readAsset,
                    clock = { Instant.parse("2026-12-01T13:41:00Z") },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            repo.refreshNowForTest()

            val ui = repo.state.value
            assertEquals(ConnectionIssue.Revoked(ActiveChannel.TAILSCALE), ui.connectionIssue)
            assertNull(ui.schemaWarning)
            assertFalse(ui.connectionOnline)

            composeRule.setContent {
                CompanionTheme {
                    CompanionApp(uiState = ui, onEvent = {})
                }
            }
            composeRule.onNodeWithText("Reconexão necessária").assertIsDisplayed()
            composeRule.onNodeWithTag("btn-repair-connection").performClick()
            composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()

            repo.close()
        }

    @Test
    fun bluetoothUnauthorizedRoutesDirectlyToBluetoothPairing() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "",
                hostId = "host-ble-401",
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Galaxy Book",
                transportMode = TransportMode.BLUETOOTH,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(bluetoothToken = "revoked-ble-token-12345678")
            val bleClient =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ) = BluetoothControlExchange("""{"ok":false,"op":"snapshot","error":"unauthorized"}""".toByteArray())
                    },
                )
            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = CompanionApiClient(),
                    bluetoothClient = bleClient,
                    fixtureReader = ::readAsset,
                    clock = { Instant.parse("2026-12-01T13:41:00Z") },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            repo.refreshNowForTest()

            val ui = repo.state.value
            assertEquals(ConnectionIssue.Revoked(ActiveChannel.BLUETOOTH), ui.connectionIssue)
            assertNull(ui.schemaWarning)

            composeRule.setContent {
                CompanionTheme {
                    CompanionApp(uiState = ui, onEvent = {})
                }
            }
            composeRule.onNodeWithText("Reconexão necessária").assertIsDisplayed()
            composeRule.onNodeWithTag("btn-repair-connection").performClick()
            composeRule.onNodeWithTag("screen-bluetooth-pairing").assertIsDisplayed()

            repo.close()
        }

    @Test
    fun tailscaleErrorPropagatesExactMessageAndClearsEarlierSchemaWarning() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-err",
                transportMode = TransportMode.TAILSCALE,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890")
            var step = 0
            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData =
                            if (step == 0) {
                                HttpResponseData(200, """{"schemaVersion":2,"generatedAt":"2026-12-01T12:45:00Z","accounts":[]}""")
                            } else {
                                throw StrictHttpsTransport.PayloadTooLargeException()
                            }
                    },
                )
            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = api,
                    fixtureReader = ::readAsset,
                    clock = { Instant.parse("2026-12-01T13:41:00Z") },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            // First refresh sets a schemaWarning for unsupported v2 contract.
            repo.refreshNowForTest()
            assertNotNull(repo.state.value.schemaWarning)
            assertTrue(
                repo.state.value.schemaWarning
                    .orEmpty()
                    .contains("v2"),
            )

            // Second refresh fails with RemoteSnapshotResult.Error -> clears schemaWarning and propagates exact message.
            step = 1
            repo.refreshNowForTest()

            val ui = repo.state.value
            assertNull("Stale schemaWarning must be cleared on retry", ui.schemaWarning)
            assertEquals(
                ConnectionIssue.TransportError(ActiveChannel.TAILSCALE, "Resposta acima de 256 KiB."),
                ui.connectionIssue,
            )

            composeRule.setContent {
                CompanionTheme {
                    CompanionApp(uiState = ui, onEvent = {})
                }
            }
            composeRule.onNodeWithText("Resposta acima de 256 KiB.").assertIsDisplayed()
            composeRule.onNodeWithTag("btn-retry-connection").assertIsDisplayed()
            composeRule.onNodeWithTag("btn-connection-settings").assertIsDisplayed()

            repo.close()
        }

    @Test
    fun unpairedTransportModeEmitsIssueAndSettingsDisablesUnpairedRowsAndResetsToAuto() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "",
                bluetoothDeviceAddress = "",
                transportMode = TransportMode.BLUETOOTH,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(tailscaleToken = "valid-token-1234567890", bluetoothToken = null)
            val repo =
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

            repo.refreshNowForTest()
            assertEquals(
                ConnectionIssue.UnpairedTransportMode(TransportMode.BLUETOOTH),
                repo.state.value.connectionIssue,
            )

            val events = mutableListOf<CompanionEvent>()
            val uiWithUnpairedActive =
                CompanionUiState(
                    isPaired = true,
                    demoMode = false,
                    hostUrl = "https://pc.tailnet.ts.net",
                    hostId = "",
                    bluetoothDeviceAddress = "",
                    transportMode = TransportMode.BLUETOOTH,
                    hasTailscaleToken = true,
                    hasBluetoothToken = false,
                    hasLanToken = true,
                )
            composeRule.setContent {
                CompanionTheme {
                    SettingsScreen(
                        uiState = uiWithUnpairedActive,
                        onBackToCotas = {},
                        onOpenPairing = {},
                        onOpenBluetoothPairing = {},
                        onOpenFavorites = {},
                        onEvent = { events += it },
                    )
                }
            }
            composeRule.waitForIdle()

            // Active unavailable mode automatically resets to AUTO.
            assertTrue(events.contains(CompanionEvent.SetTransportMode(TransportMode.AUTO)))

            // Unpaired BLUETOOTH and WIFI rows are disabled and labeled "Não pareado".
            composeRule.onNodeWithTag("transport-BLUETOOTH").assertIsNotEnabled()
            composeRule.onNodeWithTag("transport-WIFI").assertIsNotEnabled()
            assertTrue(composeRule.onAllNodesWithText("Não pareado").fetchSemanticsNodes().size >= 2)

            repo.close()
        }

    @Test
    fun bluetoothPairingSchedulesWorkAndWorkerRefreshesViaLanWithBluetoothToken() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            val validJson = readAsset("fixtures/snapshot-valid.json")
            val bleToken = "ble-token-0123456789abcdef"
            val hostId = "host-ble-only"
            val vault = InMemoryVault()
            var workScheduledCount = 0

            val fakeBle =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            val req = JSONObject(String(controlWrite, Charsets.UTF_8))
                            return if (req.optString("op") == "pair") {
                                BluetoothControlExchange(
                                    """{"ok":true,"op":"pair","hostId":"$hostId","deviceId":"dev-ble","token":"$bleToken"}""".toByteArray(),
                                )
                            } else {
                                BluetoothControlExchange("""{"ok":false,"op":"snapshot","error":"initializing"}""".toByteArray())
                            }
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = CompanionApiClient(),
                    bluetoothClient = fakeBle,
                    fixtureReader = ::readAsset,
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = { workScheduledCount++ },
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            repo.pairWithBluetooth("11:22:33:44:55:66", "Galaxy Book", "654321")
            assertEquals("pairWithBluetooth() must schedule background work", 1, workScheduledCount)
            assertEquals("", store.load().hostUrl)
            assertEquals(hostId, store.load().hostId)
            assertEquals(bleToken, vault.readBluetoothToken())

            // Now run CompanionRefreshWorker with blank hostUrl, hostId + Bluetooth token, and fake LAN transport.
            var lanDiscoveredHost: String? = null
            val postedAlerts = mutableListOf<LocalAlertRecord>()
            var widgetUpdatedCount = 0
            val fakeLan =
                LanCompanionClient(
                    transport =
                        object : LanTransport {
                            override fun discover(
                                hostId: String,
                                timeoutMs: Int,
                            ): String {
                                lanDiscoveredHost = hostId
                                return "192.168.1.42"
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

            CompanionRefreshWorker.dependencyProvider = { appCtx ->
                CompanionRefreshWorker.Dependencies(
                    store = CompanionSqliteStore(appCtx),
                    fetcher =
                        CompanionSnapshotFetcher(
                            vault = vault,
                            api = CompanionApiClient(),
                            lanClient = fakeLan,
                            bluetoothClient = null,
                        ),
                    clock = { Instant.parse("2026-12-01T12:41:00Z") },
                    hasNotificationPermission = { true },
                    postAlerts = { alerts, _ -> postedAlerts.addAll(alerts) },
                    updateWidgets = { widgetUpdatedCount++ },
                )
            }

            val worker = TestListenableWorkerBuilder<CompanionRefreshWorker>(context).build()
            val result = worker.doWork()

            assertEquals(ListenableWorker.Result.success(), result)
            assertEquals(hostId, lanDiscoveredHost)
            assertNotNull("Worker must persist snapshot fetched via LAN", store.load().lastSnapshotJson)
            assertTrue("Worker must emit remaining-quota alerts from LAN snapshot", postedAlerts.isNotEmpty())
            assertEquals(1, widgetUpdatedCount)

            repo.close()
        }
}
