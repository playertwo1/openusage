package com.openusage.companion

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.github.takahirom.roborazzi.captureRoboImage
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionRoute
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.theme.CompanionTheme
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File

private data class ScreenshotSpec(
    val fileName: String,
    val route: CompanionRoute,
    val width: Dp = 412.dp,
    val height: Dp = 915.dp,
    val fontScale: Float = 1.0f,
    val scenario: SimulationScenario = SimulationScenario.VALID,
)

@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class CompanionScreenshotsTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private fun outputFile(name: String): File = File("screenshots/$name").also { it.parentFile?.mkdirs() }

    @Test
    fun captureGalaxyS25And320dpSimulatedScreens() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        val specs =
            listOf(
                ScreenshotSpec(
                    fileName = "01-cotas-galaxy-s25.png",
                    route = CompanionRoute.Cotas,
                ),
                ScreenshotSpec(
                    fileName = "02-detalhe-antigravity-conta2.png",
                    route = CompanionRoute.AccountDetail("test-anti-2"),
                ),
                ScreenshotSpec(
                    fileName = "03-alertas.png",
                    route = CompanionRoute.Alerts,
                ),
                ScreenshotSpec(
                    fileName = "04-favoritos.png",
                    route = CompanionRoute.Favorites,
                ),
                ScreenshotSpec(
                    fileName = "05-cotas-320dp-font2x.png",
                    route = CompanionRoute.Cotas,
                    width = 320.dp,
                    height = 740.dp,
                    fontScale = 2.0f,
                ),
                ScreenshotSpec(
                    fileName = "06-pc-indisponivel.png",
                    route = CompanionRoute.Cotas,
                    scenario = SimulationScenario.OFFLINE_STALE,
                ),
            )

        var activeSpec by mutableStateOf(specs.first())

        composeRule.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(
                LocalDensity provides
                    Density(
                        density = baseDensity.density,
                        fontScale = activeSpec.fontScale,
                    ),
            ) {
                CompanionTheme {
                    key(activeSpec.fileName) {
                        Box(modifier = Modifier.size(activeSpec.width, activeSpec.height)) {
                            val state by vm.uiState.collectAsStateWithLifecycle()
                            CompanionApp(
                                uiState = state,
                                onEvent = vm::onEvent,
                                initialRoute = activeSpec.route,
                            )
                        }
                    }
                }
            }
        }

        for (spec in specs) {
            composeRule.runOnUiThread {
                repo.selectScenario(spec.scenario)
                activeSpec = spec
            }
            composeRule.waitForIdle()
            val target = outputFile(spec.fileName)
            composeRule.onRoot().captureRoboImage(target)
            assertTrue("Expected non-empty screenshot ${spec.fileName}", target.exists() && target.length() > 0)
        }
    }

    @Test
    fun captureCredentialRecoveryAndTransportGuardScreenshots() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        repo.selectScenario(SimulationScenario.OFFLINE_STALE)
        val revokedState =
            repo.state.value.copy(
                connectionOnline = false,
                connectionIssue =
                    com.openusage.companion.data.ConnectionIssue.Revoked(
                        com.openusage.companion.data.ActiveChannel.TAILSCALE,
                    ),
                schemaWarning = null,
            )
        val settingsState =
            repo.state.value.copy(
                demoMode = false,
                hostUrl = "https://seu-pc.sua-rede.ts.net",
                hostId = "",
                bluetoothDeviceAddress = "",
                hasTailscaleToken = true,
                hasBluetoothToken = false,
                hasLanToken = false,
            )

        var activeRoute by mutableStateOf<CompanionRoute>(CompanionRoute.Cotas)
        var activeState by mutableStateOf(revokedState)

        composeRule.setContent {
            CompanionTheme {
                key(activeRoute) {
                    Box(modifier = Modifier.size(412.dp, 915.dp)) {
                        CompanionApp(
                            uiState = activeState,
                            onEvent = {},
                            initialRoute = activeRoute,
                        )
                    }
                }
            }
        }

        composeRule.waitForIdle()
        val recoveryTarget = outputFile("07-reconexao-necessaria.png")
        composeRule.onRoot().captureRoboImage(recoveryTarget)
        assertTrue(recoveryTarget.exists() && recoveryTarget.length() > 0)

        composeRule.runOnUiThread {
            activeState = settingsState
            activeRoute = CompanionRoute.Settings
        }
        composeRule.waitForIdle()
        val settingsTarget = outputFile("08-ajustes-canais-nao-pareados.png")
        composeRule.onRoot().captureRoboImage(settingsTarget)
        assertTrue(settingsTarget.exists() && settingsTarget.length() > 0)

        val unpairedState =
            com.openusage.companion.data.CompanionUiState(
                isPaired = false,
                demoMode = false,
                hostUrl = "",
                hostId = "",
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                connectionOnline = false,
                snapshot = null,
            )
        composeRule.runOnUiThread {
            activeState = unpairedState
            activeRoute = CompanionRoute.Cotas
        }
        composeRule.waitForIdle()
        val unpairedTarget = outputFile("09-cotas-sem-conexao.png")
        composeRule.onRoot().captureRoboImage(unpairedTarget)
        assertTrue(unpairedTarget.exists() && unpairedTarget.length() > 0)

        val pairingBusyState =
            unpairedState.copy(
                isPairing = true,
                hostUrl = "https://seu-pc.sua-rede.ts.net",
            )
        composeRule.runOnUiThread {
            activeState = pairingBusyState
            activeRoute = CompanionRoute.Pairing
        }
        composeRule.waitForIdle()
        val pairingBusyTarget = outputFile("10-pareamento-ocupado.png")
        composeRule.onRoot().captureRoboImage(pairingBusyTarget)
        assertTrue(pairingBusyTarget.exists() && pairingBusyTarget.length() > 0)
    }

    @Test
    fun capturePairingFormStatesScreenshots() {
        val discoveredHost =
            com.openusage.companion.network.DiscoveredBluetoothHost(
                address = "AA:BB:CC:DD:EE:01",
                displayName = "Notebook Windows",
            )

        data class PairingScreenshotSpec(
            val fileName: String,
            val route: CompanionRoute,
            val uiState: com.openusage.companion.data.CompanionUiState,
            val width: Dp = 412.dp,
            val height: Dp = 915.dp,
            val fontScale: Float = 1.0f,
        )

        val baseUnpaired =
            com.openusage.companion.data.CompanionUiState(
                isPaired = false,
                demoMode = false,
                hostUrl = "",
                hostId = "",
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                connectionOnline = false,
                snapshot = null,
            )

        val specs =
            listOf(
                PairingScreenshotSpec(
                    fileName = "11-pairing-blank-prerequisite.png",
                    route = CompanionRoute.Pairing,
                    uiState = baseUnpaired,
                ),
                PairingScreenshotSpec(
                    fileName = "12-pairing-error.png",
                    route = CompanionRoute.Pairing,
                    uiState =
                        baseUnpaired.copy(
                            hostUrl = "https://seu-pc.sua-rede.ts.net",
                            pairingError = "Informe o código exibido no OpenUsage do Windows.",
                        ),
                ),
                PairingScreenshotSpec(
                    fileName = "13-pairing-320dp-font2x.png",
                    route = CompanionRoute.Pairing,
                    uiState = baseUnpaired,
                    width = 320.dp,
                    height = 740.dp,
                    fontScale = 2.0f,
                ),
                PairingScreenshotSpec(
                    fileName = "14-ble-pairing-scanning.png",
                    route = CompanionRoute.BluetoothPairing,
                    uiState =
                        baseUnpaired.copy(
                            isScanningBluetooth = true,
                        ),
                ),
                PairingScreenshotSpec(
                    fileName = "15-ble-pairing-error.png",
                    route = CompanionRoute.BluetoothPairing,
                    uiState =
                        baseUnpaired.copy(
                            bluetoothDeviceAddress = discoveredHost.address,
                            bluetoothHostLabel = discoveredHost.displayName,
                            discoveredBluetoothHosts = listOf(discoveredHost),
                            bluetoothError = "Código Bluetooth expirado ou inválido.",
                        ),
                ),
                PairingScreenshotSpec(
                    fileName = "16-ble-pairing-busy.png",
                    route = CompanionRoute.BluetoothPairing,
                    uiState =
                        baseUnpaired.copy(
                            isPairing = true,
                            bluetoothDeviceAddress = discoveredHost.address,
                            bluetoothHostLabel = discoveredHost.displayName,
                            discoveredBluetoothHosts = listOf(discoveredHost),
                        ),
                ),
                PairingScreenshotSpec(
                    fileName = "17-ble-pairing-320dp-font2x.png",
                    route = CompanionRoute.BluetoothPairing,
                    uiState =
                        baseUnpaired.copy(
                            isScanningBluetooth = true,
                        ),
                    width = 320.dp,
                    height = 740.dp,
                    fontScale = 2.0f,
                ),
            )

        var activeSpec by mutableStateOf(specs.first())

        composeRule.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(
                LocalDensity provides
                    Density(
                        density = baseDensity.density,
                        fontScale = activeSpec.fontScale,
                    ),
            ) {
                CompanionTheme {
                    key(activeSpec.fileName) {
                        Box(modifier = Modifier.size(activeSpec.width, activeSpec.height)) {
                            CompanionApp(
                                uiState = activeSpec.uiState,
                                onEvent = {},
                                initialRoute = activeSpec.route,
                            )
                        }
                    }
                }
            }
        }

        for (spec in specs) {
            composeRule.runOnUiThread {
                activeSpec = spec
            }
            composeRule.waitForIdle()
            val target = outputFile(spec.fileName)
            composeRule.onRoot().captureRoboImage(target)
            assertTrue("Expected non-empty screenshot ${spec.fileName}", target.exists() && target.length() > 0)
        }
    }
}
