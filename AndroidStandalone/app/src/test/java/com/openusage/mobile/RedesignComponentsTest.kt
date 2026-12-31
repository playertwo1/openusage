package com.openusage.mobile

import android.app.Application
import androidx.activity.ComponentActivity
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.dp
import com.github.takahirom.roborazzi.captureRoboImage
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.UsageSnapshot
import com.openusage.mobile.data.MobileThemeMode
import com.openusage.mobile.data.ThemePreferenceStore
import com.openusage.mobile.ui.AccountCard
import com.openusage.mobile.ui.HealthSummaryStrip
import com.openusage.mobile.ui.LocalMobilePalette
import com.openusage.mobile.ui.MainHeader
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.ProviderFilterRow
import com.openusage.mobile.ui.ProviderGroupHeader
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = Application::class)
class RedesignComponentsTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    private val now = 1_765_550_000_000L
    private val hour = 3_600_000L
    private val day = 24 * hour

    private val multiAccounts =
        listOf(
            Account(
                id = "claude-1",
                provider = Provider.CLAUDE,
                label = "trabalho@claude.ai",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        "Max 5x",
                        listOf(
                            Metric("Session", 92.0, resetsAtMillis = now + 47 * 60_000),
                            Metric("Weekly", 64.0, resetsAtMillis = now + 2 * day),
                        ),
                    ),
                lastUpdatedMillis = now - 60_000,
            ),
            Account(
                id = "claude-2",
                provider = Provider.CLAUDE,
                label = "pessoal@claude.ai",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        "Pro",
                        listOf(
                            Metric("Session", 28.0, resetsAtMillis = now + 2 * hour + 40 * 60_000),
                            Metric("Weekly", 36.0, resetsAtMillis = now + 3 * day),
                        ),
                    ),
                lastUpdatedMillis = now - 60_000,
            ),
            Account(
                id = "agy-1",
                provider = Provider.ANTIGRAVITY,
                label = "rafa@gmail.com",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        "AI Pro",
                        listOf(
                            Metric("Gemini 5h", 42.0, resetsAtMillis = now + 2 * hour + 50 * 60_000),
                            Metric("Gemini", 51.0, resetsAtMillis = now + 4 * day),
                        ),
                    ),
                lastUpdatedMillis = now - 2 * 60_000,
            ),
            Account(
                id = "agy-2",
                provider = Provider.ANTIGRAVITY,
                label = "studio@gmail.com",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        "AI Ultra",
                        listOf(
                            Metric("Gemini 5h", 78.0, resetsAtMillis = now + 75 * 60_000),
                            Metric("Argon", 62.0, resetsAtMillis = now + 2 * day),
                        ),
                    ),
                lastUpdatedMillis = now - 2 * 60_000,
            ),
        )

    @Test
    fun multiAccountGroupingSummaryAndFilterWorkForTwoClaudeAndTwoAntigravity() {
        var selectedProvider by mutableStateOf<Provider?>(null)
        val providers = listOf(Provider.CLAUDE, Provider.ANTIGRAVITY)

        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                val palette = LocalMobilePalette.current
                val visible = selectedProvider?.let { listOf(it) } ?: providers
                Column(
                    Modifier
                        .fillMaxSize()
                        .background(palette.background)
                        .padding(horizontal = 20.dp, vertical = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    MainHeader(
                        refreshing = false,
                        hasAccounts = true,
                        onRefreshAll = {},
                        onAddAccount = {},
                        onOpenSettings = {},
                        syncLabel = "Atualizado há 1 min",
                        severity =
                            com.openusage.mobile.ui
                                .dashboardSeverity(multiAccounts, hasLoadError = false),
                    )
                    HealthSummaryStrip(
                        accounts = multiAccounts,
                        onToggleAttention = {},
                    )
                    ProviderFilterRow(
                        providers = providers,
                        accounts = multiAccounts,
                        selectedProvider = selectedProvider,
                        onSelect = { selectedProvider = it },
                        onToggleAttention = {},
                    )
                    visible.forEach { provider ->
                        val group = multiAccounts.filter { it.provider == provider }
                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            ProviderGroupHeader(provider = provider, providerAccounts = group)
                            GroupedCard(
                                containerColor = palette.card,
                                cornerRadius = CompanionTokens.GroupCornerRadiusLarge,
                                border = BorderStroke(1.dp, palette.border),
                            ) {
                                group.forEachIndexed { idx, acc ->
                                    if (idx > 0) {
                                        GroupItemDivider(
                                            color = palette.divider,
                                            horizontalInset = 16.dp,
                                            endInset = 16.dp,
                                        )
                                    }
                                    AccountCard(
                                        account = acc,
                                        now = now,
                                        onRefresh = {},
                                        onRemove = {},
                                        ordinal = idx + 1,
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }

        // Capture redesigned 2x Claude + 2x Antigravity screenshot.
        compose.onRoot().captureRoboImage("screenshots/08-multi-conta-claude-agy.png")

        // Verify multi-account summary headers, plan badges, and reset countdowns.
        compose.onNodeWithText("2 contas · até 72% livre").assertIsDisplayed()
        compose.onNodeWithText("2 contas · até 58% livre").assertIsDisplayed()
        compose.onNodeWithText("Max 5x").assertIsDisplayed()
        compose.onNodeWithText("AI Ultra").assertIsDisplayed()
        compose.onNodeWithText(" · 47min").assertIsDisplayed()

        // Filter to Antigravity only.
        compose.onAllNodesWithText("Antigravity")[0].performClick()
        compose.waitForIdle()
        compose.onAllNodesWithText("trabalho@claude.ai").assertCountEquals(0)
        compose.onNodeWithText("studio@gmail.com").assertIsDisplayed()
    }

    @Test
    fun summaryStripShowsAllWindowPeakSingularProviderAndTogglesAttentionFilter() {
        var attentionOnly by mutableStateOf(false)
        val weeklyOnlyAccounts =
            listOf(
                Account(
                    id = "claude-weekly",
                    provider = Provider.CLAUDE,
                    label = "weekly@claude.ai",
                    credential = Credential("demo"),
                    lastSnapshot =
                        UsageSnapshot(
                            "Max",
                            listOf(
                                Metric("Weekly", 86.0, resetsAtMillis = now + 2 * day),
                            ),
                        ),
                    lastUpdatedMillis = now - 60_000,
                ),
                Account(
                    id = "claude-ok",
                    provider = Provider.CLAUDE,
                    label = "ok@claude.ai",
                    credential = Credential("demo"),
                    lastSnapshot =
                        UsageSnapshot(
                            "Pro",
                            listOf(
                                Metric("Session", 25.0, resetsAtMillis = now + 2 * hour),
                            ),
                        ),
                    lastUpdatedMillis = now - 60_000,
                ),
            )

        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                val visibleAccounts =
                    if (attentionOnly) {
                        weeklyOnlyAccounts.filter {
                            com.openusage.mobile.ui
                                .accountNeedsAttention(it)
                        }
                    } else {
                        weeklyOnlyAccounts
                    }
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    HealthSummaryStrip(
                        accounts = weeklyOnlyAccounts,
                        attentionOnly = attentionOnly,
                        onToggleAttention = { attentionOnly = !attentionOnly },
                    )
                    ProviderFilterRow(
                        providers = listOf(Provider.CLAUDE),
                        accounts = weeklyOnlyAccounts,
                        selectedProvider = null,
                        onSelect = { if (it == null) attentionOnly = false },
                        attentionOnly = attentionOnly,
                        onToggleAttention = { attentionOnly = !attentionOnly },
                    )
                    visibleAccounts.forEach { acc ->
                        AccountCard(account = acc, now = now, onRefresh = {}, onRemove = {})
                    }
                }
            }
        }

        // Single provider uses singular "1 provedor" and MAIOR USO captures weekly 86%.
        compose.onNodeWithText("1 provedor").assertIsDisplayed()
        compose.onNodeWithText("MAIOR USO").assertIsDisplayed()
        compose.onAllNodesWithText("86%")[0].assertIsDisplayed()
        compose.onNodeWithText("Claude · Semanal").assertIsDisplayed()
        compose.onNodeWithText("Atenção").assertIsDisplayed()
        compose.onNodeWithText("weekly@claude.ai").assertIsDisplayed()
        compose.onNodeWithText("ok@claude.ai").assertIsDisplayed()

        // Tapping ATENÇÃO summary card isolates the warning account.
        compose.onNodeWithText("ATENÇÃO").performClick()
        compose.waitForIdle()
        compose.onNodeWithText("weekly@claude.ai").assertIsDisplayed()
        compose.onAllNodesWithText("ok@claude.ai").assertCountEquals(0)

        // Tapping "Todas" clears attention filter and restores all accounts.
        compose.onNodeWithText("Todas").performClick()
        compose.waitForIdle()
        compose.onNodeWithText("ok@claude.ai").assertIsDisplayed()
    }

    @Test
    fun headerStatusDotColorReflectsRefreshingErrorCriticalWarningEmptyAndHealthyStates() {
        var palette: com.openusage.mobile.ui.MobilePalette? = null
        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                palette = LocalMobilePalette.current
                MainHeader(
                    refreshing = false,
                    hasAccounts = false,
                    onRefreshAll = {},
                    onAddAccount = {},
                    onOpenSettings = {},
                    severity = com.openusage.mobile.ui.AccountSeverity.CRITICAL,
                    hasLoadError = true,
                )
            }
        }
        compose.waitForIdle()

        // Load error with no accounts shows error subtitle and hides "+ Conta" pill.
        compose.onNodeWithText("Erro ao carregar contas").assertIsDisplayed()
        compose.onAllNodesWithText("Conta").assertCountEquals(0)

        val p = palette!!
        assertEquals(
            p.accent,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = true,
                hasAccounts = true,
                hasLoadError = false,
                severity = com.openusage.mobile.ui.AccountSeverity.CRITICAL,
            ),
        )
        assertEquals(
            p.danger,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = false,
                hasAccounts = false,
                hasLoadError = true,
                severity = com.openusage.mobile.ui.AccountSeverity.HEALTHY,
            ),
        )
        assertEquals(
            p.danger,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = false,
                hasAccounts = true,
                hasLoadError = false,
                severity = com.openusage.mobile.ui.AccountSeverity.CRITICAL,
            ),
        )
        assertEquals(
            p.warning,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = false,
                hasAccounts = true,
                hasLoadError = false,
                severity = com.openusage.mobile.ui.AccountSeverity.WARNING,
            ),
        )
        assertEquals(
            p.textSecondary,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = false,
                hasAccounts = false,
                hasLoadError = false,
                severity = com.openusage.mobile.ui.AccountSeverity.HEALTHY,
            ),
        )
        assertEquals(
            p.success,
            com.openusage.mobile.ui.resolveHeaderStatusColor(
                palette = p,
                refreshing = false,
                hasAccounts = true,
                hasLoadError = false,
                severity = com.openusage.mobile.ui.AccountSeverity.HEALTHY,
            ),
        )
    }

    @Test
    fun themePreferenceStorePersistsSelectedMode() {
        val store = ThemePreferenceStore(compose.activity.application)
        assertEquals(MobileThemeMode.OLED, store.mode.value)

        store.setMode(MobileThemeMode.GRAPHITE)
        assertEquals(MobileThemeMode.GRAPHITE, store.mode.value)
        assertEquals(MobileThemeMode.GRAPHITE, ThemePreferenceStore(compose.activity.application).mode.value)

        store.setMode(MobileThemeMode.LIGHT)
        assertEquals(MobileThemeMode.LIGHT, ThemePreferenceStore(compose.activity.application).mode.value)
    }
}
