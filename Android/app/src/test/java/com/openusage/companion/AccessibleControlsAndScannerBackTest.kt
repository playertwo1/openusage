package com.openusage.companion

import android.Manifest
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.LiveRegionMode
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
import androidx.core.app.ActivityOptionsCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.google.common.util.concurrent.ListenableFuture
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.alerts.AlertsScreen
import com.openusage.companion.ui.cotas.CotasScreen
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.CAMERA_INIT_ERROR_MESSAGE
import com.openusage.companion.ui.settings.FavoritesScreen
import com.openusage.companion.ui.settings.PairingScreen
import com.openusage.companion.ui.settings.QrScannerOverlayContent
import com.openusage.companion.ui.settings.SettingsScreen
import com.openusage.companion.ui.theme.CompanionTheme
import com.openusage.ui.CompanionTokens
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executor
import java.util.concurrent.TimeUnit
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class AccessibleControlsAndScannerBackTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private fun hasRole(role: Role): SemanticsMatcher = SemanticsMatcher.expectValue(SemanticsProperties.Role, role)

    private fun isSelectableGroup(): SemanticsMatcher = SemanticsMatcher.keyIsDefined(SemanticsProperties.SelectableGroup)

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

        composeRule
            .onNodeWithTag("card-alert-permission")
            .assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertHeightIsAtLeast(48.dp)

        val allSwitchTags =
            listOf(
                "switch-alerts-enabled",
                "switch-window-5h",
                "switch-window-weekly",
            ) + AlertBand.entries.map { "switch-band-${it.remainingPercent}" }

        for (tag in allSwitchTags) {
            composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag(tag))
            composeRule
                .onNodeWithTag(tag)
                .assertIsDisplayed()
                .assert(hasRole(Role.Switch))
                .assert(SemanticsMatcher.keyIsDefined(SemanticsProperties.ToggleableState))
        }

        // Verify toggling updates ToggleableState between On and Off.
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-alerts-enabled"))
        composeRule
            .onNodeWithTag("switch-alerts-enabled")
            .assertIsOn()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.ToggleableState, ToggleableState.On))
            .performClick()

        composeRule
            .onNodeWithTag("switch-alerts-enabled")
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
            composeRule
                .onNodeWithTag(tag)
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
        composeRule
            .onNodeWithTag("screen-settings")
            .performScrollToNode(hasTestTag("settings-switch-alerts-enabled"))
        composeRule
            .onNodeWithTag("settings-switch-alerts-enabled")
            .assertIsDisplayed()
            .assert(hasRole(Role.Switch))
            .assertIsOn()
            .performClick()
        composeRule
            .onNodeWithTag("settings-switch-alerts-enabled")
            .assertIsOff()

        // SimulationScenario radio group semantics
        for (scenario in SimulationScenario.entries) {
            val tag = "scenario-${scenario.name}"
            composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag(tag))
            composeRule
                .onNodeWithTag(tag)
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
        val hosts =
            listOf(
                DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:01", displayName = "Notebook Escritório"),
                DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:02", displayName = "Desktop Casa"),
            )
        val stateWithHosts =
            repo.state.value.copy(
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

        composeRule
            .onNodeWithText("Notebook Escritório")
            .assertIsDisplayed()
            .assert(hasRole(Role.RadioButton))
            .assertIsSelected()
            .assert(hasAnyAncestor(isSelectableGroup()))

        composeRule
            .onNodeWithText("Desktop Casa")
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

        composeRule
            .onNodeWithTag("btn-refresh-now")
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

        composeRule
            .onNodeWithTag("fav-up-0")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsNotEnabled()
            .assertWidthIsAtLeast(48.dp)
            .assertHeightIsAtLeast(48.dp)

        composeRule
            .onNodeWithTag("fav-down-$lastIndex")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsNotEnabled()
            .assertWidthIsAtLeast(48.dp)
            .assertHeightIsAtLeast(48.dp)

        composeRule
            .onNodeWithTag("fav-down-0")
            .assertIsDisplayed()
            .assert(hasRole(Role.Button))
            .assertIsEnabled()

        val contrastRatio =
            wcagContrastRatio(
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

    @Test
    fun cotasShowsManualRefreshWithoutSnapshotAndHidesItInDemoMode() {
        val events = mutableListOf<CompanionEvent>()
        var uiState by mutableStateOf(
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                connectionOnline = true,
                snapshot = null,
                isRefreshing = false,
            ),
        )

        composeRule.setContent {
            CompanionTheme {
                CotasScreen(
                    uiState = uiState,
                    onOpenAccount = {},
                    onOpenAlerts = {},
                    onOpenSettings = {},
                    onOpenPairing = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule
            .onNodeWithTag("btn-refresh-now")
            .assertIsDisplayed()
            .assertIsEnabled()
            .assertHeightIsAtLeast(48.dp)
            .performClick()
        assertEquals(listOf(CompanionEvent.RetryConnection), events)

        uiState = uiState.copy(demoMode = true)
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("btn-refresh-now").assertDoesNotExist()
    }

    @Test
    fun cotasOfflineRetryDisablesClicksAndShowsLoadingLabelWhileRefreshing() {
        val events = mutableListOf<CompanionEvent>()
        var uiState by mutableStateOf(
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                connectionOnline = false,
                connectionIssue =
                    ConnectionIssue.TransportError(
                        channel = ActiveChannel.TAILSCALE,
                        message = "Sem resposta do PC.",
                    ),
                isRefreshing = false,
            ),
        )

        composeRule.setContent {
            CompanionTheme {
                CotasScreen(
                    uiState = uiState,
                    onOpenAccount = {},
                    onOpenAlerts = {},
                    onOpenSettings = {},
                    onOpenPairing = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule
            .onNodeWithTag("btn-retry-connection")
            .assertIsDisplayed()
            .assertIsEnabled()
            .assertHeightIsAtLeast(48.dp)
        composeRule.onNodeWithText("Tentar novamente").assertIsDisplayed()
        composeRule.onNodeWithTag("btn-retry-connection").performClick()
        assertEquals(listOf(CompanionEvent.RetryConnection), events)

        uiState = uiState.copy(isRefreshing = true)
        composeRule.waitForIdle()

        composeRule
            .onNodeWithTag("btn-retry-connection")
            .assertIsDisplayed()
            .assertIsNotEnabled()
            .performClick()
        composeRule.onNodeWithText("Tentando novamente…").assertIsDisplayed()
        composeRule.onNodeWithText("Tentar novamente").assertDoesNotExist()
        assertEquals("Disabled retry button must ignore duplicate taps", 1, events.size)
    }

    @Test
    fun cotasTransientNoticeRowMeets48dpMinimumTouchTargetAndDismissesOnClick() {
        val events = mutableListOf<CompanionEvent>()
        val uiState =
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                connectionOnline = true,
                transientNotice = "Aviso",
            )

        composeRule.setContent {
            CompanionTheme {
                CotasScreen(
                    uiState = uiState,
                    onOpenAccount = {},
                    onOpenAlerts = {},
                    onOpenSettings = {},
                    onOpenPairing = {},
                    onEvent = { events += it },
                )
            }
        }

        composeRule
            .onNodeWithTag("banner-transient-notice")
            .assertIsDisplayed()
            .assertHeightIsAtLeast(48.dp)
            .performClick()
        assertEquals(listOf(CompanionEvent.DismissNotice), events)
    }

    @Test
    fun qrScannerCancelButtonMeets48dpAndShowsErrorOnCameraProviderFailure() {
        val failingFuture =
            ImmediateListenableFuture<ProcessCameraProvider>(
                failure = ExecutionException(IllegalStateException("CameraX init failed")),
            )

        composeRule.setContent {
            CompanionTheme {
                QrScannerOverlayContent(
                    errorMessage = null,
                    onQrDecoded = { false },
                    onClose = {},
                    cameraProviderFutureFactory = { failingFuture },
                )
            }
        }

        composeRule.waitForIdle()
        composeRule.onNodeWithTag("qr-scanner-error").assertIsDisplayed()
        composeRule.onNodeWithText(CAMERA_INIT_ERROR_MESSAGE).assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-close-qr-scanner")
            .assertIsDisplayed()
            .assertHeightIsAtLeast(48.dp)
    }

    @Test
    fun qrScannerShowsErrorWhenBindToLifecycleThrowsAndIgnoresLateFailureAfterDispose() {
        val readyFuture = ImmediateListenableFuture<ProcessCameraProvider>(failure = null)

        var showOverlay by mutableStateOf(true)
        var delayedListener: Runnable? = null
        val delayedFailingFuture =
            object : ListenableFuture<ProcessCameraProvider> {
                override fun addListener(
                    listener: Runnable,
                    executor: Executor,
                ) {
                    delayedListener = listener
                }

                override fun cancel(mayInterruptIfRunning: Boolean): Boolean = false

                override fun isCancelled(): Boolean = false

                override fun isDone(): Boolean = true

                override fun get(): ProcessCameraProvider = throw ExecutionException(IllegalStateException("Late failure"))

                override fun get(
                    timeout: Long,
                    unit: TimeUnit,
                ): ProcessCameraProvider = get()
            }

        var useDelayedFuture by mutableStateOf(false)

        composeRule.setContent {
            CompanionTheme {
                if (showOverlay) {
                    QrScannerOverlayContent(
                        errorMessage = null,
                        onQrDecoded = { false },
                        onClose = {},
                        cameraProviderFutureFactory = {
                            if (useDelayedFuture) delayedFailingFuture else readyFuture
                        },
                        bindCamera = { future, _, _, _, _ ->
                            if (useDelayedFuture) {
                                future.get()
                            }
                            error("bindToLifecycle failed")
                        },
                    )
                }
            }
        }

        composeRule.waitForIdle()
        composeRule.onNodeWithTag("qr-scanner-error").assertIsDisplayed()
        composeRule.onNodeWithText(CAMERA_INIT_ERROR_MESSAGE).assertIsDisplayed()

        // Re-mount with a delayed future, dispose before callback fires, and verify late failure is ignored safely.
        showOverlay = false
        composeRule.waitForIdle()
        useDelayedFuture = true
        showOverlay = true
        composeRule.waitForIdle()
        showOverlay = false
        composeRule.waitForIdle()

        var callbackRan = false
        composeRule.runOnUiThread {
            delayedListener?.run()
            callbackRan = true
        }
        composeRule.waitForIdle()
        assertTrue(callbackRan)
        assertFalse(showOverlay)
        composeRule.onNodeWithTag("qr-scanner-error").assertDoesNotExist()
    }

    @Test
    fun alertsScreenGatesBandAndWindowSwitchesAndShowsConfigWarnings() {
        var alertPrefs by mutableStateOf(
            AlertPreferences(
                alertsEnabled = false,
                enable5hWindow = true,
                enableWeeklyWindow = true,
                enabledRemainingBands = AlertBand.entries.toSet(),
                enableResetNotifications = true,
                notificationsPermissionGranted = true,
            ),
        )

        composeRule.setContent {
            CompanionTheme {
                AlertsScreen(
                    uiState = CompanionUiState(alertPrefs = alertPrefs),
                    onBackToCotas = {},
                    onOpenAccount = {},
                    onEvent = {},
                )
            }
        }

        // With alertsEnabled=false and enableResetNotifications=true:
        // Reset and window switches stay enabled; all 5 band switches are disabled.
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-alert-reset"))
        composeRule.onNodeWithTag("switch-alert-reset").assertIsEnabled()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-window-5h"))
        composeRule.onNodeWithTag("switch-window-5h").assertIsEnabled()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-window-weekly"))
        composeRule.onNodeWithTag("switch-window-weekly").assertIsEnabled()
        for (band in AlertBand.entries) {
            val tag = "switch-band-${band.remainingPercent}"
            composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag(tag))
            composeRule.onNodeWithTag(tag).assertIsNotEnabled()
        }
        composeRule.onNodeWithTag("alert-config-warning").assertDoesNotExist()

        // With both alertsEnabled=false and enableResetNotifications=false:
        // Window switches are disabled, reset switch remains enabled.
        alertPrefs = alertPrefs.copy(enableResetNotifications = false)
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-alert-reset"))
        composeRule.onNodeWithTag("switch-alert-reset").assertIsEnabled()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-window-5h"))
        composeRule.onNodeWithTag("switch-window-5h").assertIsNotEnabled()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("switch-window-weekly"))
        composeRule.onNodeWithTag("switch-window-weekly").assertIsNotEnabled()

        // With alertsEnabled=true and both windows off: inline warning is shown.
        alertPrefs = alertPrefs.copy(alertsEnabled = true, enable5hWindow = false, enableWeeklyWindow = false)
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("alert-config-warning"))
        composeRule.onNodeWithTag("alert-config-warning").assertIsDisplayed()
        composeRule.onNodeWithText("Nenhuma janela ativa", substring = true).assertIsDisplayed()

        // With alertsEnabled=true, a window on, and all bands off (and reset off): inline warning is shown.
        alertPrefs = alertPrefs.copy(enable5hWindow = true, enabledRemainingBands = emptySet())
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("screen-alerts").performScrollToNode(hasTestTag("alert-config-warning"))
        composeRule.onNodeWithTag("alert-config-warning").assertIsDisplayed()
        composeRule.onNodeWithText("Nenhuma faixa selecionada", substring = true).assertIsDisplayed()
    }

    @Test
    fun settingsScreenAlertSummaryReflectsPreferencesAndMisconfiguration() {
        var alertPrefs by mutableStateOf(
            AlertPreferences(
                alertsEnabled = false,
                enableResetNotifications = false,
                notificationsPermissionGranted = true,
            ),
        )

        composeRule.setContent {
            CompanionTheme {
                SettingsScreen(
                    uiState = CompanionUiState(alertPrefs = alertPrefs),
                    onBackToCotas = {},
                    onOpenPairing = {},
                    onOpenBluetoothPairing = {},
                    onOpenFavorites = {},
                    onOpenAlerts = {},
                    onEvent = {},
                    showDebugTools = false,
                )
            }
        }

        composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag("nav-settings-alerts"))
        composeRule.onNodeWithText("Alertas desativados").assertIsDisplayed()

        alertPrefs = alertPrefs.copy(alertsEnabled = true, enable5hWindow = false, enableWeeklyWindow = false)
        composeRule.waitForIdle()
        composeRule.onNodeWithText("Nenhuma janela ativa — nenhum alerta será emitido").assertIsDisplayed()

        alertPrefs =
            alertPrefs.copy(
                enable5hWindow = true,
                enableWeeklyWindow = true,
                enableResetNotifications = true,
                enabledRemainingBands = AlertBand.entries.toSet(),
            )
        composeRule.waitForIdle()
        composeRule
            .onNodeWithText("Restantes: 50%, 40%, 30%, 20%, 10% · Reinício ativado · Janelas: 5 h e semanal")
            .assertIsDisplayed()
    }

    @Test
    fun bluetoothPairingScreenShowsPrerequisiteHintAndPortugueseCopy() {
        val host = DiscoveredBluetoothHost(address = "AA:BB:CC:DD:EE:01", displayName = "Notebook")
        val stateWithHost =
            CompanionUiState(
                bluetoothDeviceAddress = host.address,
                bluetoothHostLabel = host.displayName,
                discoveredBluetoothHosts = listOf(host),
            )

        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = stateWithHost,
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithText("Gerar código Bluetooth", substring = true).assertIsDisplayed()
        composeRule.onNodeWithText("Generate Bluetooth Code", substring = true).assertDoesNotExist()
        composeRule.onNodeWithTag("screen-bluetooth-pairing").performScrollToNode(hasTestTag("text-ble-pair-prereq"))
        composeRule.onNodeWithTag("text-ble-pair-prereq").assertIsDisplayed()

        composeRule.onNodeWithTag("input-ble-pair-code").performTextInput("ABCD-1234")
        composeRule.waitForIdle()
        composeRule.onNodeWithTag("text-ble-pair-prereq").assertDoesNotExist()
    }

    @Test
    fun pairingScreenUsesPortugueseCopyWithoutEnglishOrBrandLeak() {
        composeRule.setContent {
            CompanionTheme {
                PairingScreen(
                    uiState = CompanionUiState(),
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithText("Gerar código", substring = true).assertIsDisplayed()
        composeRule.onNodeWithText("neste celular", substring = true).assertIsDisplayed()
        composeRule.onNodeWithText("Generate Code", substring = true).assertDoesNotExist()
        composeRule.onNodeWithText("Galaxy", substring = true).assertDoesNotExist()
    }

    @Test
    fun pairingScreenExposesPoliteLiveRegionAndErrorSemanticsWithoutStealingFocus() {
        val app = composeRule.activity.application
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        Shadows.shadowOf(app).denyPermissions(Manifest.permission.CAMERA)
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.CAMERA, true)

        val denyRegistryOwner =
            object : ActivityResultRegistryOwner {
                override val activityResultRegistry =
                    object : ActivityResultRegistry() {
                        override fun <I, O> onLaunch(
                            requestCode: Int,
                            contract: ActivityResultContract<I, O>,
                            input: I,
                            options: ActivityOptionsCompat?,
                        ) {
                            @Suppress("UNCHECKED_CAST")
                            dispatchResult(requestCode, false as O)
                        }
                    }
            }

        val errorText = "Informe o código exibido no OpenUsage do Windows."
        composeRule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides denyRegistryOwner) {
                CompanionTheme {
                    PairingScreen(
                        uiState =
                            CompanionUiState(
                                hostUrl = "",
                                pairingError = errorText,
                            ),
                        onBackToSettings = {},
                        onPairedSuccess = {},
                        onEvent = {},
                    )
                }
            }
        }

        val politeLiveRegion =
            SemanticsMatcher.expectValue(
                SemanticsProperties.LiveRegion,
                LiveRegionMode.Polite,
            )
        val hasErrorSemantics = SemanticsMatcher.keyIsDefined(SemanticsProperties.Error)

        // Pairing error uses LiveRegionMode.Polite and inputs expose error state.
        composeRule
            .onNodeWithText(errorText)
            .assertIsDisplayed()
            .assert(politeLiveRegion)
        composeRule.onNodeWithTag("input-host-url").assert(hasErrorSemantics)
        composeRule.onNodeWithTag("input-pair-code").assert(hasErrorSemantics)

        // Prerequisite hint is displayed in Portuguese when inputs are blank.
        composeRule.onNodeWithTag("text-pair-prereq").assertIsDisplayed()

        // Trigger camera permission denial -> scannerError uses LiveRegionMode.Polite.
        composeRule.onNodeWithTag("btn-scan-qr").performClick()
        composeRule
            .onNodeWithText("Permissão de câmera negada", substring = true)
            .assertIsDisplayed()
            .assert(politeLiveRegion)
    }

    @Test
    fun bluetoothPairingScreenExposesPoliteLiveRegionAndErrorSemantics() {
        val app = composeRule.activity.application
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        Shadows.shadowOf(app).denyPermissions(
            Manifest.permission.BLUETOOTH_SCAN,
            Manifest.permission.BLUETOOTH_CONNECT,
        )
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_SCAN, true)
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_CONNECT, true)

        val denyRegistryOwner =
            object : ActivityResultRegistryOwner {
                override val activityResultRegistry =
                    object : ActivityResultRegistry() {
                        override fun <I, O> onLaunch(
                            requestCode: Int,
                            contract: ActivityResultContract<I, O>,
                            input: I,
                            options: ActivityOptionsCompat?,
                        ) {
                            @Suppress("UNCHECKED_CAST")
                            dispatchResult(
                                requestCode,
                                mapOf(
                                    Manifest.permission.BLUETOOTH_SCAN to false,
                                    Manifest.permission.BLUETOOTH_CONNECT to false,
                                ) as O,
                            )
                        }
                    }
            }

        val bleError = "Código Bluetooth expirado ou inválido."
        composeRule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides denyRegistryOwner) {
                CompanionTheme {
                    BluetoothPairingScreen(
                        uiState =
                            CompanionUiState(
                                bluetoothError = bleError,
                            ),
                        onBackToSettings = {},
                        onPairedSuccess = {},
                        onEvent = {},
                    )
                }
            }
        }

        val politeLiveRegion =
            SemanticsMatcher.expectValue(
                SemanticsProperties.LiveRegion,
                LiveRegionMode.Polite,
            )
        val hasErrorSemantics = SemanticsMatcher.keyIsDefined(SemanticsProperties.Error)

        // Bluetooth error uses LiveRegionMode.Polite and code input exposes error state.
        composeRule
            .onNodeWithText(bleError)
            .assertIsDisplayed()
            .assert(politeLiveRegion)
        composeRule.onNodeWithTag("input-ble-pair-code").assert(hasErrorSemantics)

        // Trigger Bluetooth permission denial -> permissionMessage uses LiveRegionMode.Polite.
        composeRule.onNodeWithTag("btn-scan-bluetooth").performClick()
        composeRule
            .onNodeWithText("Permissão de dispositivos próximos recusada", substring = true)
            .assertIsDisplayed()
            .assert(politeLiveRegion)
    }

    private class ImmediateListenableFuture<T>(
        private val failure: Throwable?,
    ) : ListenableFuture<T> {
        override fun addListener(
            listener: Runnable,
            executor: Executor,
        ) {
            executor.execute(listener)
        }

        override fun cancel(mayInterruptIfRunning: Boolean): Boolean = false

        override fun isCancelled(): Boolean = false

        override fun isDone(): Boolean = true

        override fun get(): T {
            if (failure != null) throw failure
            error("No value provided")
        }

        override fun get(
            timeout: Long,
            unit: TimeUnit,
        ): T = get()
    }

    private fun wcagContrastRatio(
        foreground: Color,
        background: Color,
    ): Double {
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
