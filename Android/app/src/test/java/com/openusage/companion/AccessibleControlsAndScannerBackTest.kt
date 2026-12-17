package com.openusage.companion

import android.Manifest
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.state.ToggleableState
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsNotSelected
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertWidthIsAtLeast
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.alerts.AlertsScreen
import com.openusage.companion.ui.cotas.CotasScreen
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.FavoritesScreen
import com.openusage.companion.ui.settings.SettingsScreen
import com.openusage.companion.ui.theme.CompanionTheme
import com.openusage.ui.CompanionTokens
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class AccessibleControlsAndScannerBackTest {

    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private fun hasRole(role: Role): SemanticsMatcher =
        SemanticsMatcher.expectValue(SemanticsProperties.Role, role)

    private fun isSelectableGroup(): SemanticsMatcher =
        SemanticsMatcher.keyIsDefined(SemanticsProperties.SelectableGroup)

    @Test
    fun alertsScreenSwitchesExposeToggleableStateAndSwitchRole() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                AlertsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenAccount = {},
                    onEvent = vm::onEvent,
                )
            }
        }

        composeRule.onNodeWithTag("card-alert-permission")
            .assertIsDisplayed()
        composeRule.onNodeWithTag("btn-alert-permission-action")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertHeightIsAtLeast(48.dp)

        val allSwitchTags = listOf(
            "switch-alerts-enabled",
            "switch-window-5h",
            "switch-window-weekly",
        ) + AlertBand.entries.map { "switch-band-${it.remainingPercent}" }

        for (tag in allSwitchTags) {
            composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag(tag))
            composeRule.onNodeWithTag(tag)
                .assertIsDisplayed()
                .assert(hasRole(Role.Switch))
                .assert(SemanticsMatcher.keyIsDefined(SemanticsProperties.ToggleableState))
        }

        // Verify toggling updates ToggleableState between On and Off.
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-alerts-enabled"))
        composeRule.onNodeWithTag("switch-alerts-enabled")
            .assertIsOn()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.ToggleableState, ToggleableState.On))
            .performClick()

        composeRule.onNodeWithTag("switch-alerts-enabled")
            .assertIsOff()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.ToggleableState, ToggleableState.Off))
    }

    @Test
    fun settingsScreenExposesSwitchToggleableStateAndSelectableGroupsForRadios() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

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
                    showDebugTools = true,
                )
            }
        }

        // TransportMode radio group semantics
        for (mode in TransportMode.entries) {
            val tag = "transport-${mode.name}"
            composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag(tag))
            composeRule.onNodeWithTag(tag)
                .assertIsDisplayed()
                .assert(hasRole(Role.RadioButton))
                .assert(SemanticsMatcher.keyIsDefined(SemanticsProperties.Selected))
                .assert(hasAnyAncestor(isSelectableGroup()))
        }
        composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag("transport-${TransportMode.AUTO.name}"))
        composeRule.onNodeWithTag("transport-${TransportMode.AUTO.name}").assertIsSelected()
        composeRule.onNodeWithTag("transport-${TransportMode.TAILSCALE.name}").assertIsNotSelected().performClick()
        composeRule.onNodeWithTag("transport-${TransportMode.TAILSCALE.name}").assertIsSelected()
        composeRule.onNodeWithTag("transport-${TransportMode.AUTO.name}").assertIsNotSelected()

        // Settings alerts switch semantics (On -> Off)
        composeRule.onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("settings-switch-alerts-enabled"))
        composeRule.onNodeWithTag("settings-switch-alerts-enabled")
            .assertIsDisplayed()
            .assert(hasRole(Role.Switch))
            .assertIsOn()
            .performClick()
        composeRule.onNodeWithTag("settings-switch-alerts-enabled")
            .assertIsOff()

        // SimulationScenario radio group semantics
        for (scenario in SimulationScenario.entries) {
            val tag = "scenario-${scenario.name}"
            composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag(tag))
            composeRule.onNodeWithTag(tag)
                .assertIsDisplayed()
                .assert(hasRole(Role.RadioButton))
                .assert(SemanticsMatcher.keyIsDefined(SemanticsProperties.Selected))
                .assert(hasAnyAncestor(isSelectableGroup()))
        }
        composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag("scenario-VALID"))
        composeRule.onNodeWithTag("scenario-VALID").assertIsSelected()
        composeRule.onNodeWithTag("scenario-OFFLINE_STALE").assertIsNotSelected().performClick()
        composeRule.onNodeWithTag("scenario-OFFLINE_STALE").assertIsSelected()
        composeRule.onNodeWithTag("scenario-VALID").assertIsNotSelected()
    }

    @Test
    fun bluetoothPairingHostsExposeSelectableGroupAndRadioSemantics() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val hosts = listOf(
            DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:01", displayName = "Notebook Escritório"),
            DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:02", displayName = "Desktop Casa"),
        )
        val stateWithHosts = repo.state.value.copy(
            bluetoothDeviceAddress = hosts.first().address,
            bluetoothHostLabel = hosts.first().displayName,
            discoveredBluetoothHosts = hosts,
        )

        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = stateWithHosts,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithText("Notebook Escritório")
            .assertIsDisplayed()
            .assert(hasRole(Role.RadioButton))
            .assertIsSelected()
            .assert(hasAnyAncestor(isSelectableGroup()))

        composeRule.onNodeWithText("Desktop Casa")
            .assertIsDisplayed()
            .assert(hasRole(Role.RadioButton))
            .assertIsNotSelected()
            .assert(hasAnyAncestor(isSelectableGroup()))
            .performClick()

        composeRule.onNodeWithText("Desktop Casa").assertIsSelected()
        composeRule.onNodeWithText("Notebook Escritório").assertIsNotSelected()
    }

    @Test
    fun cotasManualRefreshButtonMeets48dpMinimumTouchTarget() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val liveUiState = repo.state.value.copy(demoMode = false, isRefreshing = false)

        composeRule.setContent {
            CompanionTheme {
                CotasScreen(
                    uiState = liveUiState,
                    onOpenAccount = {},
                    onOpenAlerts = {},
                    onOpenSettings = {},
                    onOpenPairing = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithTag("btn-refresh-now")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsEnabled()
            .assertWidthIsAtLeast(48.dp)
            .assertHeightIsAtLeast(48.dp)
    }

    @Test
    fun favoritesDisabledArrowsExposeDisabledButtonSemanticsAndSufficientContrast() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)
        val lastIndex = repo.state.value.favorites.lastIndex
        assertTrue("Expected at least 2 default favorites", lastIndex >= 1)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                FavoritesScreen(
                    uiState = state,
                    onBackToSettings = {},
                    onEvent = vm::onEvent,
                )
            }
        }

        composeRule.onNodeWithTag("fav-up-0")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsNotEnabled()
            .assertWidthIsAtLeast(48.dp)
            .assertHeightIsAtLeast(48.dp)

        composeRule.onNodeWithTag("fav-down-$lastIndex")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsNotEnabled()
            .assertWidthIsAtLeast(48.dp)
            .assertHeightIsAtLeast(48.dp)

        composeRule.onNodeWithTag("fav-down-0")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsEnabled()

        val contrastRatio = wcagContrastRatio(
            foreground = CompanionTokens.DisabledAction,
            background = CompanionTokens.SurfaceGrouped,
        )
        assertTrue(
            "Expected DisabledAction contrast >= 3.0:1 on SurfaceGrouped, got $contrastRatio",
            contrastRatio >= 3.0,
        )
    }

    @Test
    fun systemBackInsideQrScannerOverlayClosesOnlyOverlayAndPreservesPairingScreen() {
        Shadows.shadowOf(composeRule.activity.application).grantPermissions(Manifest.permission.CAMERA)

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        // Navigate Cotas -> Settings -> Pairing so CompanionApp's BackHandler is active (backStack.size > 1).
        composeRule.onNodeWithTag("btn-open-settings").performClick()
        composeRule.onNodeWithTag("screen-settings").assertIsDisplayed()
        composeRule.onNodeWithTag("nav-pairing").performClick()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()

        // Enter a pairing code to verify form state survives scanner open/close.
        composeRule.onNodeWithTag("input-pair-code").performTextInput("ABCD-1234")

        // Open QR scanner overlay.
        composeRule.onNodeWithTag("btn-scan-qr").performClick()
        composeRule.onNodeWithTag("qr-scanner-overlay").assertIsDisplayed()
        composeRule.onNodeWithTag("btn-close-qr-scanner").assertIsDisplayed()

        // System back dismisses only the scanner overlay and keeps user on PairingScreen.
        composeRule.runOnUiThread {
            composeRule.activity.onBackPressedDispatcher.onBackPressed()
        }
        composeRule.waitForIdle()

        composeRule.onNodeWithTag("qr-scanner-overlay").assertDoesNotExist()
        composeRule.onNodeWithTag("screen-pairing").assertIsDisplayed()
        composeRule.onNodeWithText("ABCD-1234").assertIsDisplayed()
    }

    private fun wcagContrastRatio(foreground: Color, background: Color): Double {
        val l1 = relativeLuminance(foreground)
        val l2 = relativeLuminance(background)
        val lighter = max(l1, l2)
        val darker = min(l1, l2)
        return (lighter + 0.05) / (darker + 0.05)
    }

    private fun relativeLuminance(color: Color): Double {
        fun linearize(channel: Float): Double {
            val c = channel.toDouble()
            return if (c <= 0.03928) c / 12.92 else ((c + 0.055) / 1.055).pow(2.4)
        }
        return 0.2126 * linearize(color.red) +
            0.7152 * linearize(color.green) +
            0.0722 * linearize(color.blue)
    }
}
