package com.openusage.mobile

import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.getUnclippedBoundsInRoot
import androidx.compose.ui.test.isToggleable
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.UsageHistoryPoint
import com.openusage.mobile.core.UsageSnapshot
import com.openusage.mobile.ui.AccountCard
import com.openusage.mobile.ui.GroupedCard
import com.openusage.mobile.ui.MainHeader
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.NotificationsBlockedBanner
import com.openusage.mobile.ui.ProviderPicker
import com.openusage.mobile.ui.QuotaFilledDotsFractionKey
import com.openusage.mobile.ui.SignInContent
import com.openusage.mobile.ui.SignInDialog
import com.openusage.mobile.ui.SignInState
import com.openusage.mobile.ui.SwitchRow
import com.openusage.mobile.ui.WeeklyUsageChart
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** Renders the main screens with demonstration data into app/screenshots/ (uploaded by CI). */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
// A plain Application: the real one starts WorkManager and the Keystore, which these renders never use.
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class ScreenshotsTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    private val now = 1_765_550_000_000L
    private val hour = 3_600_000L
    private val day = 24 * hour

    private val codexWeeklyReset = now + 4 * day

    private val codexAccountWithHistory = Account(
        "1",
        Provider.CODEX,
        "codex@exemplo.com",
        Credential("demo"),
        UsageSnapshot(
            "Plus",
            listOf(
                Metric("Session", 34.0, resetsAtMillis = now + 3 * hour + 12 * 60_000),
                Metric("Weekly", 71.0, resetsAtMillis = codexWeeklyReset),
                Metric("Extra Usage", 120.0, unit = "credits"),
            ),
        ),
        lastUpdatedMillis = now - 2 * 60_000,
        usageHistory = listOf(
            UsageHistoryPoint(now - 3 * day, listOf(Metric("Weekly", 12.0, resetsAtMillis = codexWeeklyReset))),
            UsageHistoryPoint(now - 2 * day, listOf(Metric("Weekly", 35.0, resetsAtMillis = codexWeeklyReset))),
            UsageHistoryPoint(now - 1 * day, listOf(Metric("Weekly", 54.0, resetsAtMillis = codexWeeklyReset))),
            UsageHistoryPoint(now, listOf(Metric("Weekly", 71.0, resetsAtMillis = codexWeeklyReset))),
        ),
    )

    private val accounts = listOf(
        Account(
            "1", Provider.CODEX, "voce@exemplo.com", Credential("demo"),
            UsageSnapshot("Plus", listOf(
                Metric("Session", 34.0, resetsAtMillis = now + 3 * hour + 12 * 60_000),
                Metric("Weekly", 71.0, resetsAtMillis = codexWeeklyReset),
                Metric("Extra Usage", 120.0, unit = "credits"),
            )),
            lastUpdatedMillis = now - 2 * 60_000,
        ),
        Account(
            "2", Provider.CLAUDE, "voce@exemplo.com", Credential("demo"),
            UsageSnapshot("Max 5x", listOf(
                Metric("Session", 92.0, resetsAtMillis = now + 47 * 60_000),
                Metric("Weekly", 48.0, resetsAtMillis = now + 2 * day),
                Metric("Extra Usage", 12.5, 50.0, "usd"),
            )),
            lastUpdatedMillis = now - 60_000,
        ),
        Account(
            "3", Provider.ANTIGRAVITY, "voce@gmail.com", Credential("demo"),
            UsageSnapshot("Google AI Pro", listOf(
                Metric("Gemini 5h", 15.0, resetsAtMillis = now + 2 * hour),
                Metric("Gemini", 40.0, resetsAtMillis = now + 5 * day),
            )),
            lastUpdatedMillis = now,
            lastError = "O provedor está limitando as consultas. Tente mais tarde.",
        ),
    )

    @Test
    fun accountList() {
        compose.setContent {
            MobileTheme {
                Column(
                    Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Text("OpenUsage", style = MaterialTheme.typography.headlineSmall)
                    accounts.forEach { AccountCard(it, now, onRefresh = {}, onRemove = {}) }
                }
            }
        }
        compose.onRoot().captureRoboImage("screenshots/01-contas.png")
    }

    @Config(qualifiers = "w320dp-h640dp-xxhdpi")
    @Test
    fun compactWidthStacksQuotaRowsWithoutOverflow() {
        compose.setContent {
            MobileTheme {
                Column(
                    Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    MainHeader(
                        refreshing = true,
                        hasAccounts = true,
                        onRefreshAll = {},
                        onAddAccount = {},
                        onOpenSettings = {},
                    )
                    NotificationsBlockedBanner(onClick = {})
                    GroupedCard {
                        AccountCard(codexAccountWithHistory, now, onRefresh = {}, onRemove = {})
                    }
                    GroupedCard {
                        AccountCard(accounts[1], now, onRefresh = {}, onRemove = {}, isRefreshing = true)
                    }
                }
            }
        }

        val rootBounds = compose.onRoot().getUnclippedBoundsInRoot()
        val labelBounds = compose.onAllNodes(SemanticsMatcher.expectValue(SemanticsProperties.Text, listOf(androidx.compose.ui.text.AnnotatedString("5h"))), useUnmergedTree = true)[0]
            .getUnclippedBoundsInRoot()
        val dotsBounds = compose.onAllNodes(SemanticsMatcher.keyIsDefined(QuotaFilledDotsFractionKey), useUnmergedTree = true)[0]
            .getUnclippedBoundsInRoot()

        assertTrue("Expected stacked QuotaDotsIndicator below 5h label on 320dp screen", dotsBounds.top >= labelBounds.bottom)
        assertTrue("Expected QuotaDotsIndicator to fit within 320dp root width", dotsBounds.right <= rootBounds.right)

        compose.onRoot().captureRoboImage("screenshots/04-contas-compacto.png")
    }

    @Test
    fun largeFontScaleStacksQuotaRowsWithoutOverflow() {
        compose.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(baseDensity.density, fontScale = 1.5f)) {
                MobileTheme {
                    Column(
                        Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(16.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp),
                    ) {
                        GroupedCard {
                            AccountCard(codexAccountWithHistory, now, onRefresh = {}, onRemove = {})
                        }
                    }
                }
            }
        }

        val rootBounds = compose.onRoot().getUnclippedBoundsInRoot()
        val labelBounds = compose.onNodeWithText("5h", useUnmergedTree = true).getUnclippedBoundsInRoot()
        val dotsBounds = compose.onAllNodes(SemanticsMatcher.keyIsDefined(QuotaFilledDotsFractionKey), useUnmergedTree = true)[0]
            .getUnclippedBoundsInRoot()

        assertTrue("Expected stacked QuotaDotsIndicator below 5h label at 1.5x font scale", dotsBounds.top >= labelBounds.bottom)
        assertTrue("Expected QuotaDotsIndicator to fit within root width at 1.5x font scale", dotsBounds.right <= rootBounds.right)

        compose.onRoot().captureRoboImage("screenshots/05-contas-fonte-grande.png")
    }

    @Test
    fun expandedCardShowsSingleProgressBarAndChartSemantics() {
        compose.setContent {
            MobileTheme {
                Column(
                    Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    NotificationsBlockedBanner(onClick = {})
                    GroupedCard {
                        AccountCard(codexAccountWithHistory, now, onRefresh = {}, onRemove = {})
                    }
                    GroupedCard {
                        AccountCard(accounts[1], now, onRefresh = {}, onRemove = {}, isRefreshing = true)
                    }
                }
            }
        }

        // Expand Codex card to inspect MetricDetail and WeeklyUsageChart.
        compose.onNodeWithText("codex@exemplo.com").performClick()

        // 2 percent metrics on collapsed Codex + 2 percent metrics on collapsed Claude = 4 total QuotaDotsIndicator nodes.
        // Expanded MetricDetail must NOT add extra QuotaDotsIndicator nodes.
        compose.onAllNodes(SemanticsMatcher.keyIsDefined(QuotaFilledDotsFractionKey), useUnmergedTree = true)
            .assertCountEquals(4)

        // Expanded Codex card renders 2 LinearProgressIndicators (Session + Weekly) + 1 inline spinner on Claude card = 3 progress bars.
        compose.onAllNodes(SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo), useUnmergedTree = true)
            .assertCountEquals(3)

        // Axis labels are visible and chart exposes non-empty Portuguese semantics description.
        compose.onNodeWithText("100%").assertIsDisplayed()
        compose.onNodeWithText("50%").assertIsDisplayed()
        compose.onNodeWithText("0%").assertIsDisplayed()
        compose.onNodeWithContentDescription("Gráfico de uso semanal", substring = true)
            .assertIsDisplayed()

        // Refreshing Claude card displays 24.dp inline spinner with Portuguese content description and hides overflow menu.
        val inlineSpinner = compose.onNodeWithContentDescription("Atualizando conta")
        inlineSpinner.assertIsDisplayed()
        val inlineBounds = inlineSpinner.getUnclippedBoundsInRoot()
        assertEquals(24f, inlineBounds.width.value, 0.5f)
        assertEquals(24f, inlineBounds.height.value, 0.5f)

        compose.onRoot().captureRoboImage("screenshots/06-contas-expandido.png")
    }

    @Test
    fun headerSpinnerMeasuresEqualWidthAndHeightWhenRefreshing() {
        compose.setContent {
            MobileTheme {
                MainHeader(
                    refreshing = true,
                    hasAccounts = true,
                    onRefreshAll = {},
                    onAddAccount = {},
                    onOpenSettings = {},
                )
            }
        }

        val spinner = compose.onNodeWithContentDescription("Atualizando cotas")
        spinner.assertIsDisplayed()
        val bounds = spinner.getUnclippedBoundsInRoot()
        assertEquals(bounds.width.value, bounds.height.value, 0.5f)
        assertEquals(24f, bounds.width.value, 0.5f)
        assertEquals(24f, bounds.height.value, 0.5f)
    }

    @Test
    fun switchRowExposesSingleToggleableSwitchSemanticsNode() {
        var checked by mutableStateOf(false)
        compose.setContent {
            MobileTheme {
                SwitchRow(
                    title = "Notificações",
                    subtitle = "Liga ou desliga todos os alertas.",
                    checked = checked,
                    onChange = { checked = it },
                )
            }
        }

        val toggleables = compose.onAllNodes(isToggleable())
        toggleables.assertCountEquals(1)
        toggleables[0].assert(SemanticsMatcher.expectValue(SemanticsProperties.Role, Role.Switch))

        toggleables[0].performClick()
        assertTrue(checked)
    }

    @Test
    fun notificationsBannerAndProviderPickerExposeButtonRole() {
        compose.setContent {
            MobileTheme {
                Column {
                    NotificationsBlockedBanner(onClick = {})
                    ProviderPicker(onPick = {}, onDismiss = {})
                }
            }
        }

        compose.onNodeWithText("Notificações Bloqueadas")
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.Role, Role.Button))
        compose.onNodeWithTag("notifications-blocked-chevron", useUnmergedTree = true)
            .assertIsDisplayed()

        Provider.entries.forEach { provider ->
            compose.onNodeWithText(provider.displayName)
                .assert(SemanticsMatcher.expectValue(SemanticsProperties.Role, Role.Button))
        }
    }

    @Test
    fun weeklyUsageChartExposesAxisLabelsAndSummaryWhenCollectingHistory() {
        val emptyHistoryAccount = accounts[0]
        val weeklyMetric = emptyHistoryAccount.lastSnapshot!!.metrics[1]
        compose.setContent {
            MobileTheme {
                WeeklyUsageChart(
                    account = emptyHistoryAccount,
                    metric = weeklyMetric,
                    now = now,
                    accent = MaterialTheme.colorScheme.primary,
                )
            }
        }

        compose.onNodeWithText("100%").assertIsDisplayed()
        compose.onNodeWithText("50%").assertIsDisplayed()
        compose.onNodeWithText("0%").assertIsDisplayed()
        compose.onNodeWithContentDescription("Gráfico de uso semanal coletando histórico.", substring = true)
            .assertIsDisplayed()
    }

    @OptIn(ExperimentalRoborazziApi::class)
    @Test
    fun deviceCodeSignIn() {
        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = SignInState.Device(Provider.GROK, "ABCD-EFGH", "https://accounts.x.ai/device"),
                    onPaste = {}, onUseDeviceCode = {}, onRetry = {}, onCancel = {}, openUrl = {},
                )
            }
        }
        captureScreenRoboImage("screenshots/02-login-codigo.png")
    }

    /**
     * Rendered as the dialog's body on a card: Robolectric never goes idle with a text field inside a dialog
     * window, so this one can't use captureScreenRoboImage like the device-code dialog.
     */
    @Test
    fun browserSignIn() {
        compose.setContent {
            MobileTheme {
                Column(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(24.dp)) {
                    Card {
                        Column(Modifier.padding(24.dp)) {
                            Text("Entrar em ChatGPT", style = MaterialTheme.typography.headlineSmall)
                            Spacer(Modifier.height(16.dp))
                            SignInContent(
                                state = SignInState.Browser(Provider.CODEX, "https://auth.openai.com/oauth/authorize", canUseDeviceCode = true),
                                onPaste = {}, onUseDeviceCode = {}, open = {},
                            )
                        }
                    }
                }
            }
        }
        compose.onRoot().captureRoboImage("screenshots/03-login-navegador.png")
    }
}
