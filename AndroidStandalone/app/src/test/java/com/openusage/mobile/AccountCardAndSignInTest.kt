package com.openusage.mobile

import android.content.ClipboardManager
import android.os.Looper
import android.view.MotionEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.ComponentDialog
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.getBoundsInRoot
import androidx.compose.ui.test.getUnclippedBoundsInRoot
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.UsageSnapshot
import com.openusage.mobile.ui.AccountCard
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.SignInDialog
import com.openusage.mobile.ui.SignInState
import com.openusage.ui.GroupedCard
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowDialog
import org.robolectric.shadows.ShadowWindowManagerImpl
import kotlin.math.abs

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class AccountCardAndSignInTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun accountCardOptionsMenuAnchorsNearTrailingOverflowButton() {
        val now = 1_765_550_000_000L
        val account =
            Account(
                id = "codex-1",
                provider = Provider.CODEX,
                label = "usuario@exemplo.com",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        plan = "Plus",
                        metrics = listOf(Metric("Session", 34.0, resetsAtMillis = now + 3_600_000L)),
                    ),
                lastUpdatedMillis = now,
            )

        compose.setContent {
            MobileTheme {
                GroupedCard(modifier = Modifier.fillMaxWidth()) {
                    AccountCard(
                        account = account,
                        now = now,
                        onRefresh = {},
                        onRemove = {},
                    )
                }
            }
        }

        val cardBounds = compose.onRoot().getUnclippedBoundsInRoot()
        val overflowButton = compose.onNodeWithContentDescription("Opções da conta")
        val buttonBounds = overflowButton.getUnclippedBoundsInRoot()

        assertTrue(
            "Expected overflow button near trailing edge of card",
            buttonBounds.left > cardBounds.right / 2,
        )

        overflowButton.performClick()
        compose.waitForIdle()

        compose.onNodeWithText("Atualizar").assertIsDisplayed()

        val windowManagerShadow = Shadows.shadowOf(compose.activity.windowManager) as ShadowWindowManagerImpl
        val popupParams =
            windowManagerShadow.views
                .mapNotNull { it.layoutParams as? WindowManager.LayoutParams }
                .lastOrNull { it.type == WindowManager.LayoutParams.TYPE_APPLICATION_SUB_PANEL }
        assertTrue("Expected DropdownMenu popup window to be attached", popupParams != null)

        val cardWidthPx = with(compose.density) { cardBounds.right.toPx() }
        val popupX = popupParams!!.x
        assertTrue(
            "Expected DropdownMenu popup to anchor near trailing button rather than card left edge (popupX=$popupX, cardWidthPx=$cardWidthPx)",
            popupX > cardWidthPx * 0.25f,
        )
    }

    @Config(qualifiers = "w320dp-h480dp-xxhdpi")
    @Test
    fun codexSignInDialogKeepsBrowserFallbackVisibleAtLargeFontScaleAndCompactHeight() {
        var usedBrowser = false

        compose.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(baseDensity.density, fontScale = 2.0f)) {
                MobileTheme {
                    SignInDialog(
                        state =
                            SignInState.Device(
                                provider = Provider.CODEX,
                                userCode = "ABCD-EFGH",
                                url = "https://auth.openai.com/codex/device/very-long-verification-path",
                            ),
                        onPaste = {},
                        onUseDeviceCode = {},
                        onRetry = {},
                        onCancel = {},
                        openUrl = {},
                        onUseBrowser = { usedBrowser = true },
                    )
                }
            }
        }

        compose.waitForIdle()

        val fallbackButton = compose.onNodeWithText("Entrar pelo navegador sem código")
        fallbackButton.assertIsDisplayed()
        val fallbackBounds = fallbackButton.getBoundsInRoot()
        assertTrue("Expected fallback button height > 0dp", fallbackBounds.bottom - fallbackBounds.top > 0.dp)
        fallbackButton.performClick()
        assertTrue("Expected Codex browser fallback button to remain clickable", usedBrowser)
    }

    @Test
    fun signInDialogDismissesOnSystemBackOnlyWhenFailed() {
        val states =
            listOf(
                SignInState.Device(Provider.GROK, "ABCD-EFGH", "https://accounts.x.ai/device"),
                SignInState.Working(Provider.CLAUDE),
                SignInState.Failed(Provider.CODEX, "Falha ao autenticar."),
                SignInState.Browser(Provider.CODEX, "https://auth.openai.com/oauth/authorize", canUseDeviceCode = true),
            )
        var currentState by mutableStateOf<SignInState>(states.first())
        var cancelCount = 0

        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = currentState,
                    onPaste = {},
                    onUseDeviceCode = {},
                    onRetry = {},
                    onCancel = { cancelCount += 1 },
                    openUrl = {},
                )
            }
        }

        states.forEach { state ->
            val before = cancelCount
            if (state is SignInState.Browser) {
                compose.mainClock.autoAdvance = false
                currentState = state
                Snapshot.sendApplyNotifications()
                compose.mainClock.advanceTimeByFrame()
                compose.mainClock.advanceTimeByFrame()
                compose.runOnUiThread { Shadows.shadowOf(Looper.getMainLooper()).idle() }
            } else {
                currentState = state
                compose.waitForIdle()
            }

            val dialog = ShadowDialog.getLatestDialog() as? ComponentDialog
            assertNotNull("Expected ComponentDialog for $state", dialog)
            compose.runOnUiThread {
                dialog!!.onBackPressedDispatcher.onBackPressed()
            }
            val expected = if (state is SignInState.Failed) before + 1 else before
            assertEquals("Unexpected system Back result for $state", expected, cancelCount)
        }
    }

    @Test
    fun claudeOpensInANormalBrowserTabSoItsGooglePopupCanReportBack() {
        val session = "android.support.customtabs.extra.SESSION"

        fun intent(provider: Provider) =
            com.openusage.mobile.ui
                .browserIntent(
                    "https://example.org",
                    "b",
                    com.openusage.mobile.ui
                        .usesCustomTab(provider),
                )
        assertFalse(intent(Provider.CLAUDE).hasExtra(session))
        assertTrue(intent(Provider.CLAUDE).flags and android.content.Intent.FLAG_ACTIVITY_NEW_TASK != 0)
        assertTrue(intent(Provider.ANTIGRAVITY).hasExtra(session))
    }

    @Test
    fun signInDialogDismissesOnOutsideTapOnlyWhenFailed() {
        val cases =
            listOf(
                SignInState.Device(Provider.GROK, "ABCD-EFGH", "https://accounts.x.ai/device") to false,
                SignInState.Working(Provider.CLAUDE) to false,
                SignInState.Failed(Provider.CODEX, "Falha ao autenticar.") to true,
                SignInState.Browser(Provider.CODEX, "https://auth.openai.com/oauth/authorize", canUseDeviceCode = true) to false,
            )
        var currentState by mutableStateOf<SignInState>(cases.first().first)
        var cancelCount = 0

        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = currentState,
                    onPaste = {},
                    onUseDeviceCode = {},
                    onRetry = {},
                    onCancel = { cancelCount += 1 },
                    openUrl = {},
                )
            }
        }

        cases.forEach { (state, shouldDismiss) ->
            val before = cancelCount
            if (state is SignInState.Browser) {
                compose.mainClock.autoAdvance = false
                currentState = state
                Snapshot.sendApplyNotifications()
                compose.mainClock.advanceTimeByFrame()
                compose.mainClock.advanceTimeByFrame()
                compose.runOnUiThread { Shadows.shadowOf(Looper.getMainLooper()).idle() }
            } else {
                currentState = state
                compose.waitForIdle()
            }

            val dialog = ShadowDialog.getLatestDialog()
            assertNotNull("Expected dialog for $state", dialog)
            compose.runOnUiThread {
                val down = MotionEvent.obtain(0L, 0L, MotionEvent.ACTION_DOWN, -200f, -200f, 0)
                val up = MotionEvent.obtain(0L, 10L, MotionEvent.ACTION_UP, -200f, -200f, 0)
                dialog!!.onTouchEvent(down)
                dialog.onTouchEvent(up)
                down.recycle()
                up.recycle()
            }
            if (shouldDismiss) {
                assertEquals("Expected outside tap to dismiss $state", before + 1, cancelCount)
            } else {
                assertEquals("Expected outside tap NOT to dismiss $state", before, cancelCount)
            }
        }
    }

    @Test
    fun deviceStepStandaloneCopyShowsPoliteInlineFeedbackAndClearsOnDelayOrCodeChange() {
        var state by mutableStateOf(
            SignInState.Device(Provider.GROK, "ABCD-EFGH", "https://accounts.x.ai/device"),
        )
        val openedUrls = mutableListOf<String>()

        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = state,
                    onPaste = {},
                    onUseDeviceCode = {},
                    onRetry = {},
                    onCancel = {},
                    openUrl = { openedUrls += it },
                )
            }
        }

        val clipboard = compose.activity.getSystemService(ClipboardManager::class.java)
        compose.onAllNodesWithText("Código copiado").assertCountEquals(0)

        compose.onNodeWithText("Copiar código").assertIsDisplayed().performClick()
        assertTrue("Standalone copy must not open browser", openedUrls.isEmpty())
        assertEquals(
            "ABCD-EFGH",
            clipboard
                ?.primaryClip
                ?.getItemAt(0)
                ?.text
                ?.toString(),
        )
        compose
            .onNodeWithText("Código copiado")
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))

        compose.mainClock.advanceTimeBy(3_100L)
        compose.waitForIdle()
        compose.onAllNodesWithText("Código copiado").assertCountEquals(0)

        compose.onNodeWithText("Copiar código e abrir página").assertIsDisplayed().performClick()
        assertEquals(listOf("https://accounts.x.ai/device"), openedUrls)
        assertEquals(
            "ABCD-EFGH",
            clipboard
                ?.primaryClip
                ?.getItemAt(0)
                ?.text
                ?.toString(),
        )
        compose.onNodeWithText("Código copiado").assertIsDisplayed()

        state = SignInState.Device(Provider.GROK, "WXYZ-1234", "https://accounts.x.ai/device")
        compose.waitForIdle()
        compose.onAllNodesWithText("Código copiado").assertCountEquals(0)
        assertFalse(openedUrls.isEmpty())
    }

    @Test
    fun workingStateAlignsSpinnerExposesPoliteLiveRegionAndCancelGuidance() {
        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = SignInState.Working(Provider.CODEX),
                    onPaste = {},
                    onUseDeviceCode = {},
                    onRetry = {},
                    onCancel = {},
                    openUrl = {},
                )
            }
        }

        val statusRow = compose.onNodeWithText("Concluindo o login…")
        statusRow.assertIsDisplayed()
        statusRow.assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))

        val spinnerBounds =
            compose
                .onNode(
                    SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo),
                    useUnmergedTree = true,
                ).getUnclippedBoundsInRoot()
        val labelBounds =
            compose
                .onNodeWithText("Concluindo o login…", useUnmergedTree = true)
                .getUnclippedBoundsInRoot()

        assertTrue("Expected spinner to be left of status text", spinnerBounds.right <= labelBounds.left)
        val spinnerCenterY = (spinnerBounds.top.value + spinnerBounds.bottom.value) / 2f
        val labelCenterY = (labelBounds.top.value + labelBounds.bottom.value) / 2f
        assertTrue(
            "Expected spinner and label to be vertically centered (spinnerY=$spinnerCenterY, labelY=$labelCenterY)",
            abs(spinnerCenterY - labelCenterY) <= 4f,
        )

        compose
            .onNodeWithText("Para interromper o login, use Cancelar.")
            .assertIsDisplayed()
    }

    @Test
    fun collapsedAccountCardShowsFreshnessAndInlineRetryForNonReauthErrors() {
        val now = 1_765_550_000_000L
        var refreshing by mutableStateOf(false)
        var retryClicks = 0
        val account =
            Account(
                id = "claude-err",
                provider = Provider.CLAUDE,
                label = "dev@claude.ai",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        plan = "Max",
                        metrics = listOf(Metric("Session", 42.0, resetsAtMillis = now + 3_600_000L)),
                    ),
                lastUpdatedMillis = now - 5 * 60_000L,
                lastError = "Sem conexão com o provedor.",
                needsReauth = false,
            )

        compose.setContent {
            MobileTheme {
                GroupedCard(modifier = Modifier.fillMaxWidth()) {
                    AccountCard(
                        account = account,
                        now = now,
                        onRefresh = { retryClicks++ },
                        onRemove = {},
                        isRefreshing = refreshing,
                    )
                }
            }
        }

        // Freshness timestamp is visible while collapsed.
        compose.onNodeWithText("Atualizado há 5 min").assertIsDisplayed()

        // Non-reauth error shows inline retry button that triggers onRefresh.
        val retryBtn = compose.onNodeWithText("Tentar novamente")
        retryBtn.assertIsDisplayed()
        retryBtn.performClick()
        assertEquals(1, retryClicks)

        // While refreshing, retry button is hidden to avoid duplicate taps.
        refreshing = true
        compose.waitForIdle()
        compose.onAllNodesWithText("Tentar novamente").assertCountEquals(0)
    }

    @Test
    fun expandedAccountCardAvoidsDuplicateQuotaLinesAndShowsRetryButton() {
        val now = 1_765_550_000_000L
        var retryClicks = 0
        val account =
            Account(
                id = "claude-expand",
                provider = Provider.CLAUDE,
                label = "expand@claude.ai",
                credential = Credential("demo"),
                lastSnapshot =
                    UsageSnapshot(
                        plan = "Max",
                        metrics =
                            listOf(
                                Metric("Session", 42.4, resetsAtMillis = now + 2 * 3_600_000L),
                                Metric("Weekly", 55.0, resetsAtMillis = now + 3 * 24 * 3_600_000L),
                            ),
                    ),
                lastUpdatedMillis = now - 60_000L,
                lastError = "Tempo limite esgotado.",
                needsReauth = false,
            )

        compose.setContent {
            MobileTheme {
                GroupedCard(modifier = Modifier.fillMaxWidth()) {
                    AccountCard(
                        account = account,
                        now = now,
                        onRefresh = { retryClicks++ },
                        onRemove = {},
                    )
                }
            }
        }

        // Collapsed state shows compact 5h / Semanal lines and rounded percentage.
        compose.onNodeWithText("5h").assertIsDisplayed()
        compose.onNodeWithText("42%").assertIsDisplayed()

        // Tap card header to expand: compact 5h line disappears (no duplication) and expanded RetryButton works.
        compose.onNodeWithText("expand@claude.ai", useUnmergedTree = true).performClick()
        compose.waitForIdle()

        compose.onAllNodesWithText("5h").assertCountEquals(0)
        compose.onNodeWithText("Sessão (5h)").assertIsDisplayed()
        compose.onNodeWithText("42% usado").assertIsDisplayed()
        compose.onNodeWithText("Tentar novamente").assertIsDisplayed().performClick()
        assertEquals(1, retryClicks)
    }
}
