package com.openusage.companion

import androidx.activity.ComponentActivity
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.ui.alerts.AlertsScreen
import com.openusage.companion.ui.cotas.CotasScreen
import com.openusage.companion.ui.detail.AccountDetailScreen
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.FavoritesScreen
import com.openusage.companion.ui.settings.PairingScreen
import com.openusage.companion.ui.settings.SettingsScreen
import com.openusage.companion.ui.theme.CompanionTheme
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class CompanionUxPolishTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private fun sampleSnapshot(): SnapshotV1 {
        val now = Instant.parse("2026-12-01T12:00:00Z")
        return SnapshotV1(
            schemaVersion = 1,
            generatedAt = now,
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "acc-claude-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                LimitSnapshot(
                                    metricId = "session",
                                    kind = LimitKind.SESSION,
                                    label = "Sessão 5h",
                                    usedPercent = 25.0,
                                    observedAt = now,
                                    resetsAt = now.plusSeconds(3600),
                                    windowId = "session:1",
                                    status = LimitStatus.CURRENT,
                                ),
                                LimitSnapshot(
                                    metricId = "weekly",
                                    kind = LimitKind.WEEKLY,
                                    label = "Semanal",
                                    usedPercent = 40.0,
                                    observedAt = now,
                                    resetsAt = now.plusSeconds(86400),
                                    windowId = "weekly:1",
                                    status = LimitStatus.CURRENT,
                                ),
                                LimitSnapshot(
                                    metricId = "sonnet",
                                    kind = LimitKind.OTHER,
                                    label = "Sonnet",
                                    usedPercent = 15.0,
                                    observedAt = now,
                                    resetsAt = now.plusSeconds(86400),
                                    windowId = "sonnet:1",
                                    status = LimitStatus.CURRENT,
                                ),
                                LimitSnapshot(
                                    metricId = "opus",
                                    kind = LimitKind.OTHER,
                                    label = "Opus",
                                    usedPercent = 10.0,
                                    observedAt = now,
                                    resetsAt = now.plusSeconds(86400),
                                    windowId = "opus:1",
                                    status = LimitStatus.CURRENT,
                                ),
                            ),
                    ),
                ),
        )
    }

    @Test
    fun cotasScreenShowsBlockedNotificationBannerAndPullToRefreshWhenPairedLive() {
        var alertsOpened = false
        val state =
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                connectionOnline = true,
                snapshot = sampleSnapshot(),
                alertPrefs =
                    AlertPreferences(
                        alertsEnabled = true,
                        notificationsPermissionGranted = false,
                    ),
            )

        composeRule.setContent {
            CompanionTheme {
                CotasScreen(
                    uiState = state,
                    onOpenAccount = {},
                    onOpenAlerts = { alertsOpened = true },
                    onOpenSettings = {},
                    onOpenPairing = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithTag("pull-refresh-cotas").assertExists()
        composeRule.onNodeWithTag("banner-notifications-blocked").assertIsDisplayed().performClick()
        assertTrue("Tapping blocked notification banner should open AlertsScreen", alertsOpened)
    }

    @Test
    fun accountDetailScreenMountsPullToRefreshInLiveMode() {
        val snapshot = sampleSnapshot()
        val state =
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                connectionOnline = true,
                snapshot = snapshot,
            )

        composeRule.setContent {
            CompanionTheme {
                AccountDetailScreen(
                    account = snapshot.accounts.first(),
                    uiState = state,
                    onBackToCotas = {},
                    onRefresh = {},
                )
            }
        }

        composeRule.onNodeWithTag("pull-refresh-detail").assertExists()
    }

    @Test
    fun alertsScreenDisablesSwitchesWhenNotificationPermissionBlocked() {
        val state =
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                alertPrefs =
                    AlertPreferences(
                        alertsEnabled = true,
                        enableResetNotifications = true,
                        notificationsPermissionGranted = false,
                    ),
            )

        composeRule.setContent {
            CompanionTheme {
                AlertsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenAccount = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithTag("switch-alerts-enabled").assertIsNotEnabled()
        composeRule.onNodeWithTag("switch-alert-reset").assertIsNotEnabled()
    }

    @Test
    fun settingsAndPairingScreensUsePlainPortugueseAndSurfaceBlockedNotifications() {
        val state =
            CompanionUiState(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://meu-pc.tailnet.ts.net:8444",
                hostId = "host-opaque-123456",
                hasTailscaleToken = true,
                alertPrefs =
                    AlertPreferences(
                        alertsEnabled = true,
                        notificationsPermissionGranted = false,
                    ),
            )

        composeRule.setContent {
            CompanionTheme {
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

        composeRule.onNodeWithText("PC conectado via Tailscale").assertIsDisplayed()
        composeRule.onNodeWithText("host-opaque-123456", substring = true).assertDoesNotExist()
        composeRule.onNodeWithTag("screen-settings").performScrollToNode(hasTestTag("settings-switch-alerts-enabled"))
        composeRule.onNodeWithText("Notificações bloqueadas no Android — toque abaixo para liberar").assertIsDisplayed()
        composeRule.onNodeWithTag("settings-switch-alerts-enabled").assertIsNotEnabled()
    }

    @Test
    fun pairingScreensAvoidTechnicalJargon() {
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

        composeRule.onNodeWithText("MagicDNS", substring = true).assertDoesNotExist()
        composeRule.onNodeWithText("endereço Tailscale do PC", substring = true).assertIsDisplayed()
    }

    @Test
    fun bluetoothPairingScreenAvoidsHostIdAndLogsJargon() {
        composeRule.setContent {
            CompanionTheme {
                BluetoothPairingScreen(
                    uiState = CompanionUiState(),
                    onBackToSettings = {},
                    onPairedSuccess = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithText("Host ID", substring = true).assertDoesNotExist()
        composeRule.onNodeWithText("anúncios ou logs", substring = true).assertDoesNotExist()
    }

    @Test
    fun favoritesScreenHidesRawIdsAndNamesSwappedSlotQuotas() {
        val snapshot = sampleSnapshot()
        val state =
            CompanionUiState(
                isPaired = true,
                snapshot = snapshot,
                favorites =
                    listOf(
                        FavoriteMetricRef("removed-opaque-id", "missing-metric-id"),
                        FavoriteMetricRef("acc-claude-1", "session"),
                        FavoriteMetricRef("acc-claude-1", "weekly"),
                    ),
            )

        composeRule.setContent {
            CompanionTheme {
                FavoritesScreen(
                    uiState = state,
                    onBackToSettings = {},
                    onEvent = {},
                )
            }
        }

        composeRule.onNodeWithText("Conta removida").assertIsDisplayed()
        composeRule.onNodeWithText("Cota indisponível").assertIsDisplayed()
        composeRule.onNodeWithText("removed-opaque-id", substring = true).assertDoesNotExist()
        composeRule.onNodeWithText("missing-metric-id", substring = true).assertDoesNotExist()

        composeRule.onNodeWithTag("fav-candidate-acc-claude-1-sonnet").performClick()
        composeRule.onNodeWithText("Substituir 2 (Sessão 5h)").assertIsDisplayed()
        composeRule.onNodeWithText("Substituir 3 (Semanal)").assertIsDisplayed()
    }
}
