package com.openusage.companion

import android.content.Context
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.assertHasClickAction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextClearance
import androidx.compose.ui.test.performTextInput
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.PairingScreen
import com.openusage.companion.ui.theme.CompanionTheme
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class PairingStateAndNavigationTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private val context: Context
        get() = composeRule.activity.applicationContext

    private class InMemoryVault(
        @Volatile private var tailscaleToken: String? = null,
        @Volatile private var bluetoothToken: String? = null,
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

    private fun newCleanStore(dbName: String): CompanionSqliteStore {
        context.deleteDatabase(dbName)
        return CompanionSqliteStore(context, dbName = dbName)
    }

    private fun awaitCondition(
        timeoutMs: Long = 5_000L,
        predicate: () -> Boolean,
    ) {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            if (predicate()) return
            Thread.sleep(15L)
        }
        assertTrue("Condition was not met within ${timeoutMs}ms", predicate())
    }

    @Test
    fun pairWithHostGuardsConcurrentRequestsAndResetsIsPairingInFinally() {
        val store = newCleanStore("pairing_guard_tailscale.db")
        val vault = InMemoryVault()
        val pairCalls = AtomicInteger(0)
        val blePairCalls = AtomicInteger(0)
        val firstPairStarted = CountDownLatch(1)
        val releaseFirstPair = CountDownLatch(1)

        val api =
            CompanionApiClient(
                object : CompanionTransport {
                    override fun execute(
                        method: String,
                        url: String,
                        bearerToken: String?,
                        jsonBody: String?,
                    ): HttpResponseData {
                        if (!url.endsWith("/pair")) {
                            return HttpResponseData(
                                200,
                                """{"schemaVersion":1,"generatedAt":"2026-12-01T12:41:00Z","accounts":[]}""",
                            )
                        }
                        val callNum = pairCalls.incrementAndGet()
                        if (callNum == 1) {
                            firstPairStarted.countDown()
                            assertTrue(releaseFirstPair.await(5, TimeUnit.SECONDS))
                            return HttpResponseData(400, """{"error":"invalid_code"}""")
                        }
                        return HttpResponseData(200, """{"token":"tok-1234567890abcdef","hostId":"host-1"}""")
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
                        blePairCalls.incrementAndGet()
                        return BluetoothControlExchange("""{"ok":false,"op":"pair","error":"rejected"}""".toByteArray())
                    }
                },
            )

        val repo =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = api,
                bluetoothClient = bleClient,
                fixtureReader = { "" },
                ioDispatcher = Dispatchers.IO,
                mainDispatcher = Dispatchers.Unconfined,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

        try {
            repo.pairWithHost("https://pc.tailnet.ts.net", "ABCD-1234")
            assertTrue(firstPairStarted.await(5, TimeUnit.SECONDS))
            assertTrue(repo.state.value.isPairing)
            assertFalse(repo.state.value.isRefreshing)

            // Duplicate Tailscale and concurrent Bluetooth requests must be ignored.
            repo.pairWithHost("https://pc.tailnet.ts.net", "ABCD-1234")
            repo.pairWithBluetooth("AA:BB:CC:DD:EE:FF", "Notebook", "123456")
            assertEquals(1, pairCalls.get())
            assertEquals(0, blePairCalls.get())

            // Release first pairing with failure -> finally must reset isPairing and release guard.
            releaseFirstPair.countDown()
            awaitCondition { !repo.state.value.isPairing }
            assertEquals(1, pairCalls.get())

            // Subsequent attempt is now allowed.
            val succeeded = AtomicBoolean(false)
            repo.pairWithHost("https://pc.tailnet.ts.net", "EFGH-5678") {
                succeeded.set(true)
            }
            awaitCondition { succeeded.get() && !repo.state.value.isPairing }
            assertEquals(2, pairCalls.get())
            assertTrue(repo.state.value.isPaired)
        } finally {
            releaseFirstPair.countDown()
            repo.close()
        }
    }

    @Test
    fun pairWithBluetoothGuardsConcurrentRequestsAndResetsIsPairingOnError() {
        val store = newCleanStore("pairing_guard_ble.db")
        val vault = InMemoryVault()
        val bleCalls = AtomicInteger(0)
        val firstStarted = CountDownLatch(1)
        val releaseFirst = CompletableDeferred<Unit>()

        val bleClient =
            BluetoothCompanionClient(
                object : BluetoothGattTransport {
                    override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                    override suspend fun exchange(
                        deviceAddress: String,
                        controlWrite: ByteArray,
                        timeoutMs: Long,
                    ): BluetoothControlExchange {
                        val payload = controlWrite.decodeToString()
                        if (!payload.contains("\"op\":\"pair\"")) {
                            return BluetoothControlExchange("""{"ok":true,"op":"snapshot"}""".toByteArray())
                        }
                        val callNum = bleCalls.incrementAndGet()
                        if (callNum == 1) {
                            firstStarted.countDown()
                            releaseFirst.await()
                            error("GATT link dropped")
                        }
                        return BluetoothControlExchange(
                            """{"ok":true,"op":"pair","hostId":"host-ble-2","deviceId":"dev-2","token":"ble-tok-1234567890"}"""
                                .toByteArray(),
                        )
                    }
                },
            )

        val repo =
            LiveCompanionRepository(
                appContext = context,
                sqliteStore = store,
                vault = vault,
                api = CompanionApiClient(),
                bluetoothClient = bleClient,
                fixtureReader = { "" },
                ioDispatcher = Dispatchers.IO,
                mainDispatcher = Dispatchers.Unconfined,
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )

        try {
            repo.pairWithBluetooth("AA:BB:CC:DD:EE:FF", "Galaxy Book", "123456")
            assertTrue(firstStarted.await(5, TimeUnit.SECONDS))
            assertTrue(repo.state.value.isPairing)

            // Duplicate tap must be ignored while first call is in flight.
            repo.pairWithBluetooth("AA:BB:CC:DD:EE:FF", "Galaxy Book", "123456")
            assertEquals(1, bleCalls.get())

            // Release with exception -> finally resets isPairing so form is never locked.
            releaseFirst.complete(Unit)
            awaitCondition { !repo.state.value.isPairing }
            assertEquals(1, bleCalls.get())

            val succeeded = AtomicBoolean(false)
            repo.pairWithBluetooth("AA:BB:CC:DD:EE:FF", "Galaxy Book", "654321") {
                succeeded.set(true)
            }
            awaitCondition { succeeded.get() && !repo.state.value.isPairing }
            assertEquals(2, bleCalls.get())
            assertTrue(repo.state.value.isBluetoothPaired)
        } finally {
            releaseFirst.complete(Unit)
            repo.close()
        }
    }

    @Test
    fun concurrentRefreshDoesNotClearIsPairingWhilePairingIsInFlight() =
        runBlocking {
            val store = newCleanStore("pairing_vs_refresh.db")
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = "host-1",
                transportMode = TransportMode.TAILSCALE,
                favorites = emptyList(),
            )
            val vault = InMemoryVault(tailscaleToken = "existing-token-1234567890")
            val pairStarted = CountDownLatch(1)
            val releasePair = CountDownLatch(1)

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            if (url.endsWith("/pair")) {
                                pairStarted.countDown()
                                assertTrue(releasePair.await(5, TimeUnit.SECONDS))
                                return HttpResponseData(400, """{"error":"invalid_code"}""")
                            }
                            return HttpResponseData(
                                200,
                                """{"schemaVersion":1,"generatedAt":"2026-12-01T12:41:00Z","accounts":[]}""",
                            )
                        }
                    },
                )

            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = api,
                    fixtureReader = { "" },
                    clock = { Instant.parse("2026-12-01T12:41:00Z") },
                    ioDispatcher = Dispatchers.IO,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = {},
                    updateWidgets = {},
                )

            try {
                repo.pairWithHost("https://pc.tailnet.ts.net", "ABCD-1234")
                assertTrue(pairStarted.await(5, TimeUnit.SECONDS))
                assertTrue(repo.state.value.isPairing)

                // Run a full refresh while pairing is still in flight.
                repo.refreshNowForTest()

                assertFalse("Refresh must finish and clear isRefreshing", repo.state.value.isRefreshing)
                assertTrue("Refresh completion must NOT clear isPairing", repo.state.value.isPairing)

                releasePair.countDown()
                awaitCondition { !repo.state.value.isPairing }
            } finally {
                releasePair.countDown()
                repo.close()
            }
        }

    @Test
    fun pairingScreenDisablesButtonAndShowsSpinnerWhilePairing() {
        val events = mutableListOf<CompanionEvent>()
        val busyState =
            CompanionUiState(
                isPaired = false,
                demoMode = false,
                isPairing = true,
                hostUrl = "https://pc.tailnet.ts.net",
            )

        composeRule.setContent {
            CompanionTheme {
                PairingScreen(
                    uiState = busyState,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule.onNodeWithTag("btn-scan-qr").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("input-host-url").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("input-pair-code").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("text-pair-prereq").assertDoesNotExist()
        composeRule.onNodeWithTag("btn-submit-pair").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("spinner-submit-pair").assertIsDisplayed()
        composeRule.onNodeWithText("Conectando…").assertIsDisplayed()
        composeRule.onNodeWithText("Conectar").assertDoesNotExist()

        composeRule.onNodeWithTag("btn-submit-pair").performClick()
        assertTrue("Disabled pairing button must ignore extra taps", events.isEmpty())
    }

    @Test
    fun pairingScreenGatesSubmitOnBlankInputsAndSupportsImeNextAndDone() {
        val events = mutableListOf<CompanionEvent>()
        var isPairing by mutableStateOf(false)

        composeRule.setContent {
            CompanionTheme {
                PairingScreen(
                    uiState =
                        CompanionUiState(
                            isPaired = false,
                            demoMode = false,
                            isPairing = isPairing,
                            hostUrl = "",
                        ),
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = { events += it },
                )
            }
        }

        // Blank inputs: submit disabled and prerequisite hint visible.
        composeRule.onNodeWithTag("btn-submit-pair").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("text-pair-prereq").assertIsDisplayed()

        // Whitespace-only inputs must keep submit disabled and ignore IME Done.
        composeRule.onNodeWithTag("input-host-url").performTextInput("   ")
        composeRule.onNodeWithTag("input-pair-code").performTextInput("   ")
        composeRule.onNodeWithTag("btn-submit-pair").assertIsNotEnabled()
        composeRule.onNodeWithTag("input-pair-code").performImeAction()
        assertTrue("Whitespace-only IME Done must not dispatch SubmitPairing", events.isEmpty())

        // Enter valid host and press IME Next -> moves focus to code input.
        composeRule.onNodeWithTag("input-host-url").performTextClearance()
        composeRule.onNodeWithTag("input-host-url").performTextInput("https://pc.tailnet.ts.net")
        composeRule.onNodeWithTag("input-host-url").performImeAction()
        composeRule.onNodeWithTag("input-pair-code").assertIsFocused()
        composeRule.onNodeWithTag("btn-submit-pair").assertIsNotEnabled()
        composeRule.onNodeWithTag("text-pair-prereq").assertIsDisplayed()

        // Enter valid code -> prerequisite hint hides, submit enables, IME Done dispatches SubmitPairing.
        composeRule.onNodeWithTag("input-pair-code").performTextClearance()
        composeRule.onNodeWithTag("input-pair-code").performTextInput("ABCD-1234")
        composeRule.onNodeWithTag("text-pair-prereq").assertDoesNotExist()
        composeRule.onNodeWithTag("btn-submit-pair").assertIsEnabled()
        composeRule.onNodeWithTag("input-pair-code").performImeAction()

        assertEquals(1, events.size)
        val submitEvent = events.single() as CompanionEvent.SubmitPairing
        assertEquals("https://pc.tailnet.ts.net", submitEvent.hostUrl)
        assertEquals("ABCD-1234", submitEvent.code)

        // When pairing becomes busy, inputs and QR scan button lock.
        isPairing = true
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("btn-scan-qr").assertIsNotEnabled()
        composeRule.onNodeWithTag("input-host-url").assertIsNotEnabled()
        composeRule.onNodeWithTag("input-pair-code").assertIsNotEnabled()
        composeRule.onNodeWithTag("btn-submit-pair").assertIsNotEnabled()
    }

    @Test
    fun bluetoothPairingScreenUsesIsPairingForBusyStateAndIgnoresIsRefreshing() {
        val events = mutableListOf<CompanionEvent>()
        val refreshingNotPairingState =
            CompanionUiState(
                isPaired = false,
                demoMode = false,
                isRefreshing = true,
                isPairing = false,
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Galaxy Book",
            )

        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = refreshingNotPairingState,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule.onNodeWithTag("input-ble-pair-code").performTextInput("123456")
        composeRule.onNodeWithTag("btn-submit-ble-pair").assertIsDisplayed().assertIsEnabled()
        composeRule.onNodeWithText("Confirmar e parear").assertIsDisplayed()
    }

    @Test
    fun bluetoothPairingScreenDisablesButtonAndShowsSpinnerWhilePairing() {
        val events = mutableListOf<CompanionEvent>()
        val busyState =
            CompanionUiState(
                isPaired = false,
                demoMode = false,
                isPairing = true,
                bluetoothDeviceAddress = "AA:BB:CC:DD:EE:FF",
                bluetoothHostLabel = "Galaxy Book",
            )

        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = busyState,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule.onNodeWithTag("btn-scan-bluetooth").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("input-ble-pair-code").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("btn-submit-ble-pair").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("spinner-submit-ble-pair").assertIsDisplayed()
        composeRule.onNodeWithText("Pareando…").assertIsDisplayed()
        composeRule.onNodeWithText("Confirmar e parear").assertDoesNotExist()

        composeRule.onNodeWithTag("btn-submit-ble-pair").performClick()
        assertTrue("Disabled Bluetooth pairing button must ignore extra taps", events.isEmpty())
    }

    @Test
    fun bluetoothPairingScreenShowsScanSpinnerAndSupportsImeDoneGating() {
        val events = mutableListOf<CompanionEvent>()
        val host = DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:FF", displayName = "Notebook")
        var uiState by mutableStateOf(
            CompanionUiState(
                isPaired = false,
                demoMode = false,
                isScanningBluetooth = true,
                isPairing = false,
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                discoveredBluetoothHosts = listOf(host),
            ),
        )

        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = uiState,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = { events += it },
                )
            }
        }

        // Scanning state disables scan button and shows spinner alongside scanning label.
        composeRule.onNodeWithTag("btn-scan-bluetooth").assertIsDisplayed().assertIsNotEnabled()
        composeRule.onNodeWithTag("spinner-scan-bluetooth").assertIsDisplayed()
        composeRule.onNodeWithText("Buscando notebooks…").assertIsDisplayed()

        // Scan completes without a host selected: IME Done with code must not dispatch.
        uiState = uiState.copy(isScanningBluetooth = false)
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("btn-scan-bluetooth").assertIsEnabled()
        composeRule.onNodeWithTag("spinner-scan-bluetooth").assertDoesNotExist()

        composeRule.onNodeWithTag("input-ble-pair-code").performTextInput("123456")
        composeRule.onNodeWithTag("btn-submit-ble-pair").assertIsNotEnabled()
        composeRule.onNodeWithTag("input-ble-pair-code").performImeAction()
        assertTrue("IME Done without selected host must not dispatch SubmitBluetoothPairing", events.isEmpty())

        // Select host, then test whitespace-only code -> IME Done must not dispatch.
        composeRule.onNodeWithText("Notebook").performClick()
        composeRule.onNodeWithTag("input-ble-pair-code").performTextClearance()
        composeRule.onNodeWithTag("input-ble-pair-code").performTextInput("   ")
        composeRule.onNodeWithTag("btn-submit-ble-pair").assertIsNotEnabled()
        composeRule.onNodeWithTag("input-ble-pair-code").performImeAction()
        assertTrue("IME Done with whitespace-only code must not dispatch SubmitBluetoothPairing", events.isEmpty())

        // Enter valid code -> IME Done dispatches SubmitBluetoothPairing.
        composeRule.onNodeWithTag("input-ble-pair-code").performTextClearance()
        composeRule.onNodeWithTag("input-ble-pair-code").performTextInput("654321")
        composeRule.onNodeWithTag("btn-submit-ble-pair").assertIsEnabled()
        composeRule.onNodeWithTag("input-ble-pair-code").performImeAction()

        assertEquals(1, events.size)
        val submitEvent = events.single() as CompanionEvent.SubmitBluetoothPairing
        assertEquals(host.address, submitEvent.deviceAddress)
        assertEquals(host.displayName, submitEvent.hostLabel)
        assertEquals("654321", submitEvent.code)
    }

    @Test
    fun unpairedCotasScreenShowsTailscaleAndBluetoothActionsWithCotasBackLabels() {
        val unpairedState =
            CompanionUiState(
                isPaired = false,
                demoMode = false,
                hostUrl = "",
                hostId = "",
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                connectionOnline = false,
                snapshot = null,
            )

        composeRule.setContent {
            CompanionTheme {
                CompanionApp(
                    uiState = unpairedState,
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        composeRule.onNodeWithText("Conecte seu celular ao PC por Tailscale ou Bluetooth.").assertIsDisplayed()
        composeRule.onNodeWithText("Sem conexão configurada").assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-cta-pair")
            .assertIsDisplayed()
            .assertHasClickAction()
            .assertTextContains("Conectar via Tailscale")
        composeRule
            .onNodeWithTag("btn-cta-bluetooth-pair")
            .assertIsDisplayed()
            .assertHasClickAction()
            .assertTextContains("Parear por Bluetooth")

        // Open Bluetooth pairing from Cotas -> back label must say "Cotas".
        composeRule.onNodeWithTag("btn-cta-bluetooth-pair").performClick()
        composeRule.onNodeWithTag("screen-bluetooth-pairing").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Cotas")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

        // Open Tailscale pairing from Cotas -> back label must say "Cotas".
        composeRule.onNodeWithTag("btn-cta-pair").performClick()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Cotas")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
    }

    @Test
    fun settingsRoutesShowAjustesBackLabelAndCotasAlertsShowsCotasBackLabel() {
        val state =
            CompanionUiState(
                isPaired = true,
                demoMode = true,
                connectionOnline = true,
                snapshot = null,
            )

        composeRule.setContent {
            CompanionTheme {
                CompanionApp(
                    uiState = state,
                    onEvent = {},
                )
            }
        }

        // Cotas -> Alerts shows "Cotas" in TopBackAction.
        composeRule.onNodeWithTag("btn-open-alerts").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Cotas")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

        // Cotas -> Settings -> Pairing shows "Ajustes" in TopBackAction.
        composeRule.onNodeWithTag("btn-open-settings").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
        composeRule.onNodeWithTag("nav-pairing").performClick()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Ajustes")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

        // Settings -> BluetoothPairing shows "Ajustes" in TopBackAction.
        composeRule.onNodeWithTag("nav-bluetooth-pairing").performClick()
        composeRule.onNodeWithTag("screen-bluetooth-pairing").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Ajustes")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

        // Settings -> Alerts shows "Ajustes" in TopBackAction and returns to Settings.
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("nav-settings-alerts"))
        composeRule.onNodeWithTag("nav-settings-alerts").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertTextContains("Ajustes")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
    }
}
