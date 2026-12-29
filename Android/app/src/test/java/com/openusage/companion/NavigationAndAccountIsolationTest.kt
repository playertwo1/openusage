package com.openusage.companion

import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertContentDescriptionEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.settings.SettingsScreen
import com.openusage.companion.ui.theme.CompanionTheme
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
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class NavigationAndAccountIsolationTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun cotasDisplaysSixAccountsWithoutBottomBarAndOpensAntigravityConta2ByOpaqueId() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        composeRule.onNodeWithText("Cotas").assertIsDisplayed()
        composeRule.onNodeWithText("Tailscale conectado").assertIsDisplayed()
        composeRule.onNodeWithText("1 conta").assertIsDisplayed()
        composeRule.onNodeWithText("2 contas").assertIsDisplayed()
        composeRule.onNodeWithText("3 contas").assertIsDisplayed()

        // Tapping Antigravity Conta 2 (test-anti-2) opens ONLY its limits.
        composeRule.onNodeWithTag("account-row-test-anti-2").performScrollTo().performClick()

        composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
        composeRule.onNodeWithText("Gemini Pro").assertIsDisplayed()
        composeRule.onNodeWithText("63%").assertIsDisplayed()
        composeRule.onNodeWithText("Gemini Flash").assertIsDisplayed()
        composeRule.onNodeWithText("19%").assertIsDisplayed()
        composeRule.onNodeWithText("Claude no Antigravity").assertIsDisplayed()
        composeRule.onNodeWithText("77%").assertIsDisplayed()

        // Neighboring accounts' values must not leak into test-anti-2 detail.
        composeRule.onNodeWithText("42%").assertDoesNotExist()
        composeRule.onNodeWithText("38%").assertDoesNotExist()

        // System back gesture pops AccountDetail back to Cotas.
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
    }

    @Test
    fun alertsSettingsFavoritesAndBackNavigationWorkEndToEnd() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        // Open Alertas from header bell button.
        composeRule.onNodeWithTag("btn-open-alerts").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.onNodeWithText("Alertas de cota restante").assertIsDisplayed()
        composeRule.onNodeWithText("50% restante").assertIsDisplayed()

        // Tap emitted alert for Claude Conta 1 (test-cl-1 -> 84%) and verify exact account opens.
        composeRule
            .onNodeWithTag("screen-alerts")
            .performScrollToNode(hasTestTag("alert-history-test-cl-1-5h"))
        composeRule.onNodeWithTag("alert-history-test-cl-1-5h").performClick()
        composeRule.onNodeWithTag("screen-detail-test-cl-1").assertIsDisplayed()
        composeRule.onNodeWithText("84%").assertIsDisplayed()
        composeRule.onNodeWithText("Alertas").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Alertas")

        // Tap top "‹ Alertas" back button -> returns to Alerts, then back to Cotas.
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

        // Open Ajustes -> Favoritos, reorder & swap, then back out via system back gesture.
        composeRule.onNodeWithTag("btn-open-settings").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
        composeRule.onNodeWithTag("nav-favorites").performClick()
        composeRule.onNodeWithTag("screen-favorites").assertIsDisplayed()
        composeRule.onNodeWithText("3 de 3").assertIsDisplayed()

        val initialFirst = repo.state.value.favorites[0]
        val initialSecond = repo.state.value.favorites[1]
        composeRule.onNodeWithTag("fav-down-0").performClick()
        assertEquals(initialSecond, repo.state.value.favorites[0])
        assertEquals(initialFirst, repo.state.value.favorites[1])

        // System back from Favorites -> Settings -> Cotas.
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
    }

    @Test
    fun repeatedLabelsAcrossAndWithinProvidersNavigateStrictlyByOpaqueAccountId() {
        val duplicateLabelsJson =
            """
            {
              "schemaVersion": 1,
              "generatedAt": "2026-12-01T12:41:00Z",
              "accounts": [
                {
                  "accountId": "co-same-label",
                  "provider": "codex",
                  "label": "Conta Principal",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 51,
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": "2026-12-01T15:00:00Z",
                      "windowId": "w-co",
                      "status": "current"
                    }
                  ]
                },
                {
                  "accountId": "cl-same-label-a",
                  "provider": "claude",
                  "label": "Conta Principal",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 23,
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": "2026-12-01T15:00:00Z",
                      "windowId": "w-cl-a",
                      "status": "current"
                    }
                  ]
                },
                {
                  "accountId": "cl-same-label-b",
                  "provider": "claude",
                  "label": "Conta Principal",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 92,
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": "2026-12-01T16:00:00Z",
                      "windowId": "w-cl-b",
                      "status": "current"
                    }
                  ]
                }
              ]
            }
            """.trimIndent()

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        repo.applySnapshotJson(
            rawJson = duplicateLabelsJson,
            now = Instant.parse("2026-12-01T12:41:00Z"),
            connectionOnline = true,
            allowReplaceOlder = true,
        )
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        // Open the second Claude account sharing "Conta Principal".
        composeRule.onNodeWithTag("account-row-cl-same-label-b").performScrollTo().performClick()
        composeRule.onNodeWithTag("screen-detail-cl-same-label-b").assertIsDisplayed()
        composeRule.onNodeWithText("92%").assertIsDisplayed()
        composeRule.onNodeWithText("23%").assertDoesNotExist()
        composeRule.onNodeWithText("51%").assertDoesNotExist()

        // If cl-same-label-b is unshared on PC while open, app returns safely to Cotas with notice.
        val snapshotWithoutB =
            """
            {
              "schemaVersion": 1,
              "generatedAt": "2026-12-01T12:42:00Z",
              "accounts": [
                {
                  "accountId": "cl-same-label-a",
                  "provider": "claude",
                  "label": "Conta Principal",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 25,
                      "observedAt": "2026-12-01T12:42:00Z",
                      "resetsAt": "2026-12-01T15:00:00Z",
                      "windowId": "w-cl-a",
                      "status": "current"
                    }
                  ]
                }
              ]
            }
            """.trimIndent()
        composeRule.runOnUiThread {
            repo.applySnapshotJson(
                rawJson = snapshotWithoutB,
                now = Instant.parse("2026-12-01T12:42:00Z"),
                connectionOnline = true,
                allowReplaceOlder = true,
            )
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        composeRule.onNodeWithText("A conta selecionada não está mais compartilhada.").assertIsDisplayed()
    }

    @Test
    fun disconnectAndWipeRequiresConfirmationBeforeClearingLocalData() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)
        val initialFavorites = repo.state.value.favorites
        val initialAlertCount = repo.state.value.alertHistory.size

        assertTrue(repo.state.value.isPaired)
        assertNotNull(repo.state.value.snapshot)
        assertTrue(initialFavorites.isNotEmpty())

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                SettingsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenPairing = {},
                    onOpenBluetoothPairing = {},
                    onOpenFavorites = {},
                    onEvent = vm::onEvent,
                )
            }
        }

        // Scroll to the destructive row and tap it -> opens dialog without wiping data.
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("btn-disconnect-wipe"))
        composeRule.onNodeWithTag("btn-disconnect-wipe").performClick()

        composeRule.onNodeWithTag("dialog-disconnect-wipe").assertIsDisplayed()
        composeRule.onNodeWithText("Desconectar e apagar dados locais?").assertIsDisplayed()
        composeRule
            .onNodeWithText(
                "Isso remove as credenciais pareadas, o cache local de cotas, o histórico de alertas e os favoritos do widget neste aparelho.",
            ).assertIsDisplayed()
        assertTrue(repo.state.value.isPaired)
        assertNotNull(repo.state.value.snapshot)
        assertEquals(initialFavorites, repo.state.value.favorites)
        assertEquals(initialAlertCount, repo.state.value.alertHistory.size)

        // Cancel dismisses dialog and keeps all local state intact.
        composeRule.onNodeWithTag("btn-disconnect-wipe-cancel").performClick()
        composeRule.onNodeWithTag("dialog-disconnect-wipe").assertDoesNotExist()
        assertTrue(repo.state.value.isPaired)
        assertNotNull(repo.state.value.snapshot)
        assertEquals(initialFavorites, repo.state.value.favorites)
        assertEquals(initialAlertCount, repo.state.value.alertHistory.size)

        // Re-open and confirm -> closes dialog and wipes local data.
        composeRule.onNodeWithTag("btn-disconnect-wipe").performClick()
        composeRule.onNodeWithTag("dialog-disconnect-wipe").assertIsDisplayed()
        composeRule.onNodeWithTag("btn-disconnect-wipe-confirm").performClick()

        composeRule.onNodeWithTag("dialog-disconnect-wipe").assertDoesNotExist()
        assertFalse(repo.state.value.isPaired)
        assertNull(repo.state.value.snapshot)
        assertTrue(
            repo.state.value.favorites
                .isEmpty(),
        )
        assertTrue(
            repo.state.value.alertHistory
                .isEmpty(),
        )
    }

    @Test
    fun settingsHidesSimulationSectionWhenShowDebugToolsIsFalse() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)

        composeRule.setContent {
            CompanionTheme {
                val state by repo.state.collectAsStateWithLifecycle()
                SettingsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenPairing = {},
                    onOpenBluetoothPairing = {},
                    onOpenFavorites = {},
                    onEvent = {},
                    showDebugTools = false,
                )
            }
        }

        // Scroll to the bottom of Settings so all LazyColumn items are composed.
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("btn-disconnect-wipe"))
        composeRule.onNodeWithTag("btn-disconnect-wipe").assertIsDisplayed()

        composeRule.onNodeWithText("Cenário simulado (M1)").assertDoesNotExist()
        for (scenario in SimulationScenario.entries) {
            composeRule.onNodeWithTag("scenario-${scenario.name}").assertDoesNotExist()
        }
    }

    @Test
    fun settingsShowsSimulationSectionAndDispatchesSelectScenarioWhenShowDebugToolsIsTrue() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val events = mutableListOf<CompanionEvent>()

        composeRule.setContent {
            CompanionTheme {
                val state by repo.state.collectAsStateWithLifecycle()
                SettingsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenPairing = {},
                    onOpenBluetoothPairing = {},
                    onOpenFavorites = {},
                    onEvent = { events += it },
                    showDebugTools = true,
                )
            }
        }

        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("scenario-${SimulationScenario.OFFLINE_STALE.name}"))
        composeRule.onNodeWithText("Cenário simulado (M1)").assertIsDisplayed()

        for (scenario in SimulationScenario.entries) {
            composeRule
                .onNodeWithTag("screen-settings")
                .performScrollToNode(hasTestTag("scenario-${scenario.name}"))
            composeRule.onNodeWithTag("scenario-${scenario.name}").assertIsDisplayed()
        }

        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("scenario-${SimulationScenario.OFFLINE_STALE.name}"))
        composeRule.onNodeWithTag("scenario-${SimulationScenario.OFFLINE_STALE.name}").performClick()

        assertEquals(
            listOf(CompanionEvent.SelectScenario(SimulationScenario.OFFLINE_STALE)),
            events,
        )
    }

    @Test
    fun accountDetailFromAlertsHasAlertasParentLabelAndSystemBackParity() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        // Cotas -> Alerts -> AccountDetail
        composeRule.onNodeWithTag("btn-open-alerts").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule
            .onNodeWithTag("screen-alerts")
            .performScrollToNode(hasTestTag("alert-history-test-cl-1-5h"))
        composeRule.onNodeWithTag("alert-history-test-cl-1-5h").performClick()
        composeRule.onNodeWithTag("screen-detail-test-cl-1").assertIsDisplayed()
        composeRule.onNodeWithText("Alertas").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Alertas")

        // On-screen back pops one step to Alerts.
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()

        // Re-open AccountDetail from Alerts and verify system back also pops one step to Alerts.
        composeRule
            .onNodeWithTag("screen-alerts")
            .performScrollToNode(hasTestTag("alert-history-test-cl-1-5h"))
        composeRule.onNodeWithTag("alert-history-test-cl-1-5h").performClick()
        composeRule.onNodeWithTag("screen-detail-test-cl-1").assertIsDisplayed()
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
    }

    @Test
    fun alertsOpenedFromSettingsShowsAjustesParentLabelAndReturnsToSettings() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        composeRule.onNodeWithTag("btn-open-settings").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("nav-settings-alerts"))
        composeRule.onNodeWithTag("nav-settings-alerts").performClick()

        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.onNodeWithText("Ajustes").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Ajustes")

        // On-screen back returns to Settings.
        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()

        // Re-open Alerts from Settings and verify system back also returns to Settings.
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("nav-settings-alerts"))
        composeRule.onNodeWithTag("nav-settings-alerts").performClick()
        composeRule.onNodeWithTag("screen-alerts").assertIsDisplayed()
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
    }

    @Test
    fun pairingOpenedFromCotasShowsCotasParentLabelAndReturnsToCotas() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val unpairedState = repo.state.value.copy(isPaired = false, snapshot = null)

        composeRule.setContent {
            CompanionTheme {
                CompanionApp(uiState = unpairedState, onEvent = {})
            }
        }

        composeRule.onNodeWithTag("btn-cta-pair").performClick()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.onNodeWithText("Cotas").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")

        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

        // Re-open and verify system back parity.
        composeRule.onNodeWithTag("btn-cta-pair").performClick()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
    }

    @Test
    fun bluetoothPairingOpenedFromCotasShowsCotasParentLabelAndReturnsToCotas() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val bluetoothRevokedState =
            repo.state.value.copy(
                isPaired = true,
                connectionOnline = false,
                connectionIssue = ConnectionIssue.Revoked(ActiveChannel.BLUETOOTH),
            )

        composeRule.setContent {
            CompanionTheme {
                CompanionApp(uiState = bluetoothRevokedState, onEvent = {})
            }
        }

        composeRule.onNodeWithTag("btn-repair-connection").performClick()
        composeRule.onNodeWithTag("screen-bluetooth-pairing").assertIsDisplayed()
        composeRule.onNodeWithText("Cotas").assertIsDisplayed()
        composeRule.onNodeWithTag("back-button").assertContentDescriptionEquals("Voltar para Cotas")

        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()

        // Re-open and verify system back parity.
        composeRule.onNodeWithTag("btn-repair-connection").performClick()
        composeRule.onNodeWithTag("screen-bluetooth-pairing").assertIsDisplayed()
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
    }
}
