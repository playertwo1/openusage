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
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotSelected
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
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
import com.openusage.mobile.ui.DashboardHealth
import com.openusage.mobile.ui.HeaderStatusDotColorKey
import com.openusage.mobile.ui.HealthSummaryStrip
import com.openusage.mobile.ui.LocalMobilePalette
import com.openusage.mobile.ui.MainHeader
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.ProviderFilterRow
import com.openusage.mobile.ui.ProviderGroupHeader
import com.openusage.mobile.ui.dashboardHealth
import com.openusage.mobile.ui.needsAttention
import com.openusage.mobile.ui.paletteFor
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
        var attentionOnly by mutableStateOf(false)
        val providers = listOf(Provider.CLAUDE, Provider.ANTIGRAVITY)

        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                val palette = LocalMobilePalette.current
                val filteredAccounts =
                    if (attentionOnly) multiAccounts.filter { it.needsAttention() } else multiAccounts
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
                        health = multiAccounts.dashboardHealth(),
                    )
                    HealthSummaryStrip(
                        accounts = multiAccounts,
                        attentionOnly = attentionOnly,
                        onToggleAttentionOnly = {
                            attentionOnly = !attentionOnly
                            if (attentionOnly) selectedProvider = null
                        },
                    )
                    ProviderFilterRow(
                        providers = providers,
                        accounts = multiAccounts,
                        selectedProvider = selectedProvider,
                        onSelect = {
                            selectedProvider = it
                            attentionOnly = false
                        },
                        attentionOnly = attentionOnly,
                        onToggleAttentionOnly = {
                            attentionOnly = !attentionOnly
                            if (attentionOnly) selectedProvider = null
                        },
                    )
                    visible.forEach { provider ->
                        val group = filteredAccounts.filter { it.provider == provider }
                        if (group.isEmpty()) return@forEach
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

        // Verify multi-account summary strip, headers, plan badges, and reset countdowns.
        compose.onNodeWithText("MAIOR USO").assertIsDisplayed()
        compose.onNodeWithText("Claude · 5h").assertIsDisplayed()
        compose.onNodeWithText("2 prov.").assertIsDisplayed()
        compose.onNodeWithText("2 contas · até 72% livre").assertIsDisplayed()
        compose.onNodeWithText("2 contas · até 58% livre").assertIsDisplayed()
        compose.onNodeWithText("Max 5x").assertIsDisplayed()
        compose.onNodeWithText("AI Ultra").assertIsDisplayed()
        compose.onNodeWithText(" · 47min").assertIsDisplayed()

        // Tapping ATENÇÃO summary tile isolates the critical Claude account.
        compose.onNodeWithText("ATENÇÃO").performClick()
        compose.waitForIdle()
        compose.onNodeWithText("ATENÇÃO").assertIsSelected()
        compose.onNodeWithText("Atenção").assertIsSelected()
        compose.onNodeWithText("trabalho@claude.ai").assertIsDisplayed()
        compose.onAllNodesWithText("pessoal@claude.ai").assertCountEquals(0)
        compose.onAllNodesWithText("studio@gmail.com").assertCountEquals(0)
        compose.onRoot().captureRoboImage("screenshots/09-filtro-atencao.png")

        // Tapping Atenção filter pill clears the filter back to all accounts.
        compose.onNodeWithText("Atenção").performClick()
        compose.waitForIdle()
        compose.onNodeWithText("Atenção").assertIsNotSelected()
        compose.onNodeWithText("pessoal@claude.ai").assertIsDisplayed()

        // Filter to Antigravity only.
        compose.onAllNodesWithText("Antigravity")[0].performClick()
        compose.waitForIdle()
        compose.onAllNodesWithText("trabalho@claude.ai").assertCountEquals(0)
        compose.onNodeWithText("studio@gmail.com").assertIsDisplayed()
    }

    @Test
    fun mainHeaderStatusDotSubtitleAndAddButtonReflectHealthStates() {
        val palette = paletteFor(MobileThemeMode.OLED)
        var refreshing by mutableStateOf(false)
        var hasAccounts by mutableStateOf(false)
        var health by mutableStateOf(DashboardHealth.Empty)
        var hasLoadError by mutableStateOf(false)

        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                MainHeader(
                    refreshing = refreshing,
                    hasAccounts = hasAccounts,
                    onRefreshAll = {},
                    onAddAccount = {},
                    onOpenSettings = {},
                    health = health,
                    hasLoadError = hasLoadError,
                )
            }
        }

        // Empty state: muted neutral dot, "Conecte suas contas", no "+ Conta" pill.
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.textSecondary.copy(alpha = 0.5f)))
        compose.onNodeWithText("Conecte suas contas").assertIsDisplayed()
        compose.onAllNodesWithText("Conta").assertCountEquals(0)

        // Load error with no accounts: danger dot, error subtitle, no "+ Conta" pill.
        hasLoadError = true
        health = DashboardHealth.Critical
        compose.waitForIdle()
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.danger))
        compose.onNodeWithText("Erro ao carregar contas").assertIsDisplayed()
        compose.onAllNodesWithText("Conta").assertCountEquals(0)

        // Loaded healthy accounts: green dot, "+ Conta" visible.
        hasLoadError = false
        hasAccounts = true
        health = DashboardHealth.Healthy
        compose.waitForIdle()
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.success))
        compose.onNodeWithText("Conta").assertIsDisplayed()

        // Warning state: amber dot.
        health = DashboardHealth.Warning
        compose.waitForIdle()
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.warning))

        // Critical state: danger dot.
        health = DashboardHealth.Critical
        compose.waitForIdle()
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.danger))

        // Refreshing overrides dot to accent color.
        refreshing = true
        compose.waitForIdle()
        compose
            .onNodeWithTag("header-status-dot", useUnmergedTree = true)
            .assert(SemanticsMatcher.expectValue(HeaderStatusDotColorKey, palette.accent))
    }

    @Test
    fun healthSummaryStripShowsWeeklyPeakSingularProviderAndStaticZeroAttention() {
        val weeklyOnlyAccount =
            Account(
                id = "claude-weekly",
                provider = Provider.CLAUDE,
                label = "semanal@claude.ai",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        "Pro",
                        listOf(
                            Metric("Weekly", 85.0, resetsAtMillis = now + 2 * day),
                        ),
                    ),
                lastUpdatedMillis = now - 60_000,
            )
        val healthyAccounts =
            listOf(
                Account(
                    id = "claude-ok",
                    provider = Provider.CLAUDE,
                    label = "ok@claude.ai",
                    credential = Credential("demo"),
                    lastSnapshot =
                        UsageSnapshot(
                            "Pro",
                            listOf(
                                Metric("Session", 30.0, resetsAtMillis = now + 2 * hour),
                                Metric("Weekly", 55.0, resetsAtMillis = now + 3 * day),
                            ),
                        ),
                    lastUpdatedMillis = now - 60_000,
                ),
                Account(
                    id = "agy-ok",
                    provider = Provider.ANTIGRAVITY,
                    label = "ok@gmail.com",
                    credential = Credential("demo"),
                    lastSnapshot =
                        UsageSnapshot(
                            "AI Pro",
                            listOf(
                                Metric("Gemini 5h", 20.0, resetsAtMillis = now + 2 * hour),
                            ),
                        ),
                    lastUpdatedMillis = now - 60_000,
                ),
            )
        var accounts by mutableStateOf(listOf(weeklyOnlyAccount))

        compose.setContent {
            MobileTheme(mode = MobileThemeMode.OLED) {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    HealthSummaryStrip(
                        accounts = accounts,
                        attentionOnly = false,
                        onToggleAttentionOnly = {},
                    )
                    ProviderFilterRow(
                        providers = accounts.map { it.provider }.distinct(),
                        accounts = accounts,
                        selectedProvider = null,
                        onSelect = {},
                        attentionOnly = false,
                        onToggleAttentionOnly = {},
                    )
                }
            }
        }

        // Single provider + weekly-only metric displays "1 provedor", "85%", and "Claude · Semanal".
        compose.onNodeWithText("1 provedor").assertIsDisplayed()
        compose.onNodeWithText("MAIOR USO").assertIsDisplayed()
        compose.onNodeWithText("85%").assertIsDisplayed()
        compose.onNodeWithText("Claude · Semanal").assertIsDisplayed()
        compose
            .onNodeWithText("ATENÇÃO")
            .assert(SemanticsMatcher.keyIsDefined(SemanticsActions.OnClick))

        // When all accounts are healthy, ATENÇÃO is non-clickable and "Atenção" pill is hidden.
        accounts = healthyAccounts
        compose.waitForIdle()
        compose.onNodeWithText("2 prov.").assertIsDisplayed()
        compose.onNodeWithText("55%").assertIsDisplayed()
        compose.onNodeWithText("Claude · Semanal").assertIsDisplayed()
        compose
            .onNodeWithText("ATENÇÃO")
            .assert(SemanticsMatcher.keyNotDefined(SemanticsActions.OnClick))
        compose.onAllNodesWithText("Atenção").assertCountEquals(0)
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
